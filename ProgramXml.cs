using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Types;

namespace OpennessDesk
{
    internal sealed partial class ProgramOps
    {
        // Only edit the selected PLC object's own export. Never accept a
        // caller-provided replacement document in a move or initial-value edit.
        internal XElement Payload(XDocument doc)
        {
            string[] parts = target.Split(':');
            var root = doc.Root;
            var children = root?.Elements().Where(e => e.Name != "Engineering" && e.Name != "DocumentInfo").ToArray();
            string tag = kind == "UDT" ? "SW.Types.PlcStruct" : "SW.Blocks." + kind;
            if (root == null || root.Name != "Document" || children.Length != 1 || children[0].Name != tag)
                throw new InvalidDataException("导出对象种类或数量不符。");
            var attrs = children[0].Elements("AttributeList").Single();
            if (attrs.Elements("Name").Single().Value != parts.Last() ||
                (kind != "UDT" && attrs.Elements("Number").Single().Value != parts[1]))
                throw new InvalidDataException("导出对象名称或编号不符。");
            return children[0];
        }

        internal void SetStart(XDocument doc)
        {
            if (action != "db-start" || kind != "GlobalDB") throw new InvalidOperationException();
            XNamespace ns = "http://www.siemens.com/automation/Openness/SW/Interface/v5";
            var sections = Payload(doc).Elements("AttributeList").Single().Elements("Interface").Single()
                .Elements(ns + "Sections").Single();
            var parent = sections.Elements(ns + "Section").Single(e => (string)e.Attribute("Name") == "Static");
            foreach (var part in values[0].Split('/'))
            {
                var candidates = parent.Elements(ns + "Member").Where(n => (string)n.Attribute("Name") == part).ToArray();
                if (candidates.Length != 1) throw new InvalidDataException("成员不存在或不唯一 " + part);
                parent = candidates[0];
            }
            if (parent.Elements(ns + "Member").Any() || parent.Elements(ns + "Sections").Any() ||
                parent.Elements(ns + "Subelement").Any() || !parent.Attributes("Datatype").Any())
                throw new InvalidDataException("请指定含数据类型的叶成员。");
            var current = parent.Elements(ns + "StartValue").ToArray();
            if (current.Length == 0)
                parent.Add(new XElement(ns + "StartValue", values[1]));
            else if (current.Length == 1 && !current[0].HasElements)
                current[0].Value = values[1];
            else throw new InvalidDataException("起始值不是单一标量。");
        }

        private static XDocument ReadXml(FileInfo file)
        {
            Paths.RejectLink(file.FullName);
            using (var reader = XmlReader.Create(file.FullName, new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            {
                var doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
                doc.DescendantNodes().OfType<XText>().Where(t => t.Parent != null && t.Parent.HasElements &&
                    string.IsNullOrWhiteSpace(t.Value) && t.Parent.Nodes().OfType<XText>().All(n => string.IsNullOrWhiteSpace(n.Value)))
                    .ToList().ForEach(t => t.Remove());
                return doc;
            }
        }

        private void Reimport(PlcSoftware plc, object obj, Action guard, Action<string> report)
        {
            bool move = action == "move-recreate";
            var block = obj as PlcBlock;
            var type = obj as PlcType;
            var groups = move && block != null ? Group<PlcBlockGroup>(plc.BlockGroup, folder,
                g => g.Groups, g => g.Name) : block?.Parent as PlcBlockGroup;
            var types = type == null ? null : Group<PlcTypeGroup>(plc.TypeGroup, folder, g => g.Groups, g => g.Name);
            if (block != null && (groups == null || move == groups.Blocks.Contains(block)) ||
                type != null && (!move || types.Types.Contains(type)))
                throw new InvalidDataException("无法核实源组或目标组未改变。");
            var dir = Paths.NewFolder(Portal.OutputRoot("Imports").FullName, Guid.NewGuid().ToString("N"));
            FileInfo FileAt(string part) => new FileInfo(Path.Combine(dir.FullName, part + ".xml"));
            var before = FileAt("Before");
            var input = FileAt("Input");
            var after = FileAt("After");
            guard();
            if (type != null) type.Export(before, ExportOptions.WithDefaults);
            else block.Export(before, ExportOptions.WithDefaults);
            var expected = ReadXml(before);
            Payload(expected);
            if (!move) SetStart(expected);
            using (var output = input.Open(FileMode.CreateNew, FileAccess.Write, FileShare.None))
                expected.Save(output, SaveOptions.DisableFormatting);
            report("BeforeXml=" + before.FullName + " SHA256=" + Paths.Hash(before.FullName));
            Paths.RejectLink(input.FullName);
            using (input.OpenRead())
            {
                if (!XNode.DeepEquals(expected.Root, ReadXml(input).Root))
                    throw new InvalidDataException("暂存对象已改变。");
                if (move)
                {
                    // Explicit recreation, never silently used as a fallback for
                    // rename, attribute editing, failed imports or group changes.
                    guard();
                    selection.Execute(plc, guard, report);
                }
                guard();
                if (type != null) types.Types.Import(input, ImportOptions.None).Single();
                else groups.Blocks.Import(input, move ? ImportOptions.None : ImportOptions.Override).Single();
            }
            // Resolve again, checking number, kind, exact name and group. Compare
            // the entire exported payload, excluding the document envelope only.
            selection.Visit(plc, guard, (id, created) => {
                if (created is PlcType t && types != null && types.Types.Contains(t))
                    t.Export(after, ExportOptions.WithDefaults);
                else if (created is PlcBlock b && groups != null && groups.Blocks.Contains(b))
                    b.Export(after, ExportOptions.WithDefaults);
                else throw new InvalidDataException("导入返回的所属组不匹配。");
            });
            if (!XNode.DeepEquals(Payload(expected), Payload(ReadXml(after))))
                throw new InvalidDataException("导入后的 XML 与本次请求不符，拒绝提交。");
            report("VerifiedXml=" + after.FullName + " SHA256=" + Paths.Hash(after.FullName));
        }
    }
}
