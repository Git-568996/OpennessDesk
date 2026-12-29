using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpennessDesk
{
    // All observations, grants and download calls below are simulated. No installed state is read.
    internal static partial class Tests
    {
        private enum ExampleChoice { Keep }
        private sealed class ExampleCallback
        {
            public override string ToString() => throw new Exception("Never render a challenge.");
        }

        private static void CheckCallbackTrace()
        {
            var log = new List<string>();
            int checksRun = 0, writes = 0;
            var item = new ExampleCallback();
            var audit = new CallbackTrace(() => ++checksRun, log.Add);
            audit.Select("Prepare", item, ExampleChoice.Keep, value => {
                Check(log.Single().Contains("Selection=ExampleChoice.Keep Status=Pending"), "audit before setter");
                ++writes;
            });
            Check(checksRun == 1 && writes == 1 && log.Last().Contains("Status=Applied"), "setter success");
            audit.CheckBefore(item, value => Check(value, "check before download"));
            Check(log.Last().Contains("Selection=Checked=True"), "boolean callback audit");

            string secret = Guid.NewGuid().ToString("N");
            Reject<InvalidOperationException>(() => audit.Select("Finish", item, ExampleChoice.Keep, value => {
                ++writes;
                throw new InvalidOperationException(secret, new IOException(secret));
            }));
            Check(audit.Rejected && audit.Summary.Contains("Phase=Finish Callback=ExampleCallback") &&
                audit.Summary.Contains("Selection=ExampleChoice.Keep Stage=Apply Error=InvalidOperationException>IOException") &&
                log.Last().StartsWith("failed "), "setter failure retained");
            Reject<InvalidOperationException>(() => audit.CheckBefore(item, value => ++writes));
            Check(writes == 2 && checksRun == 3 && audit.Summary.Contains("Phase=Finish"), "no retry after failure");
            var wrapped = audit.Error(new Exception(secret, new Exception(secret)));
            Check(wrapped.Message.Contains("SDK=Exception>Exception") && wrapped.Message.Contains("Callback=ExampleCallback") &&
                !wrapped.ToString().Contains(secret) && log.All(line => !line.Contains(secret)), "no SDK payload leaks");
            audit = new CallbackTrace(() => { throw new UnauthorizedAccessException(secret); }, log.Add);
            Reject<UnauthorizedAccessException>(() => audit.Credential("Authenticate", item, () => { ++writes; return true; }));
            Check(writes == 2 && log.Last().Contains("Stage=Guard") && !log.Last().Contains(secret), "revoked before response");
            audit = new CallbackTrace(() => { throw new PolicyReadException(PolicyPhase.Recheck, PolicyStep.Unprotect, secret); }, log.Add);
            Reject<InvalidOperationException>(() => audit.CheckBefore(item, value => ++writes));
            Check(writes == 2 && log.Last().Contains("Recheck/Unprotect") && audit.Error().Message.Contains("可能已部分执行") &&
                !audit.Error().ToString().Contains(secret), "callback retains sanitized policy diagnostics and submission warning");
            audit = new CallbackTrace(() => { }, log.Add);
            Reject<InvalidOperationException>(() => audit.Credential("Prepare", item, () => { throw new IOException(secret); }));
            Check(log.Last().Contains("Selection=Credential") && !audit.Error().ToString().Contains(secret) &&
                log.All(line => !line.Contains(secret)), "credential callback redaction");
            audit = new CallbackTrace(() => { }, line => { if (line.StartsWith("select ")) throw new IOException(secret); });
            Reject<InvalidOperationException>(() => audit.CheckBefore(item, value => ++writes));
            Check(writes == 2 && audit.Summary.Contains("Stage=AuditBefore"), "audit failure cannot allow a setter");
        }

        private static void CheckPortalStatus()
        {
            var entries = new[] { "Entry", "Entry (1)" };
            Check(Program.AllowListStatus(entries, key => key == "Entry" ? throw new IOException() : true)
                == "MATCH", "unreadable first entry cannot hide a later exact match");
            Check(Program.AllowListStatus(entries, key => key == "Entry" ? throw new UnauthorizedAccessException() : false)
                == "UNKNOWN", "incomplete evidence is not a mismatch");
            string observed = "NOT_FOUND";
            int reads = 0;
            var status = new Panel.PortalStatus(() => {
                ++reads;
                if (observed == null) throw new UnauthorizedAccessException();
                return observed;
            });
            string displayed = "";
            status.Refreshed += () => displayed = status.Label;
            Check(status.SelectProject("Example.ap21"), "first binding");
            int test = status.ProjectGeneration;
            status.RefreshTrust();
            Check(displayed == "未找到记录", "no entry is not proof of denial");
            observed = "MATCH";
            status.RefreshTrust();
            Check(displayed == "已长期授权" && reads == 2, "fresh trust after PLC discovery");
            Check(!status.SelectProject("EXAMPLE.ap21"), "same project after settings save");
            status.RefreshTrust();
            Check(reads == 3 && displayed == "已长期授权" && test == status.ProjectGeneration,
                "saving other settings does not invalidate the test or clear trust");
            status.SelectProject("Other.ap21");
            status.SelectProject("Example.ap21");
            Check(test != status.ProjectGeneration && displayed == "已长期授权", "ignore stale connection result after switching back");
            observed = "CHECK_ENTRY";
            status.RefreshTrust();
            Check(displayed == "条目不匹配", "stale entry does not confer trust");
            observed = null;
            status.RefreshTrust();
            Check(displayed == "暂时无法确认", "unreadable is neither denied nor trusted");
            observed = "MATCH";
            status.RefreshTrust();
            Check(displayed == "已长期授权", "trust display recovers after transient failure");

            const string prefix = "2026-01-01T12:00:00+08:00\ttrial-download\t";
            Check(LogView.Parse(prefix + "copy REOPENED").Result == "试验副本", "copy audit");
            Check(LogView.Parse(prefix + "project scope=Original Modified=True").Result == "工程状态", "project audit");
            Check(LogView.Parse(prefix + "TIA=Success").Result == "下载结果", "TIA audit");
            Check(LogView.Parse(prefix + "CPUActual=Stop").Result == "CPU 状态", "independent CPU audit");
        }

        private static void CheckTrialFiles(string directory)
        {
            var folder = Paths.NewFolder(directory, "trial-check");
            var dest = Paths.NewFolder(folder.FullName, "copy");
            var archive = new FileInfo(Path.Combine(folder.FullName, "Before.zap21"));
            File.WriteAllText(archive.FullName, "placeholder");
            string hash = Paths.Hash(archive.FullName);
            using (TrialCopy.OpenArchive(archive, hash))
                Reject<IOException>(() => File.WriteAllText(archive.FullName, "replaced"));
            File.WriteAllText(archive.FullName, "changed");
            Reject<IOException>(() => TrialCopy.OpenArchive(archive, hash).Dispose());
            var original = Path.Combine(folder.FullName, "Example.ap21");
            var path = new FileInfo(Path.Combine(dest.FullName, "Example.ap21"));
            File.WriteAllText(path.FullName, "placeholder");
            var trial = new TrialCopy(dest, original, path);
            trial.Verify(new FileInfo(path.FullName), "blocks", "blocks");
            Reject<InvalidOperationException>(() => trial.Verify(path, "blocks", "different"));
            Reject<IOException>(() => new TrialCopy(dest, path.FullName, path));
            Reject<IOException>(() => new TrialCopy(dest, original, new FileInfo(original)));
            Reject<IOException>(() => new TrialCopy(dest, original, new FileInfo(Path.Combine(dest.FullName, "Other.ap20"))));
            Reject<IOException>(() => new TrialCopy(dest, original, new FileInfo(dest.FullName + "2\\Other.ap21")));
            Reject<IOException>(() => trial.RequirePath(new FileInfo(Path.Combine(dest.FullName, "Other.ap21"))));
        }

        private static void CheckSubmission(Policy p, SimEndpoint endpoint)
        {
            CheckCallbackTrace();
            var request = new Request(new[] { "trial-download", "--plc", p.PlcName, "--start" });
            foreach (var op in request.RequiredFor(p)) p.Modes[op.Key] = Mode.Allow;
            Field.RequireRoute(request, p, endpoint.Id);
            Reject<UnauthorizedAccessException>(() => Field.RequireRoute(request, p, null));
            Reject<UnauthorizedAccessException>(() => Field.RequireRoute(new Request(new[] { "download-software" }), p, endpoint.Id));
            foreach (var name in new[] { "Test", "Line" })
                Reject<UnauthorizedAccessException>(() => Field.RequireRoute(
                    new Request(new[] { "trial-download", "--plc", name }), p.ForPlc(name), endpoint.Id));

            var log = new List<string>();
            bool dirty = true;
            var original = new ProjectTrace(false, () => dirty, log.Add);
            Reject<InvalidOperationException>(() => original.RequireClean("BeforeExclusive"));
            Check(log.Single().Contains("Previous=Unknown") && log.Single().Contains("手动保存"),
                "preexisting edits not attributed to download");
            dirty = false;
            log.Clear();
            original = new ProjectTrace(false, () => dirty, log.Add);
            original.RequireClean("Exclusive");
            original.RequireClean("AfterArchive");
            int calls = 0, reads = 0;
            Action ready = () => request.NeedsConfirmation(p, 0);
            Func<string> send = () => { ++calls; dirty = true; return "TIA=Success errors=0 warnings=0"; };
            Func<string> callbacks = () => " StopSelected=False StartSelected=True";
            Func<string> cpu = () => { ++reads; return "Stop"; };
            Check(request.Includes("start") && !request.Includes("stop") &&
                request.RequiredFor(p).Single().Key == "sim-deploy",
                "start callback is an explicit step, covered only by the bound simulator deployment grant");
            p.Modes["deploy"] = p.Modes["physical-deploy"] = Mode.Allow;
            p.Modes["sim-deploy"] = Mode.Deny;
            Reject<UnauthorizedAccessException>(() => DownloadAttempt.Submit(original, ready, send, callbacks, cpu, log.Add));
            p.Modes["sim-deploy"] = Mode.Allow;
            p.Until = 10;
            Reject<UnauthorizedAccessException>(() => DownloadAttempt.Submit(original,
                () => request.NeedsConfirmation(p, 10), send, callbacks, cpu, log.Add));
            Reject<InvalidOperationException>(() => DownloadAttempt.Submit(original,
                () => Softbus.Verify(p, new[] { endpoint }, endpoint.Id + 1), send, callbacks, cpu, log.Add));
            Check(calls == 0 && reads == 0, "revocation or replaced instance stops before submission");
            var result = DownloadAttempt.Submit(original, ready, send, callbacks, cpu, log.Add);
            original.Observe("AfterExclusive");
            Check(result == "Stop" && calls == 1 && reads == 1 && log.Contains("CPUActual=Stop") &&
                log.Any(x => x.StartsWith("TIA=Success") && x.Contains("StartSelected=True")),
                "CPU readback independent of successful start selection");
            Check(log.Single(x => x.Contains("FirstModified=")).Contains("FirstModified=DownloadReturned Previous=BeforeSubmit"),
                "only the first observed transition is attributed to an interval");
            Reject<InvalidOperationException>(() => DownloadAttempt.Submit(original, ready, send, callbacks, cpu, log.Add));
            Check(calls == 1 && dirty, "next submission blocked without clearing changes");
            log.Clear();
            var copy = new ProjectTrace(true, () => false, log.Add);
            Check(DownloadAttempt.Submit(copy, ready, () => "TIA=Success", callbacks,
                () => Softbus.Verify(p, new[] { endpoint }, endpoint.Id + 1).State, log.Add) == null &&
                log.Any(x => x.StartsWith("CPUActual=Unknown")) && log.All(x => !x.Contains("scope=Original")),
                "changed instance cannot supply a post-download state");
            log.Clear();
            Reject<InvalidOperationException>(() => DownloadAttempt.Submit(copy, ready, () => "TIA=Success",
                callbacks, cpu, line => { if (line.StartsWith("TIA=")) throw new IOException(); log.Add(line); }));
            Check(log.Contains("CPUActual=Stop"), "TIA audit failure does not suppress CPU report");
            log.Clear();
            var stderr = Console.Error;
            using (var errors = new StringWriter())
            {
                Console.SetError(errors);
                try
                {
                    Reject<TimeoutException>(() => DownloadAttempt.Submit(copy, ready,
                        () => { ++calls; throw new TimeoutException(); }, callbacks, cpu, log.Add));
                    Check(calls == 2 && log.Any(x => x.StartsWith("TIA=Unknown") && x.Contains("StartSelected=True")) &&
                        log.Contains("CPUActual=Stop") && errors.ToString().Contains("勿自动重试"),
                        "exception reports callback and actual state once without retry");
                    Reject<TimeoutException>(() => DownloadAttempt.Submit(copy, ready,
                        () => { throw new TimeoutException(); }, callbacks, cpu, line => { throw new IOException(); }));
                    new ProjectTrace(false, () => { throw new IOException(); }, log.Add).Observe("AfterExclusive");
                    Check(log.Last().Contains("Modified=Unknown"), "post-operation observation errors are explicit");
                }
                finally { Console.SetError(stderr); }
            }
        }
    }
}
