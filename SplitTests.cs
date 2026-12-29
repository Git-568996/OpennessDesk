using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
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
            draft.Modes["hardware"] = draft.Modes["program"] = Mode.Allow;
            draft.Modes["deploy"] = draft.Modes["sim-hardware"] = Mode.Ask;
            draft.Modes["sim-program"] = draft.Modes["sim-deploy"] = Mode.Allow;
            draft.Modes["physical-program"] = Mode.Ask;
            draft.Modes["physical-deploy"] = Mode.Allow;
            var saved = store.Save(draft, Policy.NoFile);
            string xml = Directory.GetFiles(root, "project-*.xml").Single();
            string passwords = Directory.GetFiles(root, "passwords-*.bin").Single();
            byte[] projectBytes = File.ReadAllBytes(xml), passwordBytes = File.ReadAllBytes(passwords);
            var loaded = new PolicyStore(file, exe).Read();
            Check(saved.Revision != Policy.NoFile && loaded.Revision == saved.Revision && !loaded.FieldReview &&
                loaded.Until == draft.Until && Policy.Actions.All(a => loaded.Modes[a.Key] == draft.Modes[a.Key]) &&
                Panel.SamePlcs(loaded.Plcs, draft.Plcs), "split snapshot retains grants and target credentials");
            Check(loaded.Plcs.All(x => x.WebBlob == ""), "old download vault provides no Web login");
            Reject<InvalidDataException>(() => WebCredential.Open(loaded.ForPlc("Wire")));

            string text = new UTF8Encoding(false, true).GetString(projectBytes);
            var bare = ProjectXml.Decode(projectBytes);
            Check(bare.Project == draft.Project && bare.SourceRoot == draft.SourceRoot && bare.PlcName == "Local" &&
                Panel.SamePlcs(bare.Plcs, descriptors) && bare.Until == 0 &&
                bare.Modes.Values.All(mode => mode == Mode.Deny),
                "project XML round trip retains descriptors only");
            Check(draft.Plcs.All(p => !text.Contains(p.PasswordBlob)) &&
                !new[] { sample, "PasswordBlob=", "Until=", "hardware=", "program=", "deploy=", "Revision=" }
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
                text.Replace("<Plc", "<Plc WebBlob=\"x\""),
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
            string priorFile = Path.Combine(root, "prior-grants.bin");
            var oldStore = new PolicyStore(priorFile, exe);
            void RejectHeader(byte[] input, int index, char replacement)
            {
                var invalid = (byte[])input.Clone();
                invalid[index] = (byte)replacement;
                File.WriteAllBytes(priorFile, invalid);
                try { oldStore.ReadForEdit(); throw new Exception("unknown format was accepted"); }
                catch (PolicyReadException ex)
                {
                    Check(ex.Step == PolicyStep.Integrity && !ex.CanReset, "broken split header cannot trigger legacy reset");
                }
            }
            RejectHeader(grants, "OpennessDesk/".Length, 'X');
            RejectHeader(grants, "OpennessDesk/1".Length, '3');
            RejectHeader(grants, "OpennessDesk/1".Length, '1');
            RejectHeader(grants, "OpennessDesk/1".Length, '0');
            RejectHeader(grants, 0, 'X');
            RejectHeader(grants, 5, 'X');

            // Construct the previous releases' split grants independently. A normal
            // CLI read must not migrate it, even if the EXE fingerprint matches.
            string Digest(byte[] bytes)
            {
                using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(bytes));
            }
            string identity = "OpennessDesk/v1\n" + exe + "\n" + Paths.Hash(exe) + "\n" + File.GetLastWriteTimeUtc(exe).Ticks;
            string v7 = string.Join("\n", saved.Generation, Digest(projectBytes), Digest(passwordBytes),
                Digest(Encoding.UTF8.GetBytes(identity)), "12345678", "confirmed", "status=Allow", "export=Ask",
                "archive=Allow", "trial=Allow", "compile=Allow", "apply=Allow", "download-changes=Ask",
                "download-software=Allow", "download-all=Deny", "trial-download=Allow", "stop=Ask", "start=Allow");
            byte[] Pack(string content, string version) => Encoding.UTF8.GetBytes(version).Concat(
                ProtectedData.Protect(Encoding.UTF8.GetBytes(content),
                    Encoding.UTF8.GetBytes(version + exe.ToUpperInvariant() + "\npermissions"),
                    DataProtectionScope.CurrentUser)).ToArray();
            const string version7 = "OpennessDesk/7\n", version8 = "OpennessDesk/8\n", version9 = "OpennessDesk/9\n",
                version10 = "OpennessDesk/10\n", version11 = "OpennessDesk/11\n", currentVersion = "OpennessDesk/12\n";
            string v8 = v7.Replace("compile=", "retire=Ask\ncompile=");
            string v9 = v8.Replace("compile=", "cleanup=Ask\npwm-apply=Ask\ncompile=");
            string v10 = v7.Replace("compile=Allow\napply=Allow",
                "copy-edit=Allow\ncompile=Allow\ncode-edit=Allow\nconfigure=Ask");
            string v11 = v10.Replace("configure=Ask", "configure=Allow\nsave=Allow") +
                "\nsim-download=Allow\nsim-stop=Deny\nsim-start=Ask";
            string v12 = string.Join("\n", v7.Split('\n').Take(6)) +
                "\nhardware=Allow\nprogram=Ask\ndeploy=Deny\nsim-hardware=Deny\nsim-program=Allow\nsim-deploy=Ask" +
                "\nphysical-hardware=Ask\nphysical-program=Deny\nphysical-deploy=Allow";
            File.WriteAllBytes(priorFile, Pack(v12, currentVersion));
            var current = oldStore.Read();
            Check(!current.NeedsUpgrade && !current.FieldReview && current.Modes.Count == 9 &&
                current.Modes["hardware"] == Mode.Allow && current.Modes["program"] == Mode.Ask &&
                current.Modes["deploy"] == Mode.Deny && current.Modes["sim-hardware"] == Mode.Deny &&
                current.Modes["sim-program"] == Mode.Allow && current.Modes["sim-deploy"] == Mode.Ask &&
                current.Modes["physical-hardware"] == Mode.Ask && current.Modes["physical-program"] == Mode.Deny &&
                current.Modes["physical-deploy"] == Mode.Allow,
                "v12 persists three independent permissions for each target");
            foreach (var invalid in new[] { Pack(v8, version7), Pack(v7, version8), Pack(v9, version8),
                Pack(v8, version9), Pack(v9.Replace("cleanup=Ask", "cleanup=Allow"), version9),
                Pack(v9.Replace("pwm-apply=Ask", "pwm-apply=Allow"), version9),
                Pack(v9.Replace("apply=Allow", "code-edit=Allow"), version9),
                Pack(v9.Replace("apply=Allow", "apply=Invalid"), version9),
                Pack(v9, currentVersion), Pack(v10, version9), Pack(v8, currentVersion),
                Pack(v10, currentVersion), Pack(v11, version10),
                Pack(v10.Replace("copy-edit=Allow", "retire=Ask"), version10),
                Pack(v10.Replace("code-edit=Allow", "apply=Allow"), version10),
                Pack(v10.Replace("configure=Ask", "configure=Allow"), version10),
                Pack(v11.Replace("save=Allow", "code-edit=Allow"), version11),
                Pack(v11.Replace("sim-stop=Deny", "stop=Deny"), version11),
                Pack(v11.Replace("sim-start=Ask", "sim-start=Unknown"), version11),
                Pack(v11, currentVersion), Pack(v12, version11),
                Pack(v12.Replace("sim-program=Allow", "program=Allow"), currentVersion),
                Pack(v12.Replace("physical-deploy=Allow", "physical-deploy=Unknown"), currentVersion) })
            {
                File.WriteAllBytes(priorFile, invalid);
                Reject<PolicyReadException>(() => oldStore.Read());
            }
            foreach (var version in new[] { version7, version8, version9, version10, version11 })
            {
                var oldGrants = Pack(version == version7 ? v7 : version == version8 ? v8 :
                    version == version9 ? v9 : version == version10 ? v10 : v11, version);
                RejectHeader(oldGrants, "OpennessDesk/".Length, '6');
                RejectHeader(oldGrants, 0, 'X');
                File.WriteAllBytes(priorFile, oldGrants);
                var old = oldStore.Read();
                Check(old.NeedsUpgrade && old.FieldReview && old.Until == 0 &&
                    old.Modes.Count == 9 && old.Modes.Values.All(mode => mode == Mode.Deny) &&
                    File.ReadAllBytes(priorFile).SequenceEqual(oldGrants),
                    "prior split read holds grants for review without writing " + version);
                var upgraded = oldStore.Migrate(oldStore.ReadForEdit());
                Check(!upgraded.NeedsUpgrade && upgraded.FieldReview && upgraded.Generation == saved.Generation &&
                    upgraded.Modes.Values.All(mode => mode == Mode.Deny) && Panel.SamePlcs(upgraded.Plcs, saved.Plcs) &&
                    File.ReadAllBytes(priorFile).Take(currentVersion.Length).SequenceEqual(Encoding.UTF8.GetBytes(currentVersion)) &&
                    File.ReadAllBytes(xml).SequenceEqual(projectBytes) && File.ReadAllBytes(passwords).SequenceEqual(passwordBytes),
                    "migration disables new edit permissions while retaining project and credential files " + version);
            }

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
                review.Modes.Values.All(mode => mode == Mode.Deny), "new binary retains bindings but requires permission review");
            Check(store.Read().Revision == review.Revision &&
                files.Select(f => (Paths.Hash(f), File.GetLastWriteTimeUtc(f))).SequenceEqual(before),
                "review reads are stable and do not rewrite the snapshot");

            // A reviewed save changes the source root, so the old XML is still valid but belongs to another snapshot.
            var next = new Policy { Project = review.Project, SourceRoot = Path.Combine(root, "OtherInputs") };
            next.SetPlcs(review.Plcs.Select(x => x.Copy()).ToArray(), review.PlcName);
            next.Modes["sim-deploy"] = Mode.Ask;
            Reject<PolicyReadException>(() => store.Save(next, saved.Revision));
            var confirmed = store.Save(next, review.Revision);
            var reopened = new PolicyStore(file, exe).Read();
            Check(!reopened.FieldReview && reopened.Revision == confirmed.Revision && reopened.Revision != review.Revision &&
                reopened.SourceRoot == next.SourceRoot && reopened.Modes["sim-deploy"] == Mode.Ask &&
                Panel.SamePlcs(reopened.Plcs, next.Plcs), "reviewed settings take effect after reopening");
            string NewPart(string pattern, byte[] prior) => Directory.GetFiles(root, pattern)
                .Single(path => !File.ReadAllBytes(path).SequenceEqual(prior));
            RejectPart(NewPart("project-*.xml", projectBytes), projectBytes);
            RejectPart(NewPart("passwords-*.bin", passwordBytes), passwordBytes);
            CheckWebVault(store, reopened, root, exe);
            CheckWebCertificateFile(root);
        }

        private static void CheckWebVault(PolicyStore store, Policy p, string root, string exe)
        {
            string username = Guid.NewGuid().ToString("N"), password = Guid.NewGuid().ToString("N");
            string pin = new string('B', 64);
            var wire = p.ForPlc("Wire");
            var simulated = p.ForPlc("Virtual");
            wire.WebBlob = WebCredential.Seal(wire, username, password, pin);
            simulated.WebBlob = WebCredential.Seal(simulated, "simulation", "test-only", new string('C', 64));
            p.Modes["physical-deploy"] = Mode.Allow;
            p.Modes["sim-deploy"] = Mode.Ask;
            var saved = store.Save(p, p.Revision);
            var reopened = store.Read();
            Check(!reopened.FieldReview && !reopened.NeedsUpgrade &&
                reopened.Modes["physical-deploy"] == Mode.Allow && reopened.Modes["sim-deploy"] == Mode.Ask &&
                Panel.SamePlcs(p.Plcs, reopened.Plcs) && reopened.ForPlc("Local").WebBlob.Length == 0,
                "paired vault keeps independent credentials without forcing a new permission review");
            Check(WebCredential.Open(reopened.ForPlc("Wire")).User == username &&
                WebCredential.Open(reopened.ForPlc("Wire")).Password == password &&
                WebCredential.Open(reopened.ForPlc("Virtual")).User == "simulation",
                "physical and TCP/IP simulation login follow the PLC selection");
            string xml = File.ReadAllText(Path.Combine(root, "project-" + saved.Generation + ".xml"));
            Check(!new[] { username, password, pin, wire.WebBlob, simulated.WebBlob }.Any(xml.Contains),
                "neither Web values nor Web envelopes in project XML");
            string vault = Path.Combine(root, "passwords-" + saved.Generation + ".bin");
            var bytes = File.ReadAllBytes(vault);
            File.WriteAllText(exe, "fixture C");
            var migrated = store.Migrate(store.ReadForEdit());
            Check(migrated.FieldReview && migrated.Modes.Values.All(m => m == Mode.Deny) &&
                File.ReadAllBytes(vault).SequenceEqual(bytes) && Panel.SamePlcs(p.Plcs, migrated.Plcs) &&
                WebCredential.Open(migrated.ForPlc("Wire")).Fingerprint == pin,
                "a new binary requires review and preserves both envelopes without re-encryption");
            var reviewed = Policy.Decode(migrated.Encode());
            reviewed.Modes["physical-deploy"] = Mode.Allow;
            reviewed.ForPlc("Wire").WebBlob = "";
            var cleared = store.Save(reviewed, migrated.Revision);
            Check(!store.Read().FieldReview && cleared.ForPlc("Wire").WebBlob == "" &&
                cleared.ForPlc("Wire").PasswordBlob == wire.PasswordBlob &&
                cleared.ForPlc("Virtual").WebBlob == simulated.WebBlob &&
                cleared.Modes["physical-deploy"] == Mode.Allow, "clearing just one Web login preserves download and other PLC");
            cleared.ForPlc("Virtual").WebBlob = "";
            var downloadOnly = store.Save(cleared, cleared.Revision);
            Check(downloadOnly.Plcs.All(x => x.WebBlob == "" && x.PasswordBlob.Length > 0),
                "removing the last Web login retains the original download-only vault");
        }
    }
}
