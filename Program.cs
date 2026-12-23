using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace OpennessDesk
{
    internal static class Program
    {
        internal static string Version => typeof(Program).Assembly.GetName().Version.ToString(3);
        [DllImport("kernel32.dll")]
        private static extern bool FreeConsole();

        internal static Assembly Resolve(object sender, ResolveEventArgs args)
        {
            var name = new AssemblyName(args.Name);
            if (!name.Name.StartsWith("Siemens.", StringComparison.Ordinal) ||
                name.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            string file = Path.Combine(Paths.Api, name.Name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        }

        private static void Doctor()
        {
            Console.WriteLine("OpennessDesk " + Version);
            Console.WriteLine("EXE " + Paths.Exe + "\nSHA-256 " + Paths.Hash(Paths.Exe));
            Console.WriteLine("Installed=" + Paths.Same(Paths.Exe, Paths.Installed));
            foreach (var name in new[] { "Base", "Step7" })
            {
                var file = Path.Combine(Paths.Api, "Siemens.Engineering." + name + ".dll");
                Console.WriteLine(AssemblyName.GetAssemblyName(file).FullName);
            }
            Console.WriteLine("Siemens.AllowList=" + Trust());
        }

        internal static string AllowListStatus(string[] names, Func<string, bool> matches)
        {
            bool found = false;
            foreach (var name in names)
            {
                if (!Regex.IsMatch(name, @"\AEntry(?: \([0-9]+\))?\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) continue;
                found = true;
                if (matches(name)) return "MATCH";
            }
            return found ? "CHECK_ENTRY" : "NOT_FOUND";
        }

        private static string Trust()
        {
            string key = @"SOFTWARE\Siemens\Automation\Openness\AllowList\" + Path.GetFileName(Paths.Exe);
            using (var entries = Registry.LocalMachine.OpenSubKey(key, false))
            using (var sha = SHA256.Create())
            {
                if (entries == null) return "NOT_FOUND";
                string hash = Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(Paths.Exe)));
                string date = File.GetLastWriteTimeUtc(Paths.Exe).ToString("yyyy/MM/dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                return AllowListStatus(entries.GetSubKeyNames(), name =>
                {
                    using (var entry = entries.OpenSubKey(name, false))
                        return entry != null && string.Equals(entry.GetValue("Path") as string, Paths.Exe,
                            StringComparison.OrdinalIgnoreCase) && hash == entry.GetValue("FileHash") as string &&
                            date == entry.GetValue("DateModified") as string;
                });
            }
        }

        private static string TrustStatus()
        {
            try
            {
                switch (Trust())
                {
                    case "MATCH": return "博图允许列表已匹配当前程序";
                    case "NOT_FOUND": return "尚未检测到博图长期授权";
                    default: return "博图授权记录与当前程序不完全匹配";
                }
            }
            catch (Exception) { return "无法读取博图允许列表，请使用连接按钮验证"; }
        }

        private static string AuthorizePortal()
        {
            using (var job = new Mutex(true, @"Local\OpennessDesk.Job", out bool created))
            {
                if (!created) throw new InvalidOperationException("工具正在处理工程操作，请稍后再试。");
                Paths.Log("connect", "requested by user");
                try
                {
                    var active = Policy.Read();
                    active.RequireProject();
                    int pid = Portal.AttachOnly(active.Project);
                    Paths.Log("connect", "attached and released " + pid);
                    return "已断开 Openness 连接，原博图实例及工程仍在（PID " + pid + "）。" + TrustStatus() + "。";
                }
                catch (Exception ex)
                {
                    Paths.Log("connect", "failed " + ex.GetType().Name);
                    throw;
                }
            }
        }

        private static bool Edit(string[] args)
        {
            using (var window = new Mutex(true, @"Local\OpennessDesk.Settings", out bool created))
            {
                if (!created)
                {
                    if (EventWaitHandle.TryOpenExisting(@"Local\OpennessDesk.Restore", out var signal))
                    {
                        using (signal) signal.Set();
                        return true;
                    }
                    throw new InvalidOperationException("权限面板正在启动。");
                }
                Policy p;
                try { p = Policy.Read(); }
                catch (Exception e) when (e is CryptographicException || e is InvalidDataException)
                {
                    if (!Panel.Confirm("无法使用旧授权", "版本或权限文件已改变，是否从默认值重新设置？保存前不会覆盖原文件。", false))
                        return false;
                    p = new Policy();
                }
                return Panel.Edit(p, AuthorizePortal, TrustStatus, draft => {
                    draft.Save();
                    draft.Revision = Policy.Read().Revision;
                    Paths.Log("settings", "saved " + Path.GetFileName(draft.Project) + " / " + draft.PlcName + "  " +
                        string.Join("  ", Policy.Actions.Select(op => op.Title + "=" + draft.Modes[op.Key])));
                }, args.ElementAtOrDefault(1) ?? "", args.ElementAtOrDefault(2) ?? "", Query);
            }
        }

        private static NetworkResult Query(string command, string revision)
        {
            if (command != "adapters" && command != "search") throw new ArgumentException("不支持该查询。");
            return RunJob(new Request(new[] { command }), revision);
        }

        private static NetworkResult RunJob(Request req, string revision = null)
        {
            Paths.CheckInstalled();
            using (var job = new Mutex(true, @"Local\OpennessDesk.Job", out bool created))
            {
                if (!created) throw new InvalidOperationException("已有工程操作在进行，未排队，请核实进度。");
                Paths.Log(req.Command, "requested");
                try
                {
                    var result = Execute(req, revision);
                    string count = result == null ? "" : req.Command == "search"
                        ? $"   发现 {result.Stations.Length} 个可访问设备" : $"   {result.Cards.Length} 个 PN/IE 接口";
                    Paths.Log(req.Command, "completed" + count);
                    return result;
                }
                catch (Exception e)
                {
                    bool denied = e is UnauthorizedAccessException;
                    string reason = denied || e is InvalidDataException || e is InvalidOperationException
                        ? e.Message : e.GetType().Name;
                    try { Paths.Log(req.Command, (denied ? "denied " : "aborted ") + reason); }
                    catch (Exception logError) { Console.Error.WriteLine("未能追加操作记录。" + logError.Message); }
                    throw;
                }
            }
        }

        private static NetworkResult Execute(Request req, string revision)
        {
            Policy p = Policy.Read();
            if (revision != null && p.Revision != revision)
                throw new UnauthorizedAccessException("权限已发生变化，请重新打开面板并核对设置。");
            bool ask = req.NeedsConfirmation(p, DateTime.UtcNow.Ticks);
            p.RequireProject();
            var inputs = req.Sources.Length == 0 ? null : Imports.Load(req.Sources, p.Sources());
            string summary = p.Project + "\r\n" + p.PlcName + "   " + p.CpuType + "\r\n" +
                (req.Download && p.PasswordBlob.Length > 0 ? "如目标请求安全密码验证，将使用本机已保存的 PLC 访问密码。\r\n" : "") +
                (req.Command == "search" ? $"仅在 PN/IE  {p.Adapter}  #{p.Number} 搜索。会向该网络发送发现请求。\r\n" :
                    req.Field ? "目标  " + p.Target + "\r\n" : "") +
                (req.Command == "adapters" ? "读取本机 PN/IE 网卡和工程 CPU 型号，不搜索网络。" :
                    string.Join("\r\n", req.Required.Select(op => op.Title + "    " + op.Detail))) +
                (inputs == null ? "" : "\r\n" + inputs.Summary);
            Action check = () => req.Recheck(p);
            void Authorize(string context)
            {
                string details = summary + context;
                if (ask && !Panel.Confirm(req.Command == "adapters" ? "读取网卡" : req.Required[0].Title, details, req.Field))
                    throw new UnauthorizedAccessException("已取消本次请求。");
                check();
                Paths.Log(req.Command, (ask ? "confirmed " : "allowed ") + details);
            }
            // For download the approval belongs to the project held under TIA exclusive access.
            if (!req.Download) Authorize("");
            return Portal.Execute(req, p, inputs, check, Authorize);
        }

        [STAThread]
        public static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += Resolve;
            Console.OutputEncoding = new UTF8Encoding(false);
            Application.EnableVisualStyles();
            string cmd = args.FirstOrDefault() ?? "settings";
            try
            {
                if (args.Length == 1 && (cmd == "--version" || cmd == "version"))
                {
                    Console.WriteLine("OpennessDesk " + Version);
                    return 0;
                }
                if (cmd == "help" || cmd == "--help")
                {
                    Console.WriteLine("OpennessDesk " + Version + "  ·  V21\n--version | settings | setup [工程.ap21 [源目录]] | doctor | permissions | guide | inspect <输入...>");
                    Console.WriteLine("adapters              列出本机 PN/IE 网卡及工程 CPU 型号，使用读取工程权限");
                    foreach (var op in Policy.Actions)
                        Console.WriteLine("{0,-21} {1}   {2}", op.Key == "stop" || op.Key == "start" ? "  --" + op.Key : op.Key,
                            op.Title, op.Detail);
                    Console.WriteLine("输入  类型:相对路径[:组名]   支持 scl、udt、block、type、tags 或 ua:相对路径.xml:接口名。");
                    return 0;
                }
                if (cmd == "doctor" && args.Length == 1) { Doctor(); return 0; }
                if (cmd == "guide" && args.Length == 1)
                {
                    Paths.CheckInstalled();
                    Console.WriteLine(Guide.Text());
                    return 0;
                }
                if (cmd == "inspect" && args.Length > 1)
                {
                    Paths.CheckInstalled();
                    Console.WriteLine(Imports.Load(args.Skip(1).ToArray(), Policy.Read().Sources()).Summary);
                    return 0;
                }
                if (cmd == "permissions" && args.Length == 1)
                {
                    Paths.CheckInstalled();
                    var p = Policy.Read();
                    Console.WriteLine("Project=" + p.Project + "\nPLC=" + p.PlcName + "  " + p.CpuType + "\nTarget=" + p.Target);
                    foreach (var op in Policy.Actions)
                        Console.WriteLine("{0,-21} {1,-6}  {2}", op.Key, p.Effective(op, DateTime.UtcNow.Ticks), op.Title);
                    if (p.Until != 0) Console.WriteLine("Field expiry " + new DateTime(p.Until, DateTimeKind.Utc).ToLocalTime().ToString("s"));
                    return 0;
                }
                if ((cmd == "settings" && args.Length <= 1) || (cmd == "setup" && args.Length <= 3))
                {
                    Paths.CheckInstalled();
                    FreeConsole();
                    try
                    {
                        if (!Edit(args)) return 3;
                        Updates.RestartIfNeeded();
                        return 0;
                    }
                    catch (Exception e)
                    {
                        MessageBox.Show(e.Message, "OpennessDesk", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return 1;
                    }
                }

                RunJob(new Request(args));
                Console.WriteLine("OK " + cmd);
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e.GetType().Name + "  " + e.Message);
                return e is UnauthorizedAccessException ? 3 : e is ArgumentException ? 2 : 1;
            }
        }
    }
}
