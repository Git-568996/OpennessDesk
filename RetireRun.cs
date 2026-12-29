using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace OpennessDesk
{
    // Materialize values before the first mutation. Never use a live Openness
    // proxy as the "before" side of a comparison.
    internal sealed class RetireBlock
    {
        internal readonly string Name, Kind, Key, Slot, Group, InstanceOf, Identity, DataType, Address;
        internal RetireBlock(string name, string kind, int number, string group, string instanceOf, string identity,
            string dataType = null, string address = null)
        {
            Name = name;
            Kind = kind;
            DataType = dataType;
            Address = address;
            Key = kind == "UDT" ? RetirePlan.TypeKey(name) :
                kind + "#" + (kind == "Tag" ? address : number.ToString(CultureInfo.InvariantCulture));
            Slot = kind == "Tag" || kind == "UDT" ? Key :
                RetirePlan.NumberSlot(kind, number.ToString(CultureInfo.InvariantCulture));
            Group = group;
            InstanceOf = instanceOf;
            Identity = identity;
        }

        internal bool IsInstanceOf(RetireBlock owner) => Kind == "InstanceDB" && owner.Kind == "FB" &&
            !string.IsNullOrWhiteSpace(InstanceOf) && InstanceOf == owner.Name;

        internal void RequireOwner(RetireBlock block, string uniqueUdt)
        {
            if (Kind == "InstanceDB" && !string.IsNullOrWhiteSpace(InstanceOf) &&
                (block == null ? uniqueUdt == InstanceOf : uniqueUdt == null && IsInstanceOf(block))) return;
            throw new InvalidDataException($"无法唯一确认实例归属 {Key} {Name} InstanceOfName={InstanceOf} " +
                $"Block={block?.Key ?? "-"} UDT={uniqueUdt ?? "-"}");
        }

        internal static string Fingerprint(string project, string cpu, string plc, string group, string name,
            string kind, int number, string language, string instanceOf, IEnumerable<(string Id, string Value)> values)
        {
            var parts = values.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();
            if (parts.Length == 0 || parts.Any(p => string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Value)) ||
                parts.Select(p => p.Id).Distinct().Count() != parts.Length ||
                ((kind == "OB" || kind == "FB" || kind == "FC") && !parts.Any(p => p.Id == "Code" || p.Id == "ProgramCode")) ||
                ((kind == "InstanceDB" || kind == "GlobalDB" || kind == "UDT") && !parts.Any(p => p.Id == "Interface")))
                throw new InvalidDataException("无法取得完整的块指纹 " + name);
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, new UTF8Encoding(false, true)))
            {
                foreach (var field in new[] { "OpennessDesk/retire/1", project, cpu, plc, group, name, kind,
                    number.ToString(CultureInfo.InvariantCulture), language, instanceOf ?? "" }) writer.Write(field);
                foreach (var part in parts) { writer.Write(part.Id); writer.Write(part.Value); }
                writer.Flush();
                return RetirePlan.Digest(stream.ToArray());
            }
        }
    }

    // Keep the original query and location with the edge until order checking.
    // In particular a type declaration and a code access may share both endpoints.
    internal sealed class RetireEdge
    {
        internal enum Relation { Uses, UsedBy, InstanceType, TypeInstance }
        internal readonly string From, To, Evidence;
        internal readonly bool Reoriented, LocalProjection;

        internal RetireEdge(string from, string to, string evidence, bool reoriented = false, bool localProjection = false)
        {
            From = from;
            To = to;
            Evidence = evidence;
            Reoriented = reoriented;
            LocalProjection = localProjection;
        }

        internal static RetireEdge Instance(RetireBlock db, RetireBlock owner)
        {
            if (!db.IsInstanceOf(owner) && !(db.Kind == "InstanceDB" && owner.Kind == "UDT" && db.InstanceOf == owner.Name))
                throw new InvalidDataException($"无法核实实例归属 {db.Key} {db.Name} InstanceOfName={db.InstanceOf} {owner.Key} {owner.Name}");
            return new RetireEdge(db.Name, owner.Name, $"Inventory={db.Key} InstanceOfName={db.InstanceOf} Owner={owner.Key}");
        }

        // Only a whole-block type declaration can stand for the DB's ownership.
        // An FB can genuinely read its own instance DB, including via a member.
        internal static RetireEdge Location(RetireBlock source, RetireBlock other, Relation relation,
            bool root, bool declaration, string evidence)
        {
            bool incoming = relation == Relation.UsedBy || relation == Relation.TypeInstance;
            if (!incoming && relation != Relation.Uses && relation != Relation.InstanceType)
                throw new InvalidDataException("无法判定引用方向 " + evidence);
            bool typeRelation = relation == Relation.TypeInstance || relation == Relation.InstanceType;
            var from = incoming ? other : source;
            var to = incoming ? source : other;
            if (typeRelation && root && ((source.Kind == "FB" && other.Kind == "InstanceDB") ||
                (source.Kind == "InstanceDB" && other.Kind == "FB")))
            {
                var db = source.Kind == "InstanceDB" ? source : other;
                var fb = source.Kind == "FB" ? source : other;
                if (!db.IsInstanceOf(fb))
                    throw new InvalidDataException($"根对象类型关系与实例归属不符 {db.Name} InstanceOfName={db.InstanceOf} FB={fb.Name} {evidence}");
                if (declaration && from == fb)
                    return new RetireEdge(db.Name, fb.Name,
                        $"Rule=InstanceDeclaration Raw={fb.Name}→{db.Name} InstanceOfName={db.InstanceOf} {evidence}", true);
            }
            return new RetireEdge(from.Name, to.Name, evidence);
        }
    }

    internal interface IRetireStore
    {
        string Plc { get; }
        RetireBlock[] Read(bool fingerprints, string target = null);
        IEnumerable<RetireEdge> References(string name);
        void Delete(RetirePlan.Row target);
    }

    // Keep only materialized values across Close/Open and the original/copy boundary.
    internal sealed class RetireRun
    {
        private readonly RetirePlan plan;
        private readonly Action<string> audit;
        private readonly Dictionary<string, RetireBlock> remaining = new Dictionary<string, RetireBlock>(StringComparer.Ordinal);
        private string reviewed, baseline;
        private bool prepared, executed, verified, copyProven, consumed, compiled, saved, reopenedClean;
        internal readonly bool Original;
        internal bool CanDelete => !plan.Review && prepared && !executed && (!Original || copyProven);

        internal RetireRun(RetirePlan plan, Request request, TrialCopy copy, string plc, Action<string> audit)
            : this(plan, plc, audit, false)
        {
            plan.RequireScope(request, copy, plc);
        }

        private RetireRun(RetirePlan plan, string plc, Action<string> audit, bool original)
        {
            this.plan = plan;
            Original = original;
            this.audit = line => audit($"retire scope={(original ? "Original" : "Copy")} PLC={plc} ManifestSHA256={plan.Hash} " + line);
        }

        internal static RetireRun ForCleanup(RetirePlan plan, Request request, string plc, Action<string> audit)
        {
            plan.RequireCleanup(request, plc);
            return new RetireRun(plan, plc, audit, true);
        }

        // A TSV alone never permits a transaction in the original. Consume the
        // successful rehearsal only once, for this exact in-memory request.
        internal void AcceptRehearsal(RetireRun copy, IRetireStore store)
        {
            if (!Original || reviewed == null || prepared || copy == null || copy.Original || copy.plan != plan ||
                copy.consumed || !copy.executed || !copy.verified || copy.baseline != baseline || copy.reviewed != reviewed)
                throw new UnauthorizedAccessException("原工程清理缺少本次同一基线的副本实删、保存和重开验证。");
            copy.consumed = true;
            Inspect(store, true);
            audit("stage=RehearsalVerified BaselineSHA256=" + baseline);
            copyProven = true;
        }

        private static string Snapshot(IEnumerable<RetireBlock> blocks)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, new UTF8Encoding(false, true)))
            {
                foreach (var b in blocks.OrderBy(b => b.Name, StringComparer.Ordinal))
                {
                    if (string.IsNullOrEmpty(b.Identity)) throw new InvalidDataException("对象缺少身份摘要 " + b.Name);
                    foreach (string value in new[] { b.Key, b.Name, b.Group, b.InstanceOf, b.DataType, b.Address, b.Identity })
                        writer.Write(value ?? "");
                }
                writer.Flush();
                return RetirePlan.Digest(stream.ToArray());
            }
        }

        private static string OwnerDigest(List<string> locations)
        {
            if (locations.Count == 0) return "-";
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, new UTF8Encoding(false, true)))
            {
                foreach (var value in locations.OrderBy(s => s, StringComparer.Ordinal)) writer.Write(value);
                writer.Flush();
                return RetirePlan.Digest(stream.ToArray());
            }
        }

        private bool JointProjection(RetireEdge edge, RetireBlock db, RetireBlock fb)
        {
            // A four-column selection can be promoted during review. A signed-off
            // six-column list can never absorb a new projection without evidence.
            return (plan.Extended || plan.Review) && edge.LocalProjection && !edge.Reoriented &&
                !string.IsNullOrWhiteSpace(edge.Evidence) &&
                db.IsInstanceOf(fb) && db.Name == edge.To && fb.Name == edge.From &&
                plan.Rows.Any(r => r.Name == db.Name && r.Key == db.Key) &&
                plan.Rows.Any(r => r.Name == fb.Name && r.Key == fb.Key);
        }

        private void RequirePlc(IRetireStore store)
        {
            if (store.Plc != plan.Plc) throw new InvalidDataException("退役目标 PLC 已变化。");
        }

        // Check both before any import and after the optional incremental import.
        // The latter may add new callers even though no target name was imported.
        internal void Inspect(IRetireStore store, bool afterImport)
        {
            RequirePlc(store);
            if ((reviewed != null) != afterImport || prepared) throw new InvalidOperationException("退役预检阶段不符。");
            string stage = afterImport ? "BeforeRetire" : "Baseline";
            audit($"stage={stage} Check=Started");
            var blocks = store.Read(true);
            if (blocks.Select(b => b.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != blocks.Length)
                throw new InvalidDataException("PLC 对象名重复，无法唯一确认退役范围。");
            if (plan.Cleanup)
            {
                var fingerprint = Snapshot(blocks);
                if (afterImport && fingerprint != baseline)
                    throw new InvalidDataException("清理前对象与归档时不一致。");
                baseline = fingerprint;
                audit($"stage={stage} BaselineSHA256={baseline}");
            }
            var names = blocks.ToDictionary(b => b.Name, StringComparer.OrdinalIgnoreCase);
            var callers = plan.Rows.ToDictionary(r => r.Name, r => new Dictionary<string, RetireEdge>(StringComparer.Ordinal));
            var reads = plan.Rows.ToDictionary(r => r.Name, r => new List<string>());
            var idle = new HashSet<string>(plan.Rows.Where(r => r.Kind == "Tag").Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
            void Add(RetireEdge edge)
            {
                if (idle.Contains(edge.From) || idle.Contains(edge.To))
                    throw new InvalidDataException($"标签仍有引用 {edge.From} → {edge.To} {edge.Evidence}");
                if (edge.LocalProjection && names.TryGetValue(edge.To, out var db) && names.TryGetValue(edge.From, out var fb)
                    && JointProjection(edge, db, fb))
                {
                    audit($"stage={stage} LocalProjection={edge.From}→{edge.To} {edge.Evidence}");
                    reads[edge.To].Add(edge.Evidence);
                    return;
                }
                if (edge.Reoriented)
                    audit($"stage={stage} Edge={edge.From}→{edge.To} {edge.Evidence}");
                if (callers.TryGetValue(edge.To, out var incoming) && !incoming.ContainsKey(edge.From))
                    incoming.Add(edge.From, edge);
            }
            foreach (var row in plan.Rows)
            {
                if (!names.TryGetValue(row.Name, out var block) || block.Name != row.Name || block.Key != row.Key ||
                    blocks.Count(b => b.Slot == row.Slot) != 1 || block.Kind != row.Kind ||
                    (row.Kind == "Tag" && (block.Group != row.Table || block.DataType != row.DataType || block.Address != row.Address)) ||
                    string.IsNullOrEmpty(block.Identity) || (!plan.Review && row.Identity != block.Identity))
                    throw new InvalidDataException("退役对象不存在或类型、编号、名称、表、地址或身份摘要不符 " + row.Key + " " + row.Name);
                if (row.Kind == "UDT") RetireTypeRules.RequireNoTagUse(row.Name, blocks);
                foreach (var edge in store.References(row.Name)) Add(edge);
            }
            // An instance DB is a dependent even if no code calls it.
            var retainedOwners = new HashSet<string>(StringComparer.Ordinal);
            foreach (var block in blocks.Where(b => b.InstanceOf != null))
                if (names.TryGetValue(block.InstanceOf, out var owner) && (owner.Kind == "FB" || owner.Kind == "UDT") &&
                    (callers.ContainsKey(owner.Name) || callers.ContainsKey(block.Name)))
                {
                    Add(RetireEdge.Instance(block, owner));
                    if (owner.Kind == "FB" && !callers.ContainsKey(owner.Name)) retainedOwners.Add(owner.Name);
                }
            foreach (var owner in retainedOwners)
                foreach (var edge in store.References(owner)) Add(edge);

            bool promote = plan.Review && !plan.Extended && reads.Values.Any(list => list.Count != 0);
            if (promote) audit($"stage={stage} ReviewFormat=Extended Reason=LocalProjection");
            // Report all known offending pairs together. Never infer absence of
            // an edge when acquisition failed or a location was unresolvable.
            int conflicts = 0;
            string firstConflict = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in plan.Rows)
            {
                var incoming = callers[row.Name];
                foreach (var edge in incoming.Values)
                {
                    string name = edge.From;
                    if (seen.Contains(name)) continue;
                    string reason = "存在清单外引用";
                    string reverse = "";
                    if (callers.TryGetValue(name, out var other))
                    {
                        reason = "退役顺序错误或存在循环引用";
                        if (other.TryGetValue(row.Name, out var opposite))
                        {
                            reason = "存在双向或自引用，调整顺序无法解决";
                            reverse = $" Opposite={row.Name}→{name} {opposite.Evidence}";
                        }
                    }
                    string detail = $"{reason} {name} → {row.Name} {edge.Evidence}{reverse}";
                    audit($"stage={stage} Check=Rejected {detail}");
                    if (conflicts++ == 0) firstConflict = detail;
                }
                seen.Add(row.Name);
            }
            if (conflicts != 0)
                throw new InvalidDataException(firstConflict + (conflicts == 1 ? "" : $"。共 {conflicts} 组冲突，详见 Check=Rejected。"));
            var lines = new List<string> { plan.Extended || promote ? RetirePlan.ExtendedHeader : RetirePlan.Header };
            foreach (var row in plan.Rows)
            {
                var incoming = callers[row.Name];
                string expected = incoming.Count == 0 ? "-" :
                    string.Join(",", plan.Rows.Where(r => incoming.ContainsKey(r.Name)).Select(r => r.Key));
                if (!plan.Review && row.Callers != expected)
                    throw new InvalidDataException($"退役引用关系不符 {row.Name}  实际 ReferencedBy={expected}");
                string ownerReads = plan.Extended || promote ? OwnerDigest(reads[row.Name]) : null;
                if (!plan.Review && row.OwnerReads != ownerReads)
                    throw new InvalidDataException("实例成员投影位置、方向或归属变化 " + row.Name);
                string line = row.Line(names[row.Name].Identity, expected, ownerReads, promote);
                lines.Add(line);
                audit($"stage={stage} {line}");
            }
            string result = string.Join("\r\n", lines) + "\r\n";
            if (afterImport)
            {
                if (result != reviewed) throw new InvalidDataException("两次预检的退役对象身份或引用关系发生变化。");
                foreach (var block in blocks) remaining.Add(block.Name, block);
                prepared = true;
            }
            else reviewed = result;
        }

        // The caller owns the transaction. Check the full structural delta before
        // requesting commit, so implicit/cascaded deletion cannot be accepted.
        internal void Delete(IRetireStore store, Action guard)
        {
            RequirePlc(store);
            if (!CanDelete) throw new UnauthorizedAccessException("退役尚未通过双重预检或已执行。");
            executed = true;
            foreach (var row in plan.Rows)
            {
                guard();
                audit($"stage=DeleteCheck {row.Key} {row.Name}");
                // A previous delete could have changed this block without renaming it.
                Compare(store, false, row.Name);
                var block = remaining[row.Name];
                var edges = store.References(row.Name);
                if (block.InstanceOf != null && remaining.TryGetValue(block.InstanceOf, out var owner) &&
                    block.IsInstanceOf(owner))
                    edges = edges.Concat(store.References(owner.Name));
                var reads = new List<string>();
                foreach (var edge in edges.Where(e => row.Kind == "Tag" || e.To == row.Name))
                {
                    if (!remaining.TryGetValue(edge.From, out var fb) || !JointProjection(edge, block, fb))
                        throw new InvalidDataException($"删除前仍有引用 {edge.From} → {row.Name} {edge.Evidence}");
                    reads.Add(edge.Evidence);
                }
                if (plan.Extended && OwnerDigest(reads) != row.OwnerReads)
                    throw new InvalidDataException("删除前实例成员投影已变化 " + row.Name);
                if (row.Kind == "UDT") RetireTypeRules.RequireNoTagUse(row.Name, remaining.Values);
                if ((block.Kind == "FB" || block.Kind == "UDT") && remaining.Values.Any(b =>
                    string.Equals(b.InstanceOf, row.Name, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("删除前仍有实例指向 " + row.Name);
                audit($"stage=DeletePending {row.Key} {row.Name} IdentitySHA256={row.Identity} ReferencedBy={row.Callers}");
                guard();
                store.Delete(row);
                remaining.Remove(row.Name);
                audit($"stage=DeleteReturned {row.Key} {row.Name} Commit=Pending");
            }
            Compare(store, true);
        }

        private void Compare(IRetireStore store, bool proof, string target = null)
        {
            RequirePlc(store);
            var current = store.Read(proof, target);
            if (current.Length != remaining.Count || current.Select(b => b.Name).Distinct().Count() != current.Length)
                throw new InvalidDataException("对象数量或唯一性与预期不符，可能有额外删除或新增。");
            foreach (var b in current)
                if (!remaining.TryGetValue(b.Name, out var old) || old.Key != b.Key || old.Group != b.Group ||
                    old.InstanceOf != b.InstanceOf || old.DataType != b.DataType || old.Address != b.Address ||
                    ((proof || target == b.Name || b.Kind == "Tag") &&
                    (string.IsNullOrEmpty(old.Identity) || b.Identity != old.Identity)))
                    throw new InvalidDataException("出现非预期的对象或保留对象发生变化 " + b.Name);
        }

        internal void Verify(IRetireStore store, string stage)
        {
            if (!prepared || (!plan.Review && (!executed || plan.Rows.Any(r => remaining.ContainsKey(r.Name)))))
                throw new InvalidOperationException("未完成退役核验。");
            if (plan.Cleanup && !Original && ((stage == "Saved" && !compiled) ||
                (stage == "ReopenBeforeCompile" && !saved) ||
                (stage == "Reopened" && !reopenedClean)))
                throw new InvalidOperationException("缺少本次副本编译、保存或重开校验。");
            audit($"stage={stage} Check=Started");
            Compare(store, true);
            audit($"stage={stage} Check=Passed Removed={(plan.Review ? 0 : plan.Rows.Count)} Remaining={remaining.Count}");
            if (stage == "Compiled") compiled = true;
            if (stage == "Saved") saved = true;
            if (stage == "ReopenBeforeCompile") reopenedClean = true;
            if (!Original && stage == "Reopened") verified = true;
        }

        internal void PublishReview(DirectoryInfo folder)
        {
            if (!plan.Review || !verified) throw new InvalidOperationException("预审未完成。");
            Paths.RejectLink(folder.FullName);
            string path = Path.Combine(folder.FullName, "RetireReview.tsv");
            byte[] bytes = new UTF8Encoding(false, true).GetBytes(reviewed);
            if (bytes.Length > RetirePlan.MaxBytes) throw new InvalidDataException("生成的退役清单超过 1 MiB。");
            using (var stream = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(bytes, 0, bytes.Length);
            audit("stage=ReviewOnly 未删除  Review=" + path + "  SHA-256 " + RetirePlan.Digest(bytes));
        }
    }
}
