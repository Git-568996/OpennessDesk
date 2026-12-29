using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Online;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Types;

namespace OpennessDesk
{
    internal sealed partial class Portal
    {
        private readonly Project project;
        private readonly Device[] devices;
        private readonly DeviceItem cpu;
        private readonly PlcSoftware sw;
        private readonly OnlineProvider online;

        private static IEnumerable<Device> Devices(DeviceUserGroup group) =>
            group.Devices.Concat(group.Groups.SelectMany(Devices));

        private static IEnumerable<DeviceItem> Items(DeviceItem item) =>
            new[] { item }.Concat(item.DeviceItems.SelectMany(Items));

        private static Device[] ProjectDevices(Project p) =>
            p.Devices.Concat(p.DeviceGroups.SelectMany(Devices))
                .Concat(p.UngroupedDevicesGroup.Devices).Distinct().ToArray();

        // Discovery and subsequent operations must resolve exactly the same PLC software objects.
        private static IEnumerable<(DeviceItem Item, PlcSoftware Plc)> Controllers(IEnumerable<Device> devices)
        {
            foreach (var item in devices.SelectMany(d => d.DeviceItems).SelectMany(Items))
                if (item.GetService<SoftwareContainer>()?.Software is PlcSoftware plc)
                    yield return (item, plc);
        }

        private static IEnumerable<PlcBlock> Blocks(PlcBlockGroup group) =>
            group.Blocks.Concat(group.Groups.SelectMany(Blocks));

        internal static IEnumerable<PlcType> Types(PlcTypeGroup group) =>
            group.Types.Concat(group.Groups.SelectMany(Types));

        private Portal(Project p, Policy policy)
        {
            project = p;
            devices = ProjectDevices(p);
            var plcs = Controllers(devices).Where(item => item.Plc.Name == policy.PlcName).ToArray();
            if (plcs.Length != 1 || (policy.CpuType.Length > 0 && plcs[0].Item.TypeIdentifier != policy.CpuType))
                throw new InvalidOperationException("PLC 软件名不存在、不唯一或 CPU 型号不匹配。");
            sw = plcs[0].Plc;
            cpu = plcs[0].Item;
            online = cpu.GetService<OnlineProvider>();
            Offline();
        }

        private void Offline(bool clean = false)
        {
            if (online == null || online.State != OnlineState.Offline)
                throw new InvalidOperationException("未确认工程离线，已停止。不会切换现有连接状态。");
            if (clean && project.IsModified)
                throw new InvalidOperationException("工程有未保存的修改。" + ProjectTrace.Review);
        }

        private static IEnumerable<(string Kind, int Number, string Name, bool Consistent)> Structure(
            IEnumerable<PlcBlock> blocks, IEnumerable<PlcType> types)
        {
            foreach (var block in blocks)
                yield return (block.GetType().Name, block.Number, block.Name, block.IsConsistent);
            foreach (var type in types)
                yield return ("UDT", 0, type.Name, type.IsConsistent);
        }

        private string StructureId() => ImportRun.StructureId(Structure(Blocks(sw.BlockGroup), Types(sw.TypeGroup)));

        private void Status()
        {
            Console.WriteLine($"{sw.Name}   {cpu.TypeIdentifier}   TIA={online.State}   Modified={project.IsModified}");
            var blocks = Blocks(sw.BlockGroup).ToArray();
            var types = Types(sw.TypeGroup).ToArray();
            Console.WriteLine($"Blocks={blocks.Length}   Types={types.Length}");
            try
            {
                var rows = Structure(blocks, types).ToArray();
                foreach (var row in rows.Where(x => !x.Consistent))
                    Console.WriteLine("Inconsistent " + (row.Kind == "UDT" ? "UDT " : "") + row.Name);
                Console.WriteLine("StructureSHA256=" + ImportRun.StructureId(rows) +
                    "  仅核对块类别、编号、块和类型名称及一致性，不代表内容相同。");
            }
            catch
            {
                Console.Error.WriteLine("StructureSHA256=Unknown  无法读取完整的对象状态。");
                throw;
            }
            Field.ListInterfaces(cpu);
            Offline();
            Console.WriteLine("StatusEnd Modified=" + project.IsModified);
        }

        private FileInfo Archive(DirectoryInfo folder, string name, out string digest, ProjectTrace trace = null)
        {
            trace?.RequireClean("BeforeArchive");
            Offline(true);
            var file = new FileInfo(Path.Combine(folder.FullName, name + ".zap21"));
            if (file.Exists) throw new IOException("归档已存在。");
            try { project.Archive(folder, file.Name, ProjectArchivationMode.Compressed); }
            catch { trace?.Observe("ArchiveFailed"); throw; }
            trace?.RequireClean("AfterArchive");
            Offline(true);
            file.Refresh();
            if (!file.Exists || file.Length == 0) throw new IOException("博图未创建有效归档。");
            Paths.RejectLink(file.FullName);
            digest = Paths.Hash(file.FullName);
            string proof = file.FullName + "  SHA-256 " + digest;
            Console.WriteLine(proof);
            Paths.Log("archive", proof);
            return file;
        }

        private static void Messages(IEnumerable<CompilerResultMessage> list)
        {
            foreach (var m in list)
            {
                if (m.ErrorCount + m.WarningCount > 0) Console.WriteLine($"{m.State}  {m.Path}  {m.Description}");
                Messages(m.Messages);
            }
        }

        private void Consistent()
        {
            if (Blocks(sw.BlockGroup).Any(b => !b.IsConsistent) || Types(sw.TypeGroup).Any(t => !t.IsConsistent))
                throw new InvalidOperationException("PLC 有不一致的块或类型。");
        }

        private void CheckResult(CompilerResult result, string stage, string audit)
        {
            string summary = $"{stage}  {sw.Name} {result.State}  errors={result.ErrorCount}  warnings={result.WarningCount}";
            Console.WriteLine(summary);
            if (audit != null) Paths.Log(audit, summary);
            Messages(result.Messages);
            if (result.State == CompilerResultState.Error || result.ErrorCount != 0 || result.WarningCount != 0)
                throw new InvalidOperationException("编译出现错误或警告，未继续保存。");
        }

        private string Compile(string stage, string audit = null)
        {
            Offline();
            CheckResult(sw.GetService<ICompilable>().Compile(), stage, audit);
            Consistent();
            return StructureListing();
        }

        private string StructureListing()
        {
            return string.Join("\n", Blocks(sw.BlockGroup).Select(b => $"{b.GetType().Name} {b.Number} {b.Name}")
                .Concat(Types(sw.TypeGroup).Select(t => "UDT " + t.Name)).OrderBy(n => n, StringComparer.Ordinal));
        }

        private ICompilable TypeCompiler() => sw.TypeGroup.GetService<ICompilable>() ??
            throw new InvalidOperationException("当前 PLC 不提供类型组编译服务，已停止。");

        private string ImportAndCompile(Request req, Imports inputs, ExclusiveAccess access, DirectoryInfo folder,
            Action check, TrialCopy copy, string expected, Action afterSave = null,
            RetireRun retirement = null, IRetireStore store = null)
        {
            bool original = copy == null;
            inputs?.RequirePermissions(req);
            string scope = original ? "ORIGINAL" : "COPY";
            string audit = req.TrialDownload || retirement != null ? req.Command : null;
            if (req.RetirePath != null || inputs?.Retirement != null || retirement != null)
            {
                if (original || inputs?.Retirement == null || retirement == null || store == null)
                    throw new UnauthorizedAccessException("退役仅限本次已验证的还原副本。");
                inputs.Retirement.RequireScope(req, copy, sw.Name);
            }
            void Guard()
            {
                check();
                copy?.RequirePath(project.Path);
                Offline();
            }
            var run = new ImportRun(!original, () => { Guard(); return project.IsModified; }, line => {
                Paths.Log(req.Command, line);
                Console.WriteLine(line);
            });
            try
            {
                Guard();
                if (original || retirement != null) Offline(true);
                run.Mark("BeforeImport", req.Command == "apply" ? " StructureSHA256=" + StructureId() : "");
                if (retirement != null)
                {
                    run.Stage = "RetireBaseline";
                    Consistent();
                    retirement.Inspect(store, false);
                }
                if (inputs != null && inputs.Count > 0)
                {
                    if (inputs.TypeCount > 0) TypeCompiler();
                    var staging = folder.CreateSubdirectory("inputs");
                    run.Import(inputs, Guard, part => {
                            // The first write still requires a clean project. The second
                            // transaction follows our own type changes under the same lock.
                            if (original && (inputs.TypeCount == 0 || part == "Types")) Offline(true);
                            return access.Transaction(project, "OpennessDesk import " + part);
                        },
                        (start, end) => inputs.Apply(sw, staging, start, end, run),
                        transaction => transaction.CanCommit, transaction => transaction.CommitOnDispose(), () => {
                            CheckResult(TypeCompiler().Compile(), scope + "_TYPES", audit);
                            if (Types(sw.TypeGroup).Any(t => !t.IsConsistent))
                                throw new InvalidOperationException("编译后仍有不一致的 PLC 类型，已停止后续导入。");
                        });
                }
                if (retirement != null)
                {
                    run.Mark("RetirePreflight");
                    Guard();
                    Compile("BEFORE_RETIRE", audit);
                    retirement.Inspect(store, true);
                    if (!req.ReviewRetire)
                        run.Retire(retirement, store, Guard, part => access.Transaction(project, "OpennessDesk " + part),
                            tx => tx.CanCommit, tx => tx.CommitOnDispose());
                }
                string actual = run.Finish(Guard, () => {
                        if (original && inputs == null) Offline(true);
                        var result = Compile(scope, audit);
                        if (retirement != null)
                        {
                            run.Stage = "RetireVerify";
                            retirement.Verify(store, "Compiled");
                        }
                        return result;
                    }, expected,
                    () => project.Save(), () => {
                        Offline(true);
                        if (req.Cleanup) retirement.Verify(store, "Saved");
                    });
                RecordSave();
                if (afterSave != null)
                {
                    run.Stage = "FinalArchive";
                    afterSave();
                }
                return actual;
            }
            catch (Exception ex)
            {
                string Review() { Guard(); return StructureId(); }
                run.Failed(ex, req.Command == "apply" ? (Func<string>)Review : null);
                throw;
            }
        }

        private void Save(Action check)
        {
            check();
            Offline();
            project.Save();
            Offline(true);
            RecordSave();
        }

        private void RecordSave()
        {
            Console.WriteLine("SAVED " + project.Path.FullName);
            Paths.Log("saved", project.Path.FullName);
        }

        private void CheckSimulation()
        {
            if (project.GetService<PlcSimulationSettingsProvider>()?.IsSimulationDuringBlockCompilationEnabled != true)
                throw new InvalidOperationException("仿真下载要求工程启用“编译块时支持仿真”，请在博图中核对并重新编译。");
        }

        private static string Trial(Request req, Policy policy, FileInfo archive, string digest, DirectoryInfo folder, Imports inputs,
            Action check, Action<Portal, TrialCopy> download = null, Action<RetireRun> completed = null)
        {
            if (req.Cleanup != (completed != null) || (req.Cleanup && download != null))
                throw new UnauthorizedAccessException("原工程清理必须单独验证副本，禁止下载。");
            check();
            var dest = Paths.NewFolder(folder.FullName, "copy");
            Console.WriteLine("Restore " + dest.FullName);
            var plan = inputs?.Retirement;
            string audit = download != null || plan != null ? req.Command : null;
            RetireRun retirement = null;
            IRetireStore Store(Portal owner, TrialCopy trialCopy)
            {
                if (plan == null) return null;
                plan.RequireScope(req, trialCopy, owner.sw.Name);
                return new PlcRetireStore(policy.Project, owner.cpu.TypeIdentifier, owner.sw, plan, () => {
                    check();
                    trialCopy.RequirePath(owner.project.Path);
                    owner.Offline();
                }, folder);
            }
            using (var tia = new TiaPortal(TiaPortalMode.WithoutUserInterface))
            {
                Project p;
                using (TrialCopy.OpenArchive(archive, digest))
                {
                    check();
                    p = tia.Projects.Retrieve(archive, dest);
                }
                TrialCopy trial;
                string expected;
                try
                {
                    trial = new TrialCopy(dest, policy.Project, p.Path);
                    Console.WriteLine("TrialCopy=" + trial.Path.FullName);
                    if (audit != null) Paths.Log(audit, "copy " + trial.Path.FullName + "  Before SHA-256 " + digest);
                    using (var access = tia.ExclusiveAccess("OpennessDesk trial"))
                    {
                        check();
                        trial.RequirePath(p.Path);
                        var copy = new Portal(p, policy);
                        if (download != null) copy.CheckSimulation();
                        if (plan != null)
                            retirement = new RetireRun(plan, req, trial, copy.sw.Name, line => {
                                Paths.Log(req.Command, line);
                                Console.WriteLine(line);
                            });
                        expected = copy.ImportAndCompile(req, inputs, access, folder, check, trial, null,
                            retirement: retirement, store: Store(copy, trial));
                    }
                }
                finally { p.Close(); }
                check();
                trial.RequirePath(trial.Path);
                p = tia.Projects.Open(trial.Path);
                try
                {
                    using (tia.ExclusiveAccess("OpennessDesk verify trial"))
                    {
                        check();
                        trial.RequirePath(p.Path);
                        var copy = new Portal(p, policy);
                        if (download != null || retirement != null) copy.Offline(true);
                        if (download != null) copy.CheckSimulation();
                        var store = Store(copy, trial);
                        retirement?.Verify(store, "ReopenBeforeCompile");
                        string actual = copy.Compile("REOPENED", audit);
                        trial.Verify(p.Path, expected, actual);
                        retirement?.Verify(store, "Reopened");
                        if (download != null)
                        {
                            // Only this newly restored, exclusively owned copy can be saved here.
                            if (p.IsModified) copy.Save(() => { check(); trial.RequirePath(p.Path); });
                            check();
                            trial.RequirePath(p.Path);
                            retirement?.Verify(store, "BeforeVerifiedArchive");
                            download(copy, trial);
                        }
                    }
                }
                finally { p.Close(); }
                if (req.ReviewRetire)
                {
                    check();
                    retirement.PublishReview(folder);
                }
                completed?.Invoke(retirement);
                return expected;
            }
        }

        internal static DirectoryInfo OutputRoot(string category)
        {
            Paths.RejectLink(Paths.Documents);
            var root = Directory.CreateDirectory(Path.Combine(Paths.Documents, "OpennessDesk"));
            Paths.RejectLink(root.FullName);
            return root.CreateSubdirectory(category);
        }

        private void Cleanup(Request req, Policy policy, Imports inputs, ExclusiveAccess access, DirectoryInfo folder,
            Action check, ProjectTrace trace)
        {
            var plan = inputs.Retirement;
            plan.RequireCleanup(req, sw.Name);
            if (inputs.Count != 0 || trace == null || string.IsNullOrWhiteSpace(policy.CpuType))
                throw new UnauthorizedAccessException("清理必须绑定 CPU 型号且不能包含导入。");
            void Guard()
            {
                check();
                if (sw.Name != policy.PlcName || cpu.TypeIdentifier != policy.CpuType)
                    throw new InvalidDataException("原工程 PLC 或 CPU 型号已变化。");
                Offline();
            }
            void Ready()
            {
                Guard();
                Offline(true);
                var match = Controllers(ProjectDevices(project)).Where(c => c.Plc.Name == policy.PlcName).ToArray();
                if (match.Length != 1 || !cpu.Equals(match[0].Item) || !sw.Equals(match[0].Plc))
                    throw new InvalidDataException("原工程 CPU 或 PLC 对象不再唯一匹配。");
            }
            void Audit(string message)
            {
                Paths.Log(req.Command, message);
                Console.WriteLine(message);
            }
            Ready();
            plan.SaveEvidence(folder);
            var original = RetireRun.ForCleanup(plan, req, sw.Name, Audit);
            var store = new PlcRetireStore(policy.Project, cpu.TypeIdentifier, sw, plan, Guard, folder);
            var run = new ImportRun(false, () => project.IsModified, Audit);
            FileInfo before = null;
            try
            {
                run.Mark("CleanupBaseline", " ManifestSHA256=" + plan.Hash + " Folder=" + folder.FullName);
                Consistent();
                var structure = StructureId();
                original.Inspect(store, false);
                Ready();
                run.Mark("BeforeArchive");
                before = Archive(folder, "Before", out string digest, trace);
                run.Mark("CleanupRehearsal");
                RetireRun copy = null;
                string expected = Trial(req, policy, before, digest, Paths.NewFolder(folder.FullName, "trial"),
                    inputs, Ready, completed: proof => copy = proof);
                Ready();
                using (plan.PinCleanup(policy.Sources()))
                using (TrialCopy.OpenArchive(before, digest))
                {
                    run.Mark("CleanupRecheck");
                    if (StructureId() != structure) throw new InvalidDataException("原工程结构已变化。");
                    original.AcceptRehearsal(copy, store);
                    run.Retire(original, store, Guard, part => {
                        Ready();
                        return access.Transaction(project, "OpennessDesk cleanup");
                    }, tx => tx.CanCommit, tx => tx.CommitOnDispose());
                    run.Finish(Guard, () => {
                        var result = Compile("ORIGINAL_CLEANUP", req.Command);
                        original.Verify(store, "Compiled");
                        return result;
                    }, expected, () => project.Save(), () => {
                        Ready();
                        original.Verify(store, "Saved");
                    });
                    RecordSave();
                    run.Mark("FinalArchive");
                    Ready();
                    Archive(folder, "Final", out _, trace);
                    run.Mark("CleanupCompleted", " ManifestSHA256=" + plan.Hash);
                }
            }
            catch (Exception ex)
            {
                run.Failed(ex);
                if (before != null) ImportRun.Warn("清理未完成，请先核对事务、保存和工程状态，勿自动重试。未自动还原。写前归档 " + before.FullName);
                throw;
            }
        }

        private void Run(Request req, Policy policy, Imports inputs, ExclusiveAccess access, Action check,
            Action<string> authorize, ProjectTrace trace, PwmPlan pwm)
        {
            void CheckOriginal()
            {
                check();
                if (!Paths.Same(project.Path.FullName, policy.Project)) throw new IOException("原工程路径变化。");
                Paths.RejectLink(policy.Project);
            }
            void OriginalReady()
            {
                CheckOriginal();
                Offline(true);
            }

            check();
            if ((req.RetirePath != null) != (inputs?.Retirement != null) ||
                (req.RetirePath != null && req.Command != "trial" && !req.TrialDownload && !req.Cleanup))
                throw new UnauthorizedAccessException("退役请求与副本操作不符。");
            Action trialGuard = req.RetirePath == null ? check : (Action)OriginalReady;
            if (req.Bridge != null)
            {
                RunBridge(req, inputs, access, CheckOriginal);
                return;
            }
            if (req.Command == "status") { Status(); return; }
            trace?.RequireClean("ControllerSelected");
            Offline(!req.ExportCurrent);
            if (req.Runtime != null)
            {
                OriginalReady();
                req.Runtime.Execute(cpu, policy, OriginalReady);
                return;
            }
            if (req.Command == "probe") { Field.Run(cpu, req, policy, check, trace, OriginalReady); return; }
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            if (req.Pwm)
            {
                if (inputs != null || req.Download || (pwm == null) != (req.Command == "pwm-status"))
                    throw new UnauthorizedAccessException("PWM 请求范围不符。");
                RunPwm(req, policy, pwm, stamp, OriginalReady, trace);
                return;
            }
            if (req.Command == "export")
            {
                CheckOriginal();
                bool modified = project.IsModified;
                var root = OutputRoot("Exports");
                var output = Paths.NewFolder(root.FullName, stamp);
                Console.WriteLine("EXPORT " + output.FullName);
                string state = $"CurrentSession={req.ExportCurrent} Modified={modified}";
                Console.WriteLine(state);
                Paths.Log("export", state + " " + output.FullName);
                Snapshot.Export(sw, devices, output);
                CheckOriginal();
                Offline(!req.ExportCurrent);
                if (project.IsModified != modified)
                    throw new InvalidOperationException("导出期间工程修改标志变化，请核对结果。");
                return;
            }
            string note = req.TrialDownload
                ? "\r\n已独占锁定已保存的原工程。将分别归档原工程和验证后的副本，仅向上述本机 Softbus 实例下载副本的全部软件。请核实输入及仿真隔离。"
                : "\r\n已独占锁定已保存的工程。下载可能立即影响设备。请核实目标、程序版本及现场安全条件。";
            if (req.Download)
            {
                if (policy.Kind != BindingKind.Physical) CheckSimulation();
                Consistent();
            }
            check();
            var parent = OutputRoot("Archives");
            var folder = Paths.NewFolder(parent.FullName, stamp + "-Openness");
            if (req.Cleanup)
            {
                Cleanup(req, policy, inputs, access, folder, CheckOriginal, trace);
                return;
            }
            var before = Archive(folder, "Before", out string digest, trace);
            if (req.Command == "archive") return;
            if (req.Download)
            {
                authorize(note + "\r\n本次归档  " + before.FullName + "\r\nSHA-256  " + digest);
                trace.RequireClean("DownloadAuthorized");
                OriginalReady();
                if (req.TrialDownload)
                {
                    // Pin the local instance across both compiles. Keep the original policy for
                    // rechecks and credential binding. Never switch to a different project grant.
                    check();
                    var endpoint = Softbus.Verify(policy, Softbus.List());
                    var trialFolder = Paths.NewFolder(folder.FullName, "trial");
                    Trial(req, policy, before, digest, trialFolder, inputs, trialGuard,
                        (copy, trial) => {
                            void Ready()
                            {
                                trace.RequireClean("BeforeCopySubmit");
                                OriginalReady();
                                trial.RequirePath(copy.project.Path);
                                copy.Offline(true);
                                copy.CheckSimulation();
                            }
                            var copyTrace = ProjectTrace.For(req, true, () => copy.project.IsModified);
                            copyTrace.RequireClean("ReopenedVerified");
                            trace.RequireClean("AfterRecompile");
                            var verified = copy.Archive(trialFolder, "Verified", out string hash, copyTrace);
                            using (TrialCopy.OpenArchive(verified, hash))
                            {
                                Paths.Log(req.Command, "verified " + trial.Path.FullName + "  archive " +
                                    verified.FullName + "  SHA-256 " + hash + "  " + policy.Target);
                                Field.Run(copy.cpu, req, policy, check, copyTrace, Ready, endpoint.Id);
                            }
                        });
                    trace.Observe("AfterTrial");
                    return;
                }
                Field.Run(cpu, req, policy, check, trace, OriginalReady);
                return;
            }

            string expected = null;
            if (req.Includes("trial"))
            {
                expected = Trial(req, policy, before, digest, Paths.NewFolder(folder.FullName, "trial"), inputs, trialGuard);
                Offline(true);
                if (req.Command == "trial") return;
            }
            if (!req.Includes("compile")) throw new InvalidOperationException("缺少编译权限。");
            check();
            Offline(true);
            try
            {
                ImportAndCompile(req, inputs, access, folder, CheckOriginal, null, expected, () => {
                    CheckOriginal();
                    var final = Archive(folder, "Final", out _);
                    Console.WriteLine("Original saved, final archive: " + final.FullName);
                });
            }
            catch
            {
                ImportRun.Warn("请检查事务和保存阶段。工具未自动还原归档。写入前归档 " + before.FullName);
                throw;
            }
        }

        // A TiaPortalProcess is a diagnostic snapshot. Its Dispose closes the whole TIA
        // instance, even when we did not start or attach to it. Never take ownership of it.
        internal sealed class Endpoint
        {
            internal readonly int Pid;
            internal readonly TiaPortalMode Mode;
            internal readonly string Path;
            internal readonly Func<TiaPortal> Attach;

            internal Endpoint(int pid, TiaPortalMode mode, string path, Func<TiaPortal> attach)
            {
                Pid = pid;
                Mode = mode;
                Path = path;
                Attach = attach;
            }

            internal static Endpoint[] List() => TiaPortal.GetProcesses()
                .Select(s => new Endpoint(s.Id, s.Mode, s.ProjectPath?.FullName, s.Attach)).ToArray();

            internal static Endpoint Select(IEnumerable<Endpoint> endpoints, string path, bool requireUi)
            {
                var matches = endpoints.Where(s => s.Path != null && Paths.Same(s.Path, path)).ToArray();
                if (matches.Length > 1) throw new InvalidOperationException("同一工程存在多个会话，已取消。");
                var match = matches.SingleOrDefault();
                if (requireUi && (match == null || match.Mode != TiaPortalMode.WithUserInterface))
                    throw new InvalidOperationException("请先在博图 V21 界面中打开目标工程。\r\n" + path);
                return match;
            }

            internal bool RemainsOpen(IEnumerable<Endpoint> current) =>
                current.Any(s => s.Pid == Pid && s.Mode == Mode && s.Path != null && Paths.Same(s.Path, Path));

            private void VerifyDetached()
            {
                if (!RemainsOpen(List()))
                    throw new InvalidOperationException("断开后未找到原博图实例及工程。请核实状态，不要自动重试。");
                Paths.Log("detach", "verified original TIA PID=" + Pid + " mode=" + Mode);
            }

            internal void WithAttached(Action<TiaPortal, Project> work)
            {
                // Only release the TiaPortal client returned by Attach. The project belongs to the user.
                var client = Attach();
                try
                {
                    using (var tia = client)
                    {
                        var current = tia.GetCurrentProcess();
                        if (current.Id != Pid || current.Mode != Mode)
                            throw new InvalidOperationException("博图实例已变化，请核对目标。");
                        var project = tia.Projects.Single(p => Paths.Same(p.Path.FullName, Path));
                        work(tia, project);
                    }
                }
                catch
                {
                    // Preserve the operation error even if the portal is no longer reachable.
                    try { VerifyDetached(); }
                    catch (Exception ex) { Console.Error.WriteLine("无法核实原博图窗口，请勿自动重试。" + ex.Message); }
                    throw;
                }
                VerifyDetached();
            }
        }

        internal static int AttachOnly(string path)
        {
            Paths.RejectLink(path);
            var endpoint = Endpoint.Select(Endpoint.List(), path, true);
            endpoint.WithAttached((tia, project) => { });
            return endpoint.Pid;
        }

        internal static PlcInfo[] ListPlcs(string path)
        {
            void Check() => Policy.RequireProjectFile(path);
            Check();
            PlcInfo[] result = null;
            WithProject(path, false, "plcs", Check, (project, access, trace) =>
            {
                Check();
                // Retain duplicate names so the picker can flag ambiguous targets. No TIA object escapes the session.
                result = Controllers(ProjectDevices(project))
                    .Select(c => new PlcInfo(c.Plc.Name, c.Item.TypeIdentifier))
                    .OrderBy(c => c.Name, StringComparer.Ordinal).ToArray();
            });
            Check();
            return result;
        }

        internal static NetworkResult Execute(Request request, Policy p, Imports inputs, Action check, Action<string> authorize,
            PwmPlan pwm = null)
        {
            p.RequireProject();
            NetworkResult result = null;
            WithProject(p.Project, request.Field || request.Cleanup || request.PwmApply || request.Bridge != null || request.ExportCurrent,
                request.Command, check, (original, access, trace) =>
            {
                var portal = new Portal(original, p);
                check();
                if (request.Command == "adapters") result = Field.Adapters(portal.cpu);
                else if (request.Command == "search")
                {
                    portal.Offline(true);
                    result = Field.Search(portal.cpu, request.SearchCard(p), check);
                }
                else portal.Run(request, p, inputs, access, check, authorize, trace, pwm);
            }, request.VerifyTarget || request.RetirePath != null || request.Pwm ? request : null);
            return result;
        }

        private static void WithProject(string path, bool requireUi, string command, Action check,
            Action<Project, ExclusiveAccess, ProjectTrace> work, Request monitor = null)
        {
            var endpoint = Endpoint.Select(Endpoint.List(), path, requireUi);
            void Work(TiaPortal tia, Project original)
            {
                var trace = monitor == null ? null : ProjectTrace.For(monitor, false, () => original.IsModified);
                trace?.RequireClean("BeforeExclusive");
                try
                {
                    using (var access = tia.ExclusiveAccess("OpennessDesk " + command))
                    {
                        if (!Paths.Same(original.Path.FullName, path)) throw new IOException("工程路径变化。");
                        Console.WriteLine(original.Path.FullName);
                        trace?.RequireClean("Exclusive");
                        try { work(original, access, trace); }
                        finally { trace?.Observe("BeforeRelease"); }
                    }
                }
                finally { trace?.Observe("AfterExclusive"); }
            }

            check();
            if (endpoint != null)
            {
                Console.WriteLine("Attach PID " + endpoint.Pid);
                endpoint.WithAttached(Work);
                Console.WriteLine("Detached. Original TIA verified PID=" + endpoint.Pid);
                return;
            }
            Console.WriteLine("Open offline in private TIA");
            using (var owned = new TiaPortal(TiaPortalMode.WithoutUserInterface))
            {
                var original = owned.Projects.Open(new FileInfo(path));
                try { Work(owned, original); }
                finally { original.Close(); }
            }
        }
    }
}
