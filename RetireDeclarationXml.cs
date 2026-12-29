using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace OpennessDesk
{
    // Evidence for a type declaration, never for an executable read or write.
    // The caller resolves the PLC proxies and pins their native fingerprints.
    internal sealed class RetireDeclarationXml
    {
        private static readonly XNamespace Iface = "http://www.siemens.com/automation/Openness/SW/Interface/v5";
        private static readonly Regex NamedType = new Regex(
            @"\A(?:Array\[(?<lo>-?[0-9]{1,10})\.\.(?<hi>-?[0-9]{1,10})\] of )?""(?<name>[^"".\r\n]+)""\z",
            RegexOptions.CultureInvariant);
        private readonly RetireBlock block;
        private readonly XElement sections;

        private RetireDeclarationXml(RetireBlock block, XElement sections)
        {
            this.block = block;
            this.sections = sections;
        }

        private static InvalidDataException Missing(string detail) =>
            new InvalidDataException("无法核实 UDT 成员声明，" + detail);

        private static XElement One(XElement parent, XName name)
        {
            var found = parent.Elements().Where(e => e.Name.LocalName == name.LocalName).Take(2).ToArray();
            if (found.Length != 1 || found[0].Name != name)
                throw Missing("XML 节点缺失、重复或版本不符 " + name.LocalName);
            return found[0];
        }

        private static string Value(XElement parent, string name)
        {
            var element = One(parent, name);
            if (element.HasElements) throw Missing("XML 属性不明确 " + name);
            return element.Value;
        }

        internal static RetireDeclarationXml Load(RetireBlock expected, Stream xml)
        {
            if (expected == null || string.IsNullOrWhiteSpace(expected.Identity) || string.IsNullOrWhiteSpace(expected.Name))
                throw Missing("缺少对象身份或指纹");
            if (xml == null || !xml.CanRead) throw Missing("未取得可读的 V21 导出 " + expected.Key);
            var settings = new XmlReaderSettings { XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = 16 * 1024 * 1024 };
            XElement root;
            try
            {
                using (var reader = XmlReader.Create(xml, settings)) root = XDocument.Load(reader).Root;
            }
            catch (XmlException ex) { throw new InvalidDataException("UDT 声明证据 XML 不合法 " + expected.Key, ex); }
            if (root == null || root.Name != "Document" || (string)One(root, "Engineering").Attribute("version") != "V21" ||
                root.Elements().Count(e => e.Name.LocalName.StartsWith("SW.", StringComparison.Ordinal)) != 1)
                throw Missing("需要 V21 单对象导出 " + expected.Key);
            bool type = expected.Kind == "UDT";
            var obj = One(root, type ? "SW.Types.PlcStruct" : "SW.Blocks." + expected.Kind);
            var attrs = One(obj, "AttributeList");
            if (Value(attrs, "Name") != expected.Name ||
                (attrs.Elements("Namespace").Any() && Value(attrs, "Namespace") != ""))
                throw Missing("名称或命名空间不符 " + expected.Key);
            if (type)
            {
                if (attrs.Elements("Number").Any()) throw Missing("UDT 不应有块号");
            }
            else
            {
                if (expected.Kind + "#" + Value(attrs, "Number") != expected.Key)
                    throw Missing("块编号不符 " + expected.Key);
                string language = Value(attrs, "ProgrammingLanguage");
                bool db = expected.Kind == "InstanceDB" || expected.Kind == "GlobalDB";
                if (db ? language != "DB" : (expected.Kind != "FB" && expected.Kind != "FC") ||
                    !new[] { "SCL", "LAD", "FBD", "STL", "GRAPH", "FBD_IEC", "LAD_IEC" }.Contains(language))
                    throw Missing("不支持的声明来源或语言 " + expected.Key);
            }
            if (expected.Kind == "InstanceDB")
            {
                if (string.IsNullOrWhiteSpace(expected.InstanceOf) || Value(attrs, "InstanceOfName") != expected.InstanceOf ||
                    Value(attrs, "InstanceOfType") != "FB")
                    throw Missing("实例 DB 的 FB 归属不符 " + expected.Key);
            }
            else if (attrs.Elements("InstanceOfName").Any() || attrs.Elements("InstanceOfType").Any())
                throw Missing("非实例对象带有实例归属 " + expected.Key);
            var sections = One(One(attrs, "Interface"), Iface + "Sections");
            // Bound the recursive comparison of the paired instance/FB
            // subtree even if the export contains deeply nested metadata.
            if (sections.Descendants().Any(e => e.Ancestors().Skip(144).Any()))
                throw Missing("接口 XML 嵌套过深 " + expected.Key);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var section in sections.Elements())
            {
                string name = (string)section.Attribute("Name");
                if (section.Name != Iface + "Section" || string.IsNullOrWhiteSpace(name) || !names.Add(name) ||
                    (type && name != "None") || (expected.Kind == "GlobalDB" && name != "Static"))
                    throw Missing("接口分区不明确 " + expected.Key);
            }
            if (names.Count == 0) throw Missing("接口无分区 " + expected.Key);
            sections.Remove(); // Do not keep the FB's program in the evidence cache.
            return new RetireDeclarationXml(expected, sections);
        }

        private static string TypeName(string datatype)
        {
            if (datatype == null || datatype.Length > 2048) throw Missing("缺少明确的成员数据类型");
            var match = NamedType.Match(datatype);
            if (!match.Success) throw Missing("需要明确的带引号类型名或定长一维 UDT 数组 " + datatype);
            bool Bound(string key, out int value) =>
                int.TryParse(match.Groups[key].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value) &&
                value.ToString(CultureInfo.InvariantCulture) == match.Groups[key].Value;
            if (match.Groups["lo"].Success && (!Bound("lo", out int lo) || !Bound("hi", out int hi) || lo > hi))
                throw Missing("数组上下界不明确 " + datatype);
            return match.Groups["name"].Value;
        }

        private static XElement[] Members(XElement parent)
        {
            // V21 inlines a Struct directly, while an expanded named type
            // wraps its fields in Sections/Section[@Name='None'].
            var direct = parent.Elements(Iface + "Member").ToArray();
            if (parent.Name == Iface + "Section")
            {
                if (parent.Elements().Count() != direct.Length)
                    throw Missing("分区包含无法识别的成员节点");
                return direct;
            }
            if (parent.Elements().Any(e => e.Name.LocalName == "Member" && e.Name != Iface + "Member"))
                throw Missing("嵌套成员的接口版本不符");
            string datatype = (string)parent.Attribute("Datatype");
            if (parent.Elements().Any(e => e.Name.LocalName == "Sections"))
            {
                if (direct.Length != 0) throw Missing("成员展开同时出现两种结构");
                if (datatype != "Struct") TypeName(datatype);
                var scope = One(parent, Iface + "Sections");
                var section = One(scope, Iface + "Section");
                if (scope.Elements().Count() != 1 || (string)section.Attribute("Name") != "None")
                    throw Missing("嵌套类型分区不明确");
                return Members(section);
            }
            if (direct.Length != 0 && datatype != "Struct")
                throw Missing("成员展开不是已知的接口结构");
            return direct;
        }

        private static XElement Find(IEnumerable<XElement> members, string name)
        {
            var matches = members.Where(m => string.Equals((string)m.Attribute("Name"), name,
                StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length != 1 || (string)matches[0].Attribute("Name") != name)
                throw Missing("成员缺失、重名或大小写不符 " + name);
            return matches[0];
        }

        private XElement Top(string name, out string section)
        {
            var top = Find(sections.Elements().SelectMany(Members), name);
            section = (string)top.Parent.Attribute("Name");
            bool common = section == "Input" || section == "Output" || section == "InOut";
            bool allowed = block.Kind == "UDT" ? section == "None" :
                block.Kind == "GlobalDB" ? section == "Static" :
                block.Kind == "FC" ? common || section == "Temp" || section == "Return" :
                common || section == "Static" || (block.Kind == "FB" && section == "Temp");
            if (!allowed) throw Missing("不支持的声明分区 " + block.Key + " " + section);
            return top;
        }

        // Match ordered names and declared types recursively. Instance start
        // values, access flags and comments need not equal a type definition.
        private static void MatchLayout(XElement[] actual, XElement[] target, int depth)
        {
            if (depth > 32 || actual.Length != target.Length || (depth == 0 && actual.Length == 0))
                throw Missing("UDT 展开层级或字段数量不符");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < actual.Length; ++i)
            {
                string name = (string)actual[i].Attribute("Name");
                string type = (string)actual[i].Attribute("Datatype");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(type) || !names.Add(name) ||
                    name != (string)target[i].Attribute("Name") || type != (string)target[i].Attribute("Datatype"))
                    throw Missing("字段名称、顺序或数据类型与目标 UDT 不符 " + name);
                MatchLayout(Members(actual[i]), Members(target[i]), depth + 1);
            }
        }

        internal static string[] MemberParts(string memberPath)
        {
            if (string.IsNullOrWhiteSpace(memberPath) || memberPath.Length > 4096)
                throw Missing("缺少明确的相对成员路径");
            var path = memberPath.Split('.');
            if (path.Length > 32 || path.Any(s => !Regex.IsMatch(s, @"\A[\p{L}_][\p{L}\p{Nd}_]*\z")))
                throw Missing("需要明确的相对成员路径，不接受下标或动态访问");
            return path;
        }

        internal string Prove(string memberPath, RetireBlock udt, RetireDeclarationXml owner, RetireDeclarationXml target,
            Func<string, RetireDeclarationXml> resolve = null)
        {
            if (udt == null || udt.Kind != "UDT" || target == null || target.block.Kind != "UDT" ||
                target.block.Key != udt.Key || target.block.Name != udt.Name || target.block.Group != udt.Group ||
                target.block.Identity != udt.Identity)
                throw Missing("目标 PlcStruct XML、分组或身份指纹不符");
            var path = MemberParts(memberPath);
            var field = Top(path[0], out string section);
            if (block.Kind == "InstanceDB")
            {
                if (owner == null || !block.IsInstanceOf(owner.block))
                    throw Missing("缺少实例 DB 对应的唯一 FB 证据");
                var paired = owner.Top(path[0], out string otherSection);
                if (section != otherSection || !XNode.DeepEquals(field, paired))
                    throw Missing("实例 DB 与 FB 的成员分区或声明子树不符 " + memberPath);
            }
            else if (owner != null) throw Missing("非实例对象不能借用 FB 声明");
            var via = new List<string>();
            foreach (var name in path.Skip(1))
            {
                string declared = (string)field.Attribute("Datatype");
                if (declared != "Struct")
                {
                    string typeName = TypeName(declared);
                    var parent = resolve?.Invoke(typeName);
                    if (parent == null || parent.block.Kind != "UDT" || parent.block.Name != typeName)
                        throw Missing("缺少中间类型的独立 PlcStruct 证据 " + typeName);
                    MatchLayout(Members(field), Members(One(parent.sections, Iface + "Section")), 0);
                    via.Add(parent.block.Key + ":" + parent.block.Identity);
                }
                field = Find(Members(field), name);
            }
            string datatype = (string)field.Attribute("Datatype");
            if (TypeName(datatype) != udt.Name)
                throw Missing("成员声明的类型与实际引用的 PlcStruct 不符 " + memberPath + " " + datatype);
            MatchLayout(Members(field), Members(One(target.sections, Iface + "Section")), 0);
            return $"Rule=UdtDeclaration SourceKey={block.Key} Owner={owner?.block.Key ?? "-"} Section={section} " +
                $"Member={Uri.EscapeDataString(memberPath)} DataType={Uri.EscapeDataString(datatype)} Target={udt.Key}" +
                (via.Count == 0 ? "" : " Via=" + string.Join("/", via));
        }
    }
}
