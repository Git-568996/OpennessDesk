# OpennessDesk

Windows desktop and command-line access to Siemens TIA Portal V21 through the native Openness API.

OpennessDesk 把常用工程操作集中到一个固定的 EXE。你可以在中文托盘面板中选择工程、目标 PLC 和各项权限，也可以让本机脚本或 AI 助手调用同一个命令行入口。

**1.7.0 支持直接操作当前离线原工程。** 由你和 AI 判断引用、变更范围、执行顺序、是否试编或归档。工具核对权限与目标，按命令执行并返回原生结果。所需权限全部为 `Allow` 时，OpennessDesk 不再弹窗。详见[初次设计与直接命令](docs/bridge.md)。

> **现场功能尚未在真实设备上验证。** 初次使用建议保留现场权限的默认禁用状态，在离线测试工程上完成检查。下载可能改变控制逻辑、数据和设备输出。请先阅读 [安全与授权说明](SECURITY.md)。

![项目设置面板，使用示例工程](docs/project.png)

## 下载与更新

从 [GitHub Releases](https://github.com/Git-568996/OpennessDesk/releases/latest) 下载 `OpennessDesk.exe`、`LICENSE` 和 `SHA256SUMS`，使用 `Get-FileHash .\OpennessDesk.exe -Algorithm SHA256` 核对摘要。首次安装将 EXE 放在 `%LOCALAPPDATA%\OpennessDesk\OpennessDesk.exe`。工程功能需要本机的 TIA Portal V21、STEP 7 和 Openness。运行发布版不需要 Visual Studio。

**更新前请暂停工具命令，等已有操作结束。** 在“版本更新”页手动检查稳定版，点击“下载并校验”，再确认“安装并重启”。程序只安装更高版本。请保留安装目录中的旧程序备份 `OpennessDesk-v*.bak`，旧版配置迁移可能需要它。

从 1.3.1 起，面板显示查询来源和本地时间。同一面板内成功结果最多缓存 5 分钟，切换页面不会请求网络。下载前仍会重新核对发布版本和摘要，文件大小和 SHA-256 必须匹配。

GitHub 的[匿名 API 额度](https://docs.github.com/en/rest/using-the-rest-api/rate-limits-for-the-rest-api)由同一公网出口共享。限流时面板会提示原因和预计恢复时间，并暂停向该接口发请求。若没有有效的恢复时间，至少等待 1 分钟。限流、API 超时或服务暂时不可用时，程序会从同一仓库的最新正式发布页、`SHA256SUMS` 和文件响应头核对版本。若备用查询也失败，请按提示稍后再检查。普通 HTTP 403 表示访问被拒绝，请核对网络和代理设置。

### 升级后保留哪些设置

从 1.3.2 起，工程配置、密码和权限分开保存。首次打开设置面板（包括更新后自动重启进入面板）时，程序会在原 Windows 账户下自动迁移能解密的旧配置。安装目录为 `%LOCALAPPDATA%\OpennessDesk`。

| 文件 | 内容和升级行为 |
| --- | --- |
| `project-<编号>.xml` | 工程路径、源目录、默认 PLC、型号和各台 PLC 的绑定以明文保留，包括网卡、地址和 Softbus 实例。请限制目录访问，不要公开文件 |
| `passwords-<编号>.bin` | 独立加密保存每个目标的密码密文。同一用户、同一目标继续使用，更改绑定后需重新输入 |
| `permissions.bin` | 独立保护权限和期限，并核对另外两个文件。升级后副本修改、代码修改、组态配置、工程保存、下载和启停均禁用，期限清零。其他离线直接授权改为逐次确认，禁止项保持禁止 |

1. 更新完成后用 `doctor` 核对版本及博图允许列表。`AllowList=MATCH` 只说明博图允许列表匹配。
2. 打开设置面板完成迁移，再用 `permissions` 核对 `Policy=Readable`、当前 `ProjectConfig` 文件名、工程、源目录和各台 PLC。`Policy=Missing` 表示未找到权限文件，此时只列出默认值。只读命令不会写入迁移结果。
3. 看到 `FieldReview=Required` 时，在“离线工程”按需选择修改范围。在“现场 PLC”核对目标，确需下载或启停时再到“现场权限”授权。取消、撤销或仅切换页面都不会恢复旧授权。

旧包成功拆分后，原加密包另存为 `legacy-<编号>.bak`。若旧包无法解密，先取消重设，核对当前账户及原程序备份。不要覆盖旧文件。工程 XML 可查阅，请通过面板修改，直接编辑或混用不同批次的文件会导致核验失败。遇到“已写入，复读失败”请核实 `permissions` 并重新打开面板，勿重复保存。详见[迁移与安全边界](SECURITY.md#密码与更新)。

## 构建与安装

构建需要 Windows x64、.NET Framework 4.8 以及带 C# 编译器的 Visual Studio 2022 Build Tools。默认构建和 `-RefreshEngine` 还需要本机 TIA Portal V21、STEP 7、原生 Openness 及 S7-PLCSIM Advanced V8.0 x64 API。使用 `-Hosted` 可从仓库中已校验的工程组件构建，无需安装 Siemens SDK。

运行时仅 Softbus 实例功能需要上述仿真 API。真实 PLC 和 TCP/IP 仿真 PLC 通过博图的 PN/IE 接口访问。使用 Openness 的 Windows 账户须属于本机 `Siemens TIA Openness` 组。

在仓库根目录打开 PowerShell。仅构建时运行 `.\Build.ps1`，产物为 `build\OpennessDesk.exe`。日常使用请安装到固定位置。

```powershell
.\Build.ps1 -Install
$desk = Join-Path $env:LOCALAPPDATA 'OpennessDesk\OpennessDesk.exe'
& $desk doctor
& $desk settings
```

仓库不分发 Siemens SDK、运行库或授权。请使用本机已安装的 Siemens 组件。V21 的程序集和允许列表与早期版本有差异，详见 [Siemens V21 迁移说明](https://docs.tia.siemens.cloud/r/en-us/v21/readme-tia-portal-openness/major-changes-for-long-term-stability-in-tia-portal-openness-v21)。

### GitHub Actions

本地默认构建从源码编译全部内容。维护者变更工程组件时，请在已安装 V21 SDK 和 PLCSIM Advanced V8.0 x64 API 的电脑执行 `.\Build.ps1 -RefreshEngine -UiTests`，通过离线检查后，将组件源码、`eng/OpennessDesk.Engine.dll` 和 `eng/engine.sha256` 一同提交。DLL 仅含本项目的代码。清单可检测源码与缓存版本的意外不一致，不能代替对提交的审查。可在本机运行 `.\Build.ps1 -Hosted -UiTests` 复现托管机流程。

`-UiTests` 另行编译独立的 WinForms 测试程序，在隐藏子窗口中操作实际控件。工程、PLC、授权、保存和连接回调均使用模拟数据。更新测试使用内存中的 HTTP 响应和模拟时钟，不联网、不执行安装。测试不启动安装版、不显示托盘图标、不使用安装版唤醒事件。每次运行在 `build\ui-*` 下新建测试目录并保存本机复核用截图，截图可能含本机路径，不随软件分发。

[构建工作流](.github/workflows/build.yml) 在 Windows 上核对工程组件与源码摘要，编译桌面程序和 CLI，将工程组件嵌入 EXE，运行不依赖博图的测试及独立启动检查。发布时更新 `Version.cs`，待主分支检查通过后，在同一提交推送匹配的轻量标签（如 `v1.0.0`）。发布任务只上传核验过的 EXE、校验清单和许可文件。

## 第一次使用

1. 在托盘面板的“项目设置”中选择本地 `.ap21` 工程。工具会在后台读取工程中的 PLC 软件名称和 CPU 型号，不修改工程，也不搜索现场网络。
2. 如果博图弹出授权提示，请核对程序路径。选择“是”只允许本次连接。希望复用此程序时，由管理员选择“全部选是”并完成 Windows 确认。后续继续使用同一安装文件，避免移动、覆盖或重复生成。
3. 在下拉框中选择默认 PLC。需要导入文件时，再选择源文件根目录。点击“保存设置”，核对所有 PLC 和共享权限。若工程中新增、移除或重命名了 PLC，或更改了 CPU 型号，请点击“刷新 PLC”并重新核对、保存。
4. 如需测试连接，在博图中打开所选工程并保持离线。在“状态”页点击“连接博图并请求授权”。按钮只附加到打开的目标工程，释放连接后复核原进程和工程，不访问现场网络。
5. 运行下列命令查看权限、工程状态和供 AI 助手使用的引导词。`guide` 只提供说明，不授予权限。

```powershell
& $desk permissions
& $desk status
& $desk guide
& $desk help
```

双击安装版也可打开面板。关闭窗口或最小化会收至托盘，单击图标恢复面板，右键可重新请求授权、查看 AI 使用说明或退出。托盘退出后，命令行仍能读取已保存的权限。首次运行 `setup` 可传入工程和源目录两个绝对路径，仅预填表单。核对路径后点击“刷新 PLC”读取列表。

状态页分别显示“工程连接测试”和“博图长期授权”。前者仅表示对所选工程的最近一次连接测试结果。后者与 `doctor` 使用同一个允许列表检查，核对当前 EXE 的路径、摘要和修改时间。读取 PLC、保存设置、切回状态页、重新激活窗口或恢复托盘面板时会重新核对。看到“未找到记录”“条目不匹配”或“暂时无法确认”时，请先核对当前 EXE 和 `doctor` 结果。保存工具配置不会改写博图允许列表。

### 交给本机 AI 助手

在面板或托盘菜单打开“AI 使用说明”，点击“复制 AI 引导词”。内容包含本机 EXE 和工程路径、PLC 名称、已保存权限、有效期、命令示例及失败处理要求。发送给外部服务前请检查这些路径和名称是否适合分享。该文本不代表一次具体操作指令。工具不会自动向 AI 服务发送数据。

### 看不到“每次确认”窗口时

1. **先区分宿主审批和工具确认。** `permissions` 中的 `Ask` 表示对应操作需要本人逐次确认。查看权限、打开或复制 AI 使用说明都不会发起请求。助手只能在明确交办的范围内，经宿主许可后启动对应命令。宿主在启动前拦截时，应立即停止并报告原因，此时工具无法弹窗。不要为此改成直接授权或换工具重试。
2. **核对命令的实际进度。** 命令启动后仍可能因配置、权限依赖或工程预检失败而提前退出。进入确认阶段才会输出 `Ask=Opening`。看到 `Ask=Shown` 时，请本人在任务栏找到标题含“每次确认”和命令名的独立窗口，核对工程、PLC 和动作。`Foreground=False` 表示窗口显示时未取得前台，不能据此判断后来是否被遮挡。有些宿主只在命令结束时显示输出，也可在操作日志查看“准备确认”和“等待确认”。
3. **按实际结果处理。** `Ask=NonInteractive` 表示当前会话无法交互，`Ask=NotVisible` 表示未核实窗口可见，`Ask=Failed` 表示弹窗或记录异常，`Ask=Cancelled` 表示取消或关闭。上述情况均未获准。只有本人明确同意且权限复核通过才记录“人工确认”，命令是否完成另看退出码和结果。缺少日志本身无法证明宿主拦截。若导出提示工程有未保存的修改，请由操作者在博图中自行检查处理。

## 命令与权限

**同一工程内的 PLC 共用离线权限和源文件根目录。** 仿真和真实设备的下载、启停分开授权。同类目标共用相应权限，两类目标共用现场直接授权期限。每台 PLC 分别保存绑定方式、目标和访问密码。

每项权限都能选择禁止、每次确认或直接授权。命令涉及多个权限时，任一项禁止或已过期就拒绝，有 `Ask` 时合并为一次确认，全部直接授权则不弹窗。每次写入和提交仍会复核已保存的授权。博图允许列表、Windows 和调用宿主的权限独立管理。

| 离线权限 | 授权范围 |
| --- | --- |
| 副本修改 `copy-edit` | 在新还原副本导入或按清单删除，不授予原工程写权限 |
| 代码修改 `code-edit` | 在原工程新增、修改和直接删除程序块、类型、变量。**包括无需退役预审的删除** |
| 组态配置 `configure` | 组态和 OPC UA 接口的写入权限。仍限于工具已实现的公开接口，未开放 G2 PWM 自动写回 |
| 编译原工程 `compile` | 按命令编译 PLC 软件、PLC 类型组或 CPU 设备项 |
| 工程保存 `save` | **保存整个原工程**，可能包含人工修改和其他 PLC 的修改 |

初次设计时，打开已绑定的离线工程，按需直接授权读取、代码修改、编译和保存。如需 OPC UA 接口写入，再授权组态配置。下面的示例各自独立，使用虚构对象。直接命令不自动生成备份，提交后的变更会留在博图中。

```powershell
& $desk references --plc Lab --object FB:8:Legacy
& $desk import --plc Lab scl:New.scl
& $desk delete --plc Lab --object InstanceDB:12:LegacyState --object FB:8:Legacy
& $desk compile-only --plc Lab
# 核对整份工程的未保存修改后，再决定是否执行
& $desk save --plc Lab
```

`import`、`delete` 和 `compile-only` 可在 PLC 名称后加 `--save`。若开始时已有未保存修改，组合命令会停止。单独的 `save` 会保存全部已有改动。未指定 `--save` 时可在同一博图会话中继续编辑。发现陌生改动、操作失败或提交结果不明时先核实状态。

例如，只想在副本测试代码时，启用工程归档、副本验证和副本修改即可。需要 `apply` 自动试编并写回原工程时，再启用编译原工程、工程保存和代码修改。若同一批还包含 `ua:` 输入，必须同时具备组态配置权限。仅做副本核验无需授权原工程修改。现场下载和启停仍单独授权。

用 `permissions` 查看已保存的 PLC 列表和默认项。每条工程命令只选择一台 PLC。在命令名后加 `--plc <名称>` 临时指定目标，不改变已保存的默认项。直接命令、`export --current`、`trial-download`、退役、预审、清理和 PWM 命令必须指定。名称区分大小写，必须唯一匹配。假设默认 PLC 为 `Main`，另有一台 `Sub`，可分别读取状态。

```powershell
& $desk status
& $desk status --plc Sub
```

列出实例、刷新网卡、搜索 PLC 和单独核对设备无需 OpennessDesk 授权或逐次确认，仍受 Windows 和所用 Siemens 组件的访问限制。组合操作检查所有依赖项，任一项被禁止或已过期都会阻止执行。直接授权适用于同一 Windows 账户下所有能调用此工具的程序。快捷授权只涉及读取工程、导出快照、工程归档和副本验证。

在[现场权限页](docs/permissions.png)可以为下载和启停设置直接授权期限，可选 30 分钟、2 小时、8 小时或长期。到期后相关操作被禁止。授权保存在当前用户的 `%LOCALAPPDATA%\OpennessDesk\permissions.bin`，使用 Windows DPAPI 保护。操作记录 `history.tsv` 位于同一目录，含本机路径及操作目标，不要公开。

| 命令 | 用途 | 所需权限 |
| --- | --- | --- |
| `status` | 查看工程、PLC 类型、块统计和本机 PN/IE 网卡 | 读取工程 |
| `instances` | 列出本机已上电的 Softbus 实例及接口，无需保存工程，不接受 `--plc` | 无需工具授权 |
| `adapters` | 读取所选 PLC 的工程 CPU 型号和博图列出的 PN/IE 网卡，不搜索设备 | 无需工具授权 |
| `search` | 在所选 PLC 已保存的网卡上搜索设备，仅适用于真实 PLC 和 TCP/IP 仿真 PLC | 无需工具授权 |
| `probe` | 单独核对已绑定的网络设备或本机 Softbus 实例 | 无需工具授权 |
| `export` | 导出已保存的工程快照。用 `export --plc Lab --current` 读取当前界面工程，可包含未保存的变更 | 导出快照 |
| `references --plc Lab --object FC:3` | 返回原生交叉引用的方向、位置及成员路径 | 读取工程 |
| `import --plc Lab <输入...>` | 直接按顺序导入原工程 | 按输入分别需要代码修改、组态配置或两者 |
| `delete --plc Lab --object FC:3:Old` | 在原工程单次事务中按指定顺序删除，不分析依赖 | 代码修改 |
| `compile-only --plc Lab` | 默认编译 PLC 软件，支持 `--types` 或 `--hardware` | 编译原工程 |
| `save --plc Lab` | 保存整个当前原工程 | 工程保存 |
| `archive` | 新建工程归档 | 工程归档 |
| `trial` | 还原归档，在副本中按需导入、编译并重开检查 | 副本验证、工程归档，导入另需副本修改 |
| `trial-download` | 仅从本次验证的副本向本机已绑定的 Softbus 实例下载全部软件 | 副本仿真下载、副本验证、工程归档、仿真下载，导入另需副本修改 |
| `trial --review-retire` | 在新副本预审候选对象，生成带身份和引用方的清单，不删除 | 副本验证、工程归档，导入另需副本修改 |
| `trial` 或 `trial-download` 加 `--retire` | 仅在本次还原副本删除清单指定的块、UDT 和闲置标签 | 原命令所有权限，另需副本修改 |
| `cleanup --plc Lab --retire RetireReview.tsv` | 新副本实删验证后在离线原工程清理、编译、保存和归档 | 代码修改、副本修改、副本验证、工程归档、编译原工程、工程保存 |
| `pwm-status`、`pwm-preview` | 读取硬件证据，按清单列差异与冲突 | 读取工程、导出快照 |
| `pwm-verify` | 仅在本次还原副本编译硬件和软件、保存、重开核对 | 读取工程、导出快照、工程归档、副本验证 |
| `pwm-apply` | 本版仅预检，未核实 G2 参数映射，拒绝自动写入 | 同核验，另需组态配置、编译原工程 |
| `compile` | 编译并保存原工程 | 编译原工程、工程归档、工程保存 |
| `apply` | 先验证副本，再导入、编译并保存原工程 | 副本修改、副本验证、编译原工程、工程归档、工程保存，按输入另需代码修改、组态配置或两者 |
| `download-changes` | 软件增量下载 | 软件增量下载、工程归档 |
| `download-software` | 完整软件下载 | 完整软件下载、工程归档 |
| `download-all` | 硬件和软件下载 | 硬件和软件下载、工程归档 |

表中三条常规下载命令按真实设备列出权限。Softbus 与 TCP/IP 仿真绑定使用 `sim-download` 替代真实设备的下载权限，归档要求不变。`--stop` 和 `--start` 在仿真绑定下对应 `sim-stop`、`sim-start`，在真实设备下对应 `stop`、`start`。

执行 `probe` 或下载前，须完整绑定所选 PLC，并在博图界面中打开已保存的工程，保持离线且没有未保存的修改。**所有下载都会在提交前自动核对目标**，无需预先执行 `search` 或 `probe`。核对失败时不会提交下载，也不会切换绑定方式或网卡。

核对和下载时查看 `project scope=Original` 各阶段的 `Modified`。若出现 `FirstModified`，它与 `Previous` 标出首次发现修改的时间区间，无法单凭这个标志确认修改者。提交前发现修改会中止。若提交后才出现修改，下载结果仍单独报告。请先核实 CPU 状态，在博图中检查改动，由操作者决定如何处理，再用 `status` 核对离线且 `Modified=False`。不要自动保存、丢弃修改或重试下载。详见[问题记录与实测清单](docs/softbus-trial.md)。

工程归档和快照分别保存在当前用户的 `Documents\OpennessDesk\Archives` 和 `Documents\OpennessDesk\Exports`。原工程写入前先自行保存手头的修改。写入失败时应检查博图是否还有未保存的改动。

退出码 `0` 表示命令完成，`1` 表示操作失败，`2` 表示参数错误，`3` 表示取消或访问被拒。工具不会自动重试下载。导出不完整时仍会保留 `manifest.tsv` 供排查。原有严格流程遇到编译错误或警告会停止保存。直接命令 `compile-only` 报告警告，遇到错误才阻止 `--save`。每次归档都会新建目录，副本和导出文件需要自行保管和清理。

## 退役旧块、UDT 和闲置 PLC 标签

从 1.6.0 起，退役清单新增全局 DB 和 PLC 用户数据类型，继续支持 OB、实例 DB、FB、FC 及指定表内的单个闲置标签。`GlobalDB` 填实际编号，`UDT` 的编号填 `-`。先列使用者，再列被引用对象，嵌套类型由外至内。将保留使用者也列入清单会扩大删除范围，须另行核准。

标签及多级实例关系使用[扩展清单](docs/retire.md)。若预审证明实例成员引用来自所属 FB 的局部读写，四列候选也会生成扩展受审表，须原样保留证据列。副本可同时增量导入其他对象。含标签退役时不接受变量表导入。`apply`、`compile` 和常规下载不接受退役参数。

**1.7.0 的可选严格流程**会核对 UDT 成员声明的交叉引用和 V21 接口 XML。若实例 DB 字段来自所属 FB，两个对象都使用该类型。识别到这类声明证据时，受审表增加第十一列 `DeclarationSHA256`。从原候选表重新执行 `inspect` 和 `trial --review-retire`，不要手改旧表。详见[声明核验和顺序](docs/retire.md#udt-成员声明核验)。

先准备候选 TSV，按引用方在前的顺序填写 `PLC`、`Kind`、`Number`、`Name`。以下示例均使用虚构名称。

```powershell
& $desk inspect --plc Lab --review-retire Old.tsv scl:New.scl
& $desk trial --plc Lab --review-retire Old.tsv scl:New.scl
```

核对试编输出的 `RetireReview.tsv`，将人工审阅通过的文件原样放入已配置的源目录。核对文件 SHA-256、全部增量输入和确认窗口。`inspect` 只检查文件，实际身份与引用在新还原的副本上重新核对。

```powershell
& $desk inspect --plc Lab --retire RetireReview.tsv scl:New.scl
& $desk trial --plc Lab --retire RetireReview.tsv scl:New.scl
```

需要仿真下载时须另获授权，且仅限已绑定的本机 Softbus。参见[清单格式、完整示例与验收边界](docs/retire.md)。

**只有明确要求在原工程删除并保存时才使用 `cleanup`。** 使用不含增量导入的预审，核对清单和全部引用。原工程必须在博图界面打开、离线且无未保存修改。工具重新归档和还原，验证副本后复查原工程、清单及授权。禁止附加导入、启停和下载。提交后失败请保留现场，按[恢复步骤](docs/retire.md)核对，勿盲目重试。

## 离线核对 PWM 硬件

先运行 `pwm-status --plc Lab`，查看硬件标识、地址归属和未公开字段。使用 `pwm-preview --plc Lab Pwm.tsv` 预览差异，或 `pwm-verify --plc Lab Pwm.tsv` 单独在副本编译保存并重开核对。两者无法完整核实时返回非零。当前没有经核实的 S7-1200 G2 写入映射，`pwm-apply` 在预检后中止。参见[清单、证据来源和人工核对步骤](docs/pwm.md)。新增流程仅经离线合成测试，尚未在实际博图工程验证。

## 准备导入

先查看 `permissions` 的 `SourceRoot` 和 `SourceRootStatus`。即使 `trial`、`apply` 都是 Allow，带文件的操作仍需要单独配置源文件根目录。请在“项目设置”选择本地专用目录，点击“检查目录”或按回车只读检查，核对后保存。检查仅确认目录存在、路径和链接限制，不遍历文件。草稿不会影响命令行。再用 `inspect` 预检具体输入，无需连接博图。不带输入的试编不需要源目录。

每个参数指向源文件根目录内的一份文件。`scl`、`udt` 用于 UTF-8 源码，`block`、`type`、`tags` 用于博图导出的 XML。使用 `类型:相对路径[:组名]`，省略组名时保留已有对象所在组，新对象放到根组。OPC UA 接口使用 `ua:相对路径.xml:接口名`，明确指定目标接口。

```powershell
$inputs = @('udt:Types/Example.udt', 'scl:Blocks/Example.scl')
& $desk inspect @inputs
& $desk trial @inputs
```

示例文件名需换成自己的文件。先检查 `inspect` 列出的对象和摘要，再检查 `trial` 的编译结果。确认要修改原工程后，才使用 `apply` 和同一组输入。副本试编不能证明现场行为安全。

### 引用的 UDT 需要先编译

默认按清单顺序在一个事务内导入，退出事务后编译整个 PLC 软件。更新嵌套类型和使用者时，若生成块需要先编译类型，可在明确同意分段后，将全部 `udt`、`type` 按依赖顺序放在最前面，后面再放至少一项其他输入。工具不会自动重排、拆分或重试。

```powershell
$inputs = @('udt:Types/Pair.udt', 'udt:Types/Envelope.udt', 'scl:Blocks/Read.scl')
& $desk inspect --compile-types @inputs
& $desk trial --plc Lab --compile-types @inputs
```

明确授权写回时可用 `apply --plc Lab --compile-types` 加同一清单。此模式先提交类型事务，编译 PLC 类型组，再用第二个事务导入其余项目。中间不保存。**后段失败可能在原工程中留下第一段已提交的修改。** 请核对 `scope=Original` 的阶段、`CommittedParts`、`Save`、`Modified` 和写入前归档。

获准的 `status` 可在工程未保存时读取状态、不一致的块与 UDT 及 `StructureSHA256`。对照时核实原窗口、PID、工程和 PLC，重开磁盘工程无法还原先前的内存状态。结构摘要相同仍可能有内容差异。普通导出继续要求已保存且离线。详见[导入失败诊断与隔离验证](docs/apply-import.md)。

## 查找设备和配置目标

在“项目设置”中读取工程 PLC，打开“现场 PLC”页，点击对应行的“指定地址”，选择绑定方式。这里的操作不会更改默认 PLC。

![现场 PLC 列表示例，使用模拟数据](docs/field.png)

### Softbus 仿真 PLC

1. 在本机 S7-PLCSIM Advanced 中将 Online Access 设为 `PLCSIM`（Softbus），启动与工程 CPU 对应的实例。已上电且处于 STOP 的实例也可选择。
2. 在“指定地址”中选择“Softbus 仿真 PLC”。窗口自动列出本机已上电的实例，每个接口一行。实例有变化时点击“刷新实例”。
3. 选中目标实例及接口，如 `X1`。核对 CPU 订货号、状态和 IP，确认 IP 与工程中该接口一致。**无需选择网卡或填写 MAC**。点击“确定”，再点击“保存设置”。

![选择 Softbus 实例，使用模拟数据](docs/softbus.png)

也可通过安装版运行 `& $desk instances` 独立列出本机实例，无需打开博图或保存工程。若找不到可用实例，请先检查 `& $desk doctor` 中的仿真 API 安装状态、实例供电及通信模式。实例 IP 缺失、重复或订货号不匹配时，请核实仿真组态后再刷新。绑定操作不会创建、上电、关闭实例或自动修改 IP。

#### 从副本下载到隔离仿真实例

以下功能仅在本仓库源码构建中完成离线检查，尚待隔离实例实测。请先确认目标为本机已隔离的 Softbus 虚拟 CPU，原工程已启用“编译块时支持仿真”。

1. 在“离线工程”核对“副本验证”和“工程归档”。需要导入或删除时再启用“副本修改”。在“现场权限”设置“副本仿真下载”和“仿真下载”，保存设置。若要允许博图请求停机或启动，须分别授权仿真启停并在命令中显式传入对应选项。
2. 确认工程、目标、输入摘要与操作范围。命令格式为 `trial-download --plc <名称> [--stop] [--start] [--retire 受审.tsv] [输入...]`。所有选项放在输入之前。下例使用虚构名称和文件，不申请启停。

   ```powershell
   & $desk permissions
   & $desk inspect scl:Blocks/Example.scl
   & $desk trial-download --plc LabController scl:Blocks/Example.scl
   ```

3. 工具创建原工程归档 `Before.zap21`，仅向新还原的副本导入。编译、保存、重开复编和对象清单检查通过后，另存副本归档 `trial\Verified.zap21`，再从同一打开的副本下载全部软件。控制台和本地记录含副本路径、归档摘要与结果。不接受旧副本、工程路径、归档、硬件下载或增量下载参数。
4. 分别检查博图返回的 `TIA` 结果、`StopCallback` / `StartCallback`、`StopSelected` / `StartSelected` 和 `CPUActual`。Softbus 下载后只读采样同一实例一次。若无法确认身份或读取状态，显示 `Unknown` 并以非零退出码结束。网卡模式显示 `Unverified`。选中启动时，采样结果仍可能为 Stop。提交后有异常应先检查虚拟 CPU，禁止盲目重试。

### 真实 PLC 和 TCP/IP 仿真 PLC

保存工程和 PLC 列表后，在“指定地址”中选择对应模式，点击“刷新网卡”。

- **真实 PLC** 选择连接目标设备的 PN/IE 网卡，核对名称和序号。
- **TCP/IP 仿真 PLC** 先在 PLCSIM Advanced 中选择 `TCP/IP Single Adapter`，本机隔离仿真时将 TCP/IP communication 设为 `<Local>`，并避免其他物理网卡与仿真实例同网段。启动实例后，在工具中选择 `Siemens PLCSIM Virtual Ethernet Adapter`。请使用虚拟 CPU 接口的 MAC，勿填电脑虚拟网卡的 MAC。参见 [西门子本机通信说明](https://docs.tia.siemens.cloud/r/simatic_s7_1500_et_200mp_manual_collection_enus_21/comprehensive-information/cpu-function-manuals/s7-plcsim-advanced/communication-paths/local-communication)和[控制面板设置](https://support.industry.siemens.com/cs/attachments/109997788/s7-plcsim_advanced_function_manual_en-US_en-US.pdf#page=56)。

两种模式均可按以下方式指定 IP 和 MAC。

- 已知目标地址时，可直接**手动填写 IP 和 MAC**，无需搜索。可以先保存地址，等选择网卡并保存后再核对或下载。
- 如需**从搜索结果填入**，请在博图界面中打开已保存的工程，保持离线且没有未保存的修改。点击“搜索 PLC”通过所选网卡发送发现请求，无需先保存网卡或修改权限。结果可能包含其他站点。核对设备或仿真实例、IP 和 MAC 后选择目标，点击“填入所选地址”。地址缺失、无效或重复时不能回填。

同一工程中，多台 PLC 选用同一网卡时可复用最近一次完成的搜索结果。每次打开对话框都需重新选择设备。“已分配给”显示已使用该地址的 PLC 名称，包括列表中尚未保存的修改。在窗口内更换网卡会清空刚从搜索结果填入的地址。搜索不会自动绑定目标、启动监控或下载。

![网卡绑定示例，使用模拟搜索结果](docs/address.png)

### 保存与核对

如需使用访问密码，可在对话框中为本台 PLC 输入密码或点击“清除密码”。相同目标留空保持原值，密码不能跨目标使用。请勿把密码传到命令行、工单或 AI 对话。

点击“确定”返回列表，只更新当前行的草稿。点击“取消”会保留原行内容。逐台核对后，点击**“保存设置”**一次保存所有行的修改。更换绑定方式或目标后，原密码将被清除。

运行 `& $desk permissions` 检查已保存的目标，再用 `& $desk probe --plc Sub` 单独核对。将 `Sub` 换成工程 PLC 软件名称，Softbus 模式下仍使用该名称。网卡模式另可用 `adapters --plc Sub` 列出接口，`search --plc Sub` 只在已保存的网卡上搜索。

## 操作日志

从面板或托盘右键打开“操作日志”，可按操作、执行结果和关键字查看本机最近 500 条记录（最多读取末尾 4 MiB）。该页可手动刷新或复制选中详情，打开时自动检查新记录。日志保存在本地，可能包含工程路径、网络标识和操作目标，对外分享前请脱敏。

## 现场边界

网卡模式的 `search`、`probe` 和下载前核对会访问所选网络。Softbus 通过本机 `PN/IE → PLCSIM` 查找目标接口，不发起网卡搜索。所有模式都要求唯一匹配目标。未知证书、主密钥、数据重置或其他不支持的回调会中断操作。

仿真下载前，请在博图中确认已启用“编译块时支持仿真”（Support simulation during block compilation）。工具不会自动修改此设置。详见[西门子仿真下载要求](https://docs.tia.siemens.cloud/r/simatic_s7_1500_et_200mp_manual_collection_enus_21/comprehensive-information/cpu-function-manuals/s7-plcsim-advanced/simulating/simulating-a-cpu/downloading-a-step-7-project)。

下载可分别申请 `--stop` 和 `--start` 权限，仅在博图请求对应下载回调时生效。工具不提供独立 CPU 启停命令。具体限制与复核要求见 [SECURITY.md](SECURITY.md)。

回调诊断中的 `Phase`、`Callback`、`Selection` 标明阶段、类型及拟选值。`Pending` 代表准备赋值，`Applied` 代表回调处理完成。若看到 `Stage=Apply`，请核对同一条记录中的类型和选择。未申请停机却收到停机回调时，工具直接拒绝并报告 `StopNotAuthorized`，不调用停机属性。不能据此自行添加启停参数或重试。

## 许可

本仓库代码采用 [MIT 许可证](LICENSE)。Siemens 产品及其组件遵循各自的许可条款。
