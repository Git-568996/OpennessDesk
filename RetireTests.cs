using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Relation = OpennessDesk.RetireEdge.Relation;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        // Shared by the hosted and SDK builds. No Siemens objects or installed settings.
        private static void CheckRetirement(string directory)
        {
            CheckDeclarationXml();
            CheckDeclarationFlow(directory);
            CheckCleanup(directory);
            CheckRetireTypes();
            CheckRetireFlow(directory);
            CheckRetireProjection();
            CheckPwm(directory);
            var root = Paths.NewFolder(directory, "retire-plan");
            var lists = Paths.NewFolder(root.FullName, "lists");
            const string selection = "lists/select.tsv", plan = "lists/plan.tsv";
            string file = Path.Combine(lists.FullName, "plan.tsv");
            const string header = "PLC\tKind\tNumber\tName";
            const string approved = header + "\tIdentitySHA256\tReferencedBy";
            const string ob = "Lab\tOB\t30\tOldCycle", db = "Lab\tInstanceDB\t12\tOldState", fb = "Lab\tFB\t12\t旧逻辑";
            string a = new string('A', 64), b = new string('B', 64), c = new string('C', 64);
            string candidates = string.Join("\n", header, ob, db, fb);
            string rows = string.Join("\r\n", approved, ob + "\t" + a + "\t-", db + "\t" + b + "\tOB#30",
                fb + "\t" + c + "\tOB#30,InstanceDB#12") + "\r\n";
            const string scl = "scl:Update.scl", type = "udt:Data.udt";
            string update = Path.Combine(root.FullName, "Update.scl");
            File.WriteAllText(update, "FUNCTION_BLOCK \"Replacement\"\nBEGIN\nEND_FUNCTION_BLOCK");
            File.WriteAllText(Path.Combine(root.FullName, "Data.udt"), "TYPE \"Data\"\nSTRUCT\nX : Bool;\nEND_STRUCT;\nEND_TYPE");
            string reviewFile = Path.Combine(lists.FullName, "select.tsv");
            File.WriteAllText(reviewFile, candidates);
            File.WriteAllText(file, rows, new UTF8Encoding(true));
            Imports Load(params string[] tail) => Imports.Load(
                new Request(new[] { "trial", "--plc", "Lab" }.Concat(tail).ToArray()), root);

            var review = Load("--review-retire", selection);
            var only = Load("--retire", plan);
            var mixed = Load("--retire", plan, scl);
            var staged = Load("--compile-types", "--retire", plan, type, scl);
            var download = Imports.Load(new Request(new[] { "trial-download", "--plc", "Lab",
                "--stop", "--retire", plan, scl }), root);
            Check(review.Retirement != null && review.Count == 0 && review.Summary.Contains(Paths.Hash(reviewFile)) &&
                review.Summary.Contains("旧逻辑"), "candidate list without imports, LF without final newline");
            Check(only.Retirement != null && only.Count == 0 && only.TypeCount == 0 &&
                only.Summary.Contains(Paths.Hash(file)), "retirement only, hash includes BOM, CRLF and final newline");
            Check(mixed.Count == 1 && staged.Count == 2 && staged.TypeCount == 1 && download.Count == 1 &&
                Load(scl).Retirement == null, "retirement is separate from ordinary and staged imports");
            foreach (var batch in new[] { only, mixed, staged, download })
            {
                var text = batch.Summary;
                Check(batch.Retirement != null && text.Contains("Lab") && text.Contains(Paths.Hash(file)) &&
                    text.Contains(a) && text.Contains(b) && text.Contains(c) &&
                    text.IndexOf("OldCycle", StringComparison.Ordinal) >= 0 &&
                    text.IndexOf("OldCycle", StringComparison.Ordinal) < text.IndexOf("OldState", StringComparison.Ordinal) &&
                    text.IndexOf("OldState", StringComparison.Ordinal) < text.IndexOf("旧逻辑", StringComparison.Ordinal) &&
                    text.Contains("OB#30,InstanceDB#12"), "reviewed order, identities and incoming references are visible");
                if (batch.Count > 0)
                    Check(text.Contains("Replacement") && text.Contains(Paths.Hash(update)), "incremental inputs remain visible");
            }

            string frozen = mixed.Summary;
            File.WriteAllText(file, rows.Replace(a, new string('D', 64)), new UTF8Encoding(true));
            Check(mixed.Summary == frozen && Load("--retire", plan, scl).Summary != frozen,
                "editing the list cannot change an already captured plan");
            File.WriteAllText(file, rows);
            File.WriteAllText(update, "FUNCTION_BLOCK \"oldcycle\"\nBEGIN\nEND_FUNCTION_BLOCK");
            Check(mixed.Summary == frozen, "editing the imported source cannot change the approved batch");
            Reject<InvalidDataException>(() => Load("--retire", plan, scl));
            Reject<InvalidDataException>(() => Load("--review-retire", selection, scl));
            File.WriteAllText(Path.Combine(root.FullName, "Change.xml"),
                "<Document><SW.Blocks.FB><AttributeList><Name>旧逻辑</Name></AttributeList></SW.Blocks.FB></Document>");
            Reject<InvalidDataException>(() => Load("--retire", plan, "block:Change.xml"));
            foreach (string kind in new[] { "FB", "InstanceDB", "GlobalDB", "ArrayDB" })
            {
                File.WriteAllText(Path.Combine(root.FullName, "Change.xml"),
                    $"<Document><SW.Blocks.{kind}><AttributeList><Name>NewBlock</Name><Number>12</Number>" +
                    $"</AttributeList></SW.Blocks.{kind}></Document>");
                Reject<InvalidDataException>(() => Load("--retire", plan, "block:Change.xml"));
            }
            Reject<InvalidDataException>(() => Load("--review-retire", plan));
            Reject<InvalidDataException>(() => Load("--retire", selection));

            // A candidate is still an explicit PLC-bound list, never a wildcard or an implicit search.
            foreach (string bad in new[] {
                "", header, header + "\n", candidates.Replace("PLC", "Plc"), candidates.Replace("Kind", "Number"),
                candidates.Replace(ob, ob + "\t"), candidates.Replace(db, ""), candidates.Replace(fb, "Lab\tFB\t12"),
                candidates.Replace(db, db.Replace("Lab", "lab")), candidates.Replace(fb, fb.Replace("Lab", "Other")),
                candidates + "\n" + ob, candidates + "\nLab\tFB\t13\toldcycle", candidates + "\nLab\tOB\t30\tOther",
                candidates.Replace("InstanceDB", "ArrayDB"), candidates.Replace("InstanceDB", "DB"),
                candidates.Replace("FB", "SFB"), candidates.Replace("OB", "ob"), candidates.Replace("OB", "*")
            })
            {
                File.WriteAllText(reviewFile, bad);
                Reject<InvalidDataException>(() => Load("--review-retire", selection));
            }

            void RejectPlan(string text)
            {
                File.WriteAllText(file, text);
                Reject<InvalidDataException>(() => Load("--retire", plan));
            }
            foreach (var name in new[] { "", "  ", " OldCycle", "OldCycle ", "Old*", "Old?", "Old\0Cycle",
                "Old\tCycle", "Old\rCycle", "Old\u202ECycle", "Old\uFEFFCycle" })
                RejectPlan(rows.Replace("OldCycle", name));
            foreach (var number in new[] { "", "0", "-1", "+30", "030", " 30", "30.0", "2147483648" })
                RejectPlan(rows.Replace("\t30\t", "\t" + number + "\t"));
            foreach (var hash in new[] { "", a.Substring(1), a + "A", a.ToLowerInvariant(), new string('G', 64), a + " " })
                RejectPlan(rows.Replace(a, hash));
            foreach (var callers in new[] { "", " ", "-,OB#30", "OB#30,", ",InstanceDB#12", "OB#30,OB#30",
                "InstanceDB#12,OB#30", "OB#30, InstanceDB#12", "OB#31", "OB#030", "ob#30", "FB#12", "Other" })
                RejectPlan(rows.Replace("OB#30,InstanceDB#12", callers));
            RejectPlan(rows.Replace("\t-\r\n", "\tInstanceDB#12\r\n")); // forward reference and cycle
            RejectPlan(rows.Replace("\t-\r\n", "\tOB#30\r\n")); // self reference
            RejectPlan(rows.Replace("IdentitySHA256", "SHA256"));
            RejectPlan(rows.Replace("ReferencedBy", "References"));
            RejectPlan(rows.Replace(fb, fb.Replace("Lab", "Other")));
            RejectPlan(rows + "Lab\tFB\t12\tDuplicate\t" + c + "\t-");
            File.WriteAllBytes(file, Encoding.UTF8.GetBytes(rows.Replace("旧逻辑", "Invalid@"))
                .Select(x => x == (byte)'@' ? (byte)0xFF : x).ToArray());
            Reject<InvalidDataException>(() => Load("--retire", plan));
            File.WriteAllBytes(file, new byte[RetirePlan.MaxBytes + 1]);
            Reject<InvalidDataException>(() => Load("--retire", plan));
            CheckRetireExecution(root);
        }

        private sealed class SimulatedBlocks : IRetireStore
        {
            public string Plc { get; set; } = "Lab";
            internal readonly List<RetireBlock> Blocks = new List<RetireBlock> {
                new RetireBlock("Cycle", "OB", 30, "/Old", null, new string('1', 64)),
                new RetireBlock("State", "InstanceDB", 10, "/Old", "Control", new string('2', 64)),
                new RetireBlock("Control", "FB", 10, "/Old", null, new string('3', 64)),
                new RetireBlock("Keep", "FC", 30, "/Keep", null, new string('4', 64))
            };
            internal readonly List<(string From, string To)> Edges = new List<(string, string)> {
                ("Cycle", "Control"), ("Cycle", "State"), ("Cycle", "State"), ("Cycle", "Keep")
            };
            internal readonly List<string> Deleted = new List<string>();
            internal Action<string> After;
            internal Func<string, IEnumerable<RetireEdge>> Locations = name => Array.Empty<RetireEdge>();
            internal bool Unknown;
            public RetireBlock[] Read(bool fingerprints, string target = null) => Blocks.ToArray();
            public IEnumerable<RetireEdge> References(string name)
            {
                if (Unknown) throw new InvalidDataException("unavailable cross references");
                return Edges.Where(e => e.From == name || e.To == name)
                    .Select(e => new RetireEdge(e.From, e.To, "Query=" + name)).Concat(Locations(name));
            }
            public void Delete(RetirePlan.Row row)
            {
                Blocks.Remove(Blocks.Single(b => b.Name == row.Name));
                Edges.RemoveAll(e => e.From == row.Name);
                Deleted.Add(row.Name);
                After?.Invoke(row.Name);
            }
        }

        private static void CheckRetireExecution(DirectoryInfo root)
        {
            var dest = Paths.NewFolder(root.FullName, "restored");
            string original = Path.Combine(root.FullName, "Lab.ap21");
            var restored = new FileInfo(Path.Combine(dest.FullName, "Lab.ap21"));
            File.WriteAllText(original, "synthetic original");
            File.WriteAllText(restored.FullName, "synthetic copy");
            var copy = new TrialCopy(dest, original, restored);
            var log = new List<string>();
            var inspect = new Request(new[] { "trial", "--plc", "Lab", "--review-retire", "candidates.tsv" });
            var execute = new Request(new[] { "trial-download", "--plc", "Lab", "--retire", "RetireReview.tsv" });
            var preview = RetirePlan.Parse(inspect, Encoding.UTF8.GetBytes(RetirePlan.Selection +
                "\nLab\tOB\t30\tCycle\nLab\tInstanceDB\t10\tState\nLab\tFB\t10\tControl"), Array.Empty<string>());
            var importingReview = new Request(new[] { "trial", "--plc", "Lab", "--review-retire", "candidates.tsv", "scl:New.scl" });
            Check(!inspect.Includes("copy-edit") && importingReview.Includes("copy-edit") &&
                !importingReview.Deletes && execute.Deletes && execute.Includes("copy-edit") && !execute.Includes("save"),
                "review with imports and deletion share a copy grant without saving the original");
            preview.RequireScope(importingReview, copy, "Lab");
            var review = new RetireRun(preview, inspect, copy, "Lab", log.Add);
            var store = new SimulatedBlocks();
            Reject<UnauthorizedAccessException>(() => new RetireRun(preview, inspect, null, "Lab", log.Add));
            Reject<UnauthorizedAccessException>(() => new RetireRun(preview, inspect, copy, "Sub", log.Add));
            Reject<UnauthorizedAccessException>(() => new RetireRun(preview, execute, copy, "Lab", log.Add));
            review.Inspect(store, false);
            review.Inspect(store, true);
            Reject<UnauthorizedAccessException>(() => review.Delete(store, () => { }));
            Reject<InvalidOperationException>(() => review.PublishReview(root));
            review.Verify(store, "Compiled");
            review.Verify(new SimulatedBlocks(), "Reopened");
            review.PublishReview(root);
            Reject<IOException>(() => review.PublishReview(root));
            var plan = Imports.Load(execute, root).Retirement;
            Check(store.Deleted.Count == 0 && plan.Rows.Select(r => r.Callers).SequenceEqual(
                new[] { "-", "OB#30", "OB#30,InstanceDB#10" }), "deduplicate locations, account for InstanceOf even without a code edge");
            Check(log.Last().Contains(plan.Hash) && log.Last().Contains("ReviewOnly"), "actual bytes match review audit");
            var incompatible = new Request(new[] { "apply", "--plc", "Lab", "block:input.xml" });
            Reject<UnauthorizedAccessException>(() => plan.RequireScope(incompatible, copy, "Lab"));
            var sameFileReview = new Request(new[] { "trial", "--plc", "Lab",
                "--review-retire", "RetireReview.tsv", "block:input.xml" });
            Reject<UnauthorizedAccessException>(() => plan.RequireScope(sameFileReview, copy, "Lab"));
            RetireRun Start() => new RetireRun(plan, execute, copy, "Lab", log.Add);
            CheckOwnership(Start, log, copy);
            foreach (var change in new Action<SimulatedBlocks>[] {
                s => s.Plc = "Other",
                s => s.Blocks.RemoveAt(1),
                s => s.Blocks[0] = new RetireBlock("Cycle", "FB", 30, "/Old", null, new string('1', 64)),
                s => s.Blocks[0] = new RetireBlock("Cycle", "OB", 31, "/Old", null, new string('1', 64)),
                s => s.Blocks[0] = new RetireBlock("cycle", "OB", 30, "/Old", null, new string('1', 64)),
                s => s.Blocks[0] = new RetireBlock("Cycle", "OB", 30, "/Old", null, new string('8', 64)),
                s => s.Edges.Add(("Keep", "Cycle")),
                s => s.Edges.Add(("External", "State")),
                s => s.Edges.Add(("Control", "Control")),
                s => s.Edges.Add(("Control", "Cycle")),
                s => s.Edges.Add(("Control", "State")),
                s => s.Edges.RemoveAll(e => e.To == "State"),
                s => s.Blocks.Add(new RetireBlock("Extra", "InstanceDB", 11, "", "Control", new string('5', 64))),
                s => s.Blocks.Add(new RetireBlock("Another", "GlobalDB", 10, "", null, new string('6', 64))),
                s => s.Blocks.Add(new RetireBlock("CYCLE", "OB", 31, "", null, new string('7', 64))),
                s => s.Unknown = true
            })
            {
                var trial = Start();
                store = new SimulatedBlocks();
                trial.Inspect(store, false);
                change(store);
                Reject<InvalidDataException>(() => trial.Inspect(store, true));
                Reject<InvalidDataException>(() => Start().Inspect(store, false));
                Check(store.Deleted.Count == 0, "baseline or post-import mismatch prevents first deletion");
            }

            void Attempt(string fault)
            {
                store = new SimulatedBlocks();
                log.Clear();
                int opened = 0, commits = 0, saves = 0, downloads = 0;
                bool active = false;
                void Guard()
                {
                    copy.RequirePath(restored);
                    if (fault == "revoked" && store.Deleted.Count == 1) throw new UnauthorizedAccessException();
                }
                var retirement = new RetireRun(plan, execute, copy, "Lab", line => {
                    if (fault == "audit" && line.Contains("DeletePending")) throw new IOException();
                    log.Add(line);
                });
                var run = new ImportRun(fault != "original", () => false, log.Add);
                store.After = name => {
                    if (!active) throw new Exception("delete outside transaction");
                    if (name != "Cycle") return;
                    if (fault == "delete") throw new IOException();
                    if (fault == "cascade") store.Blocks.RemoveAt(0);
                    if (fault == "new caller") store.Edges.Add(("Keep", "State"));
                    if (fault == "identity") store.Blocks[0] =
                        new RetireBlock("State", "InstanceDB", 10, "/Old", "Control", new string('8', 64));
                    if (fault == "collateral") store.Blocks.RemoveAt(store.Blocks.Count - 1);
                };
                try
                {
                    retirement.Inspect(store, false);
                    store.Blocks.Add(new RetireBlock("Replacement", "FB", 50, "", null, new string('9', 64)));
                    if (fault != "skip") retirement.Inspect(store, true);
                    run.Retire(retirement, store, Guard, part => {
                        active = true;
                        opened++;
                        return new MockTransaction { Close = () => {
                            active = false;
                            if (fault == "dispose") throw new IOException();
                        }};
                    }, tx => fault != "cannot commit", tx => commits++);
                    run.Finish(Guard, () => {
                        if (active) throw new Exception("compile inside transaction");
                        if (fault == "warning") throw new InvalidOperationException();
                        retirement.Verify(store, "Compiled");
                        return "ok";
                    }, null, () => saves++, Guard);
                    if (fault == "reappeared") store.Blocks.Add(new SimulatedBlocks().Blocks.First());
                    if (fault == "changed") store.Blocks[0] = new RetireBlock("Keep", "FC", 30, "/Keep", null, "altered");
                    retirement.Verify(store, "Reopened");
                    downloads++;
                }
                catch (Exception e) when (e is InvalidDataException || e is InvalidOperationException ||
                    e is UnauthorizedAccessException || e is IOException) { run.Failed(e); }
                Check(!active && opened == (fault == "original" || fault == "skip" ? 0 : 1) &&
                    downloads == (fault == null ? 1 : 0), "only verified successful copies can proceed " + fault);
                bool saved = fault == null || fault == "changed" || fault == "reappeared";
                Check(saves == (saved ? 1 : 0) && commits == (saved || fault == "dispose" || fault == "warning" ? 1 : 0),
                    "commit and save gates " + fault);
                if (fault == null)
                {
                    Check(store.Deleted.SequenceEqual(new[] { "Cycle", "State", "Control" }) &&
                        store.Blocks.Select(b => b.Name).SequenceEqual(new[] { "Keep", "Replacement" }) &&
                        log.Count(s => s.Contains("DeletePending")) == 3 &&
                        log.Any(s => s.Contains("AfterRetire") && s.Contains("Transaction=Committed")) &&
                        log.Last().Contains("Reopened"), "ordered deletion, exact survivors and commit audit");
                    Reject<UnauthorizedAccessException>(() => retirement.Delete(store, Guard));
                }
                else if (new[] { "original", "skip", "audit" }.Contains(fault))
                    Check(store.Deleted.Count == 0, "no delete " + fault);
                else if (saved)
                    Check(log.Any(s => s.Contains("stage=Reopened Check=Started")) &&
                        !log.Any(s => s.Contains("stage=Reopened Check=Passed")), "reopen rejection has no success marker");
                else if (new[] { "delete", "revoked", "new caller", "cascade", "collateral", "identity" }.Contains(fault))
                    Check(store.Deleted.Count == 1 && log.Last().Contains("ReleasedWithoutCommit"),
                        "abort before second delete " + fault);
            }
            foreach (var fault in new[] { null, "original", "skip", "audit", "delete", "revoked", "new caller", "cascade",
                "collateral", "identity", "cannot commit", "dispose", "warning", "reappeared", "changed" }) Attempt(fault);
            Check(File.ReadAllText(original) == "synthetic original", "original fixture stays intact");

            string Identity(string group, params (string, string)[] data) =>
                RetireBlock.Fingerprint(original, "CPU", "Lab", group, "Test", "FB", 1, "SCL", null, data);
            string proof = Identity("/Group", ("ProgramCode", "1"), ("Interface", "2"));
            Check(proof == Identity("/Group", ("Interface", "2"), ("ProgramCode", "1")) &&
                proof != Identity("/Other", ("ProgramCode", "1"), ("Interface", "2")) &&
                proof != Identity("/Group", ("ProgramCode", "3"), ("Interface", "2")),
                "stable fingerprint order, group and content binding");
            Reject<InvalidDataException>(() => Identity(""));
            Reject<InvalidDataException>(() => Identity("", ("Comments", "1")));
            Reject<InvalidDataException>(() => Identity("", ("Code", "1"), ("Code", "2")));
        }

        private static void CheckOwnership(Func<RetireRun> start, List<string> log, TrialCopy copy)
        {
            var model = new SimulatedBlocks();
            var db = model.Blocks[1];
            var fb = model.Blocks[2];
            var different = new RetireBlock("Other", "FB", 20, "", null, null);
            var wrongCase = new RetireBlock("control", "FB", 10, "", null, null);
            var wrongKind = new RetireBlock("Control", "FC", 10, "", null, null);
            foreach (var invalid in new[] { different, wrongCase, wrongKind })
            {
                Reject<InvalidDataException>(() => RetireEdge.Instance(db, invalid));
                Reject<InvalidDataException>(() => db.RequireOwner(invalid, null));
            }
            db.RequireOwner(fb, null);
            db.RequireOwner(null, db.InstanceOf);
            Reject<InvalidDataException>(() => db.RequireOwner(null, null));
            Reject<InvalidDataException>(() => db.RequireOwner(null, "Other"));
            Reject<InvalidDataException>(() => db.RequireOwner(fb, db.InstanceOf));
            Reject<InvalidDataException>(() => RetireEdge.Location(db, different, Relation.TypeInstance, true, true, "root"));
            Reject<InvalidDataException>(() => RetireEdge.Location(wrongCase, db, Relation.InstanceType, true, true, "root"));
            Reject<InvalidDataException>(() => RetireEdge.Location(db, fb, (Relation)999, true, true, "unknown"));
            var member = RetireEdge.Location(db, different, Relation.InstanceType, false, true, "nested");
            Check(member.From == db.Name && member.To == different.Name, "member type can differ from the DB owner");

            const string declaration = "Scope=Root Access=Declaration";
            var dbSide = RetireEdge.Location(db, fb, Relation.TypeInstance, true, true, declaration);
            var fbSide = RetireEdge.Location(fb, db, Relation.InstanceType, true, true, declaration);
            var ordinary = RetireEdge.Location(fb, db, Relation.TypeInstance, true, true, declaration);
            Check(!ordinary.Reoriented && dbSide.Reoriented && fbSide.Reoriented &&
                new[] { dbSide, fbSide, ordinary }.All(e => e.From == db.Name && e.To == fb.Name),
                "instance ownership is independent of query side");
            model.Locations = name => !model.Blocks.Contains(db) ? Array.Empty<RetireEdge>() :
                name == db.Name ? new[] { dbSide } : name == fb.Name ? new[] { fbSide } : Array.Empty<RetireEdge>();
            log.Clear();
            var run = start();
            run.Inspect(model, false);
            run.Inspect(model, true);
            run.Delete(model, () => { });
            Check(model.Deleted.SequenceEqual(new[] { "Cycle", "State", "Control" }) &&
                log.Any(s => s.Contains("Rule=InstanceDeclaration") && s.Contains("Raw=Control→State")),
                "both declaration views, ownership scan and immediate checks agree");

            const string details = "Scope=Member Depth=2 Source=State/Options/Flag Location=Contact";
            foreach (var reverse in new[] {
                RetireEdge.Location(db, fb, Relation.TypeInstance, false, true, details),
                RetireEdge.Location(fb, db, Relation.InstanceType, false, true, details),
                RetireEdge.Location(db, fb, Relation.UsedBy, true, true, "ReferenceType=UsedBy"),
                RetireEdge.Location(fb, db, Relation.Uses, true, true, "ReferenceType=Uses"),
                RetireEdge.Location(db, fb, Relation.TypeInstance, true, false, "Access=Read"),
                RetireEdge.Location(fb, db, Relation.Uses, false, false, "Access=Write") })
            {
                Check(!reverse.Reoriented && reverse.From == fb.Name && reverse.To == db.Name,
                    "uncertain or real reverse edge is never normalized");
                foreach (bool reverseFirst in new[] { true, false })
                {
                    var store = new SimulatedBlocks();
                    store.Locations = name => name != fb.Name ? Array.Empty<RetireEdge>() :
                        reverseFirst ? new[] { reverse, fbSide } : new[] { fbSide, reverse };
                    log.Clear();
                    Reject<InvalidDataException>(() => start().Inspect(store, false));
                    Check(store.Deleted.Count == 0 && log.Last().Contains(reverse.Evidence) &&
                        log.Last().Contains("Opposite=State→Control"), "diagnose both directions regardless of location order");
                }
            }

            // Only the FB side reports a new read, after the previous delete.
            var ownerRead = new RetireEdge(fb.Name, db.Name, "ReferenceType=Uses Access=Read");
            var changed = new SimulatedBlocks();
            changed.Locations = name => name == fb.Name && changed.Deleted.Count != 0 ?
                new[] { ownerRead } : Array.Empty<RetireEdge>();
            var pending = start();
            pending.Inspect(changed, false);
            pending.Inspect(changed, true);
            Reject<InvalidDataException>(() => pending.Delete(changed, () => { }));
            Check(changed.Deleted.SequenceEqual(new[] { "Cycle" }), "recheck owner immediately before deleting DB");

            var request = new Request(new[] { "trial", "--plc", "Lab", "--review-retire", "pick.tsv" });
            var pick = RetirePlan.Parse(request, Encoding.UTF8.GetBytes(RetirePlan.Selection +
                "\nLab\tOB\t30\tCycle\nLab\tInstanceDB\t10\tState"), Array.Empty<string>());
            var retained = new SimulatedBlocks();
            retained.Locations = name => name == fb.Name ? new[] { ownerRead } : Array.Empty<RetireEdge>();
            var review = new RetireRun(pick, request, copy, "Lab", log.Add);
            Reject<InvalidDataException>(() => review.Inspect(retained, false));
            Check(log.Last().Contains("清单外引用") && log.Last().Contains(ownerRead.Evidence),
                "a retained FB can report a one-sided access to the retiring DB");
            retained.Locations = name => name == fb.Name ? new[] { fbSide } : Array.Empty<RetireEdge>();
            log.Clear();
            review = new RetireRun(pick, request, copy, "Lab", log.Add);
            review.Inspect(retained, false);
            Check(log.Any(s => s.Contains(fbSide.Evidence)) && retained.Deleted.Count == 0,
                "a declaration reported only by the retained owner is audited");
        }
    }
}
