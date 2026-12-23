using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Siemens.Engineering.Download;
using Siemens.Engineering;
using Endpoint = OpennessDesk.Portal.Endpoint;

namespace OpennessDesk
{
    // Offline test entry point. Never call Policy.Read/Save, Request.Recheck or Imports.Apply here.
    internal static class Tests
    {
        private static int checks;

        private static void Check(bool passed, string label)
        {
            if (!passed) throw new Exception("FAIL " + label);
            checks++;
        }

        private static void Reject<T>(Action action, string label) where T : Exception
        {
            try { action(); }
            catch (T) { checks++; return; }
            throw new Exception("Unexpected acceptance: " + label);
        }

        private static Request Parse(params string[] args) => new Request(args);

        private static void CheckPasswordBinding(DirectoryInfo directory)
        {
            var p = new Policy { Project = Path.Combine(directory.FullName, "Example.ap21"), Adapter = "Example",
                CpuType = "Example CPU", IP = "192.0.2.25", Mac = "02-00-00-00-00-25" };
            string sample = Guid.NewGuid().ToString("N");
            p.PasswordBlob = PlcPassword.Seal(p, sample);
            Check(!System.Text.Encoding.UTF8.GetString(p.Encode()).Contains(sample), "no clear password");
            var submit = typeof(PlcPassword).GetMethod("Submit",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .MakeGenericMethod(typeof(Tests));
            int sent = 0;
            Action<System.Security.SecureString> receive = value => {
                Check(value.IsReadOnly() && value.Length == sample.Length, "protected password callback");
                sent++;
            };
            bool Send(PlcPassword credential, bool secure) =>
                (bool)submit.Invoke(credential, new object[] { secure, receive });
            using (var pwd = new PlcPassword(p, p.PasswordBlob))
            {
                Check(!pwd.TryOnline(null) && !pwd.TryPrepare(null), "unknown challenges rejected");
                Check(!Send(pwd, false) && sent == 0, "insecure channel refused");
                Check(Send(pwd, true) && !Send(pwd, true) && sent == 1, "one response per challenge");
            }
            foreach (var change in new Action<Policy>[] { x => x.Project += ".ap21", x => x.PlcName += "2",
                x => x.CpuType += "2", x => x.IP = "192.0.2.32", x => x.Mac = "02-00-00-00-00-33",
                x => x.Adapter += "2", x => x.Number++ })
            {
                var other = Policy.Decode(p.Encode());
                change(other);
                Check(!PlcPassword.SameTarget(p, other), "target change clears password");
                using (var pwd = new PlcPassword(other, p.PasswordBlob))
                {
                    try { Send(pwd, true); throw new Exception("Rejected credential was accepted"); }
                    catch (System.Reflection.TargetInvocationException ex) when
                        (ex.InnerException is System.Security.Cryptography.CryptographicException) { checks++; }
                }
            }
            Check(sent == 1, "no credential reuse across targets");
        }

        private static void CheckPathsAndTrust(DirectoryInfo root)
        {
            var folder = Paths.NewFolder(root.FullName, "Archive");
            var trial = Paths.NewFolder(folder.FullName, "trial");
            var copy = Paths.NewFolder(trial.FullName, "copy");
            foreach (var target in new[] { folder, copy })
                Check(target.Exists && target.ToString() == target.FullName &&
                    Path.IsPathRooted(target.ToString()), "Openness requires absolute serialized directory");
            Reject<IOException>(() => Paths.NewFolder(trial.FullName, "copy"), "do not overwrite");
            var keys = new[] { "Entry", "Entry (1)", "Entry (12)" };
            foreach (string key in keys)
                Check(Program.AllowListStatus(keys, n => n == key) == "MATCH", "match " + key);
            Check(Program.AllowListStatus(keys, n => false) == "CHECK_ENTRY", "stale entries");
            Check(Program.AllowListStatus(new[] { "Entry.old", "Entry (x)", "Other" }, n => true)
                == "NOT_FOUND", "ignore unrelated keys");
            Check(Program.AllowListStatus(new[] { "Entry (2)" }, n => true) == "MATCH", "no unnumbered entry");
        }

        private static void CheckSessionSelection(DirectoryInfo root)
        {
            string path = Path.Combine(root.FullName, "Station.ap21");
            const TiaPortalMode ui = TiaPortalMode.WithUserInterface;
            const TiaPortalMode hidden = TiaPortalMode.WithoutUserInterface;
            Endpoint Fake(int pid, TiaPortalMode mode, string file) =>
                new Endpoint(pid, mode, file, () => { throw new Exception("Unexpected attach"); });
            var original = Fake(12, ui, path);
            var other = Fake(18, ui, path + ".other");
            var blank = Fake(20, ui, null);
            var privateTia = Fake(22, hidden, path);
            Check(!typeof(IDisposable).IsAssignableFrom(typeof(Endpoint)), "snapshots are not owned handles");
            Check(Endpoint.Select(new[] { blank, other, original }, path, true) == original, "exact UI project");
            Check(Endpoint.Select(new[] { other }, path, false) == null, "no unrelated attachment");
            Reject<InvalidOperationException>(() => Endpoint.Select(new[] { other }, path, true), "no unrelated UI");
            Reject<InvalidOperationException>(() => Endpoint.Select(new[] { original, privateTia }, path, false), "ambiguous");
            Reject<InvalidOperationException>(() => Endpoint.Select(new[] { privateTia }, path, true), "must be UI");
            Check(original.RemainsOpen(new[] { other, Fake(12, ui, path.ToUpperInvariant()) }), "same UI after detach");
            Check(!original.RemainsOpen(new[] { other, Fake(14, ui, path) }), "do not accept a restarted TIA");
            Check(!original.RemainsOpen(new[] { Fake(12, hidden, path) }), "same PID but different mode");
            Check(!original.RemainsOpen(new[] { Fake(12, ui, null) }), "project no longer open");
        }

        private static void CheckTargets()
        {
            var p = new Policy { IP = "192.0.2.42", Mac = "02:00:00:00:00:42" };
            var ok = new KeyValuePair<string, string>(p.IP, "02-00-00-00-00-42");
            var wrongIp = new KeyValuePair<string, string>("192.0.2.99", p.Mac);
            var wrongMac = new KeyValuePair<string, string>(p.IP, "02:00:00:00:00:99");
            var other = new KeyValuePair<string, string>(wrongIp.Key, wrongMac.Value);
            Field.VerifyIdentity(p, new[] { other, ok });
            foreach (var bad in new[] { new[] { other }, new[] { wrongIp }, new[] { wrongMac },
                new[] { ok, wrongIp }, new[] { ok, wrongMac }, new[] { ok, ok },
                new[] { new KeyValuePair<string, string>(p.IP, null) }, new KeyValuePair<string, string>[0] })
                Reject<InvalidOperationException>(() => Field.VerifyIdentity(p, bad), "ambiguous or missing PLC");
            Check(Field.Options(Parse("download-changes")) == DownloadOptions.SoftwareOnlyChanges, "delta");
            Check(Field.Options(Parse("download-software")) == DownloadOptions.Software, "software");
            Check(Field.Options(Parse("download-all")) == (DownloadOptions.Hardware | DownloadOptions.Software), "full");
            Reject<InvalidOperationException>(() => Field.Options(Parse("probe")), "probe cannot download");
            Reject<InvalidOperationException>(() => Field.Options(Parse("search")), "search cannot download");
            Reject<InvalidOperationException>(() => Field.Options(Parse("adapters")), "adapter listing cannot download");
            Policy.ValidateAddress(p.IP, ok.Value);
            Reject<InvalidDataException>(() => Policy.ValidateAddress("127.0.0.1", p.Mac), "loopback target");
            Reject<InvalidDataException>(() => Policy.ValidateAddress(p.IP, null), "missing target MAC");
        }

        private static void CheckDiscovery(string project)
        {
            var p = new Policy { Project = project, PlcName = "ExampleController" };
            var adapters = Parse("adapters");
            var search = Parse("search");
            Check(adapters.Command == "adapters" && !adapters.Field && !adapters.Download &&
                adapters.Required.Length == 1 && adapters.Includes("status"), "local adapter listing");
            Check(search.Field && !search.Download && search.Required.Length == 1 &&
                search.Includes("search"), "standalone search");
            Check(adapters.NeedsConfirmation(p, 0), "adapter listing asks by default");
            p.Modes["status"] = Mode.Allow;
            Check(!adapters.NeedsConfirmation(p, 0), "status allows adapter listing");
            Reject<UnauthorizedAccessException>(() => search.NeedsConfirmation(p, 0), "status does not grant search");
            p.Modes["status"] = Mode.Deny;
            p.Modes["search"] = Mode.Ask;
            Reject<InvalidDataException>(p.Validate, "search needs selected adapter");
            p.Adapter = "TEST"; p.Number = -1;
            Reject<InvalidDataException>(p.Validate, "invalid adapter number");
            p.Number = 2; p.Project = "";
            Reject<InvalidDataException>(p.Validate, "search needs a project");
            p.Project = project; p.PlcName = " ";
            Reject<InvalidDataException>(p.Validate, "search needs a PLC name");
            p.PlcName = "ExampleController";
            Check(search.NeedsConfirmation(p, 0), "ask before choosing a target");
            p.Modes["search"] = Mode.Allow; p.Until = 100;
            var loaded = Policy.Decode(p.Encode());
            Check(loaded.Adapter == p.Adapter && loaded.Number == p.Number && !search.NeedsConfirmation(loaded, 99),
                "search by interface without IP, MAC or CPU type");
            Reject<UnauthorizedAccessException>(() => search.NeedsConfirmation(loaded, 100), "search expired");
            foreach (var cmd in new[] { "adapters", "probe", "download-changes", "download-software", "download-all" })
                Reject<UnauthorizedAccessException>(() => Parse(cmd).NeedsConfirmation(loaded, 99), "search does not grant " + cmd);
            foreach (var op in Policy.Actions.Where(a => a.Field && a.Key != "search"))
            {
                loaded.Modes[op.Key] = Mode.Ask;
                Reject<InvalidDataException>(loaded.Validate, "target required for " + op.Key);
                loaded.Modes[op.Key] = Mode.Deny;
            }
            loaded.Modes["probe"] = Mode.Allow;
            loaded.CpuType = "OrderNumber:EXAMPLE/V1.0";
            Reject<InvalidDataException>(loaded.Validate, "probe needs an address");
            loaded.IP = "192.0.2.42";
            Reject<InvalidDataException>(loaded.Validate, "probe needs a MAC");
            loaded.Mac = "02:00:00:00:00:42";
            loaded.Modes["search"] = Mode.Deny;
            Check(!Parse("probe").NeedsConfirmation(loaded, 99), "target verification independent of search");
            Reject<UnauthorizedAccessException>(() => search.NeedsConfirmation(loaded, 99), "probe does not grant search");
        }

        private static void CheckPermissions(DirectoryInfo root)
        {
            var p = new Policy {
                Project = Path.Combine(root.FullName, "Example.ap21"),
                SourceRoot = root.FullName, PlcName = "ExampleController", CpuType = "OrderNumber:EXAMPLE/V1.0"
            };
            File.WriteAllText(p.Project, "Offline test placeholder");
            p.RequireProject();
            CheckDiscovery(p.Project);
            Check(p.Sources().FullName == root.FullName, "bound local source");
            Reject<InvalidDataException>(() => new Policy().RequireProject(), "unbound project");
            Reject<InvalidDataException>(() => new Policy { Project = @"..\other.ap21" }.Validate(), "relative project");
            Reject<InvalidDataException>(() => new Policy { Project = @"\\shared\test\Example.ap21" }.Validate(), "remote project");
            Reject<InvalidDataException>(() => new Policy { SourceRoot = @"C:\" }.Validate(), "drive root");
            Reject<InvalidDataException>(() => new Policy { Project = @"C:\test.ap20" }.Validate(), "wrong version");
            foreach (var op in Policy.Actions)
                Check(p.Modes[op.Key] == (op.Field ? Mode.Deny : Mode.Ask), "default " + op.Key);
            var status = Parse("status");
            Check(status.NeedsConfirmation(p, 0), "ask");
            p.Modes["status"] = Mode.Allow;
            Check(!status.NeedsConfirmation(p, 0), "allow");
            p.Modes["status"] = Mode.Deny;
            Reject<UnauthorizedAccessException>(() => status.NeedsConfirmation(p, 0), "deny");
            Reject<UnauthorizedAccessException>(() => Parse("probe").NeedsConfirmation(p, 0), "field default");

            p.IP = "192.0.2.42"; p.Mac = "02:00:00:00:00:42"; p.Adapter = "TEST"; p.Until = 100;
            foreach (var op in Policy.Actions) p.Modes[op.Key] = Mode.Allow;
            var loaded = Policy.Decode(p.Encode());
            loaded.CpuType = "";
            Reject<InvalidDataException>(loaded.Validate, "field requires CPU identity");
            loaded.CpuType = p.CpuType;
            Check(loaded.Target == p.Target && loaded.Until == 100 && loaded.Project == p.Project &&
                loaded.PlcName == p.PlcName && loaded.CpuType == p.CpuType && loaded.SourceRoot == p.SourceRoot,
                "in-memory round trip");
            Reject<InvalidDataException>(() => Policy.Decode(new byte[0]), "incomplete policy");

            foreach (var key in new[] { "download-changes", "download-software", "download-all" })
            {
                var req = Parse(key, "--stop", "--start");
                Check(req.Field && req.Download && req.Required.Length == 5 &&
                    new[] { key, "probe", "archive", "stop", "start" }.All(req.Includes), key);
                Check(!req.NeedsConfirmation(loaded, 99), "before expiry");
                Reject<UnauthorizedAccessException>(() => req.NeedsConfirmation(loaded, 100), "at expiry");
                Reject<UnauthorizedAccessException>(() => req.NeedsConfirmation(loaded, 101), "after expiry");
                var plain = Parse(key);
                Check(!plain.Includes("stop") && !plain.Includes("start"), "no implicit start/stop");
                loaded.Modes["start"] = Mode.Ask;
                Check(req.NeedsConfirmation(loaded, 99), "dependent ask");
                loaded.Modes["stop"] = Mode.Deny;
                Reject<UnauthorizedAccessException>(() => req.NeedsConfirmation(loaded, 99), "deny overrides ask");
                Check(!plain.NeedsConfirmation(loaded, 99), "optional start/stop");
                loaded.Modes["stop"] = loaded.Modes["start"] = Mode.Allow;
            }
            Check(!status.NeedsConfirmation(loaded, 101), "offline unaffected by expiry");
            var apply = Parse("apply", "scl:examples/Echo.scl");
            Check(apply.Sources.Length == 1 && apply.Required.Length == 4 &&
                new[] { "apply", "trial", "compile", "archive" }.All(apply.Includes), "apply prerequisites");
            loaded.Modes["archive"] = Mode.Deny;
            foreach (var req in new[] { apply, Parse("trial"), Parse("compile"), Parse("download-all") })
                Reject<UnauthorizedAccessException>(() => req.NeedsConfirmation(loaded, 99), "archive required");
            foreach (var ip in new[] { "", "192.0.2.999", "127.0.0.1", "::1", "224.1.2.3", "0.0.0.0", "192.0.002.1" })
                Reject<InvalidDataException>(() => { loaded.IP = ip; loaded.Validate(); }, ip);
            loaded.IP = p.IP;
            foreach (var mac in new[] { "", "00:00:00:00:00:00", "01:01:02:03:04:05", "not-a-mac" })
                Reject<InvalidDataException>(() => { loaded.Mac = mac; loaded.Validate(); }, mac);
            loaded.Mac = p.Mac; loaded.Adapter = " ";
            Reject<InvalidDataException>(loaded.Validate, "empty adapter");
        }

        private static void CheckImports(DirectoryInfo root)
        {
            // Minimal fixtures exercise the input parser only. No project or controller is needed.
            var folder = root.CreateSubdirectory("examples");
            void Write(string file, string content) => File.WriteAllText(Path.Combine(folder.FullName, file), content);
            void Document(string kind, string name) => Write(name + ".xml",
                $"<Document><SW.{kind}><AttributeList><Name>{name}</Name></AttributeList></SW.{kind}></Document>");
            Write("Echo.scl", "FUNCTION \"Echo\" : Void\nBEGIN\nEND_FUNCTION");
            Write("Pair.udt", "TYPE \"Pair\"\nSTRUCT\nA : Bool;\nB : Bool;\nEND_STRUCT;\nEND_TYPE");
            Document("Tags.PlcTagTable", "Symbols");
            Document("Types.PlcStruct", "Point");
            Document("Blocks.FC", "ExampleFunction");
            const string header = "<UANodeSet xmlns='http://opcfoundation.org/UA/2011/03/UANodeSet.xsd'>" +
                "<NamespaceUris><Uri>urn:example:demo</Uri></NamespaceUris>";
            const string node = "<UAObject NodeId='ns=1;i=1' BrowseName='1:Example'/>";
            Write("nodes.xml", header + node + "</UANodeSet>");
            Write("empty.xml", header + "</UANodeSet>");
            Write("invalid.xml", header + "<UAObject BrowseName='1:Example'/></UANodeSet>");
            Write("duplicate.xml", header + node + node + "</UANodeSet>");
            Write("unknown.xml", header + node.Replace("UAObject", "UAUnknown") + "</UANodeSet>");
            var inputs = new[] { "tags:examples/Symbols.xml", "scl:examples/Echo.scl:Examples/Functions",
                "udt:examples/Pair.udt", "type:examples/Point.xml", "block:examples/ExampleFunction.xml",
                "ua:examples/nodes.xml:ExampleServer", "ua:examples/nodes.xml:OtherServer" };
            var summary = Imports.Load(inputs, root).Summary;
            Check(inputs.All(s => summary.Contains(s.Split(':')[1])) && summary.Contains("Examples/Functions")
                && summary.Contains("ExampleServer") && summary.Contains("OtherServer"), "generated parser fixtures");
            Check(summary.Split(new[] { "SHA-256 " }, StringSplitOptions.None).Length == inputs.Length + 1, "digests");
            foreach (var spec in new[] { "scl:../examples/Echo.scl", @"scl:examples\..\examples\Echo.scl",
                @"scl:C:\examples\Echo.scl", "scl:examples/Echo.scl:../group", "exec:examples/nodes.xml",
                "scl:examples/Symbols.xml", "ua:examples/nodes.xml", "ua:examples/nodes.xml:",
                "ua:examples/nodes.xml:group/server" })
                Reject<ArgumentException>(() => Imports.Load(new[] { spec }, root), spec);
            Reject<InvalidDataException>(() => Imports.Load(new[] { inputs[1], "scl:examples/Echo.scl" }, root), "duplicate");
            Reject<InvalidDataException>(() => Imports.Load(new[] { inputs[5], inputs[5] }, root), "duplicate interface");
            foreach (var spec in new[] { "block:examples/Symbols.xml", "ua:examples/Symbols.xml:Server",
                "ua:examples/empty.xml:Server", "ua:examples/invalid.xml:Server",
                "ua:examples/duplicate.xml:Server", "ua:examples/unknown.xml:Server" })
                Reject<InvalidDataException>(() => Imports.Load(new[] { spec }, root), spec);
        }

        public static int Main(string[] args)
        {
            if (args.Length != 1 || !Path.IsPathRooted(args[0])) throw new ArgumentException("Expected an absolute test directory");
            var root = new DirectoryInfo(args[0]);
            if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0 ||
                root.EnumerateFileSystemInfos().Any()) throw new ArgumentException("Expected a new empty test directory");
            AppDomain.CurrentDomain.AssemblyResolve += Program.Resolve;
            CheckPathsAndTrust(root);
            CheckPasswordBinding(root);
            CheckSessionSelection(root);
            CheckTargets();
            CheckPermissions(root);
            foreach (var cmd in new[] { "start", "stop", "unknown", "apply", "compile --force",
                "adapters --yes", "adapters TEST", "search --stop", "search TEST",
                "probe --start", "status --yes", "download-software --yes", "download-all --stop --stop" })
                Reject<ArgumentException>(() => Parse(cmd.Split(' ')), cmd);
            CheckImports(root);
            Console.WriteLine("PASS " + checks + " offline checks");
            return 0;
        }
    }
}
