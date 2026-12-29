using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace OpennessDesk
{
    // Runs without Siemens, a TIA project, network access, or installed permissions.
    internal static partial class Tests
    {
        private static int count;
        private static void Check(bool result, string name)
        {
            if (!result) throw new Exception("Failed: " + name);
            count++;
        }
        private static void Reject<T>(Action test) where T : Exception
        {
            try { test(); }
            catch (T) { count++; return; }
            throw new Exception("Expected " + typeof(T).Name);
        }
        private static void UpdatesAndLogs()
        {
            var input = Encoding.ASCII.GetBytes("test binary");
            string digest;
            using (var sha = SHA256.Create()) digest = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
            string json = "{\"tag_name\":\"v65000.1.0\",\"draft\":false,\"prerelease\":false," +
                "\"assets\":[{\"name\":\"OpennessDesk.exe\",\"state\":\"uploaded\",\"size\":11," +
                "\"digest\":\"sha256:" + digest + "\",\"browser_download_url\":" +
                "\"https://github.com/Git-568996/OpennessDesk/releases/download/v65000.1.0/OpennessDesk.exe\"}]}";
            var release = Updates.Parse(json);
            Updates.Verify(input, release);
            Check(release.Digest == digest, "asset checksum");
            Reject<InvalidDataException>(() => Updates.Parse(json.Replace("false", "true")));
            Reject<InvalidDataException>(() => Updates.Parse(json.Replace("github.com", "github.com.example.com")));
            Reject<InvalidDataException>(() => Updates.Parse(json.Replace("sha256:", "bad:")));
            Reject<InvalidDataException>(() => Updates.Verify(new byte[input.Length], release));
            Reject<InvalidDataException>(() => Updates.Verify(input, Updates.Parse(json.Replace("65000.1.0", Program.Version))));
            Check(!Updates.ValidRedirect(new Uri("https://example.com/redirect")), "unexpected redirect");
            string time = "2026-01-01T12:00:00+08:00\t";
            Check(!LogView.Parse(time + "settings\tsaved obsolete-revision").Text.Contains("obsolete-revision"), "old settings");
            Check(LogView.Parse(time + "search\tdenied").Result == "已拒绝", "search denial");
            Check(LogView.Parse(time + "search\tcompleted").Action == "搜索 PLC", "search event");
            Check(LogView.Parse(time + "plcs\tcompleted").Action == "读取 PLC 列表", "project discovery event");
            Check(LogView.Parse(time + "probe\tcompleted").Action == "核对设备", "probe event");
            Check(LogView.Parse(time + "adapters\tcompleted").Action == "读取网卡", "adapters event");
            Check(LogView.Parse(time + "instances\tcompleted").Action == "读取仿真实例", "instances event");
            var lines = string.Concat(Enumerable.Range(0, 510).Select(i => time + "search\tcompleted " + i + "\n"));
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(lines + "partial")))
            {
                var rows = LogView.Recent(stream).ToArray();
                Check(rows.Length == 500 && rows[0].Text.Contains("509"), "recent history");
            }
        }
        private static void Devices(string directory)
        {
            var policy = new Policy { Project = Path.Combine(directory, "Example.ap21") };
            policy.SetPlcs(new[] { new PlcInfo("Main", "") }, "Main");
            var list = new Request(new[] { "adapters" });
            var find = new Request(new[] { "search" });
            var probe = new Request(new[] { "probe" });
            Check(!new Request(new[] { "status" }).NeedsConfirmation(policy, 0), "status is local");
            Check(!list.Field && !list.VerifyTarget && list.Required.Length == 0 &&
                !list.NeedsConfirmation(policy, 0), "local adapter list");
            Check(find.Field && !find.Download && !find.VerifyTarget && find.Required.Length == 0 &&
                !policy.Modes.ContainsKey("search") && !policy.Modes.ContainsKey("adapters"), "discovery has no grants");
            Check(!policy.Modes.ContainsKey("probe") && probe.Field && !probe.Download && probe.VerifyTarget &&
                probe.Required.Length == 0, "target verification has no grant");
            Reject<InvalidDataException>(() => find.NeedsConfirmation(policy, 0));
            policy.Adapter = "Example";
            Reject<UnauthorizedAccessException>(() => find.NeedsConfirmation(policy, 0));
            policy.Modes["physical-deploy"] = Mode.Allow;
            Check(!find.NeedsConfirmation(policy, 0), "search before binding IP");
            Reject<UnauthorizedAccessException>(() => probe.NeedsConfirmation(policy, 0));
            Check(!new Request(new[] { "status" }).NeedsConfirmation(policy, 0), "offline read");
            var card = new NetworkCard(policy.Adapter, policy.Number);
            Check(card.Matches("Example", 1) && !card.Matches("Example", 2), "exact card");
            var d = new Station("station", "Example", "192.0.2.42", "02:00:00:00:00:42");
            var other = new Station("", "", "192.0.2.43", "02-00-00-00-00-42");
            var unconfigured = new Station("", "", d.Mac, d.Mac);
            Check(d.BlockReason(new[] { d }) == "", "usable address");
            Check(d.BlockReason(new[] { d, other }) != "", "duplicate MAC");
            Check(unconfigured.BlockReason(new[] { unconfigured }) != "", "no IP");
            policy.IP = d.Address;
            policy.Mac = d.Mac;
            Reject<UnauthorizedAccessException>(() => probe.NeedsConfirmation(policy, 0));
            policy.Plcs[0].CpuType = "ExampleCpu";
            Check(!probe.NeedsConfirmation(policy, 0), "probe verifies a bound device with deploy");
            policy.Modes["physical-deploy"] = Mode.Deny;
            string sample = Guid.NewGuid().ToString("N");
            policy.PasswordBlob = PlcPassword.Seal(policy, sample);
            var bytes = policy.Encode();
            Check(!Encoding.UTF8.GetString(bytes).Contains(sample), "password is encrypted");
            var copy = Policy.Decode(bytes);
            Check(copy.PasswordBlob == policy.PasswordBlob && PlcPassword.SameTarget(policy, copy), "bound credential");
            copy.Number++;
            Check(!PlcPassword.SameTarget(policy, copy), "no reuse on a different interface");
            foreach (var action in Policy.Actions.Where(a => a.DefaultDeny))
                Check(copy.Modes[action.Key] == Mode.Deny, "no extra grants " + action.Key);
        }
        private static void MultiplePlcs(string directory)
        {
            var p = new Policy { Project = Path.Combine(directory, "Example.ap21") };
            p.SetPlcs(new[] { new PlcInfo("Main", "CPU1"), new PlcInfo("Sub", "CPU2") }, "Main");
            p.Adapter = "Example";
            p.IP = "192.0.2.41";
            p.Mac = "02:00:00:00:00:41";
            p.Modes["physical-deploy"] = Mode.Allow;
            string first = Guid.NewGuid().ToString("N"), second = Guid.NewGuid().ToString("N");
            p.PasswordBlob = PlcPassword.Seal(p, first);
            var probe = new Request(new[] { "probe", "--plc", "Sub" });
            var sub = p.ForPlc(probe.PlcName);
            Check(p.PlcName == "Main" && sub.PlcName == "Sub" && sub.CpuType == "CPU2" &&
                string.IsNullOrEmpty(sub.PasswordBlob), "explicit PLC has its own credentials");
            Reject<UnauthorizedAccessException>(() => p.ForPlc("sub"));
            Reject<ArgumentException>(() => new Request(new[] { "probe", "--plc" }));
            Check(!new Request(new[] { "status", "--plc", "Sub" }).NeedsConfirmation(sub, 0),
                "shared offline permission does not require an address");
            Reject<UnauthorizedAccessException>(() => probe.NeedsConfirmation(sub, 0));
            var search = new Request(new[] { "search", "--plc", "Sub" });
            Reject<InvalidDataException>(() => search.NeedsConfirmation(sub, 0));
            var card = new NetworkCard("Draft", 3);
            var preview = new Request(new[] { "search", "--plc", "Sub" }, card);
            Check(!preview.NeedsConfirmation(sub, 0) && preview.SearchCard(sub).Matches("Draft", 3) &&
                sub.Adapter.Length == 0, "explicit search on an unsaved adapter");
            Reject<ArgumentException>(() => new Request(new[] { "download-all", "--plc", "Sub" }, card));
            sub.Adapter = "Other";
            sub.Number = 2;
            sub.IP = "192.0.2.42";
            sub.Mac = "02:00:00:00:00:42";
            sub.PasswordBlob = PlcPassword.Seal(sub, second);
            var data = p.Encode();
            var text = Encoding.UTF8.GetString(data);
            Check(!text.Contains(first) && !text.Contains(second), "both PLC passwords are encrypted");
            var copy = Policy.Decode(data);
            var target = copy.ForPlc(probe.PlcName);
            Check(copy.PlcName == "Main" && copy.PasswordBlob == p.PasswordBlob &&
                target.PasswordBlob == sub.PasswordBlob && !PlcPassword.SameTarget(copy, target) &&
                PlcPassword.SameTarget(sub, target), "per-PLC target round trip");
            Check(!probe.NeedsConfirmation(target, 0), "probe after binding a second PLC");
            Check(search.SearchCard(target).Matches("Other", 2) && new Request(new[] { "search" }).SearchCard(copy).Matches("Example", 1),
                "saved adapter selected per PLC");
            foreach (var key in new[] { "download-changes", "download-software", "download-all" })
            {
                var download = new Request(new[] { key, "--plc", "Sub" });
                copy.Modes["physical-deploy"] = Mode.Deny;
                Reject<UnauthorizedAccessException>(() => download.NeedsConfirmation(target, 0));
                copy.Modes["physical-deploy"] = Mode.Allow;
                Check(download.VerifyTarget && download.Required.Length == 2 && download.Includes(key) &&
                    download.Includes("archive") && !download.NeedsConfirmation(target, 0),
                    "download requires target verification " + key);
            }
            target.Until = 1;
            Reject<UnauthorizedAccessException>(() => new Request(new[] { "download-all", "--plc", "Sub" })
                .NeedsConfirmation(target, 1));
            Reject<UnauthorizedAccessException>(() => probe.NeedsConfirmation(target, 1));
            Reject<UnauthorizedAccessException>(() => search.NeedsConfirmation(target, 1));
        }
        public static int Main(string[] args)
        {
            UpdatesAndLogs();
            UpdateChecks();
            Devices(args.Single());
            MultiplePlcs(args.Single());
            CheckBindings(args.Single());
            CheckUpgrade(args.Single());
            CheckSplit(args.Single());
            CheckConfirmations();
            CheckImportPlan(args.Single());
            CheckBridge(args.Single());
            CheckHardwareOps();
            CheckRuntimeOps();
            CheckWebCredential();
            CheckWebOps();
            CheckWebApi();
            CheckProgramOps(args.Single());
            CheckDirectDelete();
            CheckRetirement(args.Single());
            CheckRetireTags();
            Console.WriteLine("PASS " + count + " hosted checks");
            return 0;
        }
    }
}
