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
    // Both selection formats are non-executable. Keep the original block format
    // and bind proven local instance projections to a separate evidence column.
    internal sealed class RetirePlan
    {
        internal const int MaxBytes = 1024 * 1024;
        internal const string Selection = "PLC\tKind\tNumber\tName";
        internal const string Header = Selection + "\tIdentitySHA256\tReferencedBy";
        internal const string ExtendedSelection = Selection + "\tTable\tDataType\tAddress";
        internal const string ExtendedHeader = ExtendedSelection + "\tIdentitySHA256\tReferencedBy\tOwnerReadsSHA256";
        internal const string DeclarationHeader = ExtendedHeader + "\tDeclarationSHA256";
        internal sealed class Row
        {
            internal readonly string Kind, Key, Slot, Name, Identity, Callers, Table, DataType, Address, OwnerReads, DeclarationDigest;
            private readonly string prefix;
            internal Row(string[] fields, bool extended)
            {
                Kind = fields[1];
                Name = fields[3];
                if (extended && Kind == "Tag")
                {
                    Table = fields[4];
                    DataType = fields[5];
                    Address = fields[6];
                }
                Key = Kind == "UDT" ? TypeKey(Name) : Kind + "#" + (Address ?? fields[2]);
                Slot = Kind == "Tag" || Kind == "UDT" ? Key : NumberSlot(Kind, fields[2]);
                int count = extended ? 7 : 4;
                prefix = string.Join("\t", fields.Take(count));
                Identity = fields.ElementAtOrDefault(count);
                Callers = fields.ElementAtOrDefault(count + 1);
                OwnerReads = fields.ElementAtOrDefault(count + 2);
                DeclarationDigest = fields.ElementAtOrDefault(count + 3);
            }
            internal string Line(string identity, string callers, string ownerReads, bool promote = false, string declarations = null) =>
                prefix + (promote ? "\t-\t-\t-" : "") + "\t" + identity + "\t" + callers +
                (ownerReads == null ? "" : "\t" + ownerReads) + (declarations == null ? "" : "\t" + declarations);
        }

        internal readonly string Plc, Path, Hash;
        internal readonly bool Review, Extended, Cleanup;
        internal bool HasTags => Rows.Any(r => r.Kind == "Tag");
        internal bool HasTypes => Rows.Any(r => r.Kind == "UDT");
        private readonly byte[] manifest;
        internal readonly IReadOnlyList<Row> Rows;
        private RetirePlan(Request request, byte[] raw, List<Row> rows, bool extended)
        {
            Plc = request.PlcName;
            Path = request.RetirePath;
            Review = request.ReviewRetire;
            Extended = extended;
            Cleanup = request.Cleanup;
            Rows = rows.AsReadOnly();
            manifest = (byte[])raw.Clone();
            Hash = Digest(manifest);
        }

        internal void SaveEvidence(DirectoryInfo folder)
        {
            Paths.RejectLink(folder.FullName);
            var file = System.IO.Path.Combine(folder.FullName, "CleanupManifest.tsv");
            using (var stream = File.Open(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(manifest, 0, manifest.Length);
            if (Paths.Hash(file) != Hash) throw new IOException("清理清单存档核验失败。");
        }

        internal FileStream PinCleanup(DirectoryInfo root)
        {
            if (!Cleanup || Review) throw new UnauthorizedAccessException("未获准清理。");
            string path = Imports.InputPath(root, ImportSyntax.RetireParts(Path));
            var file = File.OpenRead(path);
            try
            {
                if (file.Length != manifest.Length || Paths.Hash(path) != Hash)
                    throw new IOException("源目录内的清理清单发生变化，须重新核对。");
                return file;
            }
            catch { file.Dispose(); throw; }
        }

        internal string Summary =>
            (Review ? "--review-retire  仅在副本预审，不删除、不下载。" : Cleanup ?
                "清理原工程并保存。先归档并在副本实删、编译、保存和重开验证。随后在离线原工程删除以下对象。禁止下载。提交后失败不会自动还原。" :
                "--retire  仅在新还原的副本按以下顺序删除。原工程不写回。") +
            (Review ? "" : "\r\n删除会移除清单中 OB 的事件处理、DB 数据和类型定义。请核对使用方及工具无法检测的外部访问。") +
            $"\r\nPLC={Plc}  {Path}  共 {Rows.Count} 项  SHA-256 {Hash}\r\n" +
            string.Join("\r\n", Rows.Select((r, i) => $"{i + 1}. {r.Key}  {r.Name}" +
                (r.Kind == "Tag" ? $"  Table={r.Table} DataType={r.DataType} Address={r.Address}" : "") +
                (Review ? "" : $"  ReferencedBy={r.Callers}\r\nIdentitySHA256={r.Identity}" +
                    (Extended ? "  OwnerReadsSHA256=" + r.OwnerReads : "") +
                    (r.DeclarationDigest == null ? "" : "  DeclarationSHA256=" + r.DeclarationDigest)))) + "\r\n";

        internal static string Digest(byte[] raw)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(raw)).Replace("-", "");
        }

        // Global, array and instance DBs share the DB number space.
        internal static string NumberSlot(string kind, string number) =>
            (kind.EndsWith("DB", StringComparison.Ordinal) ? "DB" : kind) + "#" + number;

        // A PLC type has no block number. Escape delimiters in ReferencedBy,
        // including '%' itself. Accept only the canonical key of a prior row.
        internal static string TypeKey(string name) => "UDT#" + Uri.EscapeDataString(name);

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
            bool declarations = !review && lines[0] == DeclarationHeader;
            bool extended = declarations || lines[0] == (review ? ExtendedSelection : ExtendedHeader);
            if (lines.Length < 2 || (!extended && lines[0] != (review ? Selection : Header)))
                throw new InvalidDataException("退役清单为空或表头不符。需要 " + (review ? Selection : Header) +
                    " 或 " + (review ? ExtendedSelection : ExtendedHeader + " 或 " + DeclarationHeader));
            var rows = new List<Row>();
            var names = new HashSet<string>(imports, StringComparer.OrdinalIgnoreCase);
            var slots = new HashSet<string>(StringComparer.Ordinal);
            var order = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 1; i < lines.Length; i++)
            {
                var fields = lines[i].Split('\t');
                InvalidDataException Error(string detail) => new InvalidDataException($"退役清单第 {i + 1} 行，{detail}");
                if (fields.Length != (declarations ? 11 : extended ? (review ? 7 : 10) : (review ? 4 : 6)) ||
                    !Valid(fields[0]) || fields[0] != request.PlcName)
                    throw Error("列数或 PLC 不符。");
                if (!Valid(fields[3]) || (fields[1] == "UDT" && (fields[3] == "-" || fields[3].Length > 1024)))
                    throw Error("对象名无效。");
                var row = new Row(fields, extended);
                if (row.Kind == "Tag" && extended)
                {
                    if (fields[2] != "-" || row.Table.Contains("\\") ||
                        row.Table.Split('/').Any(s => !Valid(s) || s == "." || s == ".." || s == "-"))
                        throw Error("标签的 Number 填 -，Table 填相对表路径。");
                    try { RetireTagRules.ValidateAddress(row.DataType, row.Address); }
                    catch (InvalidDataException e) { throw Error(e.Message); }
                }
                else if (extended && fields.Skip(4).Take(3).Any(v => v != "-"))
                    throw Error("块和 UDT 的 Table、DataType、Address 均填 -。");
                else if (row.Kind == "UDT")
                {
                    if (fields[2] != "-") throw Error("UDT 没有块号，Number 填 -。");
                }
                else if ((row.Kind != "OB" && row.Kind != "InstanceDB" && row.Kind != "GlobalDB" &&
                    row.Kind != "FB" && row.Kind != "FC") ||
                    !int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out int number) ||
                    number <= 0 || fields[2] != number.ToString(CultureInfo.InvariantCulture))
                    throw Error("仅支持正整数编号的 OB、InstanceDB、GlobalDB、FB、FC，无编号 UDT 或扩展格式的 Tag。");
                if (!names.Add(row.Name) || !slots.Add(row.Slot))
                    throw Error("对象名称或编号重复，或与导入冲突。");
                if (!review)
                {
                    if (!Regex.IsMatch(row.Identity, @"\A[A-F0-9]{64}\z"))
                        throw Error("IdentitySHA256 必须是 64 位大写十六进制。");
                    if (extended && row.OwnerReads != "-" &&
                        (row.Kind != "InstanceDB" || !Regex.IsMatch(row.OwnerReads, @"\A[A-F0-9]{64}\z")))
                        throw Error("仅实例 DB 可填写 OwnerReadsSHA256 摘要，其余填 -。");
                    if (declarations && row.DeclarationDigest != "-" &&
                        (row.Kind == "Tag" || !Regex.IsMatch(row.DeclarationDigest, @"\A[A-F0-9]{64}\z")))
                        throw Error("声明证据 DeclarationSHA256 应为 64 位大写十六进制，无声明或标签填 -。");
                    if (row.Kind == "Tag" && row.Callers != "-") throw Error("只允许清理无引用标签。");
                    int previous = 0;
                    if (row.Callers != "-")
                        foreach (var caller in row.Callers.Split(','))
                        {
                            if (caller.StartsWith("Tag#", StringComparison.Ordinal) ||
                                !order.TryGetValue(caller, out int index) || index <= previous)
                                throw Error("ReferencedBy 应按清单顺序列出先前的引用方，不得重复、自引或前向引用。");
                            previous = index;
                        }
                }
                order.Add(row.Key, i);
                rows.Add(row);
            }
            if (declarations && rows.All(r => r.DeclarationDigest == "-"))
                throw new InvalidDataException("声明受审表缺少声明摘要，请重新预审。");
            return new RetirePlan(request, raw, rows, extended);
        }

        internal void RequireCleanup(Request req, string plc)
        {
            if (!Cleanup || Review || !req.Cleanup || req.ReviewRetire || req.RetirePath != Path ||
                plc != Plc || req.PlcName != Plc || req.Download || req.CompileTypes || req.Sources.Length != 0 ||
                !req.Deletes || !new[] { "code-edit", "copy-edit", "trial", "compile", "archive", "save" }.All(req.Includes))
                throw new UnauthorizedAccessException("原工程清理范围或代码修改权限不符。");
        }

        internal void RequireScope(Request req, TrialCopy copy, string plc)
        {
            if (Cleanup) RequireCleanup(req, plc);
            bool allowedMode = Cleanup || (Review ? req.Command == "trial" && !req.Deletes :
                (req.Command == "trial" || req.TrialDownload) && req.Deletes && req.Includes("copy-edit"));
            if (copy == null || plc != Plc || req.PlcName != Plc || req.RetirePath != Path ||
                req.ReviewRetire != Review || !req.Includes("trial") || !req.Includes("archive") ||
                !allowedMode)
                throw new UnauthorizedAccessException("退役只允许在指定 PLC 的本次还原副本上按获准模式执行。");
        }
    }
}
