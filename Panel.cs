using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Surface = System.Windows.Forms.Panel;
using static OpennessDesk.Appearance;

namespace OpennessDesk
{
    internal static partial class Panel
    {
        internal static bool Edit(Policy policy, Func<string> authorize, Func<string> trustStatus, Action<Policy> savePolicy,
            string suggestedProject = "", string suggestedRoot = "", Func<Request, string, NetworkResult> query = null,
            Func<string, PlcInfo[]> listPlcs = null, Func<SimEndpoint[]> listInstances = null)
        {
            using (var form = Window("OpennessDesk  " + Program.Version + "  ·  访问权限", 1060, 800))
            {
                form.Padding = Padding.Empty;
                var body = new Surface { Dock = DockStyle.Fill };
                form.Controls.Add(body);
                var choices = new Dictionary<string, ComboBox>();
                var tabs = new Pages();
                var heading = new Label { Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleLeft, Font = Heading };
                body.Controls.Add(tabs);
                body.Controls.Add(heading);
                var overview = Page(tabs, "状态");
                var settings = Page(tabs, "项目设置");
                var offline = Page(tabs, "离线工程");
                var devices = Page(tabs, "现场 PLC");
                var field = Page(tabs, "现场权限");
                LogView.Add(tabs);
                Updates.Add(tabs);
                tabs.SelectedTab = (TabPage)(string.IsNullOrWhiteSpace(policy.Project) ? settings.Parent : overview.Parent);
                form.Controls.Add(Sidebar(form, tabs, heading));

                var project = new ProjectPicker(form, settings, policy, listPlcs);
                var pickRoot = Button("选择目录…");
                var sourceGroup = Group(settings);
                var root = new TextBox { AccessibleName = "源文件根目录（可选）", ForeColor = Ink };
                Row(sourceGroup, Note(root.AccessibleName, Ink, true));
                Row(sourceGroup, Inset(root), pickRoot);
                Row(sourceGroup, Note("仅在导入源文件时需要。请选择专用目录，避免授权读取无关文件。", Muted));
                const string scope = "列表中所有 PLC 共用权限和有效期。每台 PLC 单独指定真实设备或仿真实例及访问密码。";
                var scopeNotice = Notice(scope);
                Row(settings, scopeNotice);
                pickRoot.Click += (s, e) => {
                    using (var dialog = new FolderBrowserDialog { Description = "选择允许导入源文件的根目录", ShowNewFolderButton = false })
                        if (dialog.ShowDialog(form) == DialogResult.OK) root.Text = dialog.SelectedPath;
                };
                bool dirty = false;
                var picker = new DevicePicker(form, devices, policy, project, query, listInstances);
                var expiry = Options(0, "保留原值（" + Deadline(policy.Until) + "）", "30 分钟", "2 小时", "8 小时", "长期有效");
                expiry.Width = expiry.DropDownWidth = 320;
                var allowReads = Button("直接授权读取、导出、归档和副本试编");
                var denyAll = Button("禁止下载和启停");
                denyAll.ForeColor = Warning;
                Row(Group(offline), Note("所有 PLC 共用权限。直接授权后，当前用户下的其他程序也可调用。", Muted), allowReads);
                var limits = Group(field);
                Row(limits, Note("以下权限适用于工程中的所有已保存 PLC。", Ink, true), denyAll);
                Rule(limits);
                Row(limits, Note("现场直接授权期限", Ink, true), expiry);
                limits.SizeChanged += (s, e) => expiry.Width = Math.Min(expiry.DropDownWidth, limits.Width / 2);
                Row(limits, Note("下载需工程归档权限。下载前自动核对网络设备或 Softbus 实例，核对失败即中止。启停仅限下载流程。", Warning));
                Row(limits, Note("直接授权到期后，对应操作将被禁止。刷新网卡、搜索和核对设备不受影响。", Muted));

                var offlineActions = Group(offline);
                var fieldActions = Group(field);
                fieldActions.Margin = Padding.Empty;
                foreach (var op in Policy.Actions)
                {
                    var choice = Options((int)policy.Modes[op.Key], "禁止", "每次确认", "直接授权");
                    choice.AccessibleName = op.Title;
                    choices.Add(op.Key, choice);
                    var description = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 1 };
                    description.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                    description.Controls.Add(Note(op.Title, Ink, true));
                    description.Controls.Add(Note(op.Detail, Muted));
                    var group = op.Field ? fieldActions : offlineActions;
                    if (group.RowCount > 0) Rule(group);
                    Row(group, description, choice);
                }

                var live = Policy.Actions.Where(op => op.Field).ToArray();
                void RefreshTarget()
                {
                    expiry.Enabled = live.Any(op => choices[op.Key].SelectedIndex == (int)Mode.Allow);
                }
                foreach (var op in live) choices[op.Key].SelectedIndexChanged += (s, e) => RefreshTarget();
                RefreshTarget();
                if (!expiry.Enabled && policy.Until == 0) expiry.SelectedIndex = 1;
                void DenyField()
                {
                    foreach (var op in live) choices[op.Key].SelectedIndex = (int)Mode.Deny;
                }
                denyAll.Click += (s, e) => DenyField();
                allowReads.Click += (s, e) => {
                    foreach (var key in new[] { "status", "export", "archive", "trial" })
                        choices[key].SelectedIndex = (int)Mode.Allow;
                };

                var save = Button("保存设置", Accent);
                var reset = Button("撤销修改");
                var feedback = Note("", Accent, true);
                var offlineSummary = Note("", Ink);
                var fieldSummary = Note("", Ink);
                var footer = Strip();
                footer.Dock = DockStyle.Bottom;
                footer.Padding = new Padding(0, 13, 0, 13);
                footer.Paint += (s, e) => { using (var pen = new Pen(Line)) e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0); };
                feedback.Anchor = AnchorStyles.Left;
                footer.Controls.Add(feedback);
                reset.Margin = new Padding(0, 0, 10, 0);
                save.Margin = Padding.Empty;
                save.MinimumSize = reset.MinimumSize = new Size(108, 36);
                footer.Controls.Add(reset);
                footer.Controls.Add(save);
                body.Controls.Add(footer);
                string saved = string.IsNullOrWhiteSpace(policy.Project) ? "请选择工程并保存设置" : "当前设置已保存";
                string priorExpiry = "";
                void Summary()
                {
                    var now = DateTime.UtcNow.Ticks;
                    int reads = Policy.Actions.Count(op => !op.Field && policy.Modes[op.Key] == Mode.Allow);
                    int direct = live.Count(op => policy.Effective(op, now) == Mode.Allow);
                    int ask = live.Count(op => policy.Effective(op, now) == Mode.Ask);
                    bool expired = live.Any(op => policy.Modes[op.Key] == Mode.Allow) && direct == 0;
                    string status = direct + ask == 0 ? "全部禁止" : $"每次确认 {ask} 项";
                    if (direct > 0) status += $"   ·   直接授权 {direct} 项（{Deadline(policy.Until)}）";
                    if (expired) status += "   ·   现场直接授权已过期";
                    bool configured = !string.IsNullOrWhiteSpace(policy.Project);
                    offlineSummary.Text = configured ? $"直接授权 {reads} 项" : "尚未绑定工程";
                    fieldSummary.Text = configured ? status : "全部禁止";
                    string deadline = Deadline(policy.Until);
                    if (priorExpiry != deadline && !expiry.DroppedDown)
                    {
                        priorExpiry = deadline;
                        expiry.Items[0] = "保留原值（" + deadline + "）";
                    }
                }
                string currentPath = "";
                void Changed(object sender, EventArgs args)
                {
                    save.Enabled = project.Selected != null;
                    dirty = project.Project != policy.Project || root.Text != policy.SourceRoot ||
                        (policy.Project.Length > 0 && (project.Selected?.Name != policy.PlcName || !SamePlcs(project.Items, policy.Plcs))) ||
                        (expiry.Enabled && expiry.SelectedIndex != 0) ||
                        Policy.Actions.Any(op => choices[op.Key].SelectedIndex != (int)policy.Modes[op.Key]);
                    reset.Enabled = dirty;
                    feedback.ForeColor = dirty ? Warning : Accent;
                    feedback.Text = dirty ? "修改尚未保存，仍使用已保存的设置" : saved;
                }
                void Reload(string suggestion = "")
                {
                    project.Reload(suggestion);
                    root.Text = policy.SourceRoot;
                    foreach (var op in Policy.Actions) choices[op.Key].SelectedIndex = (int)policy.Modes[op.Key];
                    Summary();
                    expiry.SelectedIndex = expiry.Enabled ? 0 : 1;
                    Changed(null, EventArgs.Empty);
                }
                foreach (var choice in choices.Values) choice.SelectedIndexChanged += Changed;
                expiry.SelectedIndexChanged += Changed;
                root.TextChanged += Changed;
                picker.Changed += Changed;
                project.Changed += (s, e) => {
                    bool newPath = !string.Equals(project.Project, currentPath, StringComparison.OrdinalIgnoreCase);
                    if (newPath)
                    {
                        bool other = !string.Equals(project.Project, policy.Project, StringComparison.OrdinalIgnoreCase);
                        if (other) DenyField();
                        scopeNotice.Text = other && policy.Project.Length > 0 ? scope +
                            "\r\n切换工程后现场权限已重置为禁止。保存后可重新配置目标和现场权限。" : scope;
                    }
                    currentPath = project.Project;
                    Changed(s, e);
                };
                reset.Click += (s, e) => Reload();
                Reload(suggestedProject);
                if (policy.Project.Length == 0 && suggestedProject.Length != 0)
                    root.Text = suggestedRoot;
                save.Click += (s, e) => {
                    try
                    {
                        var draft = new Policy {
                            Project = project.Project, SourceRoot = root.Text.Trim(),
                            Until = policy.Until
                        };
                        draft.SetPlcs(project.Items.Select(x => x.Copy()).ToArray(), project.Selected?.Name);
                        foreach (var op in Policy.Actions)
                            draft.Modes[op.Key] = (Mode)choices[op.Key].SelectedIndex;
                        var direct = live.Where(op => draft.Modes[op.Key] == Mode.Allow).ToArray();
                        if (direct.Length > 0 && expiry.SelectedIndex > 0)
                        {
                            int minutes = new[] { 0, 30, 120, 480, 0 }[expiry.SelectedIndex];
                            draft.Until = minutes == 0 ? 0 : DateTime.UtcNow.AddMinutes(minutes).Ticks;
                        }
                        draft.Validate();
                        if (policy.Project != draft.Project) draft.RequireProject();
                        if (policy.SourceRoot != draft.SourceRoot && draft.SourceRoot.Length > 0) draft.Sources();
                        if (policy.Project != draft.Project || policy.PlcName != draft.PlcName ||
                            policy.SourceRoot != draft.SourceRoot || !SamePlcs(policy.Plcs, draft.Plcs))
                        {
                            var allowed = Policy.Actions.Where(op => draft.Modes[op.Key] == Mode.Allow).Select(op => op.Title).ToArray();
                            var before = string.IsNullOrWhiteSpace(policy.Project) ? "" : "\r\n\r\n原设置\r\n" + Binding(policy);
                            var details = "保存后，以下所有 PLC 共用一套权限和有效期。\r\n" + Binding(draft) +
                                "\r\n绑定方式或目标改变时将清除对应的旧密码。\r\n\r\n直接授权的操作    " +
                                (allowed.Length == 0 ? "无" : string.Join("、", allowed)) +
                                "\r\n\r\n如需调整授权，请取消并检查离线或现场权限。" + before;
                            if (!Confirm("确认项目与权限范围", details, false, form)) return;
                        }
                        if (direct.Length > 0)
                        {
                            var details = "在授权有效期内，所有列出的 PLC 共用以下直接授权。\r\n" +
                                "此 Windows 用户下的其他程序也能通过该工具调用这些操作。\r\n\r\n" +
                                Binding(draft) + "\r\n" +
                                "只有完整绑定网络目标或 Softbus 实例的 PLC 才能核对或下载。\r\n" +
                                $"有效期    {Deadline(draft.Until)}\r\n\r\n" +
                                string.Join("\r\n", direct.Select(op => "• " + op.Title + "    " + op.Detail)) +
                                "\r\n\r\n我已核实绑定方式和目标。授权也适用于列表中的真实设备，已确认设备状态和现场安全条件。";
                            if (!Confirm("确认现场直接授权", details, true, form)) return;
                        }
                        savePolicy(draft);
                        policy.Revision = draft.Revision;
                        policy.Project = draft.Project;
                        policy.SourceRoot = draft.SourceRoot;
                        policy.SetPlcs(draft.Plcs, draft.PlcName);
                        policy.Until = draft.Until;
                        foreach (var op in Policy.Actions) policy.Modes[op.Key] = draft.Modes[op.Key];
                        saved = "设置已保存   ·   " + DateTime.Now.ToString("HH:mm:ss");
                        Reload();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(form, ex.Message, "无法保存设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                };
                RunTray(form, body, authorize, trustStatus, () => dirty, Summary, policy, tabs, overview, offlineSummary, fieldSummary);
                return true;
            }
        }

        internal static bool SamePlcs(PlcInfo[] a, PlcInfo[] b) =>
            a.Length == b.Length && a.Zip(b, (x, y) => x.Name == y.Name && x.CpuType == y.CpuType &&
                x.Kind == y.Kind && x.InstanceName == y.InstanceName && x.SimInterface == y.SimInterface &&
                x.Adapter == y.Adapter && x.Number == y.Number &&
                x.IP == y.IP && x.Mac == y.Mac && x.PasswordBlob == y.PasswordBlob).All(equal => equal);

        private static string Binding(Policy p) =>
            $"工程    {p.Project}\r\n默认 PLC    {p.PlcName}\r\n" +
            "源目录    " + (string.IsNullOrEmpty(p.SourceRoot) ? "未设置" : p.SourceRoot) + "\r\n" +
            $"共享权限的 PLC（{p.Plcs.Length} 台）\r\n" +
            string.Join("\r\n", p.Plcs.Select(plc => $"{plc.Name}    {plc.CpuType}    {plc.Target}" +
                (plc.PasswordBlob.Length > 0 ? "    已设密码" : "")));

        private static TableLayoutPanel Strip()
        {
            var strip = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            return strip;
        }

        private static TextBox Readout(string name)
        {
            var box = new TextBox {
                AccessibleName = name, Dock = DockStyle.Top, ReadOnly = true, Multiline = true, WordWrap = true,
                BackColor = Color.White, ForeColor = Ink, BorderStyle = BorderStyle.None, Height = Body.Height + 4
            };
            // Use the native edit control's wrapped line count, including paths with no spaces.
            void Fit(object sender, EventArgs args)
            {
                if (!box.IsHandleCreated || box.Width < 1) return;
                int lines = box.GetLineFromCharIndex(box.TextLength) + 1;
                box.Height = lines * (box.Font.Height + 2) + 2;
            }
            box.HandleCreated += Fit;
            box.TextChanged += Fit;
            box.SizeChanged += Fit;
            return box;
        }

        private static Action<Policy> ConfigurationTable(TableLayoutPanel page, Label offline, Label field)
        {
            var card = Group(page);
            card.Padding = new Padding(14, 12, 14, 8);
            var table = new TableLayoutPanel {
                AccessibleName = "已保存的配置", AccessibleRole = AccessibleRole.Table,
                ColumnCount = 2, Dock = DockStyle.Top, AutoSize = true
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            table.CellPaint += (s, e) => {
                var b = e.CellBounds;
                if (e.Row == 0)
                    using (var fill = new SolidBrush(Canvas)) e.Graphics.FillRectangle(fill, b);
                else if (e.Row < table.RowCount - 1)
                    using (var pen = new Pen(Line)) e.Graphics.DrawLine(pen, b.Left, b.Bottom - 1, b.Right, b.Bottom - 1);
            };
            table.SuspendLayout();
            void Add(string caption, Control value)
            {
                int row = table.RowCount++;
                var key = Note(caption, row == 0 ? Ink : Muted, row == 0);
                key.Margin = new Padding(12, 9, 36, 9);
                value.Margin = new Padding(12, 9, 12, 9);
                if (row == 0) key.BackColor = value.BackColor = Canvas;
                table.Controls.Add(key, 0, row);
                table.Controls.Add(value, 1, row);
            }
            TextBox Entry(string caption)
            {
                var value = Readout("已保存的" + caption);
                Add(caption, value);
                return value;
            }
            Add("配置项", Note("已保存的配置", Ink, true));
            var project = Entry("工程文件");
            var plc = Entry("默认 PLC");
            var allPlcs = Entry("共享权限的 PLC");
            var root = Entry("源文件根目录");
            var cpu = Entry("默认 PLC 型号");
            var kind = Entry("默认 PLC 绑定方式");
            var adapter = Entry("网卡或仿真实例");
            var ip = Entry("默认 PLC IP");
            var mac = Entry("默认 PLC MAC");
            Add("离线权限", offline);
            Add("现场权限", field);
            table.ResumeLayout(false);
            Row(card, table);
            void Set(TextBox box, string value)
            {
                bool empty = string.IsNullOrWhiteSpace(value);
                box.ForeColor = empty ? Muted : Ink;
                box.Text = empty ? "未设置" : value;
                box.Select(0, 0);
            }
            return policy => {
                table.SuspendLayout();
                Set(project, policy.Project);
                Set(plc, policy.Project.Length == 0 ? "" : policy.PlcName);
                Set(allPlcs, policy.Project.Length == 0 ? "" : string.Join("、", policy.Plcs.Select(x => x.Name)));
                Set(root, policy.SourceRoot);
                Set(cpu, policy.CpuType);
                var selected = policy.Plcs.FirstOrDefault(x => x.Name == policy.PlcName);
                Set(kind, selected?.KindText);
                Set(adapter, selected?.InterfaceText);
                Set(ip, policy.IP);
                Set(mac, policy.Kind == BindingKind.Softbus ? "Softbus 无需 MAC" : policy.Mac);
                table.ResumeLayout();
            };
        }

        private static Action<Symbol, Color, string> Indicator(TableLayoutPanel strip, string caption)
        {
            var icon = new StatusIcon(48) { Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 10, 0) };
            var value = Note("", Ink, true);
            value.Font = StatusFont;
            var item = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
            item.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            item.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            item.Controls.Add(icon, 0, 0);
            item.SetRowSpan(icon, 2);
            item.Controls.Add(Note(caption, Muted), 1, 0);
            item.Controls.Add(value, 1, 1);
            strip.Controls.Add(item);
            return (symbol, color, text) => {
                icon.Display(symbol, color, caption + " " + text);
                value.ForeColor = color == Muted ? Ink : color;
                value.Text = text;
            };
        }

        private static void RunTray(Form form, Surface body, Func<string> authorize, Func<string> trustStatus,
                                    Func<bool> unsaved, Action summary, Policy policy, TabControl tabs,
                                    TableLayoutPanel overview, Label offlineSummary, Label fieldSummary)
        {
            using (var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
            using (var menu = new ContextMenuStrip { ShowImageMargin = false, BackColor = Color.White, Font = Body, Renderer = new TrayRenderer() })
            using (var tray = new NotifyIcon { Icon = icon ?? SystemIcons.Application, ContextMenuStrip = menu, Text = "OpennessDesk · 权限面板" })
            using (var restore = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\OpennessDesk.Restore"))
            using (var timer = new System.Windows.Forms.Timer { Interval = 500 })
            {
                form.Icon = tray.Icon;
                form.ShowIcon = true;
                form.MinimizeBox = true;
                overview.SuspendLayout();
                var connection = Group(overview);
                var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
                header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                var connectionState = Indicator(header, "博图连接");
                var trust = Indicator(header, "博图授权");
                var connect = Button("连接博图并请求授权", Accent);
                var guide = Button("AI 使用说明");
                var actions = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
                actions.Controls.AddRange(new Control[] { guide, connect });
                header.Controls.Add(actions, 2, 0);
                int indicatorWidth = 68 + TextRenderer.MeasureText("暂时无法确认", StatusFont).Width;
                header.SizeChanged += (s, e) => {
                    bool stacked = header.Width < actions.PreferredSize.Width + 2 * indicatorWidth;
                    if (stacked == (header.GetRow(actions) == 1)) return;
                    header.SuspendLayout();
                    header.SetCellPosition(actions, stacked ? new TableLayoutPanelCellPosition(0, 1) : new TableLayoutPanelCellPosition(2, 0));
                    header.SetColumnSpan(actions, stacked ? 3 : 1);
                    actions.Margin = new Padding(0, stacked ? 10 : 0, 0, 0);
                    header.ResumeLayout();
                };
                Row(connection, header);
                Rule(connection);
                var notice = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
                notice.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                notice.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var mark = new StatusIcon(19) { Margin = new Padding(2, 1, 9, 0) };
                var result = Readout("连接提示");
                result.TabStop = false;
                result.Margin = Padding.Empty;
                notice.Controls.Add(mark);
                notice.Controls.Add(result);
                Row(connection, notice);
                var populate = ConfigurationTable(overview, offlineSummary, fieldSummary);

                void Message(Symbol symbol, Color color, string text)
                {
                    mark.Display(symbol, color, "连接提示");
                    result.ForeColor = color;
                    result.Text = text;
                    result.Select(0, 0);
                }
                void Idle()
                {
                    connectionState(Symbol.Plug, Muted, "未连接");
                    Message(Symbol.Info, Muted, string.IsNullOrWhiteSpace(policy.Project)
                        ? "请先在“项目设置”中选择并保存工程。"
                        : "请先在博图中打开下方工程。连接测试完成后，工具会自动断开。");
                }

                bool exiting = false, hinted = false, waitingForSave = false;
                string displayed = null;
                void RefreshProject()
                {
                    string binding = Binding(policy);
                    if (binding == displayed && (!waitingForSave || unsaved() || string.IsNullOrWhiteSpace(policy.Project))) return;
                    waitingForSave = false;
                    populate(policy);
                    Idle();
                    displayed = binding;
                }
                RefreshProject();
                overview.ResumeLayout();
                var previous = FormWindowState.Normal;
                bool restoring = false, hidePending = false;
                void RefreshTrust()
                {
                    string status;
                    try { status = trustStatus(); }
                    catch (Exception) { status = "UNKNOWN"; }
                    switch (status)
                    {
                        case "MATCH": trust(Symbol.ShieldCheck, Success, "已长期授权"); break;
                        case "NOT_FOUND": trust(Symbol.ShieldAlert, Caution, "未长期授权"); break;
                        case "CHECK_ENTRY": trust(Symbol.ShieldAlert, Caution, "需重新授权"); break;
                        default: trust(Symbol.ShieldAlert, Muted, "暂时无法确认"); break;
                    }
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
                foreach (ToolStripMenuItem item in menu.Items.OfType<ToolStripMenuItem>())
                    item.Padding = new Padding(10, 5, 10, 5);
                guide.Click += (s, e) => Guide.Show(form);
                connect.Click += (s, e) => {
                    if (!connect.Enabled) return;
                    RefreshProject();
                    if (unsaved() || string.IsNullOrWhiteSpace(policy.Project))
                    {
                        waitingForSave = true;
                        Message(Symbol.Info, Caution, string.IsNullOrWhiteSpace(policy.Project)
                            ? "请先选择工程并保存项目设置，再请求授权。"
                            : "请先保存设置或撤销修改，再请求授权。");
                        return;
                    }
                    string requested = displayed;
                    connect.Enabled = request.Enabled = false;
                    connectionState(Symbol.Pending, Accent, "正在连接");
                    Message(Symbol.Info, Accent, "请在博图中核对 OpennessDesk.exe。仅本次连接选“是”，长期授权选“全部选是”并确认 Windows 提示。");
                    void Done(string message, bool failed)
                    {
                        connect.Enabled = request.Enabled = true;
                        RefreshProject();
                        RefreshTrust();
                        if (displayed != requested) return;
                        connectionState(failed ? Symbol.Error : Symbol.Plug, failed ? Warning : Muted, failed ? "测试失败" : "已断开");
                        Message(failed ? Symbol.Error : Symbol.Check, failed ? Warning : Success, message);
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
                    WordWrap = true, ForeColor = Ink,
                    Text = (details ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n")
                };
                form.Controls.Add(Inset(text, true));
                var accept = Button("确认允许", field ? Warning : Accent);
                accept.DialogResult = DialogResult.OK;
                accept.Enabled = false;
                AddFrame(form, title, accept, field);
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
                Text = title, Font = Body, ForeColor = Ink, BackColor = Canvas,
                AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
                ClientSize = new Size(width, height), Padding = new Padding(22, 12, 22, 16),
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

        private static void AddFrame(Form form, string caption, Button primary, bool field)
        {
            var title = Note(caption, Ink);
            title.Font = Heading;
            title.Dock = DockStyle.Top;
            title.Padding = new Padding(0, 8, 0, 14);
            if (field)
            {
                var warning = Notice("现场操作可能影响真实设备");
                warning.Font = Strong;
                warning.Dock = DockStyle.Top;
                warning.Padding = new Padding(23, 0, 0, 12);
                form.Controls.Add(warning);
            }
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
            var page = new TabPage(caption) { AutoScroll = true, AutoScrollMinSize = new Size(440, 0), BackColor = Canvas };
            var grid = PageGrid();
            page.Controls.Add(grid);
            tabs.TabPages.Add(page);
            return grid;
        }

        private static TableLayoutPanel PageGrid()
        {
            var grid = new TableLayoutPanel {
                Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            return grid;
        }

        private static TableLayoutPanel Group(TableLayoutPanel page)
        {
            var group = Card();
            group.ColumnCount = 2;
            group.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            Row(page, group);
            group.Margin = new Padding(0, 0, 0, 14);
            return group;
        }

        private static void Rule(TableLayoutPanel group)
        {
            var line = new Surface { Dock = DockStyle.Top, Height = 1, BackColor = Line };
            Row(group, line);
            line.Margin = new Padding(0, 8, 0, 8);
        }

        private static void Row(TableLayoutPanel grid, Control left, Control right = null)
        {
            int row = grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.Margin = new Padding(0, 3, right == null ? 0 : 12, 3);
            if (left is Label) left.Anchor = AnchorStyles.Left;
            grid.Controls.Add(left, 0, row);
            if (right == null) grid.SetColumnSpan(left, 2);
            else
            {
                right.Anchor = AnchorStyles.Right;
                right.Margin = new Padding(0, 3, 0, 3);
                grid.Controls.Add(right, 1, row);
            }
        }

        private static Label Note(string text, Color color, bool bold = false)
        {
            var label = new Label { AutoSize = true, Text = text, UseMnemonic = false, ForeColor = color, Margin = new Padding(0, 2, 0, 2) };
            if (bold) label.Font = Strong;
            return label;
        }

        private static Button Button(string text, Color? fill = null) => Command(text, fill);

        private static ComboBox Options(int selected, params string[] labels)
        {
            var choice = new Selector();
            choice.Items.AddRange(labels);
            choice.SelectedIndex = selected;
            return choice;
        }
    }
}
