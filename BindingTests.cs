using System;
using System.IO;
using System.Linq;
using System.Text;

namespace OpennessDesk
{
    // Shared by local and hosted builds. No Siemens runtime, project, or network calls.
    internal static partial class Tests
    {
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
            var editGroups = new[] { "copy-edit", "code-edit", "configure" };
            Check(Policy.Actions.Select(a => a.Key).SequenceEqual(new[] { "status", "export", "archive", "trial",
                "copy-edit", "compile", "code-edit", "configure", "save", "download-changes", "download-software",
                "download-all", "trial-download", "stop", "start", "sim-download", "sim-stop", "sim-start" }) &&
                p.Modes["save"] == Mode.Deny,
                "permission groups are independent from CLI actions");
            foreach (string key in editGroups)
            {
                Check(p.Modes[key] == Mode.Deny, "new edit group defaults to deny " + key);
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
                Check(row.HasTarget && !probe.NeedsConfirmation(p.ForPlc(row.Name), 0), "complete target " + row.Kind);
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
            p.Modes["archive"] = p.Modes["sim-download"] = Mode.Allow;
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
            v4.Modes["download-all"] = Mode.Allow;
            v4.PasswordBlob = "old";
            var legacy = LegacyBinding(v4, 4, Policy.BeforeRetire.Where(a => a.Key != "trial-download").ToArray());
            var migrated = Policy.Decode(Encoding.UTF8.GetBytes(legacy));
            Check(migrated.Kind == BindingKind.TcpIp && migrated.ForPlc("Line").Kind == BindingKind.Physical &&
                migrated.PasswordBlob == "" && migrated.Modes["download-all"] == Mode.Deny &&
                migrated.Modes["trial-download"] == Mode.Deny &&
                editGroups.All(k => migrated.Modes[k] == Mode.Deny), "safe v4 migration");
            foreach (int version in new[] { 8, 9 })
            {
                var previous = LegacyBinding(p, version, version == 8 ? Policy.V8Actions : Policy.V9Actions);
                var upgraded = Policy.Decode(Encoding.UTF8.GetBytes(previous));
                Check(editGroups.All(k => upgraded.Modes[k] == Mode.Deny) &&
                    new[] { "apply", "retire", "cleanup", "pwm-apply" }.All(k => !upgraded.Modes.ContainsKey(k)),
                    "legacy command grants cannot populate edit groups v" + version);
                Reject<InvalidDataException>(() => Policy.Decode(Encoding.UTF8.GetBytes(
                    previous.Replace("\napply=Allow", "\ncode-edit=Allow"))));
            }
            p.Modes["copy-edit"] = p.Modes["code-edit"] = Mode.Allow;
            p.Modes["configure"] = Mode.Ask;
            var v10 = LegacyBinding(p, 10, Policy.V10Actions);
            var decoded = Policy.Decode(Encoding.UTF8.GetBytes(v10));
            Check(editGroups.All(k => decoded.Modes[k] == Mode.Deny) && decoded.Modes["save"] == Mode.Deny &&
                decoded.Modes["sim-download"] == Mode.Deny && decoded.Modes["sim-start"] == Mode.Deny &&
                decoded.Modes["sim-stop"] == Mode.Deny, "v10 grants cannot imply unattended edits, save or simulation access");
            Reject<InvalidDataException>(() => Policy.Decode(Encoding.UTF8.GetBytes(
                v10.Replace("\nconfigure=Ask", "\nconfigure=Allow"))));
        }

        // Exercise an old grant list even when the new list has a different length and order.
        private static string LegacyBinding(Policy p, int version, Operation[] layout)
        {
            var lines = Encoding.UTF8.GetString(p.Encode()).Split('\n');
            lines[0] = "OpennessDesk/" + version;
            var grants = layout.Select(a => a.Key + "=" +
                (p.Modes.TryGetValue(a.Key, out Mode existing) ? existing : a.Key == "apply" ? Mode.Allow : Mode.Ask));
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
            p.Modes["trial"] = p.Modes["archive"] = p.Modes["copy-edit"] = p.Modes["code-edit"] =
                p.Modes["compile"] = p.Modes["save"] = Mode.Allow;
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
            Check(read.NeedsConfirmation(p, 0) && diff.NeedsConfirmation(p, 0) && copy.NeedsConfirmation(p, 0),
                "PWM reads and verification default to ask");
            foreach (var op in read.Required)
            {
                p.Modes["status"] = p.Modes["export"] = Mode.Allow;
                p.Modes[op.Key] = Mode.Ask;
                Check(read.NeedsConfirmation(p, 0) && diff.NeedsConfirmation(p, 0), "PWM reads ask for " + op.Key);
                p.Modes[op.Key] = Mode.Deny;
                Reject<UnauthorizedAccessException>(() => read.NeedsConfirmation(p, 0));
                Reject<UnauthorizedAccessException>(() => diff.NeedsConfirmation(p, 0));
            }
            foreach (var action in Policy.Actions.Where(a => a.Key != "configure")) p.Modes[action.Key] = Mode.Allow;
            Check(!read.NeedsConfirmation(p, 0) && !diff.NeedsConfirmation(p, 0) && p.Modes["configure"] == Mode.Deny &&
                !p.Modes.ContainsKey(apply), "code and copy permissions cannot authorize a hardware write");
            Reject<UnauthorizedAccessException>(() => update.NeedsConfirmation(p, 0));
            foreach (var action in Policy.Actions) p.Modes[action.Key] = Mode.Deny;
            foreach (var op in copy.Required) p.Modes[op.Key] = Mode.Allow;
            Check(!copy.NeedsConfirmation(p, 0) && !p.Modes.ContainsKey(verify) && p.Modes["compile"] == Mode.Deny,
                "PWM verification does not require original compilation or any edit grant");
            Reject<UnauthorizedAccessException>(() => update.NeedsConfirmation(p, 0));
            foreach (var op in copy.Required)
            {
                p.Modes[op.Key] = Mode.Ask;
                Check(copy.NeedsConfirmation(p, 0), "PWM verification asks for " + op.Key);
                p.Modes[op.Key] = Mode.Deny;
                Reject<UnauthorizedAccessException>(() => copy.NeedsConfirmation(p, 0));
                p.Modes[op.Key] = Mode.Allow;
            }
            p.Modes["configure"] = Mode.Ask;
            p.Modes["compile"] = Mode.Allow;
            Check(update.NeedsConfirmation(p, 0) && update.NeedsConfirmation(Policy.Decode(p.Encode()), 1),
                "Ask on configuration requests confirmation without granting code or download access");
            foreach (var op in update.Required)
            {
                var previous = p.Modes[op.Key];
                p.Modes[op.Key] = Mode.Deny;
                Reject<UnauthorizedAccessException>(() => update.NeedsConfirmation(p, 0));
                p.Modes[op.Key] = previous;
            }
            p.Modes["configure"] = Mode.Allow;
            Check(p.Effective(update.Required[0], 0) == Mode.Allow && !update.NeedsConfirmation(p, 0) &&
                !update.NeedsConfirmation(Policy.Decode(p.Encode()), 1), "direct configuration grant survives a round trip");
            p.RequireReview();
            Check(p.Modes["configure"] == Mode.Deny, "upgrade revokes configuration writes");
            p.Modes["configure"] = Mode.Ask;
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
            foreach (var op in request.Required.Where(a => a.Key != "code-edit")) p.Modes[op.Key] = Mode.Allow;
            Check(!p.Modes.ContainsKey(command) && p.Modes["code-edit"] == Mode.Deny,
                "copy edit permission alone cannot authorize original cleanup");
            Reject<UnauthorizedAccessException>(() => request.NeedsConfirmation(p, 0));
            p.Modes["code-edit"] = Mode.Allow;
            var ordinary = new Request(new[] { "apply", "--plc", "Main", "scl:Import.scl" });
            Check(!ordinary.NeedsConfirmation(p, 0) && !request.NeedsConfirmation(p, 0) &&
                !request.NeedsConfirmation(Policy.Decode(p.Encode()), 1),
                "all direct grants permit ordinary import and reviewed cleanup without a second prompt");
            Reject<UnauthorizedAccessException>(() => request.NeedsConfirmation(p.ForPlc("Line"), 0));
            foreach (var op in request.Required)
            {
                var previous = p.Modes[op.Key];
                p.Modes[op.Key] = Mode.Ask;
                Check(request.NeedsConfirmation(p, 0), "cleanup asks for " + op.Key);
                p.Modes[op.Key] = Mode.Deny;
                Reject<UnauthorizedAccessException>(() => request.NeedsConfirmation(p, 0));
                p.Modes[op.Key] = previous;
            }
            p.Modes["code-edit"] = Mode.Ask;
            Check(ordinary.NeedsConfirmation(p, 0) && request.NeedsConfirmation(p, 0),
                "the same code grant governs both imports and cleanup");
            p.RequireReview();
            Check(p.Modes["code-edit"] == Mode.Deny && p.Modes["copy-edit"] == Mode.Deny &&
                p.Modes["save"] == Mode.Deny, "review clears both edit grants and save");
            p.Modes["code-edit"] = p.Modes["copy-edit"] = Mode.Ask;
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
                "review requires a copy edit grant only when importing inputs");
            Check(sim.TrialDownload && !sim.ReviewRetire && sim.Field && sim.VerifyTarget && !sim.CompileTypes &&
                sim.RetirePath == plan && sim.Sources.Single() == block && sim.Required[0].Key == download &&
                sim.Required.Select(a => a.Key).SequenceEqual(new[] { download, "stop", "start", trial, "download-software", "copy-edit", "archive" }),
                "retiring simulation download retains all checks and grants");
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

            foreach (var op in sim.RequiredFor(p).Where(a => a.Key != "copy-edit")) p.Modes[op.Key] = Mode.Allow;
            var ordinary = ParseFor(trial, block);
            Check(!reviewOnly.NeedsConfirmation(p, 0) && !p.Modes.ContainsKey("retire"),
                "review without inputs can run with validation and archive only");
            foreach (var req in new[] { only, staged, sim, ordinary, audit })
                Reject<UnauthorizedAccessException>(() => req.NeedsConfirmation(p, 0));
            p.Modes["copy-edit"] = Mode.Ask;
            Check(only.NeedsConfirmation(p, 0) && sim.NeedsConfirmation(p, 0), "Ask on copy edits applies to retirement");
            p.Modes["copy-edit"] = Mode.Allow;
            p.Modes["code-edit"] = p.Modes["compile"] = Mode.Deny;
            Check(ordinary.RetirePath == null && !ordinary.ReviewRetire &&
                !ordinary.NeedsConfirmation(p, 0) && !audit.NeedsConfirmation(p, 0),
                "copy imports and reviews never need original write permissions");
            foreach (var req in new[] { only, staged, sim })
            {
                Check(!req.NeedsConfirmation(p, 0) && !req.NeedsConfirmation(Policy.Decode(p.Encode()), 1),
                    "direct grants cover retirement " + req.Command);
                foreach (var dependency in req.RequiredFor(p))
                {
                    string key = dependency.Key;
                    p.Modes[key] = Mode.Ask;
                    Check(req.NeedsConfirmation(p, 0), "retirement asks for " + key);
                    p.Modes[key] = Mode.Deny;
                    Reject<UnauthorizedAccessException>(() => req.NeedsConfirmation(p, 0));
                    p.Modes[key] = Mode.Allow;
                }
                Reject<UnauthorizedAccessException>(() => req.NeedsConfirmation(p.ForPlc("Line"), 0));
            }
            foreach (var other in new[] { "Line", "Test" })
                Reject<UnauthorizedAccessException>(() => new Request(new[] { download, "--plc", other, retire, plan })
                    .NeedsConfirmation(p.ForPlc(other), 0));
            p.Until = 5;
            Reject<UnauthorizedAccessException>(() => sim.NeedsConfirmation(p, 5));
            p.RequireReview();
            Check(p.Modes["copy-edit"] == Mode.Deny, "policy review disables copy edits");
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
                "trial downloads require separate field, software, trial and archive grants");
            var inputs = new[] { "scl:Blocks/Example.scl:Group", "udt:Types/Pair.udt", "block:F.xml", "type:T.xml",
                "tags:Table.xml", "ua:Server.xml:Interface" };
            var full = Trial(new[] { "--stop", "--start" }.Concat(inputs).ToArray());
            Check(full.Sources.SequenceEqual(inputs) && full.Required.Select(a => a.Key).SequenceEqual(
                new[] { command, "stop", "start", "trial", "download-software", "copy-edit", "archive" }),
                "preserve copy edits, trial inputs and callback grants");
            Check(full.RequiredFor(p).Select(a => a.Key).SequenceEqual(new[] {
                command, "sim-stop", "sim-start", "trial", "sim-download", "copy-edit", "archive" }),
                "the bound simulator uses only simulation and copy permissions");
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

            p.Modes["code-edit"] = p.Modes["compile"] = Mode.Deny;
            p.Modes["archive"] = p.Modes["trial"] = p.Modes["sim-download"] = Mode.Allow;
            p.Until = 100;
            Check(p.Modes[command] == Mode.Deny, "trial download defaults to deny");
            Reject<UnauthorizedAccessException>(() => plain.NeedsConfirmation(p, 99));
            p.Modes[command] = Mode.Allow;
            Check(!plain.NeedsConfirmation(p, 99), "no original write or callback grants needed");
            Reject<UnauthorizedAccessException>(() => full.NeedsConfirmation(p, 99));
            p.Modes["sim-stop"] = p.Modes["sim-start"] = Mode.Allow;
            Reject<UnauthorizedAccessException>(() => full.NeedsConfirmation(p, 99));
            p.Modes["copy-edit"] = Mode.Allow;
            foreach (var op in full.RequiredFor(p))
            {
                string key = op.Key;
                p.Modes[key] = Mode.Ask;
                Check(full.NeedsConfirmation(p, 99), "trial download dependency asks " + key);
                p.Modes[key] = Mode.Deny;
                Reject<UnauthorizedAccessException>(() => full.NeedsConfirmation(p, 99));
                p.Modes[key] = Mode.Allow;
            }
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

            p.Modes["download-software"] = Mode.Allow;
            string v5 = LegacyBinding(p, 5, Policy.BeforeRetire);
            Reject<InvalidDataException>(() => Policy.Decode(Encoding.UTF8.GetBytes(v5)));
            var previous = Policy.Decode(Encoding.UTF8.GetBytes(v5.Replace("trial-download=Allow\n", "")));
            Check(previous.Modes[command] == Mode.Deny && previous.Modes["download-software"] == Mode.Allow &&
                previous.Modes["copy-edit"] == Mode.Deny && previous.Modes["code-edit"] == Mode.Deny &&
                previous.Modes["configure"] == Mode.Deny && previous.Modes["sim-download"] == Mode.Deny &&
                previous.Until == p.Until && previous.Target == p.Target,
                "v5 grants cannot authorize trial downloads or cleanup");
            Reject<UnauthorizedAccessException>(() => plain.NeedsConfirmation(previous, 99));
        }
    }
}
