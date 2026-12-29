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
    // Narrow V21 proof for one FB/instance pair. Only a native StructuredText
    // LocalVariable token at the exact cross-reference coordinate can qualify.
    // Source text, an alias, a matching field or shared ownership alone cannot.
    internal sealed class RetireProjection
    {
        private static readonly XNamespace Iface = "http://www.siemens.com/automation/Openness/SW/Interface/v5";
        private static readonly XNamespace Scl = "http://www.siemens.com/automation/Openness/SW/NetworkSource/StructuredText/v4";
        private readonly RetireBlock db, fb;
        private readonly XElement dbSections, fbSections;
        private readonly Dictionary<(int Line, int Column), (string Name, string Access)> locals =
            new Dictionary<(int, int), (string, string)>();
        private int line = 1, column = 1;
        private bool comment;

        private static InvalidDataException Missing(string reason) =>
            new InvalidDataException("无法证明实例投影为 FB 局部成员访问，" + reason);

        private static XElement One(XElement parent, XName name)
        {
            var matches = parent.Elements(name).Take(2).ToArray();
            if (matches.Length != 1) throw Missing("XML 节点缺失或不唯一 " + name.LocalName);
            return matches[0];
        }

        private static XElement Block(Stream stream, RetireBlock expected, string language)
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null, MaxCharactersInDocument = 16 * 1024 * 1024 };
            XDocument document;
            try
            {
                using (var reader = XmlReader.Create(stream, settings)) document = XDocument.Load(reader);
            }
            catch (XmlException ex) { throw new InvalidDataException("实例或 FB 结构化导出 XML 无效。", ex); }
            var root = document.Root;
            if (root == null || root.Name != "Document" || (string)One(root, "Engineering").Attribute("version") != "V21" ||
                root.Elements().Count(e => e.Name.LocalName.StartsWith("SW.", StringComparison.Ordinal)) != 1)
                throw Missing("仅支持 V21 单块 XML");
            var block = One(root, "SW.Blocks." + expected.Kind);
            var attributes = One(block, "AttributeList");
            if (One(attributes, "Name").Value != expected.Name ||
                expected.Kind + "#" + One(attributes, "Number").Value != expected.Key ||
                One(attributes, "ProgrammingLanguage").Value != language ||
                attributes.Elements("Namespace").Any(e => e.Value != ""))
                throw Missing("XML 名称、编号、语言或命名空间不符 " + expected.Key);
            return block;
        }

        internal static RetireProjection Load(RetireBlock db, RetireBlock fb, Stream dbXml, Stream fbXml)
        {
            if (db == null || fb == null || !db.IsInstanceOf(fb) || !Identifier(db.Name) || !Identifier(fb.Name))
                throw Missing("实例归属不符或对象名称不受支持");
            return new RetireProjection(db, fb, Block(dbXml, db, "DB"), Block(fbXml, fb, "SCL"));
        }

        private RetireProjection(RetireBlock db, RetireBlock fb, XElement dbBlock, XElement fbBlock)
        {
            this.db = db;
            this.fb = fb;
            var owner = One(fbBlock, "AttributeList");
            var instance = One(dbBlock, "AttributeList");
            if (One(instance, "InstanceOfName").Value != fb.Name || One(instance, "InstanceOfType").Value != "FB" ||
                One(owner, "MemoryLayout").Value != "Optimized")
                throw Missing("实例归属或优化访问布局不符");
            dbSections = One(One(instance, "Interface"), Iface + "Sections");
            fbSections = One(One(owner, "Interface"), Iface + "Sections");
            var unit = One(One(fbBlock, "ObjectList"), "SW.Blocks.CompileUnit");
            var attrs = One(unit, "AttributeList");
            var source = One(attrs, "NetworkSource");
            if (One(attrs, "ProgrammingLanguage").Value != "SCL" || source.Elements().Count() != 1 ||
                fbBlock.Descendants("SW.Blocks.CompileUnit").Count() != 1)
                throw Missing("仅支持单个 SCL 编译单元");
            var body = One(source, Scl + "StructuredText");
            if (body.Descendants().Any(n => n.Name.Namespace != Scl))
                throw Missing("SCL 结构版本不明确");
            Scan(body, 0);
        }

        private static XElement Member(XElement sections, string name, bool root)
        {
            var members = sections.Elements(Iface + "Section").Elements(Iface + "Member")
                .Where(e => string.Equals((string)e.Attribute("Name"), name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (members.Length != 1 || (string)members[0].Attribute("Name") != name ||
                string.IsNullOrWhiteSpace((string)members[0].Attribute("Datatype")))
                throw Missing("缺少唯一成员或数据类型 " + name);
            var section = (string)members[0].Parent.Attribute("Name");
            if (root ? (section != "Static" && section != "Output") : section != "None")
                throw Missing("仅支持 Static、Output 及其结构成员 " + name);
            return members[0];
        }

        internal string Prove(string sourceName, string aliasName, string referenceLocation, string access)
        {
            var path = (aliasName ?? "").Split('.');
            if (path.Length > 32 || !path.All(Identifier) || sourceName != "\"" + db.Name + "\"." + aliasName)
                throw Missing("成员路径或别名不符");
            var member = Member(fbSections, path[0], true);
            var paired = Member(dbSections, path[0], true);
            string section = (string)member.Parent.Attribute("Name");
            if (section != (string)paired.Parent.Attribute("Name") || !XNode.DeepEquals(member, paired))
                throw Missing("FB 与实例成员的声明不一致 " + aliasName);
            // The complete top-level declarations, including their subtrees, agree.
            foreach (var name in path.Skip(1))
            {
                string type = (string)member.Attribute("Datatype");
                if (type != "Struct" && !Regex.IsMatch(type, @"\A""[A-Za-z_][A-Za-z0-9_]*""\z"))
                    throw Missing("嵌套访问并非静态结构 " + name);
                member = Member(One(member, Iface + "Sections"), name, false);
            }
            string prefix = "@" + fb.Name + " ▶ ";
            if (referenceLocation == null || !referenceLocation.StartsWith(prefix, StringComparison.Ordinal))
                throw Missing("位置未指向所属 FB");
            var match = Regex.Match(referenceLocation.Substring(prefix.Length), @"\ALn: +([1-9][0-9]{0,7}) +Cl: +([1-9][0-9]{0,7})\z");
            if (!match.Success) throw Missing("缺少明确的 Ln、Cl 行列位置");
            int row = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            int col = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            if (!locals.TryGetValue((row, col), out var token) || token.Name != aliasName || token.Access != access)
                throw Missing($"行列与单一局部符号或读写方向不符 Ln={row} Cl={col}");
            return $"Rule=LocalProjection Section={section} Owner={fb.Key} Instance={db.Key} Member={aliasName} " +
                $"DataType={Uri.EscapeDataString((string)member.Attribute("Datatype"))} Ln={row} Cl={col} Access={access}";
        }

        private static bool Identifier(string text) =>
            text != null && Regex.IsMatch(text, @"\A[A-Za-z_][A-Za-z0-9_]*\z");

        private static string Name(XElement e)
        {
            string name = (string)e.Attribute("Name");
            if (!Identifier(name)) throw Missing("符号格式不支持 " + e.Name.LocalName);
            return name;
        }

        private static int Count(XElement e)
        {
            if (e.HasElements || !int.TryParse((string)e.Attribute("Num"), NumberStyles.None,
                CultureInfo.InvariantCulture, out int count) || count <= 0 || count > 100000)
                throw Missing("空格或换行数量无效");
            return count;
        }

        // Walk visible SCL widths, not XML whitespace, UIds or exported source
        // indentation. Reject unsupported nodes rather than searching nearby.
        private void Scan(XElement parent, int depth)
        {
            if (depth > 64 || parent.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
                throw Missing("SCL 嵌套过深或包含未标记文本");
            foreach (var e in parent.Elements())
            {
                if (line > 16000000 || column > 16000000) throw Missing("行列超出可核对范围");
                if (comment && e.Name != Scl + "NewLine") throw Missing("行注释未结束");
                switch (e.Name.LocalName)
                {
                    case "NewLine": line += Count(e); column = 1; comment = false; break;
                    case "Blank": column += Count(e); break;
                    case "LineComment":
                        var text = One(e, Scl + "Text");
                        if (text.HasElements || e.Elements().Count() != 1 || text.Value.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                            throw Missing("无法确定注释范围");
                        comment = true;
                        break;
                    case "Token":
                        string token = (string)e.Attribute("Text");
                        if (e.HasElements || token == null || !Regex.IsMatch(token, @"\A(?:[A-Za-z_]+|:=|[+*/-]=|<>|<=|>=|[-+*/=<>();,])\z"))
                            throw Missing("无法核对 SCL 运算符或关键字");
                        column += token.Length;
                        break;
                    case "Access":
                        string scope = (string)e.Attribute("Scope");
                        if (e.Elements().Count() != 1) throw Missing("访问结构不唯一");
                        if (scope == "Call")
                        {
                            var call = e.Elements().First();
                            if (call.Name != Scl + "CallInfo" && call.Name != Scl + "Instruction")
                                throw Missing("调用结构不明确");
                            Scan(e, depth + 1);
                        }
                        else if (scope == "LocalVariable" || scope == "GlobalVariable") Symbol(e, scope == "LocalVariable");
                        else if (scope == "LiteralConstant" || scope == "TypedConstant")
                        {
                            var value = One(One(e, Scl + "Constant"), Scl + "ConstantValue");
                            if (value.HasElements || value.Parent.Elements().Count() != 1 ||
                                !Regex.IsMatch(value.Value, @"\A[A-Za-z0-9_.#+-]+\z"))
                                throw Missing("无法核对常量宽度");
                            column += value.Value.Length;
                        }
                        else throw Missing("无法核对访问范围 " + scope);
                        break;
                    case "CallInfo":
                        var instance = One(e, Scl + "Instance");
                        if ((string)e.Attribute("BlockType") != "FC" || (string)instance.Attribute("Scope") != "GlobalVariable" ||
                            instance != e.Elements().First() || instance.Elements().Count() != 1 ||
                            One(instance, Scl + "Component").HasElements) throw Missing("无法核对 FC 调用");
                        Scan(e, depth + 1);
                        break;
                    case "Instance":
                        if (parent.Name != Scl + "CallInfo") throw Missing("调用不明确");
                        column += Name(One(e, Scl + "Component")).Length + 2; // "FC"
                        break;
                    case "Instruction":
                    case "Parameter": column += Name(e).Length; Scan(e, depth + 1); break;
                    case "NamelessParameter": Scan(e, depth + 1); break;
                    default: throw Missing("不支持的 SCL 结构 " + e.Name.LocalName);
                }
            }
        }

        // A preceding global array access may shift the location of a local
        // read. Only count the exact [#index] form. Never qualify the array
        // or any nested expression in the index as a projected member.
        private static int IndexWidth(XElement part)
        {
            var items = part.Elements().ToArray();
            if (items.Length != 3 || items[0].Name != Scl + "Token" || (string)items[0].Attribute("Text") != "[" ||
                items[2].Name != Scl + "Token" || (string)items[2].Attribute("Text") != "]" ||
                items[0].HasElements || items[2].HasElements || items[1].Name != Scl + "Access" ||
                (string)items[1].Attribute("Scope") != "LocalVariable" || items[1].Elements().Count() != 1)
                throw Missing("无法核对全局数组下标");
            var symbol = One(items[1], Scl + "Symbol");
            var index = One(symbol, Scl + "Component");
            if (symbol.Elements().Count() != 1 || index.HasElements) throw Missing("全局数组下标不明确");
            return Name(index).Length + 3;
        }

        private void Symbol(XElement access, bool local)
        {
            var symbol = One(access, Scl + "Symbol");
            var parts = symbol.Elements().ToArray();
            if (parts.Length % 2 != 1) throw Missing("符号路径不完整");
            var path = new List<string>();
            bool plain = local;
            for (int i = 0; i < parts.Length; ++i)
            {
                var part = parts[i];
                if (i % 2 != 0)
                {
                    if (part.Name != Scl + "Token" || (string)part.Attribute("Text") != "." || part.HasElements)
                        throw Missing("不支持的成员路径");
                    column++;
                    continue;
                }
                if (part.Name != Scl + "Component") throw Missing("符号成员不明确");
                string name = Name(part);
                bool quoted = part.Elements(Scl + "BooleanAttribute").Any();
                if (quoted)
                {
                    var flag = One(part, Scl + "BooleanAttribute");
                    if (part.Elements().Count() != 1 || (string)flag.Attribute("Name") != "HasQuotes" ||
                        flag.HasElements || flag.Value != "true") throw Missing("无法核对引号");
                }
                else if (part.HasElements)
                {
                    if (local) throw Missing("不支持局部下标或动态成员访问");
                    column += IndexWidth(part);
                }
                if (i == 0 && !local && string.Equals(name, db.Name, StringComparison.OrdinalIgnoreCase))
                    throw Missing("FB 有显式实例 DB 访问 " + db.Key);
                path.Add(name);
                plain &= !quoted;
                // A top-level access points at '#'. A qualified access points at
                // the final component after the last dot, never the parent.
                if (plain && i == parts.Length - 1)
                {
                    // A formal parameter may be IN_OUT. Do not infer the
                    // direction of a call argument from its printed name.
                    var container = access.Parent;
                    if (container.Name != Scl + "StructuredText" && container.Name != Scl + "Parameter" &&
                        container.Name != Scl + "NamelessParameter")
                        throw Missing("无法核实局部符号的语句上下文");
                    var next = access.ElementsAfterSelf().FirstOrDefault(n => n.Name != Scl + "Blank" && n.Name != Scl + "NewLine");
                    string op = next?.Name == Scl + "Token" ? (string)next.Attribute("Text") : "";
                    // A named input expression has an explicit := before the
                    // actual. A read also requires the independent V21 Read
                    // direction at this exact token. RW or Write cannot match.
                    bool statement = container.Name == Scl + "StructuredText";
                    bool input = container.Name == Scl + "Parameter" && access.ElementsBeforeSelf()
                        .Any(t => t.Name == Scl + "Token" && (string)t.Attribute("Text") == ":=");
                    if ((statement || (input && op != ":=")) && op != "+=" && op != "-=" && op != "*=" && op != "/=")
                        locals.Add((line, column), (string.Join(".", path), op == ":=" ? "Write" : "Read"));
                }
                column += name.Length + (quoted ? 2 : 0) + (i == 0 && local ? 1 : 0);
            }
        }
    }
}
