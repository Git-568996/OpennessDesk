using System;
using System.IO;
using System.Linq;
using System.Text;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        private static void CheckSplit(string directory)
        {
            string root = Paths.NewFolder(directory, "split-demo").FullName;
            string exe = Path.Combine(root, "sample.exe"), file = Path.Combine(root, "permissions.bin");
            File.WriteAllText(exe, "fixture A");
            var store = new PolicyStore(file, exe);
            var draft = new Policy {
                Project = Path.Combine(root, "示例 & Lab.ap21"), SourceRoot = Path.Combine(root, "Inputs"),
                Until = DateTime.MaxValue.Ticks
            };
            draft.SetPlcs(new[] {
                new PlcInfo("Wire", "CPU-A") { Adapter = "Lab NIC", Number = 3,
                    IP = "192.0.2.31", Mac = "02:00:00:00:00:31" },
                new PlcInfo("Local", "CPU-B") { Kind = BindingKind.Softbus, InstanceName = "试验 & \"B\"",
                    SimInterface = "X2", IP = "192.0.2.32" },
                new PlcInfo("Virtual", "CPU-C") { Kind = BindingKind.TcpIp, Adapter = NetworkCard.VirtualEthernet,
                    IP = "192.0.2.33", Mac = "02:00:00:00:00:33" }
            }, "Local");
            var descriptors = draft.Plcs.Select(x => x.Copy()).ToArray();
            string sample = Guid.NewGuid().ToString("N");
            foreach (var plc in draft.Plcs) plc.PasswordBlob = PlcPassword.Seal(draft.ForPlc(plc.Name), sample);
            draft.Modes["status"] = draft.Modes["download-software"] = Mode.Allow;
            draft.Modes["trial-download"] = draft.Modes["start"] = Mode.Ask;
            draft.Modes["compile"] = Mode.Deny;
            var saved = store.Save(draft, Policy.NoFile);
            string xml = Directory.GetFiles(root, "project-*.xml").Single();
            string passwords = Directory.GetFiles(root, "passwords-*.bin").Single();
            byte[] projectBytes = File.ReadAllBytes(xml), passwordBytes = File.ReadAllBytes(passwords);
            var loaded = new PolicyStore(file, exe).Read();
            Check(saved.Revision != Policy.NoFile && loaded.Revision == saved.Revision && !loaded.FieldReview &&
                loaded.Until == draft.Until && Policy.Actions.All(a => loaded.Modes[a.Key] == draft.Modes[a.Key]) &&
                Panel.SamePlcs(loaded.Plcs, draft.Plcs), "split snapshot retains grants and target credentials");

            string text = new UTF8Encoding(false, true).GetString(projectBytes);
            var bare = ProjectXml.Decode(projectBytes);
            Check(bare.Project == draft.Project && bare.SourceRoot == draft.SourceRoot && bare.PlcName == "Local" &&
                Panel.SamePlcs(bare.Plcs, descriptors) && bare.Until == 0 &&
                Policy.Actions.All(a => bare.Modes[a.Key] == (a.Field ? Mode.Deny : Mode.Ask)),
                "project XML round trip retains descriptors only");
            Check(draft.Plcs.All(p => !text.Contains(p.PasswordBlob)) &&
                !new[] { sample, "PasswordBlob=", "Until=", "trial-download", "download-software", "Revision=" }
                    .Any(text.Contains), "no secrets or authorization in XML");
            Reject<InvalidDataException>(() => ProjectXml.Encode(new Policy()));
            Reject<InvalidDataException>(() => ProjectXml.Decode(Encoding.Unicode.GetBytes(text)));
            foreach (var invalid in new[] {
                text.Replace("Version=\"1\"", "Version=\"2\""),
                text.Replace("DefaultPlc=\"Local\"", "DefaultPlc=\"Missing\""),
                text.Replace("Name=\"Local\"", "Name=\"Wire\""),
                text.Replace("CpuType=\"CPU-A\"", ""),
                text.Replace("CpuType=\"CPU-A\"", "CpuType=\"A\" CpuType=\"B\""),
                text.Replace("Kind=\"Softbus\"", "Kind=\"2\""),
                text.Replace("Kind=\"Softbus\"", "Kind=\"Unknown\""),
                text.Replace("Number=\"3\"", "Number=\"-1\""),
                text.Replace("<Plc", "<Plc PasswordBlob=\"x\""),
                text.Replace("<OpennessDeskProject", "<OpennessDeskProject Until=\"1\""),
                text.Replace("</OpennessDeskProject>", "<Grant/></OpennessDeskProject>"),
                text.Replace("<OpennessDeskProject", "<!DOCTYPE OpennessDeskProject><OpennessDeskProject")
            }) Reject<InvalidDataException>(() => ProjectXml.Decode(Encoding.UTF8.GetBytes(invalid)));

            void RejectPart(string path, byte[] replacement)
            {
                string held = path + ".held";
                File.Move(path, held);
                try
                {
                    Reject<PolicyReadException>(() => store.Read());
                    File.WriteAllBytes(path, replacement);
                    Reject<PolicyReadException>(() => store.Read());
                }
                finally
                {
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(held, path);
                }
            }
            var corrupt = (byte[])passwordBytes.Clone();
            corrupt[corrupt.Length - 1] ^= 1;
            RejectPart(xml, Encoding.UTF8.GetBytes(text.Replace("192.0.2.32", "192.0.2.42")));
            RejectPart(passwords, corrupt);
            Check(store.Read().Revision == saved.Revision, "restoring the original parts restores the snapshot");
            byte[] grants = File.ReadAllBytes(file);
            var future = (byte[])grants.Clone();
            future["OpennessDesk/".Length] = (byte)'9';
            File.WriteAllBytes(file, future);
            try { store.ReadForEdit(); throw new Exception("unknown format was accepted"); }
            catch (PolicyReadException ex)
            {
                Check(ex.Step == PolicyStep.Integrity && !ex.CanReset, "unknown format cannot trigger legacy reset");
            }
            File.WriteAllBytes(file, grants);

            DateTime stamp = File.GetLastWriteTimeUtc(exe);
            File.WriteAllText(exe, "fixture B");
            File.SetLastWriteTimeUtc(exe, stamp);
            store = new PolicyStore(file, exe);
            var files = new[] { file, xml, passwords };
            var before = files.Select(f => (Paths.Hash(f), File.GetLastWriteTimeUtc(f))).ToArray();
            var review = store.Read();
            Check(review.FieldReview && review.Until == 0 && review.Revision != saved.Revision &&
                review.Project == draft.Project && review.SourceRoot == draft.SourceRoot &&
                review.PlcName == draft.PlcName && Panel.SamePlcs(review.Plcs, draft.Plcs) &&
                Policy.Actions.All(a => review.Modes[a.Key] == (a.Field || draft.Modes[a.Key] == Mode.Deny
                    ? Mode.Deny : Mode.Ask)), "new binary retains bindings but requires permission review");
            Check(store.Read().Revision == review.Revision &&
                files.Select(f => (Paths.Hash(f), File.GetLastWriteTimeUtc(f))).SequenceEqual(before),
                "review reads are stable and do not rewrite the snapshot");

            // A reviewed save changes the source root, so the old XML is still valid but belongs to another snapshot.
            var next = new Policy { Project = review.Project, SourceRoot = Path.Combine(root, "OtherInputs") };
            next.SetPlcs(review.Plcs.Select(x => x.Copy()).ToArray(), review.PlcName);
            next.Modes["download-software"] = Mode.Ask;
            Reject<PolicyReadException>(() => store.Save(next, saved.Revision));
            var confirmed = store.Save(next, review.Revision);
            var reopened = new PolicyStore(file, exe).Read();
            Check(!reopened.FieldReview && reopened.Revision == confirmed.Revision && reopened.Revision != review.Revision &&
                reopened.SourceRoot == next.SourceRoot && reopened.Modes["download-software"] == Mode.Ask &&
                Panel.SamePlcs(reopened.Plcs, next.Plcs), "reviewed settings take effect after reopening");
            string NewPart(string pattern, byte[] prior) => Directory.GetFiles(root, pattern)
                .Single(path => !File.ReadAllBytes(path).SequenceEqual(prior));
            RejectPart(NewPart("project-*.xml", projectBytes), projectBytes);
            RejectPart(NewPart("passwords-*.bin", passwordBytes), passwordBytes);
        }
    }
}
