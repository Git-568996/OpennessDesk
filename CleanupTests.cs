using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        // Model the dependency graph returned by the SDK adapter. The SDK
        // tests separately check which locations can produce these edges.
        private static SimulatedBlocks CleanupModel(bool reverseReads = false)
        {
            var store = new SimulatedBlocks();
            store.Blocks.AddRange(new[] {
                new RetireBlock("Measure", "FC", 10, "/Old", null, new string('5', 64)),
                new RetireBlock("Stage", "FB", 11, "/Old", null, new string('6', 64)),
                new RetireBlock("Step", "FB", 12, "/Old", null, new string('7', 64)),
                new RetireBlock("Convert", "FC", 12, "/Old", null, new string('8', 64)),
                new RetireBlock("Lamp", "Tag", 0, "Area/Flags", null, new string('9', 64), "Bool", "%M4.0"),
                new RetireBlock("Count", "Tag", 0, "Area/Words", null, new string('A', 64), "Word", "%MW6"),
                new RetireBlock("Spare", "Tag", 0, "Area/Flags", null, new string('B', 64), "Bool", "%M20.0")
            });
            store.Edges.AddRange(new[] { ("Cycle", "Measure"), ("Measure", "State"), ("Measure", "Control"),
                ("Measure", "Convert"), ("State", "Stage"), ("State", "Step"), ("Control", "Stage"),
                ("Stage", "Step"), ("Step", "Convert") });
            var reads = new[] {
                new RetireEdge("Control", "State", "Member=Phase.Done Ln=3 Cl=8 Access=Read", localProjection: true),
                new RetireEdge("Control", "State", "Member=Phase.Index Ln=5 Cl=8 Access=Write", localProjection: true)
            };
            if (reverseReads) Array.Reverse(reads);
            store.Locations = name => name == "State" ? reads : Array.Empty<RetireEdge>();
            return store;
        }

        private static void CheckCleanup(string directory)
        {
            var root = Paths.NewFolder(directory, "cleanup-plan");
            var dest = Paths.NewFolder(root.FullName, "copy");
            var original = Path.Combine(root.FullName, "Example.ap21");
            var restored = new FileInfo(Path.Combine(dest.FullName, "Example.ap21"));
            File.WriteAllText(original, "synthetic original");
            File.WriteAllText(restored.FullName, "synthetic copy");
            var copy = new TrialCopy(dest, original, restored);
            var log = new List<string>();
            var inspect = new Request(new[] { "trial", "--plc", "Lab", "--review-retire", "pick.tsv" });
            var execute = new Request(new[] { "cleanup", "--plc", "Lab", "--retire", "RetireReview.tsv" });
            var trial = new Request(new[] { "trial", "--plc", "Lab", "--retire", "RetireReview.tsv" });
            const string measure = "Lab\tFC\t10\tMeasure\t-\t-\t-";
            const string state = "Lab\tInstanceDB\t10\tState\t-\t-\t-";
            const string control = "Lab\tFB\t10\tControl\t-\t-\t-";
            var selection = string.Join("\n", RetirePlan.ExtendedSelection, "Lab\tOB\t30\tCycle\t-\t-\t-",
                measure, state, control, "Lab\tFB\t11\tStage\t-\t-\t-", "Lab\tFB\t12\tStep\t-\t-\t-",
                "Lab\tFC\t12\tConvert\t-\t-\t-", "Lab\tTag\t-\tLamp\tArea/Flags\tBool\t%M4.0",
                "Lab\tTag\t-\tCount\tArea/Words\tWord\t%MW6");
            RetirePlan ReadPlan(Request request, string text) =>
                RetirePlan.Parse(request, Encoding.UTF8.GetBytes(text), Array.Empty<string>());
            RetireRun Review(string text) => new RetireRun(ReadPlan(inspect, text), inspect, copy, "Lab", log.Add);
            foreach (var bad in new[] { selection.Replace("Tag\t-", "Tag\t1"), selection.Replace("Area/Flags", "../Flags"),
                selection.Replace("Area/Words", "Area//Words"), selection.Replace("Word\t%MW6", "Bool\t%M4.0"),
                selection.Replace("Bool\t%M4.0", "Word\t%M4.0"), selection.Replace(measure, measure.Replace("-\t-", "Table\t-")) })
                Reject<InvalidDataException>(() => ReadPlan(inspect, bad));
            Reject<InvalidDataException>(() => Review(selection.Replace(state + "\n" + control,
                control + "\n" + state)).Inspect(CleanupModel(), false));
            Reject<InvalidDataException>(() => Review(selection.Replace(control + "\n", "")).Inspect(CleanupModel(), false));
            // Both FCs read the same instance and the first also calls the second.
            var pair = CleanupModel();
            pair.Edges.Remove(("Step", "Convert"));
            pair.Edges.Add(("Convert", "State"));
            pair.Blocks[pair.Blocks.FindIndex(b => b.Name == "Count")] =
                new RetireBlock("Count", "Tag", 0, "Area/Words", null, new string('A', 64), "Bool", "%M4.1");
            string second = "Lab\tFC\t12\tConvert\t-\t-\t-";
            var both = Review(selection.Replace(second + "\n", "").Replace(measure, measure + "\n" + second)
                .Replace("Word\t%MW6", "Bool\t%M4.1"));
            both.Inspect(pair, false);
            both.Inspect(pair, true);
            both.Verify(pair, "Reopened");
            var fixture = Paths.NewFolder(root.FullName, "two-flags");
            both.PublishReview(fixture);
            var paired = Imports.Load(execute, fixture).Retirement;
            Check(paired.Rows.Single(r => r.Name == "State").Callers == "OB#30,FC#10,FC#12" &&
                paired.Rows.Count(r => r.DataType == "Bool") == 2, "two FCs share an instance and retire two independent bits");
            var legacy = new SimulatedBlocks { Locations = CleanupModel().Locations };
            string simple = "\nLab\tOB\t30\tCycle\nLab\tInstanceDB\t10\tState\nLab\tFB\t10\tControl";
            var promoted = Review(RetirePlan.Selection + simple);
            promoted.Inspect(legacy, false);
            promoted.Inspect(legacy, true);
            promoted.Verify(legacy, "Reopened");
            var promotedRoot = Paths.NewFolder(root.FullName, "promoted");
            promoted.PublishReview(promotedRoot);
            var promotedPlan = Imports.Load(trial, promotedRoot).Retirement;
            Check(promotedPlan.Extended && promotedPlan.Rows[1].OwnerReads.Length == 64,
                "four-column review binds local projections in the ten-column approved list");
            string six = RetirePlan.Header + "\n" + string.Join("\n", File.ReadAllLines(
                Path.Combine(promotedRoot.FullName, trial.RetirePath)).Skip(1).Select(line => {
                    var fields = line.Split('\t');
                    return string.Join("\t", fields.Take(4).Concat(fields.Skip(7).Take(2)));
                }));
            Reject<InvalidDataException>(() => new RetireRun(ReadPlan(trial, six), trial, copy, "Lab", log.Add)
                .Inspect(legacy, false));
            var local = new RetireRun(promotedPlan, trial, copy, "Lab", log.Add);
            local.Inspect(legacy, false);
            local.Inspect(legacy, true);
            legacy.Edges.Add(("Control", "State"));
            Reject<InvalidDataException>(() => local.Delete(legacy, () => { }));
            Check(legacy.Deleted.SequenceEqual(new[] { "Cycle" }), "explicit use still blocks the DB alongside projections");
            Reject<InvalidDataException>(() => RetireBlock.Fingerprint("P", "CPU", "Lab", "", "Measure", "FC", 10,
                "SCL", null, new[] { ("Interface", "only") }));
            var preview = Review(selection);
            var source = CleanupModel();
            preview.Inspect(source, false);
            preview.Inspect(CleanupModel(true), true);
            preview.Verify(source, "Compiled");
            preview.Verify(CleanupModel(), "Reopened");
            preview.PublishReview(root);
            var plan = Imports.Load(execute, root).Retirement;
            RetireTagRules.RejectMention(plan.Rows, "Measure", null, "Spare", "Control");
            Reject<InvalidDataException>(() => RetireTagRules.RejectMention(plan.Rows, "Measure", "Other", "\"lamp\""));
            Reject<InvalidDataException>(() => RetireTagRules.RejectMention(plan.Rows, "Measure", null, "Count"));
            var order = new[] { "Cycle", "Measure", "State", "Control", "Stage", "Step", "Convert", "Lamp", "Count" };
            Check(source.Deleted.Count == 0 && plan.Cleanup && plan.Extended && plan.HasTags &&
                plan.Rows.Select(r => r.Name).SequenceEqual(order) && plan.Rows.Select(r => r.Callers).SequenceEqual(new[] {
                    "-", "OB#30", "OB#30,FC#10", "OB#30,FC#10,InstanceDB#10", "InstanceDB#10,FB#10",
                    "InstanceDB#10,FB#11", "FC#10,FB#12", "-", "-" }), "mixed cleanup order and nested callers");
            string ownerHash = plan.Rows.Single(r => r.Name == "State").OwnerReads;
            Check(ownerHash.Length == 64 && plan.Rows.Where(r => r.Name != "State").All(r => r.OwnerReads == "-") &&
                plan.Summary.Contains(ownerHash) && plan.Summary.Contains("Area/Words") && plan.Summary.Contains("%M4.0"),
                "only the jointly retired DB carries the member read digest");
            string approved = File.ReadAllText(Path.Combine(root.FullName, "RetireReview.tsv"));
            foreach (var bad in new[] { approved.Replace(ownerHash, "bad"),
                approved.Replace("OB#30,FC#10\t" + ownerHash, "FB#10\t" + ownerHash),
                approved.Replace(new string('9', 64) + "\t-\t-", new string('9', 64) + "\tFC#10\t-"),
                approved.Replace(new string('8', 64) + "\tFC#10,FB#12\t-", new string('8', 64) + "\tFC#10,FB#12\t" + ownerHash) })
                Reject<InvalidDataException>(() => ReadPlan(execute, bad));
            plan.SaveEvidence(root);
            Check(Paths.Hash(Path.Combine(root.FullName, "CleanupManifest.tsv")) == plan.Hash, "archive exact approved bytes");
            Reject<IOException>(() => plan.SaveEvidence(root));
            string manifestPath = Path.Combine(root.FullName, execute.RetirePath);
            using (plan.PinCleanup(root)) Reject<IOException>(() => File.WriteAllText(manifestPath, "stale"));
            File.WriteAllText(manifestPath, approved.Replace("Lamp", "NewLamp"));
            Reject<IOException>(() => plan.PinCleanup(root));
            Reject<UnauthorizedAccessException>(() => RetireRun.ForCleanup(plan, trial, "Lab", log.Add));
            Reject<UnauthorizedAccessException>(() => RetireRun.ForCleanup(plan, execute, "Other", log.Add));
            Reject<UnauthorizedAccessException>(() => RetireRun.ForCleanup(ReadPlan(trial, approved), execute, "Lab", log.Add));
            Reject<UnauthorizedAccessException>(() => new RetireRun(plan, execute, null, "Lab", log.Add));
            RetireRun Start(RetirePlan input) => RetireRun.ForCleanup(input, execute, "Lab", log.Add);
            foreach (var stale in new[] { approved.Replace(ownerHash, "-"), approved.Replace(new string('5', 64), new string('C', 64)),
                approved.Replace("FC#10,FB#12", "FB#12"), approved.Replace("Area/Flags", "Other/Flags"),
                approved.Replace("%MW6", "%MW8"), approved.Replace("Word\t%MW6", "Int\t%MW6") })
                Reject<InvalidDataException>(() => Start(ReadPlan(execute, stale)).Inspect(CleanupModel(), false));
            foreach (var change in new Action<SimulatedBlocks>[] {
                s => s.Edges.Add(("Keep", "Stage")), s => s.Edges.Add(("Outside", "Measure")),
                s => s.Edges.Add(("Control", "State")), s => s.Edges.Add(("Cycle", "Lamp")),
                s => s.Edges.Add(("Keep", "Count")), s => s.Edges.Add(("Step", "Stage")),
                s => s.Edges.Add(("Lamp", "Keep")),
                s => s.Edges.Remove(("State", "Step")), s => s.Unknown = true,
                s => s.Locations = n => new[] { new RetireEdge("Keep", "State", "foreign", localProjection: true) },
                s => s.Locations = n => new[] { new RetireEdge("Control", "State", "changed", localProjection: true) }
            })
            {
                var store = CleanupModel();
                change(store);
                Reject<InvalidDataException>(() => Start(plan).Inspect(store, false));
                Check(store.Deleted.Count == 0, "cleanup rejects new or stale edges before deletion");
            }
            CheckCleanupProof(plan, execute, copy, order, log, ReadPlan(execute, approved));
        }

        private static void CheckCleanupProof(RetirePlan plan, Request request, TrialCopy copy,
            string[] order, List<string> log, RetirePlan reloaded)
        {
            RetireRun Original(SimulatedBlocks model)
            {
                var run = RetireRun.ForCleanup(plan, request, "Lab", log.Add);
                run.Inspect(model, false);
                return run;
            }
            RetireRun Rehearse(RetirePlan input, SimulatedBlocks model, out ImportRun tx)
            {
                var run = new RetireRun(input, request, copy, "Lab", log.Add);
                run.Inspect(model, false);
                run.Inspect(model, true);
                tx = new ImportRun(true, () => false, log.Add);
                bool committed = false;
                tx.Retire(run, model, () => copy.RequirePath(copy.Path),
                    part => new MockTransaction { Close = () => { } }, t => true, t => committed = true);
                Check(committed && model.Deleted.SequenceEqual(order), "copy must retire the whole manifest in order");
                return run;
            }
            RetireRun Complete(RetirePlan input, SimulatedBlocks model)
            {
                var run = Rehearse(input, model, out var tx);
                var reopened = new SimulatedBlocks();
                reopened.Blocks.Clear();
                reopened.Edges.Clear();
                tx.Finish(() => copy.RequirePath(copy.Path), () => {
                    run.Verify(model, "Compiled");
                    return "compiled";
                }, null, () => reopened.Blocks.AddRange(model.Blocks), () => {
                    copy.RequirePath(copy.Path);
                    run.Verify(model, "Saved");
                });
                run.Verify(reopened, "ReopenBeforeCompile");
                run.Verify(reopened, "Reopened");
                return run;
            }
            void ChangeSurvivor(SimulatedBlocks model)
            {
                int i = model.Blocks.FindIndex(b => b.Name == "Spare");
                model.Blocks[i] = new RetireBlock("Spare", "Tag", 0, "Area/Flags", null, new string('F', 64), "Bool", "%M20.0");
            }
            var target = CleanupModel();
            var original = Original(target);
            Reject<UnauthorizedAccessException>(() => original.Delete(target, () => { }));
            Reject<UnauthorizedAccessException>(() => original.AcceptRehearsal(null, target));
            Reject<UnauthorizedAccessException>(() => original.AcceptRehearsal(original, target));
            var incomplete = CleanupModel();
            var pending = Rehearse(plan, incomplete, out _);
            Reject<InvalidOperationException>(() => pending.Verify(incomplete, "ReopenBeforeCompile"));
            pending.Verify(incomplete, "Compiled");
            Reject<InvalidOperationException>(() => pending.Verify(incomplete, "Reopened"));
            Reject<InvalidOperationException>(() => pending.Verify(incomplete, "ReopenBeforeCompile"));
            pending.Verify(incomplete, "Saved");
            pending.Verify(incomplete, "ReopenBeforeCompile");
            ChangeSurvivor(incomplete);
            Reject<InvalidDataException>(() => pending.Verify(incomplete, "Reopened"));
            Reject<UnauthorizedAccessException>(() => original.AcceptRehearsal(pending, target));
            var unsaved = CleanupModel();
            var failed = Rehearse(plan, unsaved, out var copyRun);
            Reject<IOException>(() => copyRun.Finish(() => { }, () => {
                failed.Verify(unsaved, "Compiled");
                return "compiled";
            }, null, () => { throw new IOException(); }, () => { }));
            Reject<InvalidOperationException>(() => failed.Verify(unsaved, "ReopenBeforeCompile"));
            Reject<UnauthorizedAccessException>(() => original.AcceptRehearsal(failed, target));
            Check(reloaded.Hash == plan.Hash, "same bytes in a separately loaded cleanup request");
            var distinct = Complete(reloaded, CleanupModel());
            Reject<UnauthorizedAccessException>(() => original.AcceptRehearsal(distinct, target));
            var other = CleanupModel();
            ChangeSurvivor(other);
            var mismatched = Complete(plan, other);
            Reject<UnauthorizedAccessException>(() => original.AcceptRehearsal(mismatched, target));
            original.Inspect(target, true);
            Reject<UnauthorizedAccessException>(() => original.Delete(target, () => { }));
            Check(!original.CanDelete && target.Deleted.Count == 0, "two original inspections cannot replace rehearsal");

            var changed = CleanupModel();
            var stale = Original(changed);
            var consumed = Complete(plan, CleanupModel());
            ChangeSurvivor(changed);
            Reject<InvalidDataException>(() => stale.AcceptRehearsal(consumed, changed));
            Reject<UnauthorizedAccessException>(() => Original(target).AcceptRehearsal(consumed, target));
            Check(!stale.CanDelete && changed.Deleted.Count == 0, "failed recheck consumes proof without enabling writes");

            foreach (string fault in new[] { "caller", "read", "commit", "compare", "save", null })
            {
                log.Clear();
                var store = CleanupModel();
                var cleanup = Original(store);
                var proof = Complete(plan, CleanupModel(true));
                cleanup.AcceptRehearsal(proof, store);
                Reject<UnauthorizedAccessException>(() => Original(target).AcceptRehearsal(proof, target));
                int opens = 0, commits = 0, saves = 0;
                MockTransaction Open(string part) { opens++; return new MockTransaction { Close = () => { } }; }
                Reject<UnauthorizedAccessException>(() => new ImportRun(true, () => false, log.Add)
                    .Retire(cleanup, store, () => { }, Open, tx => true, tx => commits++));
                Check(opens == 0 && cleanup.CanDelete, "reject a mismatched transaction scope before opening");
                store.After = name => {
                    if (name != "Measure") return;
                    if (fault == "caller") store.Edges.Add(("Keep", "State"));
                    if (fault == "read") store.Locations = n => Array.Empty<RetireEdge>();
                };
                var run = new ImportRun(false, () => false, log.Add);
                void Execute()
                {
                    run.Retire(cleanup, store, () => { }, Open, tx => fault != "commit", tx => commits++);
                    run.Finish(() => { }, () => {
                        cleanup.Verify(store, "Compiled");
                        return fault == "compare" ? "changed" : "same";
                    }, "same", () => { saves++; if (fault == "save") throw new IOException(); },
                        () => cleanup.Verify(store, "Saved"));
                }
                bool interrupted = fault == "caller" || fault == "read";
                if (interrupted) Reject<InvalidDataException>(Execute);
                else if (fault == "save") Reject<IOException>(Execute);
                else if (fault != null) Reject<InvalidOperationException>(Execute);
                else Execute();
                Check(opens == 1 && commits == (interrupted || fault == "commit" ? 0 : 1) &&
                    saves == (fault == "save" || fault == null ? 1 : 0) && !cleanup.CanDelete,
                    "cleanup transaction, compare and save gates " + fault);
                Check(store.Deleted.SequenceEqual(interrupted ? order.Take(2) : order.AsEnumerable()) &&
                    log.Any(s => s.Contains("scope=Original") && s.Contains("stage=RehearsalVerified")) &&
                    log.Any(s => s.Contains("scope=Copy") && s.Contains("stage=Saved Check=Passed")) &&
                    log.Any(s => s.Contains("scope=Original") && s.Contains("stage=Saved Check=Passed")) == (fault == null),
                    "cleanup stops at the failing stage " + fault);
                if (fault == null)
                    Check(store.Blocks.Select(b => b.Name).SequenceEqual(new[] { "Keep", "Spare" }),
                        "cleanup preserves the retained FC and tag");
            }
        }
    }
}
