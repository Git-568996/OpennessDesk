using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OpennessDesk
{
    // A desired state, never a list of SDK attribute names or commands.
    internal sealed class PwmPlan
    {
        internal const string Fields = "Enabled\tMode\tTerminal\tTimeBase\tPeriod\tScale\tInitial\tVariablePeriod\tLength\tWord\tHardwareId";
        internal const string Header = "PLC\tCPU\tChannel\t" + Fields;
        internal static readonly string[] Keys = Fields.Split('\t');
        internal sealed class Row
        {
            internal readonly string Name;
            private readonly string[] fields;
            internal Row(string[] cells) { Name = cells[2]; fields = cells.Skip(3).ToArray(); }
            internal string this[string key] => fields[Array.IndexOf(Keys, key)];
            internal int Number(string key, int min, int max)
            {
                string value = this[key];
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ||
                    n < min || n > max || value != n.ToString(CultureInfo.InvariantCulture))
                    throw new InvalidDataException($"PWM {Name} {key} 超出清单范围 {min}..{max}");
                return n;
            }
        }

        internal readonly string Plc, Cpu, Hash, Summary;
        internal readonly IReadOnlyList<Row> Rows;
        private readonly byte[] raw;
        private PwmPlan(string plc, string cpu, List<Row> rows, byte[] bytes, string text)
        {
            Plc = plc;
            Cpu = cpu;
            Rows = rows.AsReadOnly();
            raw = (byte[])bytes.Clone();
            Hash = RetirePlan.Digest(raw);
            Summary = $"PWM  PLC={Plc}  CPU={Cpu}  SHA-256={Hash}\r\n" + text;
        }

        internal void Save(DirectoryInfo folder)
        {
            using (var file = File.Open(Path.Combine(folder.FullName, "PwmManifest.tsv"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(raw, 0, raw.Length);
        }

        internal static PwmPlan Load(Request request, DirectoryInfo root, string cpu)
        {
            string path = Imports.InputPath(root, ImportSyntax.RetireParts(request.PwmPath));
            using (var reader = new BinaryReader(File.OpenRead(path)))
            {
                long n = reader.BaseStream.Length;
                if (n > RetirePlan.MaxBytes) throw new InvalidDataException("PWM 清单超过 1 MiB。");
                var bytes = reader.ReadBytes((int)n);
                if (bytes.Length != n) throw new IOException("PWM 清单未完整读取。");
                return Parse(bytes, request.PlcName, cpu);
            }
        }

        internal static PwmPlan Parse(byte[] bytes, string plc, string cpu)
        {
            string text;
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException e) { throw new InvalidDataException("PWM 清单须使用 UTF-8。", e); }
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            text = text.Replace("\r\n", "\n");
            if (text.EndsWith("\n", StringComparison.Ordinal)) text = text.Substring(0, text.Length - 1);
            string[] lines = text.Split('\n');
            if (lines[0] != Header || lines.Length < 2 || lines.Length > 9)
                throw new InvalidDataException("PWM 清单要求 1 至 8 行，表头 " + Header);
            var rows = new List<Row>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<int>();
            foreach (var line in lines.Skip(1))
            {
                var cells = line.Split('\t');
                if (cells.Length != 3 + Keys.Length || cells.Any(v => v.Length == 0 || v.Length > 256 ||
                    v.Trim() != v || v.Any(ImportSyntax.UnsafeChar)) || cells[0] != plc || cells[1] != cpu)
                    throw new InvalidDataException("PWM 清单的 PLC、CPU 型号、列数或字符不符。");
                var row = new Row(cells);
                if (!names.Add(row.Name) || !ids.Add(row.Number("HardwareId", 1, 65535)))
                    throw new InvalidDataException("PWM 通道或硬件标识重复 " + row.Name);
                if (row["Mode"] != "PWM" || (row["Enabled"] != "true" && row["Enabled"] != "false") ||
                    (row["TimeBase"] != "us" && row["TimeBase"] != "ms") ||
                    (row["VariablePeriod"] != "false" && row["VariablePeriod"] != "true") ||
                    row["Length"] != (row["VariablePeriod"] == "true" ? "6" : "2"))
                    throw new InvalidDataException("PWM 模式、开关、时基或周期选项与输出长度不符 " + row.Name);
                // Schema limits only. None of these limits certifies a particular terminal.
                row.Number("Period", 1, 65535);
                int scale = row.Number("Scale", 100, 10000);
                if (scale != 100 && scale != 1000 && scale != 10000)
                    throw new InvalidDataException("PWM 清单不支持该脉宽标度 " + row.Name);
                row.Number("Initial", 0, scale);
                if (!row["Terminal"].StartsWith("%Q", StringComparison.Ordinal) ||
                    !row["Word"].StartsWith("%QW", StringComparison.Ordinal))
                    throw new InvalidDataException("PWM 需要 %Q 位和 %QW 字 " + row.Name);
                RetireTagRules.ValidateAddress("Bool", row["Terminal"]);
                RetireTagRules.ValidateAddress("Word", row["Word"]);
                rows.Add(row);
            }
            return new PwmPlan(plc, cpu, rows, bytes, text);
        }
    }

    internal sealed class PwmSnapshot
    {
        private sealed class Candidate
        {
            internal string Path;
            internal readonly Dictionary<string, (string Value, string Source, bool Writable)> Values =
                new Dictionary<string, (string, string, bool)>(StringComparer.Ordinal);
        }
        private sealed class Span
        {
            internal string Owner, Channel;
            internal int Start, End;
            internal bool Overlaps(Span b) => Start < b.End && b.Start < End;
            internal static Span Parse(string address, int bits, string owner, string channel)
            {
                var m = Regex.Match(address ?? "", @"\A%Q(?:[BWD](0|[1-9][0-9]{0,4})|(0|[1-9][0-9]{0,4})\.([0-7]))\z");
                if (!m.Success || bits < 1 || bits > 65536 * 8) return null;
                int start = int.Parse(m.Groups[m.Groups[1].Success ? 1 : 2].Value, CultureInfo.InvariantCulture) * 8;
                if (m.Groups[3].Success) start += m.Groups[3].Value[0] - '0';
                if (start + bits > 65536 * 8) return null;
                return new Span { Owner = owner + " " + address, Channel = channel, Start = start, End = start + bits };
            }
        }
        private readonly string plc, cpu;
        private readonly Dictionary<string, Candidate> channels = new Dictionary<string, Candidate>(StringComparer.Ordinal);
        private readonly List<string> evidence = new List<string>(), missing = new List<string>();
        private readonly List<Span> occupied = new List<Span>();
        internal const string NoWriter = "V21 未核实该 CPU 的 G2 PWM 设备参数写入映射，禁止自动写入。";
        internal const string Manual = "在博图设备组态中按 CPU 订货号和通道核对启用、PTO/PWM、端子及高速资源、时基、周期、标度、初值、变周期、输出字范围和硬件标识。";
        internal PwmSnapshot(string plc, string cpuType) { this.plc = plc; cpu = cpuType; }

        private static string Tsv(params object[] cells) => string.Join("\t", cells.Select(v =>
            (Convert.ToString(v, CultureInfo.InvariantCulture) ?? "").Replace("\t", "\\t").Replace("\n", "\\n").Replace("\r", "\\r")));

        internal void Evidence(string path, string source, string field, object value, string access) =>
            evidence.Add(Tsv(plc, cpu, path, source, field, value, access));

        internal void Channel(string name, string path)
        {
            if (string.IsNullOrWhiteSpace(name) || channels.Keys.Any(k => StringComparer.OrdinalIgnoreCase.Equals(k, name)))
                throw new InvalidDataException("PWM 候选名称为空或重复 " + name);
            channels.Add(name, new Candidate { Path = path });
        }
        internal void Field(string channelName, string key, string value, string source, bool writable)
        {
            if (!PwmPlan.Keys.Contains(key) || string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(value))
                throw new InvalidDataException("PWM 字段或证据无效 " + key);
            channels[channelName].Values.Add(key, (value, source, writable));
        }

        internal void Missing(string reason) => missing.Add(reason);
        internal void Output(string address, int bits, string owner, string channelName = null)
        {
            var span = Span.Parse(address, bits, owner, channelName);
            if (span == null) Missing("输出地址范围无法核实 " + owner + " " + address);
            else occupied.Add(span);
        }

        internal sealed class Result
        {
            internal readonly List<string> Issues = new List<string>();
            internal readonly List<string> Diff = new List<string>();
            internal void RequireMatch()
            {
                if (Issues.Count != 0)
                    throw new InvalidDataException($"PWM 核验未通过，共 {Issues.Count} 项，详见 PwmIssues.txt。{Manual}");
            }
            internal void RejectWrite() => throw new InvalidOperationException(NoWriter + Manual);
        }

        internal Result Evaluate(PwmPlan plan, bool verify)
        {
            var result = new Result();
            var issues = result.Issues;
            issues.AddRange(missing);
            if (channels.Count == 0) issues.Add("未发现可核实的 PWM 候选。");
            if (plan == null) return result;
            if (plan.Plc != plc || plan.Cpu != cpu) throw new InvalidDataException("PWM 清单与实际 PLC 或 CPU 型号不一致。");
            var reserved = new List<Span>();
            foreach (var row in plan.Rows)
            {
                if (!channels.TryGetValue(row.Name, out var item)) issues.Add("通道未定位 " + row.Name);
                foreach (var key in PwmPlan.Keys)
                {
                    string value = "-", access = "Unknown", state = "Unknown", source = "-";
                    if (item != null && item.Values.TryGetValue(key, out var field))
                    {
                        value = field.Value;
                        source = field.Source;
                        access = field.Writable ? "ReadWrite" : "ReadOnly";
                        state = value == row[key] ? "Equal" : "Different";
                    }
                    result.Diff.Add(Tsv(plc, cpu, row.Name, key, value, row[key], state, access, source));
                    // A change of pin, ID or output layout is not a parameter edit.
                    if (state == "Unknown" || (state == "Different" && (verify || access != "ReadWrite" ||
                        key == "Terminal" || key == "HardwareId" || key == "Word" || key == "Length" || key == "Mode")))
                        issues.Add($"{row.Name} {key} {state} 当前={value} 清单={row[key]} 来源={source}");
                }
                foreach (var other in channels.Where(k => k.Key != row.Name))
                    foreach (string key in new[] { "HardwareId", "Terminal" })
                        if (other.Value.Values.TryGetValue(key, out var v) && v.Value == row[key])
                            issues.Add($"{row.Name} {key} 已由 {other.Key} 使用 {v.Value}");
                foreach (string key in new[] { "Terminal", "Word" })
                {
                    var span = Span.Parse(row[key], key == "Terminal" ? 1 : row.Number("Length", 2, 6) * 8, row.Name, row.Name);
                    if (span == null) { issues.Add("地址越界 " + row[key]); continue; }
                    foreach (var other in reserved.Where(span.Overlaps))
                        issues.Add($"清单地址重叠 {span.Owner} / {other.Owner}");
                    foreach (var other in occupied.Where(span.Overlaps))
                        if (other.Channel != row.Name || other.Start != span.Start || other.End != span.End)
                            issues.Add($"已占用或归属不明 {span.Owner} / {other.Owner}");
                    reserved.Add(span);
                }
            }
            return result;
        }

        internal Result Export(DirectoryInfo folder, PwmPlan plan, bool verify)
        {
            Paths.RejectLink(folder.FullName);
            void Write(string file, string header, IEnumerable<string> lines)
            {
                using (var s = File.Open(Path.Combine(folder.FullName, file), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(s, new UTF8Encoding(true)))
                {
                    writer.WriteLine(header);
                    foreach (string line in lines) writer.WriteLine(line);
                }
            }
            var status = new List<string>();
            foreach (var c in channels.OrderBy(p => p.Key, StringComparer.Ordinal))
                foreach (var key in PwmPlan.Keys)
                    status.Add(c.Value.Values.TryGetValue(key, out var v)
                        ? Tsv(plc, cpu, c.Key, c.Value.Path, key, v.Value, v.Writable ? "ReadWrite" : "ReadOnly", v.Source)
                        : Tsv(plc, cpu, c.Key, c.Value.Path, key, "-", "Unknown", "未核实该 CPU 的参数映射或归属"));
            Write("PwmStatus.tsv", "PLC\tCPU\tChannel\tPath\tField\tValue\tAccess\tSource", status);
            Write("PwmEvidence.tsv", "PLC\tCPU\tPath\tSource\tField\tValue\tAccess", evidence.OrderBy(s => s, StringComparer.Ordinal));
            var result = Evaluate(plan, verify);
            if (plan != null)
                Write("PwmDiff.tsv", "PLC\tCPU\tChannel\tField\tCurrent\tDesired\tResult\tAccess\tSource", result.Diff);
            Write("PwmIssues.txt", $"PLC={plc} CPU={cpu} Issues={result.Issues.Count}  {NoWriter}",
                result.Issues.Concat(new[] { Manual }));
            return result;
        }
    }
}
