using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        // Only the requested object reports its own locations. In particular,
        // Control has neither a reported declaration nor a local projection.
        private static SimulatedBlocks DeclarationModel(Func<string> change = null)
        {
            var store = new SimulatedBlocks();
            store.Blocks.Add(new RetireBlock("Frame", "UDT", 0, "/Records", null, new string('5', 64)));
            store.Blocks.Add(new RetireBlock("Atom", "UDT", 0, "/Records", null, new string('6', 64)));
            IEnumerable<RetireEdge> Locations(string query)
            {
                string fault = change?.Invoke();
                if (query == "State" && fault != "reverse-only")
                {
                    var members = new List<string> { "First" };
                    if (fault != "missing") members.Add(fault == "renamed" ? "Other" : "Second");
                    if (fault == "added") members.Add("Third");
                    if (fault == "shuffle") members.Reverse();
                    foreach (var member in members)
                        yield return new RetireEdge("State", "Frame",
                            "ReferenceType=InstanceType Access=Declaration Member=" + member, typeDeclaration: true);
                    if (fault == "unknown") throw new InvalidDataException("Unresolved synthetic member");
                }
                if (query == "Frame")
                {
                    // A reverse query still represents State -> Frame. This
                    // particular location disappears once State is deleted.
                    if (!store.Deleted.Contains("State") && fault != "reverse-missing")
                        yield return new RetireEdge("State", "Frame",
                            "ReferenceType=TypeInstance Access=Declaration Member=First", typeDeclaration: true);
                    if (!store.Deleted.Contains("State") && fault == "reverse-added")
                        yield return new RetireEdge("State", "Frame",
                            "ReferenceType=TypeInstance Access=Declaration Member=Second", typeDeclaration: true);
                    if (fault != "nested-missing")
                        yield return new RetireEdge("Frame", "Atom",
                            "ReferenceType=InstanceType Access=Declaration Member=Items", typeDeclaration: true);
                    if (fault == "nested-added")
                        yield return new RetireEdge("Frame", "Atom",
                            "ReferenceType=InstanceType Access=Declaration Member=Backup", typeDeclaration: true);
                }
            }
            store.Locations = Locations;
            return store;
        }

        private static void CheckDeclarationFlow(string directory)
        {
            var root = Paths.NewFolder(directory, "retire-declarations");
            var dest = Paths.NewFolder(root.FullName, "copy");
            var original = Path.Combine(root.FullName, "Demo.ap21");
            var restored = new FileInfo(Path.Combine(dest.FullName, "Demo.ap21"));
            File.WriteAllText(original, "synthetic original");
            File.WriteAllText(restored.FullName, "synthetic copy");
            var copy = new TrialCopy(dest, original, restored);
            var log = new List<string>();
            var review = new Request(new[] { "trial", "--plc", "Lab", "--review-retire", "pick.tsv" });
            var trial = new Request(new[] { "trial", "--plc", "Lab", "--retire", "RetireReview.tsv" });
            const string owner = "Lab\tFB\t10\tControl", frame = "Lab\tUDT\t-\tFrame";
            var rows = new[] { "Lab\tOB\t30\tCycle", "Lab\tInstanceDB\t10\tState", owner, frame, "Lab\tUDT\t-\tAtom" };
            var order = new[] { "Cycle", "State", "Control", "Frame", "Atom" };
            var callers = new[] { "-", "OB#30", "OB#30,InstanceDB#10", "InstanceDB#10,FB#10", "UDT#Frame" };
            string simple = RetirePlan.Selection + "\n" + string.Join("\n", rows);
            string extended = RetirePlan.ExtendedSelection + "\n" + string.Join("\n", rows.Select(r => r + "\t-\t-\t-"));
            RetirePlan Parse(Request request, string text) =>
                RetirePlan.Parse(request, Encoding.UTF8.GetBytes(text), Array.Empty<string>());
            RetireRun Preview(string text) => new RetireRun(Parse(review, text), review, copy, "Lab", log.Add);
            RetireRun Start(RetirePlan plan) => new RetireRun(plan, trial, copy, "Lab", log.Add);

            foreach (var format in new[] { simple, extended })
            {
                var folder = format == simple ? root : Paths.NewFolder(root.FullName, "extended");
                var run = Preview(format);
                var model = DeclarationModel();
                run.Inspect(model, false);
                run.Inspect(DeclarationModel(() => "shuffle"), true);
                run.Verify(DeclarationModel(), "Reopened");
                run.PublishReview(folder);
                var plan = Imports.Load(trial, folder).Retirement;
                Check(File.ReadLines(Path.Combine(folder.FullName, trial.RetirePath)).First() == RetirePlan.DeclarationHeader &&
                    plan.Rows.Select(r => r.Callers).SequenceEqual(callers) && plan.Rows.All(r => r.OwnerReads == "-") &&
                    plan.Rows.Where(r => r.DeclarationDigest != "-").Select(r => r.Name).SequenceEqual(new[] { "State", "Frame" }) &&
                    model.Deleted.Count == 0 && !run.CanDelete,
                    "both selections bind declarations to queries, infer the FB user and deduplicate callers");
            }

            // A type-side result alone must still identify both consumers.
            var reverse = Preview(simple);
            var reverseRoot = Paths.NewFolder(root.FullName, "reverse");
            var reverseStore = DeclarationModel(() => "reverse-only");
            reverse.Inspect(reverseStore, false);
            reverse.Inspect(reverseStore, true);
            reverse.Verify(reverseStore, "Reopened");
            reverse.PublishReview(reverseRoot);
            var reversePlan = Imports.Load(trial, reverseRoot).Retirement;
            Check(reversePlan.Rows.Select(r => r.Callers).SequenceEqual(callers) &&
                reversePlan.Rows.Single(r => r.DeclarationDigest != "-").Name == "Frame",
                "a reverse-only declaration binds to the type query without reversing the dependency");
            foreach (var fault in new[] { null, "reverse-only" })
            {
                var model = DeclarationModel(() => fault);
                Reject<InvalidDataException>(() => Preview(simple.Replace(owner + "\n", "")).Inspect(model, false));
                Reject<InvalidDataException>(() => Preview(simple.Replace(owner + "\n" + frame, frame + "\n" + owner)).Inspect(model, false));
            }
            foreach (var edge in new[] { ("Control", "State"), ("Keep", "Frame"), ("Atom", "Frame") })
            {
                var model = DeclarationModel();
                model.Edges.Add(edge);
                Reject<InvalidDataException>(() => Preview(simple).Inspect(model, false));
            }
            log.Clear();
            Reject<InvalidDataException>(() => Preview(simple).Inspect(DeclarationModel(() => "unknown"), false));
            Check(log.Any(line => line.Contains("stage=Baseline") && line.Contains("Check=Rejected") &&
                line.Contains("Query=InstanceDB#10") && line.Contains("Unresolved synthetic member")),
                "audit the failing query even if enumeration produced valid edges first");

            var approved = Imports.Load(trial, root).Retirement;
            var manifest = File.ReadAllText(Path.Combine(root.FullName, trial.RetirePath));
            string digest = approved.Rows[1].DeclarationDigest;
            Reject<InvalidDataException>(() => Parse(trial, manifest.Replace(digest, "bad")));
            Reject<InvalidDataException>(() => Parse(trial, manifest.Replace(digest, "-")
                .Replace(approved.Rows[3].DeclarationDigest, "-")));
            string Downgrade(bool ten) => string.Join("\n", File.ReadAllLines(Path.Combine(root.FullName, trial.RetirePath))
                .Select(line => line.Split('\t')).Select(f => string.Join("\t", ten ? f.Take(10) : f.Take(4).Concat(f.Skip(7).Take(2)))));
            foreach (var stale in new[] { Downgrade(false), Downgrade(true), manifest.Replace(digest, "-"),
                manifest.Replace(digest, approved.Rows[3].DeclarationDigest) })
            {
                var plan = Parse(trial, stale);
                Reject<InvalidDataException>(() => Start(plan).Inspect(DeclarationModel(), false));
            }

            // All these changes leave the caller set and object identities intact.
            foreach (var fault in new[] { "missing", "added", "renamed", "reverse-missing", "reverse-added", "nested-added" })
            {
                var changed = DeclarationModel(() => fault);
                Reject<InvalidDataException>(() => Start(approved).Inspect(changed, false));
                var preview = Preview(simple);
                preview.Inspect(DeclarationModel(), false);
                Reject<InvalidDataException>(() => preview.Inspect(changed, true));
                var reopen = Preview(extended);
                reopen.Inspect(DeclarationModel(), false);
                reopen.Inspect(DeclarationModel(), true);
                Reject<InvalidDataException>(() => reopen.Verify(changed, "Reopened"));
                Reject<InvalidOperationException>(() => reopen.PublishReview(dest));
            }

            foreach (var fault in new[] { "added", "missing", "reverse-missing", "reverse-added", "nested-missing", "nested-added", null })
            {
                string change = null;
                var store = DeclarationModel(() => change);
                var run = Start(approved);
                run.Inspect(store, false);
                run.Inspect(store, true);
                store.After = name => { if (name == "Cycle") change = fault; };
                int commits = 0;
                void Delete() => new ImportRun(true, () => false, log.Add).Retire(run, store, () => copy.RequirePath(copy.Path),
                    part => new MockTransaction { Close = () => { } }, tx => true, tx => commits++);
                if (fault != null)
                {
                    Reject<InvalidDataException>(Delete);
                    Check(commits == 0 && store.Deleted.SequenceEqual(order.Take(fault.StartsWith("nested-", StringComparison.Ordinal) ? 3 : 1)),
                        "reject declaration drift before deleting its reporting object " + fault);
                    continue;
                }
                Delete();
                run.Verify(store, "Compiled");
                run.Verify(store, "Reopened");
                Check(commits == 1 && store.Deleted.SequenceEqual(order) && store.Blocks.Single().Name == "Keep",
                    "discount only the deleted caller while retaining the nested declaration check");
            }

            // A single flattened member can be the only evidence that an
            // intervening type still needs the leaf, even with no peer report.
            foreach (string reporter in new[] { "State", "Atom" })
            {
                var flat = DeclarationModel();
                string[] chain = { "Frame" };
                flat.Locations = query => query == reporter && !flat.Deleted.Contains("State") ?
                    new[] { new RetireEdge("State", "Atom", "Member=Header.Value", typeDeclaration: true, via: chain) } :
                    Array.Empty<RetireEdge>();
                var dir = Paths.NewFolder(root.FullName, "flattened-" + reporter);
                var preflight = Preview(simple);
                preflight.Inspect(flat, false);
                preflight.Inspect(flat, true);
                preflight.Verify(flat, "Reopened");
                preflight.PublishReview(dir);
                var flatPlan = Imports.Load(trial, dir).Retirement;
                Check(flatPlan.Rows[3].Callers == "InstanceDB#10,FB#10" &&
                    flatPlan.Rows[4].Callers == "InstanceDB#10,FB#10,UDT#Frame",
                    "bind both outer consumers and the intermediate type " + reporter);
                Reject<InvalidDataException>(() => Preview(simple.Replace(frame + "\n", "")).Inspect(flat, false));
                Reject<InvalidDataException>(() => Preview(simple.Replace(owner + "\n", "")).Inspect(flat, false));
                Reject<InvalidDataException>(() => Preview(simple.Replace(frame + "\n" + rows[4], rows[4] + "\n" + frame))
                    .Inspect(flat, false));
                foreach (var invalid in new[] { new[] { "Missing" }, new[] { "Keep" }, new[] { "Atom" },
                    new[] { "Frame", "Frame" } })
                {
                    chain = invalid;
                    Reject<InvalidDataException>(() => Preview(simple).Inspect(flat, false));
                }
                chain = new[] { "Frame" };
                var execute = Start(flatPlan);
                execute.Inspect(flat, false);
                execute.Inspect(flat, true);
                execute.Delete(flat, () => copy.RequirePath(copy.Path));
                Check(flat.Deleted.SequenceEqual(order), "verified nested declaration order " + reporter);
            }
            var externalOwner = DeclarationModel();
            string field = "Left";
            externalOwner.Locations = query => query == "Control" ?
                new[] { new RetireEdge("Control", "Frame", "Member=" + field, typeDeclaration: true) } :
                Array.Empty<RetireEdge>();
            var retained = Preview(simple.Replace(owner + "\n", "").Replace(frame + "\n", ""));
            retained.Inspect(externalOwner, false);
            field = "Right";
            Reject<InvalidDataException>(() => retained.Inspect(externalOwner, true));

            var cleanup = new Request(new[] { "cleanup", "--plc", "Lab", "--retire", trial.RetirePath });
            var clean = Imports.Load(cleanup, root).Retirement;
            var target = RetireRun.ForCleanup(clean, cleanup, "Lab", log.Add);
            target.Inspect(DeclarationModel(), false);
            var rehearsal = new RetireRun(clean, cleanup, copy, "Lab", log.Add);
            var replica = DeclarationModel();
            rehearsal.Inspect(replica, false);
            rehearsal.Inspect(replica, true);
            rehearsal.Delete(replica, () => copy.RequirePath(copy.Path));
            foreach (string stage in new[] { "Compiled", "Saved", "ReopenBeforeCompile", "Reopened" })
                rehearsal.Verify(replica, stage);
            Reject<InvalidDataException>(() => target.AcceptRehearsal(rehearsal, DeclarationModel(() => "renamed")));
            Check(!target.CanDelete, "changed declaration location in original invalidates successful rehearsal");
        }
    }
}
