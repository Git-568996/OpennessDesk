using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        // Parser and permission checks only. No TIA objects, transactions or saved settings.
        private static void CheckImportPlan(string directory)
        {
            var root = Paths.NewFolder(directory, "import-plan");
            void Write(string name, string text) => File.WriteAllText(Path.Combine(root.FullName, name), text);
            void Xml(string file, string kind, string name) => Write(file,
                $"<Document><SW.{kind}><AttributeList><Name>{name}</Name></AttributeList></SW.{kind}></Document>");
            Write("Pair.udt", "TYPE \"Pair\"\nSTRUCT\nA : Bool;\nEND_STRUCT;\nEND_TYPE");
            Write("Envelope.udt", "TYPE \"Envelope\"\nSTRUCT\nData : \"Pair\";\nEND_STRUCT;\nEND_TYPE");
            Write("Read.scl", "FUNCTION \"ReadPair\" : Void\nVAR_INPUT\nData : \"Envelope\";\nEND_VAR\nBEGIN\nEND_FUNCTION");
            Xml("Point.xml", "Types.PlcStruct", "Point");
            Xml("Other.xml", "Blocks.FC", "Other");
            Xml("Tags.xml", "Tags.PlcTagTable", "Symbols");
            Xml("DuplicateType.xml", "Types.PlcStruct", "pair");
            Xml("DuplicateBlock.xml", "Blocks.FC", "READPAIR");

            const string flag = "--compile-types", pair = "udt:Pair.udt:Group/Types", nested = "udt:Envelope.udt";
            const string type = "type:Point.xml", scl = "scl:Read.scl", block = "block:Other.xml", tags = "tags:Tags.xml";
            var specs = new[] { pair, type, nested, tags, scl, block };
            var trial = new Request(new[] { "trial", flag }.Concat(specs).ToArray());
            var apply = new Request(new[] { "apply", "--plc", "Lab", flag }.Concat(specs).ToArray());
            var normal = new Request(new[] { "apply" }.Concat(specs).ToArray());
            Check(trial.PlcName == null && apply.PlcName == "Lab" && !normal.CompileTypes &&
                new Request(new[] { "trial" }).Sources.Length == 0, "optional PLC and ordinary trial still work");
            foreach (var request in new[] { trial, apply })
            {
                Check(request.CompileTypes && request.Sources.SequenceEqual(specs) && !request.Field && !request.Download,
                    "offline request strips options and preserves input order");
                foreach (var rest in new[] { new[] { flag }, new[] { flag, flag, pair, scl }, new[] { pair, flag, scl },
                    new[] { flag, "--plc", "Lab", pair, scl }, new[] { "--plc", "Lab", flag, pair, scl, flag } })
                    Reject<ArgumentException>(() => new Request(new[] { request.Command }.Concat(rest).ToArray()));
            }
            foreach (var command in new[] { "status", "compile", "archive", "export", "probe", "search", "adapters",
                "download-software", "download-changes", "download-all", "trial-download" })
                Reject<ArgumentException>(() => new Request(new[] { command, "--plc", "Lab", flag }));

            var p = new Policy { Project = Path.Combine(root.FullName, "Example.ap21"), SourceRoot = root.FullName };
            p.SetPlcs(new[] { new PlcInfo("Lab", "Example CPU") }, "Lab");
            var grants = new[] { "program", "deploy" };
            Check(trial.Required.Select(op => op.Key).SequenceEqual(new[] { "trial", "copy-edit", "archive" }) &&
                apply.RequiredFor(p).Select(op => op.Key).SequenceEqual(grants) && normal.Required.SequenceEqual(apply.Required),
                "writeback requires original and copy software changes");
            foreach (string key in grants) p.Modes[key] = Mode.Allow;
            Check(!trial.NeedsConfirmation(p, 0) && !normal.NeedsConfirmation(p, 0) &&
                !apply.NeedsConfirmation(p, 0) && !apply.NeedsConfirmation(p, 1),
                "direct grants cover staged and ordinary writeback");
            foreach (string key in grants)
            {
                p.Modes[key] = Mode.Deny;
                Reject<UnauthorizedAccessException>(() => apply.NeedsConfirmation(p, 0));
                if (trial.RequiredFor(p).Any(o => o.Key == key)) Reject<UnauthorizedAccessException>(() => trial.NeedsConfirmation(p, 0));
                p.Modes[key] = Mode.Ask;
                Check(apply.NeedsConfirmation(p, 0) && normal.NeedsConfirmation(p, 0), "writeback asks for " + key);
                Check(trial.NeedsConfirmation(p, 0) == trial.RequiredFor(p).Any(o => o.Key == key), "trial permission " + key);
                p.Modes[key] = Mode.Allow;
            }

            const string ua = "ua:Server.xml:Line";
            Reject<ArgumentException>(() => ImportSyntax.WritePermission("unknown"));
            Reject<ArgumentException>(() => new Request(new[] { "apply", scl, "unknown:Input.xml" }));
            var uaOnly = new Request(new[] { "apply", ua });
            Check(uaOnly.Required.Select(a => a.Key).SequenceEqual(new[] { "configure", "copy-edit", "trial", "compile", "archive", "save" }) &&
                new Request(new[] { "trial", ua }).Required.SequenceEqual(trial.Required),
                "OPC UA modifies original configuration only on writeback");
            foreach (var spec in specs)
            {
                var code = new Request(new[] { "apply", spec });
                var mixed = new Request(new[] { "apply", ua, spec });
                var reversed = new Request(new[] { "apply", spec, ua });
                Check(code.Required.SequenceEqual(normal.Required) && mixed.Required.SequenceEqual(reversed.Required) &&
                    mixed.Required.Select(a => a.Key).SequenceEqual(new[] { "code-edit", "configure", "copy-edit",
                        "trial", "compile", "archive", "save" }), "classify all inputs independent of order " + spec);
                Check(!code.NeedsConfirmation(p, 0), "allow code with configure denied " + spec);
                Reject<UnauthorizedAccessException>(() => mixed.NeedsConfirmation(p, 0));
                Reject<UnauthorizedAccessException>(() => uaOnly.NeedsConfirmation(p, 0));
                p.Modes["hardware"] = Mode.Ask;
                Check(mixed.NeedsConfirmation(p, 0), "configuration prompts even in a mixed write " + spec);
                p.Modes["program"] = Mode.Deny;
                Check(uaOnly.NeedsConfirmation(p, 0), "OPC UA needs only configuration permission on original");
                Reject<UnauthorizedAccessException>(() => code.NeedsConfirmation(p, 0));
                Reject<UnauthorizedAccessException>(() => reversed.NeedsConfirmation(p, 0));
                p.Modes["hardware"] = Mode.Allow;
                Check(!uaOnly.NeedsConfirmation(p, 0), "direct OPC UA configuration independent of code grant");
                Reject<UnauthorizedAccessException>(() => mixed.NeedsConfirmation(p, 0));
                p.Modes["program"] = Mode.Allow;
                Check(!mixed.NeedsConfirmation(p, 0) && !reversed.NeedsConfirmation(p, 0),
                    "direct mixed grants independent of input order " + spec);
                p.Modes["hardware"] = Mode.Deny;
            }

            var batch = Imports.Load(apply.Sources, root, apply.CompileTypes);
            var ordinary = Imports.Load(specs, root);
            string summary = batch.Summary;
            Check(batch.Count == specs.Length && batch.TypeCount == 3 && summary.Contains(flag) &&
                summary.Contains("中间不保存") && summary.Contains("无法整批回滚"),
                "mixed type prefix and explicit warning about partial changes");
            Check(ordinary.Count == specs.Length && ordinary.TypeCount == 0 && !ordinary.Summary.Contains(flag) &&
                Imports.Load(new[] { scl, pair }, root).TypeCount == 0, "no implicit staging or reordering");
            int position = -1;
            foreach (var spec in specs)
            {
                int next = summary.IndexOf(spec.Split(':')[1], StringComparison.Ordinal);
                Check(next > position, "ordered summary " + spec);
                position = next;
            }
            Check(summary.Contains("Group/Types") && summary.Split(new[] { "SHA-256 " }, StringSplitOptions.None).Length ==
                specs.Length + 1, "all destinations and digests remain visible");
            Check(Imports.Load(new[] { type, block }, root, true).TypeCount == 1 &&
                Imports.Load(new[] { pair, nested, scl }, root, true).TypeCount == 2, "XML-only and nested UDT prefixes");
            foreach (var invalid in new[] { Array.Empty<string>(), new[] { pair, type }, new[] { scl, block },
                new[] { tags, pair, scl }, new[] { pair, block, type }, new[] { type, tags, pair, scl },
                new[] { "udt:../Pair.udt", scl } })
                Reject<ArgumentException>(() => Imports.Load(invalid, root, true));
            Reject<InvalidDataException>(() => Imports.Load(new[] { pair, "type:DuplicateType.xml", scl }, root, true));
            Reject<InvalidDataException>(() => Imports.Load(new[] { type, scl, "block:DuplicateBlock.xml" }, root, true));
            Write("Pair.udt", "TYPE \"NewPair\"\nEND_TYPE");
            Check(batch.Summary == summary && Imports.Load(specs, root, true).Summary != summary,
                "approved plan remains stable after a source edit");
            CheckImportTransactions(ordinary, batch);
            CheckStructureId();
        }

        private sealed class MockTransaction : IDisposable
        {
            internal Action Close;
            public void Dispose() => Close();
        }

        private static void CheckImportTransactions(Imports ordinary, Imports staged)
        {
            // Model different dependency states in a freshly restored copy and an open
            // original. This tests our sequencing, not the Siemens dependency resolver.
            var events = new List<string>();
            var log = new List<string>();
            void Run(Imports batch, bool copy, string fault = null)
            {
                events.Clear();
                log.Clear();
                bool active = false, compiled = copy, dirty = false;
                var run = new ImportRun(copy, () => dirty, log.Add);
                void Guard()
                {
                    if (fault == "revoke" && run.Stage == "BeforeBatch") throw new UnauthorizedAccessException();
                    if (fault == "expired" && run.Stage == "BeforeSave") throw new UnauthorizedAccessException();
                }
                try
                {
                    run.Mark("BeforeImport");
                    run.Import(batch, Guard, part => {
                        if (active) throw new Exception("Nested transaction");
                        active = true;
                        events.Add("open:" + part);
                        return new MockTransaction { Close = () => {
                            events.Add("dispose");
                            active = false;
                            if (fault == "dispose" || fault == "both") throw new IOException("dispose");
                        }};
                    }, (start, end) => {
                        if (!active) throw new Exception("No transaction");
                        for (int i = start; i < end; i++)
                        {
                            dirty = true;
                            events.Add("item:" + i);
                            run.Item(i + 1, batch.Count, i == 4 ? "scl" : "test", "Mock");
                            if (i == 4 && (!compiled || fault == "late")) throw new InvalidDataException("generation");
                        }
                    }, tx => fault != "cannot commit", tx => {
                        if (fault == "commit") throw new InvalidOperationException();
                        events.Add("request");
                    }, () => {
                        if (active) throw new Exception("Compiled inside transaction");
                        events.Add("types");
                        if (fault == "type warning") throw new InvalidOperationException();
                        compiled = true;
                    });
                    run.Finish(Guard, () => {
                        if (active) throw new Exception("Compiled inside transaction");
                        events.Add("compile");
                        if (fault == "warning") throw new InvalidOperationException();
                        return fault == "mismatch" ? "other" : "expected";
                    }, copy ? null : "expected", () => {
                        events.Add("save");
                        if (fault == "save") throw new IOException();
                        dirty = false;
                    }, () => {
                        if (fault == "verify") throw new IOException();
                        events.Add("verify");
                    });
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException ||
                    ex is UnauthorizedAccessException || ex is InvalidOperationException)
                {
                    run.Failed(ex, () => "example");
                }
                Check(!active, "transaction disposed " + fault);
            }

            Run(ordinary, true);
            Check(events.Count(e => e == "open:Batch") == 1 && !events.Contains("types") &&
                events.Last() == "verify" && log.Last().Contains("scope=Copy"), "ordinary trial uses one transaction");
            Run(ordinary, false);
            Check(events.Last() == "dispose" && !events.Contains("request") &&
                log.Last().Contains("Transaction=ReleasedWithoutCommit") && log.Last().Contains("Item=5/6 Kind=scl Name=Mock") &&
                log.Last().Contains("Modified=True") && log.Last().Contains("CommittedParts=0") &&
                log.Last().Contains("Save=NotCalled"), "failed generation can leave a dirty flag even without commit");
            Run(ordinary, false, "both");
            Check(log.Last().Contains("Transaction=DisposeFailed") && log.Last().Contains("Failure=InvalidDataException"),
                "cleanup failure preserves original generation failure");
            const string expectedOrder = "open:Types item:0 item:1 item:2 request dispose types " +
                "open:Batch item:3 item:4 item:5 request dispose compile save verify";
            foreach (bool copy in new[] { true, false })
            {
                Run(staged, copy);
                Check(string.Join(" ", events) == expectedOrder && log.Last().Contains("Save=Verified") &&
                    log.Last().Contains("Modified=False"), "same indexed plan and single final save " + copy);
            }
            foreach (string fault in new[] { "cannot commit", "commit", "dispose", "type warning", "revoke", "late", "warning", "mismatch", "expired" })
            {
                Run(staged, false, fault);
                Check(!events.Contains("save") && log.Last().Contains("Failure=") && log.Last().Contains("Save=NotCalled"),
                    "no save after " + fault);
                if (fault == "commit" || fault == "dispose") Check(!events.Contains("types"), "no compilation after " + fault);
                if (fault == "cannot commit") Check(!events.Contains("request") &&
                    log.Last().Contains("ReleasedWithoutCommit"), "uncommittable transaction not submitted");
                if (fault == "type warning" || fault == "revoke" || fault == "late")
                    Check(log.Last().Contains("CommittedParts=1") && !events.Contains("compile") &&
                        (fault == "late" || !events.Contains("open:Batch")), "partial commit visible after " + fault);
            }
            Run(staged, false, "save");
            Check(log.Last().Contains("Save=Called") && events.Count(e => e == "save") == 1, "failed save never retried");
            Run(staged, false, "verify");
            Check(log.Last().Contains("Save=Returned") && events.Last() == "save", "verification failed after save returned");
            var unavailable = new ImportRun(false, () => { throw new IOException(); }, log.Add);
            unavailable.Failed(new UnauthorizedAccessException(), () => { throw new IOException(); });
            Check(log.Last().Contains("Modified=Unknown") && log.Last().Contains("StructureSHA256=Unknown") &&
                log.Last().Contains("Failure=UnauthorizedAccessException"), "review error preserves cause");
            var noAudit = new ImportRun(false, () => true, line => { throw new IOException(); });
            bool saved = false;
            Reject<IOException>(() => noAudit.Finish(() => { }, () => "same", "same",
                () => saved = true, () => { }));
            Check(!saved && noAudit.Stage == "BeforeSave", "lost audit prevents saving");
            var final = new ImportRun(false, () => false, log.Add);
            final.Finish(() => { }, () => "same", "same", () => { }, () => { });
            final.Stage = "FinalArchive";
            final.Failed(new IOException());
            Check(log.Last().Contains("stage=FinalArchive") && log.Last().Contains("Save=Verified"),
                "final archive failure does not imply that saving failed");
        }

        private static void CheckStructureId()
        {
            var rows = new[] { ("UDT", 0, "Pair", true), ("FC", 2, "ReadPair", true) };
            var id = ImportRun.StructureId(rows);
            Check(id.Length == 64 && id == ImportRun.StructureId(rows.Reverse()), "order independent metadata digest");
            foreach (var different in new[] { ("FB", 2, "ReadPair", true), ("FC", 1, "ReadPair", true),
                ("FC", 2, "readPair", true), ("FC", 2, "ReadPair", false) })
                Check(id != ImportRun.StructureId(new[] { rows[0], different }), "identity or consistency change");
        }
    }
}
