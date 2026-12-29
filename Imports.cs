using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using Siemens.Engineering.SW.OpcUa;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;

namespace OpennessDesk
{
    // Shared by the CLI and the loader. Parsing never opens a file or loads the Siemens SDK.
    internal static class ImportSyntax
    {
        internal static string WritePermission(string kind)
        {
            switch (kind)
            {
                case "block": case "scl": case "type": case "udt": case "tags": return "code-edit";
                case "ua": return "configure";
                default: throw new ArgumentException("输入类型没有对应的写入权限。");
            }
        }

        internal static string Extension(string kind) => kind == "scl" || kind == "udt" ? "." + kind : ".xml";

        internal static (string Kind, string RelativePath, string[] Parts, string Group, string Interface) Parse(string spec)
        {
            var fields = spec.Split(':');
            if (fields.Length < 2 || fields.Length > 3 ||
                !new[] { "scl", "udt", "block", "type", "tags", "ua" }.Contains(fields[0]))
                throw new ArgumentException("需要 类型:相对路径[:组名]，仅支持 scl、udt、block、type、tags、ua。");
            string group = null, server = null;
            if (fields[0] == "ua")
            {
                if (fields.Length != 3 || Parts(fields[2]).Length != 1)
                    throw new ArgumentException("请按 ua:相对路径.xml:接口名 指定一个现有 OPC UA 服务器接口。");
                server = fields[2];
            }
            else if (fields.Length == 3) group = string.Join("/", Parts(fields[2]));
            var parts = Parts(fields[1]);
            if (!string.Equals(Path.GetExtension(parts.Last()), Extension(fields[0]), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("文件类型不符，预期 " + Extension(fields[0]));
            return (fields[0], fields[1], parts, group, server);
        }

        internal static bool UnsafeChar(char c) => char.IsControl(c) ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format;

        internal static string[] RetireParts(string path)
        {
            var parts = Parts(path);
            if (!string.Equals(Path.GetExtension(parts.Last()), ".tsv", StringComparison.OrdinalIgnoreCase) ||
                parts.Any(s => Regex.IsMatch(s, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",
                    RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)))
                throw new ArgumentException("清单须为源文件根目录内的 .tsv 文件。");
            return parts;
        }

        private static string[] Parts(string path)
        {
            var parts = path.Split('/', '\\');
            if (parts.Any(s => string.IsNullOrWhiteSpace(s) || s.EndsWith(".") || s != s.Trim() ||
                s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || s.Any(UnsafeChar)))
                throw new ArgumentException("请使用目录内的相对路径或有效的组名。");
            return parts;
        }
    }

    // Capture the approved inputs once. A later edit cannot change the batch used for writeback.
    internal sealed class Imports
    {
        private sealed class Item
        {
            internal string Kind, Group, Name, Description, BlockSlot;
            internal byte[] Content;
            internal string Extension => ImportSyntax.Extension(Kind);
            internal string Category => Kind == "scl" ? "block" : Kind == "udt" ? "type" : Kind;
        }

        private readonly List<Item> items = new List<Item>();
        private Imports() { }
        internal int Count => items.Count;
        internal int TypeCount { get; private set; }
        internal RetirePlan Retirement { get; private set; }
        internal string Summary => Retirement?.Summary + (TypeCount == 0 ? "" :
            $"--compile-types  前 {TypeCount} 项类型单独提交事务，编译 PLC 类型组后再导入其余 {Count - TypeCount} 项。\r\n" +
            "中间不保存。写回原工程时，后续失败可能留下已提交的类型修改，无法整批回滚。\r\n") +
            string.Join(Environment.NewLine, items.Select(i => i.Description));

        internal static Imports Load(Request request, DirectoryInfo root)
        {
            var batch = Load(request.Sources, root, request.CompileTypes);
            batch.RequirePermissions(request);
            if (request.RetirePath != null)
            {
                var path = InputPath(root, ImportSyntax.RetireParts(request.RetirePath));
                using (var reader = new BinaryReader(File.OpenRead(path)))
                {
                    long length = reader.BaseStream.Length;
                    if (length > RetirePlan.MaxBytes) throw new InvalidDataException("退役清单超过 1 MiB。");
                    var raw = reader.ReadBytes((int)length);
                    if (raw.Length != length) throw new IOException("退役清单读取不完整。");
                    batch.Retirement = RetirePlan.Parse(request, raw,
                        batch.items.Where(i => i.Category == "block" || i.Category == "type").Select(i => i.Name));
                    if (batch.Retirement.HasTags && batch.items.Any(i => i.Kind == "tags"))
                        throw new InvalidDataException("包含单个标签退役的操作不能同时导入变量表。");
                    foreach (var item in batch.items.Where(i => i.BlockSlot != null))
                        if (batch.Retirement.Rows.Any(r => r.Slot == item.BlockSlot))
                            throw new InvalidDataException("导入 XML 与退役块编号冲突 " + item.BlockSlot);
                }
            }
            return batch;
        }

        // Check the materialized batch, including mixed imports, at the write
        // boundary as well as when capturing the CLI request.
        internal void RequirePermissions(Request request)
        {
            bool direct = request.Command == "import";
            if (Count != request.Sources.Length ||
                !items.Select(i => i.Kind).SequenceEqual(request.Sources.Select(s => ImportSyntax.Parse(s).Kind)) ||
                (Count > 0 && !direct && !request.Includes("copy-edit")) ||
                ((request.Command == "apply" || direct) && items.Any(i => !request.Includes(ImportSyntax.WritePermission(i.Kind)))))
                throw new UnauthorizedAccessException("导入内容与已核对的修改权限不符。");
        }

        internal static string InputPath(DirectoryInfo root, string[] parts)
        {
            string path = root.FullName;
            Paths.RejectLink(path);
            foreach (string part in parts)
            {
                path = Path.Combine(path, part);
                RejectLink(path);
            }
            return path;
        }

        internal static Imports Load(string[] specs, DirectoryInfo sourceRoot, bool compileTypes = false)
        {
            var batch = new Imports();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var spec in specs)
            {
                var input = ImportSyntax.Parse(spec);
                var item = new Item { Kind = input.Kind, Group = input.Group, Name = input.Interface };
                var raw = File.ReadAllBytes(InputPath(sourceRoot, input.Parts));
                item.Content = raw;
                item.Name = item.Extension == ".xml" ? XmlTarget(item) : SourceTarget(item);
                if (string.IsNullOrWhiteSpace(item.Name) || item.Name.Any(ImportSyntax.UnsafeChar) ||
                    !names.Add(item.Category + ":" + item.Name))
                    throw new InvalidDataException("对象名缺失、无效或重复 " + input.RelativePath);
                string target = item.Kind == "ua" ? "OPC UA" : item.Group ?? "保留原组，新增放根组";
                using (var sha = SHA256.Create())
                    item.Description = $"{item.Kind} {input.RelativePath} → {item.Name}（{target}）\r\n" +
                        "SHA-256 " + BitConverter.ToString(sha.ComputeHash(raw)).Replace("-", "");
                batch.items.Add(item);
            }
            if (compileTypes)
            {
                batch.TypeCount = batch.items.TakeWhile(i => i.Category == "type").Count();
                if (batch.TypeCount == 0 || batch.TypeCount == batch.Count ||
                    batch.items.Skip(batch.TypeCount).Any(i => i.Category == "type"))
                    throw new ArgumentException("--compile-types 要求先列全部 udt/type，再列至少一项其他输入。工具不会自动重排清单。");
            }
            return batch;
        }

        private static void RejectLink(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("输入路径包含链接或重解析点。");
        }

        private static string SourceTarget(Item item)
        {
            var utf8 = new UTF8Encoding(true, true);
            var source = utf8.GetString(item.Content).TrimStart('\uFEFF');
            var declarations = Regex.Matches(source,
                @"(?im)^[ \t]*(TYPE|FUNCTION_BLOCK|FUNCTION|DATA_BLOCK|ORGANIZATION_BLOCK)\b[ \t]*""([^""\r\n]+)""",
                RegexOptions.CultureInvariant);
            if (declarations.Count != 1 ||
                (item.Kind == "udt") != declarations[0].Groups[1].Value.Equals("TYPE", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("每份 UTF-8 源文件应声明一个带双引号名称的对应对象。");
            // STEP 7 uses the BOM to detect UTF-8 in external sources.
            item.Content = utf8.GetPreamble().Concat(utf8.GetBytes(source)).ToArray();
            return declarations[0].Groups[2].Value;
        }

        private static string XmlTarget(Item item)
        {
            XElement root;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using (var stream = new MemoryStream(item.Content))
            using (var reader = XmlReader.Create(stream, settings))
                root = XDocument.Load(reader).Root;
            XNamespace ua = "http://opcfoundation.org/UA/2011/03/UANodeSet.xsd";
            if (item.Kind == "ua")
            {
                // Validate the envelope here. The STEP 7 importer validates the complete model on the trial copy.
                var namespaces = root.Elements(ua + "NamespaceUris").ToArray();
                var kinds = new[] { "UAObject", "UAObjectType", "UAVariable", "UAVariableType", "UAMethod",
                    "UAReferenceType", "UADataType", "UAView" };
                var nodes = root.Elements().Where(n => n.Name.Namespace == ua &&
                    n.Name.LocalName.StartsWith("UA", StringComparison.Ordinal)).ToArray();
                if (root.Name != ua + "UANodeSet" || namespaces.Length != 1 ||
                    !namespaces[0].Elements(ua + "Uri").Any() ||
                    namespaces[0].Elements().Any(e => e.Name != ua + "Uri" ||
                        !Uri.TryCreate(e.Value, UriKind.Absolute, out _)) ||
                    nodes.Length == 0 || nodes.Select(n => (string)n.Attribute("NodeId")).Distinct().Count() != nodes.Length ||
                    nodes.Any(n => !kinds.Contains(n.Name.LocalName) || string.IsNullOrWhiteSpace((string)n.Attribute("NodeId")) ||
                        string.IsNullOrWhiteSpace((string)n.Attribute("BrowseName"))))
                    throw new InvalidDataException("OPC UA NodeSet 缺少有效的命名空间、节点标识或浏览名称。");
                return item.Name;
            }
            if (root.Name == "Document")
            {
                var element = root.Elements().Single(e => e.Name != "Engineering" && e.Name != "DocumentInfo");
                string name = element.Name.ToString();
                if (item.Kind == "block" && name.StartsWith("SW.Blocks.", StringComparison.Ordinal) &&
                    int.TryParse((string)element.Element("AttributeList")?.Element("Number"),
                        System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int number))
                    item.BlockSlot = RetirePlan.NumberSlot(name.Substring("SW.Blocks.".Length),
                        number.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if ((item.Kind == "block" && name.StartsWith("SW.Blocks.", StringComparison.Ordinal)) ||
                    (item.Kind == "type" && name == "SW.Types.PlcStruct") ||
                    (item.Kind == "tags" && name == "SW.Tags.PlcTagTable"))
                    return (string)element.Element("AttributeList")?.Element("Name");
            }
            throw new InvalidDataException("XML 对象与指定类型不符。");
        }

        internal void Apply(PlcSoftware sw, DirectoryInfo staging, int start, int end, ImportRun run, Action guard = null)
        {
            RejectLink(staging.FullName);
            var before = BlockIdentities(sw.BlockGroup);
            for (int index = start; index < end; index++)
            {
                guard?.Invoke();
                var item = items[index];
                run.Item(index + 1, Count, item.Kind, item.Name);
                var file = new FileInfo(Path.Combine(staging.FullName, (index + 1).ToString("D3") + item.Extension));
                using (var output = file.Open(FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    output.Write(item.Content, 0, item.Content.Length);
                // Keep a read lease through TIA's import. A write handle would block its read-only open.
                RejectLink(file.FullName);
                using (file.OpenRead())
                {
                    if (!File.ReadAllBytes(file.FullName).SequenceEqual(item.Content))
                        throw new IOException("暂存输入发生变化 " + item.Name);
                    Console.WriteLine($"IMPORT {item.Kind} {item.Name}  Item={index + 1}/{Count}");
                    if (Import(sw, item, file) != item.Name)
                        throw new InvalidOperationException("导入对象名不符 " + item.Name);
                }
            }
            // Openness proxies reflect live changes. Compare captured values, including blocks
            // not listed in the request, so a colliding XML number cannot displace another block.
            run.Stage = "BlockIdentities";
            var after = BlockIdentities(sw.BlockGroup);
            foreach (var original in before)
                if (!after.TryGetValue(original.Key, out var identity) || identity != original.Value)
                    throw new InvalidOperationException(
                        $"已有块被移除、改名、改类型或改号，取消导入 {original.Key} ({original.Value})");
        }

        private static Dictionary<string, string> BlockIdentities(PlcBlockGroup root)
        {
            IEnumerable<PlcBlock> Walk(PlcBlockGroup group) =>
                group.Blocks.Concat(group.Groups.SelectMany(Walk));
            return Walk(root).ToDictionary(b => b.Name, b => b.GetType().Name + "#" + b.Number,
                StringComparer.Ordinal);
        }

        private static T Group<T>(T root, Item item, Func<T, IEnumerable<T>> children,
            Func<T, string> name, Func<T, bool> contains) where T : class
        {
            IEnumerable<T> Walk(T group)
            {
                yield return group;
                foreach (var child in children(group).SelectMany(Walk)) yield return child;
            }
            var current = Walk(root).SingleOrDefault(contains);
            if (item.Group == null) return current ?? root;
            var target = root;
            foreach (var part in item.Group.Split('/'))
                target = children(target).SingleOrDefault(g => name(g) == part)
                    ?? throw new InvalidOperationException("找不到目标组 " + item.Group);
            if (current != null && !contains(target))
                throw new InvalidOperationException("导入不移动已有对象，原组与指定组不同 " + item.Name);
            return target;
        }

        private static string Import(PlcSoftware sw, Item item, FileInfo file)
        {
            if (item.Kind == "ua")
            {
                var api = sw.GetService<OpcUaProvider>().CommunicationGroup.ServerInterfaceGroup
                    .ServerInterfaces.Single(i => i.Name == item.Name);
                bool enabled = api.Enabled;
                api.Import(file);
                if (api.Enabled != enabled) throw new InvalidOperationException("接口启用状态改变 " + item.Name);
                return api.Name;
            }
            if (item.Kind == "tags")
            {
                var group = Group<PlcTagTableGroup>(sw.TagTableGroup, item, g => g.Groups,
                    g => g.Name, g => g.TagTables.Find(item.Name) != null);
                return group.TagTables.Import(file, ImportOptions.Override).Single().Name;
            }
            object destination;
            if (item.Category == "type")
            {
                var group = Group<PlcTypeGroup>(sw.TypeGroup, item, g => g.Groups,
                    g => g.Name, g => g.Types.Find(item.Name) != null);
                if (item.Kind == "type") return group.Types.Import(file, ImportOptions.Override).Single().Name;
                destination = group;
            }
            else
            {
                var group = Group<PlcBlockGroup>(sw.BlockGroup, item, g => g.Groups,
                    g => g.Name, g => g.Blocks.Find(item.Name) != null);
                if (item.Kind == "block") return group.Blocks.Import(file, ImportOptions.Override).Single().Name;
                destination = group;
            }
            var src = sw.ExternalSourceGroup.ExternalSources.CreateFromFile(
                "Import_" + Guid.NewGuid().ToString("N") + file.Extension, file.FullName);
            bool generatedOk = false;
            try
            {
                var result = destination is PlcBlockUserGroup bg ? src.GenerateBlocksFromSource(bg, GenerateBlockOption.None)
                    : destination is PlcTypeUserGroup tg ? src.GenerateBlocksFromSource(tg, GenerateBlockOption.None)
                    : src.GenerateBlocksFromSource(GenerateBlockOption.None);
                var generated = result.Single();
                string name = item.Kind == "udt" ? ((PlcType)generated).Name : ((PlcBlock)generated).Name;
                generatedOk = true;
                return name;
            }
            finally
            {
                try { src.Delete(); }
                catch (Exception cleanup) when (!generatedOk)
                {
                    ImportRun.Warn("外部源清理也失败，请检查事务结果。" + cleanup.GetType().Name);
                }
            }
        }
    }
}
