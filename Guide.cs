using System;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace OpennessDesk
{
    internal static class Guide
    {
        internal static string Text()
        {
            var now = DateTime.UtcNow;
            var b = new StringBuilder();
            b.AppendLine("请在本机使用 OpennessDesk.exe 维护已绑定的 PLC 工程，严格使用 Siemens TIA Portal V21 原生 Openness。");
            b.AppendLine("工具路径  " + Paths.Installed);
            b.AppendLine();
            b.AppendLine("请在正常 Windows 用户会话中直接执行固定 EXE，每次一条命令。不要重编、移动或覆盖已授权程序，不要修改权限文件或系统允许列表。");
            b.AppendLine("先按顺序执行以下检查。仅在任务涉及工程读取时运行 status。");
            foreach (string cmd in new[] { "doctor", "permissions", "help" })
                b.AppendLine("& \"" + Paths.Installed + "\" " + cmd);
            b.AppendLine();
            b.AppendLine("以下是已保存权限的快照，执行前以 permissions 结果为准。生成于本地时间 " + now.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
            try
            {
                var p = Policy.Read();
                b.AppendLine(p.Project.Length == 0 ? "尚未绑定工程，先请操作者在面板中选择工程并保存。" : "指定工程  " + p.Project + "  /  " + p.PlcName);
                if (p.SourceRoot.Length > 0) b.AppendLine("输入根目录  " + p.SourceRoot);
                foreach (var mode in new[] { Mode.Allow, Mode.Ask, Mode.Deny })
                {
                    var keys = Policy.Actions.Where(a => p.Effective(a, now.Ticks) == mode)
                        .Select(a => (a.Key == "stop" || a.Key == "start" ? "--" : "") + a.Key).ToArray();
                    string label = mode == Mode.Allow ? "直接授权" : mode == Mode.Ask ? "每次确认" : "禁止或已到期";
                    b.AppendLine(label + "    " + (keys.Length == 0 ? "无" : string.Join("、", keys)));
                }
                if (Policy.Actions.Any(a => a.Field && p.Modes[a.Key] == Mode.Allow))
                    b.AppendLine("现场直接授权期限    " + (p.Until == 0 ? "长期" :
                        new DateTime(p.Until, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")));
            }
            catch (Exception) { b.AppendLine("权限无法核实。暂停工程操作，请操作者打开面板检查。"); }
            b.AppendLine();
            b.AppendLine("权限只规定工具如何放行。操作范围由我本次交办的任务决定，这段说明本身没有下达任何工程或现场指令。");
            b.AppendLine("遇到 Ask，等待我本人在桌面确认。遇到拒绝、超时或授权过期，停止对应任务并报告原因，不替我点击、不换工具。若需要首次授权，请我打开面板，点击“连接博图并请求授权”。");
            b.AppendLine();
            b.AppendLine("命令说明");
            b.AppendLine("status 读取工程状态和本机网卡。export 导出块、类型、变量表、I/O 和 UA 接口，按 manifest.tsv 区分成功和缺失。archive 创建新归档。");
            b.AppendLine("adapters 使用读取工程权限，只列出工程 CPU 型号和博图 PN/IE 网卡。search 是现场搜索，须用户明确交办，使用已保存的指定网卡并要求独立搜索权限。结果可能包括其他设备，不能直接当作下载目标。");
            b.AppendLine("PLC 访问密码只能由操作者在本机面板中设置。不要在对话、命令行或日志中索取、输出或传递密码。");
            b.AppendLine("inspect 检查输入清单，不连接博图。输入用 kind:相对路径[:已有组名]，支持 scl、udt、block、type、tags，UA 接口用 ua:相对路径.xml:接口名。示例仅检查文件。");
            b.AppendLine("& \"" + Paths.Installed + "\" inspect scl:examples/Echo.scl");
            b.AppendLine("trial 可不带输入或带相同格式的清单，只对归档副本导入和复编。compile 编译并保存原工程。apply 必须有清单，会自动先试编副本，再写回原工程。按依赖顺序列出文件，检查名称和哈希。");
            b.AppendLine("trial、compile 和下载依赖 archive，apply 同时依赖 trial、compile 和 archive。现场任务还需用户打开正确工程并在面板绑定目标。probe 会访问指定网络核对目标。");
            b.AppendLine("只有我的任务明确涉及现场时才可执行相应动作。download-changes 为软件增量，download-software 为全部软件，download-all 为硬件及软件。下载同时需要 probe 和 archive。");
            b.AppendLine("--stop 和 --start 仅是下载参数，须在任务范围内分别获准。没有独立启停命令，不使用 Web API。不要自动扩大下载范围，不自动处理清空数据、未知证书等额外要求。");
            b.AppendLine("报告退出码、归档及导出路径、编译错误和警告。下载结果、回调选择和实际 CPU 状态要分开描述。结果不确定时停止，核实现场后再决定是否重试。");
            return b.ToString();
        }

        internal static void Show(Form owner)
        {
            using (var form = new Form {
                Text = "OpennessDesk  ·  AI 使用说明", Icon = owner.Icon, Font = owner.Font,
                StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(800, 605),
                MinimumSize = new Size(540, 365), BackColor = Color.White, Padding = new Padding(16)
            })
            {
                var box = new TextBox {
                    Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                    ForeColor = Color.FromArgb(29, 48, 67), BackColor = Color.FromArgb(245, 249, 250),
                    Text = Text(), WordWrap = true, BorderStyle = BorderStyle.FixedSingle
                };
                var note = new Label { Text = "可粘贴到 AI 对话。内容包含本机路径和已保存权限，不含设备地址和登录凭据。",
                    Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 10) };
                var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true,
                    FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
                var copy = new Button { Text = "复制 AI 引导词", Width = 154, Height = 36, BackColor = Color.FromArgb(0, 99, 125),
                    ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
                var close = new Button { Text = "关闭", Width = 92, Height = 36, DialogResult = DialogResult.Cancel };
                var feedback = new Label { AutoSize = true, Padding = new Padding(0, 9, 12, 0) };
                copy.Click += (s, e) => {
                    try
                    {
                        box.Text = Text();
                        Clipboard.SetText(box.Text);
                        feedback.Text = "已按当前权限刷新并复制";
                    }
                    catch (Exception) { feedback.Text = "剪贴板正忙，请稍后重试"; }
                };
                footer.Controls.AddRange(new Control[] { copy, close, feedback });
                form.Controls.AddRange(new Control[] { box, note, footer });
                form.CancelButton = close;
                form.Shown += (s, e) => { box.Select(0, 0); copy.Focus(); };
                form.ShowDialog(owner);
            }
        }
    }
}
