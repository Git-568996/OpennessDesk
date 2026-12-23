using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace OpennessDesk
{
    internal static partial class Panel
    {
        private sealed class DevicePicker
        {
            private readonly ComboBox cards = new ComboBox {
                DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top,
                AccessibleName = "PN/IE 网卡", DropDownWidth = 600
            };
            private readonly ListView devices = new ListView {
                View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
                Dock = DockStyle.Top, Height = 155, AccessibleName = "可访问设备", ShowItemToolTips = true
            };
            private readonly Label message = Note("", Muted);
            private readonly Label model = Note("读取网卡时同时显示工程 CPU 型号。", Muted);
            private readonly Button refresh = Button("刷新网卡");
            private readonly Button search = Button("搜索 PLC", Accent);
            private readonly Button select = Button("填入所选地址");
            private readonly Button useType = Button("填入工程型号");
            private readonly Policy policy;
            private readonly TextBox ip, mac;
            private readonly Form parent;
            private readonly Func<string, string, NetworkResult> query;
            private readonly Func<bool> dirty, projectMatches;
            private string cpuType = "";
            private int generation;
            private bool busy;
            private Station[] stations = new Station[0];

            internal string Adapter => (cards.SelectedItem as NetworkCard)?.Name ?? "";
            internal int Number => (cards.SelectedItem as NetworkCard)?.Number ?? 1;
            internal event EventHandler SelectedChanged;

            internal DevicePicker(Form parent, TableLayoutPanel page, Policy policy, ComboBox permission,
                TextBox ip, TextBox mac, TextBox cpu, Func<string, string, NetworkResult> query,
                Func<bool> dirty, Func<bool> projectMatches)
            {
                this.parent = parent;
                this.policy = policy;
                this.ip = ip;
                this.mac = mac;
                this.query = query;
                this.dirty = dirty;
                this.projectMatches = projectMatches;

                Row(page, Note("PN/IE 网卡", Ink, true));
                Row(page, cards, refresh);
                Row(page, model, useType);
                var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = false };
                bar.Controls.Add(Note("搜索权限", Ink, true));
                bar.Controls.Add(permission);
                bar.Controls.Add(Note("直接授权的期限在“现场权限”页设置。", Muted));
                Row(page, bar, search);
                message.MaximumSize = new Size(560, 0);
                Row(page, message, select);
                devices.Columns.Add("设备名称", 204);
                devices.Columns.Add("设备系列", 151);
                devices.Columns.Add("地址", 160);
                devices.Columns.Add("MAC", 164);
                devices.Resize += (s, e) => devices.Columns[0].Width = Math.Max(150, devices.ClientSize.Width - 498);
                Row(page, devices);
                Row(page, Note("搜索结果可能包含其他站点。请核对地址和设备铭牌，填入后需保存才会生效。", Muted));
                var targets = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4 };
                foreach (var width in new[] { 80, 0, 98, 0 })
                    targets.ColumnStyles.Add(width == 0 ? new ColumnStyle(SizeType.Percent, 50) : new ColumnStyle(SizeType.Absolute, width));
                ip.Dock = mac.Dock = DockStyle.Top;
                targets.Controls.Add(Note(ip.AccessibleName = "PLC IP", Ink));
                targets.Controls.Add(ip);
                targets.Controls.Add(Note(mac.AccessibleName = "PLC MAC", Ink));
                targets.Controls.Add(mac);
                Row(page, targets);
                useType.Enabled = select.Enabled = false;
                cards.SelectedIndexChanged += (s, e) => {
                    Clear();
                    SelectedChanged?.Invoke(this, EventArgs.Empty);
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
                    Say("已填入 IP 和 MAC，请核对后保存。未更改权限。");
                };
                useType.Click += (s, e) => {
                    if (cpuType.Length == 0) return;
                    string value = cpuType;
                    cpu.Text = value;
                    Say("已填入工程 CPU 型号，请在“项目设置”核对后保存。");
                };
            }

            private void Say(string text, bool warning = false)
            {
                message.Text = text;
                message.ForeColor = warning ? Warning : Muted;
            }

            private bool Describe(Station station)
            {
                string error = station.BlockReason(stations);
                select.Enabled = error.Length == 0;
                Say(select.Enabled ? "仅填入地址。设备系列不能代替工程 CPU 型号。" : error, !select.Enabled);
                return select.Enabled;
            }

            private void Clear()
            {
                generation++;
                stations = new Station[0];
                devices.Items.Clear();
                select.Enabled = false;
                Say(Adapter == "" ? "先刷新本机网卡。此操作不会搜索网络。" :
                    "选好网卡和搜索权限并保存后，点击“搜索 PLC”。");
            }

            internal void InvalidateProject()
            {
                cards.Items.Clear();
                cpuType = "";
                useType.Enabled = false;
                model.Text = "刷新网卡可读取工程 CPU 型号。";
                // Keep the saved interface visible until the user explicitly changes it.
                Reload();
            }

            internal void Reload()
            {
                Clear();
                if (policy.Adapter.Length == 0) { cards.SelectedIndex = -1; return; }
                var saved = cards.Items.Cast<NetworkCard>().FirstOrDefault(n => n.Matches(policy.Adapter, policy.Number));
                if (saved == null)
                {
                    saved = new NetworkCard(policy.Adapter, policy.Number);
                    cards.Items.Add(saved);
                }
                cards.SelectedItem = saved;
            }

            private void Start(bool scan)
            {
                if (busy) return;
                if (policy.Project.Length == 0 || !projectMatches())
                {
                    Say("请先保存工程、PLC 名称及 CPU 型号的修改。", true);
                    return;
                }
                if (scan && (dirty() || Adapter.Length == 0 || Adapter != policy.Adapter || Number != policy.Number))
                {
                    Say("请先选择网卡、设置搜索权限并保存。", true);
                    return;
                }
                var op = Policy.Actions.Single(a => a.Key == (scan ? "search" : "status"));
                if (policy.Effective(op, DateTime.UtcNow.Ticks) == Mode.Deny)
                {
                    Say(scan ? "搜索未授权或已到期，请调整搜索权限后保存。" : "请在“离线工程”允许读取工程并保存。", true);
                    return;
                }
                Clear();
                int snapshot = generation;
                string revision = policy.Revision;
                busy = true;
                cards.Enabled = search.Enabled = refresh.Enabled = useType.Enabled = false;
                Say(scan ? "正在所选网卡搜索，请留意确认窗口…" : "正在从博图读取本机 PN/IE 网卡…");
                void Complete(NetworkResult data, string error)
                {
                    busy = false;
                    cards.Enabled = search.Enabled = refresh.Enabled = true;
                    useType.Enabled = cpuType.Length != 0;
                    if (snapshot != generation || revision != policy.Revision || !projectMatches())
                    {
                        Say("设置已变化，已丢弃本次结果。", true);
                        return;
                    }
                    if (error != null) { Say(error, true); return; }
                    if (!scan)
                    {
                        string name = Adapter;
                        int number = Number;
                        cards.Items.Clear();
                        foreach (var c in data.Cards) cards.Items.Add(c);
                        var matches = data.Cards.Where(n => n.Matches(name, number)).ToArray();
                        cards.SelectedIndex = matches.Length == 1 ? cards.Items.IndexOf(matches[0]) : -1;
                        SelectedChanged?.Invoke(this, EventArgs.Empty);
                        cpuType = data.CpuType ?? "";
                        useType.Enabled = cpuType.Length != 0;
                        model.Text = "工程 CPU    " + cpuType;
                        Say(data.Cards.Length == 0 ? "博图未返回可用 PN/IE 网卡。" :
                            $"已读取 {data.Cards.Length} 个接口。请核对网卡名称和序号，选择后保存。");
                        return;
                    }
                    stations = data.Stations;
                    devices.BeginUpdate();
                    try
                    {
                        foreach (var d in stations)
                        {
                            var item = new ListViewItem(new[] { d.Name, d.Series, d.Address, d.Mac }
                                .Select(v => string.IsNullOrWhiteSpace(v) ? "未提供" : v).ToArray());
                            item.Tag = d;
                            item.ToolTipText = d.ToString();
                            devices.Items.Add(item);
                        }
                    }
                    finally { devices.EndUpdate(); }
                    Say($"{DateTime.Now:HH:mm:ss}    找到 {stations.Length} 个可访问设备。请选择并核实目标。");
                }
                try
                {
                    var worker = new Thread(() => {
                        NetworkResult data = null;
                        string error = null;
                        try { data = query(scan ? "search" : "adapters", revision); }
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
