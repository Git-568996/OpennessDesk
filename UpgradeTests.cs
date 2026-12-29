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
                try { new PolicyStore(path, image).Read(phase); }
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

            var empty = new PolicyStore(file, exe).Read();
            Check(empty.Project == "" && empty.Plcs.Length == 0 && !File.Exists(file), "first read has no side effects");
            Check(Program.PermissionStatus(empty).Contains("Policy=Missing"), "no permissions file explicitly reported");
            new PolicyStore(file, exe).CheckSaveBase(empty.Revision, null);
            Failure(PolicyPhase.Recheck, PolicyStep.Missing, file, exe);
            Failure(PolicyPhase.AfterSave, PolicyStep.Missing, file, exe);
            var blob = Protect(v5);
            File.WriteAllBytes(file, blob);
            var read = new PolicyStore(file, exe).Read();
            new PolicyStore(file, exe).CheckSaveBase(read.Revision, null);
            Reject<PolicyReadException>(() => new PolicyStore(file, exe).CheckSaveBase(empty.Revision, null));
            Check(Program.PermissionStatus(read).Contains("Policy=Readable"), "readable policy distinct from allow list");
            Check(read.Project == original.Project && read.SourceRoot == original.SourceRoot &&
                read.PlcName == original.PlcName && Panel.SamePlcs(original.Plcs, read.Plcs) &&
                read.Plcs.All(x => x.WebBlob == ""),
                "legacy project, default, three target bindings and encrypted credentials");
            string v6 = v5.Replace("OpennessDesk/5", "OpennessDesk/6").Replace("\nstop=", "\ntrial-download=Deny\nstop=");
            var decoded = Policy.Decode(Encoding.UTF8.GetBytes(v5));
            string v8 = v6.Replace("OpennessDesk/6", "OpennessDesk/8").Replace("\ncompile=", "\nretire=Deny\ncompile=");
            string v9 = v8.Replace("OpennessDesk/8", "OpennessDesk/9")
                .Replace("\ncompile=", "\ncleanup=Deny\npwm-apply=Deny\ncompile=");
            string v10 = v6.Replace("OpennessDesk/6", "OpennessDesk/10").Replace("\ncompile=Deny\napply=Ask",
                "\ncopy-edit=Deny\ncompile=Deny\ncode-edit=Deny\nconfigure=Deny");
            string v11 = v10.Replace("OpennessDesk/10", "OpennessDesk/11").Replace("\nconfigure=Deny",
                "\nconfigure=Deny\nsave=Deny").Replace("\nstart=Allow", "\nstart=Allow\nsim-download=Deny\nsim-stop=Deny\nsim-start=Deny");
            string[] editKeys = { "hardware", "program", "deploy", "sim-hardware", "sim-program", "sim-deploy",
                "physical-hardware", "physical-program", "physical-deploy" };
            string v12 = string.Join("\n", new[] { "OpennessDesk/12", original.Project, original.SourceRoot, "Local", "0" }
                .Concat(editKeys.Select(key => key + "=Deny")).Concat(v5.Split('\n').Skip(16)));
            Check(Encoding.UTF8.GetString(decoded.Encode()) == v12, "all legacy grants reset before review");
            foreach (string previous in new[] { v5, v6, v8.Replace("retire=Deny", "retire=Ask"),
                v9.Replace("retire=Deny", "retire=Ask").Replace("cleanup=Deny", "cleanup=Ask")
                    .Replace("pwm-apply=Deny", "pwm-apply=Ask").Replace("\napply=Ask", "\napply=Allow"),
                v10.Replace("copy-edit=Deny", "copy-edit=Allow").Replace("code-edit=Deny", "code-edit=Allow")
                    .Replace("configure=Deny", "configure=Ask"), v11.Replace("=Deny", "=Allow") })
            {
                var previousPolicy = Policy.Decode(Encoding.UTF8.GetBytes(previous));
                Check(editKeys.All(k => previousPolicy.Modes[k] == Mode.Deny) &&
                    Encoding.UTF8.GetString(previousPolicy.Encode()) == v12 && previousPolicy.FieldReview,
                    "old and per-command permissions do not authorize any new category");
                foreach (string key in editKeys)
                    Reject<InvalidDataException>(() => Policy.Decode(Encoding.UTF8.GetBytes(
                        previous.Replace("\ncompile=", "\n" + key + "=Ask\ncompile="))));
            }
            foreach (string key in new[] { "cleanup", "pwm-apply" })
            {
                Reject<InvalidDataException>(() => Policy.Decode(Encoding.UTF8.GetBytes(
                    v9.Replace(key + "=Deny", key + "=Allow"))));
                Reject<InvalidDataException>(() => Policy.Decode(Encoding.UTF8.GetBytes(
                    v8.Replace("\ncompile=", "\n" + key + "=Ask\ncompile="))));
            }
            Reject<InvalidDataException>(() => Policy.Decode(Encoding.UTF8.GetBytes(
                v10.Replace("configure=Deny", "configure=Allow"))));
            Reject<InvalidDataException>(() => Policy.Decode(Encoding.UTF8.GetBytes(
                v10.Replace("code-edit=Deny", "apply=Ask"))));
            Reject<InvalidDataException>(() => Policy.Decode(Encoding.UTF8.GetBytes(
                v6.Replace("\ncompile=", "\nretire=Allow\ncompile="))));
            Check(decoded.Until == 0 && Policy.Actions.All(a => decoded.Effective(a, 0) == Mode.Deny),
                "neither old expiry nor grants survive a permission model change");
            Check(read.FieldReview && read.NeedsUpgrade && read.Until == 0 &&
                read.Modes.Values.All(mode => mode == Mode.Deny), "legacy grants held for review");
            string current = Path.Combine(root, "current.dat");
            File.WriteAllBytes(current, Protect(v6));
            Check(new PolicyStore(current, exe).Read(PolicyPhase.AfterSave).Encode().SequenceEqual(read.Encode()),
                "current protected layout preserves migrated settings");
            Reject<PolicyReadException>(() => new PolicyStore(current, exe).CheckSaveBase(read.Revision, null));
            Reject<PolicyReadException>(() => new PolicyStore(bad, exe).CheckSaveBase(read.Revision, null));

            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
                Failure(PolicyPhase.Initial, PolicyStep.Read, file, exe);
            Failure(PolicyPhase.Initial, PolicyStep.Identity, file, moved);
            File.WriteAllBytes(bad, new byte[] { 1, 2, 3 });
            Failure(PolicyPhase.Initial, PolicyStep.Integrity, bad, exe);
            File.WriteAllBytes(bad, Protect(v5).Take(48).ToArray());
            Failure(PolicyPhase.Initial, PolicyStep.Unprotect, bad, exe);
            File.WriteAllBytes(bad, Protect(v6.Replace("export=Ask", "export=SensitiveInvalidMode")));
            var afterSave = Failure(PolicyPhase.AfterSave, PolicyStep.Decode, bad, exe);
            Check(afterSave.Message.Contains("已写入") && afterSave.Message.Contains("勿重复保存"),
                "post-save failure does not suggest a failed write");
            var invalid = Failure(PolicyPhase.Initial, PolicyStep.Decode, bad, exe);
            new PolicyStore(bad, exe).CheckSaveBase(empty.Revision, invalid);
            File.WriteAllBytes(bad, Protect(v6.Replace("export=Ask", "export=2")));
            Reject<PolicyReadException>(() => new PolicyStore(bad, exe).CheckSaveBase(empty.Revision, invalid));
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
            new PolicyStore(file, exe).CheckSaveBase(empty.Revision, unreadable);
            Reject<PolicyReadException>(() => new PolicyStore(current, exe).CheckSaveBase(empty.Revision, unreadable));
            var reset = new Policy { Project = original.Project };
            reset.SetPlcs(original.Plcs.Select(x => new PlcInfo(x.Name, x.CpuType)).ToArray(), original.PlcName);
            Check(reset.Plcs.All(p => !p.HasTarget && p.PasswordBlob == "") && reset.Until == 0 &&
                reset.Modes.Values.All(mode => mode == Mode.Deny),
                "reselecting the same names does not restore grants or credentials");
            File.WriteAllText(exe, "version A");
            File.SetLastWriteTimeUtc(exe, stamp);
            Reject<PolicyReadException>(() => new PolicyStore(file, exe).CheckSaveBase(empty.Revision, unreadable));
            var restored = new PolicyStore(file, exe).Read(PolicyPhase.Recheck);
            Check(restored.Revision == read.Revision && restored.Encode().SequenceEqual(read.Encode()) &&
                File.ReadAllBytes(file).SequenceEqual(blob), "original identity reads untouched old package");

            // An ordinary CLI read must never convert a legacy package, even when readable.
            var store = new PolicyStore(file, exe);
            Check(!Directory.EnumerateFiles(root, "*.xml").Any(), "legacy inspection is read only");
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                Reject<PolicyReadException>(() => store.Migrate(store.ReadForEdit()));
            Check(File.ReadAllBytes(file).SequenceEqual(blob) && !Directory.EnumerateFiles(root, "*.xml").Any() &&
                !Directory.EnumerateFiles(root, "*.tmp").Any() && !Directory.EnumerateFiles(root, "passwords-*.bin").Any(),
                "blocked migration retains legacy data without plaintext leftovers");
            var migrated = store.Migrate(store.ReadForEdit());
            Check(migrated.FieldReview && !migrated.NeedsUpgrade && migrated.Generation != null &&
                migrated.Encode().SequenceEqual(read.Encode()) && store.Read().Revision == migrated.Revision &&
                File.ReadAllBytes(Path.Combine(root, "legacy-" + migrated.Generation + ".bak")).SequenceEqual(blob),
                "v5 migration splits storage and retains an encrypted rollback copy");
            Reject<PolicyReadException>(() => store.Migrate(read));
            Reject<InvalidOperationException>(() => store.Migrate(migrated));
            Reject<UnauthorizedAccessException>(() => new Request(new[] { "download-software", "--start" })
                .NeedsConfirmation(store.Read(), 1));

            var v4File = Path.Combine(root, "earlier.dat");
            var v4 = v5.Split('\n').Take(5 + 11).ToArray();
            v4[0] = "OpennessDesk/4";
            v4[3] = "Virtual";
            var targets = original.Plcs.Take(2).SelectMany(x => new[] {
                x.Name, x.CpuType, x.Adapter, x.Number.ToString(), x.IP, x.Mac, "unsupported-old-password"
            });
            File.WriteAllBytes(v4File, Protect(string.Join("\n", v4.Concat(targets))));
            var earlier = new PolicyStore(v4File, exe);
            var imported = earlier.Migrate(earlier.ReadForEdit());
            Check(imported.Project == original.Project && imported.SourceRoot == original.SourceRoot &&
                imported.PlcName == "Virtual" && imported.Kind == BindingKind.TcpIp &&
                imported.ForPlc("Wired").Kind == BindingKind.Physical && imported.Plcs.All(x => x.PasswordBlob.Length == 0) &&
                imported.FieldReview && imported.Until == 0 && editKeys.All(k => imported.Modes[k] == Mode.Deny),
                "v4 retains legacy network bindings, drops unscoped credentials and denies new edit categories");

            // Imitate the previous updater's backup with the build output (metadata only).
            // Never launch the fixture, or inspect any installed application.
            var old = Path.Combine(Directory.GetParent(root).Parent.FullName, "OpennessDesk.exe");
            File.Copy(old, exe, true);
            var packed = Protect(v6);
            File.WriteAllBytes(current, packed);
            string backup = Path.Combine(root, "OpennessDesk-v" + Program.Version + "-" + Guid.NewGuid().ToString("N") + ".bak");
            string wrong = Path.Combine(root, "OpennessDesk-v0.0.1-" + Guid.NewGuid().ToString("N") + ".bak");
            var nextImage = Path.Combine(root, "replacement.tmp");
            File.WriteAllText(nextImage, "version C");
            File.Replace(nextImage, exe, wrong);
            DateTime versionC = File.GetLastWriteTimeUtc(exe);
            var upgrade = new PolicyStore(current, exe);
            Reject<PolicyReadException>(() => upgrade.ReadForEdit());
            Check(File.ReadAllBytes(current).SequenceEqual(packed), "wrong backup version cannot migrate or overwrite");
            File.Move(wrong, backup);
            Failure(PolicyPhase.Initial, PolicyStep.Unprotect, current, exe);
            var pending = upgrade.ReadForEdit();
            Check(pending.NeedsUpgrade && pending.FieldReview && File.ReadAllBytes(current).SequenceEqual(packed),
                "backup assists validated settings import only");
            var converted = upgrade.Migrate(pending);
            Check(converted.FieldReview && converted.Project == original.Project && converted.SourceRoot == original.SourceRoot &&
                converted.PlcName == original.PlcName && Panel.SamePlcs(converted.Plcs, original.Plcs) &&
                converted.Until == 0 && Policy.Actions.Where(a => a.Field).All(a => converted.Modes[a.Key] == Mode.Deny),
                "v6 backup migration retains all targets and encrypted credentials without field grants");
            var approved = Policy.Decode(converted.Encode());
            approved.Modes["physical-deploy"] = approved.Modes["sim-deploy"] = approved.Modes["program"] = Mode.Allow;
            var allowed = upgrade.Save(approved, converted.Revision);
            File.WriteAllText(exe, "version D");
            var reviewed = upgrade.Migrate(upgrade.ReadForEdit());
            Check(reviewed.FieldReview && reviewed.Generation == allowed.Generation &&
                Panel.SamePlcs(reviewed.Plcs, original.Plcs), "subsequent upgrade reuses verified project and vault");
            File.WriteAllText(exe, "version C");
            File.SetLastWriteTimeUtc(exe, versionC);
            Check(upgrade.Read().Modes.Values.All(mode => mode == Mode.Deny), "prior grants cannot reappear on rollback");
        }
    }
}
