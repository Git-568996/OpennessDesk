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
        // The allow-list describes the executable. A connection test belongs to one
        // project, while the saved operation permissions can change independently.
        internal sealed class PortalStatus
        {
            private readonly Func<string> read;
            private string project;
            internal int ProjectGeneration { get; private set; }
            internal string Trust { get; private set; }
            internal string Label { get; private set; }
            internal event Action Refreshed;

            internal PortalStatus(Func<string> read) { this.read = read; }

            internal bool SelectProject(string path)
            {
                if (string.Equals(project, path, StringComparison.OrdinalIgnoreCase)) return false;
                project = path;
                ProjectGeneration++;
                return true;
            }

            internal void RefreshTrust()
            {
                try { Trust = read(); }
                catch (Exception) { Trust = "UNKNOWN"; }
                switch (Trust)
                {
                    case "MATCH": Label = "已长期授权"; break;
                    case "NOT_FOUND": Label = "未找到记录"; break;
                    case "CHECK_ENTRY": Label = "条目不匹配"; break;
                    default: Label = "暂时无法确认"; break;
                }
                Refreshed?.Invoke();
            }
        }

        internal static bool Edit(Policy policy, Func<string> authorize, Func<string> trustStatus, Action<Policy> savePolicy,
            string suggestedProject = "", string suggestedRoot = "", Func<Request, string, NetworkResult> query = null,
            Func<string, PlcInfo[]> listPlcs = null, Func<SimEndpoint[]> listInstances = null, bool replacing = false)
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
                var grants = Page(tabs, "操作权限");
                var devices = Page(tabs, "现场 PLC");
                LogView.Add(tabs);
                Updates.Add(tabs);
                tabs.SelectedTab = (TabPage)(string.IsNullOrWhiteSpace(policy.Project) ? settings.Parent : overview.Parent);
                form.Controls.Add(Sidebar(form, tabs, heading));

                var project = new ProjectPicker(form, settings, policy, listPlcs);
                var portal = new PortalStatus(trustStatus);
                project.ReadFinished += portal.RefreshTrust;
                var pickRoot = Button("选择目录…");
                var checkRoot = Button("检查目录");
                var sourceGroup = Group(settings);
                var root = new TextBox { AccessibleName = "源文件根目录（导入文件或使用清单时必填）", ForeColor = Ink };
                var rootStatus = Note("", Muted, true);
                rootStatus.AccessibleName = "源目录状态";
                rootStatus.MaximumSize = new Size(490, 0);
                Row(sourceGroup, Note(root.AccessibleName, Ink, true));
                Row(sourceGroup, Inset(root), pickRoot);
                Row(sourceGroup, rootStatus, checkRoot);
                Row(sourceGroup, Note("检查目录不会保存设置。导入文件和操作清单只从已保存的目录读取。请只授权专用目录，避免读取无关文件。", Muted));
                string checkedRoot = null, rootMessage = null;
                bool rootAvailable = false;
                void ShowRootStatus(bool refresh)
                {
                    string path = root.Text.Trim();
                    if (refresh || path.Length == 0)
                    {
                        rootMessage = Policy.SourceStatus(path, out rootAvailable);
                        checkedRoot = path;
                    }
                    string context = replacing ? "重设草稿" : policy.Project.Length == 0 ? "新建草稿" :
                        project.Project != policy.Project ? "工程切换草稿" :
                        root.Text != policy.SourceRoot ? "未保存草稿" : "已保存设置";
                    bool known = checkedRoot == path;
                    rootStatus.ForeColor = !known || path.Length == 0 ? Caution : rootAvailable ? Success : Warning;
                    rootStatus.Text = context + "   ·   " + (known ? rootMessage : "待检查。按回车或点击“检查目录”。");
                }
                checkRoot.Click += (s, e) => ShowRootStatus(true);
                void RecheckVisibleRoot()
                {
                    // Don't probe a path that is still being typed or was only suggested.
                    if (tabs.SelectedTab == settings.Parent && root.Text.Trim() == checkedRoot)
                        ShowRootStatus(true);
                }
                tabs.SelectedIndexChanged += (s, e) => RecheckVisibleRoot();
                form.Activated += (s, e) => RecheckVisibleRoot();
                root.KeyDown += (s, e) => {
                    if (e.KeyCode != Keys.Enter) return;
                    e.SuppressKeyPress = true;
                    ShowRootStatus(true);
                };
                const string scope = "权限仅适用于当前工程。同一目标类别内的 PLC 共用权限，仿真和实机分别授权。";
                var scopeNotice = Notice(scope);
                Row(settings, scopeNotice);
                Row(settings, Note(Updates.StorageNotice, Muted));
                pickRoot.Click += (s, e) => {
                    using (var dialog = new FolderBrowserDialog { Description = "选择允许读取源文件和清单的根目录", ShowNewFolderButton = false })
                    {
                        if (dialog.ShowDialog(form) != DialogResult.OK) return;
                        root.Text = dialog.SelectedPath;
                        ShowRootStatus(true);
                    }
                };
                bool dirty = false;
                var picker = new DevicePicker(form, devices, policy, project, query, listInstances);
                var expiry = Options(0, RetainDeadline(policy.Until), "30 分钟", "2 小时", "8 小时", "长期有效");
                expiry.AccessibleName = "现场直接授权期限";
                expiry.Width = expiry.DropDownWidth = 320;
                var denyAll = Button("全部禁止");
                denyAll.ForeColor = Warning;
                const string editScope = "代码修改包含删除。所需权限全部直接授权后，执行时不再确认。";
                Label ReviewNotice(TableLayoutPanel page, string name)
                {
                    var note = Notice("升级后九项权限全部禁止。请核对 PLC 绑定，在“操作权限”中按需选择并保存。博图允许列表需单独核对。");
                    note.AccessibleName = name;
                    note.Visible = policy.FieldReview;
                    Row(page, note);
                    page.SizeChanged += (s, e) => note.MaximumSize = new Size(page.ClientSize.Width, 0);
                    return note;
                }
                var overviewReview = ReviewNotice(overview, "状态页升级提示");
                var fieldReview = ReviewNotice(grants, "操作权限升级提示");
                var permissions = Group(grants);
                Row(permissions, Note("按目标授权", Ink, true), denyAll);
                Row(permissions, Note("本地读取、导出、归档和文件预检无需授权。", Muted));
                Rule(permissions);
                var matrix = new TableLayoutPanel {
                    AccessibleName = "操作权限表", Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, RowCount = 4
                };
                matrix.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                for (int i = 0; i < 3; i++) matrix.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
                void Caption(string text, int col, int row)
                {
                    var label = Note(text, row == 0 ? Accent : Ink, true);
                    label.Margin = new Padding(3, 6, 8, 6);
                    label.Anchor = col == 0 ? AnchorStyles.Left : AnchorStyles.None;
                    matrix.Controls.Add(label, col, row);
                }
                string[] targets = { "离线", "仿真", "实机" };
                string[] categories = { "硬件组态", "代码修改", "编译下载" };
                int SavedChoice(Operation op) => (int)policy.Modes[op.Key];
                Caption("操作", 0, 0);
                for (int i = 0; i < 3; i++)
                {
                    Caption(targets[i], i + 1, 0);
                    Caption(categories[i], 0, i + 1);
                }
                for (int row = 0; row < categories.Length; row++)
                {
                    for (int col = 0; col < targets.Length; col++)
                    {
                        var op = Policy.Actions[col * categories.Length + row];
                        var choice = Options(SavedChoice(op), "禁止", "每次确认", "直接授权");
                        choice.AccessibleName = op.Title;
                        choice.AccessibleDescription = op.Detail;
                        choice.Dock = DockStyle.Fill;
                        choice.Width = 96;
                        choice.Margin = new Padding(4, 5, 4, 5);
                        choices.Add(op.Key, choice);
                        matrix.Controls.Add(choice, col + 1, row + 1);
                    }
                }
                Row(permissions, matrix);
                Rule(permissions);
                Row(permissions, Note(editScope, Warning));
                Row(permissions, Note("离线编译不含下载。仿真和实机的编译下载包括网络访问及下载时启停。", Muted));
                Row(permissions, Note("仿真和实机编译下载还允许独立 RUN/STOP、运行值读写和诊断，不含强制。", Warning));
                Row(permissions, Note("仅 Web API 命令需独立凭据。Softbus 使用本机接口，还允许上下电。", Muted));
                Row(permissions, Note("随修改保存沿用操作权限。单独保存整个工程需离线硬件组态和代码修改两项。", Muted));
                var limits = Group(grants);
                Row(limits, Note("仿真和实机直接授权期限", Ink, true), expiry);
                limits.SizeChanged += (s, e) => expiry.Width = Math.Min(expiry.DropDownWidth, limits.Width / 2);
                var expiryHint = Note("", Muted);
                expiryHint.AccessibleName = "授权期限提示";
                Row(limits, expiryHint);
                Row(limits, Note("同类目标共用权限，仿真授权不适用于实机。当前用户下其他程序也可调用。", Muted));
                var targetReset = Notice("PLC 绑定有变化，请重新选择对应目标的权限。");
                targetReset.Visible = false;
                Row(limits, targetReset);
                var live = Policy.Actions.Where(op => op.Field).ToArray();
                void RefreshTarget()
                {
                    expiry.Enabled = live.Any(op => choices[op.Key].SelectedIndex == (int)Mode.Allow);
                }
                foreach (var op in live) choices[op.Key].SelectedIndexChanged += (s, e) => RefreshTarget();
                RefreshTarget();
                if (!expiry.Enabled && policy.Until == 0) expiry.SelectedIndex = 1;
                void DenyAll()
                {
                    foreach (var choice in choices.Values) choice.SelectedIndex = (int)Mode.Deny;
                }
                denyAll.Click += (s, e) => DenyAll();

                var save = Button("保存设置", Accent);
                var reset = Button("撤销修改");
                var feedback = Note("", Accent, true);
                feedback.AccessibleName = "保存状态";
                var offlineSummary = Note("", Ink);
                var fieldSummary = Note("", Ink);
                offlineSummary.AccessibleName = "已保存的离线权限";
                fieldSummary.AccessibleName = "已保存的现场权限";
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
                    int offlineDirect = Policy.Actions.Count(op => !op.Field && policy.Effective(op, now) == Mode.Allow);
                    int offlineAsk = Policy.Actions.Count(op => !op.Field && policy.Effective(op, now) == Mode.Ask);
                    int direct = live.Count(op => policy.Effective(op, now) == Mode.Allow);
                    int ask = live.Count(op => policy.Effective(op, now) == Mode.Ask);
                    bool expired = live.Any(op => policy.Modes[op.Key] == Mode.Allow) && direct == 0;
                    string status = direct + ask == 0 ? "全部禁止" : $"每次确认 {ask} 项";
                    if (direct > 0) status += $"   ·   直接授权 {direct} 项（{Deadline(policy.Until)}）";
                    if (expired) status += "   ·   现场直接授权已过期";
                    bool configured = !string.IsNullOrWhiteSpace(policy.Project);
                    offlineSummary.Text = !configured ? "尚未绑定工程" : offlineDirect + offlineAsk == 0 ?
                        "全部禁止" : $"每次确认 {offlineAsk} 项   ·   直接授权 {offlineDirect} 项";
                    overviewReview.Visible = fieldReview.Visible = policy.FieldReview;
                    fieldSummary.ForeColor = policy.FieldReview ? Warning : Ink;
                    fieldSummary.Text = policy.FieldReview ? "全部禁止   ·   升级后待核对" : configured ? status : "全部禁止";
                    string deadline = RetainDeadline(project.Project == policy.Project ? policy.Until : 0);
                    if (priorExpiry != deadline && !expiry.DroppedDown)
                    {
                        priorExpiry = deadline;
                        expiry.Items[0] = deadline;
                    }
                    bool keepingExpired = expired && project.Project == policy.Project && expiry.Enabled && expiry.SelectedIndex == 0;
                    expiryHint.ForeColor = keepingExpired ? Warning : Muted;
                    expiryHint.Text = keepingExpired
                        ? "直接授权已过期，对应操作已禁止。需要续期时请重新选择期限并保存。"
                        : "期限按本地时间显示。到期后对应操作将被禁止，离线权限不受影响。";
                }
                string currentPath = "";
                string stale = null;
                void Changed(object sender, EventArgs args)
                {
                    save.Enabled = project.Selected != null && stale == null;
                    dirty = project.Project != policy.Project || root.Text != policy.SourceRoot ||
                        (policy.Project.Length > 0 && (project.Selected?.Name != policy.PlcName || !SamePlcs(project.Items, policy.Plcs))) ||
                        (expiry.Enabled && expiry.SelectedIndex != 0) ||
                        Policy.Actions.Any(op => choices[op.Key].SelectedIndex != SavedChoice(op));
                    reset.Enabled = dirty;
                    feedback.ForeColor = dirty || replacing || stale != null ? Warning : Accent;
                    feedback.Text = stale != null ? stale : project.Reading ? "正在读取 PLC，尚不能保存" :
                        replacing ? "旧配置无法读取，保存将覆盖原文件" :
                        dirty ? "修改尚未保存，仍使用已保存的设置" : saved;
                }
                void Reload(string suggestion = "")
                {
                    project.Reload(suggestion);
                    targetReset.Visible = false;
                    root.Text = policy.SourceRoot;
                    ShowRootStatus(true);
                    foreach (var op in Policy.Actions) choices[op.Key].SelectedIndex = SavedChoice(op);
                    expiry.SelectedIndex = expiry.Enabled ? 0 : 1;
                    Summary();
                    Changed(null, EventArgs.Empty);
                }
                foreach (var choice in choices.Values) choice.SelectedIndexChanged += Changed;
                expiry.SelectedIndexChanged += Changed;
                expiry.SelectedIndexChanged += (s, e) => Summary();
                expiry.EnabledChanged += (s, e) => Summary();
                tabs.SelectedIndexChanged += (s, e) => { if (tabs.SelectedTab == grants.Parent) Summary(); };
                root.TextChanged += (s, e) => {
                    ShowRootStatus(false);
                    Changed(s, e);
                };
                // A discovery grant made before binding must never implicitly
                // grant downloads to a newly selected target.
                var lastTargets = policy.Plcs.Select(plc => plc.Copy()).ToArray();
                void CheckTargets()
                {
                    if (project.Items.Length == 0) return; // A refresh may still be pending.
                    foreach (var target in project.Items)
                    {
                        var old = lastTargets.FirstOrDefault(plc => plc.Name == target.Name);
                        if (old != null && SameTarget(old, target)) continue;
                        bool sim = target.Kind != BindingKind.Physical;
                        foreach (var op in live.Where(o => o.Simulation == sim || (old != null &&
                            o.Simulation == (old.Kind != BindingKind.Physical))))
                        {
                            if (choices[op.Key].SelectedIndex != (int)Mode.Deny) targetReset.Visible = true;
                            choices[op.Key].SelectedIndex = (int)Mode.Deny;
                        }
                    }
                    lastTargets = project.Items.Select(plc => plc.Copy()).ToArray();
                }
                picker.Changed += (s, e) => { CheckTargets(); Changed(s, e); };
                project.Changed += (s, e) => {
                    bool newPath = !string.Equals(project.Project, currentPath, StringComparison.OrdinalIgnoreCase);
                    bool other = project.Project != policy.Project;
                    if (newPath && other)
                    {
                        DenyAll();
                        expiry.SelectedIndex = 1;
                    }
                    CheckTargets();
                    // Saving changes the baseline even when the path in the editor stays the same.
                    scopeNotice.Text = other && policy.Project.Length > 0 ? scope +
                        "\r\n已将新工程的九项权限全部设为禁止。源目录沿用当前填写值，请在保存前核对。" : scope;
                    currentPath = project.Project;
                    ShowRootStatus(false);
                    Summary();
                    Changed(s, e);
                };
                reset.Click += (s, e) => { Reload(); portal.RefreshTrust(); };
                Reload(suggestedProject);
                if (policy.Project.Length == 0 && suggestedProject.Length != 0)
                    root.Text = suggestedRoot;
                save.Click += (s, e) => {
                    try
                    {
                        var draft = new Policy {
                            Project = project.Project, SourceRoot = root.Text.Trim(),
                            Until = project.Project == policy.Project ? policy.Until : 0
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
                        bool bindingChanged = policy.Project != draft.Project || policy.PlcName != draft.PlcName ||
                            policy.SourceRoot != draft.SourceRoot || !SamePlcs(policy.Plcs, draft.Plcs);
                        bool newFieldGrant = direct.Length > 0 && (bindingChanged || policy.FieldReview ||
                            policy.Until != draft.Until || direct.Any(op => policy.Modes[op.Key] != Mode.Allow));
                        if (bindingChanged || policy.FieldReview || newFieldGrant)
                        {
                            var before = !bindingChanged || string.IsNullOrWhiteSpace(policy.Project) ? "" : "\r\n\r\n原设置\r\n" + Binding(policy);
                            var details = scope + "\r\n" + Binding(draft) +
                                "\r\n绑定方式或目标改变时将清除对应的旧密码和 Web 凭据。\r\n\r\n" +
                                string.Join("\r\n", Policy.Actions.Select(op => op.Title + "    " + choices[op.Key].SelectedItem)) +
                                "\r\n\r\n" + editScope + "\r\n单独保存覆盖整个工程，包括其他 PLC 和已有的未保存修改。";
                            if (newFieldGrant)
                                details += "\r\n\r\n仿真和实机直接授权有效期    " + Deadline(draft.Until) +
                                    "\r\n当前 Windows 用户下的其他程序也能调用这些操作。\r\n" +
                                    string.Join("\r\n", direct.Select(op => "• " + op.Title + "    " + op.Detail)) +
                                    "\r\n仿真权限不适用于实机。实机下载、启停和写值可能影响设备动作。";
                            if (policy.FieldReview)
                                details = "升级后九项权限均已重置。请核对每台 PLC 的绑定及本次选择。\r\n\r\n" + details;
                            details += "\r\n\r\n如需调整授权，请取消并检查“操作权限”。" + before;
                            if (replacing)
                                details = "旧配置无法读取。本次保存将覆盖原文件，程序的 .bak 不含旧设置。" +
                                    "若更新尚未完成或迁移失败，请取消并保留原文件及 .bak。\r\n\r\n" + details;
                            string title = replacing ? "确认覆盖旧配置" : newFieldGrant ? "确认现场直接授权" :
                                policy.FieldReview ? "核对升级后的工程和权限" : "确认项目与权限范围";
                            if (!Desktop.ConfirmSettings(title, details, newFieldGrant, form,
                                simulation: newFieldGrant && direct.All(op => op.Simulation))) return;
                        }
                        savePolicy(draft);
                        replacing = false;
                        policy.FieldReview = draft.FieldReview;
                        policy.NeedsUpgrade = draft.NeedsUpgrade;
                        policy.Generation = draft.Generation;
                        policy.Revision = draft.Revision;
                        policy.Project = draft.Project;
                        policy.SourceRoot = draft.SourceRoot;
                        policy.SetPlcs(draft.Plcs, draft.PlcName);
                        policy.Until = draft.Until;
                        foreach (var op in Policy.Actions) policy.Modes[op.Key] = draft.Modes[op.Key];
                        saved = "设置已保存   ·   " + DateTime.Now.ToString("HH:mm:ss");
                        Reload();
                        portal.RefreshTrust();
                    }
                    catch (Exception ex)
                    {
                        if (ex is PolicyReadException error && (error.Phase == PolicyPhase.AfterSave ||
                            error.Step == PolicyStep.Changed))
                        {
                            stale = error.Phase == PolicyPhase.AfterSave
                                ? "已写入，复读失败。请核对后重开面板" : "配置已变化，请重开面板核对";
                            Changed(null, EventArgs.Empty);
                        }
                        Desktop.SaveError(form, ex);
                    }
                };
                RunTray(form, body, authorize, portal, () => dirty, Summary, policy, tabs, overview, offlineSummary, fieldSummary);
                return true;
            }
        }

        private static bool SameTarget(PlcInfo x, PlcInfo y) =>
            x.Name == y.Name && x.CpuType == y.CpuType && x.Kind == y.Kind &&
            x.InstanceName == y.InstanceName && x.SimInterface == y.SimInterface &&
            x.Adapter == y.Adapter && x.Number == y.Number && x.IP == y.IP && x.Mac == y.Mac;

        internal static bool SamePlcs(PlcInfo[] a, PlcInfo[] b) =>
            a.Length == b.Length && a.Zip(b, (x, y) => SameTarget(x, y) &&
                x.PasswordBlob == y.PasswordBlob && x.WebBlob == y.WebBlob).All(equal => equal);

        private static string Binding(Policy p) =>
            $"工程    {p.Project}\r\n默认 PLC    {p.PlcName}\r\n" +
            "源目录    " + (string.IsNullOrEmpty(p.SourceRoot) ? "未设置" : p.SourceRoot) + "\r\n" +
            $"共享权限的 PLC（{p.Plcs.Length} 台）\r\n" +
            string.Join("\r\n", p.Plcs.Select(plc => $"{plc.Name}    {plc.CpuType}    {plc.Target}" +
                (plc.PasswordBlob.Length > 0 ? "    已设密码" : "") +
                (plc.WebBlob.Length > 0 ? "    已设 Web 凭据" : "")));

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
            value.AccessibleName = caption;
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

        private static void RunTray(Form form, Surface body, Func<string> authorize, PortalStatus portal,
                                    Func<bool> unsaved, Action summary, Policy policy, TabControl tabs,
                                    TableLayoutPanel overview, Label offlineSummary, Label fieldSummary)
        {
            using (var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
            using (var menu = new ContextMenuStrip { ShowImageMargin = false, BackColor = Color.White, Font = Body, Renderer = new TrayRenderer() })
            using (var tray = new NotifyIcon { Icon = icon ?? SystemIcons.Application, ContextMenuStrip = menu, Text = "OpennessDesk · 权限面板" })
            using (var restore = new EventWaitHandle(false, EventResetMode.AutoReset, Desktop.RestoreEvent))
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
                var connectionState = Indicator(header, "工程连接测试");
                var trust = Indicator(header, "博图长期授权");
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
                Row(connection, Note("长期授权按当前 EXE 匹配博图允许列表。一次连接测试通过只能说明当次连接成功。", Muted));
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
                    connectionState(Symbol.Plug, Muted, "未测试");
                    Message(Symbol.Info, Muted, string.IsNullOrWhiteSpace(policy.Project)
                        ? "请先在“项目设置”中选择并保存工程。"
                        : "请先在博图中打开下方工程。连接测试完成后，工具会自动断开。");
                }

                bool exiting = false, hinted = false, waitingForSave = false;
                string displayed = null;
                Action showTest = Idle;
                void RefreshProject()
                {
                    string binding = Binding(policy);
                    if (binding == displayed && (!waitingForSave || unsaved() || string.IsNullOrWhiteSpace(policy.Project))) return;
                    populate(policy);
                    bool switched = portal.SelectProject(policy.Project);
                    if (switched) showTest = Idle;
                    if (switched || waitingForSave) showTest();
                    waitingForSave = false;
                    displayed = binding;
                }
                RefreshProject();
                overview.ResumeLayout();
                var previous = FormWindowState.Normal;
                bool restoring = false, hidePending = false;
                portal.Refreshed += () => {
                    RefreshProject();
                    summary();
                    bool matched = portal.Trust == "MATCH";
                    trust(matched ? Symbol.ShieldCheck : Symbol.ShieldAlert,
                        matched ? Success : portal.Trust == "UNKNOWN" ? Muted : Caution, portal.Label);
                };
                tabs.SelectedIndexChanged += (s, e) => {
                    if (tabs.SelectedTab == overview.Parent) portal.RefreshTrust();
                };
                form.Activated += (s, e) => { if (!restoring && !exiting) portal.RefreshTrust(); };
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
                    portal.RefreshTrust();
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
                menu.Items.Add(guide.Text, null, (s, e) => { Show(); if (form.Enabled) Desktop.ShowGuide(form); });
                Updates.Bind(unsaved, Exit);
                var historyPage = tabs.TabPages.Cast<TabPage>().Single(tab => tab.Text == "操作日志");
                menu.Items.Add("操作日志", null, (s, e) => { Show(); if (form.Enabled) tabs.SelectedTab = historyPage; });
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("退出", null, (s, e) => Exit());
                foreach (ToolStripMenuItem item in menu.Items.OfType<ToolStripMenuItem>())
                    item.Padding = new Padding(10, 5, 10, 5);
                guide.Click += (s, e) => Desktop.ShowGuide(form);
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
                    int requested = portal.ProjectGeneration;
                    connect.Enabled = request.Enabled = false;
                    connectionState(Symbol.Pending, Accent, "正在连接");
                    Message(Symbol.Info, Accent, "请在博图中核对 OpennessDesk.exe。仅本次连接选“是”，长期授权选“全部选是”并确认 Windows 提示。");
                    void Done(string message, bool failed)
                    {
                        connect.Enabled = request.Enabled = true;
                        portal.RefreshTrust();
                        if (portal.ProjectGeneration != requested) return;
                        showTest = () => {
                            connectionState(failed ? Symbol.Error : Symbol.Check, failed ? Warning : Success, failed ? "测试失败" : "测试通过");
                            Message(failed ? Symbol.Error : Symbol.Check, failed ? Warning : Success, message);
                        };
                        showTest();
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
                    portal.RefreshTrust();
                    timer.Start();
                };
                Desktop.Run(form, tray);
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

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        internal static bool Confirm(string title, string details, bool field, Form owner = null, bool trialDownload = false,
            string acceptText = "确认允许", Action<bool> shown = null, bool simulation = false)
        {
            if (!Environment.UserInteractive) return false;
            Exception failure = null;
            void Report(Form window, bool foreground)
            {
                // Close the modal loop before propagating a failed audit write to the caller.
                try { shown?.Invoke(foreground); }
                catch (Exception ex) { failure = ex; window.DialogResult = DialogResult.Cancel; }
            }
            using (var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
            using (var form = ConfirmationWindow(title, details, field, trialDownload, acceptText, Report, simulation))
            {
                form.Icon = icon ?? SystemIcons.Application;
                var answer = owner == null ? form.ShowDialog() : form.ShowDialog(owner);
                if (failure != null) throw failure;
                return answer == DialogResult.OK;
            }
        }

        internal static Form ConfirmationWindow(string title, string details, bool field, bool trialDownload, string acceptText,
            Action<Form, bool> report, bool simulation = false)
        {
            // CLI prompts are independent of the tray process and its guide window.
            var form = Window("OpennessDesk  ·  " + title, 730, 510);
            form.ShowInTaskbar = true;
            form.ShowIcon = true;
            form.MaximizeBox = false;
            form.TopMost = true;
            var text = new TextBox {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                WordWrap = true, ForeColor = Ink,
                Text = (details ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n")
            };
            form.Controls.Add(Inset(text, true));
            var accept = Button(acceptText, field ? Warning : Accent);
            accept.DialogResult = DialogResult.OK;
            accept.Enabled = false;
            AddFrame(form, title, accept, field, trialDownload, simulation);
            var cancel = (Button)form.CancelButton;
            form.AcceptButton = cancel;
            form.ActiveControl = cancel;
            var guard = new System.Windows.Forms.Timer { Interval = 500 };
            form.Disposed += (s, e) => guard.Dispose();
            guard.Tick += (s, e) => { guard.Stop(); accept.Enabled = true; };
            form.Shown += (s, e) => {
                if (!IsWindowVisible(form.Handle) || form.WindowState == FormWindowState.Minimized)
                {
                    form.DialogResult = DialogResult.Cancel;
                    return;
                }
                form.BringToFront();
                form.Activate();
                cancel.Focus();
                bool foreground = GetForegroundWindow() == form.Handle;
                if (!foreground)
                {
                    const uint flashTray = 2;
                    var flash = new FlashInfo { Size = (uint)Marshal.SizeOf(typeof(FlashInfo)),
                        Handle = form.Handle, Flags = flashTray, Count = 5 };
                    FlashWindowEx(ref flash);
                }
                report(form, foreground);
                if (form.DialogResult == DialogResult.None) guard.Start();
            };
            return form;
        }

        private static string RetainDeadline(long ticks) => ticks == 0 ? "保留原值（长期有效）" :
            (ticks <= DateTime.UtcNow.Ticks ? "已过期" : "保留原值") +
            new DateTime(ticks, DateTimeKind.Utc).ToLocalTime().ToString("（yyyy-MM-dd HH:mm）");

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

        private static void AddFrame(Form form, string caption, Button primary, bool field, bool trialDownload = false, bool simulation = false)
        {
            var title = Note(caption, Ink);
            title.Font = Heading;
            title.Dock = DockStyle.Top;
            title.Padding = new Padding(0, 8, 0, 14);
            if (field)
            {
                var warning = Notice(trialDownload
                    ? "仅下载到本机 Softbus，可能改变虚拟 CPU 的数据和运行状态"
                    : simulation ? "仅限仿真 PLC，可能改变虚拟 CPU 的数据和运行状态"
                    : "现场操作可能影响真实设备");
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
