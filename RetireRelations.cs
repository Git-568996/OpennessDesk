using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Siemens.Engineering.CrossReference;

namespace OpennessDesk
{
    internal static class RetireRelations
    {
        // A display name is not an alias resolution. If ReferencedAs is present,
        // require the actual local proxy and a non-contradictory display name.
        internal static bool Direct(object alias, string aliasName, object source, string sourceName,
            object peer, string peerName) =>
            alias == null ? string.IsNullOrEmpty(aliasName) :
            (source.Equals(alias) && (string.IsNullOrEmpty(aliasName) || aliasName == sourceName)) ||
            (peer != null && peer.Equals(alias) && (string.IsNullOrEmpty(aliasName) || aliasName == peerName));

        internal static bool Declaration(Access access) =>
            access == Access.Declaration || access == Access.Multiinstance;

        // A text-only relative member must match every node of the independently
        // traversed source chain. For data objects it remains an ordinary edge.
        internal static bool MemberPath(string name, string path, int depth, string aliasName)
        {
            string[] parts = (aliasName ?? "").Split('.');
            if (depth < 1 || depth > 32 || parts.Length != depth ||
                parts.Any(s => string.IsNullOrWhiteSpace(s) || s != s.Trim() || s.IndexOfAny(new[] { '"', '[', ']' }) >= 0))
                return false;
            string expected = Uri.EscapeDataString(name);
            for (int i = 1; i <= depth; ++i)
                expected += "/" + Uri.EscapeDataString("\"" + name + "\"." + string.Join(".", parts.Take(i)));
            return path == expected;
        }

        // BlockEdges already established the local proxies and the direction.
        // Bind only this location. A second access on the same peer is separate.
        internal static RetireEdge BindData(RetireEdge raw, RetireBlock query, RetireBlock other,
            ReferenceType type, Access access, bool direct, bool identified, bool exact, int depth,
            string path, string plc, string device, object alias, string aliasName, string address,
            string location, string referenceLocation,
            Func<RetireBlock, RetireBlock, string, (string Proof, string[] Via)> verify)
        {
            InvalidDataException Reject(string reason) => new InvalidDataException(reason + " " + raw.Evidence);
            if (string.IsNullOrWhiteSpace(plc) || device != plc) throw Reject("数据依赖缺少同一 PLC 的证据");
            if (!identified || !exact || other == null) throw Reject("数据依赖成员层级、名称或对象代理未核实");
            bool forward = type == ReferenceType.InstanceType && other.Kind == "UDT";
            bool reverse = type == ReferenceType.TypeInstance && query.Kind == "UDT";
            bool declaration = (forward || reverse) && access == Access.Declaration;
            // A native direct root reference has no relative declaration to resolve.
            if (direct && declaration)
            {
                var instance = forward ? query : other;
                var typeObject = forward ? other : query;
                if (depth != 0 || (instance.Kind == "InstanceDB" && instance.InstanceOf != typeObject.Name))
                    throw Reject("无法从直接类型关系确认 UDT 成员声明，需要完整成员位置与所属类型");
            }
            if (direct) return raw;
            if (!declaration)
            {
                if ((query.Kind == "UDT" || query.Kind == "GlobalDB") && alias == null &&
                    (type == ReferenceType.UsedBy || type == ReferenceType.TypeInstance) &&
                    MemberPath(query.Name, path, depth, aliasName)) return raw;
                throw Reject("数据依赖的访问方式或别名未核实");
            }

            var consumer = forward ? query : other;
            var udt = forward ? other : query;
            if (raw.From != consumer.Name || raw.To != udt.Name || raw.LocalProjection || raw.Reoriented)
                throw Reject("UDT 声明方向与实际对象不符");
            if (alias != null || string.IsNullOrWhiteSpace(aliasName) || !string.IsNullOrEmpty(address) ||
                !string.IsNullOrEmpty(location))
                throw Reject("UDT 声明需要无代理的相对成员名且不得带地址或其他位置");
            if (forward ? !MemberPath(query.Name, path, depth, aliasName) :
                depth != 0 || path != Uri.EscapeDataString(query.Name))
                throw Reject("UDT 声明的源层级或相对成员路径不符");
            string root = consumer.Kind == "InstanceDB" ? consumer.InstanceOf : consumer.Name;
            if (string.IsNullOrWhiteSpace(root) || root.IndexOf('"') >= 0 ||
                referenceLocation != "@\"" + root + "\"." + aliasName + " ▶ Data type")
                throw Reject("UDT 声明位置缺少精确的声明者、成员路径或 Data type 标记");
            (string Proof, string[] Via) proof;
            try
            {
                RetireDeclarationXml.MemberParts(aliasName);
                if (verify == null) throw new InvalidDataException("缺少声明核验服务");
                proof = verify(consumer, udt, aliasName);
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException(ex.Message + " " + raw.Evidence, ex);
            }
            if (string.IsNullOrWhiteSpace(proof.Proof)) throw Reject("缺少 UDT 成员声明的结构化证据");
            return new RetireEdge(consumer.Name, udt.Name, proof.Proof + " " + raw.Evidence,
                typeDeclaration: true, via: proof.Via);
        }

        internal static void RejectUnresolved(IEnumerable<RetirePlan.Row> rows, string source, params string[] labels)
        {
            foreach (var row in rows.Where(r => r.Kind == "InstanceDB" || r.Kind == "GlobalDB" || r.Kind == "UDT"))
                foreach (string value in labels.Where(s => !string.IsNullOrWhiteSpace(s)))
                {
                    string label = value.Trim();
                    foreach (string token in new[] { row.Name, "\"" + row.Name + "\"" })
                        if (string.Equals(label, token, StringComparison.OrdinalIgnoreCase) ||
                            label.StartsWith(token + ".", StringComparison.OrdinalIgnoreCase) ||
                            label.StartsWith(token + "[", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"引用指向清单对象但缺少可核实的代理 {source} → {row.Key} {label}");
                }
        }

        // V21 can put a relative member path in ReferencedAsName while
        // ReferencedAs is null. Never collapse it without the XML witness.
        internal static RetireEdge Project(RetireBlock db, RetireBlock owner, RetireEdge incoming,
            bool identified, bool ownership, int depth, string path, string plc, string device,
            object alias, string aliasName, string address, string location, Func<string> prove)
        {
            if (!MemberPath(db.Name, path, depth, aliasName))
                throw new InvalidDataException("投影缺少完整成员层级 " + incoming.Evidence);
            if (!identified || !ownership || !db.IsInstanceOf(owner) || incoming.From != owner.Name ||
                incoming.To != db.Name || incoming.Reoriented || alias != null ||
                string.IsNullOrWhiteSpace(plc) || plc != device || !string.IsNullOrEmpty(address) ||
                !string.IsNullOrEmpty(location))
                throw new InvalidDataException("无法核实投影所属 PLC、实例声明、成员路径或别名 " + incoming.Evidence);
            string proof;
            try { proof = prove(); }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException(ex.Message + " " + incoming.Evidence, ex);
            }
            if (string.IsNullOrWhiteSpace(proof))
                throw new InvalidDataException("缺少局部访问的结构化证据 " + incoming.Evidence);
            return new RetireEdge(owner.Name, db.Name, proof + " " + incoming.Evidence, localProjection: true);
        }

        // The only witnesses are independently verified, direct FB -> FB
        // instance declarations. Calls, shared types and DB observations never
        // contribute links. Require exact objects from this inventory snapshot.
        internal static string InstancePath(RetireBlock db, RetireBlock nested,
            IReadOnlyDictionary<string, RetireBlock> selected,
            Func<RetireBlock, IEnumerable<RetireBlock>> declarations)
        {
            bool Selected(RetireBlock b) => b != null && selected.TryGetValue(b.Name, out var current) && current == b;
            if (!Selected(db) || !Selected(nested) || nested.Kind != "FB" ||
                string.IsNullOrWhiteSpace(db.InstanceOf) || !selected.TryGetValue(db.InstanceOf, out var owner) ||
                !db.IsInstanceOf(owner) || owner == nested) return null;
            var pending = new Queue<RetireBlock>();
            var previous = new Dictionary<RetireBlock, RetireBlock> { [owner] = null };
            pending.Enqueue(owner);
            while (pending.Count != 0)
            {
                var fb = pending.Dequeue();
                foreach (var child in declarations(fb))
                {
                    if (!Selected(child) || child.Kind != "FB" || previous.ContainsKey(child)) continue;
                    previous.Add(child, fb);
                    if (child == nested)
                    {
                        var path = new Stack<string>();
                        for (var item = child; item != null; item = previous[item]) path.Push(item.Key);
                        return string.Join("→", path);
                    }
                    pending.Enqueue(child);
                }
            }
            return null;
        }
    }
}
