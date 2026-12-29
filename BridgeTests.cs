using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        private static void CheckBridge(string directory)
        {
            var root = Paths.NewFolder(directory, "bridge");
            var real = new PlcInfo("Bench", "TestCPU") {
                Adapter = "Ethernet", IP = "192.0.2.18", Mac = "02:00:00:00:00:18"
            };
            var soft = new PlcInfo("Local", "TestCPU") {
                Kind = BindingKind.Softbus, IP = "192.0.2.17", InstanceName = "Virtual", SimInterface = "X1"
            };
            var tcp = new PlcInfo("Desk", "TestCPU") {
                Kind = BindingKind.TcpIp, Adapter = NetworkCard.VirtualEthernet, IP = "192.0.2.16", Mac = "02:00:00:00:00:16"
            };
            Policy Grants(PlcInfo target, params string[] allowed)
            {
                var policy = new Policy { Project = Path.Combine(root.FullName, "Bench.ap21") };
                policy.SetPlcs(new[] { real, soft, tcp }, target.Name);
                foreach (var op in Policy.Actions) policy.Modes[op.Key] = allowed.Contains(op.Key) ? Mode.Allow : Mode.Deny;
                return policy;
            }
            Request Direct(string input, params string[] grants)
            {
                var req = new Request(input.Split(' '));
                var p = Grants(real, grants);
                Check(req.RequiredFor(p).Select(a => a.Key).SequenceEqual(grants) && !req.Field && !req.Download &&
                    !req.Cleanup && req.RetirePath == null && !req.ReviewRetire && req.Bridge != null,
                    "exact bridge effects " + input);
                Check(!req.NeedsConfirmation(p, 1) && !req.NeedsConfirmation(p, 2), "no extra prompt " + input);
                foreach (string grant in grants)
                {
                    p.Modes[grant] = Mode.Ask;
                    Check(req.NeedsConfirmation(p, 2), "honor Ask " + grant);
                    p.Modes[grant] = Mode.Deny;
                    Reject<UnauthorizedAccessException>(() => req.NeedsConfirmation(p, 2));
                    p.Modes[grant] = Mode.Allow;
                }
                Reject<UnauthorizedAccessException>(() => req.NeedsConfirmation(p.ForPlc("Local"), 1));
                Check(Program.ConfirmationTitle(req) == req.Bridge.Title && req.Bridge.Save == (req.Command == "save" || input.Contains(" --save")),
                    "bridge confirmation matches requested effect");
                return req;
            }
            var remove = Direct("delete --plc Bench --object FB:1:Old --object UDT:Line", "program");
            var snapshot = new Request(new[] { "export", "--plc", "Bench", "--current" });
            Check(snapshot.ExportCurrent && !new Request(new[] { "export" }).ExportCurrent &&
                !snapshot.NeedsConfirmation(Grants(real), 1), "read current session without separate permission");
            Check(!snapshot.RequiredFor(Grants(real)).Any(), "read without grant");
            var persist = Direct("delete --plc Bench --save --object FC:9", "program");
            var read = Direct("references --plc Bench --object Tag:Group/Table:Ready");
            Check(remove.Bridge.Summary.Contains("FB:1:Old") && read.Bridge.Summary.Contains("Group/Table:Ready") &&
                !read.Bridge.Summary.Contains("直接删除"), "summary distinguishes references from mutation");
            remove.Bridge.ValidateStart(true, null);
            Reject<InvalidOperationException>(() => persist.Bridge.ValidateStart(true, null));
            persist.Bridge.ValidateStart(false, null);
            Direct("save --plc Bench", "hardware", "program").Bridge.ValidateStart(true, null);
            Check(Direct("compile-only --plc Bench", "deploy").Bridge.CompileScope == "PlcSoftware" &&
                Direct("compile-only --plc Bench --types", "deploy").Bridge.CompileScope == "TypeGroup" &&
                Direct("compile-only --plc Bench --save --hardware", "deploy").Bridge.CompileScope == "CPU.DeviceItem",
                "select compiler without implicit archive, save or copy");
            Direct("import --plc Bench ua:Page.xml:Port", "hardware");
            Direct("import --plc Bench --save scl:Echo.scl ua:Page.xml:Port tags:Table.xml", "hardware", "program");
            var import = Direct("import --plc Bench scl:Echo.scl", "program");
            File.WriteAllText(Path.Combine(root.FullName, "Echo.scl"), "FUNCTION_BLOCK \"Echo\"\r\nBEGIN\r\nEND_FUNCTION_BLOCK", Encoding.UTF8);
            var inputs = Imports.Load(import, root);
            import.Bridge.ValidateStart(true, inputs);
            Reject<UnauthorizedAccessException>(() => read.Bridge.ValidateStart(false, inputs));
            Reject<UnauthorizedAccessException>(() => import.Bridge.ValidateStart(true, null));
            Reject<UnauthorizedAccessException>(() => inputs.RequirePermissions(
                new Request(new[] { "import", "--plc", "Bench", "ua:Page.xml:Port" })));
            foreach (var command in new[] { "trial --plc Bench", "trial --plc Bench --bound", "trial-download --plc Local" })
                Reject<UnauthorizedAccessException>(() => inputs.RequirePermissions(
                    new Request((command + " ua:Page.xml:Port").Split(' '))));
            foreach (string invalid in new[] { "export --current", "archive --plc Bench --current", "export --plc Bench --current --save",
                "delete --object OB:1", "save", "save --plc Bench --save",
                "import --plc Bench", "import --plc Bench --retire Plan.tsv", "import --plc Bench --compile-types udt:Record.udt",
                "import --plc Bench --save --save scl:Echo.scl", "delete --plc Bench --stop --object FB:2",
                "delete --plc Bench --object FB:2 --save", "compile-only --plc Bench --hardware --types",
                "compile-only --plc Bench --start", "references --plc Bench --save --object FB:1",
                "references --plc Bench", "references --plc Bench --object FB:*", "delete --plc Bench --retire File.tsv",
                "sim-download --plc Bench", "download-all --plc Bench --object FB:1" })
                Reject<ArgumentException>(() => new Request(invalid.Split(' ')));

            foreach (var key in new[] { "download-changes", "download-software", "download-all" })
                foreach (var target in new[] { soft, tcp, real })
                {
                    var request = new Request(new[] { key, "--plc", target.Name, "--stop", "--start" });
                    var physical = new[] { "physical-deploy" };
                    var virtualOnly = new[] { "sim-deploy" };
                    var granted = Grants(target, target == real ? physical : virtualOnly);
                    var wrong = Grants(target, target != real ? physical : virtualOnly);
                    Check(!request.NeedsConfirmation(granted, 1), "grant follows target binding " + target.Kind);
                    Reject<UnauthorizedAccessException>(() => request.NeedsConfirmation(wrong, 1));
                    granted.Until = 2;
                    Reject<UnauthorizedAccessException>(() => request.NeedsConfirmation(granted, 2));
                }

            foreach (string failure in new[] { "work", "recheck", "commit", "dispose", null })
            {
                var audit = new List<string>();
                var run = new ImportRun(false, () => true, audit.Add);
                int guards = 0, released = 0, committed = 0, saved = 0;
                void Work()
                {
                    run.DirectDelete(() => {
                        if (++guards == 2 && failure == "recheck") throw new InvalidOperationException();
                    }, part => new MockTransaction { Close = () => {
                        released++;
                        if (failure == "dispose") throw new InvalidOperationException();
                    } }, () => { if (failure == "work") throw new InvalidOperationException(); },
                        tx => failure != "commit", tx => committed++);
                    run.Save(() => { }, () => saved++, () => { });
                }
                if (failure != null) Reject<InvalidOperationException>(Work);
                else Work();
                Check(released == 1 && saved == (failure == null ? 1 : 0) &&
                    committed == (failure == "dispose" || failure == null ? 1 : 0), "delete transaction " + failure);
            }
        }
    }
}
