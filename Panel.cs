using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Surface = System.Windows.Forms.Panel;

namespace OpennessDesk
{
    internal static partial class Panel
    {
        private static readonly Color Ink = Color.FromArgb(29, 48, 67);
        private static readonly Color Muted = Color.FromArgb(74, 94, 113);
        private static readonly Color Accent = Color.FromArgb(0, 99, 125);
        private static readonly Color Warning = Color.FromArgb(157, 58, 21);

        internal static bool Edit(Policy policy, Func<string> authorize, Func<string> trustStatus, Action<Policy> savePolicy,
            string suggestedProject = "", string suggestedRoot = "", Func<string, string, NetworkResult> query = null)
        {
            using (var form = Window("OpennessDesk  " + Program.Version + "  ·  访问权限", 930, 823))
            {
                var body = new Surface { Dock = DockStyle.Fill, AutoScroll = true, AutoScrollMinSize = new Size(755, 450) };
                form.Controls.Add(body);
                var choices = new Dictionary<string, ComboBox>();
                var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 7) };
                body.Controls.Add(tabs);
                var overview = Page(tabs, "状态");
                var settings = Page(tabs, "项目设置");
                var offline = Page(tabs, "离线工程");
                var devices = Page(tabs, "现场 PLC");
                var field = Page(tabs, "现场权限");
                LogView.Add(tabs);
                Updates.Add(tabs);
                tabs.SelectedTab = (TabPage)(string.IsNullOrWhiteSpace(policy.Project) ? settings.Parent : overview.Parent);

                TextBox Setting(string caption, string hint, Button browse = null)
                {
                    var input = new TextBox { AccessibleName = caption, Dock = DockStyle.Top };
                    Row(settings, Note(caption, Ink, true));
                    Row(settings, input, browse);
                    Row(settings, Note(hint, Muted));
                    return input;
                }
                var pickProject = Button("选择工程…", Accent);
                var pickRoot = Button("选择目录…");
                var project = Setting("TIA Portal V21 工程", "保存后在博图打开同一工程，切换到“状态”页请求授权。", pickProject);
                var plc = Setting("PLC 软件名称", "填写工程中的 PLC 软件名称，默认为 Main。");
                var root = Setting("源文件根目录（可选）", "仅在导入源文件时需要。请选择专用目录，避免授权读取无关文件。", pickRoot);
                var cpu = Setting("CPU TypeIdentifier（核对设备和下载必填）", "离线操作和搜索可留空。在“现场 PLC”中刷新网卡，可核对并填入工程 CPU 型号。");
                Row(settings, Note("更改工程、PLC、源目录或 CPU 后，保存时将重新确认权限适用的目标。", Warning));
                pickProject.Click += (s, e) => {
                    using (var dialog = new OpenFileDialog {
                        Title = "选择 TIA Portal V21 工程", Filter = "TIA Portal V21 工程 (*.ap21)|*.ap21",
                        CheckFileExists = true, RestoreDirectory = true, Multiselect = false
                    })
                        if (dialog.ShowDialog(form) == DialogResult.OK) project.Text = dialog.FileName;
                };
                pickRoot.Click += (s, e) => {
                    using (var dialog = new FolderBrowserDialog { Description = "选择允许导入源文件的根目录", ShowNewFolderButton = false })
                        if (dialog.ShowDialog(form) == DialogResult.OK) root.Text = dialog.SelectedPath;
                };
                var ip = new TextBox { Text = policy.IP, MaxLength = 255 };
                var mac = new TextBox { Text = policy.Mac, MaxLength = 255 };
                bool dirty = false;
                var searchMode = Options((int)policy.Modes["search"], "禁止", "每次确认", "直接授权");
                searchMode.AccessibleName = "搜索 PLC 权限";
                choices.Add("search", searchMode);
                var picker = new DevicePicker(form, devices, policy, searchMode, ip, mac, cpu, query,
                    () => dirty, () => project.Text == policy.Project && plc.Text == policy.PlcName && cpu.Text == policy.CpuType);
                var password = new TextBox { AccessibleName = "PLC 访问密码", UseSystemPasswordChar = true,
                    Dock = DockStyle.Top, MaxLength = 256, AllowDrop = false };
                var passwordNote = Note("", Ink, true);
                var forget = Button("清除密码");
                bool removing = false;
                Row(devices, passwordNote);
                Row(devices, password, forget);
                Row(devices, Note("保存在当前 Windows 用户下，仅在已授权下载的安全密码验证中使用。搜索无需密码。", Muted));
                void PasswordState()
                {
                    passwordNote.Text = "PLC 访问密码（可选）    " + (password.TextLength > 0 ? "待保存新密码" :
                        removing ? "保存后清除" : policy.PasswordBlob.Length > 0 ? "已加密保存，留空保持原值" : "未设置");
                    forget.Enabled = password.TextLength > 0 || (policy.PasswordBlob.Length > 0 && !removing);
                }
                void EmptyPassword()
                {
                    password.Clear();
                    password.ClearUndo();
                }
                var expiry = Options(0, "保留原值（" + Deadline(policy.Until) + "）", "30 分钟", "2 小时", "8 小时", "长期有效");
                var allowReads = Button("直接授权读取、导出、归档和副本试编");
                var denyAll = Button("全部禁止现场操作");
                denyAll.ForeColor = Warning;
                Row(offline, Note("直接授权后，此 Windows 用户下的其他程序也可调用，无需再次确认。", Muted), allowReads);
                Row(field, Note("搜索权限和目标地址在“现场 PLC”中设置。全部禁止也会关闭搜索。", Warning), denyAll);
                Row(field, Note("现场直接授权期限（含搜索）", Ink, true), expiry);
                Row(field, Note("下载还需授权核对设备和工程归档。启停仅用于下载流程。直接授权到期后，对应现场操作将被禁止。", Warning));

                foreach (var op in Policy.Actions.Where(o => o.Key != "search"))
                {
                    var choice = Options((int)policy.Modes[op.Key], "禁止", "每次确认", "直接授权");
                    choice.AccessibleName = op.Title;
                    choices.Add(op.Key, choice);
                    var description = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 1 };
                    description.Controls.Add(Note(op.Title, Ink, true));
                    description.Controls.Add(Note(op.Detail, Muted));
                    Row(op.Field ? field : offline, description, choice);
                }

                var live = Policy.Actions.Where(op => op.Field).ToArray();
                void RefreshTarget()
                {
                    expiry.Enabled = live.Any(op => choices[op.Key].SelectedIndex == (int)Mode.Allow);
                }
                foreach (var op in live) choices[op.Key].SelectedIndexChanged += (s, e) => RefreshTarget();
                RefreshTarget();
                if (!expiry.Enabled && policy.Until == 0) expiry.SelectedIndex = 1;
                denyAll.Click += (s, e) => {
                    foreach (var op in live) choices[op.Key].SelectedIndex = (int)Mode.Deny;
                };
                allowReads.Click += (s, e) => {
                    foreach (var key in new[] { "status", "export", "archive", "trial" })
                        choices[key].SelectedIndex = (int)Mode.Allow;
                };

                var save = Button("保存设置", Accent);
                var reset = Button("撤销修改");
                var feedback = Note("", Accent, true);
                var current = Note("", Muted);
                var labels = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
                labels.Controls.Add(feedback);
                var footer = Strip();
                footer.Dock = DockStyle.Bottom;
                footer.Padding = new Padding(0, 9, 0, 0);
                footer.Controls.Add(labels);
                footer.Controls.Add(reset);
                footer.Controls.Add(save);
                form.Controls.Add(footer);
                string saved = string.IsNullOrWhiteSpace(policy.Project) ? "请选择工程并保存设置" : "当前设置已保存";
                string priorExpiry = "";
                void Summary()
                {
                    var now = DateTime.UtcNow.Ticks;
                    int reads = Policy.Actions.Count(op => !op.Field && policy.Modes[op.Key] == Mode.Allow);
                    int direct = live.Count(op => policy.Effective(op, now) == Mode.Allow);
                    int ask = live.Count(op => policy.Effective(op, now) == Mode.Ask);
                    bool expired = live.Any(op => policy.Modes[op.Key] == Mode.Allow) && direct == 0;
                    string status = direct + ask == 0 ? "现场全部禁止" : $"现场逐次确认 {ask} 项";
                    if (direct > 0) status += $"   ·   直接授权 {direct} 项（{Deadline(policy.Until)}）";
                    if (expired) status += "   ·   现场直接授权已过期";
                    current.Text = string.IsNullOrWhiteSpace(policy.Project)
                        ? "尚未绑定工程   ·   现场全部禁止" : $"离线直接授权 {reads} 项   ·   {status}";
                    string deadline = Deadline(policy.Until);
                    if (priorExpiry != deadline && !expiry.DroppedDown)
                    {
                        priorExpiry = deadline;
                        expiry.Items[0] = "保留原值（" + deadline + "）";
                    }
                }
                void Changed(object sender, EventArgs args)
                {
                    PasswordState();
                    dirty = removing || password.TextLength != 0 || project.Text != policy.Project || root.Text != policy.SourceRoot ||
                        plc.Text != policy.PlcName || cpu.Text != policy.CpuType ||
                        ip.Text != policy.IP || mac.Text != policy.Mac || picker.Adapter != policy.Adapter ||
                        picker.Number != policy.Number || (expiry.Enabled && expiry.SelectedIndex != 0) ||
                        Policy.Actions.Any(op => choices[op.Key].SelectedIndex != (int)policy.Modes[op.Key]);
                    reset.Enabled = dirty;
                    feedback.ForeColor = dirty ? Warning : Accent;
                    feedback.Text = dirty ? "修改尚未保存，仍按已保存权限执行" : saved;
                }
                void Reload()
                {
                    removing = false;
                    EmptyPassword();
                    project.Text = policy.Project;
                    root.Text = policy.SourceRoot;
                    plc.Text = policy.PlcName;
                    cpu.Text = policy.CpuType;
                    ip.Text = policy.IP;
                    mac.Text = policy.Mac;
                    picker.Reload();
                    foreach (var op in Policy.Actions) choices[op.Key].SelectedIndex = (int)policy.Modes[op.Key];
                    Summary();
                    expiry.SelectedIndex = expiry.Enabled ? 0 : 1;
                    Changed(null, EventArgs.Empty);
                }
                foreach (var choice in choices.Values) choice.SelectedIndexChanged += Changed;
                password.TextChanged += (s,e) => { if (password.TextLength > 0) removing = false; Changed(s,e); };
                forget.Click += (s,e) => { removing = policy.PasswordBlob.Length > 0; EmptyPassword(); Changed(s,e); };
                expiry.SelectedIndexChanged += Changed;
                foreach (var input in new[] { project, root, plc, cpu, ip, mac }) input.TextChanged += Changed;
                picker.SelectedChanged += Changed;
                foreach (var input in new[] { project, plc }) input.TextChanged += (s, e) => picker.InvalidateProject();
                reset.Click += (s, e) => Reload();
                Reload();
                if (policy.Project.Length == 0 && suggestedProject.Length != 0)
                {
                    project.Text = suggestedProject;
                    root.Text = suggestedRoot;
                }
                save.Click += (s, e) => {
                    try
                    {
                        var draft = new Policy {
                            Project = project.Text.Trim(), SourceRoot = root.Text.Trim(),
                            PlcName = plc.Text.Trim(), CpuType = cpu.Text.Trim(),
                            IP = ip.Text.Trim(), Mac = mac.Text.Trim(), Adapter = picker.Adapter, Number = picker.Number,
                            Until = policy.Until
                        };
                        foreach (var op in Policy.Actions)
                            draft.Modes[op.Key] = (Mode)choices[op.Key].SelectedIndex;
                        var direct = live.Where(op => draft.Modes[op.Key] == Mode.Allow).ToArray();
                        if (direct.Length > 0 && expiry.SelectedIndex > 0)
                        {
                            int minutes = new[] { 0, 30, 120, 480, 0 }[expiry.SelectedIndex];
                            draft.Until = minutes == 0 ? 0 : DateTime.UtcNow.AddMinutes(minutes).Ticks;
                        }
                        draft.Validate();
                        bool sameTarget = PlcPassword.SameTarget(policy, draft);
                        if (password.TextLength > 0) draft.PasswordBlob = PlcPassword.Seal(draft, password.Text);
                        else if (!removing && sameTarget) draft.PasswordBlob = policy.PasswordBlob;
                        bool passwordChange = draft.PasswordBlob != policy.PasswordBlob;
                        if (policy.Project != draft.Project) draft.RequireProject();
                        if (policy.SourceRoot != draft.SourceRoot && draft.SourceRoot.Length > 0) draft.Sources();
                        if (policy.Project != draft.Project || policy.PlcName != draft.PlcName ||
                            policy.SourceRoot != draft.SourceRoot || policy.CpuType != draft.CpuType ||
                            policy.Target != draft.Target || passwordChange)
                        {
                            var allowed = Policy.Actions.Where(op => draft.Modes[op.Key] == Mode.Allow).Select(op => op.Title).ToArray();
                            var before = string.IsNullOrWhiteSpace(policy.Project) ? "" : "原目标\r\n" + Binding(policy) + "\r\n\r\n";
                            var details = before + "新目标\r\n" + Binding(draft) +
                                (passwordChange ? (draft.PasswordBlob.Length > 0
                                    ? "\r\n将加密保存本目标的 PLC 访问密码，允许已获授权的下载使用。"
                                    : "\r\n将清除原 PLC 访问密码。更换目标后不能沿用。") : "") +
                                "\r\n\r\n保存后，当前所选权限将绑定到新目标。\r\n直接授权的操作    " +
                                (allowed.Length == 0 ? "无" : string.Join("、", allowed)) +
                                "\r\n\r\n如不希望新目标沿用这些权限，请取消并先调整离线或现场权限。";
                            if (!Confirm("确认项目与权限范围", details, false, form)) return;
                        }
                        if (direct.Length > 0)
                        {
                            var details = "在授权有效期内，以下操作无需逐次确认。\r\n" +
                                "此 Windows 用户下的其他程序也能通过该工具调用这些操作。\r\n\r\n" +
                                Binding(draft) + "\r\n" +
                                $"PLC IP    {draft.IP}\r\nPLC MAC    {draft.Mac}\r\nPN/IE 网卡    {draft.Adapter}（序号 {draft.Number}）\r\n" +
                                $"有效期    {Deadline(draft.Until)}\r\n\r\n" +
                                string.Join("\r\n", direct.Select(op => "• " + op.Title + "    " + op.Detail)) +
                                "\r\n\r\n我已知悉这些操作会影响真实设备，并已核实目标、设备状态和现场安全条件。";
                            if (!Confirm("确认现场直接授权", details, true, form)) return;
                        }
                        savePolicy(draft);
                        policy.Revision = draft.Revision;
                        policy.PasswordBlob = draft.PasswordBlob;
                        policy.Project = draft.Project;
                        policy.SourceRoot = draft.SourceRoot;
                        policy.PlcName = draft.PlcName;
                        policy.CpuType = draft.CpuType;
                        policy.IP = draft.IP;
                        policy.Mac = draft.Mac;
                        policy.Adapter = draft.Adapter;
                        policy.Number = draft.Number;
                        policy.Until = draft.Until;
                        foreach (var op in Policy.Actions) policy.Modes[op.Key] = draft.Modes[op.Key];
                        saved = "权限已保存   ·   " + DateTime.Now.ToString("HH:mm:ss");
                        Reload();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(form, ex.Message, "无法保存设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                };
                RunTray(form, body, authorize, trustStatus, () => dirty, Summary, policy, tabs, overview, current);
                return true;
            }
        }

        private static string Binding(Policy p) =>
            $"工程    {p.Project}\r\nPLC    {p.PlcName}\r\n" +
            "源目录    " + (string.IsNullOrEmpty(p.SourceRoot) ? "未设置" : p.SourceRoot) + "\r\n" +
            "CPU    " + (string.IsNullOrEmpty(p.CpuType) ? "未设置" : p.CpuType) +
            "\r\n网卡    " + (string.IsNullOrEmpty(p.Adapter) ? "未选择" : $"{p.Adapter}    #{p.Number}") +
            "\r\n目标    " + (string.IsNullOrEmpty(p.IP) ? "未选择" : p.IP + "    " + p.Mac);

        private static TableLayoutPanel Strip()
        {
            var strip = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            return strip;
        }

        private static void RunTray(Form form, Surface body, Func<string> authorize, Func<string> trustStatus,
                                    Func<bool> unsaved, Action summary, Policy policy, TabControl tabs,
                                    TableLayoutPanel overview, Label current)
        {
            using (var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
            using (var menu = new ContextMenuStrip())
            using (var tray = new NotifyIcon { Icon = icon ?? SystemIcons.Application, ContextMenuStrip = menu, Text = "OpennessDesk · 权限面板" })
            using (var restore = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\OpennessDesk.Restore"))
            using (var timer = new System.Windows.Forms.Timer { Interval = 500 })
            {
                form.Icon = tray.Icon;
                form.ShowIcon = true;
                form.MinimizeBox = true;
                var header = Strip();
                header.Padding = new Padding(11, 9, 11, 7);
                header.BackColor = Color.FromArgb(237, 246, 248);
                var identity = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 1 };
                var trust = Note("", Accent);
                var title = Note("", Ink, true);
                identity.Controls.Add(title);
                identity.Controls.Add(trust);
                var connect = Button("连接博图并请求授权", Accent);
                var guide = Button("AI 使用说明");
                header.Controls.Add(identity);
                header.Controls.Add(guide);
                header.Controls.Add(connect);
                void Across(Control item)
                {
                    header.Controls.Add(item);
                    header.SetColumnSpan(item, 3);
                }
                var instruction = Note("", Ink);
                Across(instruction);
                Across(Note("长期允许请选择“全部选是”并确认 Windows UAC。“是”仅允许一次。拒绝或超时后可再次请求。", Muted));
                var result = new TextBox {
                    ReadOnly = true, Multiline = true, WordWrap = true, Dock = DockStyle.Top, Height = 42, TabStop = false,
                    BackColor = header.BackColor, ForeColor = Muted, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
                    Text = "仅在点击时连接博图，完成后断开。关闭窗口将收至托盘，右键托盘图标可退出。"
                };
                Across(result);
                Row(overview, header);
                Row(overview, Note("已保存的工程与目标", Ink, true));
                var bindingText = new TextBox { Dock = DockStyle.Top, ReadOnly = true, Multiline = true,
                    Height = 126, BorderStyle = BorderStyle.None, BackColor = Color.White, ForeColor = Muted,
                    ScrollBars = ScrollBars.Vertical, AccessibleName = "已保存的工程与目标" };
                Row(overview, bindingText);
                Row(overview, Note("生效权限", Ink, true));
                Row(overview, current);
                Row(overview, Note("“现场 PLC”可选择网卡并搜索设备。“操作日志”记录每次请求及执行结果。", Muted));
                Row(overview, Note("关闭或最小化窗口可收至托盘，单击图标恢复。退出面板后已保存的权限仍生效。", Muted));

                bool exiting = false, hinted = false, waitingForSave = false;
                string displayed = null;
                void RefreshProject()
                {
                    string binding = Binding(policy);
                    if (binding == displayed && (!waitingForSave || unsaved() || string.IsNullOrWhiteSpace(policy.Project))) return;
                    waitingForSave = false;
                    bindingText.Text = binding;
                    bool configured = !string.IsNullOrWhiteSpace(policy.Project);
                    title.Text = configured ? $"博图连接    ·    {Path.GetFileName(policy.Project)}    /    {policy.PlcName}" : "博图连接    ·    未选择工程";
                    instruction.Text = configured
                        ? "请在博图中打开上方工程，点击请求授权，核对程序为 OpennessDesk.exe。"
                        : "请先在“项目设置”中选择 .ap21 工程，填写 PLC 软件名称并保存，然后在博图中打开该工程。";
                    if (displayed != null)
                    {
                        result.ForeColor = Muted;
                        result.Text = "请核实已打开的工程与上方目标一致，再请求授权。";
                    }
                    displayed = binding;
                }
                RefreshProject();
                var previous = FormWindowState.Normal;
                bool restoring = false, hidePending = false;
                void RefreshTrust()
                {
                    try { trust.Text = trustStatus(); }
                    catch (Exception ex) { trust.Text = "无法核实本机授权"; result.Text = ex.Message; }
                }
                void Show()
                {
                    if (exiting || form.IsDisposed || restoring) return;
                    if (!form.Enabled) { Form.ActiveForm?.Activate(); return; }
                    hidePending = false;
                    restoring = true;
                    try
                    {
                        // WinForms can leave the native window iconic if WindowState is
                        // assigned while hidden. Show first, then restore the visible HWND.
                        if (!form.Visible) form.Show();
                        if (form.WindowState != previous) form.WindowState = previous;
                        form.BringToFront();
                        form.Activate();
                    }
                    finally { restoring = false; }
                    RefreshProject();
                    RefreshTrust();
                    summary();
                    form.BeginInvoke((Action)(() => {
                        if (exiting || !form.Visible || form.WindowState == FormWindowState.Minimized) return;
                        form.PerformLayout();
                        body.PerformLayout();
                        tabs.PerformLayout();
                        tabs.SelectedTab?.PerformLayout();
                        form.Refresh();
                    }));
                }
                void QueueHide()
                {
                    if (restoring || hidePending || exiting) return;
                    hidePending = true;
                    // Finish WM_SIZE / WM_CLOSE before changing visibility.
                    form.BeginInvoke((Action)(() => {
                        if (!hidePending || exiting) return;
                        hidePending = false;
                        form.Hide();
                        if (hinted) return;
                        hinted = true;
                        tray.ShowBalloonTip(4000, tray.Text, "已收至托盘。单击恢复，右键退出。未保存的修改不会生效。", ToolTipIcon.Info);
                    }));
                }
                void Exit()
                {
                    if (!form.Enabled) return;
                    if (unsaved())
                    {
                        Show();
                        if (MessageBox.Show(form, "尚有修改未保存，确定放弃修改并退出？", tray.Text,
                            MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                    }
                    exiting = true;
                    form.Close();
                }

                menu.Items.Add("打开权限面板", null, (s, e) => Show());
                var request = menu.Items.Add(connect.Text, null, (s, e) => { Show(); if (form.Enabled) { tabs.SelectedIndex = 0; connect.PerformClick(); } });
                menu.Items.Add(guide.Text, null, (s, e) => { Show(); if (form.Enabled) Guide.Show(form); });
                Updates.Bind(unsaved, Exit);
                var historyPage = tabs.TabPages.Cast<TabPage>().Single(tab => tab.Text == "操作日志");
                menu.Items.Add("操作日志", null, (s, e) => { Show(); if (form.Enabled) tabs.SelectedTab = historyPage; });
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("退出", null, (s, e) => Exit());
                guide.Click += (s, e) => Guide.Show(form);
                connect.Click += (s, e) => {
                    if (!connect.Enabled) return;
                    RefreshProject();
                    if (unsaved() || string.IsNullOrWhiteSpace(policy.Project))
                    {
                        waitingForSave = true;
                        result.ForeColor = Warning;
                        result.Text = string.IsNullOrWhiteSpace(policy.Project)
                            ? "请先选择工程并保存项目设置，再请求授权。"
                            : "修改尚未生效。请先保存设置或撤销修改，再请求授权。";
                        return;
                    }
                    string requested = displayed;
                    connect.Enabled = request.Enabled = false;
                    result.ForeColor = Accent;
                    result.Text = "正在请求授权，请查看博图窗口并核对程序名称…";
                    void Done(string message, bool failed)
                    {
                        connect.Enabled = request.Enabled = true;
                        RefreshProject();
                        RefreshTrust();
                        if (displayed != requested) return;
                        result.ForeColor = failed ? Warning : Accent;
                        result.Text = message;
                        result.SelectionStart = 0;
                        result.ScrollToCaret();
                    }
                    try
                    {
                        var thread = new Thread(() => {
                            string message;
                            bool failed = false;
                            try { message = authorize(); }
                            catch (Exception ex) { failed = true; message = ex.Message; }
                            try { form.BeginInvoke((Action)(() => Done(message, failed))); }
                            catch (InvalidOperationException) { /* The panel has already exited. */ }
                        }) { IsBackground = true };
                        thread.SetApartmentState(ApartmentState.STA);
                        thread.Start();
                    }
                    catch (Exception ex) { Done(ex.Message, true); }
                };
                tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Show(); };
                tray.BalloonTipClicked += (s, e) => Show();
                form.Resize += (s, e) => {
                    if (restoring || exiting) return;
                    if (form.WindowState == FormWindowState.Minimized) QueueHide();
                    else if (form.Visible) previous = form.WindowState;
                };
                form.FormClosing += (s, e) => {
                    if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; QueueHide(); }
                };
                timer.Tick += (s, e) => {
                    if (restore.WaitOne(0)) Show();
                    else if (form.Visible) { RefreshProject(); summary(); }
                };
                form.Shown += (s, e) => {
                    tray.Visible = true;
                    RefreshTrust();
                    timer.Start();
                };
                Application.Run(form);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FlashInfo
        {
            public uint Size;
            public IntPtr Handle;
            public uint Flags, Count, Timeout;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool FlashWindowEx(ref FlashInfo info);

        internal static bool Confirm(string title, string details, bool field, Form owner = null)
        {
            if (!Environment.UserInteractive) return false;
            using (var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
            using (var form = Window("OpennessDesk  ·  " + title, 730, 510))
            using (var guard = new System.Windows.Forms.Timer { Interval = 500 })
            {
                // A CLI request has no owner in the tray process. Keep only the prompt
                // above normal windows, even when Windows declines keyboard activation.
                form.ShowInTaskbar = true;
                form.ShowIcon = true;
                form.Icon = icon ?? SystemIcons.Application;
                form.MaximizeBox = false;
                form.TopMost = true;
                var text = new TextBox {
                    Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                    WordWrap = true, BackColor = Color.White, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle,
                    Text = (details ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n")
                };
                form.Controls.Add(text);
                var accept = Button("确认允许", field ? Warning : Accent);
                accept.DialogResult = DialogResult.OK;
                accept.Enabled = false;
                AddFrame(form, accept, field);
                var cancel = (Button)form.CancelButton;
                form.AcceptButton = cancel;
                form.ActiveControl = cancel;
                guard.Tick += (s, e) => { guard.Stop(); accept.Enabled = true; };
                form.Shown += (s, e) => {
                    form.BringToFront();
                    form.Activate();
                    cancel.Focus();
                    guard.Start();
                    if (GetForegroundWindow() != form.Handle)
                    {
                        const uint flashTray = 2;
                        var flash = new FlashInfo { Size = (uint)Marshal.SizeOf(typeof(FlashInfo)),
                            Handle = form.Handle, Flags = flashTray, Count = 5 };
                        FlashWindowEx(ref flash);
                    }
                };
                var answer = owner == null ? form.ShowDialog() : form.ShowDialog(owner);
                return answer == DialogResult.OK;
            }
        }

        private static string Deadline(long ticks) => ticks == 0 ? "长期有效" :
            new DateTime(ticks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") +
            (ticks <= DateTime.UtcNow.Ticks ? "，已过期" : "，本地时间");

        private static Form Window(string title, int width, int height)
        {
            var form = new Form {
                Text = title, Font = new Font("Microsoft YaHei UI", 9.5f), ForeColor = Ink, BackColor = Color.White,
                AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
                ClientSize = new Size(width, height), Padding = new Padding(16, 8, 16, 10),
                StartPosition = FormStartPosition.CenterScreen, MinimizeBox = false, ShowIcon = false
            };
            form.Load += (s, e) => {
                var screen = Screen.FromControl(form).WorkingArea;
                form.Size = new Size(Math.Min(screen.Width - 24, form.Width), Math.Min(screen.Height - 24, form.Height));
                form.MinimumSize = new Size(Math.Min(form.Width, 600), Math.Min(form.Height, 380));
                form.Location = new Point(screen.Left + (screen.Width - form.Width) / 2, screen.Top + (screen.Height - form.Height) / 2);
            };
            return form;
        }

        private static void AddFrame(Form form, Button primary, bool field)
        {
            var title = Note("OpennessDesk" + (field ? "    |    现场操作可能影响真实设备" : ""), field ? Warning : Accent, true);
            title.Dock = DockStyle.Top;
            title.Padding = new Padding(0, 8, 0, 14);
            var buttons = new FlowLayoutPanel {
                AutoSize = true, Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0)
            };
            var cancel = Button("取消");
            cancel.DialogResult = DialogResult.Cancel;
            buttons.Controls.Add(primary);
            buttons.Controls.Add(cancel);
            form.Controls.Add(title);
            form.Controls.Add(buttons);
            form.CancelButton = cancel;
        }

        private static TableLayoutPanel Page(TabControl tabs, string caption)
        {
            var page = new TabPage(caption) { AutoScroll = true, BackColor = Color.White };
            var grid = new TableLayoutPanel {
                Dock = DockStyle.Top, AutoSize = true, MinimumSize = new Size(685, 0), ColumnCount = 2,
                Padding = new Padding(10, 8, 12, 8)
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            page.Controls.Add(grid);
            tabs.TabPages.Add(page);
            return grid;
        }

        private static void Row(TableLayoutPanel grid, Control left, Control right = null)
        {
            int row = grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.Margin = new Padding(3, 3, 10, 3);
            grid.Controls.Add(left, 0, row);
            if (right == null) grid.SetColumnSpan(left, 2);
            else
            {
                right.Anchor = AnchorStyles.Right;
                grid.Controls.Add(right, 1, row);
            }
        }

        private static Label Note(string text, Color color, bool bold = false)
        {
            var label = new Label { AutoSize = true, Text = text, UseMnemonic = false, ForeColor = color, Margin = new Padding(0, 2, 0, 2) };
            if (bold) label.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            return label;
        }

        private static Button Button(string text, Color? fill = null) => new Button {
            Text = text, AutoSize = true, MinimumSize = new Size(96, 35), Padding = new Padding(8, 2, 8, 2),
            BackColor = fill ?? Color.White, ForeColor = fill.HasValue ? Color.White : Ink,
            FlatStyle = FlatStyle.Flat, FlatAppearance = { BorderColor = fill ?? Color.FromArgb(190, 205, 215) }
        };

        private static ComboBox Options(int selected, params string[] labels)
        {
            var choice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
            choice.Items.AddRange(labels);
            choice.SelectedIndex = selected;
            return choice;
        }
    }
}
