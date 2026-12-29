using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering.Download;
using Siemens.Engineering.Download.Configurations;
using Siemens.Engineering;
using Access = Siemens.Engineering.CrossReference.Access;
using Peer = OpennessDesk.PlcRetireStore.Peer;
using ReferenceType = Siemens.Engineering.CrossReference.ReferenceType;
using Endpoint = OpennessDesk.Portal.Endpoint;

namespace OpennessDesk
{
    // Offline test entry point. Never call Policy.Read/Save, Request.Recheck or Imports.Apply here.
    internal static partial class Tests
    {
        private static int checks;

        private static void Check(bool passed, string label)
        {
            if (!passed) throw new Exception("FAIL " + label);
            checks++;
        }

        private static void Reject<T>(Action action, string label = null) where T : Exception
        {
            try { action(); }
            catch (T) { checks++; return; }
            throw new Exception("Unexpected acceptance: " + (label ?? action.Method.Name));
        }

        private static Request Parse(params string[] args) => new Request(args);

        private static void CheckReferenceTypes()
        {
            CheckDeclarationSdk();
            const string context = "Scope=Member Source=Options Device=Lab Name=SharedOptions TypeName=UDT";
            var db = new RetireBlock("State", "InstanceDB", 22, "", "Control", null);
            var fb = new RetireBlock("Control", "FB", 10, "", null, null);
            (string From, string To)[] Edges(Peer peer, params ReferenceType[] types) =>
                PlcRetireStore.BlockEdges(db, peer == Peer.LocalBlock || peer == Peer.ExternalBlock ? fb : null,
                    peer, false, types.Select(t => (t, Access.Declaration, "Location=Options", true)), context)
                    .Select(e => (e.From, e.To)).ToArray();
            foreach (ReferenceType type in Enum.GetValues(typeof(ReferenceType)))
            {
                if (type == ReferenceType.UsedBy || type == ReferenceType.TypeInstance)
                    Check(Edges(Peer.LocalBlock, type).Single() == ("Control", "State"), "incoming " + type);
                else if (type == ReferenceType.Uses || type == ReferenceType.InstanceType)
                    Check(Edges(Peer.LocalBlock, type).Single() == ("State", "Control"), "outgoing " + type);
                else Reject<InvalidDataException>(() => Edges(Peer.LocalBlock, type));
                Reject<InvalidDataException>(() => Edges(Peer.ExternalBlock, type));
                Reject<InvalidDataException>(() => Edges(Peer.UnverifiedUdt, type));
                if (type == ReferenceType.Uses || type == ReferenceType.InstanceType)
                    Check(Edges(Peer.LocalUdt, type).Length == 0, "shared UDT is not a block dependency " + type);
                else Reject<InvalidDataException>(() => Edges(Peer.LocalUdt, type));
                foreach (var peer in new[] { Peer.Other, Peer.Missing })
                    if (type == ReferenceType.Uses) Check(Edges(peer, type).Length == 0, "outgoing tag or member");
                    else Reject<InvalidDataException>(() => Edges(peer, type));
            }
            foreach (Peer peer in Enum.GetValues(typeof(Peer)))
            {
                Reject<InvalidDataException>(() => Edges(peer));
                Reject<InvalidDataException>(() => Edges(peer, (ReferenceType)999));
            }
            // A DB field and its owning FB may both consume the same UDT. Keep
            // the real DB -> FB edge, without adding the shared type to the graph.
            var graph = Edges(Peer.LocalUdt, ReferenceType.Uses, ReferenceType.InstanceType)
                .Concat(PlcRetireStore.BlockEdges(fb, null, Peer.LocalUdt, false,
                    new[] { (ReferenceType.InstanceType, Access.Declaration, "Location=Options", true) }, context)
                    .Select(e => (e.From, e.To)))
                .Concat(Edges(Peer.LocalBlock, ReferenceType.InstanceType)).ToArray();
            Check(graph.Length == 1 && graph.Single() == ("State", "Control"), "DB and FB retain shared UDT");
            foreach (var type in new[] { ReferenceType.UsedBy, ReferenceType.TypeInstance, ReferenceType.Unknown,
                ReferenceType.Undefined, (ReferenceType)999 })
            {
                Reject<InvalidDataException>(() => Edges(Peer.LocalUdt, ReferenceType.InstanceType, type));
                Reject<InvalidDataException>(() => Edges(Peer.Missing, ReferenceType.Uses, type));
            }
            try
            {
                Edges(Peer.LocalUdt, ReferenceType.InstanceType, ReferenceType.TypeInstance);
                throw new Exception("unexpected acceptance of a second, incoming location");
            }
            catch (InvalidDataException ex)
            {
                Check(ex.Message.Contains("State") && ex.Message.Contains("ReferenceType=TypeInstance") &&
                    ex.Message.Contains("Access=Declaration") && ex.Message.Contains("Peer=LocalUdt") &&
                    ex.Message.Contains(context), "diagnostic identifies the rejected location and member");
            }
            var udt = new object();
            var known = new[] { udt }.ToLookup(t => "SharedOptions", StringComparer.Ordinal);
            Check(PlcRetireStore.MatchesType(known, "SharedOptions", udt) &&
                !PlcRetireStore.MatchesType(known, "SharedOptions", new object()) &&
                !PlcRetireStore.MatchesType(known, "SharedOptions", null) &&
                !PlcRetireStore.MatchesType(known, "sharedoptions", udt) &&
                !PlcRetireStore.MatchesType(new[] { udt, new object() }.ToLookup(t => "SharedOptions"), "SharedOptions", udt),
                "name-only, missing, foreign and ambiguous UDT proxies cannot establish ownership");

            RetireEdge[] FromRoot(RetireBlock source, RetireBlock other, params ReferenceType[] types) =>
                PlcRetireStore.BlockEdges(source, other, Peer.LocalBlock, true,
                    types.Select(t => (t, Access.Declaration, "Location=Interface", true)), "Scope=Root").ToArray();
            foreach (var type in new[] { ReferenceType.TypeInstance, ReferenceType.InstanceType })
            {
                var a = FromRoot(db, fb, type).Single();
                var b = FromRoot(fb, db, type).Single();
                Check(a.From == db.Name && a.To == fb.Name && b.From == db.Name && b.To == fb.Name &&
                    a.Reoriented != b.Reoriented, "verified whole-block ownership from either root " + type);
                Reject<InvalidDataException>(() => FromRoot(db, new RetireBlock("Other", "FB", 11, "", null, null), type));
                Reject<InvalidDataException>(() => FromRoot(db, fb, type, ReferenceType.Unknown));
                Reject<InvalidDataException>(() => PlcRetireStore.BlockEdges(db, fb, Peer.ExternalBlock, true,
                    new[] { (type, Access.Declaration, "", true) }, "Scope=Root").ToArray());
            }
            var indirect = PlcRetireStore.BlockEdges(db, fb, Peer.LocalBlock, true,
                new[] { (ReferenceType.TypeInstance, Access.Declaration, "Location=Alias", false) }, "Scope=Root").Single();
            Check(!indirect.Reoriented && indirect.To == db.Name, "indirect reference is not an ownership declaration");
            foreach (var access in Enum.GetValues(typeof(Access)).Cast<Access>().Concat(new[] { (Access)999 }))
            {
                if (access == Access.Declaration) continue;
                var edge = PlcRetireStore.BlockEdges(db, fb, Peer.LocalBlock, true,
                    new[] { (ReferenceType.TypeInstance, access, "Location=Use", true) }, "Scope=Root").Single();
                Check(!edge.Reoriented && edge.From == fb.Name && edge.To == db.Name,
                    "non-declaration retains reverse direction " + access);
            }
            foreach (var pair in new[] {
                FromRoot(db, fb, ReferenceType.TypeInstance, ReferenceType.UsedBy),
                FromRoot(fb, db, ReferenceType.Uses, ReferenceType.InstanceType) })
                Check(pair.Single(e => e.To == db.Name).From == fb.Name &&
                    pair.Single(e => e.To == fb.Name).From == db.Name,
                    "a separate access by the owner survives declaration normalization");

            const string member = "Scope=Member Depth=2 Source=State/Phase/Step";
            const string read = "Location=Network7 ReferenceLocation=Line5";
            var inner = new RetireBlock("Stage", "FB", 11, "", null, null);
            var leaf = new RetireBlock("Step", "FB", 12, "", null, null);
            var fc = new RetireBlock("Convert", "FC", 10, "", null, null);
            RetireEdge Read(RetireBlock caller, Access access = Access.Read, bool direct = true,
                bool root = false, string position = read, Peer peer = Peer.LocalBlock) =>
                PlcRetireStore.BlockEdges(db, caller, peer, root,
                    new[] { (ReferenceType.UsedBy, access, position, direct) }, member).Single();
            var ownerRead = Read(fb);
            Check(!ownerRead.LocalProjection && !ownerRead.Reoriented && ownerRead.From == fb.Name &&
                ownerRead.To == db.Name && ownerRead.Evidence.Contains(member) && ownerRead.Evidence.Contains(read) &&
                ownerRead.Evidence == Read(fb).Evidence && ownerRead.Evidence != Read(fb, position: "Location=Network8").Evidence,
                "owner read keeps the exact incoming member location");
            foreach (var edge in new[] { Read(fb, direct: false), Read(fb, root: true),
                Read(fb, position: ""), Read(fc), Read(inner),
                PlcRetireStore.BlockEdges(fb, db, Peer.LocalBlock, false,
                    new[] { (ReferenceType.Uses, Access.Read, read, true) }, member).Single() })
                Check(!edge.LocalProjection && !edge.Reoriented && edge.To == db.Name,
                    "aliases, root, ordinary FB-side uses, different callers and legacy reads still block deletion");
            foreach (var access in Enum.GetValues(typeof(Access)).Cast<Access>().Concat(new[] { (Access)999 }))
                Check(!Read(fb, access).LocalProjection, "raw reference cannot prove projection " + access);
            foreach (Peer peer in Enum.GetValues(typeof(Peer)))
                if (peer != Peer.LocalBlock) Reject<InvalidDataException>(() => Read(fb, peer: peer));
            var reads = PlcRetireStore.BlockEdges(db, fb, Peer.LocalBlock, false, new[] {
                (ReferenceType.UsedBy, Access.Read, read, true), (ReferenceType.UsedBy, Access.Read, read, true),
                (ReferenceType.UsedBy, Access.Write, read, true) }, member).ToArray();
            Check(reads.Length == 3 && reads.All(e => !e.LocalProjection) && reads.All(e => e.To == db.Name),
                "owner read multiplicity and independent write preserved");
            Reject<InvalidDataException>(() => PlcRetireStore.BlockEdges(db, fb, Peer.LocalBlock, false, new[] {
                (ReferenceType.UsedBy, Access.Read, read, true), (ReferenceType.Unknown, Access.Read, read, true) },
                member).ToArray());
            const string chain = "State/%22State%22.Phase/%22State%22.Phase.Step";
            var scope = new Request(new[] { "trial", "--plc", "Lab", "--review-retire", "scope.tsv" });
            var rows = RetirePlan.Parse(scope, Encoding.UTF8.GetBytes(RetirePlan.Selection +
                "\nLab\tInstanceDB\t22\tState\nLab\tGlobalDB\t6\tBuffer\nLab\tUDT\t-\tRecord"), Array.Empty<string>()).Rows;
            foreach (string text in new[] { "State", "\"state\".Phase.Step", "buffer.Field", "\"Record\"", "Buffer[1]" })
                Reject<InvalidDataException>(() => RetireRelations.RejectUnresolved(rows, "Caller", null, text));
            RetireRelations.RejectUnresolved(rows, "Caller", "OtherState", "States", "\"Other\".Buffer");
            RetireEdge Prove(bool direct = false, bool identified = true, bool ownership = true,
                string path = chain, int depth = 2, string device = "Lab", object alias = null,
                string aliasName = "Phase.Step", string address = "", string location = "", string witness = "proven") =>
                RetireRelations.Project(db, fb, Read(fb, direct: direct), identified, ownership, depth, path, "Lab",
                    device, alias, aliasName, address, location, () => witness);
            Check(Prove().LocalProjection && Prove(direct: true).LocalProjection,
                "direct display flags do not replace complete path and independent evidence");
            foreach (var invalid in new Func<RetireEdge>[] {
                () => Prove(identified: false), () => Prove(ownership: false), () => Prove(depth: 1),
                () => Prove(device: "Other"), () => Prove(alias: fb), () => Prove(aliasName: "Phase.Other"),
                () => Prove(path: chain.Replace("Phase/", "Alias/")), () => Prove(path: chain.Replace("State", "Other")),
                () => Prove(address: "%DBX4.0"), () => Prove(location: "Alias"), () => Prove(witness: "")
            }) Reject<InvalidDataException>(() => invalid());

            var global = new RetireBlock("Pool", "GlobalDB", 28, "", null, null);
            var parent = new RetireBlock("Envelope", "UDT", 0, "", null, null);
            var nested = new RetireBlock("Options", "UDT", 0, "", null, null);
            RetireEdge TypeEdge(RetireBlock a, RetireBlock b, Peer peer, ReferenceType type,
                Access access = Access.Declaration) => PlcRetireStore.BlockEdges(a, b, peer, false,
                    new[] { (type, access, "Location=Definition", true) }, member).Single();
            foreach (var container in new[] { global, db, fb, fc, parent })
            {
                var kind = container.Kind == "UDT" ? Peer.LocalUdt : Peer.LocalBlock;
                foreach (var edge in new[] {
                    TypeEdge(container, nested, Peer.LocalUdt, ReferenceType.InstanceType),
                    TypeEdge(container, nested, Peer.LocalUdt, ReferenceType.Uses),
                    TypeEdge(nested, container, kind, ReferenceType.TypeInstance),
                    TypeEdge(nested, container, kind, ReferenceType.UsedBy) })
                    Check(edge.From == container.Name && edge.To == nested.Name,
                        "every verified type consumer precedes the type " + container.Kind);
            }
            foreach (Peer peer in new[] { Peer.Missing, Peer.UnverifiedUdt, Peer.ExternalBlock, Peer.Other })
                Reject<InvalidDataException>(() => TypeEdge(nested, parent, peer, ReferenceType.UsedBy));
            foreach (var type in new[] { ReferenceType.Unknown, ReferenceType.Undefined, ReferenceType.InstanceType })
                Reject<InvalidDataException>(() => TypeEdge(nested, global, Peer.LocalBlock, type));
            foreach (var access in new[] { Access.Undefined, Access.Unknown, (Access)999 })
                Reject<InvalidDataException>(() => TypeEdge(global, nested, Peer.LocalUdt, ReferenceType.Uses, access));
            Check(RetireRelations.Direct(null, "", db, db.Name, fb, fb.Name) &&
                RetireRelations.Direct(fb, fb.Name, db, db.Name, fb, fb.Name) &&
                !RetireRelations.Direct(null, fb.Name, db, db.Name, fb, fb.Name) &&
                !RetireRelations.Direct(fb, "\"Control\"", db, db.Name, fb, fb.Name) &&
                !RetireRelations.Direct(inner, fb.Name, db, db.Name, fb, fb.Name), "alias requires exact local object");

            var selected = new[] { db, fb, inner, leaf, fc }.ToDictionary(b => b.Name, StringComparer.Ordinal);
            IEnumerable<RetireBlock> Nested(RetireBlock b) => b == fb ? new[] { inner } : new[] { fb, leaf };
            string PathFor(RetireBlock d, RetireBlock b) => RetireRelations.InstancePath(d, b, selected, Nested);
            Check(PathFor(db, leaf) == "FB#10→FB#11→FB#12" && PathFor(db, inner) == "FB#10→FB#11" &&
                PathFor(db, fc) == null && PathFor(db, fb) == null &&
                RetireRelations.InstancePath(db, leaf, selected, b => new[] { fb, inner }) == null &&
                RetireRelations.InstancePath(db, leaf, selected, b => new[] {
                    new RetireBlock("Step", "FB", 12, "", null, null) }) == null,
                "multi-instance path needs independently verified local FB links and terminates on cycles");
            RetireEdge NestedEdge(RetireBlock source, RetireBlock other, ReferenceType type,
                Access access = Access.Declaration) =>
                PlcRetireStore.BlockEdges(source, other, Peer.LocalBlock, true,
                    new[] { (type, access, "Location=Interface", true) }, "Scope=Root", PathFor).Single();
            foreach (var edge in new[] { NestedEdge(db, leaf, ReferenceType.InstanceType),
                NestedEdge(leaf, db, ReferenceType.TypeInstance, Access.Multiinstance) })
                Check(!edge.Reoriented && !edge.LocalProjection && edge.From == db.Name && edge.To == leaf.Name &&
                    edge.Evidence.Contains("Path=FB#10→FB#11→FB#12"), "verified nested DB dependency keeps direction");
            Reject<InvalidDataException>(() => NestedEdge(db, leaf, ReferenceType.TypeInstance));
            Reject<InvalidDataException>(() => NestedEdge(leaf, db, ReferenceType.InstanceType));
            Reject<InvalidDataException>(() => NestedEdge(db, leaf, ReferenceType.InstanceType, Access.Read));
            Reject<InvalidDataException>(() => NestedEdge(db, leaf, ReferenceType.Unknown));
            Reject<InvalidDataException>(() => PlcRetireStore.BlockEdges(db, leaf, Peer.LocalBlock, false,
                new[] { (ReferenceType.InstanceType, Access.Declaration, "Location=Interface", true) },
                "Scope=Root Name=\"Step\"", PathFor).ToArray());
            Reject<InvalidDataException>(() => PlcRetireStore.BlockEdges(db, leaf, Peer.LocalBlock, true,
                new[] { (ReferenceType.InstanceType, Access.Declaration, "Location=Alias", false) },
                "Scope=Root", PathFor).ToArray());
            selected.Remove(inner.Name);
            Reject<InvalidDataException>(() => NestedEdge(db, leaf, ReferenceType.InstanceType));
        }

        private static void CheckPasswordBinding(DirectoryInfo directory)
        {
            var p = new Policy { Project = Path.Combine(directory.FullName, "Example.ap21") };
            p.SetPlcs(new[] { new PlcInfo("Main", "Example CPU") {
                Adapter = "Example", IP = "192.0.2.25", Mac = "02-00-00-00-00-25" } }, "Main");
            string sample = Guid.NewGuid().ToString("N");
            p.PasswordBlob = PlcPassword.Seal(p, sample);
            Check(!Encoding.UTF8.GetString(p.Encode()).Contains(sample), "no clear password");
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
            void RejectReuse(Policy other)
            {
                Check(!PlcPassword.SameTarget(p, other), "target change clears password");
                using (var pwd = new PlcPassword(other, p.PasswordBlob))
                {
                    try { Send(pwd, true); throw new Exception("Rejected credential was accepted"); }
                    catch (System.Reflection.TargetInvocationException ex) when
                        (ex.InnerException is System.Security.Cryptography.CryptographicException) { checks++; }
                }
            }
            foreach (var change in new Action<Policy>[] { x => x.Project += ".ap21", x => x.Plcs[0].Name += "2",
                x => x.Plcs[0].CpuType += "2", x => x.IP = "192.0.2.32", x => x.Mac = "02-00-00-00-00-33",
                x => x.Adapter += "2", x => x.Number++ })
            {
                var other = Policy.Decode(p.Encode());
                change(other);
                RejectReuse(other);
            }
            var pair = new Policy { Project = p.Project };
            pair.SetPlcs(new[] { p.Plcs.Single().Copy(), new PlcInfo("Sub", p.CpuType) }, p.PlcName);
            var sub = pair.ForPlc("Sub");
            sub.Adapter = p.Adapter;
            sub.Number = 2;
            sub.IP = "192.0.2.26";
            sub.Mac = "02-00-00-00-00-26";
            RejectReuse(sub);
            Check(sent == 1, "no credential reuse across targets");
            sub.PasswordBlob = PlcPassword.Seal(sub, Guid.NewGuid().ToString("N"));
            var restored = Policy.Decode(pair.Encode());
            var second = restored.ForPlc("Sub");
            Check(restored.PasswordBlob == p.PasswordBlob && second.PasswordBlob == sub.PasswordBlob &&
                second.PasswordBlob != restored.PasswordBlob, "separate encrypted credentials survive reload");
            foreach (var target in new[] { restored, second })
                using (var pwd = new PlcPassword(target, target.PasswordBlob))
                    Check(Send(pwd, true), "restored credential opens on its own PLC");
            Check(sent == 3, "one callback for each restored PLC");

            var folder = Paths.NewFolder(directory.FullName, "credential-upgrade").FullName;
            string image = Path.Combine(folder, "fixture.exe");
            File.WriteAllText(image, "before");
            var store = new PolicyStore(Path.Combine(folder, "permissions.bin"), image);
            store.Save(pair, Policy.NoFile);
            File.WriteAllText(image, "after");
            var upgraded = store.Migrate(store.ReadForEdit());
            foreach (var target in new[] { upgraded, upgraded.ForPlc("Sub") })
                using (var credential = new PlcPassword(target, target.PasswordBlob))
                    Check(Send(credential, true), "password still usable for its original target after review");
            RejectReuse(upgraded.ForPlc("Sub"));
            Check(sent == 5 && upgraded.FieldReview, "cross-target use remains blocked after upgrade");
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
            var p = new Policy();
            p.SetPlcs(new[] { new PlcInfo("Main", "CPU") { IP = "192.0.2.42", Mac = "02:00:00:00:00:42" } }, "Main");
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
            int stopWrites = 0;
            var log = new List<string>();
            var audit = new CallbackTrace(() => { }, log.Add);
            Reject<UnauthorizedAccessException>(() => Field.PrepareStop(Parse("download-changes"),
                audit, new object(), value => ++stopWrites));
            Check(stopWrites == 0 && audit.Rejected && log.Single().Contains("Selection=None Reason=StopNotAuthorized"),
                "unauthorized stop refused without assigning even NoAction");
            audit = new CallbackTrace(() => { }, log.Add);
            Field.PrepareStop(Parse("download-software", "--stop"), audit, new object(), value => {
                Check(value == StopModulesSelections.StopAll, "explicit stop selection");
                ++stopWrites;
            });
            Check(stopWrites == 1 && !audit.Rejected && log.Last().Contains("StopModulesSelections.StopAll Status=Applied"),
                "authorized stop assigned once");
            Check(Field.Options(Parse("download-software")) == DownloadOptions.Software, "software");
            Check(Field.Options(Parse("trial-download", "--plc", "Example")) == DownloadOptions.Software,
                "trial copy always uses complete software only");
            Check(Field.Options(Parse("download-all")) == (DownloadOptions.Hardware | DownloadOptions.Software), "full");
            Reject<InvalidOperationException>(() => Field.Options(Parse("probe")), "probe cannot download");
            Reject<InvalidOperationException>(() => Field.Options(Parse("search")), "search cannot download");
            Reject<InvalidOperationException>(() => Field.Options(Parse("adapters")), "adapter listing cannot download");
            Policy.ValidateAddress(p.IP, ok.Value);
            Reject<InvalidDataException>(() => Policy.ValidateAddress("127.0.0.1", p.Mac), "loopback target");
            Reject<InvalidDataException>(() => Policy.ValidateAddress(p.IP, null), "missing target MAC");
            Check(Field.MatchesInterface("X1 : PN(LAN)", "1 X1", "X1"), "decorated S7-1200 node");
            Check(Field.MatchesInterface("X2", "1 X2", "X2"), "second S7-1500 interface");
            Check(!Field.MatchesInterface("X2", "1 X1", "X1") &&
                !Field.MatchesInterface("X1", "1 X10", "X1") &&
                !Field.MatchesInterface("X1", "1 X1", "X2"), "no partial or mismatched X labels");
            Check(Field.SoftwareTarget(BindingKind.Physical) == TargetForSoftwareSelections.CPU &&
                Field.SoftwareTarget(BindingKind.TcpIp) == TargetForSoftwareSelections.PlcSimulationAdvanced &&
                Field.SoftwareTarget(BindingKind.Softbus) == TargetForSoftwareSelections.PlcSimulationAdvanced,
                "simulation download never selects physical CPU");
            Reject<InvalidOperationException>(() => Field.SoftwareTarget((BindingKind)100), "unknown software target");
        }

        private static void CheckDiscovery(string project)
        {
            var p = new Policy { Project = project };
            p.SetPlcs(new[] { new PlcInfo("ExampleController", "") }, "ExampleController");
            var adapters = Parse("adapters");
            var search = Parse("search");
            var probe = Parse("probe");
            Check(!adapters.Field && !adapters.Download && !adapters.VerifyTarget, "local adapter listing");
            Check(search.Field && !search.Download && !search.VerifyTarget, "search without a bound device");
            Check(probe.Field && !probe.Download && probe.VerifyTarget, "standalone target verification");
            foreach (var request in new[] { adapters, search, probe })
            {
                Check(request.Required.Length == 0 && !p.Modes.ContainsKey(request.Command) &&
                    !Policy.Actions.Any(a => a.Key == request.Command), "no discovery permission " + request.Command);
            }
            Check(!adapters.NeedsConfirmation(p, 0), "adapter listing independent of status confirmation");
            Check(!Parse("status").NeedsConfirmation(p, 0), "offline read without mutation rights");
            Check(!adapters.NeedsConfirmation(p, 0), "adapter listing independent of status denial");
            Reject<InvalidDataException>(() => search.NeedsConfirmation(p, 0), "search needs selected adapter");
            var card = new NetworkCard("Draft", 4);
            foreach (var command in new[] { "adapters", "status", "probe", "download-changes", "download-software", "download-all" })
                Reject<ArgumentException>(() => new Request(new[] { command }, card), "no adapter override for " + command);
            p.Adapter = "TEST"; p.Number = -1;
            Reject<InvalidDataException>(p.Validate, "invalid adapter number");
            p.Number = 2;
            foreach (var invalid in new[] { new NetworkCard("", 1), new NetworkCard("Draft", -1) })
                Reject<InvalidDataException>(() => new Request(new[] { "search" }, invalid).NeedsConfirmation(p, 0),
                    "invalid temporary card cannot fall back to the saved adapter");
            p.Plcs[0].Name = " ";
            Reject<InvalidDataException>(p.Validate, "search needs a PLC name");
            p.Plcs[0].Name = "ExampleController";
            p.Until = 100;
            p.Modes["physical-deploy"] = Mode.Allow;
            var loaded = Policy.Decode(p.Encode());
            Check(search.SearchCard(loaded).Matches("TEST", 2) && !search.NeedsConfirmation(loaded, 99),
                "search by interface without IP, MAC or CPU type");
            foreach (var op in Policy.Actions.Where(a => a.Field))
            {
                loaded.Modes[op.Key] = Mode.Ask;
                loaded.Validate();
                Reject<UnauthorizedAccessException>(() => probe.NeedsConfirmation(loaded, 99), "binding required for " + op.Key);
                loaded.Modes[op.Key] = Mode.Deny;
            }
            loaded.IP = "192.0.2.42";
            Reject<InvalidDataException>(loaded.Validate, "probe needs a MAC");
            loaded.Mac = "02:00:00:00:00:42";
            Reject<UnauthorizedAccessException>(() => probe.NeedsConfirmation(loaded, 99), "probe needs a CPU type");
            loaded.Plcs[0].CpuType = "OrderNumber:EXAMPLE/V1.0";
            loaded.Adapter = "";
            Reject<UnauthorizedAccessException>(() => probe.NeedsConfirmation(loaded, 99), "probe needs a saved adapter");
            loaded.Adapter = "TEST";
            loaded.Project = "";
            Reject<UnauthorizedAccessException>(() => probe.NeedsConfirmation(loaded, 99), "probe needs a saved project");
            foreach (var request in new[] { adapters, search })
                Reject<InvalidDataException>(() => request.NeedsConfirmation(loaded, 99), "project required for " + request.Command);
            loaded.Project = project;
            Reject<UnauthorizedAccessException>(() => probe.NeedsConfirmation(loaded, 99), "bound target still needs deploy");
            loaded.Modes["physical-deploy"] = Mode.Allow;
            Check(!probe.NeedsConfirmation(loaded, 99), "bound deploy");
            Check(!adapters.NeedsConfirmation(loaded, 100), "offline reads outlive online grants");
            foreach (var req in new[] { probe, search, Parse("download-all") })
                Reject<UnauthorizedAccessException>(() => req.NeedsConfirmation(loaded, 100), "expired field authorization");
        }

        private static void CheckPlcs(string project)
        {
            var plcs = new[] { new PlcInfo("Main", "CPU1"), new PlcInfo("Sub", "CPU2") };
            var initial = new Policy { Project = project };
            Policy.RequireProjectFile(project);
            Check(initial.Plcs.Length == 0 && initial.PlcName == "", "no implicit Main PLC before discovery");
            Reject<InvalidDataException>(initial.Validate, "project path alone is not a binding");
            Reject<UnauthorizedAccessException>(() => initial.ForPlc("Main"), "no grants before discovery");
            Reject<InvalidDataException>(() => new Policy().SetPlcs(new PlcInfo[0], "Main"), "empty PLC list");
            Reject<InvalidDataException>(() => new Policy().SetPlcs(new[] { plcs[0], new PlcInfo("Main", "CPU2") },
                "Main"), "ambiguous PLC name");
            Reject<InvalidDataException>(() => new Policy().SetPlcs(plcs, "Other"), "invalid default PLC");
            var p = new Policy { Project = project, Until = 100 };
            p.SetPlcs(plcs, "Sub");
            p.Adapter = "Example";
            p.Number = 2;
            Check(Parse("status").PlcName == null && p.PlcName == "Sub" && p.CpuType == "CPU2", "default PLC");
            var status = Parse("status", "--plc", "Main");
            var main = p.ForPlc(status.PlcName);
            Check(main.PlcName == "Main" && main.CpuType == "CPU1" && p.PlcName == "Sub", "request-local selection");
            Reject<UnauthorizedAccessException>(() => p.ForPlc("main"), "PLC name is case-sensitive");
            Reject<UnauthorizedAccessException>(() => p.ForPlc("Other"), "unapproved PLC");
            Reject<UnauthorizedAccessException>(() => status.NeedsConfirmation(p, 0), "explicit selection cannot fall back");
            var search = Parse("search", "--plc", "Main");
            Check(!Parse("adapters", "--plc", "Main").NeedsConfirmation(main, 0), "list adapters for a second PLC");
            Reject<InvalidDataException>(() => search.NeedsConfirmation(main, 0), "cannot borrow default adapter");
            p.Modes["physical-deploy"] = Mode.Allow;
            var preview = new Request(new[] { "search", "--plc", "Main" }, new NetworkCard("Draft", 4));
            Reject<UnauthorizedAccessException>(() => preview.NeedsConfirmation(p, 0), "draft adapter still requires the selected PLC");
            Check(!preview.NeedsConfirmation(main, 0) && preview.SearchCard(main).Matches("Draft", 4) &&
                main.Adapter.Length == 0 && p.Adapter == "Example" && p.Number == 2, "unsaved search without rebinding");
            var apply = Parse("apply", "--plc", "Main", "scl:examples/Echo.scl");
            Check(apply.PlcName == "Main" && apply.Sources.Single() == "scl:examples/Echo.scl" &&
                apply.Includes("trial") && apply.Includes("compile"), "PLC selector is not an import input");
            foreach (var text in new[] { "status --plc", "status --plc Main --plc Sub", "download-all --plc --stop",
                "download-all --stop --plc Main", "apply --plc Main", "trial scl:examples/Echo.scl --plc Sub" })
                Reject<ArgumentException>(() => Parse(text.Split(' ')), text);

            Check(!status.NeedsConfirmation(main, 0) && !Parse("status").NeedsConfirmation(p, 0),
                "offline permission shared before binding addresses");
            p.IP = "192.0.2.42";
            p.Mac = "02:00:00:00:00:42";
            Check(!Parse("probe").NeedsConfirmation(p, 0), "bound default PLC");
            Check(!status.NeedsConfirmation(main, 0), "unbound PLC still supports offline work");
            Reject<UnauthorizedAccessException>(() => Parse("probe", "--plc", "Main").NeedsConfirmation(main, 0),
                "no implicit use of default target");
            foreach (var key in new[] { "download-changes", "download-software", "download-all" })
            {
                var download = Parse(key, "--plc", "Main", "--stop");
                Check(download.PlcName == "Main" && download.Includes("stop") && download.VerifyTarget &&
                    download.Includes("archive"), "explicit PLC preserves download dependencies");
                Reject<UnauthorizedAccessException>(() => download.NeedsConfirmation(main, 0),
                    "unbound PLC cannot use shared " + key);
            }
            main.Adapter = p.Adapter;
            main.Number = p.Number;
            main.IP = p.IP;
            main.Mac = "02:00:00:00:00:41";
            Reject<InvalidDataException>(p.Validate, "duplicate IP across PLCs");
            main.IP = "192.0.2.41";
            main.Mac = "02-00-00-00-00-42";
            Reject<InvalidDataException>(p.Validate, "duplicate normalized MAC across PLCs");
            main.Mac = "02:00:00:00:00:41";
            Check(!search.NeedsConfirmation(main, 0), "two PLCs can share an adapter");
            main.Adapter = "";
            var manual = Policy.Decode(p.Encode());
            Check(manual.ForPlc("Main").IP == main.IP && !manual.ForPlc("Main").HasTarget && manual.HasTarget,
                "a manual address can be saved independently of the other PLC's adapter and grants");
            foreach (string command in new[] { "probe", "download-changes", "download-software", "download-all" })
                Reject<UnauthorizedAccessException>(() => Parse(command, "--plc", "Main").NeedsConfirmation(manual.ForPlc("Main"), 0),
                    "no fallback to another adapter for " + command);
            Check(!Parse("download-all").NeedsConfirmation(manual, 0), "ready target still usable");
            main.Adapter = "Other";
            main.Number = 3;
            var restored = Policy.Decode(p.Encode());
            var selected = restored.ForPlc("Main");
            Check(restored.Plcs.Length == 2 && restored.PlcName == "Sub" && restored.IP == p.IP &&
                selected.IP == main.IP && selected.Mac == main.Mac && selected.CpuType == "CPU1",
                "multiple targets retain default and addresses");
            Check(preview.SearchCard(selected).Matches("Draft", 4) && search.SearchCard(selected).Matches("Other", 3) &&
                Parse("search").SearchCard(restored).Matches("Example", 2), "panel search cannot redirect saved requests");
            var request = Parse("download-all", "--plc", "Main", "--stop");
            Check(!request.NeedsConfirmation(selected, 99), "shared grants apply to bound second PLC");
            Reject<UnauthorizedAccessException>(() => request.NeedsConfirmation(selected, 100), "shared expiry");
            restored.Modes["physical-deploy"] = Mode.Deny;
            Reject<UnauthorizedAccessException>(() => request.NeedsConfirmation(selected, 99), "shared revocation");
        }

        private static void CheckPermissions(DirectoryInfo root)
        {
            var p = new Policy {
                Project = Path.Combine(root.FullName, "Example.ap21"),
                SourceRoot = root.FullName
            };
            p.SetPlcs(new[] { new PlcInfo("ExampleController", "OrderNumber:EXAMPLE/V1.0") }, "ExampleController");
            File.WriteAllText(p.Project, "Offline test placeholder");
            p.RequireProject();
            CheckDiscovery(p.Project);
            CheckPlcs(p.Project);
            Check(p.Sources().FullName == root.FullName, "bound local source");
            Reject<InvalidDataException>(() => new Policy().RequireProject(), "unbound project");
            Reject<InvalidDataException>(() => new Policy { Project = @"..\other.ap21" }.Validate(), "relative project");
            Reject<InvalidDataException>(() => new Policy { Project = @"\\shared\test\Example.ap21" }.Validate(), "remote project");
            Reject<InvalidDataException>(() => new Policy { SourceRoot = @"C:\" }.Validate(), "drive root");
            Reject<InvalidDataException>(() => new Policy { Project = @"C:\test.ap20" }.Validate(), "wrong version");
            foreach (var op in Policy.Actions)
                Check(p.Modes[op.Key] == Mode.Deny, "default " + op.Key);
            var status = Parse("status");
            Check(!status.NeedsConfirmation(p, 0), "offline status");
            p.Modes["deploy"] = Mode.Ask;
            Check(Parse("compile").NeedsConfirmation(p, 0), "ask");
            p.Modes["deploy"] = Mode.Allow;
            Check(!Parse("compile").NeedsConfirmation(p, 0), "allow");
            p.Modes["deploy"] = Mode.Deny;
            Reject<UnauthorizedAccessException>(() => Parse("compile").NeedsConfirmation(p, 0), "deny");
            Reject<UnauthorizedAccessException>(() => Parse("probe").NeedsConfirmation(p, 0), "probe requires a bound PLC");

            p.IP = "192.0.2.42"; p.Mac = "02:00:00:00:00:42"; p.Adapter = "TEST"; p.Until = 100;
            foreach (var op in Policy.Actions) p.Modes[op.Key] = Mode.Allow;
            var encoded = p.Encode();
            var text = Encoding.UTF8.GetString(encoded);
            Check(text.StartsWith("OpennessDesk/12\n", StringComparison.Ordinal), "target matrix version");
            Check(!text.Contains("\nsearch=") && !text.Contains("\nadapters=") && !text.Contains("\nprobe="),
                "no persisted discovery or verification grants");
            foreach (var prior in new[] { "OpennessDesk/1", "OpennessDesk/2", "OpennessDesk/3", "OpennessDesk/8",
                "OpennessDesk/9", "OpennessDesk/10" })
                Reject<InvalidDataException>(() => Policy.Decode(Encoding.UTF8.GetBytes(text.Replace(Policy.Format, prior))),
                    "reject old authorization format " + prior);
            var loaded = Policy.Decode(encoded);
            loaded.Plcs[0].CpuType = "";
            Reject<UnauthorizedAccessException>(() => Parse("probe").NeedsConfirmation(loaded, 1), "field requires CPU identity");
            loaded.Plcs[0].CpuType = p.CpuType;
            Check(loaded.Target == p.Target && loaded.Until == 100 && loaded.Project == p.Project &&
                loaded.PlcName == p.PlcName && loaded.CpuType == p.CpuType && loaded.SourceRoot == p.SourceRoot,
                "in-memory round trip");
            Reject<InvalidDataException>(() => Policy.Decode(new byte[0]), "incomplete policy");

            foreach (var key in new[] { "download-changes", "download-software", "download-all" })
            {
                var req = Parse(key, "--stop", "--start");
                Check(req.Field && req.Download && req.VerifyTarget && req.Required.Length == 4 &&
                    new[] { key, "archive", "stop", "start" }.All(req.Includes), key);
                Check(!req.NeedsConfirmation(loaded, 99), "before expiry");
                Reject<UnauthorizedAccessException>(() => req.NeedsConfirmation(loaded, 100), "at expiry");
                Reject<UnauthorizedAccessException>(() => req.NeedsConfirmation(loaded, 101), "after expiry");
                var plain = Parse(key);
                Check(plain.VerifyTarget && plain.Required.Length == 2 && plain.Includes(key) &&
                    plain.Includes("archive"), "plain download verifies target with only download and archive grants");
                loaded.Modes["physical-deploy"] = Mode.Ask;
                Check(req.NeedsConfirmation(loaded, 99) && plain.NeedsConfirmation(loaded, 99), "one target grant with and without stop/start");
                loaded.Modes["physical-deploy"] = Mode.Deny;
                Reject<UnauthorizedAccessException>(() => req.NeedsConfirmation(loaded, 99), "deploy denied");
                Reject<UnauthorizedAccessException>(() => plain.NeedsConfirmation(loaded, 99), "plain deploy denied");
                loaded.Modes["physical-deploy"] = Mode.Allow;
            }
            Check(!status.NeedsConfirmation(loaded, 101), "offline unaffected by expiry");
            var apply = Parse("apply", "scl:examples/Echo.scl");
            Check(apply.Sources.Length == 1 && apply.Required.Select(a => a.Key).SequenceEqual(
                new[] { "code-edit", "copy-edit", "trial", "compile", "archive", "save" }), "apply prerequisites");
            loaded.Modes["deploy"] = Mode.Deny;
            foreach (var req in new[] { apply, Parse("trial"), Parse("compile") })
                Reject<UnauthorizedAccessException>(() => req.NeedsConfirmation(loaded, 99), "offline compile required");
            Check(!Parse("download-all").NeedsConfirmation(loaded, 99), "independent field grant");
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
            try { return RunSuite(args); }
            catch (Exception failure)
            {
                // A missing dependency may prevent the CLR from formatting a stack trace.
                for (var ex = failure; ex != null; ex = ex.InnerException)
                    Console.Error.WriteLine(ex.GetType().Name + " " + ex.Message);
                try { Console.Error.WriteLine(failure.StackTrace); } catch (Exception) { }
                return 1;
            }
        }
        private static int RunSuite(string[] args)
        {
            if (args.Length != 1 || !Path.IsPathRooted(args[0])) throw new ArgumentException("Expected an absolute test directory");
            var root = new DirectoryInfo(args[0]);
            if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0 ||
                root.EnumerateFileSystemInfos().Any()) throw new ArgumentException("Expected a new empty test directory");
            AppDomain.CurrentDomain.AssemblyResolve += Program.Resolve;
            UpdateChecks();
            CheckPathsAndTrust(root);
            CheckPasswordBinding(root);
            CheckSessionSelection(root);
            CheckTargets();
            CheckUpgrade(root.FullName);
            CheckSplit(root.FullName);
            CheckConfirmations();
            CheckImportPlan(root.FullName);
            CheckBridge(root.FullName);
            CheckHardwareOps();
            CheckRuntimeOps();
            CheckWebCredential();
            CheckWebOps();
            CheckWebApi();
            if (Environment.GetEnvironmentVariable("OPENNESSDESK_TEST_LOOPBACK") == "1") CheckWebTls();
            CheckProgramOps(root.FullName);
            CheckDirectDelete();
            CheckRetirement(root.FullName);
            CheckRetireTags();
            CheckReferenceTypes();
            CheckPermissions(root);
            foreach (var cmd in new[] { "start", "stop", "unknown", "apply", "compile --force",
                "adapters --yes", "adapters TEST", "search --stop", "search TEST",
                "probe --start", "status --yes", "download-software --yes", "download-all --stop --stop" })
                Reject<ArgumentException>(() => Parse(cmd.Split(' ')), cmd);
            CheckImports(root);
            CheckBindings(root.FullName);
            Console.WriteLine("PASS " + checks + " offline checks");
            return 0;
        }
    }
}
