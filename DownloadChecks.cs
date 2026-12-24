using System;
using System.IO;

namespace OpennessDesk
{
    // IsModified is a snapshot, not an edit history. Only report the observed interval.
    internal sealed class ProjectTrace
    {
        internal const string Review = "请在博图中核对修改来源和范围，由操作者决定是否手动保存，再用 status 复核。请勿为解除拦截直接保存。工具不会保存或丢弃这些修改。";
        private readonly bool copy;
        private readonly Func<bool> modified;
        private readonly Action<string> write;
        private string previous, first;

        internal ProjectTrace(bool copy, Func<bool> modified, Action<string> write)
        {
            this.copy = copy;
            this.modified = modified;
            this.write = write;
        }

        internal static ProjectTrace For(Request request, bool copy, Func<bool> modified) =>
            new ProjectTrace(copy, modified, line => {
                Console.WriteLine(line);
                Paths.Log(request.Command, line);
            });

        private bool Sample(string stage)
        {
            bool dirty = modified();
            string detail = $"project scope={(copy ? "Copy" : "Original")} stage={stage} Modified={dirty}";
            if (dirty && first == null)
            {
                first = stage;
                detail += $" FirstModified={stage} Previous={previous ?? "Unknown"}";
                if (!copy) detail += "  " + Review;
            }
            previous = stage;
            write(detail);
            return dirty;
        }

        internal void RequireClean(string stage)
        {
            if (Sample(stage))
                throw new InvalidOperationException((copy ? "试验副本" : "原工程") +
                    "有未保存的修改，已中止。首次观测于 " + first + "。" + (copy ? "" : Review));
        }

        // Post-call diagnostics must not turn a submitted download into a preflight rejection
        // or hide the original exception on the way out of a Siemens call.
        internal void Observe(string stage)
        {
            try { Sample(stage); }
            catch (Exception ex)
            {
                string text = $"project scope={(copy ? "Copy" : "Original")} stage={stage} Modified=Unknown {ex.GetType().Name}";
                Console.Error.WriteLine(text + "  请人工核实，勿自动重试。");
                try { write(text); }
                catch (Exception) { Console.Error.WriteLine("工程状态记录失败。"); }
            }
        }
    }

    // Siemens can wrap a delegate failure or return an error result. Keep the first
    // failure outside the SDK. Never format a challenge, a credential or exception text.
    internal sealed class CallbackTrace
    {
        private readonly Action check;
        private readonly Action<string> output;
        private string failure;
        private bool denied;
        internal bool Rejected => failure != null;
        internal string Summary => Rejected ? " " + failure : "";

        internal CallbackTrace(Action check, Action<string> output)
        {
            this.check = check;
            this.output = output;
        }

        private static string Types(Exception error)
        {
            string types = error.GetType().Name;
            for (int i = 0; i < 7 && (error = error.InnerException) != null; ++i)
                types += ">" + error.GetType().Name;
            return types;
        }

        internal Exception Error(Exception wrapper = null)
        {
            string message = (failure ?? "下载调用失败。") + (wrapper == null ? "" : " SDK=" + Types(wrapper)) +
                "  可能已部分执行，请核实设备，勿自动重试。";
            if (denied) return new UnauthorizedAccessException(message);
            return new InvalidOperationException(message);
        }

        internal void Select<T>(string phase, object item, T value, Action<T> set, bool refuse = false)
            where T : struct, Enum =>
            Invoke(phase, item, typeof(T).Name + "." + value, () => { set(value); return !refuse; });

        internal void CheckBefore(object item, Action<bool> set) =>
            Invoke("Prepare", item, "Checked=True", () => { set(true); return true; });

        internal void Credential(string phase, object item, Func<bool> respond) =>
            Invoke(phase, item, "Credential", respond);

        internal void Refuse(string phase, object item, string reason = "Unsupported") =>
            Invoke(phase, item, "None Reason=" + reason, null);

        private void Invoke(string phase, object item, string choice, Func<bool> apply)
        {
            if (Rejected) throw Error();
            string detail = $"Phase={phase} Callback={item?.GetType().Name ?? "Unknown"} Selection={choice}";
            string stage = "Guard";
            try
            {
                check();
                if (apply != null)
                {
                    stage = "AuditBefore";
                    output("select " + detail + " Status=Pending");
                    stage = "Apply";
                    if (apply())
                    {
                        stage = "AuditAfter";
                        output("select " + detail + " Status=Applied");
                        return;
                    }
                }
                stage = "Refused";
                throw new UnauthorizedAccessException();
            }
            catch (Exception ex)
            {
                denied = stage == "Refused" || (stage == "Guard" && ex is UnauthorizedAccessException);
                failure = detail + " Stage=" + stage + " Error=" + Types(ex);
                if (stage == "Guard" && ex is PolicyReadException policyError) failure += " " + policyError.Message;
                try { output((denied ? "refused " : "failed ") + failure); }
                catch (Exception) { Console.Error.WriteLine("无法记录回调结果。" + failure); }
                throw Error();
            }
        }
    }

    // Everything before send can still abort without submitting. Once send is called,
    // report the callbacks and read back the same instance even if the API throws.
    internal static class DownloadAttempt
    {
        internal static string Submit(ProjectTrace trace, Action prepare, Func<string> send,
            Func<string> selections, Func<string> readCpu, Action<string> output)
        {
            trace.RequireClean("BeforeSubmit");
            prepare();
            string outcome = "TIA=Unknown";
            string actual = null;
            bool returned = false;
            try
            {
                outcome = send();
                returned = true;
            }
            catch
            {
                Console.Error.WriteLine("下载调用异常，可能已部分执行。请核实模块和 CPU 状态，勿自动重试。");
                throw;
            }
            finally
            {
                trace.Observe(returned ? "DownloadReturned" : "DownloadFailed");
                string observation;
                try
                {
                    actual = readCpu();
                    observation = actual == null ? "Unverified" : actual;
                }
                catch (Exception ex) { observation = "Unknown  " + ex.GetType().Name; }
                bool incomplete = false;
                foreach (string line in new[] { outcome + selections(), "CPUActual=" + observation })
                {
                    try { output(line); }
                    catch (Exception) { incomplete = true; }
                }
                if (incomplete)
                {
                    const string warning = "下载已提交，结果记录不完整。请人工核实，勿自动重试。";
                    if (returned) throw new InvalidOperationException(warning);
                    Console.Error.WriteLine(warning);
                }
            }
            return actual;
        }
    }

    // A trial owns only the new directory created for this invocation. Never use a
    // caller-supplied project, or resolve the PLC by attaching to another TIA process.
    internal sealed class TrialCopy
    {
        private readonly DirectoryInfo destination;
        private readonly string original;
        internal readonly FileInfo Path;

        internal static FileStream OpenArchive(FileInfo archive, string digest)
        {
            Paths.RejectLink(archive.FullName);
            var lease = archive.OpenRead();
            try
            {
                if (Paths.Hash(archive.FullName) != digest) throw new IOException("本次归档发生变化，已中止。");
                return lease;
            }
            catch { lease.Dispose(); throw; }
        }

        internal TrialCopy(DirectoryInfo destination, string original, FileInfo restored)
        {
            this.destination = destination;
            this.original = original;
            Path = restored;
            RequirePath(restored);
        }

        internal void RequirePath(FileInfo current)
        {
            if (!current.FullName.StartsWith(destination.FullName + "\\", StringComparison.OrdinalIgnoreCase) ||
                !current.Extension.Equals(".ap21", StringComparison.OrdinalIgnoreCase) ||
                Paths.Same(current.FullName, original) || !Paths.Same(current.FullName, Path.FullName) ||
                !File.Exists(current.FullName))
                throw new IOException("副本路径与本次还原的 V21 工程不符。");
            Paths.RejectLink(current.FullName);
        }

        internal void Verify(FileInfo reopened, string expected, string actual)
        {
            RequirePath(reopened);
            if (expected != actual) throw new InvalidOperationException("重开后的副本对象清单不符。");
        }
    }
}
