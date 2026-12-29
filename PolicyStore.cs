using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OpennessDesk
{
    // The protected permissions file is the commit point. Only its authenticated
    // generation can select the immutable project XML and password envelopes.
    internal sealed class PolicyStore
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private const string V7 = "OpennessDesk/7\n", V8 = "OpennessDesk/8\n", V9 = "OpennessDesk/9\n",
            V10 = "OpennessDesk/10\n", V11 = "OpennessDesk/11\n", Current = Policy.Format + "\n";
        private static readonly byte[] Header = Utf8.GetBytes(Current);
        private static readonly byte[] Prefix = Utf8.GetBytes("OpennessDesk/");
        private static readonly string[] Formats = { Current, V11, V10, V9, V8, V7 };
        private readonly string file, exe, home;

        internal PolicyStore(string file, string exe)
        {
            this.file = file;
            this.exe = exe;
            home = Path.GetDirectoryName(file);
        }

        private string Project(string id) => Path.Combine(home, "project-" + id + ".xml");
        private string Passwords(string id) => Path.Combine(home, "passwords-" + id + ".bin");
        // Both vault layouts keep the existing DPAPI scope. Migrating grants leaves the vault untouched.
        private byte[] Scope(string purpose, string format) => Utf8.GetBytes(format + exe.ToUpperInvariant() + "\n" + purpose);

        // The old writer bound a package to the installed path, bytes and last write time.
        // A backup retains the image but was originally installed at 'exe'.
        private byte[] Identity(string image) => Utf8.GetBytes("OpennessDesk/v1\n" + exe + "\n" +
            Paths.Hash(image) + "\n" + File.GetLastWriteTimeUtc(image).Ticks);

        private static string Digest(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(bytes));
        }

        private static void Require(bool ok)
        {
            if (!ok) throw new InvalidDataException("配置文件校验失败。");
        }

        private static byte[] Load(string path)
        {
            Paths.RejectLink(path);
            return File.ReadAllBytes(path);
        }

        private static bool StorageError(Exception e) =>
            e is IOException || e is UnauthorizedAccessException || e is System.Security.SecurityException ||
            e is CryptographicException || e is InvalidDataException || e is ArgumentException ||
            e is OverflowException || e is FormatException || e is NotSupportedException;

        // Only the interactive settings entry point may import an older installation.
        // Never load code from backups, accept an arbitrary backup path or reuse old grants.
        private byte[] LegacyData(byte[] blob, byte[] identity, bool allowBackup)
        {
            try { return ProtectedData.Unprotect(blob, identity, DataProtectionScope.CurrentUser); }
            catch (CryptographicException) when (allowBackup)
            {
                foreach (string image in Directory.EnumerateFiles(home, "OpennessDesk-v*.bak"))
                {
                    var match = Regex.Match(Path.GetFileName(image),
                        @"\AOpennessDesk-v([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})-[0-9a-f]{32}\.bak\z");
                    if (!match.Success) continue;
                    try
                    {
                        Paths.RejectLink(image);
                        using (File.Open(image, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            var name = AssemblyName.GetAssemblyName(image);
                            if (name.Name != "OpennessDesk" || name.ProcessorArchitecture != ProcessorArchitecture.Amd64 ||
                                name.Version.Revision != 0 || name.Version.ToString(3) != match.Groups[1].Value) continue;
                            return ProtectedData.Unprotect(blob, Identity(image), DataProtectionScope.CurrentUser);
                        }
                    }
                    catch (Exception ex) when (ex is BadImageFormatException || StorageError(ex)) { }
                }
                throw;
            }
        }

        internal Policy ReadForEdit() => Read(PolicyPhase.Initial, true);

        internal Policy Read(PolicyPhase phase = PolicyPhase.Initial) => Read(phase, false);

        private Policy Read(PolicyPhase phase, bool allowBackup)
        {
            var step = PolicyStep.Read;
            string revision = null;
            try
            {
                var bytes = Load(file);
                step = PolicyStep.Identity;
                var identity = Identity(exe);
                string fingerprint = Digest(identity);
                revision = Digest(bytes) + "." + fingerprint;
                Policy p;
                step = PolicyStep.Integrity;
                Require(bytes.Length > Header.Length);
                string format = Formats.FirstOrDefault(v => bytes.Take(v.Length).SequenceEqual(Utf8.GetBytes(v)));
                if (format != null)
                {
                    p = ReadSplit(bytes, fingerprint, format);
                }
                else
                {
                    // Version numbers have variable width. An unknown version
                    // or a single damaged prefix byte must never offer a reset.
                    Require(bytes.Take(Prefix.Length).Where((b, i) => b != Prefix[i]).Count() > 1);
                    step = PolicyStep.Unprotect;
                    var data = LegacyData(bytes, identity, allowBackup);
                    step = PolicyStep.Decode;
                    p = Policy.Decode(data);
                    p.NeedsUpgrade = true;
                }
                if (p.NeedsUpgrade) p.RequireReview();
                p.Revision = revision;
                return p;
            }
            catch (Exception ex) when (step == PolicyStep.Read &&
                (ex is FileNotFoundException || ex is DirectoryNotFoundException))
            {
                if (phase == PolicyPhase.Initial || phase == PolicyPhase.BeforeSave) return new Policy();
                throw new PolicyReadException(phase, PolicyStep.Missing);
            }
            catch (Exception ex) when (StorageError(ex))
            {
                throw new PolicyReadException(phase, step, revision);
            }
        }

        private Policy ReadSplit(byte[] bytes, string fingerprint, string format = Current)
        {
            Require(Formats.Contains(format) && bytes.Take(format.Length).SequenceEqual(Utf8.GetBytes(format)));
            byte[] grants = ProtectedData.Unprotect(bytes.Skip(format.Length).ToArray(),
                Scope("permissions", format), DataProtectionScope.CurrentUser);
            var lines = Utf8.GetString(grants).Split('\n');
            const int offset = 6;
            var actions = format == V7 ? Policy.BeforeRetire : format == V8 ? Policy.V8Actions :
                format == V9 ? Policy.V9Actions : format == V10 ? Policy.V10Actions :
                format == V11 ? Policy.V11Actions : Policy.Actions;
            Require(lines.Length == offset + actions.Length && Regex.IsMatch(lines[0], @"\A[0-9a-f]{32}\z"));
            string id = lines[0];
            var project = Load(Project(id));
            var passwords = Load(Passwords(id));
            Require(Digest(project) == lines[1] && Digest(passwords) == lines[2]);
            var policy = ProjectXml.Decode(project);
            var envelopes = ProtectedData.Unprotect(passwords, Scope("passwords\n" + id + "\n" + lines[1], V7),
                DataProtectionScope.CurrentUser);
            var values = Utf8.GetString(envelopes).Split('\n');
            bool paired = values[0] == "PLC-access/v3";
            Require((paired ? format == Current : values[0] == "PLC-access/v2") &&
                values.Length == policy.Plcs.Length * (paired ? 2 : 1) + 1);
            int index = 1;
            foreach (var plc in policy.Plcs)
            {
                plc.PasswordBlob = values[index++];
                if (paired) plc.WebBlob = values[index++];
            }

            policy.Generation = id;
            policy.NeedsUpgrade = format != Current || fingerprint != lines[3];
            policy.Until = long.Parse(lines[4], NumberStyles.None, CultureInfo.InvariantCulture);
            Require(lines[5] == "review" || lines[5] == "confirmed");
            policy.FieldReview = lines[5] == "review";
            policy.LoadModes(lines, offset, actions);
            policy.Validate();
            if (policy.FieldReview) policy.RequireReview();
            return policy;
        }

        // Never overwrite settings changed while the panel was open. In particular,
        // a reset prompt is invalid as soon as an unreadable legacy file recovers.
        internal Policy CheckSaveBase(string expected, PolicyReadException reset)
        {
            try
            {
                var active = Read(PolicyPhase.BeforeSave, true);
                if (reset == null && active.Revision == expected) return active;
            }
            catch (PolicyReadException ex) when (reset != null && reset.SameFailure(ex)) { return null; }
            throw new PolicyReadException(PolicyPhase.BeforeSave, PolicyStep.Changed);
        }

        // Only the interactive panel writes, under its existing settings mutex.
        // The upgrade path never accepts a caller-supplied draft or grants.
        internal Policy Migrate(Policy pending)
        {
            if (!pending.NeedsUpgrade) throw new InvalidOperationException("没有待迁移的设置。");
            return Commit(null, pending.Revision, null);
        }

        internal Policy Save(Policy draft, string expected, PolicyReadException reset = null)
        {
            if (draft == null || draft.FieldReview || draft.NeedsUpgrade)
                throw new InvalidOperationException("请先核对升级后的绑定和权限，再保存新设置。");
            return Commit(draft, expected, reset);
        }

        private static void Stage(string path, byte[] bytes, ref bool owned)
        {
            using (var stream = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }

        private static void RemovePart(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (StorageError(ex))
            {
                Console.Error.WriteLine("旧配置文件未清理，请留意本机配置目录的访问权限。");
            }
        }

        private Policy Commit(Policy draft, string expected, PolicyReadException reset)
        {
            var previous = CheckSaveBase(expected, reset);
            bool migration = draft == null;
            if (migration)
            {
                if (previous == null || !previous.NeedsUpgrade)
                    throw new PolicyReadException(PolicyPhase.BeforeSave, PolicyStep.Changed);
                draft = previous;
                draft.RequireReview();
            }
            // On later upgrades only the grants change. Keep the verified project
            // and password files as they are, including the original target bindings.
            bool reuse = migration && previous.Generation != null;
            string id = reuse ? previous.Generation : Guid.NewGuid().ToString("N");
            string project = Project(id), passwords = Passwords(id);
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string fingerprint;
            bool xmlOwned = false, passwordsOwned = false, tempOwned = false;
            byte[] bytes;
            try
            {
                fingerprint = Digest(Identity(exe));
                byte[] xml = reuse ? Load(project) : ProjectXml.Encode(draft);
                string hash = Digest(xml);
                byte[] vault;
                if (reuse) vault = Load(passwords);
                else
                {
                    // Copy only the existing target-bound DPAPI envelopes. No password
                    // is opened during serialization, migration or permission review.
                    var values = draft.Plcs.Any(plc => plc.WebBlob.Length != 0)
                        ? new[] { "PLC-access/v3" }.Concat(draft.Plcs.SelectMany(plc => new[] { plc.PasswordBlob, plc.WebBlob }))
                        : new[] { "PLC-access/v2" }.Concat(draft.Plcs.Select(plc => plc.PasswordBlob));
                    vault = ProtectedData.Protect(Utf8.GetBytes(string.Join("\n", values)),
                        Scope("passwords\n" + id + "\n" + hash, V7), DataProtectionScope.CurrentUser);
                    Stage(project, xml, ref xmlOwned);
                    Stage(passwords, vault, ref passwordsOwned);
                }
                var lines = new[] { id, hash, Digest(vault), fingerprint, draft.Until.ToString(CultureInfo.InvariantCulture),
                    draft.FieldReview ? "review" : "confirmed" }.Concat(Policy.Actions.Select(a => a.Key + "=" + draft.Modes[a.Key]));
                bytes = Header.Concat(ProtectedData.Protect(Utf8.GetBytes(string.Join("\n", lines)),
                    Scope("permissions", Current), DataProtectionScope.CurrentUser)).ToArray();
                Stage(temp, bytes, ref tempOwned);

                // Check the staged set before publishing it. Detect a concurrent
                // replacement of the old file, sidecars or program during the write.
                var staged = ReadSplit(Load(temp), fingerprint);
                Require(staged.Encode().SequenceEqual(draft.Encode()) && staged.FieldReview == draft.FieldReview);
                CheckSaveBase(expected, reset);
                if (Digest(Identity(exe)) != fingerprint)
                    throw new PolicyReadException(PolicyPhase.BeforeSave, PolicyStep.Changed);
                if (reset == null && expected == Policy.NoFile) File.Move(temp, file);
                else
                {
                    // Keep the original protected legacy package for manual recovery.
                    string archive = (migration && !reuse) || reset != null ?
                        Path.Combine(home, "legacy-" + id + ".bak") : null;
                    File.Replace(temp, file, archive);
                }
                xmlOwned = passwordsOwned = tempOwned = false;
            }
            catch (Exception ex) when (StorageError(ex))
            {
                throw new PolicyReadException(PolicyPhase.BeforeSave, PolicyStep.Write);
            }
            finally
            {
                if (tempOwned) RemovePart(temp);
                if (passwordsOwned) RemovePart(passwords);
                if (xmlOwned) RemovePart(project);
            }

            var saved = Read(PolicyPhase.AfterSave);
            if (saved.Revision != Digest(bytes) + "." + fingerprint)
                throw new PolicyReadException(PolicyPhase.AfterSave, PolicyStep.Changed);
            if (previous?.Generation != null && previous.Generation != id)
            {
                RemovePart(Project(previous.Generation));
                RemovePart(Passwords(previous.Generation));
            }
            return saved;
        }
    }
}
