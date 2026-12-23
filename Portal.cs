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
    internal sealed class Portal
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

        private static IEnumerable<PlcType> Types(PlcTypeGroup group) =>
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
                throw new InvalidOperationException("工程有未保存改动，不会替你保存或放弃这些改动。");
        }

        private void Status()
        {
            var blocks = Blocks(sw.BlockGroup).ToArray();
            Console.WriteLine($"{sw.Name}   {cpu.TypeIdentifier}   TIA={online.State}   Modified={project.IsModified}");
            Console.WriteLine($"Blocks={blocks.Length}   Types={Types(sw.TypeGroup).Count()}");
            foreach (var b in blocks.Where(x => !x.IsConsistent)) Console.WriteLine("Inconsistent " + b.Name);
            Field.ListInterfaces(cpu);
        }

        private FileInfo Archive(DirectoryInfo folder, string name)
        {
            Offline(true);
            var file = new FileInfo(Path.Combine(folder.FullName, name + ".zap21"));
            if (file.Exists) throw new IOException("归档已存在。");
            project.Archive(folder, file.Name, ProjectArchivationMode.Compressed);
            Offline(true);
            file.Refresh();
            if (!file.Exists || file.Length == 0) throw new IOException("博图未创建有效归档。");
            string proof = file.FullName + "  SHA-256 " + Paths.Hash(file.FullName);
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

        private string Compile(string stage)
        {
            Offline();
            var result = sw.GetService<ICompilable>().Compile();
            Console.WriteLine($"{stage}  {sw.Name} {result.State}  errors={result.ErrorCount}  warnings={result.WarningCount}");
            Messages(result.Messages);
            if (result.State == CompilerResultState.Error || result.ErrorCount != 0 || result.WarningCount != 0)
                throw new InvalidOperationException("编译出现错误或警告，未继续保存。");
            Consistent();
            return string.Join("\n", Blocks(sw.BlockGroup).Select(b => $"{b.GetType().Name} {b.Number} {b.Name}")
                .Concat(Types(sw.TypeGroup).Select(t => "UDT " + t.Name)).OrderBy(n => n, StringComparer.Ordinal));
        }

        private void Import(Imports inputs, ExclusiveAccess access, DirectoryInfo folder, Action check)
        {
            if (inputs == null) return;
            check();
            Offline();
            using (var transaction = access.Transaction(project, "OpennessDesk import"))
            {
                inputs.Apply(sw, folder.CreateSubdirectory("inputs"));
                check();
                Offline();
                if (!transaction.CanCommit) throw new InvalidOperationException("博图事务不能提交。");
                transaction.CommitOnDispose();
            }
        }

        private void Save(Action check)
        {
            check();
            Offline();
            project.Save();
            Offline(true);
            Console.WriteLine("SAVED " + project.Path.FullName);
            Paths.Log("saved", project.Path.FullName);
        }

        private static string Trial(Policy policy, FileInfo archive, DirectoryInfo folder, Imports inputs, Action check)
        {
            check();
            var dest = Paths.NewFolder(folder.FullName, "copy");
            Console.WriteLine("Restore " + dest.FullName);
            using (var tia = new TiaPortal(TiaPortalMode.WithoutUserInterface))
            {
                var p = tia.Projects.Retrieve(archive, dest);
                FileInfo path = p.Path;
                string expected;
                try
                {
                    if (!path.FullName.StartsWith(dest.FullName + "\\", StringComparison.OrdinalIgnoreCase) ||
                        Paths.Same(path.FullName, policy.Project))
                        throw new IOException("博图返回了意外的副本路径。");
                    using (var access = tia.ExclusiveAccess("OpennessDesk trial"))
                    {
                        var copy = new Portal(p, policy);
                        copy.Import(inputs, access, folder, check);
                        expected = copy.Compile("COPY");
                        copy.Save(check);
                    }
                }
                finally { p.Close(); }
                p = tia.Projects.Open(path);
                try
                {
                    if (!Paths.Same(p.Path.FullName, path.FullName) || new Portal(p, policy).Compile("REOPENED") != expected)
                        throw new InvalidOperationException("重开后的副本对象清单不符。");
                }
                finally { p.Close(); }
                return expected;
            }
        }

        private static DirectoryInfo OutputRoot(string category)
        {
            Paths.RejectLink(Paths.Documents);
            var root = Directory.CreateDirectory(Path.Combine(Paths.Documents, "OpennessDesk"));
            Paths.RejectLink(root.FullName);
            return root.CreateSubdirectory(category);
        }

        private void Run(Request req, Policy policy, Imports inputs, ExclusiveAccess access, Action check,
            Action<string> authorize)
        {
            check();
            if (req.Command == "status") { Status(); return; }
            Offline(true);
            if (req.Command == "probe") { Field.Run(cpu, req, policy, check); return; }
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            if (req.Command == "export")
            {
                var root = OutputRoot("Exports");
                var output = Paths.NewFolder(root.FullName, stamp);
                Console.WriteLine("EXPORT " + output.FullName);
                Paths.Log("export", output.FullName);
                Snapshot.Export(sw, devices, output);
                Offline(true);
                return;
            }
            const string note = "\r\n已独占锁定已保存的工程。下载可能立即影响设备。请核实目标、程序版本及现场安全条件。";
            bool askArchive = policy.Modes["archive"] == Mode.Ask;
            if (req.Download)
            {
                if (policy.Kind != BindingKind.Physical &&
                    project.GetService<PlcSimulationSettingsProvider>()?.IsSimulationDuringBlockCompilationEnabled != true)
                    throw new InvalidOperationException("仿真下载要求工程启用“编译块时支持仿真”，请在博图中核对并重新编译。");
                Consistent();
                if (askArchive) authorize(note + "\r\n将先生成工程归档，再核对设备并下载。");
            }
            check();
            var parent = OutputRoot("Archives");
            var folder = Paths.NewFolder(parent.FullName, stamp + "-Openness");
            var before = Archive(folder, "Before");
            if (req.Command == "archive") return;
            if (req.Download)
            {
                if (!askArchive) authorize(note + "\r\n本次归档  " + before.FullName + "\r\nSHA-256  " + Paths.Hash(before.FullName));
                Offline(true);
                Field.Run(cpu, req, policy, check);
                return;
            }

            string expected = null;
            if (req.Includes("trial"))
            {
                expected = Trial(policy, before, Paths.NewFolder(folder.FullName, "trial"), inputs, check);
                Offline(true);
                if (req.Command == "trial") return;
            }
            if (!req.Includes("compile")) throw new InvalidOperationException("缺少编译权限。");
            check();
            Offline(true);
            try
            {
                Import(inputs, access, folder, check);
                string actual = Compile("ORIGINAL");
                if (expected != null && expected != actual)
                    throw new InvalidOperationException("原工程的块和类型与副本清单不符。");
                Save(check);
            }
            catch
            {
                Console.Error.WriteLine("请检查博图是否有未保存改动。未自动回滚。写入前归档 " + before.FullName);
                throw;
            }
            check();
            var final = Archive(folder, "Final");
            Console.WriteLine("Original saved, final archive: " + final.FullName);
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
            WithProject(path, false, "plcs", Check, (project, access) =>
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

        internal static NetworkResult Execute(Request request, Policy p, Imports inputs, Action check, Action<string> authorize)
        {
            p.RequireProject();
            NetworkResult result = null;
            WithProject(p.Project, request.Field, request.Command, check, (original, access) =>
            {
                var portal = new Portal(original, p);
                check();
                if (request.Command == "adapters") result = Field.Adapters(portal.cpu);
                else if (request.Command == "search")
                {
                    portal.Offline(true);
                    result = Field.Search(portal.cpu, request.SearchCard(p), check);
                }
                else portal.Run(request, p, inputs, access, check, authorize);
            });
            return result;
        }

        private static void WithProject(string path, bool requireUi, string command, Action check,
            Action<Project, ExclusiveAccess> work)
        {
            var endpoint = Endpoint.Select(Endpoint.List(), path, requireUi);
            void Work(TiaPortal tia, Project original)
            {
                using (var access = tia.ExclusiveAccess("OpennessDesk " + command))
                {
                    if (!Paths.Same(original.Path.FullName, path)) throw new IOException("工程路径变化。");
                    Console.WriteLine(original.Path.FullName);
                    work(original, access);
                }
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
