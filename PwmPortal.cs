using System;
using System.IO;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;

namespace OpennessDesk
{
    internal sealed partial class Portal
    {
        private PwmSnapshot.Result ReadPwm(Request req, Policy policy, PwmPlan plan, DirectoryInfo folder, string stage)
        {
            Offline(true);
            if (string.IsNullOrWhiteSpace(policy.CpuType) || sw.Name != req.PlcName ||
                sw.Name != policy.PlcName || cpu.TypeIdentifier != policy.CpuType)
                throw new InvalidDataException("PWM 核查要求完整、唯一的 PLC 与 CPU 绑定。");
            var station = devices.Single(d => d.DeviceItems.SelectMany(Items).Any(i => cpu.Equals(i)));
            var target = Paths.NewFolder(folder.FullName, stage);
            string message = $"PWM {stage} PLC={sw.Name} CPU={cpu.TypeIdentifier} {target.FullName}";
            Console.WriteLine(message);
            Paths.Log(req.Command, message);
            var snapshot = PwmDiscovery.Read(sw, cpu, station);
            var result = snapshot.Export(target, plan, req.PwmVerify);
            Offline(true);
            foreach (var reason in result.Issues) Console.WriteLine("PWM " + stage + "  " + reason);
            Paths.Log(req.Command, $"PWM {stage} Issues={result.Issues.Count} {PwmSnapshot.NoWriter}");
            return result;
        }

        private void RunPwm(Request req, Policy policy, PwmPlan plan, string stamp, Action ready, ProjectTrace trace)
        {
            ready();
            var folder = Paths.NewFolder(OutputRoot(req.PwmVerify ? "Archives" : "Exports").FullName, stamp + "-PWM");
            plan?.Save(folder);
            var baseline = ReadPwm(req, policy, plan, folder, "Original");
            ready();
            Console.WriteLine(PwmSnapshot.NoWriter + PwmSnapshot.Manual);
            if (req.PwmApply) baseline.RejectWrite();
            if (!req.PwmVerify)
            {
                if (plan != null) baseline.RequireMatch();
                return;
            }

            // Verification may run even when a value cannot be read. Preserve
            // all three reports, then fail verification for any missing proof.
            var archive = Archive(folder, "Before", out string digest, trace);
            var dest = Paths.NewFolder(folder.FullName, "copy");
            PwmSnapshot.Result saved, reopened;
            using (var tia = new TiaPortal(TiaPortalMode.WithoutUserInterface))
            {
                Project p;
                using (TrialCopy.OpenArchive(archive, digest))
                {
                    ready();
                    p = tia.Projects.Retrieve(archive, dest);
                }
                TrialCopy copy;
                string expected;
                try
                {
                    copy = new TrialCopy(dest, policy.Project, p.Path);
                    using (tia.ExclusiveAccess("OpennessDesk PWM verification"))
                    {
                        void Guard() { ready(); copy.RequirePath(p.Path); }
                        Guard();
                        var restored = new Portal(p, policy);
                        restored.Offline(true);
                        var hardware = restored.cpu.GetService<ICompilable>() ??
                            throw new InvalidOperationException("绑定 CPU DeviceItem 不支持硬件编译，未退回到仅软件验证。");
                        restored.CheckResult(hardware.Compile(), "COPY_HW_CPU_DeviceItem", req.Command);
                        Guard();
                        expected = restored.Compile("COPY_SW_PlcSoftware", req.Command);
                        restored.Save(Guard);
                        Guard();
                        saved = restored.ReadPwm(req, policy, plan, folder, "CopySaved");
                    }
                }
                finally { p.Close(); }
                ready();
                copy.RequirePath(copy.Path);
                p = tia.Projects.Open(copy.Path);
                try
                {
                    using (tia.ExclusiveAccess("OpennessDesk PWM readback"))
                    {
                        ready();
                        copy.RequirePath(p.Path);
                        var restored = new Portal(p, policy);
                        restored.Offline(true);
                        restored.Consistent();
                        reopened = restored.ReadPwm(req, policy, plan, folder, "CopyReopened");
                        copy.Verify(p.Path, expected, restored.StructureListing());
                    }
                }
                finally { p.Close(); }
            }
            ready();
            reopened.RequireMatch();
            saved.RequireMatch();
            baseline.RequireMatch();
        }
    }
}
