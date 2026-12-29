using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Json = System.Collections.Generic.Dictionary<string, object>;

namespace OpennessDesk
{
    // Business methods only. The caller supplies the authenticated, pinned
    // JSON-RPC session. Neither the method nor the endpoint comes from argv.
    internal sealed class WebOps
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static readonly string[] Actions = { "web-status", "web-run", "web-stop", "web-browse",
            "web-read", "web-watch", "web-write", "web-diagnostics" };
        private static readonly Dictionary<string, (decimal Min, decimal Max)> Integers =
            new Dictionary<string, (decimal, decimal)>(StringComparer.Ordinal) {
                { "byte", (0, byte.MaxValue) }, { "usint", (0, byte.MaxValue) },
                { "word", (0, ushort.MaxValue) }, { "uint", (0, ushort.MaxValue) },
                { "dword", (0, uint.MaxValue) }, { "udint", (0, uint.MaxValue) },
                { "lword", (0, ulong.MaxValue) }, { "ulint", (0, ulong.MaxValue) },
                { "sint", (sbyte.MinValue, sbyte.MaxValue) }, { "int", (short.MinValue, short.MaxValue) },
                { "dint", (int.MinValue, int.MaxValue) }, { "lint", (long.MinValue, long.MaxValue) }
            };

        private readonly string action, symbol, leaf, type, language;
        private readonly object value;
        private readonly int count = 1, interval;
        internal static bool Handles(string action) => Actions.Contains(action);
        internal static WebOps Parse(string action, string[] rest) => new WebOps(action, rest);
        internal string ConfirmationValue => value == null ? "" : "\r\n拟写入值   " + Format(value);
        internal string Summary => "CPU Web API   " + action + (symbol == null ? "" : "\r\n符号   " + symbol) +
            (value == null ? "" : "\r\n类型   " + type + "   写入一次并回读，可能改变设备输出。") +
            (action == "web-run" || action == "web-stop" ? "\r\n请求切换 CPU 状态，可能影响设备运行和输出。" : "") +
            (action == "web-watch" ? $"\r\n采样 {count} 次，间隔 {interval} ms" : "") +
            (action == "web-diagnostics" ? $"\r\n诊断缓冲区   最多 {count} 条   {language}" : "");

        private WebOps(string command, string[] args)
        {
            action = command;
            int size = command == "web-watch" || command == "web-write" ? 3 : command == "web-read" ? 1 : 0;
            if (!Handles(command) || args == null || (command == "web-browse" ? args.Length > 1 :
                command == "web-diagnostics" ? args.Length > 2 : args.Length != size) ||
                args.Any(a => string.IsNullOrWhiteSpace(a) || a.Length > 512 || a.Trim() != a ||
                    a.StartsWith("--", StringComparison.Ordinal) || a.Any(char.IsControl)))
                throw new ArgumentException("Web API 命令参数不符，请核对 help。");
            if (command == "web-diagnostics")
            {
                count = args.Length == 0 ? 20 : Number(args[0], 0, 100);
                language = args.Length < 2 ? "zh-CN" : args[1];
                if (!Regex.IsMatch(language, @"^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8}){0,2}\z"))
                    throw new ArgumentException("请指定工程语言，如 zh-CN 或 en-US。");
                return;
            }
            if (args.Length == 0) return;
            // The Web API requires a quoted global identifier. Accept a
            // conservative symbolic subset with explicit member boundaries.
            string[] parts = args[0].Split('.');
            if (parts[0].Length > 2 && parts[0][0] == '"' && parts[0].EndsWith("\"", StringComparison.Ordinal))
                parts[0] = parts[0].Substring(1, parts[0].Length - 2);
            if (parts.Any(s => !Regex.IsMatch(s, @"^[\p{L}_][\p{L}\p{Nd}_]*\z")))
                throw new ArgumentException("只接受一个完整符号，如 Counter 或 Example.Count，暂不支持数组下标、通配符或地址。");
            leaf = parts.Last();
            parts[0] = "\"" + parts[0] + "\"";
            symbol = string.Join(".", parts);
            if (command == "web-watch")
            {
                count = Number(args[1], 1, 1000);
                interval = Number(args[2], 1, 60000);
                if ((count - 1) * interval > 60000)
                    throw new ArgumentException("web-watch 累计等待不超过 60000 毫秒。");
            }
            if (command == "web-write")
            {
                type = args[1].ToLowerInvariant();
                value = ParseValue(type, args[2]);
            }
        }

        private static int Number(string s, int min, int max)
        {
            if (!int.TryParse(s, NumberStyles.None, Invariant, out int n) || n < min || n > max)
                throw new ArgumentException($"请输入 {min} 到 {max} 之间的整数。");
            return n;
        }

        private static bool StringInteger(string t) => t == "lint" || t == "ulint" || t == "lword";
        private static bool Floating(string t) => t == "real" || t == "lreal";
        private static string Format(object x) => x is float f ? f.ToString("R", Invariant) :
            x is double d ? d.ToString("R", Invariant) : Convert.ToString(x, Invariant);

        // Siemens "simple" uses JSON strings for 64-bit integers only. Validate
        // both the JSON token kind and the declared PLC type on every read.
        private static object ParseValue(string t, string s)
        {
            if (t == "bool" && bool.TryParse(s, out bool b)) return b;
            if (Integers.TryGetValue(t, out var limits) &&
                decimal.TryParse(s, limits.Min < 0 ? NumberStyles.AllowLeadingSign : NumberStyles.None,
                    Invariant, out decimal n) && n >= limits.Min && n <= limits.Max)
            {
                if (StringInteger(t)) return n.ToString("0", Invariant);
                return (long)n;
            }
            if (Floating(t) && double.TryParse(s, NumberStyles.Float, Invariant, out double x) &&
                !double.IsInfinity(x) && !double.IsNaN(x) &&
                (x != 0 || !s.Split('e', 'E')[0].Any(c => c >= '1' && c <= '9')))
            {
                if (t == "lreal") return x;
                if (!float.IsInfinity((float)x) && (x == 0 || (float)x != 0)) return (float)x;
            }
            throw new ArgumentException("Web API 不支持此类型，或输入值格式和范围与声明不符。");
        }

        private static object ReadValue(string t, object x)
        {
            if (t == "bool" && x is bool) return x;
            if (StringInteger(t) ? x is string text && Regex.IsMatch(text, @"^-?[0-9]{1,20}\z") :
                x is int || x is long || x is decimal || Floating(t) && x is double)
            {
                try { return ParseValue(t, Format(x)); }
                catch (ArgumentException) { }
            }
            throw new InvalidDataException("CPU 返回的值与 Web API 声明类型不符。");
        }

        private static Json Row(object x) => x as Json ?? throw new InvalidDataException("CPU 返回的对象格式不符。");
        private static object[] Rows(object x) => x as object[] ?? throw new InvalidDataException("CPU 返回的列表格式不符。");
        private static string Text(Json row, string key, bool optional = false)
        {
            if (row.TryGetValue(key, out var v))
            {
                if (v is string s && s.Length > 0 && s.Length <= 4096) return s;
            }
            else if (optional) return null;
            throw new InvalidDataException("CPU 响应缺少有效字段 " + key);
        }

        private static long Id(Json row, string key)
        {
            if (row.TryGetValue(key, out var v) && (v is int || v is long) &&
                Convert.ToInt64(v) >= 0 && Convert.ToInt64(v) <= uint.MaxValue) return Convert.ToInt64(v);
            throw new InvalidDataException("CPU 响应缺少有效编号 " + key);
        }

        private static bool Flag(Json row, string key)
        {
            if (!row.TryGetValue(key, out var v)) return false;
            if (v is bool b && b) return true;
            throw new InvalidDataException("CPU 返回的标志字段格式不符 " + key);
        }

        private static string Escape(string s) => s == null ? "-" : Uri.EscapeDataString(s);

        private Json Browse(string mode)
        {
            var request = new Json { ["mode"] = mode };
            if (symbol != null) request["var"] = symbol;
            return request;
        }

        private (string Type, long Db, string Address, string Area, bool ReadOnly) Metadata(object result)
        {
            var list = Rows(result);
            if (list.Length != 1) throw new InvalidDataException("CPU 未唯一返回指定的符号。");
            var row = Row(list[0]);
            string t = Text(row, "datatype").ToLowerInvariant();
            if (Text(row, "name") != leaf || Flag(row, "has_children") || row.ContainsKey("array_dimensions") ||
                row.ContainsKey("block_type") || row.ContainsKey("block_number") ||
                !(t == "bool" || Integers.ContainsKey(t) || Floating(t)))
                throw new InvalidDataException("须唯一匹配大小写、受支持的符号名和标量类型。");
            string address = Text(row, "address", true), area = Text(row, "area", true);
            long db = row.ContainsKey("db_number") ? Id(row, "db_number") : -1;
            bool readOnly = Flag(row, "read_only");
            if (symbol.Contains(".") ? db <= 0 || area != null : db != -1)
                throw new InvalidDataException("Web API 符号的 DB 归属与请求不符。");
            if (value != null && (type != t || readOnly || db == -1 && (address == null || area == null)))
                throw new InvalidDataException("CPU 声明类型不符、符号只读或未提供写入地址信息。");
            return (t, db, address, area, readOnly);
        }

        internal void Execute(Func<string, object, object> call, Action guard, Action<string> audit)
        {
            object Query(string method, object args)
            {
                guard();
                var result = call(method, args);
                guard();
                return result;
            }
            void Submit(string method, Json args, Action verify)
            {
                audit("Stage=Pending Method=" + method);
                guard();
                try
                {
                    if (!(call(method, args) is bool accepted && accepted))
                        throw new InvalidDataException("CPU 未返回 true。");
                    verify();
                    audit("Stage=Verified Method=" + method);
                }
                catch (Exception ex)
                {
                    // No retry, including timeouts and failures of the post-write checks.
                    // Do not echo arbitrary remote messages or the proposed process value.
                    throw new InvalidOperationException("已尝试 " + method + "，可能已生效，结果未确认，勿自动重试。Error=" +
                        (ex is WebApi.RemoteError ? ex.Message : ex.GetType().Name));
                }
            }
            string Mode()
            {
                string state = Query("Plc.ReadOperatingMode", null) as string;
                if (state != "stop" && state != "run" && state != "startup" && state != "hold" && state != "unknown")
                    throw new InvalidDataException("CPU 运行状态响应无法识别。");
                return state;
            }
            if (action == "web-status" || action == "web-run" || action == "web-stop")
            {
                string before = Mode();
                audit("Before=" + before);
                Console.WriteLine("OperatingMode=" + before);
                if (action == "web-status") return;
                string requested = action == "web-run" ? "run" : "stop";
                if (before == requested) { audit("Stage=Unchanged"); return; }
                if (before != "run" && before != "stop")
                    throw new InvalidOperationException("仅支持 RUN 与 STOP 之间的切换。");
                Submit("Plc.RequestChangeOperatingMode", new Json { ["mode"] = requested }, () => {
                    // Acceptance of the request is not evidence of the actual mode.
                    for (int poll = 0; poll <= 20; ++poll)
                    {
                        if (poll != 0) Thread.Sleep(250);
                        string observed = Mode();
                        Console.WriteLine("Observed=" + observed);
                        if (observed == requested || observed == "unknown" || observed == "hold" || poll == 20)
                        {
                            audit("Observed=" + observed);
                            if (observed == requested) return;
                            throw new InvalidDataException("未观察到目标运行状态。");
                        }
                    }
                });
                return;
            }
            if (action == "web-diagnostics")
            {
                var filter = new Json { ["mode"] = "include", ["attributes"] = new[] { "short_text" } };
                Diagnostics(Row(Query("DiagnosticBuffer.Browse", new Json {
                    ["language"] = language, ["count"] = count, ["filters"] = filter })), audit);
                return;
            }
            if (action == "web-browse")
            {
                var rows = Rows(Query("PlcProgram.Browse", Browse("children")));
                foreach (var row in rows.Select(Row))
                {
                    string db = row.ContainsKey("db_number") ? Id(row, "db_number").ToString(Invariant) : "-";
                    Console.WriteLine($"Name={Escape(Text(row, "name"))} Type={Escape(Text(row, "datatype"))} DB={db} " +
                        $"Address={Escape(Text(row, "address", true))} Area={Escape(Text(row, "area", true))} " +
                        $"ReadOnly={Flag(row, "read_only")} Children={Flag(row, "has_children")} Array={row.ContainsKey("array_dimensions")}");
                }
                audit("Symbols=" + rows.Length);
                return;
            }
            var original = Metadata(Query("PlcProgram.Browse", Browse("var")));
            void Recheck()
            {
                if (Metadata(Query("PlcProgram.Browse", Browse("var"))) != original)
                    throw new InvalidDataException("CPU 符号类型、DB 编号、区、地址或只读属性变化。");
            }
            object Read() => ReadValue(original.Type, Query("PlcProgram.Read",
                new Json { ["var"] = symbol, ["mode"] = "simple" }));
            if (action == "web-write")
            {
                Read(); // Verify readback access before issuing any mutation.
                Recheck();
                Submit("PlcProgram.Write", new Json { ["var"] = symbol, ["mode"] = "simple", ["value"] = value }, () => {
                    Recheck();
                    if (!value.Equals(Read()))
                    {
                        audit("Readback=Mismatch");
                        throw new InvalidDataException("回读值不符。");
                    }
                });
                return;
            }
            for (int i = 0; i < count; i++)
            {
                if (i > 0) { Thread.Sleep(interval); Recheck(); }
                var observed = Read();
                Console.WriteLine($"Sample={i + 1} UTC={DateTime.UtcNow:O} Tag={Escape(symbol)} " +
                    $"Type={original.Type} Value={Format(observed)}");
            }
            audit("Samples=" + count);
        }

        private void Diagnostics(Json response, Action<string> audit)
        {
            long current = Id(response, "count_current"), max = Id(response, "count_max");
            object[] rows = response.TryGetValue("entries", out var raw) ? Rows(raw) : Array.Empty<object>();
            if (current > max || rows.Length > count || rows.Length > current)
                throw new InvalidDataException("CPU 诊断缓冲区条数不一致。");
            Console.WriteLine($"Current={current} Max={max} LastModified={Escape(Text(response, "last_modified"))} " +
                $"Language={Escape(Text(response, "language", true))}");
            foreach (var entry in rows.Select(Row))
            {
                string status = Text(entry, "status");
                if (!entry.TryGetValue("event", out var code) || status != "incoming" && status != "outgoing")
                    throw new InvalidDataException("CPU 诊断事件字段无效。");
                var e = Row(code);
                Console.WriteLine($"UTC={Escape(Text(entry, "timestamp"))} Status={status} " +
                    $"TextListId={Id(e, "textlist_id")} TextId={Id(e, "text_id")} ShortText={Escape(Text(entry, "short_text", true))}");
            }
            audit("Diagnostics=" + rows.Length);
        }
    }
}
