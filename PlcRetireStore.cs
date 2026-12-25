using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Siemens.Engineering.CrossReference;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;

namespace OpennessDesk
{
    // Created only inside the restored project's exclusive access. Keep the
    // original project path as a digest input, never as a project to open.
    internal sealed class PlcRetireStore : IRetireStore
    {
        private readonly string original, cpu;
        private readonly PlcSoftware software;
        private readonly RetirePlan plan;
        private readonly Action guard;
        private readonly Dictionary<string, PlcBlock> blocks = new Dictionary<string, PlcBlock>(StringComparer.Ordinal);
        public string Plc => software.Name;

        internal PlcRetireStore(string original, string cpu, PlcSoftware software, RetirePlan plan, Action guard)
        {
            this.original = original;
            this.cpu = cpu;
            this.software = software;
            this.plan = plan;
            this.guard = guard;
        }

        private static bool Supported(PlcBlock block) =>
            (block is OB || block is FB || block is InstanceDB) && !block.IsKnowHowProtected &&
            new[] { "STL", "LAD", "FBD", "SCL", "GRAPH", "DB", "FBD_IEC", "LAD_IEC" }
                .Contains(block.ProgrammingLanguage.ToString());

        public RetireBlock[] Read(bool fingerprints, string target = null)
        {
            guard();
            string plc = Plc;
            var result = new List<RetireBlock>();
            blocks.Clear();
            void Walk(PlcBlockGroup group, string path)
            {
                foreach (var b in group.Blocks)
                {
                    string name = b.Name, kind = b.GetType().Name;
                    int number = b.Number;
                    blocks.Add(name, b);
                    string instance = (b as InstanceDB)?.InstanceOfName;
                    if (b is InstanceDB && string.IsNullOrWhiteSpace(instance))
                        throw new InvalidDataException("无法确认实例 DB 的所属类型 " + name);
                    string identity = null;
                    if (fingerprints || target == name)
                    {
                        if (!b.IsConsistent || (plan.Rows.Any(r => r.Name == name) && !Supported(b)))
                            throw new InvalidDataException("块不一致，或退役目标受保护、类型或语言不受支持 " + name);
                        var service = b.GetService<FingerprintProvider>() ??
                            throw new InvalidDataException("缺少块指纹服务 " + name);
                        identity = RetireBlock.Fingerprint(original, cpu, plc, path, name, kind, number,
                            b.ProgrammingLanguage.ToString(), instance,
                            service.GetFingerprints().Select(f => (f.Id.ToString(), f.Value)));
                    }
                    result.Add(new RetireBlock(name, kind, number, path, instance, identity));
                }
                foreach (var child in group.Groups) Walk(child, path + "/" + Uri.EscapeDataString(child.Name));
            }
            Walk(software.BlockGroup, "");
            return result.ToArray();
        }

        private static IEnumerable<SourceObject> Descendants(SourceObject root)
        {
            yield return root;
            foreach (var child in root.Children.SelectMany(Descendants)) yield return child;
        }

        // Ordinary outgoing uses can point to tags or text-only members. Never
        // infer an inbound caller, a block or an instance owner from text alone.
        internal static bool Incoming(ReferenceType type, bool isBlock, bool local, string context)
        {
            if (type == ReferenceType.Uses && !isBlock) return false;
            if (!isBlock || !local) throw new InvalidDataException("外部或无法定位的交叉引用 " + context);
            switch (type)
            {
                case ReferenceType.UsedBy:
                case ReferenceType.TypeInstance: return true;
                case ReferenceType.Uses:
                case ReferenceType.InstanceType: return false;
                default: throw new InvalidDataException("无法判定引用方向 " + type + " " + context);
            }
        }

        public IEnumerable<(string From, string To)> References(string name)
        {
            guard();
            var target = blocks[name];
            var service = target.GetService<CrossReferenceService>() ??
                throw new InvalidDataException("缺少交叉引用服务 " + name);
            var result = service.GetCrossReferences(CrossReferenceFilter.AllObjects);
            if (result?.Sources == null || result.Sources.Count != 1 || !target.Equals(result.Sources[0].UnderlyingObject))
                throw new InvalidDataException("交叉引用根对象缺失或不符 " + name);
            // Children (e.g. members of a DB) can be text-only. Still inspect every
            // location. A name alone can never grant membership of this PLC.
            foreach (var source in Descendants(result.Sources[0]))
                foreach (var reference in source.References)
                {
                    if (reference.Locations.Count == 0)
                        throw new InvalidDataException("交叉引用缺少位置 " + name);
                    var other = reference.UnderlyingObject as PlcBlock;
                    string local = other != null && blocks.TryGetValue(other.Name, out var known) &&
                        known.Equals(other) ? other.Name : null;
                    string context = $"{name} / {reference.Device} {reference.Name}";
                    foreach (var location in reference.Locations)
                    {
                        if (Incoming(location.ReferenceType, other != null, local != null, context))
                            yield return (local, name);
                        else if (local != null) yield return (name, local);
                    }
                }
        }

        public void Delete(RetirePlan.Row target)
        {
            if (plan.Review || !plan.Rows.Contains(target) || !blocks.TryGetValue(target.Name, out var block) ||
                !Supported(block) || !block.IsConsistent || block.Name != target.Name ||
                block.GetType().Name + "#" + block.Number != target.Key)
                throw new InvalidDataException("删除前无法确认退役块 " + target.Name);
            guard();
            block.Delete();
        }
    }
}
