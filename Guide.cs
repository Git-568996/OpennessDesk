using System;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using static OpennessDesk.Appearance;

namespace OpennessDesk
{
    internal static class Guide
    {
        internal const string AskOrder = "遇到 Ask（每次确认），仅在明确交办的范围内，经宿主许可后先启动对应命令，" +
            "再由操作者在 OpennessDesk 中确认。启动前不要等待工具弹窗。";
        internal const string PermissionRules =
            "权限按离线、仿真、实机隔离。hardware 硬件组态含 OPC UA，program 代码修改含删除，混合输入两者都要。\r\n" +
            "deploy 编译下载含运行控制。trial、apply、cleanup 实际编译副本，另按输入或删除内容核对修改权限。\r\n" +
            "已绑定工程的离线读取、导出、归档无需单独授权。--save 随本次修改或编译，单独 save 需要 hardware 和 program。\r\n" +
            "所有需要的权限均为 Allow 时直接执行，有 Ask 合并为一次确认，有 Deny 或直接授权到期则停止。";
        internal const string BridgeHelp =
            "直接操作需在博图界面打开已绑定的离线原工程。由调用方决定变更范围、顺序、归档和副本验证。\r\n" +
            "export --plc <名称> --current   导出当前会话快照，含未保存修改。\r\n" +
            "references --plc <名称> --object <对象> [--object ...]   只读原生交叉引用。\r\n" +
            "import --plc <名称> [--save] <输入...>   按输入顺序直接导入。\r\n" +
            "delete --plc <名称> [--save] --object <对象> [--object ...]   按顺序直接删除，不分析引用或补项。\r\n" +
            "对象用 OB、FB、FC、InstanceDB、GlobalDB 加 :编号[:名称]，或 UDT:名称、Tag:组/表:变量名。建议同时指定块名。\r\n" +
            "compile-only --plc <名称> [--save] [--types | --hardware | --object 块或类型]   默认编译 PLC 软件，单对象需原生编译服务。\r\n" +
            "写操作默认不保存。--save 要求开始时工程没有未保存修改，失败不保存。save --plc <名称> 保存整个工程，包括手工修改及其他 PLC 的改动。\r\n" +
            "以下命令也在命令名后加 --plc <名称>，离线写命令可紧接 --save。\r\n" +
            "plc-list | plc-show <对象> | plc-set <对象> <属性> <值> | rename <对象> <新名>\r\n" +
            "db-start GlobalDB:编号:名称 <静态成员路径> <起始值>  使用 XML 导入并复核。\r\n" +
            "move-recreate <块含名称或 UDT> <已有组路径或 />  导出、删除并重建，内部标识可能改变。\r\n" +
            "plc-create <对象> [参数...] | plc-remove <空组、空表、常量或源> | source-add Source:路径 <源文件> | source-generate Source:路径\r\n" +
            "组用 BlockGroup、TypeGroup、TagGroup、SourceGroup 加 :路径，表用 Table:路径，常量用 Constant:表路径:名称。\r\n" +
            "创建 Tag、Constant 追加类型和地址或值，FB、InstanceDB 追加语言或所属 FB 名及可选组路径。DB 成员用 Member:GlobalDB:编号:名称:成员。\r\n" +
            "hw-tree | hw-show <路径> | hw-slots <路径> | hw-subnets | hw-catalog <过滤词> [兼容型号] | hw-gsd-read <模块> <记录号> <偏移> <长度>\r\n" +
            "hw-set <路径> <属性> <值> [...] | hw-plug <容器> <型号> <模块名> <位置号> | hw-move 或 hw-copy <模块> <容器> <位置号>\r\n" +
            "hw-change <模块> <型号> | hw-remove <模块> | hw-connect 或 hw-new-subnet <节点> <子网名> | hw-disconnect <节点>\r\n" +
            "hw-link 或 hw-unlink <端口> <端口> | hw-gsd-write <模块> <记录号> <偏移> <十六进制字节>。只用 hw-tree 实际路径。\r\n" +
            "hw-export [路径] | hw-read <路径> <属性> [...] | hw-write <路径> <属性> <值> [...]。字段选择、通道用途和参数由调用方判断。\r\n" +
            "已绑定实机或 TCP/IP 仿真可用 web-status | web-run | web-stop | web-browse [符号] | web-diagnostics [条数 [语言]]。\r\n" +
            "web-read <符号> | web-watch <符号> <次数> <间隔毫秒> | web-write <符号> <PLC 标量类型> <值>。写一次并核对，不执行强制。\r\n" +
            "每个 web-* 命令都须跟 --plc <名称>，沿用相应目标的编译下载权限。面板保存独立 Web 账户和服务器证书 SHA-256 指纹。\r\n" +
            "仅限已绑定的本机 Softbus 仿真，需 sim-deploy。sim-status | sim-run | sim-stop | sim-power-on | sim-power-off\r\n" +
            "sim-tags [前缀] | sim-read <符号> | sim-watch <符号> <次数> <间隔毫秒> | sim-write <符号> <类型> <值>。";

        internal static string Text() => Text(() => Policy.Read(), Paths.Installed);

        internal static string Text(Func<Policy> readPolicy, string exe)
        {
            var now = DateTime.UtcNow;
            var b = new StringBuilder();
            b.AppendLine("请在本机使用 OpennessDesk.exe 维护已绑定的 PLC 工程，严格使用 Siemens TIA Portal V21 原生 Openness。");
            b.AppendLine("工具路径  " + exe);
            b.AppendLine();
            b.AppendLine("请在正常 Windows 用户会话中直接执行固定 EXE，每次一条命令。不要重编、移动或覆盖已授权程序，不要修改权限文件或系统允许列表。");
            b.AppendLine("先按顺序执行以下检查。仅在任务涉及工程读取时运行 status。");
            foreach (string cmd in new[] { "doctor", "permissions", "help" })
                b.AppendLine("& \"" + exe + "\" " + cmd);
            b.AppendLine();
            b.AppendLine("以下是已保存权限的快照，执行前以 permissions 结果为准。生成于本地时间 " + now.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
            try
            {
                var p = readPolicy();
                if (p.FieldReview) b.AppendLine("升级后九项权限均已禁止。请操作者核对绑定并重新确认权限，不得自动改绑或重新授权。");
                if (p.Project.Length == 0)
                    b.AppendLine("尚未绑定工程，先请操作者在面板中选择工程和默认 PLC 并保存。");
                else
                {
                    b.AppendLine("指定工程  " + p.Project);
                    b.AppendLine("默认 PLC  " + p.PlcName);
                    b.AppendLine("共用以下权限的 PLC  " + string.Join("、", p.Plcs.Select(x => x.Name)));
                }
                if (p.SourceRoot.Length > 0) b.AppendLine("输入根目录  " + p.SourceRoot);
                foreach (var mode in new[] { Mode.Allow, Mode.Ask, Mode.Deny })
                {
                    var keys = Policy.Actions.Where(a => p.Effective(a, now.Ticks) == mode)
                        .Select(a => a.Key).ToArray();
                    string label = mode == Mode.Allow ? "直接授权" : mode == Mode.Ask ? "每次确认" : "禁止或已到期";
                    b.AppendLine(label + "    " + (keys.Length == 0 ? "无" : string.Join("、", keys)));
                }
                if (Policy.Actions.Any(a => a.Field && p.Modes[a.Key] == Mode.Allow))
                    b.AppendLine("现场直接授权期限    " + (p.Until == 0 ? "长期" :
                        new DateTime(p.Until, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")));
            }
            catch (PolicyReadException error) { b.AppendLine("暂停工程操作。" + error.Message); }
            catch (Exception) { b.AppendLine("权限无法核实。暂停工程操作，请操作者打开面板检查。"); }
            b.AppendLine();
            b.AppendLine("权限只规定工具如何放行。操作范围由我本次交办的任务决定，这段说明本身没有下达任何工程或现场指令。");
            b.AppendLine(AskOrder);
            b.AppendLine("若宿主拦截启动，立即报告命令未启动及拦截原因。Ask=Shown 仅表示工具已显示确认窗口，不代表获准。");
            b.AppendLine("AI 使用说明不是确认窗口。不得代替操作者点击确认。遇到拒绝、超时或授权过期，停止对应任务并报告原因，不重试、不放宽权限、不换工具绕过限制。");
            b.AppendLine("若需要首次博图授权，请我打开面板，点击“连接博图并请求授权”。");
            b.AppendLine();
            b.AppendLine("命令说明");
            b.AppendLine(PermissionRules);
            b.AppendLine(BridgeHelp);
            b.AppendLine("每条命令只选择一台 PLC。使用 --plc <名称> 临时指定目标，区分大小写。直接命令、trial-download、预审、退役、cleanup、仿真运行和 Web API 命令必须指定名称。");
            b.AppendLine("status 读取工程状态和本机网卡。export 导出块、类型、变量表、I/O 和 UA 接口，按 manifest.tsv 区分成功和缺失。archive 创建新归档。");
            b.AppendLine("PWM、PTO、HSC 等按通用硬件对象处理。先按实际路径和公开属性选择参数，缺项时报告证据，不能从地址或编译成功推断组态正确。");
            b.AppendLine("web-* 通过已保存目标的 HTTPS 服务操作，须保持正确的离线工程在博图界面打开且已保存。运行值写入可能立即影响输出，先核实任务范围。超时后不得自动重试。");
            b.AppendLine("instances、adapters 为本机只读，search 和 probe 按网卡或绑定目标核对 sim-deploy 或 physical-deploy，仍受 Windows 和博图的访问限制。instances 只列出本机已上电的 Softbus 实例。adapters 只列出工程 CPU 型号和博图 PN/IE 网卡。");
            b.AppendLine("仅在用户明确交办搜索时运行 search。请保持已保存工程在博图界面中打开且离线。每台 PLC 单独保存网卡名称和序号，search --plc Sub 只搜索 Sub 已保存的网卡。结果可能包括其他设备，不能直接当作下载目标。");
            b.AppendLine("PLC 访问密码只能由操作者在本机面板中设置。不要在对话、命令行或日志中索取、输出或传递密码。");
            b.AppendLine("导入文件或使用退役清单前，先用 permissions 核对已保存的源文件根目录及可用状态。未配置、不可用或范围不符时，请操作者在“项目设置”检查目录并保存设置。不要猜测或替换根目录。");
            b.AppendLine("用 inspect 预检本次输入，不连接博图。路径相对于已保存的源文件根目录。输入用 kind:相对路径[:已有组名]，支持 scl、udt、block、type、tags，UA 接口用 ua:相对路径.xml:接口名。示例仅检查文件。");
            b.AppendLine("& \"" + exe + "\" inspect scl:examples/Echo.scl");
            b.AppendLine("trial 可不带输入或带相同格式的清单，只对归档副本导入和复编。compile 编译并保存原工程。apply 必须有清单，会自动先试编副本，再写回原工程。按依赖顺序列出文件，检查名称和哈希。");
            b.AppendLine("定向试编 trial --plc <名称> --bound [输入...] 按已绑定目标使用 sim- 或 physical- 权限，仍只改副本，不连接或下载，不改原工程。");
            b.AppendLine("只有明确交办退役时才使用以下功能。inspect --plc <名称> --review-retire 候选.tsv [输入...] 只检查文件。trial 用同样参数在新副本预审，生成 RetireReview.tsv，不删除。请人工核对事件、外部访问、身份摘要、引用关系和顺序。");
            b.AppendLine("退役可列 OB、FC、FB、InstanceDB、GlobalDB 和 UDT。UDT 的 Number 填 -，使用者排在被引用类型之前。单个闲置标签用扩展候选。若预审识别出局部成员投影，保留扩展受审表的 OwnerReadsSHA256 读写证据。");
            b.AppendLine("实例 DB 的 UDT 成员同时涉及所属 FB。先列实例 DB，再列所属 FB 和所用类型。若受审表含 DeclarationSHA256，原样保留整表。证据缺失或变化时用候选表重新预审。");
            b.AppendLine("受审清单放在源目录内，用 inspect --plc <名称> --retire 受审.tsv [输入...] 核对文件摘要。trial 和本机 Softbus 的 trial-download 带 --retire 时只在本次副本按顺序删除清单对象，须有相应场景的代码修改权限。不可用于 apply 或常规下载。预审不授予删除或下载权限。");
            b.AppendLine("只有我明确要求从原工程删除受审对象时，才可使用 cleanup --plc <名称> --retire 受审.tsv。它先在副本验证，再删除原工程对象、编译并保存。禁止附加导入、下载、启停或其他选项。");
            b.AppendLine("严格清理 cleanup 须同时具备 program 和 deploy 权限。副本验证或仿真下载获准不代表允许改动原工程。");
            b.AppendLine("如需先编译 UDT，可在 inspect、trial、apply 的输入清单前加 --compile-types，先列全部 udt/type，再列其他输入。类型单独提交事务并编译，中途不保存。分段 apply 后段失败可能留下部分修改，禁止自动重试。");
            b.AppendLine("trial、compile 和下载自动生成归档。probe 和下载要求打开已保存的正确工程并保持离线。真实 PLC 和 TCP/IP 仿真通过已绑定的网卡核对 IP 和 MAC。Softbus 仅通过本机 PLCSIM 核对实例、订货号、接口和 IP。仿真目标不可用时停止，不得切换到真实设备。");
            b.AppendLine("只有我明确要求下载时才可执行相应动作。download-changes 为软件增量，download-software 为全部软件，download-all 为硬件及软件。每次提交下载前都会自动核对目标，无需预先运行 search 或 probe。核对失败时不会提交下载。");
            b.AppendLine("trial-download --plc <名称> [--stop] [--start] [输入...] 仅用于已绑定的本机 Softbus。工具从本次归档还原新副本，按 trial 的输入清单导入，编译并重开复编通过后只下载副本的全部软件。不接受已有工程或副本路径，不得改用原工程下载或改绑目标。");
            b.AppendLine("仿真绑定的下载及启停使用 sim-deploy，实机使用 physical-deploy。trial-download 涉及的代码修改或配置还需 sim-program 或 sim-hardware。");
            b.AppendLine("--stop 和 --start 仅是下载参数，须在任务范围内分别获准。独立启停命令按绑定选择 sim-run / sim-stop 或 web-run / web-stop。不要自动扩大下载范围，不自动处理清空数据、未知证书等额外要求。");
            b.AppendLine("直接修改后出现 Modified=True 属于预期。仅在确认是本次任务的修改时继续。发现来源不明的改动或操作失败时报告阶段、CommittedParts 和 Save，不擅自保存、丢弃或重试。");
            b.AppendLine("在获准的范围内可用 status 核对同一会话及不一致的块和 UDT。StructureSHA256 仅是结构摘要，不能证明内容未变或已回滚。");
            b.AppendLine("报告退出码、归档、副本及导出路径、编译错误和警告。分别报告下载结果、启停回调选择和 CPUActual 状态快照。若实际状态未核实，请明确说明，不能从回调推断 CPU 已启停。结果不确定时停止，等待人工核实。");
            return b.ToString();
        }

        internal static Form Create(Form owner, Func<string> readText)
        {
            string initial = readText();
            var form = new Form {
                Text = "OpennessDesk  ·  AI 使用说明  ·  仅供查看和复制", Icon = owner?.Icon, Font = owner?.Font ?? Body,
                StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(800, 605),
                MinimumSize = new Size(540, 365), BackColor = Canvas, ForeColor = Ink, Padding = new Padding(22, 18, 22, 16)
            };
            var box = new TextBox {
                AccessibleName = "AI 引导词", Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
                ScrollBars = ScrollBars.Vertical, ForeColor = Ink, Text = initial, WordWrap = true
            };
            var title = new Label { Text = "AI 使用说明", Font = Heading, Dock = DockStyle.Top,
                AutoSize = true, Padding = new Padding(0, 0, 0, 6) };
            var role = new Label {
                AccessibleName = "说明窗口提示", Text = "此处不能确认授权。请在命令启动后单独弹出的确认窗口中核对请求。",
                Font = Strong, ForeColor = Caution, Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 4)
            };
            var note = new Label { Text = "发送给 AI 前请核对内容。引导词包含本机路径、PLC 名称和已保存权限，不含访问密码。",
                ForeColor = Muted, Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 14) };
            void FitNotes()
            {
                int width = form.ClientSize.Width - form.Padding.Horizontal;
                if (width > 0) role.MaximumSize = note.MaximumSize = new Size(width, 0);
            }
            FitNotes();
            form.ClientSizeChanged += (s, e) => FitNotes();
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
            var copy = Command("复制 AI 引导词", Accent);
            var close = Command("关闭");
            close.DialogResult = DialogResult.Cancel;
            var feedback = new Label { AutoSize = true, ForeColor = Muted, Padding = new Padding(0, 9, 12, 0) };
            copy.Click += (s, e) => {
                try
                {
                    box.Text = readText();
                    Clipboard.SetText(box.Text);
                    feedback.Text = "已按当前权限刷新并复制";
                }
                catch (Exception) { feedback.Text = "剪贴板正忙，请稍后重试"; }
            };
            footer.Controls.AddRange(new Control[] { copy, close, feedback });
            form.Controls.AddRange(new Control[] { Inset(box, true), note, role, title, footer });
            form.CancelButton = close;
            form.Shown += (s, e) => { box.Select(0, 0); copy.Focus(); };
            return form;
        }
    }
}
