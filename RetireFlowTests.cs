using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        // A global DB contains a nested structure. An FC also uses one of
        // the inner types. Keep an unrelated DB and a shared leaf type.
        private static SimulatedBlocks TypeGraph()
        {
            var store = new SimulatedBlocks();
            store.Blocks.Clear();
            store.Edges.Clear();
            store.Blocks.AddRange(new[] {
                new RetireBlock("Pack", "FC", 52, "/Test", null, new string('1', 64)),
                new RetireBlock("Buffer", "GlobalDB", 51, "/Test", null, new string('2', 64)),
                new RetireBlock("Envelope,甲", "UDT", 0, "/Records", null, new string('3', 64)),
                new RetireBlock("Sample", "UDT", 0, "/Records", null, new string('4', 64)),
                new RetireBlock("Flag", "UDT", 0, "/Bits", null, new string('5', 64)),
                new RetireBlock("Ledger", "GlobalDB", 52, "/Keep", null, new string('6', 64)),
                new RetireBlock("Shared", "UDT", 0, "/Keep", null, new string('7', 64))
            });
            store.Edges.AddRange(new[] {
                ("Pack", "Buffer"), ("Buffer", "Envelope,甲"), ("Pack", "Sample"),
                ("Envelope,甲", "Sample"), ("Envelope,甲", "Sample"), ("Sample", "Flag"),
                ("Sample", "Shared"), ("Ledger", "Shared")
            });
            return store;
        }

        private static void CheckRetireFlow(string directory)
        {
            var root = Paths.NewFolder(directory, "retire-types");
            var dest = Paths.NewFolder(root.FullName, "copy");
            var original = Path.Combine(root.FullName, "Types.ap21");
            var restored = new FileInfo(Path.Combine(dest.FullName, "Types.ap21"));
            File.WriteAllText(original, "synthetic original");
            File.WriteAllText(restored.FullName, "synthetic copy");
            var copy = new TrialCopy(dest, original, restored);
            var log = new List<string>();
            const string db = "Lab\tGlobalDB\t51\tBuffer", outer = "Lab\tUDT\t-\tEnvelope,甲";
            const string inner = "Lab\tUDT\t-\tSample", leaf = "Lab\tUDT\t-\tFlag";
            const string escaped = "UDT#Envelope%2C%E7%94%B2";
            var rows = new[] { "Lab\tFC\t52\tPack", db, outer, inner, leaf };
            string selection = RetirePlan.Selection + "\n" + string.Join("\n", rows);
            var order = new[] { "Pack", "Buffer", "Envelope,甲", "Sample", "Flag" };
            var expected = new[] { "-", "FC#52", "GlobalDB#51", "FC#52," + escaped, "UDT#Sample" };
            var review = new Request(new[] { "trial", "--plc", "Lab", "--review-retire", "pick.tsv" });
            var trial = new Request(new[] { "trial", "--plc", "Lab", "--retire", "RetireReview.tsv" });
            var cleanup = new Request(new[] { "cleanup", "--plc", "Lab", "--retire", "RetireReview.tsv" });
            RetirePlan Parse(Request request, string text) =>
                RetirePlan.Parse(request, Encoding.UTF8.GetBytes(text), Array.Empty<string>());
            RetireRun Preview(string text) => new RetireRun(Parse(review, text), review, copy, "Lab", log.Add);

            // Fake getters only. Calling the real getter on an unavailable
            // reference could terminate the remote process before we can catch.
            int reads = 0;
            object proxy = new object();
            object Map() { ++reads; return proxy; }
            var valid = ("Uses", "Read", "", "@Reader ▶ Ln: 3 Cl: 4");
            var missing = ("TypeInstance", "Declaration", "", "[Location not available]");
            foreach (var device in new[] { null, "", " ", "[Device not available]" })
                Reject<InvalidDataException>(() => CrossReferenceGuard.Read("Sample", device, "Reader", new[] { valid }, Map));
            foreach (var name in new[] { null, "", "[对象不可用]", " [Object not available] ", "[nicht verfügbar]" })
                Reject<InvalidDataException>(() => CrossReferenceGuard.Read("Sample", "Lab", name, new[] { valid }, Map));
            Reject<InvalidDataException>(() => CrossReferenceGuard.Read("Sample", "Lab", "Reader", null, Map));
            Reject<InvalidDataException>(() => CrossReferenceGuard.Read("Sample", "Lab", "Reader",
                Array.Empty<(string, string, string, string)>(), Map));
            foreach (var bad in new[] { missing, ("UsedBy", "Read", "[位置不可用]", ""), ("UsedBy", "Write", "", "") })
                Reject<InvalidDataException>(() => CrossReferenceGuard.Read("Sample", "Lab", "Reader",
                    new[] { valid, bad }, Map));
            var unavailable = TypeGraph();
            unavailable.Locations = name => {
                if (name == "Sample")
                    CrossReferenceGuard.Read(name, "", "[对象不可用]", new[] { valid, missing }, Map);
                return Array.Empty<RetireEdge>();
            };
            var blocked = Preview(selection);
            Reject<InvalidDataException>(() => blocked.Inspect(unavailable, false));
            Check(reads == 0 && !blocked.CanDelete && unavailable.Deleted.Count == 0 &&
                log.Any(s => s.Contains("Check=Rejected Query=UDT#Sample") && s.Contains("Peer=Unresolved") &&
                    s.Contains("Underlying=NotRead") && s.Contains("Locations=2") && s.Contains("ReferenceType=Uses") &&
                    s.Contains("ReferenceType=TypeInstance Access=Declaration") && s.Contains(Uri.EscapeDataString(missing.Item4))),
                "unavailable type instance fails closed with evidence before any proxy access");
            Reject<InvalidOperationException>(() => blocked.PublishReview(dest));
            Check(CrossReferenceGuard.Read("Sample", "Lab", "Reader", new[] { valid }, Map) == proxy && reads == 1,
                "ordinary metadata permits exactly one mapping");
            log.Clear();

            var retained = TypeGraph();
            retained.Edges.Add(("Ledger", "Buffer"));
            retained.Edges.Add(("Shared", "Sample"));
            Reject<InvalidDataException>(() => Preview(selection).Inspect(retained, false));
            Check(log.Count(line => line.Contains("Check=Rejected")) == 2 && retained.Deleted.Count == 0,
                "report all known external dependency pairs before any deletion");

            foreach (string bad in new[] {
                selection.Replace("UDT\t-", "UDT\t0"), selection.Replace("UDT\t-", "UDT\t3"),
                selection.Replace("UDT\t-", "UDT\t"), selection.Replace("UDT\t-", "Udt\t-"),
                selection.Replace("GlobalDB\t51", "GlobalDB\t-"), selection.Replace("GlobalDB\t51", "GlobalDB\t051"),
                selection + "\nLab\tInstanceDB\t51\tOther", selection + "\nLab\tGlobalDB\t51\tOther",
                selection + "\nLab\tUDT\t-\tsample", selection + "\nLab\tUDT\t-\tBuffer",
                selection.Replace("Flag", "*"), selection.Replace("Flag", "-"),
                selection.Replace("Flag", new string('A', 1025)), selection.Replace(leaf, "Other\tUDT\t-\tFlag")
            }) Reject<InvalidDataException>(() => Parse(review, bad));
            string extended = RetirePlan.ExtendedSelection + "\n" + string.Join("\n", rows.Select(r => r + "\t-\t-\t-"));
            Reject<InvalidDataException>(() => Parse(review, extended.Replace("Sample\t-", "Sample\tData")));
            Reject<InvalidDataException>(() => Parse(review, extended.Replace("Buffer\t-", "Buffer\tTable")));
            var escapedNames = Parse(review, RetirePlan.Selection + "\nLab\tUDT\t-\tA,B\nLab\tUDT\t-\tA%2CB");
            Check(escapedNames.Rows.Select(r => r.Key).SequenceEqual(new[] { "UDT#A%2CB", "UDT#A%252CB" }),
                "literal percent escapes are distinct from caller separators");
            foreach (string bad in new[] {
                selection.Replace(inner + "\n" + leaf, leaf + "\n" + inner),
                selection.Replace(db + "\n" + outer, outer + "\n" + db),
                selection.Replace(db + "\n", ""), selection.Replace(outer + "\n", "")
            }) Reject<InvalidDataException>(() => Preview(bad).Inspect(TypeGraph(), false));

            // Same file-only path as inspect. A type import must not replace a
            // target and a numbered instance DB must not reuse a selected DB slot.
            File.WriteAllText(Path.Combine(root.FullName, "New.udt"), "TYPE \"Other\"\nSTRUCT\nX : Bool;\nEND_STRUCT;\nEND_TYPE");
            File.WriteAllText(Path.Combine(root.FullName, "Old.udt"), "TYPE \"sample\"\nSTRUCT\nX : Int;\nEND_STRUCT;\nEND_TYPE");
            File.WriteAllText(Path.Combine(root.FullName, "Old.xml"),
                "<Document><SW.Types.PlcStruct><AttributeList><Name>Flag</Name></AttributeList></SW.Types.PlcStruct></Document>");
            File.WriteAllText(Path.Combine(root.FullName, "State.xml"),
                "<Document><SW.Blocks.InstanceDB><AttributeList><Name>State</Name><Number>51</Number></AttributeList></SW.Blocks.InstanceDB></Document>");
            Imports Inspect(Request request, string input) => Imports.Load(new Request(new[] {
                "trial", "--plc", "Lab", request.ReviewRetire ? "--review-retire" : "--retire", request.RetirePath, input
            }), root);
            foreach (var format in new[] { selection, extended })
            {
                var folder = format == selection ? root : Paths.NewFolder(root.FullName, "extended");
                File.WriteAllText(Path.Combine(folder.FullName, review.RetirePath), format);
                var candidates = Imports.Load(review, folder).Retirement;
                var preview = new RetireRun(candidates, review, copy, "Lab", log.Add);
                var store = TypeGraph();
                preview.Inspect(store, false);
                preview.Inspect(store, true);
                preview.Verify(store, "Compiled");
                preview.Verify(TypeGraph(), "Reopened");
                preview.PublishReview(folder);
                var reviewed = Imports.Load(trial, folder).Retirement;
                Check(store.Deleted.Count == 0 && reviewed.HasTypes && reviewed.Extended == (format == extended) &&
                    reviewed.Rows.Select(r => r.Name).SequenceEqual(order) &&
                    reviewed.Rows.Select(r => r.Callers).SequenceEqual(expected) &&
                    reviewed.Rows.Select(r => r.Identity).SequenceEqual(store.Blocks.Take(order.Length).Select(b => b.Identity)) &&
                    reviewed.Rows.All(r => r.OwnerReads == (reviewed.Extended ? "-" : null)) &&
                    reviewed.Summary.Contains(escaped), "nested UDT callers are unambiguous in both review formats");
            }
            foreach (var request in new[] { review, trial })
            {
                Check(Inspect(request, "udt:New.udt").Count == 1, "unrelated type import remains available on the copy");
                foreach (string input in new[] { "udt:Old.udt", "type:Old.xml", "block:State.xml" })
                    Reject<InvalidDataException>(() => Inspect(request, input));
            }
            var approved = File.ReadAllText(Path.Combine(root.FullName, trial.RetirePath));
            foreach (string bad in new[] {
                approved.Replace(escaped, "UDT#Envelope,甲"), approved.Replace(escaped, "UDT#Sample"),
                approved.Replace("GlobalDB#51", "InstanceDB#51"), approved.Replace("UDT#Sample", "UDT#0"),
                approved.Replace("FC#52," + escaped, escaped + ",FC#52"), approved.Replace("UDT#Sample", "UDT#sample")
            }) Reject<InvalidDataException>(() => Parse(trial, bad));

            // InstanceOfName alone is an additional dependency, even if the
            // cross-reference provider returned no explicit location for it.
            var typedDb = new SimulatedBlocks();
            typedDb.Blocks.Add(new RetireBlock("Options", "UDT", 0, "/Records", null, new string('8', 64)));
            typedDb.Blocks.Add(new RetireBlock("OptionsState", "InstanceDB", 53, "", "Options", new string('9', 64)));
            const string typeOnly = "Lab\tUDT\t-\tOptions", owner = "Lab\tInstanceDB\t53\tOptionsState";
            Reject<InvalidDataException>(() => Preview(RetirePlan.Selection + "\n" + typeOnly).Inspect(typedDb, false));
            Reject<InvalidDataException>(() => Preview(RetirePlan.Selection + "\n" + typeOnly + "\n" + owner).Inspect(typedDb, false));
            var pair = Preview(RetirePlan.Selection + "\n" + owner + "\n" + typeOnly);
            pair.Inspect(typedDb, false);
            pair.Inspect(typedDb, true);
            pair.Verify(typedDb, "Reopened");
            var pairRoot = Paths.NewFolder(root.FullName, "typed-instance");
            pair.PublishReview(pairRoot);
            Check(Imports.Load(trial, pairRoot).Retirement.Rows.Last().Callers == "InstanceDB#53",
                "inventory requires the DB before its UDT even without locations");

            CheckTypeDelete(root, trial, copy, order, log);
            CheckTypeCleanup(root, cleanup, copy, order, log);
        }

        private static void CheckTypeDelete(DirectoryInfo root, Request trial, TrialCopy copy,
            string[] order, List<string> log)
        {
            var plan = Imports.Load(trial, root).Retirement;
            Check(trial.Deletes && trial.Includes("copy-edit") && !trial.Includes("code-edit") && !trial.Includes("save"),
                "copy retirement never grants original writes");
            RetireRun Start() => new RetireRun(plan, trial, copy, "Lab", log.Add);
            foreach (var change in new Action<SimulatedBlocks>[] {
                s => s.Edges.Add(("Ledger", "Buffer")), s => s.Edges.Add(("Ledger", "Sample")),
                s => s.Edges.Add(("Shared", "Flag")), s => s.Edges.Add(("External", "Envelope,甲")),
                s => s.Edges.Add(("Flag", "Envelope,甲")), s => s.Edges.Add(("Flag", "Flag")),
                s => s.Edges.Remove(("Pack", "Sample")), s => s.Unknown = true,
                s => s.Blocks.Add(new RetireBlock("Archive", "Tag", 0, "Area", null, new string('8', 64), "Sample", "%M0.0")),
                s => s.Blocks.Add(new RetireBlock("Last", "Tag", 0, "Area", null, new string('8', 64), "Array[1..3] of \"Flag\"", "%M0.0")),
                s => s.Blocks.Add(new RetireBlock("Other", "InstanceDB", 53, "", "Sample", new string('8', 64))),
                s => s.Blocks.Add(new RetireBlock("Other", "InstanceDB", 51, "", "Shared", new string('8', 64))),
                s => s.Blocks.Add(new RetireBlock("FLAG", "UDT", 0, "/Other", null, new string('8', 64))),
                s => s.Blocks[1] = new RetireBlock("Buffer", "InstanceDB", 51, "/Test", "Shared", new string('2', 64)),
                s => s.Blocks[1] = new RetireBlock("Buffer", "GlobalDB", 51, "/Test", null, new string('9', 64)),
                s => s.Blocks[3] = new RetireBlock("Sample", "UDT", 0, "/Records", null, new string('9', 64)),
                s => s.Blocks[3] = new RetireBlock("Sample", "UDT", 0, "/Records", null, null)
            })
            {
                var store = TypeGraph();
                var pending = Start();
                pending.Inspect(store, false);
                change(store);
                Reject<InvalidDataException>(() => pending.Inspect(store, true));
                Reject<InvalidDataException>(() => Start().Inspect(store, false));
                Check(!pending.CanDelete && store.Deleted.Count == 0, "reject changed identity, order or unresolved user");
            }
            foreach (string fault in new[] { "incoming", "identity", "cascade", "retained", null })
            {
                var store = TypeGraph();
                var run = Start();
                run.Inspect(store, false);
                run.Inspect(store, true);
                store.After = name => {
                    if (name != "Buffer") return;
                    if (fault == "incoming") store.Edges.Add(("Ledger", "Envelope,甲"));
                    if (fault == "identity") store.Blocks[0] = new RetireBlock("Envelope,甲", "UDT", 0, "/Records", null, new string('A', 64));
                    if (fault == "cascade") store.Blocks.RemoveAt(0);
                    if (fault == "retained") store.Blocks.RemoveAll(b => b.Name == "Shared");
                };
                int commits = 0;
                void Delete() => new ImportRun(true, () => false, log.Add).Retire(run, store, () => copy.RequirePath(copy.Path),
                    part => new MockTransaction { Close = () => { } }, tx => true, tx => commits++);
                if (fault != null)
                {
                    Reject<InvalidDataException>(Delete);
                    Check(commits == 0 && store.Deleted.SequenceEqual(order.Take(2)), "check each UDT before delete " + fault);
                    continue;
                }
                Delete();
                run.Verify(store, "Compiled");
                run.Verify(store, "Reopened");
                Check(commits == 1 && store.Deleted.SequenceEqual(order) &&
                    store.Blocks.Select(b => b.Name).SequenceEqual(new[] { "Ledger", "Shared" }),
                    "copy deletes only the selected types and DB, leaving the shared type");
                store.Blocks.Add(TypeGraph().Blocks[3]);
                Reject<InvalidDataException>(() => run.Verify(store, "Reopened"));
            }
        }

        private static void CheckTypeCleanup(DirectoryInfo root, Request cleanup, TrialCopy copy,
            string[] order, List<string> log)
        {
            var clean = Imports.Load(cleanup, root).Retirement;
            Check(cleanup.Deletes && cleanup.Includes("code-edit") && cleanup.Includes("copy-edit") && cleanup.Includes("save"),
                "original cleanup needs both write scopes and save");
            foreach (bool changed in new[] { true, false })
            {
                var target = TypeGraph();
                var originalRun = RetireRun.ForCleanup(clean, cleanup, "Lab", log.Add);
                originalRun.Inspect(target, false);
                var model = TypeGraph();
                var rehearsal = new RetireRun(clean, cleanup, copy, "Lab", log.Add);
                rehearsal.Inspect(model, false);
                rehearsal.Inspect(model, true);
                rehearsal.Delete(model, () => copy.RequirePath(copy.Path));
                rehearsal.Verify(model, "Compiled");
                rehearsal.Verify(model, "Saved");
                Reject<UnauthorizedAccessException>(() => originalRun.AcceptRehearsal(rehearsal, target));
                rehearsal.Verify(model, "ReopenBeforeCompile");
                rehearsal.Verify(model, "Reopened");
                if (changed)
                {
                    target.Blocks[6] = new RetireBlock("Shared", "UDT", 0, "/Keep", null, new string('B', 64));
                    Reject<InvalidDataException>(() => originalRun.AcceptRehearsal(rehearsal, target));
                    Check(!originalRun.CanDelete && target.Deleted.Count == 0, "retained UDT drift invalidates rehearsal");
                    continue;
                }
                originalRun.AcceptRehearsal(rehearsal, target);
                var tx = new ImportRun(false, () => false, log.Add);
                int commits = 0, saves = 0;
                tx.Retire(originalRun, target, () => { }, part => new MockTransaction { Close = () => { } },
                    t => true, t => commits++);
                tx.Finish(() => { }, () => {
                    originalRun.Verify(target, "Compiled");
                    return "verified";
                }, "verified", () => saves++, () => originalRun.Verify(target, "Saved"));
                Check(commits == 1 && saves == 1 && target.Deleted.SequenceEqual(order) &&
                    target.Blocks.Select(b => b.Identity).SequenceEqual(model.Blocks.Select(b => b.Identity)) &&
                    log.Any(s => s.Contains("scope=Original") && s.Contains("DeletePending UDT#Sample")),
                    "cleanup matches the verified copy, audits the UDT and preserves all survivors");
            }
        }
    }
}
