using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Types;
using Siemens.Engineering.SW.Units;

namespace OpennessDesk
{
    internal static class RetireTypeRules
    {
        // A variable in a retained table can itself be a user of the UDT.
        // This is an additional veto, independent of the cross-reference query.
        internal static void RequireNoTagUse(string name, IEnumerable<RetireBlock> inventory)
        {
            var token = new Regex(@"(?<![\p{L}\p{N}_])" + Regex.Escape(name) + @"(?![\p{L}\p{N}_])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            foreach (var tag in inventory.Where(b => b.Kind == "Tag"))
                if (string.IsNullOrWhiteSpace(tag.DataType) || token.IsMatch(tag.DataType))
                    throw new InvalidDataException($"变量仍使用 UDT 或无法核实变量类型 {tag.Group}/{tag.Name} " +
                        $"DataType={tag.DataType} UDT={name}");
        }

        internal static void RequireDefinition(string name, bool userStruct, bool consistent,
            bool knowHowProtected, bool sameObject)
        {
            if (!userStruct || !consistent || knowHowProtected || !sameObject)
                throw new InvalidDataException($"UDT 须为同一 PLC 中唯一、一致、未保护的 PlcStruct {name} " +
                    $"UserStruct={userStruct} Consistent={consistent} Protected={knowHowProtected} Exact={sameObject}");
        }

        internal static void RequireClear(string name, string flag, object value)
        {
            if (!(value is bool state) || state)
                throw new InvalidDataException($"退役对象受保护、安全相关或状态未知 {name} {flag}");
        }

        // A PLC type has no block number. The zero is an internal sentinel in
        // the digest only. Keep the namespace distinct from the user group.
        internal static string Fingerprint(string project, string cpu, string plc, string path, string name,
            string typeNamespace, bool selected, IEnumerable<(string Id, string Value)> values)
        {
            var parts = values.ToArray();
            if (!parts.Any(p => p.Id == "Interface" && !string.IsNullOrWhiteSpace(p.Value)))
                throw new InvalidDataException("UDT 缺少有效的 Interface 指纹 " + name);
            if (selected && parts.Any(p => p.Id == "LibraryType"))
                throw new InvalidDataException("UDT 仍与库类型关联，无法核实库外依赖 " + name);
            return RetireBlock.Fingerprint(project, cpu, plc, path, name, "UDT", 0,
                "PlcStruct", typeNamespace, parts);
        }
    }

    // Enumerate only regular PLC user types as selectable objects. Do not bind
    // a name to a library, system type, or a type inside a software unit.
    internal sealed class RetireTypes
    {
        private readonly PlcSoftware software;
        private readonly string original, cpu;
        private readonly RetirePlan plan;
        private readonly Action guard;
        private readonly Dictionary<string, PlcType> current = new Dictionary<string, PlcType>(StringComparer.Ordinal);
        private readonly HashSet<string> reserved;

        internal RetireTypes(PlcSoftware software, string original, string cpu, RetirePlan plan, Action guard)
        {
            this.software = software;
            this.original = original;
            this.cpu = cpu;
            this.plan = plan;
            this.guard = guard ?? throw new ArgumentNullException(nameof(guard));
            reserved = new HashSet<string>(plan.Rows.Where(r => r.Kind == "UDT" || r.Kind == "GlobalDB")
                .Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
        }

        internal PlcType Find(string name) => current.TryGetValue(name, out var type) ? type : null;

        private static void CheckFlags(IEngineeringObject obj, string name)
        {
            foreach (var info in obj.GetAttributeInfos())
                if (info.Name == "IsSafety" || info.Name == "IsReadOnly" || info.Name == "IsProtected" ||
                    info.Name == "IsWriteProtected")
                    RetireTypeRules.RequireClear(name, info.Name, obj.GetAttribute(info.Name));
        }

        internal static void RequireGlobal(GlobalDB db)
        {
            string name = db.Name;
            if (!db.IsConsistent || db.IsKnowHowProtected)
                throw new InvalidDataException("GlobalDB 不一致或受保护 " + name);
            var protection = db.GetService<PlcBlockWriteProtectionProvider>();
            if (protection != null)
                RetireTypeRules.RequireClear(name, "WriteProtection", protection.IsProtected || protection.IsDefined);
            CheckFlags(db, name);
        }

        private void RejectAmbiguity()
        {
            foreach (var group in software.TypeGroup.SystemTypeGroups)
                foreach (var type in group.Types)
                    if (reserved.Contains(type.Name))
                        throw new InvalidDataException("退役名称与 PLC 系统类型冲突 " + type.Name);
            var provider = software.GetService<PlcUnitProvider>();
            if (provider == null) return;
            void CheckBlocks(PlcBlockGroup group)
            {
                foreach (var block in group.Blocks)
                    if (reserved.Contains(block.Name))
                        throw new InvalidDataException("退役名称与软件单元块冲突 " + block.Name);
                foreach (var child in group.Groups) CheckBlocks(child);
            }
            void Unit(PlcUnitBase unit)
            {
                foreach (var type in Portal.Types(unit.TypeGroup))
                    if (reserved.Contains(type.Name))
                        throw new InvalidDataException("退役名称与软件单元类型冲突 " + type.Name);
                CheckBlocks(unit.BlockGroup);
            }
            foreach (var unit in provider.UnitGroup.Units) Unit(unit);
            foreach (var unit in provider.UnitGroup.SafetyUnits) Unit(unit);
        }

        internal RetireBlock[] Read(bool fingerprints, string target = null, ISet<string> witnesses = null)
        {
            guard();
            current.Clear();
            string plc = software.Name;
            if (plc != plan.Plc) throw new InvalidDataException("UDT 所属 PLC 已变化。");
            RejectAmbiguity();
            var entries = new List<RetireBlock>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Walk(PlcTypeGroup group, string path)
            {
                foreach (var type in group.Types)
                {
                    string name = type.Name;
                    if (string.IsNullOrWhiteSpace(name) || !names.Add(name))
                        throw new InvalidDataException("UDT 名称缺失或不唯一 " + name);
                    current.Add(name, type);
                    string identity = null;
                    if (fingerprints || name == target || witnesses?.Contains(name) == true)
                    {
                        bool selected = reserved.Contains(name);
                        string ns = type.Namespace;
                        var lookup = string.IsNullOrEmpty(ns) ? group.Types.Find(name) : group.Types.Find(name, ns);
                        RetireTypeRules.RequireDefinition(name, type is PlcStruct, type.IsConsistent,
                            type.IsKnowHowProtected, type.Equals(lookup));
                        if (selected) CheckFlags(type, name);
                        var provider = type.GetService<FingerprintProvider>() ??
                            throw new InvalidDataException("缺少 UDT 指纹服务 " + name);
                        identity = RetireTypeRules.Fingerprint(original, cpu, plc, path, name, ns, selected,
                            provider.GetFingerprints().Select(f => (f.Id.ToString(), f.Value)));
                    }
                    entries.Add(new RetireBlock(name, "UDT", 0, path, null, identity));
                }
                foreach (var child in group.Groups) Walk(child, path + "/" + Uri.EscapeDataString(child.Name));
            }
            Walk(software.TypeGroup, "");
            return entries.ToArray();
        }

        internal void Delete(RetirePlan.Row row)
        {
            if (plan.Review || row.Kind != "UDT" || !plan.Rows.Contains(row) || Find(row.Name) == null)
                throw new UnauthorizedAccessException("未经核准的 UDT 退役。");
            var before = Find(row.Name);
            var proof = Read(false, row.Name).SingleOrDefault(t => t.Name == row.Name);
            var type = Find(row.Name);
            if (proof == null || proof.Key != row.Key || proof.Identity != row.Identity || !before.Equals(type))
                throw new InvalidDataException("删除前 UDT 身份、分组或所属对象已变化 " + row.Name);
            guard();
            type.Delete();
            current.Clear();
        }
    }
}
