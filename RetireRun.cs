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
        internal readonly string Name, Kind, Key, Slot, Group, InstanceOf, Identity;
        internal RetireBlock(string name, string kind, int number, string group, string instanceOf, string identity)
        {
            Name = name;
            Kind = kind;
            Key = kind + "#" + number.ToString(CultureInfo.InvariantCulture);
            Slot = RetirePlan.NumberSlot(kind, number.ToString(CultureInfo.InvariantCulture));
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
                ((kind == "OB" || kind == "FB") && !parts.Any(p => p.Id == "Code" || p.Id == "ProgramCode")) ||
                (kind == "InstanceDB" && !parts.Any(p => p.Id == "Interface")))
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
        internal readonly bool Reoriented;

        internal RetireEdge(string from, string to, string evidence, bool reoriented = false)
        {
            From = from;
            To = to;
            Evidence = evidence;
            Reoriented = reoriented;
        }

        internal static RetireEdge Instance(RetireBlock db, RetireBlock fb)
        {
            if (!db.IsInstanceOf(fb))
                throw new InvalidDataException($"无法核实实例归属 {db.Key} {db.Name} InstanceOfName={db.InstanceOf} {fb.Key} {fb.Name}");
            return new RetireEdge(db.Name, fb.Name, $"Inventory={db.Key} InstanceOfName={db.InstanceOf} Owner={fb.Key}");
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

    // One session for a newly restored copy. The same evidence survives Close/Open,
    // but no PLC object or Siemens service is carried across those calls.
    internal sealed class RetireRun
    {
        private readonly RetirePlan plan;
        private readonly Action<string> audit;
        private readonly Dictionary<string, RetireBlock> remaining = new Dictionary<string, RetireBlock>(StringComparer.Ordinal);
        private string reviewed;
        private bool prepared, executed, verified;

        internal RetireRun(RetirePlan plan, Request request, TrialCopy copy, string plc, Action<string> audit)
        {
            plan.RequireScope(request, copy, plc);
            this.plan = plan;
            this.audit = line => audit($"retire PLC={plc} ManifestSHA256={plan.Hash} " + line);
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
                throw new InvalidDataException("PLC 块名重复，无法唯一确认退役范围。");
            var names = blocks.ToDictionary(b => b.Name, StringComparer.OrdinalIgnoreCase);
            var callers = plan.Rows.ToDictionary(r => r.Name, r => new Dictionary<string, RetireEdge>(StringComparer.Ordinal));
            void Add(RetireEdge edge)
            {
                if (edge.Reoriented)
                    audit($"stage={stage} Edge={edge.From}→{edge.To} {edge.Evidence}");
                if (callers.TryGetValue(edge.To, out var incoming) && !incoming.ContainsKey(edge.From))
                    incoming.Add(edge.From, edge);
            }
            foreach (var row in plan.Rows)
            {
                if (!names.TryGetValue(row.Name, out var block) || block.Name != row.Name || block.Key != row.Key ||
                    blocks.Count(b => b.Slot == row.Slot) != 1 ||
                    string.IsNullOrEmpty(block.Identity) || (!plan.Review && row.Identity != block.Identity))
                    throw new InvalidDataException("退役块不存在或类型、编号、名称、身份摘要不符 " + row.Key + " " + row.Name);
                foreach (var edge in store.References(row.Name)) Add(edge);
            }
            // An instance DB is a dependent even if no code calls it.
            var retainedOwners = new HashSet<string>(StringComparer.Ordinal);
            foreach (var block in blocks.Where(b => b.InstanceOf != null))
                if (names.TryGetValue(block.InstanceOf, out var fb) && fb.Kind == "FB" &&
                    (callers.ContainsKey(fb.Name) || callers.ContainsKey(block.Name)))
                {
                    Add(RetireEdge.Instance(block, fb));
                    if (!callers.ContainsKey(fb.Name)) retainedOwners.Add(fb.Name);
                }
            foreach (var owner in retainedOwners)
                foreach (var edge in store.References(owner)) Add(edge);

            var lines = new List<string> { RetirePlan.Header };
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
                    throw new InvalidDataException(detail);
                }
                string expected = incoming.Count == 0 ? "-" :
                    string.Join(",", plan.Rows.Where(r => incoming.ContainsKey(r.Name)).Select(r => r.Key));
                if (!plan.Review && row.Callers != expected)
                    throw new InvalidDataException($"退役引用关系不符 {row.Name}  实际 ReferencedBy={expected}");
                seen.Add(row.Name);
                string line = row.Line(plan.Plc, names[row.Name].Identity, expected);
                lines.Add(line);
                audit($"stage={stage} {line}");
            }
            string result = string.Join("\r\n", lines) + "\r\n";
            if (afterImport)
            {
                if (result != reviewed) throw new InvalidDataException("增量导入后退役块身份或引用关系发生变化。");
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
            if (plan.Review || !prepared || executed) throw new UnauthorizedAccessException("退役尚未通过双重预检或已执行。");
            executed = true;
            foreach (var row in plan.Rows)
            {
                guard();
                audit($"stage=DeleteCheck {row.Key} {row.Name}");
                // A previous delete could have changed this block without renaming it.
                Compare(store, false, row.Name);
                var block = remaining[row.Name];
                var caller = store.References(row.Name).FirstOrDefault(e => e.To == row.Name);
                if (caller == null && block.InstanceOf != null && remaining.TryGetValue(block.InstanceOf, out var owner)
                    && block.IsInstanceOf(owner))
                    caller = store.References(owner.Name).FirstOrDefault(e => e.To == row.Name);
                if (caller != null)
                    throw new InvalidDataException($"删除前仍有引用 {caller.From} → {row.Name} {caller.Evidence}");
                if (block.Kind == "FB" && remaining.Values.Any(b =>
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
                throw new InvalidDataException("副本块数量或唯一性与预期不符，可能有额外删除或新增。");
            foreach (var b in current)
                if (!remaining.TryGetValue(b.Name, out var old) || old.Key != b.Key || old.Group != b.Group ||
                    old.InstanceOf != b.InstanceOf || ((proof || target == b.Name) &&
                    (string.IsNullOrEmpty(old.Identity) || b.Identity != old.Identity)))
                    throw new InvalidDataException("副本出现非预期的块或保留块发生变化 " + b.Name);
        }

        internal void Verify(IRetireStore store, string stage)
        {
            if (!prepared || (!plan.Review && (!executed || plan.Rows.Any(r => remaining.ContainsKey(r.Name)))))
                throw new InvalidOperationException("副本未完成退役核验。");
            audit($"stage={stage} Check=Started");
            Compare(store, true);
            audit($"stage={stage} Check=Passed Removed={(plan.Review ? 0 : plan.Rows.Count)} Remaining={remaining.Count}");
            if (stage == "Reopened") verified = true;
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
