using System;
using System.IO;
using System.Linq;
using Siemens.Engineering.CrossReference;
using Peer = OpennessDesk.PlcRetireStore.Peer;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        // No engineering proxies. Exercise the same direction mapping and
        // evidence binding as the SDK adapter, with an independent XML witness.
        private static void CheckDeclarationSdk()
        {
            var db = new RetireBlock("Cache", "InstanceDB", 12, "", "Worker", null);
            var fb = new RetireBlock("Worker", "FB", 8, "", null, null);
            var fc = new RetireBlock("Decode", "FC", 9, "", null, null);
            var global = new RetireBlock("Store", "GlobalDB", 14, "", null, null);
            var outer = new RetireBlock("Packet", "UDT", 0, "", null, null);
            var leaf = new RetireBlock("Value,甲", "UDT", 0, "", null, null);
            const string chain = "Cache/%22Cache%22.Header/%22Cache%22.Header.Sample";
            const string position = "@\"Worker\".Header.Sample ▶ Data type";
            const string witness = "Proof=SyntheticXml";
            RetireEdge Edge(RetireBlock query, RetireBlock other, ReferenceType type, Access access, bool direct) =>
                PlcRetireStore.BlockEdges(query, other, other.Kind == "UDT" ? Peer.LocalUdt : Peer.LocalBlock,
                    false, new[] { (type, access, "Location=Test", direct) }, "Scope=Test").Single();

            RetireEdge Bind(RetireBlock consumer, bool reverse = false, string member = "Header.Sample",
                bool identified = true, bool exact = true, int? depth = null, string path = null,
                string device = "Lab", object alias = null, string address = "", string location = "",
                string reference = null, string proof = witness, ReferenceType? relation = null,
                Access access = Access.Declaration)
            {
                var query = reverse ? leaf : consumer;
                var other = reverse ? consumer : leaf;
                var type = relation ?? (reverse ? ReferenceType.TypeInstance : ReferenceType.InstanceType);
                var raw = Edge(query, other, type, access, false);
                string source = Uri.EscapeDataString(query.Name);
                if (!reverse)
                {
                    source += "/" + Uri.EscapeDataString("\"" + query.Name + "\".Header");
                    if (member != "Header") source += "/" + Uri.EscapeDataString("\"" + query.Name + "\".Header.Sample");
                }
                string expected = "@\"" + (consumer.InstanceOf ?? consumer.Name) + "\"." + member + " ▶ Data type";
                int calls = 0;
                (string Proof, string[] Via) Verify(RetireBlock owner, RetireBlock udt, string field)
                {
                    calls++;
                    Check(owner == consumer && udt == leaf && field == member,
                        "XML checks the exact consumer, type and relative path in either query direction");
                    return (proof, Array.Empty<string>());
                }
                var result = RetireRelations.BindData(raw, query, other, type, access, false, identified, exact,
                    depth ?? (reverse ? 0 : member == "Header" ? 1 : 2), path ?? source, "Lab", device,
                    alias, member, address, location, reference ?? expected, Verify);
                Check(calls == 1 && result.TypeDeclaration && !result.LocalProjection && !result.Reoriented &&
                    result.From == consumer.Name && result.To == leaf.Name && result.Evidence.Contains(witness) &&
                    result.Evidence.Contains(raw.Evidence), "declaration keeps raw location and XML evidence " + consumer.Kind);
                return result;
            }

            foreach (var consumer in new[] { db, fb, fc, global, outer })
                foreach (bool reverse in new[] { false, true })
                {
                    Bind(consumer, reverse, "Header");
                    Bind(consumer, reverse);
                }

            foreach (bool reverse in new[] { false, true })
            {
                foreach (var invalid in new Func<RetireEdge>[] {
                    () => Bind(db, reverse, identified: false), () => Bind(db, reverse, exact: false),
                    () => Bind(db, reverse, device: ""), () => Bind(db, reverse, device: "Foreign"),
                    () => Bind(db, reverse, alias: new object()), () => Bind(db, reverse, alias: leaf),
                    () => Bind(db, reverse, address: "%DBW6"), () => Bind(db, reverse, location: "Elsewhere"),
                    () => Bind(db, reverse, member: "Header.Other", reference: position),
                    () => Bind(db, reverse, member: "Header..Sample"),
                    () => Bind(db, reverse, depth: 1), () => Bind(db, reverse, path: "Foreign"),
                    () => Bind(db, reverse, reference: ""),
                    () => Bind(db, reverse, reference: position.Replace("Worker", "Cache")),
                    () => Bind(db, reverse, reference: position.Replace("Worker", "worker")),
                    () => Bind(db, reverse, reference: position.Replace("Header.", "")),
                    () => Bind(db, reverse, reference: position.Replace("Data type", "Ln: 4 Cl: 8")),
                    () => Bind(db, reverse, reference: position + " extra"),
                    () => Bind(db, reverse, access: Access.Read), () => Bind(db, reverse, access: Access.Write),
                    () => Bind(db, reverse, access: Access.Multiinstance),
                    () => Bind(db, reverse, proof: null), () => Bind(db, reverse, proof: " ")
                }) Reject<InvalidDataException>(() => invalid(), "unverified declaration " + invalid.Method.Name);
            }
            Reject<InvalidDataException>(() => Bind(db, path: chain.Replace(".Header/", ".Other/")));
            Reject<InvalidDataException>(() => Bind(db, true, path: leaf.Name));
            Reject<InvalidDataException>(() => Bind(global, reference: position));
            Reject<InvalidDataException>(() => Bind(db, relation: ReferenceType.Uses));

            // A resolved direct dependency or a real incoming member access
            // cannot be converted to a declaration by a plausible location.
            (string Proof, string[] Via) Never(RetireBlock a, RetireBlock b, string member) =>
                throw new Exception("unexpected declaration proof for an ordinary edge");
            var typed = new RetireBlock("Record", "InstanceDB", 16, "", leaf.Name, "d");
            var directRoot = Edge(typed, leaf, ReferenceType.InstanceType, Access.Declaration, true);
            Check(RetireRelations.BindData(directRoot, typed, leaf, ReferenceType.InstanceType, Access.Declaration,
                true, true, true, 0, typed.Name, "Lab", "Lab", null, "", "", "", "", Never) == directRoot &&
                !directRoot.TypeDeclaration, "direct relation stays unchanged");
            foreach (bool reverse in new[] { false, true })
            {
                var source = reverse ? leaf : db;
                var peer = reverse ? db : leaf;
                var type = reverse ? ReferenceType.TypeInstance : ReferenceType.InstanceType;
                var root = Edge(source, peer, type, Access.Declaration, true);
                Reject<InvalidDataException>(() => RetireRelations.BindData(root, source, peer, type,
                    Access.Declaration, true, true, true, 0, Uri.EscapeDataString(source.Name),
                    "Lab", "Lab", null, "", "", "", "", Never));
            }
            Reject<InvalidDataException>(() => RetireRelations.BindData(directRoot, db, leaf,
                ReferenceType.InstanceType, Access.Declaration, true, true, true, 2, chain, "Lab", "Lab",
                null, "", "", "", position, Never));
            var wrong = new RetireEdge(leaf.Name, db.Name, "Contradictory direction");
            Reject<InvalidDataException>(() => RetireRelations.BindData(wrong, db, leaf,
                ReferenceType.InstanceType, Access.Declaration, false, true, true, 2, chain, "Lab", "Lab",
                null, "Header.Sample", "", "", position, Never));
            foreach (var query in new[] { global, outer })
                foreach (var access in new[] { Access.Read, Access.Write })
                {
                    var incoming = Edge(query, fc, ReferenceType.UsedBy, access, false);
                    var path = chain.Replace("Cache", query.Name);
                    RetireEdge Read(string label, string device) => RetireRelations.BindData(incoming, query, fc,
                        ReferenceType.UsedBy, access, false, true, true, 2, path, "Lab", device, null, label,
                        "", "", "@Decode ▶ Ln: 4 Cl: 8", Never);
                    Check(Read("Header.Sample", "Lab") == incoming && incoming.From == fc.Name &&
                        incoming.To == query.Name && !incoming.TypeDeclaration, "relative member access survives " + access);
                    Reject<InvalidDataException>(() => Read("Header.Other", "Lab"));
                    Reject<InvalidDataException>(() => Read("Header.Sample", "Other"));
                }
        }
    }
}
