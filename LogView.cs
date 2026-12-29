using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using static OpennessDesk.Appearance;

namespace OpennessDesk
{
    internal static class LogView
    {
        private const int Limit = 500;

        internal sealed class Entry
        {
            internal string Time, Action, Result, Detail, Text;
        }

        private static string Title(string key)
        {
            switch (key)
            {
                case "settings": return "权限设置";
                case "plcs": return "读取 PLC 列表";
                case "connect": return "连接博图";
                case "detach": return "断开博图";
                case "saved": return "保存工程";
                case "adapters": return "读取网卡";
                case "instances": return "读取仿真实例";
                case "search": return "搜索 PLC";
                case "probe": return "核对设备";
                case "apply": return "导入并保存原工程";
                case "cleanup": return "原工程清理";
                case "web-status": return "读取 CPU 状态";
                case "web-run": return "启动 CPU";
                case "web-stop": return "停止 CPU";
                case "web-browse": return "浏览在线符号";
                case "web-diagnostics": return "读取诊断缓冲区";
                case "web-read": return "读取在线变量";
                case "web-watch": return "监视在线变量";
                case "web-write": return "写入在线变量";
                case "hw-export": return "导出硬件属性";
                case "hw-read": return "读取硬件属性";
                case "hw-write": return "写入硬件属性";
                case "pwm-apply": return "硬件组态预检";
                case "pwm-status": return "读取 PWM 硬件";
                case "pwm-preview": return "预览 PWM 差异";
                case "pwm-verify": return "副本核验 PWM";
                case "import": return "直接导入";
                case "delete": return "直接删除";
                case "references": return "读取交叉引用";
                case "compile-only": return "按范围编译";
                case "sim-stop": return "停止仿真 CPU";
                default: return Policy.V11Actions.FirstOrDefault(a => a.Key == key)?.Title ?? key;
            }
        }

        internal static Entry Parse(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            var fields = line.TrimStart('\uFEFF').TrimEnd('\r', '\n').Split(new[] { '\t' }, 3);
            if (fields.Length != 3 || string.IsNullOrWhiteSpace(fields[1]) ||
                !DateTimeOffset.TryParse(fields[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp)) return null;

            string key = fields[1].Trim();
            string detail = fields[2].Trim();
            string result;
            switch (detail.Split(new[] { ' ' }, 2)[0].ToLowerInvariant())
            {
                case "requested": result = "已请求"; break;
                case "ask=opening": result = "准备确认"; break;
                case "ask=shown": result = "等待确认"; break;
                case "confirmed": result = "人工确认"; break;
                case "allowed": result = "直接授权"; break;
                case "refused":
                case "denied": result = "已拒绝"; break;
                case "aborted": result = "已中止"; break;
                case "failed": result = "失败"; break;
                case "completed": result = "已完成"; break;
                case "submitting": result = "提交下载"; break;
                case "attached": result = "连接已释放"; break;
                case "verified": result = "已核对"; break;
                case "project": result = "工程状态"; break;
                case "retire": result = key == "cleanup" && detail.StartsWith("retire scope=Original ", StringComparison.Ordinal)
                    ? "原工程清理" : "副本块退役"; break;
                case "copy": result = "试验副本"; break;
                case "saved":
                    result = "已保存";
                    // Older settings entries contain a revision token with no user-facing meaning.
                    if (key == "settings")
                        detail = detail.IndexOf(".ap21 / ", StringComparison.OrdinalIgnoreCase) < 0
                            ? "已保存权限设置" : detail.Substring(6).Replace("=Allow", "=直接授权")
                                .Replace("=Ask", "=每次确认").Replace("=Deny", "=禁止");
                    break;
                default:
                    if (key == "saved") result = "已保存";
                    else if (key == "archive" || key == "export") result = "输出文件";
                    else if (detail.StartsWith("CPUActual=", StringComparison.Ordinal)) result = "CPU 状态";
                    else if (detail.StartsWith("TIA=", StringComparison.Ordinal)) result = "下载结果";
                    else if (detail.StartsWith("select ", StringComparison.Ordinal) || detail == "no startup") result = "下载回调";
                    else result = "记录";
                    break;
            }
            string time = stamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            string title = Title(key);
            return new Entry {
                Time = time, Action = title, Result = result, Detail = detail,
                Text = $"{time}    {title}（{key}）    {result}\r\n{detail}"
            };
        }

        // Read a bounded tail, walking backwards from the last complete UTF-8 record.
        // A concurrent append may end between bytes of a character or before the newline.
        internal static Entry[] Recent(Stream input)
        {
            long length = input.Length;
            var bytes = new byte[(int)Math.Min(length, 4 * 1024 * 1024)];
            long offset = length - bytes.Length;
            input.Position = offset;
            int count = 0;
            while (count < bytes.Length)
            {
                int n = input.Read(bytes, count, bytes.Length - count);
                if (n == 0) break;
                count += n;
            }
            var entries = new List<Entry>();
            int end = -1;
            for (int i = count - 1; i >= -1 && entries.Count < Limit; i--)
            {
                if (i < 0 ? offset != 0 : bytes[i] != '\n') continue;
                if (end > i + 1)
                {
                    var entry = Parse(Encoding.UTF8.GetString(bytes, i + 1, end - i - 1));
                    if (entry != null) entries.Add(entry);
                }
                end = i;
            }
            return entries.ToArray();
        }

        internal static void Add(TabControl tabs)
        {
            var page = new TabPage("操作日志") {
                BackColor = Canvas, ForeColor = Ink, AutoScroll = true, AutoScrollMinSize = new Size(440, 400)
            };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 68));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 32));
            page.Controls.Add(layout);
            var controls = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0, 0, 0, 10) };
            var operation = new Selector { Width = 142, AccessibleName = "按操作筛选" };
            var outcome = new Selector { Width = 116, AccessibleName = "按结果筛选" };
            var search = new TextBox { AccessibleName = "搜索时间、操作或详情" };
            var searchBox = Inset(search);
            searchBox.Dock = DockStyle.None;
            searchBox.AutoSize = false;
            searchBox.Height = 35;
            var clear = Command("清空筛选");
            var refresh = Command("刷新", Accent);
            controls.Controls.AddRange(new Control[] {
                operation, outcome, new Label { Text = "搜索", AutoSize = true, Anchor = AnchorStyles.Left },
                searchBox, clear, refresh
            });
            foreach (Control filter in controls.Controls)
                filter.Margin = new Padding(0, 2, filter == refresh ? 0 : 9, 2);
            controls.SizeChanged += (s, e) => {
                int width = controls.ClientSize.Width - controls.Controls.Cast<Control>().Where(c => c != searchBox)
                    .Sum(c => c.Width + c.Margin.Horizontal) - searchBox.Margin.Horizontal;
                if (width < 100) width += clear.Width + refresh.Width + clear.Margin.Horizontal;
                searchBox.Width = Math.Max(100, width);
            };
            layout.Controls.Add(controls, 0, 0);
            var list = new ListView {
                Dock = DockStyle.Fill, View = View.Details, HeaderStyle = ColumnHeaderStyle.Nonclickable,
                FullRowSelect = true, MultiSelect = false, HideSelection = false,
                ForeColor = Ink, AccessibleName = "最近操作，最新记录在前"
            };
            foreach (var name in new[] { "本地时间", "操作", "结果", "摘要" }) list.Columns.Add(name);
            void ResizeColumns()
            {
                int WidthFor(string value) => TextRenderer.MeasureText(value, list.Font).Width + 14;
                list.Columns[0].Width = WidthFor("2000-00-00 00:00:00");
                list.Columns[1].Width = WidthFor("硬件和软件下载");
                list.Columns[2].Width = WidthFor("连接已释放");
                list.Columns[3].Width = Math.Max(115, list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth -
                    list.Columns[0].Width - list.Columns[1].Width - list.Columns[2].Width - 4);
            }
            list.SizeChanged += (s, e) => ResizeColumns();
            list.FontChanged += (s, e) => ResizeColumns();
            var empty = StyleList(list, "暂无操作记录");
            layout.Controls.Add(Inset(list, true), 0, 1);
            var footer = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 7, 0, 7) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var status = new Label { AutoSize = true, ForeColor = Muted, Anchor = AnchorStyles.Left, UseMnemonic = false };
            var copy = Command("复制所选");
            copy.Enabled = false;
            footer.Controls.Add(status);
            footer.Controls.Add(copy);
            layout.Controls.Add(footer, 0, 2);
            var details = new TextBox {
                Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, WordWrap = true,
                ScrollBars = ScrollBars.Vertical, ForeColor = Ink, AccessibleName = "完整操作详情"
            };
            var detailFrame = Inset(details, true);
            detailFrame.Margin = new Padding(0, 0, 0, 14);
            layout.Controls.Add(detailFrame, 0, 3);

            var entries = new Entry[0];
            bool rebuilding = false;
            Entry Selected() => list.SelectedItems.Count == 0 ? null : (Entry)list.SelectedItems[0].Tag;
            void ShowDetails()
            {
                if (rebuilding) return;
                var entry = Selected();
                string text = entry?.Text ?? "";
                if (details.Text != text) details.Text = text;
                copy.Enabled = entry != null;
            }
            void Filter()
            {
                if (rebuilding) return;
                string previous = Selected()?.Text;
                string query = search.Text.Trim();
                ListViewItem keep = null;
                rebuilding = true;
                list.BeginUpdate();
                try
                {
                    list.Items.Clear();
                    foreach (var entry in entries)
                    {
                        if ((operation.SelectedIndex > 0 && operation.Text != entry.Action) ||
                            (outcome.SelectedIndex > 0 && outcome.Text != entry.Result) ||
                            entry.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        var preview = entry.Detail.Length > 120 ? entry.Detail.Substring(0, 120) + "…" : entry.Detail;
                        var row = new ListViewItem(new[] { entry.Time, entry.Action, entry.Result, preview }) {
                            Tag = entry, UseItemStyleForSubItems = false
                        };
                        row.SubItems[2].ForeColor = entry.Result == "失败" || entry.Result == "已中止" || entry.Result == "已拒绝"
                            ? Warning : Accent;
                        list.Items.Add(row);
                        if (entry.Text == previous) keep = row;
                    }
                }
                finally { list.EndUpdate(); rebuilding = false; }
                if (list.Items.Count != 0)
                {
                    var selected = keep ?? list.Items[0];
                    selected.Selected = true;
                    selected.Focused = true;
                    selected.EnsureVisible();
                }
                ShowDetails();
                empty.Visible = list.Items.Count == 0;
                empty.Text = entries.Length == 0 ? "暂无操作记录" : "没有匹配的操作记录";
                status.ForeColor = Muted;
                status.Text = entries.Length == 0 ? "暂无完整操作记录" :
                    $"最近 {entries.Length} 条，匹配 {list.Items.Count} 条    ·    自动刷新    ·    详情可能包含本机路径与设备信息";
            }
            void SetOptions(ComboBox box, string all, IEnumerable<string> values)
            {
                string previous = box.Text;
                box.Items.Clear();
                box.Items.Add(all);
                foreach (string value in values.Distinct().OrderBy(v => v)) box.Items.Add(value);
                box.SelectedIndex = Math.Max(0, box.Items.IndexOf(previous));
            }

            string file = Path.Combine(Desktop.Home, "history.tsv");
            long length = -1;
            DateTime modified = DateTime.MinValue;
            void Load(bool force)
            {
                try
                {
                    var info = new FileInfo(file);
                    long size = info.Exists ? info.Length : 0;
                    var time = info.LastWriteTimeUtc;
                    if (!force && size == length && time == modified) return;
                    if (size == 0) entries = new Entry[0];
                    else
                    {
                        using (var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                            entries = Recent(stream);
                    }
                    length = size;
                    modified = time;
                    rebuilding = true;
                    try
                    {
                        SetOptions(operation, "全部操作", entries.Select(r => r.Action));
                        SetOptions(outcome, "全部结果", entries.Select(r => r.Result));
                    }
                    finally { rebuilding = false; }
                    Filter();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    length = -1;
                    status.ForeColor = Warning;
                    status.Text = "暂时无法读取操作日志，稍后将重试。";
                }
            }

            list.SelectedIndexChanged += (s, e) => ShowDetails();
            operation.SelectedIndexChanged += (s, e) => Filter();
            outcome.SelectedIndexChanged += (s, e) => Filter();
            search.TextChanged += (s, e) => Filter();
            clear.Click += (s, e) => {
                rebuilding = true;
                search.Clear();
                if (operation.Items.Count > 0) operation.SelectedIndex = 0;
                if (outcome.Items.Count > 0) outcome.SelectedIndex = 0;
                rebuilding = false;
                Filter();
            };
            refresh.Click += (s, e) => Load(true);
            copy.Click += (s, e) => {
                if (details.TextLength == 0) return;
                try { Clipboard.SetText(details.SelectionLength > 0 ? details.SelectedText : details.Text); }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    status.ForeColor = Warning;
                    status.Text = "剪贴板正忙，请稍后重试。";
                }
            };
            list.KeyDown += (s, e) => {
                if (e.KeyData != (Keys.Control | Keys.C)) return;
                copy.PerformClick();
                e.SuppressKeyPress = true;
            };
            var timer = new Timer { Interval = 2000 };
            bool Active() => page.Visible && tabs.SelectedTab == page;
            page.VisibleChanged += (s, e) => {
                timer.Enabled = Active();
                if (timer.Enabled) Load(false);
            };
            timer.Tick += (s, e) => { if (Active()) Load(false); };
            page.Disposed += (s, e) => timer.Dispose();
            tabs.TabPages.Add(page);
        }
    }
}
