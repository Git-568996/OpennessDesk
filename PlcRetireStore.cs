using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.CrossReference;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using Relation = OpennessDesk.RetireEdge.Relation;

namespace OpennessDesk
{
    // Keep the original project path as a digest input. The caller owns the
    // exclusive session, project selection and write authorization.
    internal sealed class PlcRetireStore : IRetireStore
    {
        private readonly string original, cpu;
        private readonly PlcSoftware software;
        private readonly RetirePlan plan;
        private readonly Action guard;
        private readonly RetireTags tags;
        private readonly RetireTypes typeStore;
        private readonly DirectoryInfo scratch;
        private readonly Dictionary<string, (string Db, string OwnerName, string Owner, RetireProjection Proof)> projections =
            new Dictionary<string, (string, string, string, RetireProjection)>(StringComparer.Ordinal);
        private readonly Dictionary<string, (string Identity, RetireDeclarationXml Xml)> declarationXml =
            new Dictionary<string, (string, RetireDeclarationXml)>(StringComparer.Ordinal);
        private bool canExport;
        private readonly Dictionary<string, PlcBlock> blocks = new Dictionary<string, PlcBlock>(StringComparer.Ordinal);
        private readonly Dictionary<string, RetireBlock> inventory = new Dictionary<string, RetireBlock>(StringComparer.Ordinal);
        private readonly Dictionary<string, RetireBlock> selectedBlocks = new Dictionary<string, RetireBlock>(StringComparer.Ordinal);
        private readonly Dictionary<string, RetireBlock[]> declarations = new Dictionary<string, RetireBlock[]>(StringComparer.Ordinal);
        private ILookup<string, PlcType> types;
        private ILookup<string, PlcType> Types => types ??
            (types = Portal.Types(software.TypeGroup).ToLookup(t => t.Name, StringComparer.Ordinal));
        public string Plc => software.Name;

        internal PlcRetireStore(string original, string cpu, PlcSoftware software, RetirePlan plan, Action guard,
            DirectoryInfo scratch)
        {
            this.original = original;
            this.cpu = cpu;
            this.software = software;
            this.plan = plan;
            this.guard = guard;
            this.scratch = scratch;
            if (plan.HasTypes || plan.Rows.Any(r => r.Kind == "GlobalDB"))
                typeStore = new RetireTypes(software, original, cpu, plan, guard);
            if (plan.HasTags || plan.Cleanup || typeStore != null)
                tags = new RetireTags(software, original, cpu, plan, guard);
        }

        private static bool Supported(PlcBlock block) =>
            (block is OB || block is FB || block is FC || block is InstanceDB || block is GlobalDB) && !block.IsKnowHowProtected &&
            new[] { "STL", "LAD", "FBD", "SCL", "GRAPH", "DB", "FBD_IEC", "LAD_IEC" }
                .Contains(block.ProgrammingLanguage.ToString());

        public RetireBlock[] Read(bool fingerprints, string target = null)
        {
            guard();
            string plc = Plc;
            var result = new List<RetireBlock>();
            blocks.Clear();
            inventory.Clear();
            selectedBlocks.Clear();
            declarations.Clear();
            types = null; // Never carry type proxies across an import or a deletion.
            canExport = fingerprints;
            if (fingerprints)
            {
                projections.Clear();
                declarationXml.Clear();
            }
            // Inside the transaction we can only reuse a preflight proof if
            // both current fingerprints still match the exact XML witnesses.
            string proofOwner = target != null && projections.ContainsKey(target)
                ? projections[target].OwnerName : null;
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
                    if (fingerprints || target == name || proofOwner == name || declarationXml.ContainsKey(name))
                    {
                        bool retiring = plan.Rows.Any(r => r.Name == name);
                        if (!b.IsConsistent || (retiring && !Supported(b)))
                            throw new InvalidDataException("块不一致，或退役目标受保护、类型或语言不受支持 " + name);
                        if (retiring && b is GlobalDB global) RetireTypes.RequireGlobal(global);
                        var service = b.GetService<FingerprintProvider>() ??
                            throw new InvalidDataException("缺少块指纹服务 " + name);
                        var parts = service.GetFingerprints().Select(f => (Id: f.Id.ToString(), f.Value)).ToArray();
                        if (retiring && b is GlobalDB && parts.Any(p => p.Id == "LibraryType"))
                            throw new InvalidDataException("GlobalDB 仍关联库类型，无法核实库外依赖 " + name);
                        identity = RetireBlock.Fingerprint(original, cpu, plc, path, name, kind, number,
                            b.ProgrammingLanguage.ToString(), b is GlobalDB ? b.Namespace : instance, parts);
                    }
                    var entry = new RetireBlock(name, kind, number, path, instance, identity);
                    inventory.Add(name, entry);
                    result.Add(entry);
                }
                foreach (var child in group.Groups) Walk(child, path + "/" + Uri.EscapeDataString(child.Name));
            }
            Walk(software.BlockGroup, "");
            foreach (var row in plan.Rows)
                if (inventory.TryGetValue(row.Name, out var item) && row.Key == item.Key &&
                    result.Count(b => b.Slot == item.Slot) == 1)
                    selectedBlocks.Add(item.Name, item);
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
            if (typeStore != null)
                foreach (var item in typeStore.Read(fingerprints, target,
                    new HashSet<string>(declarationXml.Keys, StringComparer.Ordinal)))
                {
                    if (inventory.ContainsKey(item.Name))
                        throw new InvalidDataException("块与 UDT 同名，无法确认引用对象 " + item.Name);
                    inventory.Add(item.Name, item);
                    result.Add(item);
                }
            if (tags != null) result.AddRange(tags.Read());
            return result.ToArray();
        }

        private static string Field(string value) => Uri.EscapeDataString(value ?? "");

        private static IEnumerable<(SourceObject Source, int Depth, string Path, bool Identified)> Descendants(
            SourceObject source, object target, string plc, int depth = 0, string parent = null, bool identified = true)
        {
            var underlying = CrossReferenceGuard.Source(source);
            identified &= (string.IsNullOrEmpty(source.Device) || source.Device == plc) &&
                !string.IsNullOrWhiteSpace(source.Name) &&
                (underlying == null || target.Equals(underlying) ||
                 (underlying is Siemens.Engineering.SW.Blocks.Interface.Member member && target is DataBlock db &&
                  depth == 1 && source.Name == "\"" + db.Name + "\"." + member.Name &&
                  member.Equals(db.Interface.Members.Find(member.Name))));
            string path = (parent == null ? "" : parent + "/") + Field(source.Name);
            yield return (source, depth, path, identified);
            foreach (var child in source.Children)
                foreach (var item in Descendants(child, target, plc, depth + 1, path, identified)) yield return item;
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
            bool root, IEnumerable<(ReferenceType Type, Access Access, string Location, bool Direct)> locations, string context,
            Func<RetireBlock, RetireBlock, string> instancePath = null)
        {
            bool any = false;
            foreach (var location in locations)
            {
                any = true;
                var type = location.Type;
                if ((type == ReferenceType.Uses || type == ReferenceType.InstanceType) && peer == Peer.LocalUdt &&
                    other == null && target.Kind != "UDT" && target.Kind != "GlobalDB") continue;
                // Preserve the existing handling of outgoing tags and text-only member uses.
                if (type == ReferenceType.Uses && (peer == Peer.Other || peer == Peer.Missing) &&
                    target.Kind != "UDT" && target.Kind != "GlobalDB") continue;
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
                if (other == null || (peer != Peer.LocalBlock && peer != Peer.LocalUdt) ||
                    (other.Kind == "UDT") != (peer == Peer.LocalUdt))
                    throw new InvalidDataException("外部或无法定位的交叉引用 " + detail);
                string evidence = $"{detail} Other={other.Key} {other.Name} InstanceOfName={target.InstanceOf ?? other.InstanceOf ?? "-"}";
                if ((target.Kind == "UDT" || other.Kind == "UDT" ||
                    target.Kind == "GlobalDB" || other.Kind == "GlobalDB") &&
                    (location.Access == Access.Unknown || location.Access == Access.Undefined ||
                     !Enum.IsDefined(typeof(Access), location.Access)))
                    throw new InvalidDataException("数据块或类型缺少明确的访问方式 " + evidence);
                if (target.Kind == "UDT" || other.Kind == "UDT")
                {
                    if ((type == ReferenceType.TypeInstance && target.Kind != "UDT") ||
                        (type == ReferenceType.InstanceType && other.Kind != "UDT"))
                        throw new InvalidDataException("UDT 类型关系与引用方向不符 " + evidence);
                    yield return RetireEdge.Location(target, other, relation, false, false, evidence);
                    continue;
                }
                // In an extended root query, a quoted/mismatched peer name
                // or an unresolved alias must not fall through as a member.
                if (instancePath != null && (!root || !location.Direct) &&
                    (type == ReferenceType.InstanceType || type == ReferenceType.TypeInstance) &&
                    ((target.Kind == "InstanceDB" && other.Kind == "FB") ||
                     (target.Kind == "FB" && other.Kind == "InstanceDB")))
                    throw new InvalidDataException("根对象实例关系名称或别名无法核实 " + evidence);
                // A nested FB is not the DB's owner. Only an independently
                // corroborated DB -> FB declaration may bypass the owner test.
                if (root && location.Direct && instancePath != null &&
                    ((type == ReferenceType.InstanceType && target.Kind == "InstanceDB" && other.Kind == "FB") ||
                     (type == ReferenceType.TypeInstance && target.Kind == "FB" && other.Kind == "InstanceDB")))
                {
                    var db = target.Kind == "InstanceDB" ? target : other;
                    var fb = target.Kind == "FB" ? target : other;
                    if (!db.IsInstanceOf(fb) && RetireRelations.Declaration(location.Access))
                    {
                        string path = instancePath(db, fb);
                        if (string.IsNullOrWhiteSpace(path))
                            throw new InvalidDataException("无法核实多重实例声明链 " + evidence);
                        yield return RetireEdge.Location(target, other, relation, false, false,
                            $"Rule=MultiInstance Path={path} {evidence}");
                        continue;
                    }
                }
                yield return RetireEdge.Location(target, other, relation, root && location.Direct,
                    location.Access == Access.Declaration, evidence);
            }
            if (!any) throw new InvalidDataException($"交叉引用缺少位置 {target.Name} Peer={peer} {context}");
        }

        private object Target(string name) => blocks.TryGetValue(name, out var block) ? (object)block :
            typeStore?.Find(name) ?? throw new InvalidDataException("交叉引用目标未清点 " + name);

        private SourceObject Query(string name)
        {
            guard();
            var target = Target(name);
            var service = (target is PlcType type ? type.GetService<CrossReferenceService>() :
                ((PlcBlock)target).GetService<CrossReferenceService>()) ??
                throw new InvalidDataException("缺少交叉引用服务 " + name);
            var result = service.GetCrossReferences(CrossReferenceFilter.AllObjects);
            if (result?.Sources == null || result.Sources.Count != 1 ||
                ((plan.Extended || typeStore != null) && result.Sources[0].Name != name) ||
                !target.Equals(CrossReferenceGuard.Source(result.Sources[0])))
                throw new InvalidDataException("交叉引用根对象缺失或不符 " + name);
            return result.Sources[0];
        }

        private IEnumerable<RetireBlock> Declarations(RetireBlock fb)
        {
            if (declarations.TryGetValue(fb.Name, out var cached)) return cached;
            var target = blocks[fb.Name];
            if (!(target is FB) || !target.IsConsistent)
                throw new InvalidDataException("无法确认多重实例声明所属 FB " + fb.Name);
            var found = new HashSet<RetireBlock>();
            foreach (var (source, _, path, identified) in Descendants(Query(fb.Name), target, Plc))
            {
                foreach (var reference in source.References)
                {
                    if (!(CrossReferenceGuard.Peer(reference, path, identified) is FB child) ||
                        Resolve(child) != Peer.LocalBlock || reference.Device != Plc ||
                        reference.Name != child.Name || !selectedBlocks.TryGetValue(child.Name, out var local) ||
                        !child.IsConsistent) continue;
                    if (reference.Locations.Any(l => l.ReferenceType == ReferenceType.InstanceType &&
                        RetireRelations.Declaration(l.Access) &&
                        RetireRelations.Direct(l.ReferencedAs, l.ReferencedAsName, target, fb.Name, child, child.Name)))
                        found.Add(local);
                }
            }
            return declarations[fb.Name] = found.OrderBy(b => b.Key, StringComparer.Ordinal).ToArray();
        }

        private string InstancePath(RetireBlock db, RetireBlock nested) =>
            RetireRelations.InstancePath(db, nested, selectedBlocks, Declarations);

        private bool Ownership(SourceObject root, RetireBlock db, RetireBlock fb)
        {
            if (root.Name != db.Name || (!string.IsNullOrEmpty(root.Device) && root.Device != Plc) ||
                !db.IsInstanceOf(fb)) return false;
            bool found = false;
            foreach (var r in root.References)
            {
                bool candidate = r.Name == fb.Name && r.Device == Plc;
                var peer = CrossReferenceGuard.Peer(r, Field(db.Name), candidate);
                if (candidate && blocks[fb.Name].Equals(peer) && r.Locations.Any(l =>
                    l.ReferenceType == ReferenceType.InstanceType &&
                    (l.Access == Access.InstanceDB || l.Access == Access.Declaration) &&
                    RetireRelations.Direct(l.ReferencedAs, l.ReferencedAsName, blocks[db.Name], db.Name, blocks[fb.Name], fb.Name)))
                    found = true;
            }
            return found;
        }

        private RetireProjection Projection(RetireBlock db, RetireBlock fb)
        {
            if (string.IsNullOrEmpty(db.Identity) || string.IsNullOrEmpty(fb.Identity))
                throw new InvalidDataException("成员访问缺少实例或 FB 指纹。");
            if (projections.TryGetValue(db.Name, out var saved))
            {
                if (saved.Db != db.Identity || saved.OwnerName != fb.Name || saved.Owner != fb.Identity)
                    throw new InvalidDataException("实例或所属 FB 指纹已变，不能复用局部位置证据。");
                return saved.Proof;
            }
            if (!canExport) throw new InvalidDataException("删除前出现预审未覆盖的成员投影。");
            var proof = WithXml(db, a => WithXml(fb, b => RetireProjection.Load(db, fb, a, b)));
            projections.Add(db.Name, (db.Identity, fb.Name, fb.Identity, proof));
            return proof;
        }

        private T WithXml<T>(RetireBlock block, Func<Stream, T> load)
        {
            if (!canExport) throw new InvalidDataException("事务内不能导出新的 XML 证据 " + block.Key);
            guard();
            var folder = Paths.NewFolder(scratch.FullName, "proof-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(folder.FullName, "object.xml");
            try
            {
                var target = Target(block.Name);
                guard();
                Paths.RejectLink(folder.FullName);
                if (target is PlcType type) type.Export(new FileInfo(path), ExportOptions.WithDefaults);
                else ((PlcBlock)target).Export(new FileInfo(path), ExportOptions.WithDefaults);
                Paths.RejectLink(folder.FullName);
                Paths.RejectLink(path);
                using (var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                    return load(input);
            }
            finally
            {
                Paths.RejectLink(folder.FullName);
                File.Delete(path);
                folder.Delete(false);
            }
        }

        private RetireDeclarationXml DeclarationXml(RetireBlock block)
        {
            if (string.IsNullOrEmpty(block.Identity) || !inventory.TryGetValue(block.Name, out var current) ||
                current != block)
                throw new InvalidDataException("UDT 声明缺少本轮清点身份或指纹 " + block.Key);
            if (declarationXml.TryGetValue(block.Name, out var cached))
            {
                if (cached.Identity != block.Identity)
                    throw new InvalidDataException("UDT 声明证据的身份已变化 " + block.Key);
                return cached.Xml;
            }
            if (!canExport) throw new InvalidDataException("删除前出现预审未覆盖的声明对象 " + block.Key);
            var obj = Target(block.Name);
            bool valid = obj is PlcType type
                ? type is PlcStruct && Resolve(type) == Peer.LocalUdt && !type.IsKnowHowProtected &&
                    string.IsNullOrEmpty(type.Namespace)
                : obj is PlcBlock b && Supported(b) && b.IsConsistent && string.IsNullOrEmpty(b.Namespace);
            if (!valid)
                throw new InvalidDataException("声明对象须为本 PLC 一致、未保护、无命名空间的块或 PlcStruct " + block.Key);
            var xml = WithXml(block, stream => RetireDeclarationXml.Load(block, stream));
            declarationXml.Add(block.Name, (block.Identity, xml));
            return xml;
        }

        private (string Proof, string[] Via) ProveDeclaration(SourceObject query, RetireBlock consumer, RetireBlock udt, string member)
        {
            RetireBlock owner = null;
            if (consumer.Kind == "InstanceDB")
            {
                var root = query.Name == consumer.Name ? query : Query(consumer.Name);
                if (string.IsNullOrWhiteSpace(consumer.InstanceOf) ||
                    !inventory.TryGetValue(consumer.InstanceOf, out owner) || !consumer.IsInstanceOf(owner) ||
                    inventory.Values.Count(b => b.Slot == owner.Slot) != 1 ||
                    Types.Any(g => string.Equals(g.Key, owner.Name, StringComparison.OrdinalIgnoreCase)) ||
                    !Ownership(root, consumer, owner))
                    throw new InvalidDataException("缺少唯一所属 FB、InstanceOfName 或根 InstanceType 证据 " + consumer.Key);
            }
            var via = new List<string>();
            RetireDeclarationXml Intermediate(string name)
            {
                if (!inventory.TryGetValue(name, out var type) || type.Kind != "UDT")
                    throw new InvalidDataException("当前 PLC 缺少唯一的中间 UDT " + name);
                via.Add(name);
                return DeclarationXml(type);
            }
            var proof = DeclarationXml(consumer).Prove(member, udt,
                owner == null ? null : DeclarationXml(owner), DeclarationXml(udt), Intermediate);
            return ($"{proof} ConsumerSHA256={consumer.Identity} OwnerSHA256={owner?.Identity ?? "-"} TypeSHA256={udt.Identity}",
                via.ToArray());
        }

        public IEnumerable<RetireEdge> References(string name)
        {
            if (plan.Rows.Any(r => r.Name == name && r.Kind == "Tag"))
            {
                tags.RequireUnused(name);
                yield break;
            }
            var target = Target(name);
            var item = inventory[name];
            var query = Query(name);
            // Children (e.g. members of a DB) can be text-only. Still inspect every
            // location. A name alone can never grant membership of this PLC.
            foreach (var (source, depth, path, identified) in Descendants(query, target, Plc))
                foreach (var reference in source.References)
                {
                    var underlying = CrossReferenceGuard.Peer(reference, path);
                    var peer = Resolve(underlying);
                    if (peer == Peer.Other || peer == Peer.Missing)
                    {
                        RetireRelations.RejectUnresolved(plan.Rows, name, reference.Name);
                        foreach (var l in reference.Locations)
                            RetireRelations.RejectUnresolved(plan.Rows, name, l.ReferencedAsName,
                                (l.ReferencedAs as PlcBlock)?.Name, (l.ReferencedAs as PlcType)?.Name);
                        if (!(underlying is PlcTag) && !(underlying is PlcConstant) && item.Kind == "FB" &&
                            selectedBlocks.Values.Any(b => b.IsInstanceOf(item)))
                            throw new InvalidDataException($"所属 FB 的引用缺少可核实的对象 {item.Key} {path} {reference.Name}");
                    }
                    if (plan.HasTags && (peer == Peer.Other || peer == Peer.Missing))
                    {
                        RetireTagRules.RejectMention(plan.Rows, name, reference.Name, (underlying as PlcTag)?.Name);
                        foreach (var l in reference.Locations)
                            RetireTagRules.RejectMention(plan.Rows, name, l.ReferencedAsName, (l.ReferencedAs as PlcTag)?.Name);
                    }
                    var other = peer == Peer.LocalBlock ? inventory[((PlcBlock)underlying).Name] :
                        peer == Peer.LocalUdt && typeStore != null ? inventory[((PlcType)underlying).Name] : null;
                    bool exact = other != null && reference.Name == other.Name;
                    bool root = depth == 0 && source.Name == name && exact;
                    bool joint = exact && selectedBlocks.ContainsKey(name) && selectedBlocks.ContainsKey(other.Name);
                    string context = $"Scope={(depth == 0 ? "Root" : "Member")} Depth={depth} Source={path} " +
                        $"Device={Field(reference.Device)} Name={Field(reference.Name)} TypeName={Field(reference.TypeName)} " +
                        $"Underlying={underlying?.GetType().Name ?? "null"} BlockRoots={root}";
                    if (other != null && (!string.IsNullOrEmpty(reference.Device) && reference.Device != Plc ||
                        !string.IsNullOrEmpty(source.Device) && source.Device != Plc))
                        throw new InvalidDataException($"交叉引用的 PLC 不一致 {item.Key} SourceDevice={Field(source.Device)} {context}");
                    foreach (var l in reference.Locations)
                    {
                        var alias = l.ReferencedAs;
                        string aliasName = l.ReferencedAsName;
                        bool direct = RetireRelations.Direct(alias, aliasName, target, name, underlying, other?.Name);
                        string details = $"Location={Field(l.Name)} ReferenceLocation={Field(l.ReferenceLocation)} Address={Field(l.Address)} " +
                            $"ReferencedAs={alias?.GetType().Name ?? "-"} AliasName={Field(aliasName)}";
                        bool dataTarget = item.Kind == "UDT" || item.Kind == "GlobalDB";
                        foreach (var edge in BlockEdges(item, other, peer, root,
                            new[] { (l.ReferenceType, l.Access, details, direct) }, context,
                            plan.Extended && depth == 0 ? (Func<RetireBlock, RetireBlock, string>)InstancePath : null))
                        {
                            if (typeStore != null && (dataTarget || other?.Kind == "UDT" || other?.Kind == "GlobalDB"))
                                yield return RetireRelations.BindData(edge, item, other, l.ReferenceType, l.Access,
                                    direct, identified, exact, depth, path, Plc, reference.Device, alias, aliasName,
                                    l.Address, l.Name, l.ReferenceLocation,
                                    (consumer, udt, member) => ProveDeclaration(query, consumer, udt, member));
                            else if (joint && depth > 0 && item.IsInstanceOf(other) && l.ReferenceType == ReferenceType.UsedBy &&
                                (l.Access == Access.Read || l.Access == Access.Write))
                                yield return RetireRelations.Project(item, other, edge, identified, Ownership(query, item, other),
                                    depth, path, Plc, reference.Device, alias, aliasName, l.Address, l.Name,
                                    () => Projection(item, other).Prove(source.Name, aliasName, l.ReferenceLocation, l.Access.ToString()));
                            else yield return edge;
                        }
                    }
                }
        }

        public void Delete(RetirePlan.Row target)
        {
            if (target.Kind == "UDT")
            {
                typeStore.Delete(target);
                return;
            }
            if (target.Kind == "Tag")
            {
                tags.Delete(target);
                return;
            }
            if (plan.Review || !plan.Rows.Contains(target) || !blocks.TryGetValue(target.Name, out var block) ||
                !Supported(block) || !block.IsConsistent || block.Name != target.Name ||
                block.GetType().Name + "#" + block.Number != target.Key)
                throw new InvalidDataException("删除前无法确认退役块 " + target.Name);
            if (block is GlobalDB global) RetireTypes.RequireGlobal(global);
            guard();
            block.Delete();
        }
    }
}
