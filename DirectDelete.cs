using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;

namespace OpennessDesk
{
    // Explicit, ordered, ordinary user objects only. The caller owns the PLC
    // selection, exclusive access, transaction, authorization and optional save.
    internal sealed class DirectDelete
    {
        private sealed class Selector
        {
            internal readonly string Text, Kind, Name, Table;
            internal readonly int Number;
            internal string Slot => Kind == "Tag" ? "Tag:" + Table + ":" + Name :
                Kind == "UDT" ? "UDT:" + Name : RetirePlan.NumberSlot(Kind, Number.ToString(CultureInfo.InvariantCulture));

            internal Selector(string text)
            {
                Text = text;
                string[] fields = (text ?? "").Split(':');
                Kind = fields[0];
                if (Kind == "Tag" && fields.Length == 3 && fields[1].Split('/').All(ValidName) && ValidName(fields[2]))
                {
                    Table = fields[1];
                    Name = fields[2];
                }
                else if (Kind == "UDT" && fields.Length == 2 && ValidName(fields[1]))
                    Name = fields[1];
                else if (new[] { "OB", "FB", "FC", "InstanceDB", "GlobalDB" }.Contains(Kind) &&
                    (fields.Length == 2 || (fields.Length == 3 && ValidName(fields[2]))) &&
                    int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out Number) &&
                    Number > 0 && Number.ToString(CultureInfo.InvariantCulture) == fields[1])
                    Name = fields.ElementAtOrDefault(2);
                else throw new ArgumentException("对象格式应为 OB、FB、FC、InstanceDB、GlobalDB 的 类型:编号[:名称]，" +
                    "或 UDT:名称、Tag:变量表路径:名称。不得使用通配符。");
            }

            private static bool ValidName(string value) => !string.IsNullOrWhiteSpace(value) && value.Trim() == value &&
                value != "." && value != ".." && !value.StartsWith("--", StringComparison.Ordinal) &&
                !value.Any(ImportSyntax.UnsafeChar) && value.IndexOfAny(new[] { '/', '\\', '*', '?', '[', ']', '"', '\u2028', '\u2029' }) < 0;

            internal Entry Resolve(Entry[] all)
            {
                bool Matches(Entry obj)
                {
                    if (Kind == "Tag" || Kind == "UDT")
                        return obj.Kind == Kind && string.Equals(obj.Name, Name, StringComparison.OrdinalIgnoreCase) &&
                            (Kind != "Tag" || string.Equals(obj.Group, Table, StringComparison.OrdinalIgnoreCase));
                    return obj.Number == Number && (obj.Kind == Kind ||
                        (Kind.EndsWith("DB", StringComparison.Ordinal) && obj.Kind.EndsWith("DB", StringComparison.Ordinal)));
                }
                var matches = all.Where(Matches).Take(2).ToArray();
                if (matches.Length != 1 || matches[0].Kind != Kind ||
                    (Name != null && matches[0].Name != Name) || (Table != null && matches[0].Group != Table))
                    throw new InvalidDataException("目标不存在、不唯一或类型、编号、名称、表路径不符 " + Text);
                return matches[0];
            }
        }

        private readonly Selector[] targets;
        private DirectDelete(Selector[] targets) { this.targets = targets; }
        internal string Objects => string.Join("\r\n", targets.Select((t, i) => $"{i + 1}. {t.Text}")) + "\r\n";
        internal string Summary => "在离线原工程按指定顺序直接删除，不检查引用或自动调整顺序。\r\n" + Objects;

        internal static DirectDelete Parse(string[] rest)
        {
            if (rest == null || rest.Length == 0 || rest.Length % 2 != 0)
                throw new ArgumentException("须逐项指定 --object 对象。");
            var targets = new List<Selector>();
            var slots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rest.Length; i += 2)
            {
                if (rest[i] != "--object") throw new ArgumentException("仅按 --object 对象 逐项指定。");
                var target = new Selector(rest[i + 1]);
                if (!slots.Add(target.Slot)) throw new ArgumentException("对象或编号重复 " + target.Text);
                targets.Add(target);
            }
            return new DirectDelete(targets.ToArray());
        }

        // Values are captured before any native deletion. Check and Remove
        // refer only to the particular proxy resolved in this transaction.
        internal sealed class Entry
        {
            internal readonly string Kind, Name, Group;
            internal readonly int Number;
            internal readonly object Native;
            internal readonly Action Check, Remove;
            internal readonly (string, int, string, string, string, string, string) Identity;

            internal Entry(string kind, int number, string name, string group, Action check, Action remove,
                string ns = null, string type = null, string address = null, object native = null)
            {
                Kind = kind;
                Number = number;
                Name = name;
                Group = group;
                Check = check;
                Remove = remove;
                Native = native;
                Identity = (kind, number, name, group, ns, type, address);
            }
        }

        internal void Run(Func<Entry[]> read, Action guard, Action<string> audit)
        {
            guard();
            var before = read();
            var ordered = targets.Select(t => t.Resolve(before)).ToArray();
            foreach (var item in ordered) item.Check();
            var expected = before.Except(ordered).Select(e => e.Identity).ToList();
            var remaining = new HashSet<(string, int, string, string, string, string, string)>(expected);
            if (remaining.Count != expected.Count) throw new InvalidDataException("无法唯一核对原工程保留对象。");
            for (int i = 0; i < ordered.Length; i++)
            {
                var item = ordered[i];
                guard();
                item.Check();
                string detail = $"Index={i + 1} Target={targets[i].Text} Name={item.Name} Group={item.Group}";
                audit("stage=DeletePending " + detail);
                guard();
                item.Remove();
                audit("stage=DeleteReturned Commit=Pending " + detail);
            }
            guard();
            foreach (var item in read())
                if (!remaining.Remove(item.Identity))
                    throw new InvalidDataException("出现未删除的目标、新增或改名的对象 " + item.Kind + " " + item.Name);
            if (remaining.Count != 0) throw new InvalidDataException("发现清单以外的对象被删除或移动，拒绝提交。");
            audit($"stage=DeleteVerified Count={ordered.Length} Commit=Pending");
            guard();
        }

        internal void Execute(PlcSoftware software, Action guard, Action<string> audit) =>
            Run(() => Inventory(software), guard, audit);

        internal void Visit(PlcSoftware software, Action guard, Action<string, object> visit, bool editing = false) =>
            Inspect(() => Inventory(software), guard, visit, editing);

        // Read-only requests use exactly the same binding rules and receive no
        // mutation callbacks. A protected object can still have readable metadata.
        internal void Inspect(Func<Entry[]> read, Action guard, Action<string, object> visit, bool editing = false)
        {
            guard();
            var all = read();
            var ordered = targets.Select(t => t.Resolve(all)).ToArray();
            for (int i = 0; i < ordered.Length; i++)
            {
                guard();
                if (editing) ordered[i].Check();
                visit(targets[i].Text, ordered[i].Native);
            }
            guard();
        }

        private static void Writable(IEngineeringObject obj, string name)
        {
            foreach (var a in obj.GetAttributeInfos())
                if (a.Name == "IsSafety" || a.Name == "IsReadOnly" || a.Name == "IsProtected" ||
                    a.Name == "IsWriteProtected" || a.Name == "IsKnowHowProtected" || a.Name == "IsSystem")
                    RetireTypeRules.RequireClear(name, a.Name, obj.GetAttribute(a.Name));
        }

        private static Entry[] Inventory(PlcSoftware software)
        {
            var entries = new List<Entry>();
            string Path(string group, string child)
            {
                if (string.IsNullOrWhiteSpace(child) || child.Contains("/") || child.Contains("\\"))
                    throw new InvalidDataException("PLC 对象组或变量表路径不明确 " + child);
                return group.Length == 0 ? child : group + "/" + child;
            }
            void Blocks(PlcBlockGroup group, string path)
            {
                foreach (var block in group.Blocks)
                {
                    string name = block.Name, ns = block.Namespace;
                    int number = block.Number;
                    void Check()
                    {
                        var found = string.IsNullOrEmpty(ns) ? group.Blocks.Find(name) : group.Blocks.Find(name, ns);
                        if (!block.Equals(found) || block.Name != name || block.Number != number || block.Namespace != ns ||
                            block.IsKnowHowProtected || !new[] { "STL", "LAD", "FBD", "SCL", "GRAPH", "DB", "FBD_IEC", "LAD_IEC" }
                                .Contains(block.ProgrammingLanguage.ToString()))
                            throw new InvalidDataException("块身份已改变、受保护或不是普通用户块 " + name);
                        var protection = block.GetService<PlcBlockWriteProtectionProvider>();
                        if (protection != null && (protection.IsProtected || protection.IsDefined))
                            throw new InvalidDataException("块已设置写保护 " + name);
                        Writable(block, name);
                    }
                    entries.Add(new Entry(block.GetType().Name, number, name, path, Check, block.Delete, ns, native: block));
                }
                foreach (var child in group.Groups) Blocks(child, Path(path, child.Name));
            }
            void Types(PlcTypeGroup group, string path)
            {
                foreach (var type in group.Types)
                {
                    string name = type.Name, ns = type.Namespace;
                    void Check()
                    {
                        var found = string.IsNullOrEmpty(ns) ? group.Types.Find(name) : group.Types.Find(name, ns);
                        if (!(type is PlcStruct) || !type.Equals(found) || type.Name != name || type.Namespace != ns ||
                            type.IsKnowHowProtected)
                            throw new InvalidDataException("类型身份已改变、受保护或不是用户 PlcStruct " + name);
                        Writable(type, name);
                    }
                    entries.Add(new Entry("UDT", 0, name, path, Check, type.Delete, ns, native: type));
                }
                foreach (var child in group.Groups) Types(child, Path(path, child.Name));
            }
            void Tags(PlcTagTableGroup group, string path)
            {
                foreach (var table in group.TagTables)
                {
                    string tablePath = Path(path, table.Name);
                    entries.Add(new Entry("Table", 0, table.Name, path, null, null));
                    foreach (var tag in table.Tags)
                    {
                        string name = tag.Name, type = tag.DataTypeName, address = tag.LogicalAddress;
                        void Check()
                        {
                            if (!tag.Equals(table.Tags.Find(name)) || Path(path, table.Name) != tablePath ||
                                tag.Name != name || tag.IsSafety || tag.LogicalAddress != address || tag.DataTypeName != type)
                                throw new InvalidDataException("PLC 变量身份已改变或属于安全程序 " + name);
                            Writable(table, tablePath);
                            Writable(tag, name);
                        }
                        entries.Add(new Entry("Tag", 0, name, tablePath, Check, tag.Delete, type: type, address: address, native: tag));
                    }
                }
                foreach (var child in group.Groups) Tags(child, Path(path, child.Name));
            }
            Blocks(software.BlockGroup, "");
            Types(software.TypeGroup, "");
            Tags(software.TagTableGroup, "");
            return entries.ToArray();
        }
    }
}
