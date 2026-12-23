using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace OpennessDesk
{
    internal static class Paths
    {
        internal const string Api = @"C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48";
        internal static readonly string Exe = Assembly.GetExecutingAssembly().Location;
        internal static readonly string Home = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "OpennessDesk");
        internal static readonly string Documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        internal static readonly string Installed = Path.Combine(Home, "OpennessDesk.exe");

        internal static bool Same(string a, string b) =>
            string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        internal static string Hash(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        internal static void RejectLink(string path)
        {
            for (var current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("固定目录不允许链接或重解析点。" + current);
        }

        internal static void CheckInstalled()
        {
            if (!Same(Exe, Installed)) throw new UnauthorizedAccessException("工程操作仅允许安装版。" + Installed);
            RejectLink(Home);
            RejectLink(Exe);
        }

        internal static DirectoryInfo NewFolder(string parent, string name)
        {
            RejectLink(parent);
            string path = Path.Combine(parent, name);
            if (Directory.Exists(path) || File.Exists(path)) throw new IOException("目录已存在。" + path);
            var dir = Directory.CreateDirectory(path);
            RejectLink(path);
            return dir;
        }

        internal static void Log(string action, string result)
        {
            string row = DateTimeOffset.Now.ToString("o") + "\t" + action + "\t" +
                result.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
            File.AppendAllText(Path.Combine(Home, "history.tsv"), row + Environment.NewLine, Encoding.UTF8);
        }
    }

    internal static class Program
    {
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
            Console.WriteLine("EXE " + Paths.Exe + "\nSHA-256 " + Paths.Hash(Paths.Exe));
            Console.WriteLine("Installed=" + Paths.Same(Paths.Exe, Paths.Installed));
            foreach (var name in new[] { "Base", "Step7" })
            {
                var file = Path.Combine(Paths.Api, "Siemens.Engineering." + name + ".dll");
                Console.WriteLine(AssemblyName.GetAssemblyName(file).FullName);
            }
            Console.WriteLine("Siemens.AllowList=" + Trust());
        }

        private static string Trust()
        {
            string key = @"SOFTWARE\Siemens\Automation\Openness\AllowList\" + Path.GetFileName(Paths.Exe) + @"\Entry";
            using (var entry = Registry.LocalMachine.OpenSubKey(key, false))
            using (var sha = SHA256.Create())
            {
                string hash = Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(Paths.Exe)));
                string date = File.GetLastWriteTimeUtc(Paths.Exe).ToString("yyyy/MM/dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                bool match = entry != null && string.Equals(entry.GetValue("Path") as string, Paths.Exe,
                    StringComparison.OrdinalIgnoreCase) && hash == entry.GetValue("FileHash") as string &&
                    date == entry.GetValue("DateModified") as string;
                return match ? "MATCH" : entry == null ? "NOT_FOUND" : "CHECK_ENTRY";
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
                    return "成功连接博图并已断开（PID " + pid + "）。" + TrustStatus() + "。";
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
                    Paths.Log("settings", "saved " + Policy.Read().Revision);
                }, args.ElementAtOrDefault(1) ?? "", args.ElementAtOrDefault(2) ?? "");
            }
        }

        private static void Execute(Request req)
        {
            Policy p = Policy.Read();
            bool ask = req.NeedsConfirmation(p, DateTime.UtcNow.Ticks);
            p.RequireProject();
            var inputs = req.Sources.Length == 0 ? null : Imports.Load(req.Sources, p.Sources());
            string summary = p.Project + "\r\n" + p.PlcName + "   " + p.CpuType + "\r\n" +
                (req.Field ? "目标  " + p.Target + "\r\n" : "") +
                string.Join("\r\n", req.Required.Select(op => op.Title + "    " + op.Detail)) +
                (inputs == null ? "" : "\r\n" + inputs.Summary);
            Action check = () => req.Recheck(p);
            void Authorize(string context)
            {
                string details = summary + context;
                if (ask && !Panel.Confirm(req.Required[0].Title, details, req.Field))
                    throw new UnauthorizedAccessException("已取消本次请求。");
                check();
                Paths.Log(req.Command, (ask ? "confirmed " : "allowed ") + details);
            }
            // For download the approval belongs to the project held under TIA exclusive access.
            if (!req.Download) Authorize("");
            Portal.Execute(req, p, inputs, check, Authorize);
        }

        [STAThread]
        public static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += Resolve;
            Console.OutputEncoding = new UTF8Encoding(false);
            Application.EnableVisualStyles();
            bool logged = false;
            string cmd = args.FirstOrDefault() ?? "settings";
            try
            {
                if (cmd == "help" || cmd == "--help")
                {
                    Console.WriteLine("OpennessDesk  ·  V21\nsettings | setup [工程.ap21 [源目录]] | doctor | permissions | guide | inspect <输入...>");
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
                    try { return Edit(args) ? 0 : 3; }
                    catch (Exception e)
                    {
                        MessageBox.Show(e.Message, "OpennessDesk", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return 1;
                    }
                }

                var request = new Request(args);
                Paths.CheckInstalled();
                using (var job = new Mutex(true, @"Local\OpennessDesk.Job", out bool created))
                {
                    if (!created) throw new InvalidOperationException("已有工程操作在进行，未排队，请核实进度。");
                    Paths.Log(cmd, "requested");
                    logged = true;
                    Execute(request);
                    Paths.Log(cmd, "completed");
                }
                Console.WriteLine("OK " + cmd);
                return 0;
            }
            catch (Exception e)
            {
                if (logged)
                {
                    try { Paths.Log(cmd, "aborted " + e.GetType().Name); }
                    catch (Exception logError) { Console.Error.WriteLine("未能追加操作记录。" + logError.Message); }
                }
                Console.Error.WriteLine(e.GetType().Name + "  " + e.Message);
                return e is UnauthorizedAccessException ? 3 : e is ArgumentException ? 2 : 1;
            }
        }
    }
}
