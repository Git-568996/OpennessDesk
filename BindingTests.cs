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
            p.Modes["archive"] = p.Modes["download-changes"] = Mode.Allow;
            p.Until = 2;
            Check(!download.NeedsConfirmation(p, 1), "simulation uses download authorization");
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
            var lines = Encoding.UTF8.GetString(v4.Encode()).Split('\n');
            int header = 5 + Policy.Actions.Length;
            lines[0] = "OpennessDesk/4";
            var legacy = string.Join("\n", lines.Where((_, i) => i < header || (i - header) % 10 < 7));
            var migrated = Policy.Decode(Encoding.UTF8.GetBytes(legacy));
            Check(migrated.Kind == BindingKind.TcpIp && migrated.ForPlc("Line").Kind == BindingKind.Physical &&
                migrated.PasswordBlob == "" && migrated.Modes["download-all"] == Mode.Deny, "safe v4 migration");
        }
    }
}
