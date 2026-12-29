using System;
using System.IO;
using System.Linq;
using System.Text;

namespace OpennessDesk
{
    // Shared by local and hosted builds. No Siemens runtime, project, or network calls.
    internal static partial class Tests
    {
        // Required records execution steps. RequiredFor is the complete grant
        // set after the request, its typed inputs and target have been resolved.
        private static void CheckGrantSet(Policy source, Request request, params string[] expected)
        {
            var p = Policy.Decode(source.Encode());
            string label = request.Command + " " + p.PlcName + " " + string.Join(",", expected);
            Check(request.RequiredFor(p).Select(a => a.Key).SequenceEqual(expected), "grant set " + label);
            foreach (var op in Policy.Actions) p.Modes[op.Key] = Mode.Deny;
            foreach (var key in expected) p.Modes[key] = Mode.Allow;
            Check(!request.NeedsConfirmation(p, 0) && !request.NeedsConfirmation(Policy.Decode(p.Encode()), 0),
                "direct grants do not prompt " + label);
            foreach (var op in Policy.Actions) p.Modes[op.Key] = Mode.Allow;
            foreach (var key in expected)
            {
                p.Modes[key] = Mode.Ask;
                Check(request.NeedsConfirmation(p, 0), "prompt for " + label + " " + key);
                p.Modes[key] = Mode.Deny;
                Reject<UnauthorizedAccessException>(() => request.NeedsConfirmation(p, 0));
                p.Modes[key] = Mode.Allow;
            }
        }

        private static void CheckBindings(string directory)
        {
            const string model = "OrderNumber:6ES7 214-1AH50-0XB0/V4.1";
            const string ip = "192.0.2.1";
            SimEndpoint Instance(string name = "Lab", string state = "Run", string address = ip,
                string port = "X1", string article = "6ES7214-1AH50-0XB0 \0", int id = 7) =>
                new SimEndpoint(name, "CPU1214C_DCDCDC", article, state, port, address, id);
            var local = new PlcInfo("Main", model);
            var endpoint = Instance();
            endpoint.Assign(local);
            var real = new PlcInfo("Line", model) { Adapter = "Ethernet", IP = ip, Mac = "02:00:00:00:00:01" };
            var tcp = new PlcInfo("Test", model) {
                Kind = BindingKind.TcpIp, Adapter = NetworkCard.VirtualEthernet, IP = "192.0.2.2", Mac = "02:00:00:00:00:02"
            };
            var p = new Policy { Project = Path.Combine(directory, "Example.ap21") };
            p.SetPlcs(new[] { local, real, tcp }, local.Name);
            p.Validate();
            var grants = new[] { "hardware", "program", "deploy", "sim-hardware", "sim-program", "sim-deploy",
                "physical-hardware", "physical-program", "physical-deploy" };
            Check(Policy.Actions.Select(a => a.Key).SequenceEqual(grants) && p.Modes.Values.All(m => m == Mode.Deny),
                "three grant domains per scope, denied by default");
            foreach (string key in grants.Concat(new[] { "copy-edit", "code-edit", "configure" }))
            {
                Reject<ArgumentException>(() => new Request(new[] { key }));
                Reject<ArgumentException>(() => new Request(new[] { key, "--plc", "Main", "scl:New.scl" }));
            }
            CheckTrialRequest(Policy.Decode(p.Encode()));
            CheckRetireRequest(Policy.Decode(p.Encode()));
            CheckCleanupRequest(Policy.Decode(p.Encode()));
            CheckPwmRequests(Policy.Decode(p.Encode()));
            CheckSourceRoot(directory, Policy.Decode(p.Encode()));
            CheckPortalStatus();
            CheckTrialFiles(directory);
            CheckSubmission(Policy.Decode(p.Encode()), endpoint);
            var probe = new Request(new[] { "probe" });
            var search = new Request(new[] { "search" });
            foreach (var row in p.Plcs)
            {
                var selected = p.ForPlc(row.Name);
                var grant = row.Kind == BindingKind.Physical ? "physical-deploy" : "sim-deploy";
                var prefix = row.Kind == BindingKind.Physical ? "physical-" : "sim-";
                var staged = new Request(new[] { "trial", "--plc", row.Name, "--bound", "scl:Code.scl", "ua:Map.xml:Server" });
                Check(staged.BoundTrial && !staged.Field && !staged.Download && !staged.VerifyTarget,
                    "bound copy never contacts a target");
                CheckGrantSet(selected, staged, prefix + "hardware", prefix + "program", grant);
                var isolated = new Request(new[] { "trial", "--plc", row.Name, "scl:Code.scl", "ua:Map.xml:Server" });
                CheckGrantSet(selected, isolated, "hardware", "program", "deploy");
                Check(row.HasTarget, "complete target " + row.Kind);
                Reject<UnauthorizedAccessException>(() => probe.NeedsConfirmation(selected, 0));
                CheckGrantSet(selected, probe, grant);
                foreach (var command in new[] { "download-changes", "download-software", "download-all" })
                    CheckGrantSet(selected, new Request(new[] { command, "--stop", "--start" }), grant);
                if (row.Kind != BindingKind.Softbus)
                {
                    var cardOnly = Policy.Decode(selected.Encode());
                    cardOnly.IP = cardOnly.Mac = "";
                    Check(!cardOnly.HasTarget, "card without target " + row.Kind);
                    CheckGrantSet(cardOnly, search, grant);
                    Reject<UnauthorizedAccessException>(() => staged.NeedsConfirmation(cardOnly, 0));
                    cardOnly.Modes[grant] = Mode.Allow;
                    Reject<UnauthorizedAccessException>(() => probe.NeedsConfirmation(cardOnly, 0));
                    Reject<UnauthorizedAccessException>(() => new Request(new[] { "download-all" }).NeedsConfirmation(cardOnly, 0));
                    var replacement = row.Kind == BindingKind.Physical ? NetworkCard.VirtualEthernet : "Ethernet";
                    var temporary = new Request(new[] { "search" }, new NetworkCard(replacement, 1));
                    CheckGrantSet(cardOnly, temporary, row.Kind == BindingKind.Physical ? "sim-deploy" : "physical-deploy");
                    Reject<UnauthorizedAccessException>(() => temporary.NeedsConfirmation(cardOnly, 0));
                }
                var runtime = new Request(new[] { "sim-status", "--plc", row.Name });
                if (row.Kind == BindingKind.Softbus)
                    CheckGrantSet(selected, runtime, "sim-deploy");
                else
                {
                    var otherwiseAllowed = Policy.Decode(selected.Encode());
                    otherwiseAllowed.Modes[grant] = Mode.Allow;
                    Reject<UnauthorizedAccessException>(() => runtime.NeedsConfirmation(otherwiseAllowed, 0));
                }
            }
            CheckGrantSet(p, new Request(new[] { "adapters" }));
            Reject<ArgumentException>(() => new Request(new[] { "sim-status" }));
            CheckGrantSet(p, new Request(new[] { "sim-write", "--plc", "Main", "Value", "Int", "1" }), "sim-deploy");
            Reject<InvalidDataException>(() => search.SearchCard(p));
            Reject<InvalidDataException>(() => new Request(new[] { "search" },
                new NetworkCard("PLCSIM", 1)).SearchCard(p.ForPlc("Line")));
            Check(search.SearchCard(p.ForPlc("Test")).Supports(BindingKind.TcpIp), "virtual network search");
            Check(!new NetworkCard(NetworkCard.VirtualEthernet, 1).Supports(BindingKind.Physical) &&
                !new NetworkCard("PLCSIM", 1).Supports(BindingKind.Physical) &&
                !new NetworkCard("Ethernet", 1).Supports(BindingKind.TcpIp) &&
                !new NetworkCard("Ethernet", 1).Supports(BindingKind.Softbus), "separate adapter lists");

            var copy = Policy.Decode(p.Encode());
            Check(Panel.SamePlcs(copy.Plcs, p.Plcs) && copy.Kind == BindingKind.Softbus &&
                copy.Target.Contains("Lab") && copy.Target.Contains("X1") &&
                copy.Mac == "" && copy.Adapter == "", "three bindings persist");
            void Invalid(Action<PlcInfo[]> change)
            {
                var draft = Policy.Decode(p.Encode());
                change(draft.Plcs);
                Reject<InvalidDataException>(draft.Validate);
            }
            Invalid(rows => rows[0].Mac = real.Mac);
            Invalid(rows => rows[0].Adapter = "PLCSIM");
            Invalid(rows => rows[0].SimInterface = "X1 X2");
            Invalid(rows => rows[0].IP = "0.0.0.0");
            Invalid(rows => rows[0].InstanceName = "");
            Invalid(rows => rows[1].Kind = BindingKind.TcpIp);
            Invalid(rows => rows[2].Kind = BindingKind.Physical);
            Invalid(rows => rows[2].InstanceName = "Lab");
            Invalid(rows => Instance("lab", address: "192.0.2.3").Assign(rows[2]));
            Invalid(rows => Instance("Other").Assign(rows[2]));
            Invalid(rows => rows[0].Kind = (BindingKind)9);
            var valid = new[] { Instance(state: "Stop"), Instance(port: "X2", address: "192.0.2.4"),
                Instance("Other", address: "192.0.2.3", id: 9) };
            Check(Softbus.Verify(p, valid, 7) == valid[0], "choose matching STOP interface among instances");
            Check(Softbus.Verify(p, new[] { endpoint }) == endpoint, "run state");
            Reject<InvalidOperationException>(() => Softbus.Verify(p, valid, 8));
            Reject<InvalidOperationException>(() => Softbus.Verify(p, Array.Empty<SimEndpoint>()));
            foreach (var changed in new[] { Instance("Other"), Instance(port: "X2"), Instance(address: "192.0.2.3"),
                Instance(article: "6ES7 214-1AG40-0XB0"), Instance(state: "Off"), Instance(state: "Booting") })
                Reject<InvalidOperationException>(() => Softbus.Verify(p, new[] { changed }));
            foreach (var conflict in new[] { Instance("Lab2", id: 2), Instance("LAB", address: "192.0.2.9", id: 3),
                Instance(port: "X2"), Instance(address: "192.0.2.9") })
                Reject<InvalidOperationException>(() => Softbus.Verify(p, new[] { endpoint, conflict }));
            var download = new Request(new[] { "download-changes" });
            Reject<UnauthorizedAccessException>(() => download.NeedsConfirmation(p, 0));
            p.Modes["sim-deploy"] = Mode.Allow;
            p.Until = 2;
            Check(!download.NeedsConfirmation(p, 1) && !download.NeedsConfirmation(p.ForPlc("Test"), 1),
                "Softbus and TCP/IP simulation use simulation download authorization");
            Reject<UnauthorizedAccessException>(() => download.NeedsConfirmation(p.ForPlc("Line"), 1));
            Reject<UnauthorizedAccessException>(() => download.NeedsConfirmation(p, 2));
            var secret = Guid.NewGuid().ToString("N");
            p.PasswordBlob = PlcPassword.Seal(p, secret);
            var data = p.Encode();
            Check(!Encoding.UTF8.GetString(data).Contains(secret) &&
                Policy.Decode(data).PasswordBlob == p.PasswordBlob, "Softbus password sealed");
            foreach (var change in new Action<PlcInfo>[] { x => x.InstanceName = "Other", x => x.SimInterface = "X2",
                x => x.Kind = BindingKind.Physical, x => x.IP = "192.0.2.9" })
            {
                var draft = Policy.Decode(data);
                change(draft.Plcs[0]);
                Check(!Panel.SamePlcs(p.Plcs, draft.Plcs) && !PlcPassword.SameTarget(p, draft),
                    "target change prompts review and clears password");
            }

            var v4 = new Policy { Project = p.Project };
            v4.SetPlcs(new[] { real, tcp }, tcp.Name);
            v4.PasswordBlob = "old";
            var legacy = LegacyBinding(v4, 4, Policy.BeforeRetire.Where(a => a.Key != "trial-download").ToArray());
            var migrated = Policy.Decode(Encoding.UTF8.GetBytes(legacy));
            Check(migrated.Kind == BindingKind.TcpIp && migrated.ForPlc("Line").Kind == BindingKind.Physical &&
                migrated.PasswordBlob == "" && migrated.Modes.Values.All(m => m == Mode.Deny) &&
                migrated.FieldReview && migrated.Until == 0, "safe v4 migration");
            foreach (var version in new[] { 6, 8, 9, 10, 11 })
            {
                var layout = version == 6 ? Policy.BeforeRetire : version == 8 ? Policy.V8Actions :
                    version == 9 ? Policy.V9Actions : version == 10 ? Policy.V10Actions : Policy.V11Actions;
                var previous = LegacyBinding(p, version, layout);
                var upgraded = Policy.Decode(Encoding.UTF8.GetBytes(previous));
                Check(upgraded.FieldReview && upgraded.Until == 0 && upgraded.Target == p.Target &&
                    upgraded.Modes.Count == grants.Length && grants.All(k => upgraded.Modes[k] == Mode.Deny),
                    "legacy command grants cannot populate broader scopes v" + version);
                Reject<UnauthorizedAccessException>(() => download.NeedsConfirmation(upgraded, 0));
                Reject<InvalidDataException>(() => Policy.Decode(Encoding.UTF8.GetBytes(
                    previous.Replace("\nstatus=Allow", "\nprogram=Allow"))));
                if (version == 10)
                    Reject<InvalidDataException>(() => Policy.Decode(Encoding.UTF8.GetBytes(
                        previous.Replace("\nconfigure=Ask", "\nconfigure=Allow"))));
            }
        }

        // Exercise an old grant list even when the new list has a different length and order.
        private static string LegacyBinding(Policy p, int version, Operation[] layout)
        {
            var lines = Encoding.UTF8.GetString(p.Encode()).Split('\n');
            lines[0] = "OpennessDesk/" + version;
            var grants = layout.Select(a => a.Key + "=" +
                (a.Key == "cleanup" || a.Key == "pwm-apply" || version == 10 && a.Key == "configure" ? Mode.Ask : Mode.Allow));
            var plcs = lines.Skip(5 + Policy.Actions.Length).Where((_, i) => version != 4 || i % 10 < 7);
            return string.Join("\n", lines.Take(5).Concat(grants).Concat(plcs));
        }

        private static void CheckSourceRoot(string directory, Policy p)
        {
            var fixture = Paths.NewFolder(directory, "source-check");
            var sources = Paths.NewFolder(fixture.FullName, "allowed");
            string missing = Path.Combine(fixture.FullName, "missing");
            string outside = Path.Combine(fixture.FullName, "Example.scl");
            File.WriteAllText(outside, "Offline placeholder");
            p.Project = Path.Combine(fixture.FullName, "Example.ap21");
            p.Modes["program"] = p.Modes["deploy"] = Mode.Allow;
            var empty = new Request(new[] { "trial" });
            Check(Policy.SourceStatus(p.SourceRoot, out bool available).Contains("未配置") && !available &&
                empty.Sources.Length == 0 && !empty.NeedsConfirmation(p, 0), "trial without inputs needs no source root");
            foreach (string command in new[] { "trial", "apply" })
            {
                var request = new Request(new[] { command, "scl:Example.scl" });
                Check(!request.NeedsConfirmation(p, 0) && request.Sources.Length == 1,
                    "input readiness is independent from permission " + command);
                Reject<InvalidDataException>(() => p.Sources());
            }
            Check(p.SourceRoot == "" && Policy.Decode(p.Encode()).SourceRoot == "",
                "do not infer a source root from the project or inputs");

            foreach (string path in new[] { "relative", Path.GetPathRoot(directory), missing, outside })
            {
                p.SourceRoot = path;
                Check(Policy.SourceStatus(path, out available).Contains("不可用") && !available,
                    "invalid or unavailable source root");
                if (path == missing || path == outside)
                {
                    Reject<IOException>(() => p.Sources());
                    Check(Policy.Decode(p.Encode()).SourceRoot == path, "retain inaccessible root when resaving");
                }
                else Reject<InvalidDataException>(() => p.Sources());
            }
            Check(!Directory.Exists(missing) && !File.Exists(missing) && File.Exists(outside),
                "preflight does not create or replace paths");

            p.SourceRoot = sources.FullName;
            var saved = Policy.Decode(p.Encode());
            Check(Policy.SourceStatus(saved.SourceRoot, out available).Contains("inspect") && available &&
                saved.Sources().FullName == sources.FullName && saved.ForPlc("Line").SourceRoot == sources.FullName,
                "configured source root is shared across PLCs");
            var rows = saved.Plcs.Select(x => x.Copy()).ToArray();
            rows[1].Adapter = "Replacement";
            saved.SetPlcs(rows, "Line");
            var rebound = Policy.Decode(saved.Encode());
            Check(rebound.PlcName == "Line" && rebound.Adapter == "Replacement" &&
                rebound.SourceRoot == sources.FullName && rebound.ForPlc("Main").Sources().FullName == sources.FullName,
                "replacement binding and default PLC preserve the exact source root");
            rebound.Project = Path.Combine(fixture.FullName, "Other.ap21");
            Check(Policy.Decode(rebound.Encode()).SourceRoot == sources.FullName && !sources.EnumerateFileSystemInfos().Any(),
                "changing the project path keeps the chosen directory and never populates it");
            Reject<ArgumentException>(() => ImportSyntax.Parse("scl:../Example.scl"));
        }

        private static void CheckPwmRequests(Policy p)
        {
            const string status = "pwm-status", preview = "pwm-preview", verify = "pwm-verify",
                apply = "pwm-apply", path = "Lab/PWM.tsv";
            Request RequestFor(string command, params string[] tail) =>
                new Request(new[] { command, "--plc", "Main" }.Concat(tail).ToArray());
            var read = RequestFor(status);
            var diff = RequestFor(preview, path);
            var copy = RequestFor(verify, path);
            var update = RequestFor(apply, path);
            foreach (var req in new[] { read, diff, copy, update })
            {
                Check(req.Pwm && req.PwmVerify == (req == copy) && req.PwmApply == (req == update) &&
                    !req.Cleanup && !req.Field && !req.Download && !req.VerifyTarget &&
                    !req.ReviewRetire && !req.CompileTypes && req.PlcName == "Main" && req.RetirePath == null &&
                    req.Sources.Length == 0 && req.PwmPath == (req == read ? null : path), "separate PWM syntax " + req.Command);
                Reject<ArgumentException>(() => new Request(req == read ? new[] { status } : new[] { req.Command, path }));
                Reject<UnauthorizedAccessException>(() => req.NeedsConfirmation(p.ForPlc("Line"), 0));
                foreach (string extra in new[] { path, "--stop", "--start", "--retire", "--review-retire", "--compile-types",
                    "--plc", "scl:Import.scl", "tags:Tags.xml", "download-all" })
                    Reject<ArgumentException>(() => RequestFor(req.Command, req == read ? new[] { extra } : new[] { path, extra }));
            }
            foreach (string command in new[] { preview, verify, apply })
            {
                Reject<ArgumentException>(() => RequestFor(command));
                foreach (string invalid in new[] { "", "--stop", "--flag.tsv", "input.scl", "../bad.tsv", @"C:\Bad.tsv",
                    @"\\share\Bad.tsv", "scl:Input.tsv", "input.tsv:stream", "dir/NUL.tsv" })
                    Reject<ArgumentException>(() => RequestFor(command, invalid));
            }
            Reject<ArgumentException>(() => RequestFor("pwm", path));
            Check(!RequestFor("status").Pwm && !RequestFor("apply", "scl:Input.scl").Pwm &&
                read.Required.Select(a => a.Key).SequenceEqual(new[] { "status", "export" }) &&
                diff.Required.SequenceEqual(read.Required) &&
                copy.Required.Select(a => a.Key).SequenceEqual(new[] { "status", "export", "archive", "trial" }) &&
                update.Required.Select(a => a.Key).SequenceEqual(new[] { "configure", "status", "export", "archive", "trial", "compile" }),
                "PWM query, copy verification and writes have distinct requirements");
            CheckGrantSet(p, read);
            CheckGrantSet(p, diff);
            CheckGrantSet(p, copy, "deploy");
            CheckGrantSet(p, update, "hardware", "deploy");
            p.Modes["deploy"] = p.Modes["program"] = Mode.Allow;
            Check(!copy.NeedsConfirmation(p, 0) && !p.Modes.ContainsKey(apply),
                "PWM verification compiles the copy without a hardware change grant");
            Reject<UnauthorizedAccessException>(() => update.NeedsConfirmation(p, 0));
            p.Modes["hardware"] = Mode.Allow;
            Check(!update.NeedsConfirmation(p, 0), "configuration and compilation cover the hardware preflight");
            p.RequireReview();
            Check(p.Modes.Values.All(m => m == Mode.Deny), "review revokes all scopes");
            p.Modes["hardware"] = p.Modes["deploy"] = Mode.Ask;
            Reject<UnauthorizedAccessException>(() => update.NeedsConfirmation(p, 0));
        }

        private static void CheckCleanupRequest(Policy p)
        {
            const string command = "cleanup", file = "Review/Approved.tsv";
            var args = new[] { command, "--plc", "Main", "--retire", file };
            var request = new Request(args);
            Check(request.Cleanup && !request.Field && !request.Download && !request.VerifyTarget &&
                !request.CompileTypes && !request.ReviewRetire && request.PlcName == "Main" &&
                request.RetirePath == file && request.Sources.Length == 0 &&
                request.Required.Select(a => a.Key).SequenceEqual(new[] { "code-edit", "copy-edit", "trial", "archive", "compile", "save" }),
                "original cleanup requires program and copy edits without a dedicated command grant");
            foreach (var invalid in new[] {
                new[] { command }, new[] { command, "--retire", file }, new[] { command, "--plc", "Main" },
                new[] { command, "--plc", "Main", "--review-retire", file },
                new[] { command, "--plc", "Main", "--retire" },
                new[] { command, "--plc", "Main", "--retire", "../Other.tsv" },
                new[] { command, "--plc", "Main", "--retire", "Input.scl" },
                new[] { command, "--retire", file, "--plc", "Main" },
                new[] { command, "--plc", "Main", "--compile-types", "--retire", file },
                new[] { command, "--plc", "Main", "--retire", file, "--retire", file }
            }) Reject<ArgumentException>(() => new Request(invalid));
            foreach (var extra in new[] { "--stop", "--start", "--compile-types", "--plc", "--download",
                "--review-retire", "--unknown", "scl:Import.scl", "tags:Input.xml", "trial-download", "" })
                Reject<ArgumentException>(() => new Request(args.Concat(new[] { extra }).ToArray()));
            Reject<ArgumentException>(() => new Request(args, new NetworkCard("Test", 1)));
            var ordinary = new Request(new[] { "apply", "--plc", "Main", "scl:Import.scl" });
            CheckGrantSet(p, request, "program", "deploy");
            CheckGrantSet(p, ordinary, "program", "deploy");
            Check(!p.Modes.ContainsKey(command), "no separate original cleanup grant");
            p.Modes["program"] = p.Modes["deploy"] = Mode.Allow;
            Check(!ordinary.NeedsConfirmation(p, 0) && !request.NeedsConfirmation(p, 0),
                "direct grants cover both import and reviewed cleanup without a second prompt");
            Reject<UnauthorizedAccessException>(() => request.NeedsConfirmation(p.ForPlc("Line"), 0));
            p.Modes["program"] = Mode.Ask;
            Check(ordinary.NeedsConfirmation(p, 0) && request.NeedsConfirmation(p, 0),
                "the same program grant governs both imports and cleanup");
            p.RequireReview();
            Check(p.Modes.Values.All(m => m == Mode.Deny), "review clears all grants");
            p.Modes["program"] = p.Modes["deploy"] = Mode.Ask;
            Reject<UnauthorizedAccessException>(() => request.NeedsConfirmation(p, 0));
        }

        private static void CheckRetireRequest(Policy p)
        {
            const string trial = "trial", download = "trial-download", retire = "--retire", review = "--review-retire";
            const string plan = "Audit/Approved.tsv", block = "scl:New.scl", type = "udt:Pair.udt", types = "--compile-types";
            Request ParseFor(string command, params string[] tail) =>
                new Request(new[] { command, "--plc", "Main" }.Concat(tail).ToArray());
            var only = ParseFor(trial, retire, plan);
            var staged = ParseFor(trial, types, retire, plan, type, block);
            var audit = ParseFor(trial, types, review, plan, type, block);
            var reviewOnly = ParseFor(trial, review, plan);
            var sim = ParseFor(download, "--stop", "--start", retire, plan, block);
            Check(only.RetirePath == plan && !only.ReviewRetire && only.Sources.Length == 0 &&
                !only.Download && !only.Field && only.Required.Select(a => a.Key).SequenceEqual(new[] { trial, "copy-edit", "archive" }),
                "retirement-only trial cannot request original compilation or writeback");
            Check(staged.CompileTypes && staged.Sources.SequenceEqual(new[] { type, block }) && staged.RetirePath == plan &&
                staged.Required.SequenceEqual(only.Required) && !staged.ReviewRetire, "trial can retire alongside staged input");
            Check(audit.CompileTypes && audit.ReviewRetire && audit.RetirePath == plan &&
                audit.Sources.SequenceEqual(staged.Sources) && audit.Required.SequenceEqual(staged.Required) &&
                reviewOnly.Required.Select(a => a.Key).SequenceEqual(new[] { trial, "archive" }),
                "review schedules copy edits only when importing inputs");
            Check(sim.TrialDownload && !sim.ReviewRetire && sim.Field && sim.VerifyTarget && !sim.CompileTypes &&
                sim.RetirePath == plan && sim.Sources.Single() == block && sim.Required[0].Key == download &&
                sim.Required.Select(a => a.Key).SequenceEqual(new[] { download, "stop", "start", trial, "download-software", "copy-edit", "archive" }),
                "retiring simulation download retains all execution steps");
            foreach (var command in new[] { "retire", "review-retire" })
                Reject<ArgumentException>(() => new Request(new[] { command }));
            foreach (var flag in new[] { retire, review })
            {
                Reject<ArgumentException>(() => new Request(new[] { trial, flag, plan }));
                foreach (var other in new[] { "apply", "compile", "download-software", "download-all", "download-changes",
                    "status", "archive", "export", "probe", "search", "adapters" })
                    Reject<ArgumentException>(() => ParseFor(other, flag, plan, block));
                foreach (var args in new[] { new[] { flag }, new[] { flag, "" }, new[] { flag, "--other.tsv" },
                    new[] { flag, "../Bad.tsv" }, new[] { flag, @"C:\Other.tsv" }, new[] { flag, "Wrong.scl" },
                    new[] { flag, plan, flag, plan }, new[] { block, flag, plan }, new[] { flag, plan, types, type, block },
                    new[] { types, flag, plan }, new[] { flag, plan, "--plc", "Line" }, new[] { flag, plan, "delete:A" } })
                    Reject<ArgumentException>(() => ParseFor(trial, args));
            }
            Reject<ArgumentException>(() => ParseFor(trial, retire, plan, review, plan));
            Reject<ArgumentException>(() => ParseFor(trial, review, plan, retire, plan));
            Reject<ArgumentException>(() => ParseFor(download, review, plan));
            Reject<ArgumentException>(() => ParseFor(download, retire, plan, "--stop"));
            Reject<ArgumentException>(() => ParseFor(download, types, retire, plan, type, block));
            Reject<ArgumentException>(() => ParseFor(download, "--start", retire, plan, retire, plan));

            CheckGrantSet(p, reviewOnly, "deploy");
            CheckGrantSet(p, ParseFor(trial), "deploy");
            foreach (var req in new[] { only, staged, audit, ParseFor(trial, block) })
                CheckGrantSet(p, req, "program", "deploy");
            const string hardware = "ua:Server.xml:Interface";
            CheckGrantSet(p, ParseFor(trial, review, plan, hardware), "hardware", "deploy");
            CheckGrantSet(p, ParseFor(trial, retire, plan, hardware), "hardware", "program", "deploy");
            CheckGrantSet(p, sim, "sim-program", "sim-deploy");
            CheckGrantSet(p, ParseFor(download, retire, plan, hardware), "sim-hardware", "sim-program", "sim-deploy");

            p.Modes["deploy"] = Mode.Allow;
            Check(!reviewOnly.NeedsConfirmation(p, 0) && !p.Modes.ContainsKey("retire"),
                "review without inputs needs only offline compilation");
            Reject<UnauthorizedAccessException>(() => only.NeedsConfirmation(p, 0));
            p.Modes["program"] = Mode.Allow;
            Check(!only.NeedsConfirmation(p, 0), "offline program and compilation permit copy retirement");
            Reject<UnauthorizedAccessException>(() => sim.NeedsConfirmation(p, 0));
            p.Modes["sim-program"] = p.Modes["sim-deploy"] = Mode.Allow;
            Reject<UnauthorizedAccessException>(() => only.NeedsConfirmation(p.ForPlc("Line"), 0));
            foreach (var other in new[] { "Line", "Test" })
                Reject<UnauthorizedAccessException>(() => new Request(new[] { download, "--plc", other, retire, plan })
                    .NeedsConfirmation(p.ForPlc(other), 0));
            p.Until = 5;
            Reject<UnauthorizedAccessException>(() => sim.NeedsConfirmation(p, 5));
            Check(!only.NeedsConfirmation(p, 5), "expiry of field grants leaves offline scope unchanged");
            p.RequireReview();
            Check(p.Modes.Values.All(m => m == Mode.Deny), "policy review disables all edits");
            Reject<UnauthorizedAccessException>(() => staged.NeedsConfirmation(p, 1));
        }

        private static void CheckTrialRequest(Policy p)
        {
            const string command = "trial-download";
            Request Trial(params string[] tail) =>
                new Request(new[] { command, "--plc", "Main" }.Concat(tail).ToArray());
            var plain = Trial();
            Check(plain.TrialDownload && plain.Download && plain.Field && plain.VerifyTarget && !plain.Discovery &&
                plain.PlcName == "Main" && plain.Sources.Length == 0 && plain.Required.Length == 4 &&
                new[] { command, "archive", "trial", "download-software" }.All(plain.Includes),
                "trial downloads preserve the field, software, trial and archive steps");
            var inputs = new[] { "scl:Blocks/Example.scl:Group", "udt:Types/Pair.udt", "block:F.xml", "type:T.xml",
                "tags:Table.xml", "ua:Server.xml:Interface" };
            var full = Trial(new[] { "--stop", "--start" }.Concat(inputs).ToArray());
            Check(full.Sources.SequenceEqual(inputs) && full.Required.Select(a => a.Key).SequenceEqual(
                new[] { command, "stop", "start", "trial", "download-software", "copy-edit", "archive" }),
                "preserve copy edits, trial inputs and callback steps");
            CheckGrantSet(p, plain, "sim-deploy");
            CheckGrantSet(p, Trial("--start", "--stop"), "sim-deploy");
            CheckGrantSet(p, Trial(inputs[0]), "sim-program", "sim-deploy");
            CheckGrantSet(p, Trial(inputs.Last()), "sim-hardware", "sim-deploy");
            CheckGrantSet(p, full, "sim-hardware", "sim-program", "sim-deploy");
            Check(Trial("--start").Includes("start") && !Trial("--start").Includes("stop") &&
                !Trial("--stop").Includes("start") && Trial("--stop").Includes("stop"), "independent callbacks");
            Reject<ArgumentException>(() => new Request(new[] { command }));
            Reject<ArgumentException>(() => new Request(new[] { command, "--start", "--plc", "Main" }));
            Reject<ArgumentException>(() => new Request(new[] { command, "--plc", "Main" }, new NetworkCard("Card", 1)));
            Reject<ArgumentException>(() => Trial("--plc", "Line"));
            Reject<ArgumentException>(() => Trial("--stop", "--stop"));
            Reject<ArgumentException>(() => Trial("--start", "--start"));
            Reject<ArgumentException>(() => Trial(inputs[0], "--start"));
            foreach (var invalid in new[] { "--project", "--force", "--all", "--adapter", "--changes", "Test.ap21",
                @"C:\Other\Test.ap21", "Before.zap21", "block:Test.ap21", "scl:../Test.scl", @"scl:C:\Test.scl" })
                Reject<ArgumentException>(() => Trial(invalid));

            p.Modes["deploy"] = p.Modes["program"] = p.Modes["hardware"] = Mode.Allow;
            p.Until = 100;
            Check(!p.Modes.ContainsKey(command) && p.Modes["sim-deploy"] == Mode.Deny,
                "offline grants cannot authorize a trial download");
            Reject<UnauthorizedAccessException>(() => plain.NeedsConfirmation(p, 99));
            p.Modes["sim-deploy"] = Mode.Allow;
            Check(!plain.NeedsConfirmation(p, 99), "no separate trial or callback grants");
            Reject<UnauthorizedAccessException>(() => full.NeedsConfirmation(p, 99));
            p.Modes["sim-program"] = Mode.Allow;
            Reject<UnauthorizedAccessException>(() => full.NeedsConfirmation(p, 99));
            p.Modes["sim-hardware"] = Mode.Allow;
            Check(!full.NeedsConfirmation(Policy.Decode(p.Encode()), 99), "trial grants round trip");
            Reject<UnauthorizedAccessException>(() => full.NeedsConfirmation(p, 100));
            Reject<UnauthorizedAccessException>(() => plain.NeedsConfirmation(p.ForPlc("Line"), 99));
            foreach (var target in new[] { "Line", "Test" })
                Reject<UnauthorizedAccessException>(() => new Request(new[] { command, "--plc", target })
                    .NeedsConfirmation(p.ForPlc(target), 99));
            var unbound = Policy.Decode(p.Encode());
            unbound.SetPlcs(new[] { new PlcInfo("Main", p.CpuType) { Kind = BindingKind.Softbus },
                unbound.Plcs[1] }, "Main");
            Reject<UnauthorizedAccessException>(() => plain.NeedsConfirmation(unbound, 99));

            string v5 = LegacyBinding(p, 5, Policy.BeforeRetire);
            Reject<InvalidDataException>(() => Policy.Decode(Encoding.UTF8.GetBytes(v5)));
            var previous = Policy.Decode(Encoding.UTF8.GetBytes(v5.Replace("trial-download=Allow\n", "")));
            Check(previous.Modes.Values.All(m => m == Mode.Deny) &&
                previous.FieldReview && previous.Until == 0 && previous.Target == p.Target,
                "v5 grants cannot authorize trial downloads or cleanup");
            Reject<UnauthorizedAccessException>(() => plain.NeedsConfirmation(previous, 99));
        }
    }
}
