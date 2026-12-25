using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Siemens.Engineering.CrossReference;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Types;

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
        private ILookup<string, PlcType> types;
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
            types = null; // Never carry type proxies across an import or a deletion.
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

        internal enum Peer { Missing, Other, LocalBlock, ExternalBlock, LocalUdt, UnverifiedUdt }

        internal static bool MatchesType<T>(ILookup<string, T> types, string name, T type) where T : class
        {
            if (type == null || string.IsNullOrWhiteSpace(name)) return false;
            var matches = types[name];
            return matches.Count() == 1 && matches.First().Equals(type);
        }

        private Peer Resolve(object underlying)
        {
            if (underlying is PlcBlock block)
                return blocks.TryGetValue(block.Name, out var known) && known.Equals(block)
                    ? Peer.LocalBlock : Peer.ExternalBlock;
            if (underlying is PlcType type)
            {
                if (types == null) types = Portal.Types(software.TypeGroup).ToLookup(t => t.Name, StringComparer.Ordinal);
                return MatchesType(types, type.Name, type) && type.IsConsistent
                    ? Peer.LocalUdt : Peer.UnverifiedUdt;
            }
            return underlying == null ? Peer.Missing : Peer.Other;
        }

        // The same peer can occur at several locations with different directions.
        // Only a verified type dependency is exempt from the block-instance check.
        internal static IEnumerable<(string From, string To)> BlockEdges(string target, string blockName, Peer peer,
            IEnumerable<(ReferenceType Type, Access Access)> locations, Func<string> context)
        {
            bool any = false;
            foreach (var location in locations)
            {
                any = true;
                var type = location.Type;
                bool outgoing = type == ReferenceType.Uses || type == ReferenceType.InstanceType;
                bool incoming = type == ReferenceType.UsedBy || type == ReferenceType.TypeInstance;
                if (outgoing && peer == Peer.LocalUdt) continue;
                // Preserve the existing handling of outgoing tags and text-only member uses.
                if (type == ReferenceType.Uses && (peer == Peer.Other || peer == Peer.Missing)) continue;
                if ((!incoming && !outgoing) || peer != Peer.LocalBlock || string.IsNullOrWhiteSpace(blockName))
                {
                    string reason = incoming || outgoing ? "外部或无法定位的交叉引用" : "无法判定引用方向";
                    throw new InvalidDataException($"{reason} {target} ReferenceType={type} Access={location.Access} Peer={peer} {context()}");
                }
                yield return incoming ? (blockName, target) : (target, blockName);
            }
            if (!any) throw new InvalidDataException($"交叉引用缺少位置 {target} Peer={peer} {context()}");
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
            var root = result.Sources[0];
            foreach (var source in Descendants(root))
                foreach (var reference in source.References)
                {
                    var underlying = reference.UnderlyingObject;
                    var peer = Resolve(underlying);
                    string Context() => $"Scope={(ReferenceEquals(root, source) ? "Root" : "Member")} Source={source.Name} " +
                        $"Device={reference.Device} Name={reference.Name} TypeName={reference.TypeName} " +
                        $"Underlying={underlying?.GetType().Name ?? "null"}";
                    foreach (var edge in BlockEdges(name, (underlying as PlcBlock)?.Name, peer,
                        reference.Locations.Select(l => (l.ReferenceType, l.Access)), Context))
                        yield return edge;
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
