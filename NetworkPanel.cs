using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using static OpennessDesk.Appearance;

namespace OpennessDesk
{
    internal static partial class Panel
    {
        private sealed class Discovery
        {
            internal NetworkCard[] Cards = Array.Empty<NetworkCard>();
            internal bool Refreshed;
            internal NetworkCard Source;
            internal Station[] Stations = Array.Empty<Station>();
            internal string Time;
        }

        private sealed class DevicePicker
        {
            internal event EventHandler Changed;

            internal DevicePicker(Form parent, TableLayoutPanel page, Policy policy, ProjectPicker project,
                Func<Request, string, NetworkResult> query, Func<SimEndpoint[]> listInstances)
            {
                var group = Group(page);
                var table = new TableLayoutPanel {
                    Dock = DockStyle.Top, AutoSize = true, ColumnCount = 5,
                    AccessibleRole = AccessibleRole.Table, AccessibleName = "现场 PLC 地址"
                };
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 21));
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24));
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
                table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                table.CellPaint += (s, e) => {
                    var b = e.CellBounds;
                    if (e.Row == 0)
                        using (var brush = new SolidBrush(Canvas)) e.Graphics.FillRectangle(brush, b);
                    else if (e.Row < table.RowCount - 1)
                        using (var pen = new Pen(Line)) e.Graphics.DrawLine(pen, b.Left, b.Bottom - 1, b.Right, b.Bottom - 1);
                };
                Row(group, table);
                var hint = Note("", Muted);
                Row(group, hint);

                Label Cell(string text, int col, int row)
                {
                    bool header = row == 0;
                    var cell = Note(text, header ? Muted : Ink, header || col == 0);
                    cell.Anchor = AnchorStyles.Left;
                    cell.Margin = new Padding(10, 9, 6, 9);
                    if (header) cell.BackColor = Canvas;
                    table.Controls.Add(cell, col, row);
                    return cell;
                }
                project.Changed += (s, e) => {
                    var cache = new Discovery();
                    table.SuspendLayout();
                    foreach (var c in table.Controls.Cast<Control>().ToArray()) c.Dispose();
                    table.RowCount = 1;
                    table.RowStyles.Clear();
                    table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    Cell("PLC", 0, 0);
                    Cell("绑定方式", 1, 0);
                    Cell("IP", 2, 0);
                    Cell("MAC / 实例接口", 3, 0);
                    Cell("操作", 4, 0);
                    foreach (var plc in project.Items)
                    {
                        int row = table.RowCount++;
                        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                        var name = Cell(plc.Name, 0, row);
                        var kind = Cell("", 1, row);
                        var ip = Cell("", 2, row);
                        var endpoint = Cell("", 3, row);
                        kind.AccessibleName = plc.Name + " 绑定方式";
                        ip.AccessibleName = plc.Name + " IP";
                        var edit = Button("指定地址");
                        edit.AccessibleName = "指定地址 " + plc.Name;
                        edit.Anchor = AnchorStyles.Right;
                        edit.Margin = new Padding(10, 9, 10, 9);
                        table.Controls.Add(edit, 4, row);
                        void Display()
                        {
                            bool sim = plc.Kind == BindingKind.Softbus;
                            name.AccessibleDescription = plc.CpuType + "    " + plc.Target;
                            kind.Text = plc.KindText;
                            endpoint.AccessibleName = plc.Name + (sim ? " 实例接口" : " MAC");
                            ip.Text = plc.IP.Length == 0 ? "未指定" : plc.IP;
                            endpoint.Text = plc.IP.Length == 0 ? "未指定" :
                                sim ? plc.InstanceName + "  ·  " + plc.SimInterface : plc.Mac;
                            ip.ForeColor = endpoint.ForeColor = plc.IP.Length == 0 ? Muted : Ink;
                        }
                        Display();
                        edit.Click += (sender, args) => {
                            using (var dialog = Window("指定地址  ·  " + plc.Name, 836, 708))
                            {
                                new AddressEditor(dialog, policy, project, plc, cache, query, listInstances);
                                if (Desktop.EditAddress(dialog, parent) != DialogResult.OK) return;
                            }
                            Display();
                            Changed?.Invoke(this, EventArgs.Empty);
                        };
                    }
                    hint.Text = project.Items.Length == 0 ? "请先在“项目设置”中读取工程 PLC。" :
                        "点击“指定地址”选择目标，按需设置下载密码或 Web API 凭据。核对后点击“保存设置”。";
                    table.ResumeLayout();
                };
            }
        }

        private sealed class AddressEditor
        {
            private readonly ComboBox kinds;
            private BindingKind Kind => (BindingKind)kinds.SelectedIndex;
            private bool IsSoftbus => Kind == BindingKind.Softbus;
            private readonly Func<SimEndpoint[]> listInstances;
            private readonly ListView instances = new ListView {
                View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
                Dock = DockStyle.Top, Height = 185, AccessibleName = "本机 Softbus 实例", ShowItemToolTips = true
            };
            private readonly Button refreshInstances = Button("刷新实例", Accent);
            private readonly Button clearInstance = Button("清空绑定");
            private readonly Label noInstances;
            private readonly Label instanceInfo = Note("", Muted);
            private SimEndpoint[] endpoints = Array.Empty<SimEndpoint>();
            private SimEndpoint SelectedInstance => instances.SelectedItems.Count == 1 ?
                (SimEndpoint)instances.SelectedItems[0].Tag : null;
            private bool cleared;
            private readonly ComboBox cards = new Selector {
                Dock = DockStyle.Top,
                AccessibleName = "PN/IE 网卡", DropDownWidth = 600
            };
            private readonly ListView devices = new ListView {
                View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
                Dock = DockStyle.Top, Height = 120, AccessibleName = "可访问设备", ShowItemToolTips = true
            };
            private readonly Label message = Note("", Muted);
            private readonly Label empty;
            private readonly Button refresh = Button("刷新网卡");
            private readonly Button search = Button("搜索 PLC", Accent);
            private readonly Button select = Button("填入所选地址");
            private readonly Policy policy;
            private readonly ProjectPicker project;
            private readonly TextBox ip = new TextBox { MaxLength = 255 };
            private readonly TextBox mac = new TextBox { MaxLength = 255 };
            private readonly Form parent;
            private readonly Func<Request, string, NetworkResult> query;
            private readonly PlcInfo plc;
            private readonly Discovery cache;
            private readonly Button accept = Button("确定", Accent);
            private readonly TextBox password = new TextBox { AccessibleName = "PLC 访问密码",
                UseSystemPasswordChar = true, MaxLength = 256, AllowDrop = false };
            private readonly TextBox webUser = new TextBox { AccessibleName = "Web API 用户名", AllowDrop = false };
            private readonly TextBox webPassword = new TextBox { AccessibleName = "Web API 密码",
                UseSystemPasswordChar = true, AllowDrop = false };
            private readonly TextBox webPin = new TextBox { AccessibleName = "服务器证书 SHA-256 指纹", AllowDrop = false };
            private bool removingWeb;
            private bool WebInput => webUser.TextLength > 0 || webPassword.TextLength > 0 || webPin.TextLength > 0;
            private bool busy, updating, removing;
            private NetworkCard Card => cards.SelectedItem as NetworkCard;
            private bool MissingCard => Card != null && cache.Refreshed &&
                cache.Cards.Count(n => n.Matches(Card.Name, Card.Number)) != 1;
            private const string CardWarning = "当前网卡未找到或不唯一，原设置已保留。请核对后重新选择。";

            internal AddressEditor(Form parent, Policy policy, ProjectPicker project, PlcInfo plc, Discovery cache,
                Func<Request, string, NetworkResult> query, Func<SimEndpoint[]> listInstances)
            {
                this.parent = parent;
                this.policy = policy;
                this.project = project;
                this.plc = plc;
                this.cache = cache;
                this.query = query;
                this.listInstances = listInstances ?? Softbus.List;
                parent.ShowInTaskbar = false;
                var scroll = new System.Windows.Forms.Panel { Dock = DockStyle.Fill, AutoScroll = true };
                var page = PageGrid();
                scroll.Controls.Add(page);
                parent.Controls.Add(scroll);
                AddFrame(parent, plc.Name + "    ·    " + plc.CpuType, accept, false);
                var target = Group(page);
                kinds = Options((int)plc.Kind, "真实 PLC", "TCP/IP 仿真 PLC", "Softbus 仿真 PLC");
                kinds.AccessibleName = "绑定方式";
                kinds.Width = kinds.DropDownWidth = 218;
                var caption = Note("", Ink, true);
                Row(target, caption, kinds);
                var network = PageGrid();
                Row(target, network);
                var tools = Strip();
                tools.Controls.Add(cards);
                tools.Controls.Add(refresh);
                tools.Controls.Add(search);
                Row(network, tools);
                message.MaximumSize = new Size(560, 0);
                Row(network, message, select);
                devices.Columns.Add("设备名称", 175);
                devices.Columns.Add("设备系列", 120);
                devices.Columns.Add("IP 地址", 132);
                devices.Columns.Add("MAC", 158);
                devices.Columns.Add("已分配给", 118);
                devices.Resize += (s, e) => devices.Columns[0].Width = Math.Max(132, devices.ClientSize.Width -
                    devices.Columns.Cast<ColumnHeader>().Skip(1).Sum(c => c.Width) - 20);
                empty = StyleList(devices, "暂无搜索结果");
                Row(network, devices);
                var simulation = PageGrid();
                Row(target, simulation);
                Row(simulation, Note("请选择已上电的仿真实例及接口。", Muted), refreshInstances);
                instances.Columns.Add("实例名称", 160);
                instances.Columns.Add("CPU 型号", 170);
                instances.Columns.Add("状态", 78);
                instances.Columns.Add("接口", 58);
                instances.Columns.Add("IP 地址", 140);
                instances.Columns.Add("已分配给", 100);
                instances.Resize += (s, e) => instances.Columns[0].Width = Math.Max(130, instances.ClientSize.Width -
                    instances.Columns.Cast<ColumnHeader>().Skip(1).Sum(c => c.Width) - 20);
                noInstances = StyleList(instances, "暂无可用实例");
                Row(simulation, instances);
                instanceInfo.MaximumSize = new Size(565, 0);
                Row(simulation, instanceInfo, clearInstance);
                var credentials = Group(page);
                var manual = PageGrid();
                Row(credentials, manual);
                var clear = Button("清空地址");
                Row(manual, Note("手动填写或修改地址", Ink, true), clear);
                var address = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4 };
                foreach (var width in new[] { 66, 0, 100, 0 })
                    address.ColumnStyles.Add(width == 0 ? new ColumnStyle(SizeType.Percent, 50) : new ColumnStyle(SizeType.Absolute, width));
                var ipLabel = Note(ip.AccessibleName = "PLC IP", Ink, true);
                var macLabel = Note(mac.AccessibleName = "PLC MAC", Ink, true);
                ipLabel.Anchor = macLabel.Anchor = AnchorStyles.Left;
                macLabel.Margin = new Padding(16, 0, 0, 0);
                address.Controls.Add(ipLabel);
                address.Controls.Add(Inset(ip));
                address.Controls.Add(macLabel);
                address.Controls.Add(Inset(mac));
                Row(manual, address);
                if (!IsSoftbus) { ip.Text = plc.IP; mac.Text = plc.Mac; }
                clear.Click += (s, e) => { ip.Clear(); mac.Clear(); ip.Focus(); };
                Rule(manual);
                var passwordNote = Note("", Ink, true);
                var forget = Button("清除密码");
                Row(credentials, passwordNote);
                Row(credentials, Inset(password), forget);
                Row(credentials, Note("仅限授权下载使用。更换绑定方式或目标后，原密码将被清除。", Muted));
                void PasswordState()
                {
                    passwordNote.Text = "PLC 访问密码（可选）    " + (password.TextLength > 0 ? "待保存新密码" :
                        removing ? "保存后清除" : plc.PasswordBlob.Length > 0 ? "已加密，目标不变时留空保留" : "未设置");
                    forget.Enabled = password.TextLength > 0 || (plc.PasswordBlob.Length > 0 && !removing);
                }
                password.TextChanged += (s, e) => PasswordState();
                void ForgetPassword()
                {
                    removing = plc.PasswordBlob.Length > 0;
                    password.Clear();
                    password.ClearUndo();
                    PasswordState();
                }
                forget.Click += (s, e) => ForgetPassword();
                PasswordState();
                var web = Group(page);
                var webNote = Note("", Ink, true);
                var clearWeb = Button("清除 Web 凭据");
                Row(web, webNote, clearWeb);
                Row(web, Note("仅连接绑定 IP 的 HTTPS 443 端口。请使用独立的 Web API 账户，三项留空保留同一目标的凭据。", Muted));
                var login = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 2 };
                login.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                login.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                login.Controls.Add(Note(webUser.AccessibleName, Ink), 0, 0);
                login.Controls.Add(Note(webPassword.AccessibleName, Ink), 1, 0);
                var userFrame = Inset(webUser);
                userFrame.Margin = new Padding(0, 0, 12, 0);
                login.Controls.Add(userFrame, 0, 1);
                login.Controls.Add(Inset(webPassword), 1, 1);
                Row(web, login);
                var load = Button("导入 .cer");
                Row(web, Note(webPin.AccessibleName, Ink), load);
                Row(web, Inset(webPin));
                Row(web, Note("请核对 64 位十六进制指纹，或从已核实的本地公开证书计算。更换目标后须重新填写。", Muted));
                void WebState()
                {
                    webNote.Text = "PLC Web API（可选）    " + (WebInput ? "三项须一起更新" : removingWeb ?
                        "保存后清除" : plc.WebBlob.Length > 0 ? "已加密保存" : "未设置");
                    clearWeb.Enabled = WebInput || (plc.WebBlob.Length > 0 && !removingWeb);
                }
                void ClearWeb()
                {
                    removingWeb = plc.WebBlob.Length > 0;
                    foreach (var box in new[] { webUser, webPassword, webPin })
                    {
                        box.Clear();
                        box.ClearUndo();
                    }
                    WebState();
                }
                foreach (var input in new[] { webUser, webPassword, webPin })
                    input.TextChanged += (s, e) => WebState();
                clearWeb.Click += (s, e) => ClearWeb();
                WebState();
                var error = Note("", Warning);
                error.MaximumSize = new Size(650, 0);
                Row(page, error);
                load.Click += (s, e) => {
                    using (var file = new OpenFileDialog {
                        Title = "选择已核实的 PLC 服务器公开证书", Filter = "X.509 公开证书 (*.cer)|*.cer",
                        CheckFileExists = true, RestoreDirectory = true, Multiselect = false, DereferenceLinks = false
                    })
                    {
                        if (file.ShowDialog(parent) != DialogResult.OK) return;
                        webPin.Clear();
                        try
                        {
                            webPin.Text = WebCredential.FromCertificate(file.FileName);
                            error.Text = "";
                        }
                        catch (Exception ex) { error.Text = ex.Message; scroll.ScrollControlIntoView(error); }
                    }
                };
                accept.Click += (s, e) => {
                    try
                    {
                        Apply();
                        parent.DialogResult = DialogResult.OK;
                    }
                    catch (Exception ex) { error.Text = ex.Message; scroll.ScrollControlIntoView(error); }
                };
                Station filled = null;
                ip.TextChanged += (s, e) => { filled = null; ClearWeb(); error.Text = ""; };
                mac.TextChanged += (s, e) => { filled = null; ClearWeb(); error.Text = ""; };
                cards.SelectedIndexChanged += (s, e) => {
                    if (updating) return;
                    ClearWeb();
                    Clear(true);
                    error.Text = "";
                    if (filled == null) return;
                    ip.Clear();
                    mac.Clear();
                    Say("网卡已更换，请重新搜索或手动填写地址。");
                };
                refresh.Click += (s, e) => Start(false);
                search.Click += (s, e) => Start(true);
                devices.SelectedIndexChanged += (s, e) => {
                    select.Enabled = devices.SelectedItems.Count == 1 && !busy;
                    if (select.Enabled) Describe(devices.SelectedItems[0].Tag as Station);
                };
                select.Click += (s, e) => {
                    if (devices.SelectedItems.Count != 1 || busy) return;
                    var device = (Station)devices.SelectedItems[0].Tag;
                    if (!Describe(device)) return;
                    ip.Text = device.Address;
                    mac.Text = device.Mac;
                    filled = device;
                    Say($"已填入 {plc.Name} 的 IP 和 MAC，请核对后确定。");
                };
                instances.SelectedIndexChanged += (s, e) => {
                    if (busy || !IsSoftbus) return;
                    cleared = false;
                    password.Clear();
                    password.ClearUndo();
                    error.Text = "";
                    DescribeInstance();
                };
                refreshInstances.Click += (s, e) => RefreshInstances();
                clearInstance.Click += (s, e) => {
                    instances.SelectedItems.Clear();
                    cleared = true;
                    ForgetPassword();
                    error.Text = "";
                    DescribeInstance();
                };
                void ShowKind(bool initial)
                {
                    if (!initial)
                    {
                        ForgetPassword();
                        ClearWeb();
                        ip.Clear();
                        mac.Clear();
                        error.Text = "";
                    }
                    caption.Text = IsSoftbus ? "绑定方式    ·    本机 PLCSIM Advanced" : "绑定方式    ·    PN/IE 网卡";
                    web.Visible = network.Visible = manual.Visible = !IsSoftbus;
                    simulation.Visible = IsSoftbus;
                    cleared = false;
                    LoadCards(initial ? plc.Adapter : "", plc.Number);
                    Clear(initial && !IsSoftbus);
                    if (IsSoftbus && !initial) RefreshInstances();
                }
                kinds.SelectedIndexChanged += (s, e) => ShowKind(false);
                ShowKind(true);
                // A worker needs a live window handle before it can post its result.
                parent.Shown += (s, e) => { if (IsSoftbus) RefreshInstances(true); };
            }

            // Work on a copy so validation failures and cancellation leave the row untouched.
            private void Apply()
            {
                var next = new PlcInfo(plc.Name, plc.CpuType) { Kind = Kind };
                if (IsSoftbus)
                {
                    if (!cleared)
                    {
                        var endpoint = SelectedInstance;
                        string problem = InstanceProblem(endpoint);
                        if (problem.Length != 0) throw new InvalidOperationException(problem);
                        endpoint.Assign(next);
                    }
                }
                else
                {
                    next.IP = ip.Text.Trim();
                    next.Mac = mac.Text.Trim();
                    next.Adapter = Card?.Name ?? "";
                    next.Number = Card?.Number ?? 1;
                    if (next.IP.Length > 0 || next.Mac.Length > 0)
                    {
                        Policy.ValidateAddress(next.IP, next.Mac);
                        string conflict = Conflict(next.IP, next.Mac);
                        if (conflict.Length > 0) throw new InvalidOperationException(conflict);
                    }
                }
                Policy Target(PlcInfo row)
                {
                    var target = new Policy { Project = project.Project };
                    target.SetPlcs(new[] { row }, row.Name);
                    return target;
                }
                var draft = Target(next);
                bool same = PlcPassword.SameTarget(Target(plc), draft);
                if (!removing && same) next.PasswordBlob = plc.PasswordBlob;
                if (!removingWeb && same) next.WebBlob = plc.WebBlob;
                draft.Validate();
                if (password.TextLength > 0) next.PasswordBlob = PlcPassword.Seal(draft, password.Text);
                if (WebInput)
                    next.WebBlob = WebCredential.Seal(draft, webUser.Text, webPassword.Text, webPin.Text);
                plc.Kind = next.Kind;
                plc.InstanceName = next.InstanceName;
                plc.SimInterface = next.SimInterface;
                plc.Adapter = next.Adapter;
                plc.Number = next.Number;
                plc.IP = next.IP;
                plc.Mac = next.Mac;
                plc.PasswordBlob = next.PasswordBlob;
                plc.WebBlob = next.WebBlob;
            }

            private string Conflict(string address, string hardware)
            {
                var other = project.Items.FirstOrDefault(p => p != plc && p.Kind != BindingKind.Softbus && p.IP.Length > 0 &&
                    (p.IP == address || Policy.NormalizeMac(p.Mac) == Policy.NormalizeMac(hardware)));
                return other == null ? "" : "IP 或 MAC 已分配给 " + other.Name + "，请核对。";
            }

            private void Say(string text, bool warning = false)
            {
                message.Text = text;
                message.ForeColor = warning ? Warning : Muted;
            }

            private string AssignedTo(Station station) =>
                project.Items.FirstOrDefault(p => p.IP.Length > 0 && p.Mac.Length > 0 && p.IP == station.Address &&
                    Policy.NormalizeMac(p.Mac) == Policy.NormalizeMac(station.Mac))?.Name ?? "";

            private bool Describe(Station station)
            {
                string error = station.BlockReason(cache.Stations);
                if (error.Length == 0) error = Conflict(station.Address, station.Mac);
                select.Enabled = error.Length == 0;
                Say(select.Enabled ? $"将填入 {plc.Name}，请先核对设备。" : error, !select.Enabled);
                return select.Enabled;
            }

            private PlcInfo AssignedInstance(SimEndpoint endpoint) =>
                project.Items.FirstOrDefault(p => p.Kind == BindingKind.Softbus && p.InstanceName.Length > 0 &&
                    string.Equals(p.InstanceName, endpoint.Name, StringComparison.OrdinalIgnoreCase));

            private string InstanceProblem(SimEndpoint endpoint)
            {
                if (endpoint == null) return "请选择要绑定的实例接口。";
                string problem = endpoint.BlockReason(plc, endpoints);
                if (problem.Length > 0) return problem;
                var owner = AssignedInstance(endpoint);
                if (owner != null && owner != plc) return "此实例已分配给 " + owner.Name + "。";
                var conflict = project.Items.FirstOrDefault(p => p != plc && p.Kind == BindingKind.Softbus &&
                    p.IP == endpoint.IP);
                return conflict == null ? "" : "此 Softbus 地址已分配给 " + conflict.Name + "。";
            }

            private void DescribeInstance()
            {
                var endpoint = SelectedInstance;
                string problem = cleared ? "" : InstanceProblem(endpoint);
                instanceInfo.ForeColor = endpoint != null && problem.Length > 0 ? Warning : Muted;
                instanceInfo.Text = cleared ? "确定后将清空此 PLC 的绑定和密码。" :
                    endpoint == null && plc.InstanceName.Length > 0 ? "原绑定为 " + plc.InstanceName +
                        "  ·  " + plc.SimInterface + "  ·  " + plc.IP + "。未选中实例，原设置保持不变。" :
                    problem.Length > 0 ? problem :
                    $"已选择 {endpoint.Name}  ·  {endpoint.Interface}  ·  {endpoint.IP}  ·  {endpoint.Article}";
                UpdateButtons();
            }

            private void RefreshInstances(bool restore = false)
            {
                if (busy || !IsSoftbus) return;
                busy = true;
                cleared = false;
                endpoints = Array.Empty<SimEndpoint>();
                instances.Items.Clear();
                password.Clear();
                password.ClearUndo();
                noInstances.Visible = true;
                noInstances.Text = "正在读取本机 Softbus 实例…";
                instanceInfo.Text = "";
                UpdateButtons();
                StartWorker(listInstances, (result, error) => {
                    if (parent.IsDisposed || !parent.Visible) return;
                    busy = false;
                    if (error != null)
                    {
                        noInstances.Text = "实例读取失败";
                        instanceInfo.Text = error;
                        instanceInfo.ForeColor = Warning;
                        UpdateButtons();
                        return;
                    }
                    endpoints = result;
                    noInstances.Visible = endpoints.Length == 0;
                    noInstances.Text = "未发现已上电的 Softbus 实例，请在 PLCSIM Advanced 中启动后刷新。";
                    instances.BeginUpdate();
                    try
                    {
                        foreach (var endpoint in endpoints)
                        {
                            string problem = InstanceProblem(endpoint);
                            var item = new ListViewItem(new[] { endpoint.Name, endpoint.Cpu, endpoint.State,
                                endpoint.Interface, endpoint.IP, AssignedInstance(endpoint)?.Name ?? "" }) {
                                Tag = endpoint, ForeColor = problem.Length == 0 ? Ink : Muted,
                                ToolTipText = $"{endpoint.Name}    {endpoint.Article}    {problem}"
                            };
                            instances.Items.Add(item);
                            // Only a previously bound, still matching interface can be preselected.
                            if (restore && problem.Length == 0 && plc.InstanceName == endpoint.Name &&
                                plc.SimInterface == endpoint.Interface && plc.IP == endpoint.IP)
                                item.Selected = true;
                        }
                    }
                    finally { instances.EndUpdate(); }
                    if (instances.SelectedItems.Count == 1) instances.SelectedItems[0].EnsureVisible();
                    DescribeInstance();
                });
            }

            // Only a completed snapshot of this exact interface may be reused. Never carry over a selection.
            private void Clear(bool reuse = false)
            {
                devices.Items.Clear();
                empty.Visible = true;
                select.Enabled = false;
                UpdateButtons();
                if (MissingCard)
                {
                    Say(CardWarning, true);
                    return;
                }
                if (reuse && SavedPlc() && cache.Source != null && cache.Source.Supports(Kind))
                {
                    if (Card == null)
                    {
                        Say("选择与上次相同的网卡，可继续分配搜索到的设备。");
                        return;
                    }
                    if (cache.Source.Matches(Card.Name, Card.Number))
                    {
                        ShowStations();
                        return;
                    }
                }
                cache.Source = null;
                cache.Stations = Array.Empty<Station>();
                Say(!SavedPlc() ? "请先在“项目设置”中保存工程和 PLC 列表。" :
                    Card == null ? "刷新网卡后选择接口。刷新不会搜索网络。" :
                    "点击“搜索 PLC”仅在所选网卡发送发现请求。");
            }

            private bool SavedPlc() => policy.Project.Length > 0 && project.Project == policy.Project &&
                policy.Plcs.Any(p => p.Name == plc.Name && p.CpuType == plc.CpuType);

            private void UpdateButtons()
            {
                kinds.Enabled = cards.Enabled = refreshInstances.Enabled = clearInstance.Enabled = !busy;
                password.Enabled = !IsSoftbus || (!busy && !cleared && InstanceProblem(SelectedInstance).Length == 0);
                accept.Enabled = !busy && (password.Enabled || cleared);
                refresh.Enabled = !busy && SavedPlc();
                search.Enabled = refresh.Enabled && Card?.Supports(Kind) == true && !MissingCard;
            }

            private void LoadCards(string name, int number)
            {
                updating = true;
                cards.Items.Clear();
                var available = cache.Cards.Where(n => n.Supports(Kind)).ToArray();
                cards.Items.AddRange(available);
                if (name.Length > 0 && new NetworkCard(name, number).Supports(Kind))
                {
                    var saved = available.FirstOrDefault(n => n.Matches(name, number));
                    if (saved == null)
                    {
                        saved = new NetworkCard(name, number);
                        cards.Items.Add(saved);
                    }
                    cards.SelectedItem = saved;
                }
                else cards.SelectedIndex = -1;
                updating = false;
            }

            private void ShowStations()
            {
                devices.BeginUpdate();
                try
                {
                    foreach (var d in cache.Stations)
                    {
                        var item = new ListViewItem(new[] { d.Name, d.Series, d.Address, d.Mac }
                            .Select(v => string.IsNullOrWhiteSpace(v) ? "未提供" : v).ToArray());
                        item.SubItems.Add(AssignedTo(d));
                        item.Tag = d;
                        item.ToolTipText = d.ToString();
                        devices.Items.Add(item);
                    }
                }
                finally { devices.EndUpdate(); }
                empty.Visible = devices.Items.Count == 0;
                Say($"{cache.Time}    找到 {cache.Stations.Length} 个可访问设备。请为 {plc.Name} 核实目标。");
            }

            private void Start(bool scan)
            {
                if (busy || IsSoftbus || !SavedPlc() || (scan && (Card?.Supports(Kind) != true || MissingCard))) return;
                string plcName = plc.Name;
                var card = Card;
                busy = true;
                Clear();
                string revision = policy.Revision;
                Say(scan ? "正在所选网卡搜索可访问设备…" : "正在从博图读取本机 PN/IE 网卡…");
                void Complete(NetworkResult data, string error)
                {
                    if (parent.IsDisposed || !parent.Visible || revision != policy.Revision || !SavedPlc()) return;
                    busy = false;
                    UpdateButtons();
                    if (error != null) { Say(error, true); return; }
                    if (!scan)
                    {
                        cache.Cards = data.Cards;
                        cache.Refreshed = true;
                        LoadCards(card?.Name ?? "", card?.Number ?? 1);
                        UpdateButtons();
                        if (MissingCard) Say(CardWarning, true);
                        else Say(cards.Items.Count > 0 ? $"已读取 {cards.Items.Count} 个接口。选好网卡即可搜索。" :
                            Kind == BindingKind.TcpIp ? "未找到 PLCSIM 虚拟网卡，请检查 PLCSIM Advanced 的 TCP/IP 模式。" :
                            "博图未返回可用的真实 PLC 网卡。");
                        return;
                    }
                    cache.Stations = data.Stations;
                    if (!cache.Cards.Any(n => n.Matches(card.Name, card.Number)))
                        cache.Cards = cache.Cards.Concat(new[] { card }).ToArray();
                    cache.Source = card;
                    cache.Time = DateTime.Now.ToString("HH:mm:ss");
                    ShowStations();
                }
                var args = new[] { scan ? "search" : "adapters", "--plc", plcName };
                StartWorker(() => query(new Request(args, scan ? card : null), revision), Complete);
            }

            private void StartWorker<T>(Func<T> read, Action<T, string> complete) where T : class
            {
                try
                {
                    var worker = new Thread(() => {
                        T data = null;
                        string error = null;
                        try { data = read(); }
                        catch (Exception ex) { error = ex.Message; }
                        try { parent.BeginInvoke((Action)(() => complete(data, error))); }
                        catch (InvalidOperationException) { /* The panel has closed. */ }
                    }) { IsBackground = true };
                    worker.SetApartmentState(ApartmentState.STA);
                    worker.Start();
                }
                catch (Exception ex) { complete(null, ex.Message); }
            }
        }
    }
}
