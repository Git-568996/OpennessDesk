using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OpennessDesk
{
    // Compiled into DeskUiTests only. Do not start the application, use its named
    // events, read user files, show a top-level window or load the Siemens services.
    internal static class Program
    {
        internal static string Version => typeof(Program).Assembly.GetName().Version.ToString(3);
    }

    internal static class Desktop
    {
        internal static void ShowGuide(Form form) => throw new InvalidOperationException("Unexpected guide");
        internal const string RestoreEvent = null;
        internal static string Home;
        internal static Action<Form> Scenario, Editor;
        internal static bool Approve = true, ApproveField = true, SimulationPrompt;
        internal static string Error, Prompt;
        internal static bool ConfirmSettings(string title, string details, bool field, Form owner, bool simulation = false)
        {
            SimulationPrompt = simulation;
            Prompt = title + "\n" + details;
            return Approve && (!field || ApproveField);
        }
        internal static void SaveError(Form owner, Exception error) => Error = error.Message;

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        internal static void Mount(Form form)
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
            var root = Find<TextBox>(f, "源文件根目录（导入文件或使用清单时必填）");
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
            Page("操作权限");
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
            Page("操作权限");
            Find<ComboBox>(f, "仿真 · 编译下载").SelectedIndex = (int)Mode.Allow;
            Find<ComboBox>(f, "实机 · 编译下载").SelectedIndex = (int)Mode.Allow;
            SaveSettings();
            Check(!persisted.HasTarget && persisted.Modes["sim-deploy"] == Mode.Allow &&
                persisted.Modes["physical-deploy"] == Mode.Allow, "discovery may be authorized before target selection");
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
            Page("操作权限");
            ComboBox Grant(string key) => Find<ComboBox>(f, Policy.Actions.Single(op => op.Key == key).Title);
            var matrix = Find<TableLayoutPanel>(f, "操作权限表");
            Check(matrix.RowCount == 4 && matrix.ColumnCount == 4 &&
                new[] { "硬件组态", "代码修改", "编译下载", "离线", "仿真", "实机" }.All(label => Shows(f, label)) &&
                Shows(f, "代码修改包含删除") && Shows(f, "全部直接授权后，执行时不再确认") &&
                Shows(f, "文件预检无需授权") && Shows(f, "独立 RUN/STOP、运行值读写和诊断，不含强制") &&
                Shows(f, "仿真授权不适用于实机"), "three by three permissions table describes the exact scope");
            for (int i = 0; i < Policy.Actions.Length; i++)
            {
                var choice = Grant(Policy.Actions[i].Key);
                Check(choice.Parent == matrix && matrix.GetColumn(choice) == 1 + i / 3 &&
                    matrix.GetRow(choice) == 1 + i % 3 && choice.SelectedIndex == (int)Mode.Deny &&
                    choice.Items.Count == 3 && choice.Items[1].ToString() == "每次确认" &&
                    choice.Items[2].ToString() == "直接授权", "grant cell placement and choices " + i);
            }
            Check(Shows(f, "请重新选择对应目标的权限"), "new Softbus binding resets discovery grants");
            Grant("program").SelectedIndex = (int)Mode.Allow;
            Grant("deploy").SelectedIndex = (int)Mode.Allow;
            Check(Grant("hardware").SelectedIndex == (int)Mode.Deny && !expiry.Enabled,
                "offline grants do not include hardware, downloads or expiry");
            Grant("sim-deploy").SelectedIndex = (int)Mode.Allow;
            Grant("sim-program").SelectedIndex = (int)Mode.Ask;
            Check(expiry.Enabled && expiry.Items.Count == 5 &&
                expiry.Items.Cast<string>().Skip(1).SequenceEqual(new[] { "30 分钟", "2 小时", "8 小时", "长期有效" }),
                "target expiry applies to simulation and hardware grants");
            Capture(f, "permissions");
            expiry.SelectedIndex = 2;
            trust = "CHECK_ENTRY";
            SaveSettings();
            Check(Label("博图长期授权") == "条目不匹配" && expiry.SelectedIndex == 0 &&
                expiry.Text.Contains("保留原值") && !expiry.Text.Contains("本地时间") && Shows(f, "期限按本地时间显示"),
                "save updates trust and compact local deadline");
            Check(persisted.Modes["hardware"] == Mode.Deny && persisted.Modes["program"] == Mode.Allow &&
                persisted.Modes["deploy"] == Mode.Allow, "independent offline grants survive save");
            Check(persisted.Modes["sim-deploy"] == Mode.Allow && persisted.Modes["sim-program"] == Mode.Ask &&
                Desktop.SimulationPrompt &&
                Policy.Actions.Where(op => op.Field && !op.Simulation).All(op => persisted.Modes[op.Key] == Mode.Deny),
                "granting virtual access leaves all physical permissions denied");
            Desktop.Prompt = null;
            Desktop.ApproveField = false;
            SaveSettings();
            Desktop.ApproveField = true;
            Check(Desktop.Prompt == null, "unchanged field grants do not require another settings prompt");
            trust = "MATCH";
            Page("状态");
            Check(Label("工程连接测试") == "测试通过" && Label("博图长期授权") == "已长期授权" &&
                Value("默认 PLC IP") == Instance().IP && Value("网卡或仿真实例").Contains("LabSim") &&
                Value("默认 PLC MAC").Contains("无需") && Label("已保存的离线权限").Contains("直接授权 2 项") &&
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
                Shows(f, "已将新工程的九项权限全部设为禁止") &&
                Policy.Actions.All(op => Find<ComboBox>(f, op.Title).SelectedIndex == (int)Mode.Deny),
                "cross-project draft drops previous targets, editing and field permissions");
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
            Page("操作权限");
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
            Click(f, "操作权限");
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

        private static void ExerciseWebCredentials()
        {
            var policy = new Policy { Project = a };
            var lab = new PlcInfo("Lab", Model) {
                Adapter = "Lab Adapter", Number = 1, IP = "192.0.2.41", Mac = "02:00:00:00:00:41"
            };
            policy.SetPlcs(new[] { lab }, lab.Name);
            string download = PlcPassword.Seal(policy, "download only");
            policy.PasswordBlob = download;
            policy.Modes["physical-deploy"] = Mode.Allow;
            string user = Guid.NewGuid().ToString("N"), pass = Guid.NewGuid().ToString("N"), pin = new string('A', 64);
            Desktop.Prompt = Desktop.Error = null;
            Run(policy, f => {
                Click(f, "现场 PLC");
                void Edit(Action<Form> scenario)
                {
                    Desktop.Editor = scenario;
                    Find<Button>(f, "指定地址 Lab").PerformClick();
                    Application.DoEvents();
                }
                Edit(d => {
                    var login = Find<TextBox>(d, "Web API 用户名");
                    var secret = Find<TextBox>(d, "Web API 密码");
                    var key = Find<TextBox>(d, "服务器证书 SHA-256 指纹");
                    Check(login.Visible && secret.UseSystemPasswordChar && key.Visible && Button(d, "导入 .cer").Enabled &&
                        !Button(d, "清除 Web 凭据").Enabled, "Web login is separate, masked and optional");
                    var viewport = All(d).OfType<System.Windows.Forms.Panel>().First(control => control.AutoScroll);
                    viewport.AutoScrollPosition = new Point(0, viewport.VerticalScroll.Maximum);
                    Application.DoEvents();
                    Check(login.Top == secret.Top && login.Parent.Top == secret.Parent.Top &&
                        viewport.RectangleToScreen(viewport.ClientRectangle).Contains(key.RectangleToScreen(key.ClientRectangle)),
                        "Web login fields align and the complete certificate entry can scroll into view");
                    Capture(d, "web-credentials");
                    login.Text = user;
                    secret.Text = pass;
                    Click(d, "确定");
                    Check(d.DialogResult != DialogResult.OK && Shows(d, "请核对服务器证书") &&
                        !Shows(d, pass) && policy.WebBlob.Length == 0, "Web PIN required, failure leaves settings untouched");
                    key.Text = pin;
                    Click(d, "确定");
                });
                Check(Button(f, "撤销修改").Enabled && policy.WebBlob == "", "new Web login stays a draft");
                Click(f, "保存设置");
                Check(Desktop.Error == null && Desktop.Prompt != null && Desktop.Prompt.Contains("已设 Web 凭据") &&
                    !new[] { user, pass, pin, policy.WebBlob }.Any(Desktop.Prompt.Contains) &&
                    policy.PasswordBlob == download && WebCredential.Open(persisted).User == user &&
                    policy.Modes["physical-deploy"] == Mode.Allow, "saved Web login preserves independent download password");
                Desktop.Prompt = null;
                Edit(d => {
                    Check(Shows(d, "已加密保存") && new[] { "Web API 用户名", "Web API 密码", "服务器证书 SHA-256 指纹" }
                        .All(name => Find<TextBox>(d, name).TextLength == 0), "saved Web credentials never echoed");
                    Click(d, "确定");
                });
                Check(!Button(f, "撤销修改").Enabled && Desktop.Prompt == null, "empty fields retain existing Web access");
                Edit(d => {
                    Click(d, "清除 Web 凭据");
                    Check(Shows(d, "保存后清除"), "Web deletion remains a draft");
                    Click(d, "取消");
                });
                Check(!Button(f, "撤销修改").Enabled && policy.WebBlob.Length != 0, "Web clear cancellation");
                Edit(d => {
                    Click(d, "清除 Web 凭据");
                    Click(d, "确定");
                });
                Check(Button(f, "撤销修改").Enabled, "Web-only removal is tracked");
                Click(f, "撤销修改");
                Edit(d => {
                    Find<TextBox>(d, "Web API 密码").Text = pass;
                    Find<TextBox>(d, "PLC IP").Text = "192.0.2.42";
                    Check(Find<TextBox>(d, "Web API 密码").TextLength == 0, "editing IP never carries a draft Web secret");
                    Click(d, "确定");
                });
                Click(f, "保存设置");
                Check(policy.IP == "192.0.2.42" && policy.WebBlob == "" && policy.PasswordBlob == "" &&
                    policy.Modes["physical-deploy"] == Mode.Deny, "target change clears both credentials and direct access");
                Edit(d => {
                    var mode = Find<ComboBox>(d, "绑定方式");
                    mode.SelectedIndex = (int)BindingKind.TcpIp;
                    Check(Find<TextBox>(d, "Web API 用户名").Visible, "TCP/IP simulation can have separate Web access");
                    mode.SelectedIndex = (int)BindingKind.Softbus;
                    Wait(() => Find<ListView>(d, "本机 Softbus 实例").Items.Count == 1, "Softbus switch");
                    Check(!Find<TextBox>(d, "Web API 用户名").Visible && !Find<TextBox>(d, "Web API 密码").Visible &&
                        !Find<TextBox>(d, "服务器证书 SHA-256 指纹").Visible, "Softbus has no Web access controls");
                    Click(d, "取消");
                });
            });
            Desktop.Prompt = Desktop.Error = null;
        }

        private static void ExerciseRecovery()
        {
            foreach (var phase in new[] { PolicyPhase.Initial, PolicyPhase.BeforeSave, PolicyPhase.AfterSave })
            {
                var policy = new Policy();
                int attempts = 0;
                Desktop.Error = Desktop.Prompt = null;
                Desktop.Scenario = form => {
                    string Feedback() => Find<Label>(form, "保存状态").Text;
                    var project = Find<TextBox>(form, "TIA Portal V21 工程");
                    var save = Button(form, "保存设置");
                    Check(Feedback().Contains("覆盖") && !save.Enabled && policy.Plcs.Length == 0,
                        "unreadable settings start in a clearly marked empty draft");
                    project.Text = a;
                    Click(form, "刷新 PLC");
                    Wait(() => project.Enabled, "recovery PLC list");
                    Find<ComboBox>(form, "默认 PLC").SelectedIndex = 0;
                    Desktop.Approve = false;
                    Click(form, "保存设置");
                    Check(attempts == 0 && Desktop.Prompt.Contains("确认覆盖旧配置") && Desktop.Prompt.Contains(".bak") &&
                        Feedback().Contains("覆盖"), "declining overwrite keeps draft without saving");
                    Desktop.Approve = true;
                    Click(form, "保存设置");
                    if (phase == PolicyPhase.Initial)
                    {
                        Check(attempts == 1 && Desktop.Error == null && Feedback().Contains("已保存") &&
                            policy.Project == a && !policy.HasTarget && policy.Modes.Values.All(mode => mode == Mode.Deny),
                            "explicit reset saves without inheriting grants");
                        return;
                    }
                    Click(form, "状态");
                    Click(form, "项目设置");
                    Check(attempts == 1 && !save.Enabled && Feedback().Contains(phase == PolicyPhase.AfterSave ?
                        "复读失败" : "配置已变化") && Desktop.Error.Contains("permissions"),
                        "stale draft cannot overwrite on retry " + phase);
                };
                Panel.Edit(policy, () => { throw new Exception("Unexpected connection"); }, () => "MATCH", draft => {
                    attempts++;
                    if (phase != PolicyPhase.Initial) throw new PolicyReadException(phase,
                        phase == PolicyPhase.AfterSave ? PolicyStep.Unprotect : PolicyStep.Changed);
                    draft.Revision = "mock";
                }, listPlcs: ListPlcs, listInstances: () => new[] { Instance() },
                    query: (req, rev) => throw new Exception("Unexpected recovery query"), replacing: true);
            }
            Desktop.Error = Desktop.Prompt = null;
        }

        private static void ExerciseUpgradeReview()
        {
            // Model an in-memory legacy import. The UI must treat the saved credential as opaque.
            string blob = Convert.ToBase64String(Encoding.ASCII.GetBytes("mock ciphertext"));
            var lab = new PlcInfo("Lab", Model) { PasswordBlob = blob };
            Instance().Assign(lab);
            var prior = new Policy { Project = a, SourceRoot = sources, Until = DateTime.UtcNow.AddHours(2).Ticks };
            prior.SetPlcs(new[] { lab }, lab.Name);
            foreach (var op in Policy.Actions) prior.Modes[op.Key] = Mode.Allow;
            var policy = Policy.Decode(prior.Encode());
            policy.RequireReview();
            int before = writes;
            trust = "MATCH";
            Run(policy, f => {
                var overview = Find<Label>(f, "状态页升级提示");
                var review = Find<Label>(f, "操作权限升级提示");
                var summary = Find<Label>(f, "已保存的现场权限");
                var expiry = Find<ComboBox>(f, "现场直接授权期限");
                var download = Find<ComboBox>(f, "仿真 · 编译下载");
                bool AllDenied() => Policy.Actions.All(op =>
                    Find<ComboBox>(f, op.Title).SelectedIndex == (int)Mode.Deny);
                Check(overview.Visible && overview.Text.Contains("核对 PLC 绑定") && summary.Text.Contains("全部禁止") &&
                    summary.Text.Contains("待核对") && Find<Label>(f, "博图长期授权").Text == "已长期授权",
                    "upgrade blocks field operations independently of portal trust");
                Check(Find<TextBox>(f, "已保存的工程文件").Text == a && Find<TextBox>(f, "已保存的源文件根目录").Text == sources &&
                    Find<TextBox>(f, "已保存的网卡或仿真实例").Text.Contains("LabSim") &&
                    Find<TextBox>(f, "已保存的默认 PLC IP").Text == Instance().IP, "upgrade retains project and Softbus target");
                Capture(f, "upgrade-status");
                Click(f, "项目设置");
                Check(Shows(f, "本机明文 XML") && Shows(f, "配置目录的读取权限"), "local storage disclosure in settings");
                Click(f, "操作权限");
                Check(AllDenied(), "all nine prior grants require explicit review");
                Click(f, "现场 PLC");
                Desktop.Editor = d => {
                    var instances = Find<ListView>(d, "本机 Softbus 实例");
                    Wait(() => instances.Items.Count == 1, "retained mock Softbus instance");
                    Check(Shows(d, "已加密") && Find<TextBox>(d, "PLC 访问密码").TextLength == 0, "retained password is masked");
                    Click(d, "清除密码");
                    Check(Shows(d, "保存后清除"), "removal is a draft");
                    Click(d, "取消");
                };
                Find<Button>(f, "指定地址 Lab").PerformClick();
                Check(!Button(f, "撤销修改").Enabled && policy.PasswordBlob == blob, "cancelled password removal retains binding");
                Click(f, "操作权限");
                Check(review.Visible && review.Text.Contains("九项权限全部禁止") && AllDenied() && !expiry.Enabled &&
                    expiry.SelectedIndex == 1, "upgrade requires new field selections and lifetime");
                Capture(f, "upgrade-field");
                Desktop.Approve = false;
                Click(f, "保存设置");
                Check(writes == before && policy.FieldReview && review.Visible && Desktop.Prompt.Contains("核对升级后的工程和权限") &&
                    Policy.Actions.All(op => Desktop.Prompt.Contains(op.Title + "    禁止")) &&
                    Desktop.Prompt.Contains("LabSim") && Desktop.Prompt.Contains("已设密码") && !Desktop.Prompt.Contains(blob),
                    "cancelled review shows binding without exposing credentials");
                Find<ComboBox>(f, "离线 · 代码修改").SelectedIndex = (int)Mode.Allow;
                Find<ComboBox>(f, "仿真 · 代码修改").SelectedIndex = (int)Mode.Ask;
                Click(f, "保存设置");
                Check(writes == before && policy.FieldReview && Desktop.Prompt.Contains("离线 · 代码修改    直接授权") &&
                    Desktop.Prompt.Contains("仿真 · 代码修改    每次确认") && Desktop.Prompt.Contains("实机 · 硬件组态    禁止") &&
                    Desktop.Prompt.Contains("代码修改包含删除") && Desktop.Prompt.Contains("单独保存覆盖整个工程"),
                    "review accurately displays all three grant modes and write effects");
                Click(f, "撤销修改");
                Click(f, "操作权限");
                Desktop.Approve = true;
                download.SelectedIndex = (int)Mode.Allow;
                Click(f, "状态");
                Check(overview.Visible && summary.Text.Contains("全部禁止"), "draft permission never changes the saved summary");
                Click(f, "操作权限");
                Check(review.Visible && download.SelectedIndex == (int)Mode.Allow && expiry.Enabled,
                    "review navigation preserves explicit draft");
                Desktop.ApproveField = false;
                Click(f, "保存设置");
                Check(writes == before && policy.FieldReview && Desktop.Prompt.Contains("确认现场直接授权"),
                    "review cannot bypass direct authorization confirmation");
                Desktop.ApproveField = true;
                Click(f, "撤销修改");
                Check(AllDenied() && !expiry.Enabled && review.Visible, "undo retains upgrade block");
                download.SelectedIndex = (int)Mode.Ask;
                Click(f, "保存设置");
                Check(writes == before + 1 && !policy.FieldReview && !review.Visible && !persisted.FieldReview &&
                    Desktop.Prompt.Contains("仿真 · 编译下载") && persisted.PasswordBlob == blob && persisted.Kind == BindingKind.Softbus &&
                    persisted.Project == a && persisted.SourceRoot == sources, "explicit review retains the unchanged credential and target");
                Check(persisted.Modes["sim-deploy"] == Mode.Ask &&
                    Policy.Actions.Where(op => op.Key != "sim-deploy").All(op => persisted.Modes[op.Key] == Mode.Deny),
                    "review grants only the selected permission");
                Click(f, "状态");
                Check(!overview.Visible && summary.Text == "每次确认 1 项", "successful review clears overview notice");
                Click(f, "操作权限");
                Check(!review.Visible && !expiry.Enabled && download.SelectedIndex == (int)Mode.Ask,
                    "saved review stays cleared across pages");
            });
        }

        // In-memory responses only. This handler has no transport or real credentials.
        private sealed class ReleaseFixtures : HttpMessageHandler
        {
            private const string Web = "https://github.com/Git-568996/OpennessDesk/releases/";
            private const string Tag = "v65000.1.0";
            private const string Files = Web + "download/" + Tag + "/";
            private readonly byte[] bytes = Encoding.ASCII.GetBytes("Offline release fixture");
            internal readonly string Hash;
            internal int Requests, Downloads;
            internal bool Stale, Denied, Closed, Corrupt;
            internal DateTimeOffset? RateLimitReset;

            internal ReleaseFixtures()
            {
                using (var sha = SHA256.Create())
                    Hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                ++Requests;
                string url = request.RequestUri.AbsoluteUri;
                var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };
                if (RateLimitReset.HasValue && request.RequestUri.Host == "api.github.com")
                {
                    response.StatusCode = HttpStatusCode.Forbidden;
                    response.Headers.Add("X-RateLimit-Remaining", "0");
                    response.Headers.Add("X-RateLimit-Reset", RateLimitReset.Value.ToUnixTimeSeconds()
                        .ToString(System.Globalization.CultureInfo.InvariantCulture));
                    response.Content = new StringContent("Rate limit exceeded");
                }
                else if (Denied)
                {
                    response.StatusCode = HttpStatusCode.Forbidden;
                    response.Content = new StringContent("Forbidden");
                }
                else if (url == "https://api.github.com/repos/Git-568996/OpennessDesk/releases/latest")
                {
                    string json = "{\"tag_name\":\"" + Tag + "\",\"draft\":false,\"prerelease\":false," +
                        "\"assets\":[{\"name\":\"OpennessDesk.exe\",\"state\":\"uploaded\",\"size\":" + bytes.Length +
                        ",\"digest\":\"sha256:" + Hash + "\",\"browser_download_url\":\"" + Files + "OpennessDesk.exe\"}]}";
                    response.Content = new StringContent(json, Encoding.UTF8, "application/json");
                }
                else if (url == Web + "latest")
                {
                    response.StatusCode = HttpStatusCode.Redirect;
                    response.Headers.Location = new Uri(Web + "tag/" + (Stale ? "v65000.1.1" : Tag));
                }
                else if (url == Files + "SHA256SUMS")
                    response.Content = new StringContent(Hash + "  OpennessDesk.exe\n" + new string('b', 64) + "  LICENSE\n", Encoding.ASCII);
                else if (url == Files + "OpennessDesk.exe")
                {
                    if (request.Method == HttpMethod.Get) ++Downloads;
                    response.Content = new ByteArrayContent(Corrupt ? new byte[bytes.Length] : bytes);
                    response.Content.Headers.ContentLength = bytes.Length;
                }
                else throw new InvalidOperationException("Unexpected mock update request");
                return Task.FromResult(response);
            }

            protected override void Dispose(bool disposing)
            {
                Closed = true;
                base.Dispose(disposing);
            }
        }

        private static void ExerciseUpdates()
        {
            var mock = new ReleaseFixtures();
            var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
            using (var form = new Form { ClientSize = new Size(740, 535), Font = Appearance.Body })
            {
                var tabs = new TabControl { Dock = DockStyle.Fill };
                form.Controls.Add(tabs);
                tabs.TabPages.Add("状态");
                Updates.Add(tabs, new Updates.Source(mock, () => now));
                Desktop.Mount(form);
                tabs.SelectedIndex = 1;
                Application.DoEvents();
                var status = Find<Label>(form, "更新状态");
                var info = Find<TextBox>(form, "更新详情");
                var check = Button(form, "检查更新");
                var download = Button(form, "下载并校验");
                var install = Button(form, "安装并重启");
                void RunAction(string text)
                {
                    Click(form, text);
                    Wait(() => check.Enabled, "mock updater " + text);
                }
                void SwitchPages()
                {
                    tabs.SelectedIndex = 0;
                    Application.DoEvents();
                    tabs.SelectedIndex = 1;
                    Application.DoEvents();
                }
                Check(mock.Requests == 0 && !install.Enabled && !download.Enabled && info.Text.Contains(Desktop.Home),
                    "no requests on opening update page");
                RunAction("检查更新");
                Check(mock.Requests == 1 && download.Enabled && !install.Enabled && status.Text.Contains("发现新版") &&
                    info.Text.ToLowerInvariant().Contains(mock.Hash), "update metadata shown");
                RunAction("检查更新");
                Check(mock.Requests == 1 && info.Text.Contains("缓存") && download.Enabled, "repeat check shows cached source");
                string cached = info.Text;
                SwitchPages();
                Check(mock.Requests == 1 && info.Text == cached && !install.Enabled, "switching pages preserves cached offer");
                Capture(form, "updates-cache");
                RunAction("下载并校验");
                Check(mock.Downloads == 1 && install.Enabled && !download.Enabled && status.Text.Contains("校验通过"),
                    "verified download enables explicit install only");
                SwitchPages();
                Check(mock.Downloads == 1 && install.Enabled && !download.Enabled, "navigation preserves verified download");
                RunAction("检查更新");
                Check(download.Enabled && !install.Enabled, "new check discards previous verification");
                mock.Stale = true;
                RunAction("下载并校验");
                Check(mock.Downloads == 1 && !install.Enabled && !download.Enabled && !info.Text.Contains("65000") &&
                    !status.Text.Contains("校验通过"), "changed release invalidates old offer and payload");
                mock.Stale = false;
                mock.Denied = true;
                int before = mock.Requests;
                RunAction("检查更新");
                Check(mock.Requests == before + 1 && status.Text.Contains("403") && !install.Enabled && !download.Enabled &&
                    !info.Text.Contains("缓存"), "permission denial does not reuse invalidated cache");
                mock.Denied = false;
                RunAction("检查更新");
                Check(download.Enabled && !install.Enabled && info.Text.Contains("65000"), "manual check recovers after failure");
                now = now.AddDays(1);
                var reset = now.AddMinutes(15).AddSeconds(31);
                mock.RateLimitReset = reset;
                RunAction("检查更新");
                string localTime = reset.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                string fallback = info.Text;
                Check(fallback.Contains("限流") && fallback.Contains("备用") && fallback.Contains(localTime) &&
                    download.Enabled && !install.Enabled, "rate limit shows local reset and verified fallback offer");
                int afterFallback = mock.Requests;
                SwitchPages();
                Check(info.Text == fallback && mock.Requests == afterFallback && download.Enabled && !install.Enabled,
                    "fallback details survive navigation without requests");
                Capture(form, "updates-limit");
                RunAction("检查更新");
                Check(mock.Requests == afterFallback && info.Text.Contains("缓存") && info.Text.Contains("备用") &&
                    info.Text.Contains("限流") && info.Text.Contains(localTime) && download.Enabled && !install.Enabled,
                    "fallback cache retains source and rate limit details");
                mock.Corrupt = true;
                RunAction("下载并校验");
                Check(!install.Enabled && !download.Enabled && status.Text.Contains("SHA-256") && !info.Text.Contains("65000"),
                    "bad fallback bytes disable installation and clear the offer");
                mock.Corrupt = false;
                mock.Denied = true;
                RunAction("检查更新");
                Check(!install.Enabled && !download.Enabled && status.Text.Contains("限流") && status.Text.Contains(localTime) &&
                    status.Text.Contains("备用") && status.Text.Contains("403"), "failed fallback retains recovery guidance");
                mock.Denied = false;
                RunAction("检查更新");
                RunAction("下载并校验");
                Check(install.Enabled && !download.Enabled && status.Text.Contains("校验通过") && info.Text.Contains("备用"),
                    "recovered fallback allows verified manual install");

                // Inspect the same prompt used by the install handler without opening a dialog or touching the installation.
                var target = Path.Combine(Desktop.Home, "OpennessDesk.exe");
                var prompt = Updates.InstallPrompt(new Updates.Release(new Version(65000, 1, 0), mock.Hash, 1), target);
                Check(prompt.Contains("v65000.1.0") && prompt.Contains("GitHub / Git-568996/OpennessDesk") &&
                    prompt.Contains(target) && prompt.Contains("SHA-256") && prompt.Contains(mock.Hash),
                    "installation confirmation identifies the verified release and target");
                int beforeResize = mock.Requests;
                form.ClientSize = new Size(510, 680);
                SwitchPages();
                var notices = new[] { "更新影响", "更新后核对", "更新后配置", "更新备份" }.Select(name => Find<Label>(form, name)).ToArray();
                string pageText = string.Join("\n", notices.Select(label => label.Text));
                foreach (var phrase in new[] { "暂停命令", "九项权限全部禁止", "核对 PLC 绑定", "“操作权限”按离线、仿真、实机分别选择并保存",
                    "硬件组态、代码修改和编译下载分别授权", "代码修改包含删除", "直接授权后执行时不再确认", "工程路径、源目录和 PLC 绑定", "本机明文 XML", "配置目录的读取权限",
                    "密码按当前用户和目标单独加密", "操作权限独立保护", "先运行 doctor 和 permissions", "单独核对博图允许列表",
                    "OpennessDesk-v*.bak", "原 Windows 用户自动迁移", "保留加密备份", "失败时请勿覆盖" })
                    Check(pageText.Contains(phrase) && prompt.Contains(phrase), "upgrade guidance on page and confirmation " + phrase);
                Check(notices.All(label => label.Visible && label.Right <= tabs.SelectedTab.ClientSize.Width &&
                    label.Height >= label.GetPreferredSize(new Size(label.Width, 0)).Height) &&
                    notices[0].Height > notices[0].Font.Height * 1.5, "narrow update page wraps guidance without clipping");
                Check(install.Enabled && !download.Enabled && mock.Requests == beforeResize,
                    "reading upgrade guidance preserves manual installation without new requests");
                tabs.SelectedTab.ScrollControlIntoView(notices.Last());
                Capture(form, "updates-upgrade");
            }
            Check(mock.Closed, "closing update page disposes source");
        }

        private static void ExerciseConfirmations()
        {
            var policy = new Policy { Project = a };
            policy.SetPlcs(new[] { new PlcInfo("Lab", Model) { PasswordBlob = "mock-private-value" } }, "Lab");
            string exe = Path.Combine(Desktop.Home, "mock.exe");
            using (var guide = Guide.Create(null, () => Guide.Text(() => policy, exe)))
            {
                Desktop.Mount(guide);
                var text = Find<TextBox>(guide, "AI 引导词");
                Check(guide.Text.Contains("仅供查看和复制") && !guide.TopMost && text.ReadOnly &&
                    text.Text.Contains(Guide.AskOrder) && text.Text.Contains(exe) && !text.Text.Contains(policy.PasswordBlob),
                    "read-only guide with mock policy and no credential");
                Check(Button(guide, "复制 AI 引导词").Enabled && Button(guide, "关闭") == guide.CancelButton &&
                    guide.AcceptButton == null && All(guide).OfType<Button>().Count() == 2, "no grant button on guide");
                guide.Size = guide.MinimumSize;
                Application.DoEvents();
                var note = Find<Label>(guide, "说明窗口提示");
                Check(note.Text.Contains("不能确认授权") && note.Visible &&
                    note.Right <= guide.ClientSize.Width && note.Height >= note.GetPreferredSize(new Size(note.Width, 0)).Height &&
                    text.Height > text.Font.Height, "guide at minimum size distinguishes the separate prompt");

                int visibleSignals = 0;
                void Signal(Form window, bool foreground) { visibleSignals++; }
                using (var prompt = Panel.ConfirmationWindow("每次确认  ·  读取工程 (status)", "Mock\nLab", false, false, "确认允许", Signal))
                {
                    Check(prompt.Owner == null && prompt.TopMost && prompt.ShowInTaskbar && prompt.Text.Contains("每次确认") &&
                        prompt.Text.Contains("status"), "independent taskbar prompt while guide is open");
                    Check(prompt.AcceptButton == prompt.CancelButton && prompt.ActiveControl == prompt.CancelButton &&
                        ((Button)prompt.CancelButton).DialogResult == DialogResult.Cancel, "Enter and Escape default to cancellation");
                    Desktop.Mount(prompt);
                    Check(!Button(prompt, "确认允许").Enabled && prompt.DialogResult == DialogResult.Cancel,
                        "hidden child cannot start the approval timer or wait for a person");
                    Check(All(prompt).OfType<TextBox>().Single().ReadOnly && !Shows(prompt, "现场操作"),
                        "read-only confirmation details, no field warning for status");
                }
                using (var prompt = Panel.ConfirmationWindow("每次确认", "Mock", true, true, "确认允许", Signal))
                {
                    Desktop.Mount(prompt);
                    Check(Shows(prompt, "仅下载到本机 Softbus") && prompt.DialogResult == DialogResult.Cancel,
                        "hidden trial download retains isolation warning and cannot approve");
                }
                using (var prompt = Panel.ConfirmationWindow("每次确认", "Mock", true, false, "确认允许", Signal, simulation: true))
                {
                    Desktop.Mount(prompt);
                    Check(Shows(prompt, "仅限仿真 PLC") && !Shows(prompt, "影响真实设备"),
                        "normal simulation command identifies a virtual target");
                }
                Check(visibleSignals == 0, "hidden prompts never claim to await confirmation");
            }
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
                ExerciseConfirmations();
                Run(new Policy(), Exercise);
                persisted.SourceRoot = Path.Combine(Desktop.Home, "Restored");
                persisted.Adapter = "Demo";
                persisted.IP = "192.0.2.10";
                persisted.Mac = "02:00:00:00:00:10";
                persisted.Modes["physical-deploy"] = Mode.Allow;
                persisted.Modes["physical-program"] = Mode.Ask;
                persisted.Until = DateTime.UtcNow.AddMinutes(-5).Ticks;
                Run(Policy.Decode(persisted.Encode()), Reopen);
                ExerciseWebCredentials();
                ExerciseRecovery();
                ExerciseUpgradeReview();
                ExerciseUpdates();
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
