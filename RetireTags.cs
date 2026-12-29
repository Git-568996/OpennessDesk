using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Siemens.Engineering;
using Siemens.Engineering.CrossReference;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Units;

namespace OpennessDesk
{
    // Keep the address and identity checks independent of the Openness assemblies.
    internal static class RetireTagRules
    {
        private static readonly Regex Absolute = new Regex(
            @"\A%([IQM])([BWD]?)(0|[1-9][0-9]{0,4})(?:\.([0-7]))?\z", RegexOptions.CultureInvariant);

        private static (char Area, int Start, int End) Range(string dataType, string address)
        {
            string size;
            switch (dataType)
            {
                case "Bool": size = ""; break;
                case "Byte": case "SInt": case "USInt": case "Char": size = "B"; break;
                case "Word": case "Int": case "UInt": size = "W"; break;
                case "DWord": case "DInt": case "UDInt": case "Real": size = "D"; break;
                default: throw new InvalidDataException($"不支持的 PLC 变量类型 {dataType} {address}");
            }
            var m = Absolute.Match(address ?? "");
            if (!m.Success || m.Groups[2].Value != size || m.Groups[4].Success != (size == ""))
                throw new InvalidDataException($"PLC 变量类型与绝对地址不符 {dataType} {address}");
            int start = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) * 8;
            if (size == "") start += m.Groups[4].Value[0] - '0';
            int end = start + (size == "" ? 1 : size == "B" ? 8 : size == "W" ? 16 : 32);
            if (end > 65536 * 8) throw new InvalidDataException("PLC 变量地址越界 " + address);
            return (m.Groups[1].Value[0], start, end);
        }

        internal static void ValidateAddress(string dataType, string address) => Range(dataType, address);

        internal static void RejectMention(IEnumerable<RetirePlan.Row> rows, string block, params string[] names)
        {
            foreach (var tag in rows.Where(r => r.Kind == "Tag"))
                if (names.Any(n => string.Equals(n?.Trim('"'), tag.Name, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException($"块侧报告了待清理标签的引用 {block} → {tag.Name}");
        }

        internal static void RequireSeparate(RetireBlock target, IEnumerable<RetireBlock> tags)
        {
            var a = Range(target.DataType, target.Address);
            foreach (var tag in tags)
            {
                if (ReferenceEquals(tag, target)) continue;
                // A retained tag need not have an elementary type if its memory
                // area is demonstrably disjoint from the target.
                var match = Absolute.Match(tag.Address ?? "");
                if (match.Success && match.Groups[1].Value[0] != a.Area) continue;
                var b = Range(tag.DataType, tag.Address);
                if (a.Start < b.End && b.Start < a.End)
                    throw new InvalidDataException($"PLC 变量地址重叠 {target.Name} {target.Address} / {tag.Name} {tag.Address}");
            }
        }

        internal static string Fingerprint(string project, string cpu, string plc, string unit, string table,
            bool isDefault, string name, string dataType, string address, bool safety, bool accessible, bool visible,
            bool writable, IEnumerable<(string Culture, string Text)> comments)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, new UTF8Encoding(false, true)))
            {
                // Null and empty values must not collide on a retained tag.
                void Field(string text)
                {
                    writer.Write(text != null);
                    if (text != null) writer.Write(text);
                }
                writer.Write("OpennessDesk/retire/tag/1");
                foreach (string value in new[] { project, cpu, plc, unit, table, name, dataType, address }) Field(value);
                foreach (bool value in new[] { isDefault, safety, accessible, visible, writable }) writer.Write(value);
                foreach (var item in comments.OrderBy(c => c.Culture, StringComparer.Ordinal)
                    .ThenBy(c => c.Text, StringComparer.Ordinal))
                {
                    Field(item.Culture);
                    Field(item.Text);
                }
                writer.Flush();
                return RetirePlan.Digest(stream.ToArray());
            }
        }

        internal static void RequirePrivate(string name, bool safety, bool accessible, bool visible, bool writable)
        {
            if (safety || accessible || visible || writable)
                throw new InvalidDataException($"拒绝退役安全变量或对外开放的 PLC 变量 {name} " +
                    $"IsSafety={safety} ExternalAccessible={accessible} ExternalVisible={visible} ExternalWritable={writable}");
        }

        internal static void RequireIdle(string name, int rootCount, bool matches,
            IEnumerable<(string Path, int Count, string Evidence)> nodes)
        {
            if (rootCount != 1 || !matches)
                throw new InvalidDataException("PLC 变量交叉引用根对象缺失或不符 " + name);
            bool any = false;
            foreach (var node in nodes)
            {
                any = true;
                if (node.Count != 0)
                    throw new InvalidDataException($"PLC 变量仍有引用或关系不明 {name} Source={node.Path} {node.Evidence}");
            }
            if (!any) throw new InvalidDataException("PLC 变量交叉引用结果为空 " + name);
        }
    }

    // Never delete a table or import a replacement. Only the exact tag found
    // while walking this PLC's root tag tables may be passed to Delete().
    internal sealed class RetireTags
    {
        private readonly PlcSoftware software;
        private readonly string original, cpu;
        private readonly RetirePlan plan;
        private readonly Action guard;
        private readonly Dictionary<string, RetirePlan.Row> selected;
        private readonly Dictionary<string, PlcTag> targets = new Dictionary<string, PlcTag>(StringComparer.Ordinal);

        internal RetireTags(PlcSoftware software, string original, string cpu, RetirePlan plan, Action guard)
        {
            this.software = software;
            this.original = original;
            this.cpu = cpu;
            this.plan = plan;
            this.guard = guard ?? throw new ArgumentNullException(nameof(guard));
            selected = plan.Rows.Where(r => r.Kind == "Tag").ToDictionary(r => r.Name, StringComparer.Ordinal);
        }

        private static string Child(string parent, string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." ||
                name.IndexOfAny(new[] { '/', '\\' }) >= 0 || name.Any(ImportSyntax.UnsafeChar))
                throw new InvalidDataException("PLC 变量表路径不明确 " + name);
            return parent.Length == 0 ? name : parent + "/" + name;
        }

        // V21 has IsSafety and the three external flags on PlcTag, but no
        // static IsConsistent/IsProtected. Check any additional runtime flags
        // exposed by this device. The caller also requires a clean PLC compile.
        private static void CheckAccess(IEngineeringObject obj, string name, bool tag)
        {
            var infos = obj.GetAttributeInfos();
            if (tag && !infos.Any(a => a.Name == "LogicalAddress" && a.AccessMode == EngineeringAttributeAccessMode.ReadWrite))
                throw new InvalidDataException("PLC 变量只读或无法确认访问权限 " + name);
            foreach (var info in infos)
            {
                if (info.Name != "IsConsistent" && info.Name != "IsReadOnly" && info.Name != "IsProtected" &&
                    info.Name != "IsWriteProtected" && info.Name != "IsKnowHowProtected") continue;
                if (!(obj.GetAttribute(info.Name) is bool value) || value != (info.Name == "IsConsistent"))
                    throw new InvalidDataException($"PLC 变量或表受保护、状态未知或不一致 {name} {info.Name}");
            }
        }

        internal RetireBlock[] Read()
        {
            guard();
            targets.Clear();
            string plc = software.Name;
            if (plc != plan.Plc) throw new InvalidDataException("PLC 变量所属 PLC 已变化。");
            var tags = new List<RetireBlock>();
            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Walk(PlcTagTableGroup group, string path, string unit)
            {
                foreach (var table in group.TagTables)
                {
                    string tablePath = Child(path, table.Name);
                    if (unit == null && !tables.Add(tablePath))
                        throw new InvalidDataException("PLC 变量表路径重复 " + tablePath);
                    bool isDefault = table.IsDefault;
                    foreach (var tag in table.Tags)
                    {
                        string name = tag.Name, type = tag.DataTypeName, address = tag.LogicalAddress;
                        if (string.IsNullOrWhiteSpace(name) || !names.Add(name))
                            throw new InvalidDataException("PLC 变量名缺失或重复 " + name);
                        bool safety = tag.IsSafety, accessible = tag.ExternalAccessible,
                            visible = tag.ExternalVisible, writable = tag.ExternalWritable;
                        var comments = tag.Comment?.Items.Select(i => (Culture: i.Language.Culture.Name, Text: i.Text)) ??
                            Enumerable.Empty<(string Culture, string Text)>();
                        string identity = RetireTagRules.Fingerprint(original, cpu, plc, unit, tablePath, isDefault,
                            name, type, address, safety, accessible, visible, writable, comments);
                        tags.Add(new RetireBlock(name, "Tag", 0, tablePath, null, identity, type, address));
                        if (!selected.TryGetValue(name, out var row)) continue;
                        if (unit != null || row.Table != tablePath || row.DataType != type || row.Address != address ||
                            (!plan.Review && row.Identity != identity) || !tag.Equals(table.Tags.Find(name)))
                            throw new InvalidDataException($"PLC 变量表、名称、类型、地址或身份不符 {tablePath}/{name}");
                        RetireTagRules.RequirePrivate(name, safety, accessible, visible, writable);
                        CheckAccess(table, tablePath, false);
                        CheckAccess(tag, name, true);
                        targets.Add(name, tag);
                    }
                }
                foreach (var child in group.Groups) Walk(child, Child(path, child.Name), unit);
            }
            Walk(software.TagTableGroup, "", null);
            // Unit-local tags are not selectable. They still occupy address space
            // and must participate in the before/after comparison.
            var provider = software.GetService<PlcUnitProvider>();
            if (provider != null)
            {
                var reserved = new HashSet<string>(selected.Keys, StringComparer.OrdinalIgnoreCase);
                void CheckNames(PlcBlockGroup group)
                {
                    foreach (var b in group.Blocks)
                        if (reserved.Contains(b.Name))
                            throw new InvalidDataException("退役变量与软件单元块重名 " + b.Name);
                    foreach (var child in group.Groups) CheckNames(child);
                }
                void Unit(PlcUnitBase unit, string prefix)
                {
                    Walk(unit.TagTableGroup, "", prefix + unit.Name);
                    if (reserved.Count != 0) CheckNames(unit.BlockGroup);
                }
                var units = provider.UnitGroup;
                foreach (var unit in units.Units) Unit(unit, "Unit:");
                foreach (var unit in units.SafetyUnits) Unit(unit, "Safety:");
            }
            foreach (var row in selected.Values)
                if (!tables.Any(path => path == row.Table)) throw new InvalidDataException("PLC 变量表已丢失 " + row.Table);
            foreach (var target in tags.Where(t => targets.ContainsKey(t.Name)))
                RetireTagRules.RequireSeparate(target, tags);
            return tags.ToArray();
        }

        private static IEnumerable<(string Path, int Count, string Evidence)> References(SourceObject source, string parent)
        {
            string path = parent == null ? source.Name : parent + "/" + source.Name;
            var references = source.References;
            string evidence = "";
            if (references.Count != 0)
            {
                var first = references[0];
                var locations = first.Locations;
                evidence = $"Device={first.Device} Name={first.Name} TypeName={first.TypeName} " +
                    (locations.Count == 0 ? "MissingLocation" :
                        $"ReferenceType={locations[0].ReferenceType} Access={locations[0].Access}");
            }
            yield return (path, references.Count, evidence);
            foreach (var child in source.Children)
                foreach (var node in References(child, path)) yield return node;
        }

        internal void RequireUnused(string name)
        {
            guard();
            if (software.Name != plan.Plc || !targets.TryGetValue(name, out var tag) || tag.Name != name)
                throw new InvalidDataException("无法唯一确认 PLC 变量 " + name);
            var service = tag.GetService<CrossReferenceService>() ??
                throw new InvalidDataException("缺少 PLC 变量交叉引用服务 " + name);
            var sources = service.GetCrossReferences(CrossReferenceFilter.AllObjects)?.Sources;
            var root = sources?.Count == 1 ? sources[0] : null;
            RetireTagRules.RequireIdle(name, sources?.Count ?? 0,
                root != null && root.Name == name && tag.Equals(CrossReferenceGuard.Source(root)), References(root, null));
        }

        internal void Delete(RetirePlan.Row row)
        {
            if (plan.Review || !selected.TryGetValue(row.Name, out var approved) || approved != row)
                throw new UnauthorizedAccessException("未经核准的 PLC 变量退役。");
            Read();
            RequireUnused(row.Name);
            guard();
            targets[row.Name].Delete();
            targets.Clear();
        }
    }
}
