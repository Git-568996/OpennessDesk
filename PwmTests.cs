using System;
using System.IO;
using System.Linq;
using System.Text;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        private static void CheckPwm(string directory)
        {
            var root = Paths.NewFolder(directory, "pwm-tests");
            const string type = "OrderNumber:Example/V1.0", plc = "Bench";
            string Row(string name, string pin, int start, int id) => $"{plc}\t{type}\t{name}\ttrue\tPWM\t{pin}\tus\t2000\t1000\t0\tfalse\t2\t%QW{start}\t{id}";
            string text = PwmPlan.Header + "\n" + Row("Pulse_1", "%Q0.6", 1000, 266) + "\n" + Row("Pulse_2", "%Q0.7", 1002, 267);
            var request = new Request(new[] { "pwm-preview", "--plc", plc, "bench.tsv" });
            string path = Path.Combine(root.FullName, request.PwmPath);
            File.WriteAllText(path, text, new UTF8Encoding(true));
            var desired = PwmPlan.Load(request, root, type);
            Check(desired.Rows.Count == 2 && desired.Rows.All(r => r["TimeBase"] == "us" &&
                1000000 / r.Number("Period", 1, 65535) == 500 && r["Initial"] == "0" && r["Scale"] == "1000"),
                "synthetic PWM manifest with two fixed periods");
            File.WriteAllText(path, "changed");
            desired.Save(root);
            Check(RetirePlan.Digest(File.ReadAllBytes(Path.Combine(root.FullName, "PwmManifest.tsv"))) == desired.Hash,
                "PWM input captured once");
            PwmPlan Parse(string raw) => PwmPlan.Parse(Encoding.UTF8.GetBytes(raw), plc, type);
            foreach (var s in new[] { "", text + "\n\n", text.Replace("\tPWM\t", "\tPTO\t"), text.Replace(type, "other"),
                text.Replace(plc, "Other"), text.Replace("Pulse_2", "pulse_1"), text.Replace("267", "266"),
                text.Replace("%Q0.6", "%I0.6"), text.Replace("%Q0.7", "%Q0.8"), text.Replace("%QW", "%QD"),
                text.Replace("\tus\t", "\tHz\t"), text.Replace("2000", "0"), text.Replace("2000", "65536"),
                text.Replace("2000", "2.0"), text.Replace("\t0\tfalse", "\t1001\tfalse"),
                text.Replace("\t1000\t", "\t255\t"), text.Replace("\tfalse\t2", "\ttrue\t2") })
                Reject<InvalidDataException>(() => Parse(s));
            Reject<InvalidDataException>(() => PwmPlan.Parse(new byte[] { 0xff }, plc, type));
            PwmSnapshot Fixture(bool sparse = false, string period = "2000")
            {
                var snapshot = new PwmSnapshot(plc, type);
                foreach (var row in desired.Rows)
                {
                    snapshot.Channel(row.Name, "Fixture/" + row.Name);
                    snapshot.Evidence(row.Name, "Fixture", "Address", row["Word"], "Read");
                    snapshot.Output(row["Word"], 16, row.Name, row.Name);
                    foreach (var key in PwmPlan.Keys)
                    {
                        if (sparse && key != "Word" && key != "HardwareId" && key != "Length") continue;
                        snapshot.Field(row.Name, key, key == "Period" ? period : row[key], "Fixture/" + key, key == "Period");
                    }
                }
                return snapshot;
            }
            var good = Fixture().Evaluate(desired, true);
            good.RequireMatch();
            Reject<InvalidOperationException>(good.RejectWrite);
            Check(good.Diff.Count == 22 && good.Diff.All(l => l.Contains("\tEqual\t")), "PWM readback all fields");
            var report = Paths.NewFolder(root.FullName, "sparse");
            var unknown = Fixture(true).Export(report, desired, false);
            Reject<InvalidDataException>(unknown.RequireMatch);
            Check(unknown.Issues.Count == 16 && unknown.Diff.Count(l => l.Contains("\tUnknown\t")) == 16 &&
                File.ReadAllText(Path.Combine(report.FullName, "PwmStatus.tsv")).Contains("\tEnabled\t-\tUnknown\t") &&
                File.ReadAllText(Path.Combine(report.FullName, "PwmEvidence.tsv")).Contains("%QW1002") &&
                File.ReadAllText(Path.Combine(report.FullName, "PwmIssues.txt")).Contains(PwmSnapshot.NoWriter) &&
                File.ReadAllLines(Path.Combine(report.FullName, "PwmDiff.tsv")).Length == 23, "addresses alone cannot confirm PWM");
            var changed = Fixture(period: "1999");
            changed.Evaluate(desired, false).RequireMatch();
            Reject<InvalidDataException>(changed.Evaluate(desired, true).RequireMatch);
            Reject<InvalidDataException>(() => new PwmSnapshot(plc, "Drift").Evaluate(desired, true));
            Reject<InvalidDataException>(() => new PwmSnapshot("Drift", type).Evaluate(desired, true));
            var conflict = Fixture();
            conflict.Output("%Q1.1", 1, "Reserved");
            conflict.Output("%QB1001", 8, "ByteAlias");
            conflict.Output("%Q0.7", 1, "PTO");
            var issues = conflict.Evaluate(Parse(text.Replace("%Q0.6", "%Q1.1")), false).Issues;
            foreach (string key in new[] { "Terminal Different", "Reserved", "ByteAlias", "PTO" })
                Check(issues.Any(i => i.Contains(key)), "PWM overlap detail " + key);
            foreach (var s in new[] { text.Replace("%Q0.6", "%Q0.7"), text.Replace("%QW1002", "%QW1001"),
                text.Replace("%Q0.7", "%Q1.1"), text.Replace("Pulse_2", "Unknown"), text.Replace("267", "271"),
                text.Replace("%QW1000", "%QW0"), text.Replace("\tfalse\t2", "\ttrue\t6") })
                Reject<InvalidDataException>(Fixture().Evaluate(Parse(s), false).RequireMatch);
            var unproven = Fixture();
            unproven.Missing("resource ownership unknown");
            Reject<InvalidDataException>(unproven.Evaluate(desired, true).RequireMatch);
        }
    }
}
