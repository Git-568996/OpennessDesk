using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace OpennessDesk
{
    // Runs without Siemens, a TIA project, network access, or installed permissions.
    internal static class Tests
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
            Check(LogView.Parse(time + "adapters\tcompleted").Action == "读取网卡", "adapters event");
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
            var list = new Request(new[] { "adapters" });
            var find = new Request(new[] { "search" });
            Check(!list.Field && list.Includes("status") && list.NeedsConfirmation(policy, 0), "adapter permission");
            Check(find.Field && !find.Download && !find.Includes("probe"), "search scope");
            Reject<UnauthorizedAccessException>(() => find.NeedsConfirmation(policy, 0));
            policy.Modes["search"] = Mode.Ask;
            Reject<InvalidDataException>(policy.Validate);
            policy.Adapter = "Example";
            Check(find.NeedsConfirmation(policy, 0), "search before binding IP");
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
            policy.CpuType = "ExampleCpu";
            string sample = Guid.NewGuid().ToString("N");
            policy.PasswordBlob = PlcPassword.Seal(policy, sample);
            var bytes = policy.Encode();
            Check(!Encoding.UTF8.GetString(bytes).Contains(sample), "password is encrypted");
            var copy = Policy.Decode(bytes);
            Check(copy.PasswordBlob == policy.PasswordBlob && PlcPassword.SameTarget(policy, copy), "bound credential");
            copy.Number++;
            Check(!PlcPassword.SameTarget(policy, copy), "no reuse on a different interface");
            foreach (var action in Policy.Actions.Where(a => a.Field && a.Key != "search"))
                Check(copy.Modes[action.Key] == Mode.Deny, "no extra grants " + action.Key);
        }
        public static int Main(string[] args)
        {
            UpdatesAndLogs();
            Devices(args.Single());
            Console.WriteLine("PASS " + count + " hosted checks");
            return 0;
        }
    }
}
