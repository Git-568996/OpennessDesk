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
            internal NetworkCard Source;
            internal Station[] Stations = Array.Empty<Station>();
            internal string Time;
        }

        private sealed class DevicePicker
        {
            internal event EventHandler Changed;

            internal DevicePicker(Form parent, TableLayoutPanel page, Policy policy, ProjectPicker project,
                Func<Request, string, NetworkResult> query)
            {
                var group = Group(page);
                var table = new TableLayoutPanel {
                    Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4,
                    AccessibleRole = AccessibleRole.Table, AccessibleName = "现场 PLC 地址"
                };
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 29));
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
                    Cell("IP", 1, 0);
                    Cell("MAC", 2, 0);
                    Cell("操作", 3, 0);
                    foreach (var plc in project.Items)
                    {
                        int row = table.RowCount++;
                        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                        var name = Cell(plc.Name, 0, row);
                        var ip = Cell("", 1, row);
                        var mac = Cell("", 2, row);
                        ip.AccessibleName = plc.Name + " IP";
                        mac.AccessibleName = plc.Name + " MAC";
                        var edit = Button("指定地址");
                        edit.AccessibleName = "指定地址 " + plc.Name;
                        edit.Anchor = AnchorStyles.Right;
                        edit.Margin = new Padding(10, 9, 10, 9);
                        table.Controls.Add(edit, 3, row);
                        void Display()
                        {
                            name.AccessibleDescription = plc.CpuType + "    " + plc.InterfaceText;
                            ip.Text = plc.IP.Length == 0 ? "未指定" : plc.IP;
                            mac.Text = plc.Mac.Length == 0 ? "未指定" : plc.Mac;
                            ip.ForeColor = mac.ForeColor = plc.IP.Length == 0 ? Muted : Ink;
                        }
                        Display();
                        edit.Click += (sender, args) => {
                            using (var dialog = Window("指定地址  ·  " + plc.Name, 836, 708))
                            {
                                new AddressEditor(dialog, policy, project, plc, cache, query);
                                if (dialog.ShowDialog(parent) != DialogResult.OK) return;
                            }
                            Display();
                            Changed?.Invoke(this, EventArgs.Empty);
                        };
                    }
                    hint.Text = project.Items.Length == 0 ? "请先在“项目设置”中读取工程 PLC。" :
                        "点击“指定地址”可从搜索结果选择设备或手动填写。逐台核对后，点击“保存设置”。";
                    table.ResumeLayout();
                };
            }
        }

        private sealed class AddressEditor
        {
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
            private bool busy, updating, removing;
            private NetworkCard Card => cards.SelectedItem as NetworkCard;

            internal AddressEditor(Form parent, Policy policy, ProjectPicker project, PlcInfo plc, Discovery cache,
                Func<Request, string, NetworkResult> query)
            {
                this.parent = parent;
                this.policy = policy;
                this.project = project;
                this.plc = plc;
                this.cache = cache;
                this.query = query;
                parent.ShowInTaskbar = false;
                var scroll = new System.Windows.Forms.Panel { Dock = DockStyle.Fill, AutoScroll = true };
                var page = PageGrid();
                scroll.Controls.Add(page);
                parent.Controls.Add(scroll);
                AddFrame(parent, plc.Name + "    ·    " + plc.CpuType, accept, false);
                var network = Group(page);
                Row(network, Note("PN/IE 网卡", Ink, true));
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
                var manual = Group(page);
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
                ip.Text = plc.IP;
                mac.Text = plc.Mac;
                clear.Click += (s, e) => { ip.Clear(); mac.Clear(); ip.Focus(); };
                Rule(manual);
                var passwordNote = Note("", Ink, true);
                var forget = Button("清除密码");
                Row(manual, passwordNote);
                Row(manual, Inset(password), forget);
                Row(manual, Note("仅限授权下载使用。更换网卡或地址后，原密码将被清除。", Muted));
                void PasswordState()
                {
                    passwordNote.Text = "PLC 访问密码（可选）    " + (password.TextLength > 0 ? "待保存新密码" :
                        removing ? "保存后清除" : plc.PasswordBlob.Length > 0 ? "已加密，目标不变时留空保留" : "未设置");
                    forget.Enabled = password.TextLength > 0 || (plc.PasswordBlob.Length > 0 && !removing);
                }
                password.TextChanged += (s, e) => { if (password.TextLength > 0) removing = false; PasswordState(); };
                forget.Click += (s, e) => {
                    removing = plc.PasswordBlob.Length > 0;
                    password.Clear();
                    password.ClearUndo();
                    PasswordState();
                };
                PasswordState();
                var error = Note("", Warning);
                error.MaximumSize = new Size(650, 0);
                Row(manual, error);
                accept.Click += (s, e) => {
                    try
                    {
                        Apply();
                        parent.DialogResult = DialogResult.OK;
                    }
                    catch (Exception ex) { error.Text = ex.Message; scroll.ScrollControlIntoView(error); }
                };
                LoadCards(plc.Adapter, plc.Number);
                Clear(true);
                Station filled = null;
                ip.TextChanged += (s, e) => { filled = null; error.Text = ""; };
                mac.TextChanged += (s, e) => { filled = null; error.Text = ""; };
                cards.SelectedIndexChanged += (s, e) => {
                    if (updating) return;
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
            }

            // Work on a copy so validation failures and cancellation leave the row untouched.
            private void Apply()
            {
                var next = plc.Copy();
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
                Policy Target(PlcInfo row)
                {
                    var target = new Policy { Project = project.Project };
                    target.SetPlcs(new[] { row }, row.Name);
                    return target;
                }
                var draft = Target(next);
                if (removing || !PlcPassword.SameTarget(Target(plc), draft)) next.PasswordBlob = "";
                draft.Validate();
                if (password.TextLength > 0) next.PasswordBlob = PlcPassword.Seal(draft, password.Text);
                plc.Adapter = next.Adapter;
                plc.Number = next.Number;
                plc.IP = next.IP;
                plc.Mac = next.Mac;
                plc.PasswordBlob = next.PasswordBlob;
            }

            private string Conflict(string address, string hardware)
            {
                var other = project.Items.FirstOrDefault(p => p != plc && p.IP.Length > 0 &&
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

            // Only a completed snapshot of this exact interface may be reused. Never carry over a selection.
            private void Clear(bool reuse = false)
            {
                devices.Items.Clear();
                empty.Visible = true;
                select.Enabled = false;
                UpdateButtons();
                if (reuse && SavedPlc() && cache.Source != null)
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
                accept.Enabled = cards.Enabled = !busy;
                refresh.Enabled = !busy && SavedPlc();
                search.Enabled = refresh.Enabled && Card != null;
            }

            private void LoadCards(string name, int number)
            {
                updating = true;
                cards.Items.Clear();
                cards.Items.AddRange(cache.Cards);
                if (name.Length > 0)
                {
                    var saved = cache.Cards.FirstOrDefault(n => n.Matches(name, number));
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
                if (busy || !SavedPlc() || (scan && Card == null)) return;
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
                        LoadCards(card?.Name ?? "", card?.Number ?? 1);
                        UpdateButtons();
                        if (card != null && data.Cards.Count(n => n.Matches(card.Name, card.Number)) != 1)
                            Say("当前网卡未找到或不唯一，原设置已保留。请核对后重新选择。", true);
                        else Say(data.Cards.Length == 0 ? "博图未返回可用 PN/IE 网卡。" :
                            $"已读取 {data.Cards.Length} 个接口。选好网卡即可搜索。");
                        return;
                    }
                    cache.Stations = data.Stations;
                    if (!cache.Cards.Any(n => n.Matches(card.Name, card.Number)))
                        cache.Cards = cache.Cards.Concat(new[] { card }).ToArray();
                    cache.Source = card;
                    cache.Time = DateTime.Now.ToString("HH:mm:ss");
                    ShowStations();
                }
                try
                {
                    var worker = new Thread(() => {
                        NetworkResult data = null;
                        string error = null;
                        try
                        {
                            var args = new[] { scan ? "search" : "adapters", "--plc", plcName };
                            data = query(new Request(args, scan ? card : null), revision);
                        }
                        catch (Exception ex) { error = ex.Message; }
                        try { parent.BeginInvoke((Action)(() => Complete(data, error))); }
                        catch (InvalidOperationException) { /* The panel has closed. */ }
                    }) { IsBackground = true };
                    worker.SetApartmentState(ApartmentState.STA);
                    worker.Start();
                }
                catch (Exception ex) { Complete(null, ex.Message); }
            }
        }
    }
}
