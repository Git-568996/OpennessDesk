using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        private static void CheckUpgrade(string directory)
        {
            string root = Paths.NewFolder(directory, "upgrade-fixture").FullName;
            string exe = Path.Combine(root, "model.exe"), file = Path.Combine(root, "sample.dat");
            string moved = Path.Combine(root, "moved.exe"), bad = Path.Combine(root, "invalid.dat");
            var original = new Policy {
                Project = Path.Combine(root, "PrivateExample.ap21"), SourceRoot = Path.Combine(root, "SampleSources"),
                Until = 640000000000000000L
            };
            original.SetPlcs(new[] {
                new PlcInfo("Wired", "CPU-A") { Adapter = "Example NIC", Number = 4,
                    IP = "192.0.2.21", Mac = "02:00:00:00:00:21" },
                new PlcInfo("Virtual", "CPU-B") { Kind = BindingKind.TcpIp, Adapter = NetworkCard.VirtualEthernet,
                    IP = "192.0.2.22", Mac = "02:00:00:00:00:22" },
                new PlcInfo("Local", "CPU-C") { Kind = BindingKind.Softbus, InstanceName = "ExampleLab",
                    SimInterface = "X2", IP = "192.0.2.23" }
            }, "Local");
            foreach (var plc in original.Plcs)
                plc.PasswordBlob = PlcPassword.Seal(original.ForPlc(plc.Name), Guid.NewGuid().ToString("N"));

            // Freeze the v1.2.0 layout and additional entropy independently of the current writer.
            string v5 = string.Join("\n", "OpennessDesk/5", original.Project, original.SourceRoot, "Local",
                "640000000000000000", "status=Allow", "export=Ask", "archive=Allow", "trial=Allow",
                "compile=Deny", "apply=Ask", "download-changes=Ask", "download-software=Allow",
                "download-all=Deny", "stop=Ask", "start=Allow") +
                string.Concat(original.Plcs.Select(p => "\n" + string.Join("\n", p.Name, p.CpuType, p.Adapter,
                    p.Number.ToString(), p.IP, p.Mac, p.PasswordBlob, p.Kind.ToString(), p.InstanceName, p.SimInterface)));
            File.WriteAllText(exe, "version A");
            DateTime stamp = File.GetLastWriteTimeUtc(exe);
            byte[] Protect(string data) => ProtectedData.Protect(Encoding.UTF8.GetBytes(data),
                Encoding.UTF8.GetBytes("OpennessDesk/v1\n" + exe + "\n" + Paths.Hash(exe) + "\n" +
                    File.GetLastWriteTimeUtc(exe).Ticks), DataProtectionScope.CurrentUser);
            PolicyReadException Failure(PolicyPhase phase, PolicyStep step, string path, string image)
            {
                try { Policy.ReadFile(path, image, phase); }
                catch (PolicyReadException ex)
                {
                    Check(ex.Phase == phase && ex.Step == step, "policy failure " + phase + " / " + step);
                    Check(ex.Message.Contains(Program.Version) && ex.Message.Contains("doctor") &&
                        ex.Message.Contains("permissions") && !new[] { root, original.Project, original.SourceRoot,
                            original.IP, original.InstanceName, original.PasswordBlob, "SensitiveInvalidMode" }
                            .Any(ex.Message.Contains), "actionable sanitized diagnostics " + step);
                    Check(ex.CanReset == (phase == PolicyPhase.Initial &&
                        (step == PolicyStep.Unprotect || step == PolicyStep.Decode)), "only initial data failures offer reset");
                    return ex;
                }
                throw new Exception("Expected policy failure " + phase + " / " + step);
            }

            var empty = Policy.ReadFile(file, exe);
            Check(empty.Project == "" && empty.Plcs.Length == 0 && !File.Exists(file), "first read has no side effects");
            Check(Program.PermissionStatus(empty).Contains("Policy=Missing"), "no permissions file explicitly reported");
            Policy.CheckSaveBase(file, exe, empty.Revision, null);
            Failure(PolicyPhase.Recheck, PolicyStep.Missing, file, exe);
            Failure(PolicyPhase.AfterSave, PolicyStep.Missing, file, exe);
            var blob = Protect(v5);
            File.WriteAllBytes(file, blob);
            var read = Policy.ReadFile(file, exe);
            Policy.CheckSaveBase(file, exe, read.Revision, null);
            Reject<PolicyReadException>(() => Policy.CheckSaveBase(file, exe, empty.Revision, null));
            Check(Program.PermissionStatus(read).Contains("Policy=Readable"), "readable policy distinct from allow list");
            Check(read.Project == original.Project && read.SourceRoot == original.SourceRoot &&
                read.PlcName == original.PlcName && Panel.SamePlcs(original.Plcs, read.Plcs),
                "legacy project, default, three target bindings and encrypted credentials");
            string v6 = v5.Replace("OpennessDesk/5", "OpennessDesk/6").Replace("\nstop=", "\ntrial-download=Deny\nstop=");
            Check(Encoding.UTF8.GetString(read.Encode()) == v6, "only new grant added, denied by default");
            var software = Policy.Actions.Single(a => a.Key == "download-software");
            Check(read.Until == original.Until && read.Effective(software, read.Until - 1) == Mode.Allow &&
                read.Effective(software, read.Until) == Mode.Deny, "original expiry remains enforced");
            string current = Path.Combine(root, "current.dat");
            File.WriteAllBytes(current, Protect(v6));
            Check(Policy.ReadFile(current, exe, PolicyPhase.AfterSave).Encode().SequenceEqual(read.Encode()),
                "current protected layout preserves migrated settings");
            Reject<PolicyReadException>(() => Policy.CheckSaveBase(current, exe, read.Revision, null));
            Reject<PolicyReadException>(() => Policy.CheckSaveBase(bad, exe, read.Revision, null));

            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
                Failure(PolicyPhase.Initial, PolicyStep.Read, file, exe);
            Failure(PolicyPhase.Initial, PolicyStep.Identity, file, moved);
            File.WriteAllBytes(bad, new byte[] { 1, 2, 3 });
            Failure(PolicyPhase.Initial, PolicyStep.Unprotect, bad, exe);
            File.WriteAllBytes(bad, Protect(v6.Replace("export=Ask", "export=SensitiveInvalidMode")));
            var afterSave = Failure(PolicyPhase.AfterSave, PolicyStep.Decode, bad, exe);
            Check(afterSave.Message.Contains("已写入") && afterSave.Message.Contains("勿重复保存"),
                "post-save failure does not suggest a failed write");
            var invalid = Failure(PolicyPhase.Initial, PolicyStep.Decode, bad, exe);
            Policy.CheckSaveBase(bad, exe, empty.Revision, invalid);
            File.WriteAllBytes(bad, Protect(v6.Replace("export=Ask", "export=2")));
            Reject<PolicyReadException>(() => Policy.CheckSaveBase(bad, exe, empty.Revision, invalid));
            Failure(PolicyPhase.Initial, PolicyStep.Decode, bad, exe);

            File.Copy(exe, moved);
            File.SetLastWriteTimeUtc(moved, stamp);
            Failure(PolicyPhase.Initial, PolicyStep.Unprotect, file, moved);
            File.SetLastWriteTimeUtc(exe, stamp.AddMinutes(1));
            Failure(PolicyPhase.Recheck, PolicyStep.Unprotect, file, exe);
            File.WriteAllText(exe, "version B");
            File.SetLastWriteTimeUtc(exe, stamp);
            var unreadable = Failure(PolicyPhase.Initial, PolicyStep.Unprotect, file, exe);
            var prompt = Program.ResetPrompt(unreadable);
            Check(prompt.Contains("取消") && prompt.Contains("覆盖") && prompt.Contains(".bak") &&
                !prompt.Contains(read.Revision) && !prompt.Contains(original.InstanceName), "default draft warning");
            Policy.CheckSaveBase(file, exe, empty.Revision, unreadable);
            Reject<PolicyReadException>(() => Policy.CheckSaveBase(current, exe, empty.Revision, unreadable));
            var reset = new Policy { Project = original.Project };
            reset.SetPlcs(original.Plcs.Select(x => new PlcInfo(x.Name, x.CpuType)).ToArray(), original.PlcName);
            Check(reset.Plcs.All(p => !p.HasTarget && p.PasswordBlob == "") && reset.Until == 0 &&
                Policy.Actions.All(a => reset.Modes[a.Key] == (a.Field ? Mode.Deny : Mode.Ask)),
                "reselecting the same names does not restore grants or credentials");
            File.WriteAllText(exe, "version A");
            File.SetLastWriteTimeUtc(exe, stamp);
            Reject<PolicyReadException>(() => Policy.CheckSaveBase(file, exe, empty.Revision, unreadable));
            var restored = Policy.ReadFile(file, exe, PolicyPhase.Recheck);
            Check(restored.Revision == read.Revision && restored.Encode().SequenceEqual(read.Encode()) &&
                File.ReadAllBytes(file).SequenceEqual(blob), "original identity reads untouched old package");
        }
    }
}
