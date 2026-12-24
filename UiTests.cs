using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace OpennessDesk
{
    // Compiled into DeskUiTests only. Do not start the application, use its named
    // events, read user files, show a top-level window or load the Siemens services.
    internal static class Program
    {
        internal static string Version => typeof(Program).Assembly.GetName().Version.ToString(3);
    }

    internal static class Guide
    {
        internal static void Show(Form form) => throw new InvalidOperationException("Unexpected guide");
    }

    internal static class Desktop
    {
        internal const string RestoreEvent = null;
        internal static string Home;
        internal static Action<Form> Scenario, Editor;
        internal static bool Approve = true;
        internal static string Error;
        internal static bool ConfirmSettings(string title, string details, bool field, Form owner) => Approve;
        internal static void SaveError(Form owner, Exception error) => Error = error.Message;

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        private static void Mount(Form form)
        {
            form.TopLevel = false;
            form.ShowInTaskbar = false;
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-20000, -20000);
            form.Visible = true; // Child of the invisible WinForms parking window.
            Application.DoEvents();
            if (form.TopLevel || IsWindowVisible(form.Handle)) throw new Exception("Unexpected visible window");
        }

        internal static void Run(Form form, NotifyIcon tray)
        {
            Mount(form);
            if (tray.Visible) throw new Exception("Unexpected tray");
            Scenario(form);
            form.Hide();
        }

        internal static DialogResult EditAddress(Form dialog, Form owner)
        {
            Mount(dialog);
            Editor(dialog);
            return dialog.DialogResult;
        }
    }

    internal static class UiTests
    {
        private const string Model = "OrderNumber:EXAMPLE/V1.0";
        private static int checks, writes, trustReads;
        private static string a, b, sources, trust;
        private static Policy persisted;
        private static readonly List<string> failures = new List<string>();
        private static readonly ManualResetEventSlim release = new ManualResetEventSlim(false);
        private static volatile bool delayed, failing, connecting;
        private static NetworkCard[] cards;

        private static void Check(bool condition, string test)
        {
            checks++;
            if (!condition) failures.Add(test);
        }
        private static IEnumerable<Control> All(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (var next in All(child)) yield return next;
            }
        }
        private static T Find<T>(Control root, string name) where T : Control =>
            All(root).OfType<T>().Single(c => c.AccessibleName == name);
        private static Button Button(Control root, string text) =>
            All(root).OfType<Button>().Single(c => c.Text == text && c.Visible);
        private static void Click(Control root, string text)
        {
            var button = Button(root, text);
            if (!button.Enabled) throw new Exception("Disabled button " + text);
            button.PerformClick();
            Application.DoEvents();
        }
        private static void Wait(Func<bool> done, string step)
        {
            var watch = Stopwatch.StartNew();
            do
            {
                Application.DoEvents();
                if (done()) return;
                Thread.Sleep(10);
            } while (watch.ElapsedMilliseconds < 5000);
            throw new TimeoutException(step);
        }
        private static bool Shows(Control root, string text) =>
            All(root).OfType<Label>().Any(l => l.Visible && l.Text.Contains(text));

        private static void Capture(Form form, string name)
        {
            Application.DoEvents();
            using (var image = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(Path.Combine(Desktop.Home, name + ".png"), ImageFormat.Png);
            }
        }

        private static PlcInfo[] ListPlcs(string path)
        {
            if (delayed && !release.Wait(5000)) throw new TimeoutException();
            if (failing) throw new InvalidOperationException("模拟读取失败");
            if (path == b) return new[] { new PlcInfo("Lab", Model) };
            if (!string.Equals(path, a, StringComparison.OrdinalIgnoreCase)) throw new Exception("Unknown fixture");
            return new[] { new PlcInfo("Lab", Model), new PlcInfo("Backup", "CPU 2") };
        }

        private static SimEndpoint Instance() =>
            new SimEndpoint("LabSim", "Sim", "EXAMPLE", "Run", "X1", "192.0.2.15", 7);

        private static void Save(Policy draft)
        {
            persisted = Policy.Decode(draft.Encode());
            draft.Revision = (++writes).ToString();
        }

        private static void Run(Policy policy, Action<Form> scenario)
        {
            Desktop.Scenario = scenario;
            Panel.Edit(policy, () => {
                if (connecting && !release.Wait(5000)) throw new TimeoutException();
                return "模拟连接成功，已断开";
            }, () => { trustReads++; return trust; }, Save, listPlcs: ListPlcs,
                listInstances: () => new[] { Instance() },
                query: (req, revision) => req.Command == "adapters" ? new NetworkResult { Cards = cards }
                    : throw new InvalidOperationException("Unexpected search"));
        }

        private static void Exercise(Form f)
        {
            var tabs = All(f).OfType<TabControl>().Single();
            var project = Find<TextBox>(f, "TIA Portal V21 工程");
            var root = Find<TextBox>(f, "源文件根目录（有导入文件时必填）");
            var plc = Find<ComboBox>(f, "默认 PLC");
            var expiry = Find<ComboBox>(f, "现场直接授权期限");
            var reset = Button(f, "撤销修改");
            var save = Button(f, "保存设置");
            string Label(string name) => Find<Label>(f, name).Text;
            string Value(string name) => Find<TextBox>(f, "已保存的" + name).Text;
            void Page(string title)
            {
                Click(f, title);
                Check(tabs.SelectedTab.Text == title && Shows(f, title) &&
                    tabs.TabPages.Cast<TabPage>().Count(t => t.Visible) == 1, "navigation " + title);
            }
            void Refresh()
            {
                Click(f, "刷新 PLC");
                Wait(() => project.Enabled, "PLC read");
            }
            void SaveSettings()
            {
                int before = writes;
                Click(f, "保存设置");
                if (Desktop.Error != null) throw new Exception("Unexpected save failure " + Desktop.Error);
                Check(writes == before + 1 && !reset.Enabled && Label("保存状态").Contains("已保存"), "saved clean draft");
            }

            Check(tabs.SelectedTab.Text == "项目设置" && !save.Enabled && Label("源目录状态").Contains("未配置"),
                "empty project starts in settings");
            project.Text = a;
            trust = "MATCH";
            Refresh();
            Check(plc.Items.Count == 2 && !save.Enabled && Label("博图长期授权") == "已长期授权", "listing updates trust");
            plc.SelectedIndex = 0;
            root.Text = sources;
            Click(f, "检查目录");
            Check(Label("源目录状态").Contains("可用") && Label("源目录状态").Contains("草稿"), "read-only draft preflight");
            Desktop.Approve = false;
            Click(f, "保存设置");
            Check(reset.Enabled && writes == 0 && Value("工程文件") == "未设置", "cancel keeps original");
            Desktop.Approve = true;
            SaveSettings();
            Check(Label("源目录状态").Contains("已保存设置"), "source shows saved status");
            root.Text = Path.Combine(Desktop.Home, "Missing");
            Click(f, "保存设置");
            Check(Desktop.Error != null && persisted.SourceRoot == sources && reset.Enabled && writes == 1,
                "invalid source cannot overwrite saved configuration");
            Desktop.Error = null;
            Click(f, "撤销修改");
            Check(root.Text == sources && !reset.Enabled, "undo after failed save");
            Page("状态");
            Check(Value("工程文件") == a && Value("默认 PLC") == "Lab" && Value("源文件根目录") == sources &&
                Label("博图长期授权") == "已长期授权", "first save populates overview");
            Click(f, "连接博图并请求授权");
            Wait(() => Button(f, "连接博图并请求授权").Enabled, "connection");
            Check(Label("工程连接测试") == "测试通过", "mock connection");
            Page("现场权限");
            trust = "UNKNOWN";
            Page("状态");
            Check(Label("博图长期授权") == "暂时无法确认" && Label("工程连接测试") == "测试通过",
                "unreadable trust does not change test result");
            trust = "MATCH";
            Page("项目设置");
            plc.SelectedIndex = 1;
            Page("状态");
            Check(Value("默认 PLC") == "Lab" && reset.Enabled, "overview keeps saved default during edit");
            Click(f, "连接博图并请求授权");
            Check(Find<TextBox>(f, "连接提示").Text.Contains("撤销"), "dirty connection protected");
            Click(f, "撤销修改");
            Page("项目设置");
            Page("状态");
            Check(Label("工程连接测试") == "测试通过" && Find<TextBox>(f, "连接提示").Text.Contains("模拟连接成功"),
                "undo restores the last test for the same project");
            Page("项目设置");
            project.Text = a.ToUpperInvariant();
            Refresh();
            Check(!reset.Enabled && plc.SelectedIndex == 0 && Shows(f, "A.ap21"), "case-only change keeps same scope");
            Page("现场 PLC");
            Desktop.Editor = d => {
                Find<ComboBox>(d, "绑定方式").SelectedIndex = (int)BindingKind.Softbus;
                var list = Find<ListView>(d, "本机 Softbus 实例");
                Wait(() => list.Items.Count == 1, "mock instances");
                list.Items[0].Selected = true;
                Application.DoEvents();
                Click(d, "确定");
            };
            Find<Button>(f, "指定地址 Lab").PerformClick();
            Check(Label("Lab 实例接口").Contains("LabSim") && reset.Enabled, "draft target shown");
            Page("离线工程");
            Click(f, "直接授权读取、导出、归档和副本试编");
            Page("现场权限");
            Find<ComboBox>(f, "完整软件下载").SelectedIndex = (int)Mode.Allow;
            Find<ComboBox>(f, "下载后启动").SelectedIndex = (int)Mode.Ask;
            expiry.SelectedIndex = 2;
            trust = "CHECK_ENTRY";
            SaveSettings();
            Check(Label("博图长期授权") == "条目不匹配" && expiry.SelectedIndex == 0, "save updates trust and deadline");
            trust = "MATCH";
            Page("状态");
            Check(Label("工程连接测试") == "测试通过" && Label("博图长期授权") == "已长期授权" &&
                Value("默认 PLC IP") == Instance().IP && Value("网卡或仿真实例").Contains("LabSim") &&
                Value("默认 PLC MAC").Contains("无需") && Label("已保存的离线权限").Contains("4 项") &&
                Label("已保存的现场权限").Contains("直接授权 1 项") && Label("已保存的现场权限").Contains("每次确认 1 项"),
                "saved permissions, target, connection and trust agree");
            Capture(f, "saved");
            Page("项目设置");
            plc.SelectedIndex = 1;
            SaveSettings();
            Page("状态");
            Check(Value("默认 PLC") == "Backup" && Value("默认 PLC 型号") == "CPU 2" &&
                Value("默认 PLC IP") == "未设置" && !Value("默认 PLC MAC").Contains("Softbus"),
                "new default clears old address and interface");
            Page("项目设置");
            failing = true;
            Refresh();
            Check(!save.Enabled && plc.Items.Count == 0 && Shows(f, "模拟读取失败"), "failed read clears stale values");
            failing = false;
            Refresh();
            Check(plc.SelectedIndex == 1 && !reset.Enabled && Label("Lab 实例接口").Contains("LabSim"), "retry restores draft");
            delayed = true;
            Click(f, "刷新 PLC");
            Check(!save.Enabled && reset.Enabled && !project.Enabled, "busy project");
            Click(f, "撤销修改");
            int beforeRead = trustReads;
            release.Set();
            Wait(() => trustReads > beforeRead, "late PLC discovery");
            delayed = false;
            Check(plc.SelectedIndex == 1 && project.Enabled && !reset.Enabled, "late result after undo");
            Page("状态");
            release.Reset();
            connecting = true;
            Click(f, "连接博图并请求授权");
            Page("项目设置");
            project.Text = b;
            Refresh();
            Check(Label("源目录状态").Contains("工程切换草稿") && Label("Lab IP") == "未指定" &&
                Policy.Actions.Where(op => op.Field).All(op => Find<ComboBox>(f, op.Title).SelectedIndex == (int)Mode.Deny),
                "cross-project draft drops previous targets and field permissions");
            Page("状态");
            Check(Value("工程文件") == a && Value("默认 PLC") == "Backup", "unsaved switch never affects overview");
            SaveSettings();
            release.Set();
            Wait(() => Button(f, "连接博图并请求授权").Enabled, "late connection");
            connecting = false;
            Check(Label("工程连接测试") == "未测试" && Label("博图长期授权") == "已长期授权" &&
                Value("工程文件") == b && Value("默认 PLC") == "Lab" && Value("源文件根目录") == sources &&
                Label("已保存的现场权限") == "全部禁止", "late success cannot replace a different project");
            Page("项目设置");
            Check(!Shows(f, "已禁止新工程") && !Shows(f, "保存前核对") && Label("源目录状态").Contains("已保存设置"),
                "switch notice cleared after saving B");
            Check(Shows(f, "B.ap21") && !Shows(f, "A.ap21"), "active filename visible even for long paths");
            Check(persisted.Until == 0 && !expiry.Enabled && expiry.SelectedIndex == 1, "no previous project deadline");
            Capture(f, "changed");
            f.ClientSize = new Size(680, 540);
            foreach (TabPage page in tabs.TabPages) Page(page.Text);
            Check(Shows(f, "尚未检查") && !Button(f, "安装并重启").Enabled, "updater idle");
            Page("操作日志");
            var log = Find<ListView>(f, "最近操作，最新记录在前");
            var kind = Find<ComboBox>(f, "按结果筛选");
            var detail = Find<TextBox>(f, "完整操作详情");
            Check(log.Items.Count == 2 && log.Items[0].SubItems[2].Text == "CPU 状态", "fixture log populated");
            kind.SelectedItem = "下载回调";
            Check(log.Items.Count == 1 && detail.Text.Contains("Callback=Example"), "callback details match selection");
            Page("现场权限");
            File.AppendAllText(Path.Combine(Desktop.Home, "history.tsv"),
                "2026-01-01T00:00:02Z\ttrial-download\tproject scope=Copy Modified=False\n");
            Page("操作日志");
            Check(kind.Text == "下载回调" && log.Items.Count == 1 && detail.Text.Contains("Callback=Example"),
                "new log rows preserve filter after switching pages");
            Click(f, "清空筛选");
            Check(log.Items.Count == 3 && log.Items[0].SubItems[2].Text == "工程状态", "new row shown when filter cleared");
            Page("状态");
            Capture(f, "compact");
        }

        private static void Reopen(Form f)
        {
            Check(Find<Label>(f, "已保存的现场权限").Text.Contains("每次确认 1 项") &&
                Find<Label>(f, "已保存的现场权限").Text.Contains("已过期"), "expired grants excluded from active count");
            Click(f, "现场权限");
            var expiry = Find<ComboBox>(f, "现场直接授权期限");
            Check(expiry.SelectedIndex == 0 && expiry.Text.Contains("已过期") && Shows(f, "直接授权已过期"),
                "expired deadline visible on permissions page");
            expiry.SelectedIndex = 1;
            Check(!Shows(f, "直接授权已过期") && Button(f, "撤销修改").Enabled, "renewal is only a draft");
            Click(f, "撤销修改");
            Check(Shows(f, "直接授权已过期"), "undo restores expired state");
            Capture(f, "expiry");
            Click(f, "项目设置");
            var source = Find<Label>(f, "源目录状态");
            Check(source.Text.Contains("不可用"), "offline source unavailable");
            Click(f, "现场 PLC");
            Directory.CreateDirectory(persisted.SourceRoot);
            Click(f, "项目设置");
            Check(source.Text.Contains("可用。请用 inspect"), "source status refreshed on return");
            Click(f, "现场 PLC");
            cards = Array.Empty<NetworkCard>();
            Desktop.Editor = d => {
                Click(d, "刷新网卡");
                Wait(() => Button(d, "刷新网卡").Enabled, "refresh adapters");
                Check(!Button(d, "搜索 PLC").Enabled && Shows(d, "未找到或不唯一"), "stale card cannot search");
                Click(d, "取消");
            };
            Find<Button>(f, "指定地址 Lab").PerformClick();
            Desktop.Editor = d => {
                Check(!Button(d, "搜索 PLC").Enabled && Shows(d, "未找到或不唯一"), "missing adapter survives reopen");
                cards = new[] { new NetworkCard("Demo", 1), new NetworkCard("Demo", 1) };
                Click(d, "刷新网卡");
                Wait(() => Button(d, "刷新网卡").Enabled, "duplicate adapters");
                Check(!Button(d, "搜索 PLC").Enabled && Shows(d, "未找到或不唯一"), "duplicate adapter cannot search");
                cards = new[] { new NetworkCard("Demo", 1) };
                Click(d, "刷新网卡");
                Wait(() => Button(d, "刷新网卡").Enabled, "restored adapters");
                Check(Button(d, "搜索 PLC").Enabled, "matching adapter re-enables search");
                Click(d, "取消");
            };
            Find<Button>(f, "指定地址 Lab").PerformClick();
        }

        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                var folder = new DirectoryInfo(args.Single());
                if (!folder.Exists || folder.EnumerateFileSystemInfos().Any()) throw new IOException("Expected empty test directory");
                Paths.RejectLink(folder.FullName);
                Desktop.Home = folder.FullName;
                a = Path.Combine(Desktop.Home, "A.ap21");
                b = Path.Combine(Desktop.Home, "B.ap21");
                File.WriteAllText(a, "Mock");
                File.WriteAllText(b, "Mock");
                File.WriteAllText(Path.Combine(Desktop.Home, "history.tsv"),
                    "2026-01-01T00:00:00Z\ttrial-download\tselect Phase=Prepare Callback=Example Status=Applied\n" +
                    "2026-01-01T00:00:01Z\ttrial-download\tCPUActual=Stop\n");
                sources = folder.CreateSubdirectory("Sources").FullName;
                trust = "NOT_FOUND";
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                Application.EnableVisualStyles();
                Run(new Policy(), Exercise);
                persisted.SourceRoot = Path.Combine(Desktop.Home, "Restored");
                persisted.Adapter = "Demo";
                persisted.IP = "192.0.2.10";
                persisted.Mac = "02:00:00:00:00:10";
                persisted.Modes["download-software"] = Mode.Allow;
                persisted.Modes["start"] = Mode.Ask;
                persisted.Until = DateTime.UtcNow.AddMinutes(-5).Ticks;
                Run(Policy.Decode(persisted.Encode()), Reopen);
                Check(!AppDomain.CurrentDomain.GetAssemblies().Any(x => x.GetName().Name.StartsWith("Siemens.")),
                    "No Siemens runtime loaded");
                Console.WriteLine("UI " + checks + " checks, " + writes + " simulated saves. Fixtures " + folder.Name);
                foreach (var failure in failures) Console.Error.WriteLine("FAIL " + failure);
                return failures.Count == 0 ? 0 : 1;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { release.Set(); }
        }
    }
}
