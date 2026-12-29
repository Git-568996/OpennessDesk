using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using static OpennessDesk.Appearance;

namespace OpennessDesk
{
    internal static partial class Panel
    {
        private sealed class ProjectPicker
        {
            private readonly Form owner;
            private readonly Policy policy;
            private readonly Func<string, PlcInfo[]> listPlcs;
            private readonly TextBox path = new TextBox { AccessibleName = "TIA Portal V21 工程", ForeColor = Ink };
            private readonly Button browse = Button("选择工程…", Accent);
            private readonly Button refresh = Button("刷新 PLC");
            private readonly ComboBox selector = new Selector { AccessibleName = "默认 PLC", Dock = DockStyle.Top };
            private readonly TextBox cpu = new TextBox {
                AccessibleName = "CPU TypeIdentifier", ReadOnly = true, BackColor = Color.White, ForeColor = Ink
            };
            private readonly Label message = Note("", Muted);
            private int generation;
            private bool updating, busy;
            private PlcInfo[] pending;
            private string preferred;

            internal string Project
            {
                get
                {
                    string value = path.Text.Trim();
                    // The same Windows file must not become a different authorization scope
                    // just because a picker or a paste changed the letter case.
                    return string.Equals(value, policy.Project, StringComparison.OrdinalIgnoreCase) ? policy.Project : value;
                }
            }
            internal bool Reading => busy;
            internal PlcInfo Selected => selector.SelectedItem as PlcInfo;
            internal PlcInfo[] Items { get; private set; } = Array.Empty<PlcInfo>();
            internal event EventHandler Changed;
            internal event Action ReadFinished;

            internal ProjectPicker(Form owner, TableLayoutPanel page, Policy policy, Func<string, PlcInfo[]> listPlcs)
            {
                this.owner = owner;
                this.policy = policy;
                this.listPlcs = listPlcs;
                var group = Group(page);
                Row(group, Note(path.AccessibleName, Ink, true));
                Row(group, Inset(path), browse);
                Row(group, Note("选择工程后自动读取 PLC 列表。手动输入路径后按回车或点击“刷新 PLC”。", Muted));
                Rule(group);
                Row(group, Note("默认 PLC", Ink, true));
                Row(group, selector, refresh);
                Row(group, message);
                message.MaximumSize = new Size(600, 0);
                Row(group, Note("CPU TypeIdentifier（从工程读取）", Ink, true));
                Row(group, Inset(cpu));

                selector.SelectedIndexChanged += (s, e) => { if (!updating) Notify(); };
                path.TextChanged += (s, e) => {
                    if (updating) return;
                    pending = null;
                    preferred = null;
                    Populate(Array.Empty<PlcInfo>(), null, "请选择工程或刷新 PLC。");
                };
                path.KeyDown += (s, e) => {
                    if (e.KeyCode != Keys.Enter) return;
                    e.SuppressKeyPress = true;
                    Read();
                };
                refresh.Click += (s, e) => Read();
                browse.Click += (s, e) => {
                    using (var dialog = new OpenFileDialog {
                        Title = "选择工程并读取 PLC 列表", Filter = "TIA Portal V21 工程 (*.ap21)|*.ap21",
                        CheckFileExists = true, RestoreDirectory = true, Multiselect = false
                    })
                    {
                        if (dialog.ShowDialog(owner) != DialogResult.OK) return;
                        path.Text = dialog.FileName;
                        Read();
                    }
                };
            }

            private void UpdateControls()
            {
                path.Enabled = browse.Enabled = !busy;
                refresh.Enabled = path.Enabled && Project.Length > 0;
                selector.Enabled = path.Enabled && Items.Length > 0;
            }

            private void Notify()
            {
                cpu.Text = Selected?.CpuType ?? "";
                if (Items.Length > 0)
                    message.Text = $"{Path.GetFileName(Project)}    ·    {Items.Length} 台 PLC。" +
                        (Selected == null ? "请选择默认 PLC。" : "副本仿真下载须显式指定 PLC。");
                Changed?.Invoke(this, EventArgs.Empty);
            }

            private void Populate(PlcInfo[] items, string preferred, string hint = "", bool error = false)
            {
                generation++;
                updating = true;
                Items = items;
                selector.BeginUpdate();
                try
                {
                    selector.Items.Clear();
                    selector.Items.AddRange(items);
                    selector.SelectedIndex = items.Length == 1 ? 0 : Array.FindIndex(items, item => item.Name == preferred);
                }
                finally { selector.EndUpdate(); updating = false; }
                message.ForeColor = error ? Warning : Muted;
                message.Text = hint;
                UpdateControls();
                Notify();
            }

            internal void Reload(string suggestion = "")
            {
                pending = null;
                preferred = null;
                updating = true;
                path.Text = policy.Project.Length == 0 ? suggestion : policy.Project;
                updating = busy = false;
                Populate(policy.Project.Length == 0 ? Array.Empty<PlcInfo>() : policy.Plcs.Select(x => x.Copy()).ToArray(),
                    policy.PlcName, "请选择工程或刷新 PLC。");
            }

            private void Read()
            {
                if (busy || Project.Length == 0) return;
                string file = Project;
                bool saved = string.Equals(file, policy.Project, StringComparison.OrdinalIgnoreCase);
                // A failed refresh invalidates the visible list, but a retry on this path must
                // preserve draft addresses and password removals, not restore the saved ones.
                if (pending == null)
                {
                    pending = Items.Length > 0 ? Items : saved ? policy.Plcs : Array.Empty<PlcInfo>();
                    preferred = Selected?.Name ?? (saved ? policy.PlcName : null);
                }
                busy = true;
                Populate(Array.Empty<PlcInfo>(), null, "正在读取工程，请留意博图的授权提示…");
                int snapshot = generation;
                void Complete(PlcInfo[] result, string error)
                {
                    // TIA may have granted access even if listing failed or the draft was reset.
                    ReadFinished?.Invoke();
                    if (snapshot != generation || file != Project) return;
                    busy = false;
                    if (error != null)
                    {
                        Populate(Array.Empty<PlcInfo>(), null, "读取失败，请核对后刷新。" + error, true);
                        return;
                    }
                    // Carry both credentials only with an unchanged project, PLC and CPU.
                    // A newly discovered PLC cannot supply a previous address or secret.
                    var previous = pending.ToDictionary(x => x.Name, StringComparer.Ordinal);
                    var items = result.Select(x => previous.TryGetValue(x.Name, out var p) &&
                        p.CpuType == x.CpuType ? p.Copy() : new PlcInfo(x.Name, x.CpuType)).ToArray();
                    pending = null;
                    Populate(items, preferred);
                }
                try
                {
                    var worker = new Thread(() => {
                        PlcInfo[] result = null;
                        string error = null;
                        try
                        {
                            result = listPlcs(file);
                            Policy.CheckNames(result);
                            if (result.Any(x => string.IsNullOrWhiteSpace(x.CpuType)))
                                throw new InvalidDataException("有 PLC 缺少工程 CPU 型号。");
                        }
                        catch (Exception ex) { error = ex.Message; }
                        try { owner.BeginInvoke((Action)(() => Complete(result, error))); }
                        catch (InvalidOperationException) { /* The settings window has closed. */ }
                    });
                    worker.SetApartmentState(ApartmentState.STA);
                    worker.Start();
                }
                catch (Exception ex) { Complete(null, ex.Message); }
            }
        }
    }
}
