using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OpennessDesk
{
    // A four-column selection is never executable. The user's six-column file binds
    // every block to its fingerprint and exact incoming edges, in deletion order.
    internal sealed class RetirePlan
    {
        internal const int MaxBytes = 1024 * 1024;
        internal const string Selection = "PLC\tKind\tNumber\tName";
        internal const string Header = Selection + "\tIdentitySHA256\tReferencedBy";
        internal sealed class Row
        {
            internal readonly string Key, Slot, Name, Identity, Callers;
            internal Row(string[] fields)
            {
                Key = fields[1] + "#" + fields[2];
                Slot = NumberSlot(fields[1], fields[2]);
                Name = fields[3];
                Identity = fields.ElementAtOrDefault(4);
                Callers = fields.ElementAtOrDefault(5);
            }
            internal string Line(string plc, string identity, string callers) =>
                string.Join("\t", plc, Key.Replace('#', '\t'), Name, identity, callers);
        }

        internal readonly string Plc, Path, Hash;
        internal readonly bool Review;
        internal readonly IReadOnlyList<Row> Rows;
        private RetirePlan(Request request, byte[] raw, List<Row> rows)
        {
            Plc = request.PlcName;
            Path = request.RetirePath;
            Review = request.ReviewRetire;
            Rows = rows.AsReadOnly();
            Hash = Digest(raw);
        }

        internal string Summary =>
            (Review ? "--review-retire  仅在副本预审，不删除、不下载。" :
                "--retire  仅在新还原的副本按以下顺序删除。OB 对应事件处理和实例数据将被移除。原工程不写回。") +
            $"\r\nPLC={Plc}  {Path}  共 {Rows.Count} 块  SHA-256 {Hash}\r\n" +
            string.Join("\r\n", Rows.Select((r, i) => $"{i + 1}. {r.Key}  {r.Name}" +
                (Review ? "" : $"  ReferencedBy={r.Callers}\r\nIdentitySHA256={r.Identity}"))) + "\r\n";

        internal static string Digest(byte[] raw)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(raw)).Replace("-", "");
        }

        // Global, array and instance DBs share the DB number space.
        internal static string NumberSlot(string kind, string number) =>
            (kind.EndsWith("DB", StringComparison.Ordinal) ? "DB" : kind) + "#" + number;

        private static bool Valid(string name) =>
            !string.IsNullOrWhiteSpace(name) && name == name.Trim() && !name.Any(ImportSyntax.UnsafeChar) &&
            name.IndexOfAny(new[] { '*', '?', '\u2028', '\u2029' }) < 0;

        internal static RetirePlan Parse(Request request, byte[] raw, IEnumerable<string> imports)
        {
            string text;
            try { text = new UTF8Encoding(false, true).GetString(raw); }
            catch (DecoderFallbackException e) { throw new InvalidDataException("退役清单须使用 UTF-8。", e); }
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            text = text.Replace("\r\n", "\n");
            if (text.EndsWith("\n", StringComparison.Ordinal)) text = text.Substring(0, text.Length - 1);
            string[] lines = text.Split('\n');
            bool review = request.ReviewRetire;
            if (lines.Length < 2 || lines[0] != (review ? Selection : Header))
                throw new InvalidDataException("退役清单为空或表头不符。需要 " + (review ? Selection : Header));
            var rows = new List<Row>();
            var names = new HashSet<string>(imports, StringComparer.OrdinalIgnoreCase);
            var order = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 1; i < lines.Length; i++)
            {
                var fields = lines[i].Split('\t');
                InvalidDataException Error(string detail) => new InvalidDataException($"退役清单第 {i + 1} 行，{detail}");
                if (fields.Length != (review ? 4 : 6) || !Valid(fields[0]) || fields[0] != request.PlcName)
                    throw Error("列数或 PLC 不符。");
                if ((fields[1] != "OB" && fields[1] != "InstanceDB" && fields[1] != "FB") ||
                    !int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out int number) ||
                    number <= 0 || fields[2] != number.ToString(CultureInfo.InvariantCulture))
                    throw Error("仅支持 OB、InstanceDB、FB 和正整数块号。");
                var row = new Row(fields);
                if (!Valid(row.Name) || !names.Add(row.Name) || order.ContainsKey(row.Key))
                    throw Error("块名无效、名号重复或与导入冲突。");
                if (!review)
                {
                    if (!Regex.IsMatch(row.Identity, @"\A[A-F0-9]{64}\z"))
                        throw Error("IdentitySHA256 必须是 64 位大写十六进制。");
                    int previous = 0;
                    if (row.Callers != "-")
                        foreach (var caller in row.Callers.Split(','))
                        {
                            if (!order.TryGetValue(caller, out int index) || index <= previous)
                                throw Error("ReferencedBy 应按清单顺序列出先前的引用方，不得重复、自引或前向引用。");
                            previous = index;
                        }
                }
                order.Add(row.Key, i);
                rows.Add(row);
            }
            return new RetirePlan(request, raw, rows);
        }

        internal void RequireScope(Request req, TrialCopy copy, string plc)
        {
            bool allowedMode = Review ? req.Command == "trial" && !req.Includes("retire") :
                (req.Command == "trial" || req.TrialDownload) && req.Includes("retire");
            if (copy == null || plc != Plc || req.PlcName != Plc || req.RetirePath != Path ||
                req.ReviewRetire != Review || !req.Includes("trial") || !req.Includes("archive") ||
                !allowedMode)
                throw new UnauthorizedAccessException("退役只允许在指定 PLC 的本次还原副本上按获准模式执行。");
        }
    }
}
