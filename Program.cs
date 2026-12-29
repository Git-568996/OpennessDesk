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
    // Native shell and modal boundaries. The isolated UI tests compile the same panel
    // with a private host, without this entry point or any installed settings.
    internal static class Desktop
    {
        internal const string RestoreEvent = @"Local\OpennessDesk.Restore";
        internal static string Home => Paths.Home;
        internal static void Run(Form form, NotifyIcon tray)
        {
            form.Shown += (s, e) => tray.Visible = true;
            Application.Run(form);
        }
        internal static bool ConfirmSettings(string title, string details, bool field, Form owner, bool simulation = false) =>
            Panel.Confirm(title, details, field, owner, simulation: simulation);
        internal static void SaveError(Form owner, Exception error) =>
            MessageBox.Show(owner, error.Message, error is PolicyReadException e && e.Phase == PolicyPhase.AfterSave
                ? "设置已写入，尚未核实" : "无法保存设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        internal static DialogResult EditAddress(Form dialog, Form owner) => dialog.ShowDialog(owner);
        internal static void ShowGuide(Form owner)
        {
            using (var form = Guide.Create(owner, Guide.Text)) form.ShowDialog(owner);
        }
    }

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
            string file = name.Name == Softbus.ApiName ? Softbus.ApiPath : Path.Combine(Paths.Api, name.Name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        }

        private static void Doctor()
        {
            Console.WriteLine("OpennessDesk " + Version);
            Console.WriteLine("EXE " + Paths.Exe + "\nSHA-256 " + Paths.Hash(Paths.Exe));
            Console.WriteLine("Installed=" + Paths.Same(Paths.Exe, Paths.Installed));
            Console.WriteLine("PLCSIM Advanced V8.0 API=" + (File.Exists(Softbus.ApiPath) ? "installed" : "not found (optional)"));
            foreach (var name in new[] { "Base", "Step7" })
            {
                var file = Path.Combine(Paths.Api, "Siemens.Engineering." + name + ".dll");
                Console.WriteLine(AssemblyName.GetAssemblyName(file).FullName);
            }
            Console.WriteLine("Siemens.AllowList=" + Trust());
            Console.WriteLine("允许列表只核对博图对当前 EXE 的授权。工具配置请用 permissions 单独核对。");
        }

        internal static string AllowListStatus(string[] names, Func<string, bool> matches)
        {
            bool found = false, unreadable = false;
            foreach (var name in names)
            {
                if (!Regex.IsMatch(name, @"\AEntry(?: \([0-9]+\))?\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) continue;
                found = true;
                // One inaccessible or disappearing entry must not hide a later exact match.
                try { if (matches(name)) return "MATCH"; }
                catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException ||
                    ex is System.Security.SecurityException) { unreadable = true; }
            }
            if (unreadable) return "UNKNOWN";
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
                    {
                        if (entry == null) throw new IOException("博图允许列表条目已变化。");
                        return string.Equals(entry.GetValue("Path") as string, Paths.Exe,
                            StringComparison.OrdinalIgnoreCase) && hash == entry.GetValue("FileHash") as string &&
                            date == entry.GetValue("DateModified") as string;
                    }
                });
            }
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
                    return "连接测试成功，已自动断开。博图和工程仍保持打开。";
                }
                catch (Exception ex)
                {
                    try { Paths.Log("connect", "failed " + (ex is PolicyReadException ? ex.Message : ex.GetType().Name)); }
                    catch (Exception) { Console.Error.WriteLine("未能追加连接失败记录。"); }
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
                    if (EventWaitHandle.TryOpenExisting(Desktop.RestoreEvent, out var signal))
                    {
                        using (signal) signal.Set();
                        return true;
                    }
                    throw new InvalidOperationException("权限面板正在启动。");
                }
                Policy p;
                PolicyReadException reset = null;
                try { p = Policy.OpenForEdit(); }
                catch (PolicyReadException e) when (e.CanReset)
                {
                    if (!Panel.Confirm("无法读取旧配置", ResetPrompt(e), false, acceptText: "从默认值开始"))
                        return false;
                    reset = e;
                    p = new Policy();
                }
                return Panel.Edit(p, AuthorizePortal, Trust, draft => {
                    draft.Save(p.Revision, reset);
                    reset = null;
                    try
                    {
                        Paths.Log("settings", "saved " + Path.GetFileName(draft.Project) + " / 默认 " + draft.PlcName +
                            "  共享权限 PLC  " + string.Join("、", draft.Plcs.Select(x => x.Name)) + "  " +
                            string.Join("  ", Policy.Actions.Select(op => op.Title + "=" + draft.Modes[op.Key])));
                    }
                    catch (Exception)
                    {
                        MessageBox.Show("设置已保存并复核，但未能写入操作记录。请检查日志目录，勿重复保存。",
                            "OpennessDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }, args.ElementAtOrDefault(1) ?? "", args.ElementAtOrDefault(2) ?? "", Query, ListPlcs, ListInstances,
                    replacing: reset != null);
            }
        }

        internal static string ResetPrompt(PolicyReadException error) =>
            error.Message + "\r\n\r\n建议先取消。取消或只打开草稿都不会覆盖旧文件。" +
            "\r\n\r\n从默认值开始后，请重新选择工程和源目录，核对 PLC 绑定、访问密码及各项权限。" +
            "保存新设置将替换旧配置，程序的 .bak 备份不包含这些设置。请先保留原配置和升级前的程序备份。";

        internal static string PermissionStatus(Policy p) => "OpennessDesk " + Version + "\n" +
            (p.Revision == Policy.NoFile ? "Policy=Missing  未找到配置文件。下列为默认值，尚未授予工程权限。" :
                "Policy=Readable  已读取工具配置。请核对工程、PLC 绑定及有效权限。") +
            (p.Generation == null ? "" : "\nProjectConfig=project-" + p.Generation + ".xml") +
            (p.NeedsUpgrade ? "\n请打开 settings 完成配置迁移，工程和 PLC 绑定将明文保存。" : "") +
            (p.FieldReview ? "\nFieldReview=Required  升级后九项权限均已禁止。请核对工程绑定并按需重新授权。" : "") +
            "\n" + Guide.AskOrder;

        // Invoked only by an explicit project selection or refresh in the settings panel.
        // The draft path has no CLI grants. Never use it for status, network access or writes.
        private static PlcInfo[] ListPlcs(string path) =>
            WithJob("plcs", () => {
                Paths.Log("plcs", "confirmed " + path);
                return Portal.ListPlcs(path);
            }, items => $"   读取到 {items.Length} 台 PLC");

        private static NetworkResult Query(Request req, string revision)
        {
            if (!req.Discovery) throw new ArgumentException("不支持该查询。");
            return RunJob(req, revision);
        }

        private static SimEndpoint[] ListInstances() =>
            WithJob("instances", Softbus.List, rows => $"   {rows.Length} 个 Softbus 实例接口");

        private static NetworkResult RunJob(Request req, string revision = null) =>
            WithJob(req.Command, () => Execute(req, revision), result => result == null ? "" : req.Command == "search"
                ? $"   发现 {result.Stations.Length} 个可访问设备" : $"   {result.Cards.Length} 个 PN/IE 接口");

        private static T WithJob<T>(string command, Func<T> run, Func<T, string> summary)
        {
            Paths.CheckInstalled();
            using (var job = new Mutex(true, @"Local\OpennessDesk.Job", out bool created))
            {
                if (!created) throw new InvalidOperationException("已有工程操作在进行，未排队，请核实进度。");
                Paths.Log(command, "requested");
                try
                {
                    var result = run();
                    Paths.Log(command, "completed" + summary(result));
                    return result;
                }
                catch (Exception e)
                {
                    bool denied = e is UnauthorizedAccessException;
                    string reason = denied || e is InvalidDataException || e is InvalidOperationException
                        ? e.Message : e.GetType().Name;
                    try { Paths.Log(command, (denied ? "denied " : "aborted ") + reason); }
                    catch (Exception logError) { Console.Error.WriteLine("未能追加操作记录。" + logError.Message); }
                    throw;
                }
            }
        }

        // A host can refuse to launch the command. Only a running command can reach
        // this point, and only a visible prompt can signal that it awaits a decision.
        internal static void ConfirmOnce(bool interactive, Func<Action<bool>, bool> prompt, Action<string> report)
        {
            if (!interactive)
                throw new UnauthorizedAccessException("Ask=NonInteractive  当前会话没有交互桌面，无法请求本人确认。");
            bool shown = false, approved;
            try
            {
                report("Ask=Opening  正在打开每次确认窗口。");
                approved = prompt(foreground => {
                    report("Ask=Shown Foreground=" + foreground +
                        "  请本人在 OpennessDesk 的“每次确认”窗口核对本次请求。可从任务栏切换到该窗口。");
                    shown = true;
                });
            }
            catch (Exception e)
            {
                throw new InvalidOperationException("Ask=Failed  确认窗口或确认记录失败，本次请求未获准。" + e.GetType().Name, e);
            }
            if (!shown)
                throw new UnauthorizedAccessException("Ask=NotVisible  未能显示每次确认窗口，请核对当前 Windows 桌面。");
            if (!approved)
                throw new UnauthorizedAccessException("Ask=Cancelled  已取消或关闭本次确认。");
        }

        private static NetworkResult Execute(Request req, string revision)
        {
            Policy p = Policy.Read();
            if (revision != null && p.Revision != revision)
                throw new UnauthorizedAccessException(PolicyReadException.Describe(PolicyPhase.Recheck, PolicyStep.Changed));
            if (req.PlcName != null) p = p.ForPlc(req.PlcName);
            bool ask = req.NeedsConfirmation(p, DateTime.UtcNow.Ticks);
            p.RequireProject();
            string sourceDigest = req.Bridge?.ProgramEdit?.Capture(p);
            var pwm = req.PwmPath == null ? null : PwmPlan.Load(req, p.Sources(), p.CpuType);
            if (pwm != null) Paths.Log(req.Command, pwm.Summary);
            var inputs = req.Sources.Length == 0 && req.RetirePath == null ? null : Imports.Load(req, p.Sources());
            if (inputs?.Retirement is RetirePlan plan)
                Paths.Log(req.Command, $"retire stage=Captured PLC={plan.Plc} ReviewOnly={plan.Review} " +
                    $"Objects={plan.Rows.Count} ManifestSHA256={plan.Hash} File={plan.Path}");
            string verification = p.Kind == BindingKind.Softbus
                ? "仅通过本机 PLCSIM 核对 Softbus 实例、CPU 订货号、接口和 IP。"
                : "通过指定网卡核对目标 IP 和 MAC。";
            string summary = p.Project + "\r\n" + p.PlcName + "   " + p.CpuType + "\r\n" +
                (req.BoundTrial ? "定向试编   " + p.Target + "\r\n只操作归档副本，不连接目标、不下载、不写回原工程。\r\n" : "") +
                (req.TrialDownload ? "只下载本次新归档还原、试编和重开复编通过的副本。原工程保持打开，不写回、不更换绑定。\r\n" : "") +
                (req.Download && p.PasswordBlob.Length > 0 ? "如目标请求安全密码验证，将使用本机已保存的 PLC 访问密码。\r\n" : "") +
                (req.Command == "search" ? $"仅在 PN/IE  {req.SearchCard(p)} 搜索。\r\n" :
                    req.VerifyTarget ? "目标  " + p.Target + "\r\n" : "") +
                (req.Download ? "下载前" + verification + "未唯一匹配则中止。\r\n" : "") +
                (req.Command == "adapters" ? "读取本机 PN/IE 网卡和工程 CPU 型号，不搜索网络。" :
                    req.Command == "probe" ? verification + "\r\n" : "") +
                string.Join("\r\n", req.RequiredFor(p).Select(op => op.Key + "    " + op.Title)) +
                (req.Bridge == null ? "" : "\r\n" + req.Bridge.Summary) +
                sourceDigest +
                (req.Runtime == null ? "" : "\r\n" + req.Runtime.Summary) +
                (req.Download ? $"\r\n{req.Command}  --stop={req.Includes("stop")}  --start={req.Includes("start")}" : "") +
                (req.ExportCurrent ? "\r\n--current 包含当前会话未保存的修改。" : "") +
                (inputs == null ? "" : "\r\n" + inputs.Summary) +
                (pwm == null ? "" : "\r\n" + pwm.Summary) +
                (req.PwmVerify ? "\r\n只对新还原副本编译硬件和软件、保存及重开比对。原工程不写回。" : "") +
                (req.PwmApply ? "\r\n本版尚无经核实的 G2 写入映射，只执行预检并拒绝写入。" : "");
            Action check = () => req.Recheck(p);
            void Authorize(string context)
            {
                string details = summary + context;
                if (ask)
                {
                    string title = "每次确认  ·  " + ConfirmationTitle(req) + " (" + req.Command + ")";
                    ConfirmOnce(Environment.UserInteractive,
                        shown => Panel.Confirm(title, details + req.Runtime?.ConfirmationValue + req.Bridge?.ProgramEdit?.ConfirmationValue,
                            req.Field, trialDownload: req.TrialDownload,
                            acceptText: req.Bridge != null ? req.Bridge.Title :
                                req.Cleanup ? "删除并保存原工程" : req.PwmApply ? "确认硬件预检" :
                                req.Deletes ? (req.Download ? "删除并仿真下载" : "确认副本删除") : "确认允许",
                            shown: shown, simulation: req.Field && req.RequiredFor(p).Any(a => a.Simulation)),
                        phase => {
                            Paths.Log(req.Command, phase);
                            Console.WriteLine(req.Command + " " + phase);
                        });
                }
                check();
                Paths.Log(req.Command, (ask ? "confirmed " : "allowed ") + details);
            }
            // For download the approval belongs to the project held under TIA exclusive access.
            if (!req.RequiredFor(p).Any()) Paths.Log(req.Command, summary);
            else if (!req.Download) Authorize("");
            return Portal.Execute(req, p, inputs, check, Authorize, pwm);
        }

        internal static string ConfirmationTitle(Request req)
        {
            if (req.Bridge != null) return req.Bridge.Title;
            if (req.Runtime != null) return "本机仿真操作";
            if (req.Command == "search") return "搜索网络设备";
            if (req.Command == "probe") return "核对绑定目标";
            if (req.Cleanup) return "删除并保存原工程";
            if (req.Deletes) return req.Download ? "副本删除及仿真下载" : "副本删除";
            if (req.PwmApply) return "组态配置预检";
            if (req.PwmVerify) return "副本验证";
            if (req.Command == "apply" && req.Includes("configure") && req.Includes("code-edit"))
                return "代码修改和组态配置";
            return req.Required[0].Title;
        }

        private static int ReportExit(string command, int code)
        {
            if (BridgeRequest.Supports(command) || RuntimeOps.Handles(command) || command == "cleanup" || command == "pwm-apply" || command == "pwm-verify")
                try { Paths.Log(command, "ExitCode=" + code); }
                catch (Exception e) { Console.Error.WriteLine("未记录退出码 " + e.GetType().Name); }
            return code;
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
                    Console.WriteLine("instances             列出本机已上电的 PLCSIM Advanced Softbus 实例，不搜索网络");
                    Console.WriteLine("命令后用 --plc <名称> 选一台已保存的 PLC。直接命令、trial-download、退役、清理、预审和 PWM 命令必须指定。");
                    Console.WriteLine(Guide.BridgeHelp);
                    Console.WriteLine("adapters              列出本机 PN/IE 网卡及工程 CPU 型号，无需工具授权");
                    Console.WriteLine("status | export | archive   读取状态、导出快照或归档。compile 编译并保存原工程。");
                    Console.WriteLine("search 在指定网卡搜索。probe 核对绑定。两者按网卡或目标使用 sim-deploy 或 physical-deploy。");
                    Console.WriteLine("download-changes | download-software | download-all [--plc <名称>] [--stop] [--start]   增量、全部软件、硬件和软件。");
                    Console.WriteLine("apply [--plc <名称>] [--compile-types] <输入...>  验证副本后写回原工程。");
                    Console.WriteLine(Guide.PermissionRules);
                    Console.WriteLine("仿真下载与运行使用 sim-deploy，实机使用 physical-deploy。");
                    Console.WriteLine("trial-download --plc <名称> [--stop] [--start] [--retire 受审.tsv] [输入...]  仅限本机 Softbus，使用 sim-deploy，按内容核对 sim-program 或 sim-hardware。");
                    Console.WriteLine("所有下载均自动归档，提交前自动核对目标，无需预先执行 search 或 probe。");
                    Console.WriteLine("permissions 可检查源文件根目录。导入前可用 inspect <输入...> 只读预检，不连接博图。");
                    Console.WriteLine("inspect、trial、apply 可在清单前加 --compile-types，先列全部 udt/type，再列其他输入。");
                    Console.WriteLine("分两次事务导入，中间仅编译类型组，不保存。apply 后段失败可能留有已提交的类型修改。");
                    Console.WriteLine("inspect / trial --plc <名称> [--compile-types] [--review-retire 候选.tsv | --retire 受审.tsv] [输入...]");
                    Console.WriteLine("trial --plc <名称> --bound [--compile-types] [输入...]  按已绑定目标的权限试编副本，不连接或下载。");
                    Console.WriteLine("inspect 只检查文件。trial --review-retire 仅预审，核对副本后输出 RetireReview.tsv。");
                    Console.WriteLine("候选表头 " + RetirePlan.Selection + "   支持 OB、InstanceDB、GlobalDB、FB、FC、UDT，引用方在前。");
                    Console.WriteLine("GlobalDB 按实际块号填写，与 InstanceDB 共用编号。UDT 的 Number 填 -，外层类型先于内层类型。");
                    Console.WriteLine("受审表头 " + RetirePlan.Header + "   ReferencedBy 为 - 或前序引用方，如 GlobalDB#12,UDT#Frame。");
                    Console.WriteLine("扩展候选表头 " + RetirePlan.ExtendedSelection + "   可混合 Tag，填变量表相对路径，块的附加列填 -。");
                    Console.WriteLine("扩展受审表头 " + RetirePlan.ExtendedHeader);
                    Console.WriteLine("若确认局部成员投影，四列候选也会生成扩展受审表。OwnerReadsSHA256 绑定局部读写证据，请原样保留。");
                    Console.WriteLine("含 UDT 成员声明证据的受审表头 " + RetirePlan.DeclarationHeader);
                    Console.WriteLine("DeclarationSHA256 绑定声明位置和类型身份。实例 DB、所属 FB 都在所用 UDT 之前。缺列或证据变化须从候选表重新预审。");
                    Console.WriteLine("清单用源目录内相对路径和 UTF-8。trial / trial-download --retire 仅删除副本对象，拒绝清单外引用、apply 和常规下载。");
                    Console.WriteLine("cleanup --plc <名称> --retire <受审.tsv>  需要 program 和 deploy。副本验证后清理并保存离线原工程，不接受导入或下载。");
                    Console.WriteLine("pwm-status --plc <名称>  导出能力与证据。pwm-preview / pwm-verify / pwm-apply --plc <名称> <相对.tsv>");
                    Console.WriteLine("读取和预览无需单独授权。副本编译需 deploy，写入预检另需 hardware。本版缺少 G2 写入映射，拒绝自动写入。");
                    Console.WriteLine("PWM 表头 " + PwmPlan.Header);
                    Console.WriteLine(Guide.AskOrder);
                    Console.WriteLine("输入  类型:相对路径[:组名]   支持 scl、udt、block、type、tags 或 ua:相对路径.xml:接口名。");
                    return 0;
                }
                if (cmd == "doctor" && args.Length == 1) { Doctor(); return 0; }
                if (cmd == "instances" && args.Length == 1)
                {
                    var instances = ListInstances();
                    Console.WriteLine("Instance\tCPU\tArticle\tState\tInterface\tIP");
                    foreach (var item in instances)
                        Console.WriteLine($"{item.Name}\t{item.Cpu}\t{item.Article}\t{item.State}\t{item.Interface}\t{item.IP}");
                    if (instances.Length == 0) Console.WriteLine("未发现已上电的 Softbus 实例。");
                    return 0;
                }
                if (cmd == "guide" && args.Length == 1)
                {
                    Paths.CheckInstalled();
                    Console.WriteLine(Guide.Text());
                    return 0;
                }
                if (cmd == "inspect" && args.Length > 1)
                {
                    Paths.CheckInstalled();
                    var request = new Request(new[] { "trial" }.Concat(args.Skip(1)).ToArray());
                    if (request.Sources.Length == 0 && request.RetirePath == null)
                        throw new ArgumentException("请指定预检输入。");
                    var policy = Policy.Read();
                    if (request.PlcName != null) policy = policy.ForPlc(request.PlcName);
                    if (request.RetirePath != null) Console.WriteLine("仅检查清单和文件。未连接博图，未核对实际块身份和引用。");
                    Console.WriteLine(Imports.Load(request, policy.Sources()).Summary);
                    return 0;
                }
                if (cmd == "permissions" && args.Length == 1)
                {
                    Paths.CheckInstalled();
                    var p = Policy.Read();
                    Console.WriteLine(PermissionStatus(p));
                    Console.WriteLine("Project=" + p.Project);
                    Console.WriteLine("SourceRoot=" + p.SourceRoot);
                    Console.WriteLine("SourceRootStatus=" + Policy.SourceStatus(p.SourceRoot, out bool available));
                    if (!available)
                        Console.WriteLine("操作授权不代表输入可用。inspect、apply 及带输入的试编需要可用的源文件根目录。");
                    if (p.Project.Length > 0)
                    {
                        Console.WriteLine("PLC=" + p.PlcName + "  " + p.CpuType + "\nTarget=" + p.Target);
                        Console.WriteLine("共享权限 PLC（* 默认）");
                        foreach (var plc in p.Plcs)
                            Console.WriteLine((plc.Name == p.PlcName ? "* " : "  ") + plc.Name + "  " + plc.CpuType + "  " + plc.Target);
                    }
                    foreach (var op in Policy.Actions)
                        Console.WriteLine("{0,-21} {1,-6}  {2}", op.Key, p.Effective(op, DateTime.UtcNow.Ticks), op.Title);
                    Console.WriteLine("前缀 sim- 表示仿真，physical- 表示实机。无前缀表示离线工程。");
                    Console.WriteLine(Guide.PermissionRules);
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
                return ReportExit(cmd, 0);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e.GetType().Name + "  " + e.Message);
                return ReportExit(cmd, e is UnauthorizedAccessException ? 3 : e is ArgumentException ? 2 : 1);
            }
        }
    }
}
