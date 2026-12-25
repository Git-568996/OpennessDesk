using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Siemens.Engineering.CrossReference;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Types;
using Relation = OpennessDesk.RetireEdge.Relation;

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
        private readonly Dictionary<string, RetireBlock> inventory = new Dictionary<string, RetireBlock>(StringComparer.Ordinal);
        private ILookup<string, PlcType> types;
        private ILookup<string, PlcType> Types => types ??
            (types = Portal.Types(software.TypeGroup).ToLookup(t => t.Name, StringComparer.Ordinal));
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
            inventory.Clear();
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
                    var entry = new RetireBlock(name, kind, number, path, instance, identity);
                    inventory.Add(name, entry);
                    result.Add(entry);
                }
                foreach (var child in group.Groups) Walk(child, path + "/" + Uri.EscapeDataString(child.Name));
            }
            Walk(software.BlockGroup, "");
            // InstanceOfName can also designate a UDT. Do not decide ownership
            // from a display name, or when the type namespace is ambiguous.
            var selected = new HashSet<string>(plan.Rows.Select(r => r.Name), StringComparer.Ordinal);
            foreach (var db in result.Where(b => b.InstanceOf != null))
            {
                if (!selected.Contains(db.Name) && !selected.Contains(db.InstanceOf)) continue;
                inventory.TryGetValue(db.InstanceOf, out var owner);
                var candidates = Types.Where(g => string.Equals(g.Key, db.InstanceOf, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(g => g).ToArray();
                if (candidates.Length > 1 || (candidates.Length == 1 && !candidates[0].IsConsistent) ||
                    result.Any(b => b.Name != db.InstanceOf && string.Equals(b.Name, db.InstanceOf, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException($"实例类型不唯一或不一致 {db.Name} InstanceOfName={db.InstanceOf}");
                db.RequireOwner(owner, candidates.SingleOrDefault()?.Name);
                if (owner != null && (!(blocks[owner.Name] is FB) || !blocks[owner.Name].IsConsistent ||
                    result.Count(b => b.Slot == owner.Slot) != 1))
                    throw new InvalidDataException($"所属 FB 不唯一或不一致 {db.Name} InstanceOfName={db.InstanceOf} Owner={owner.Key}");
            }
            return result.ToArray();
        }

        private static IEnumerable<(SourceObject Source, int Depth, string Path)> Descendants(
            SourceObject source, int depth = 0, string parent = null)
        {
            string path = parent == null ? source.Name : parent + "/" + source.Name;
            yield return (source, depth, path);
            foreach (var child in source.Children)
                foreach (var item in Descendants(child, depth + 1, path)) yield return item;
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
                return MatchesType(Types, type.Name, type) && type.IsConsistent
                    ? Peer.LocalUdt : Peer.UnverifiedUdt;
            }
            return underlying == null ? Peer.Missing : Peer.Other;
        }

        // The same peer can occur at several locations with different directions.
        // Only a verified type dependency is exempt from the block-instance check.
        internal static IEnumerable<RetireEdge> BlockEdges(RetireBlock target, RetireBlock other, Peer peer,
            bool root, IEnumerable<(ReferenceType Type, Access Access, string Location, bool Direct)> locations, string context)
        {
            bool any = false;
            foreach (var location in locations)
            {
                any = true;
                var type = location.Type;
                if ((type == ReferenceType.Uses || type == ReferenceType.InstanceType) && peer == Peer.LocalUdt) continue;
                // Preserve the existing handling of outgoing tags and text-only member uses.
                if (type == ReferenceType.Uses && (peer == Peer.Other || peer == Peer.Missing)) continue;
                string detail = $"Query={target.Key} {target.Name} ReferenceType={type} Access={location.Access} " +
                    $"Peer={peer} {context} Direct={location.Direct} {location.Location}";
                Relation relation;
                switch (type)
                {
                    case ReferenceType.Uses: relation = Relation.Uses; break;
                    case ReferenceType.UsedBy: relation = Relation.UsedBy; break;
                    case ReferenceType.TypeInstance: relation = Relation.TypeInstance; break;
                    case ReferenceType.InstanceType: relation = Relation.InstanceType; break;
                    default: throw new InvalidDataException("无法判定引用方向 " + detail);
                }
                if (peer != Peer.LocalBlock || other == null)
                    throw new InvalidDataException("外部或无法定位的交叉引用 " + detail);
                yield return RetireEdge.Location(target, other, relation, root && location.Direct,
                    location.Access == Access.Declaration,
                    $"{detail} Other={other.Key} {other.Name} InstanceOfName={target.InstanceOf ?? other.InstanceOf ?? "-"}");
            }
            if (!any) throw new InvalidDataException($"交叉引用缺少位置 {target.Name} Peer={peer} {context}");
        }

        public IEnumerable<RetireEdge> References(string name)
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
            foreach (var (source, depth, path) in Descendants(result.Sources[0]))
                foreach (var reference in source.References)
                {
                    var underlying = reference.UnderlyingObject;
                    var peer = Resolve(underlying);
                    var other = peer == Peer.LocalBlock ? inventory[((PlcBlock)underlying).Name] : null;
                    bool root = depth == 0 && source.Name == name && other != null && reference.Name == other.Name;
                    string context = $"Scope={(depth == 0 ? "Root" : "Member")} Depth={depth} Source={path} " +
                        $"Device={reference.Device} Name={reference.Name} TypeName={reference.TypeName} " +
                        $"Underlying={underlying?.GetType().Name ?? "null"} BlockRoots={root}";
                    foreach (var edge in BlockEdges(inventory[name], other, peer, root,
                        reference.Locations.Select(l => {
                            var alias = l.ReferencedAs;
                            return (l.ReferenceType, l.Access,
                                $"Location={l.Name} ReferenceLocation={l.ReferenceLocation} ReferencedAs={alias?.GetType().Name ?? "-"}",
                                alias == null || target.Equals(alias) || (underlying != null && underlying.Equals(alias)));
                        }), context))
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
