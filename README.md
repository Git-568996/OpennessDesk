# OpennessDesk

Windows desktop and command-line access to Siemens TIA Portal V21 through the native Openness API.

OpennessDesk 把常用工程操作集中到一个固定的 EXE。你可以在中文托盘面板中选择工程、目标 PLC 和各项权限，也可以让本机脚本或 AI 助手调用同一个命令行入口。

> **现场功能尚未在真实设备上验证。** 初次使用建议保留现场权限的默认禁用状态，在离线测试工程上完成检查。下载可能改变控制逻辑、数据和设备输出。请先阅读 [安全与授权说明](SECURITY.md)。

![项目设置面板，使用示例工程](docs/project.png)

## 下载与更新

从 [GitHub Releases](https://github.com/Git-568996/OpennessDesk/releases/latest) 下载 `OpennessDesk.exe`、`LICENSE` 和 `SHA256SUMS`，使用 `Get-FileHash .\OpennessDesk.exe -Algorithm SHA256` 核对摘要。首次安装将 EXE 放在 `%LOCALAPPDATA%\OpennessDesk\OpennessDesk.exe`。工程功能需要本机的 TIA Portal V21、STEP 7 和 Openness。运行发布版不需要 Visual Studio。

在“版本更新”页手动检查稳定版，点击“下载并校验”，再确认“安装并重启”。程序检查固定仓库、资产名、版本、文件大小和 GitHub 提供的 SHA-256，只安装更高版本。旧版会备份在安装目录。更新后需重新确认博图授权和工具权限，如需密码也须重新输入。旧的开发版没有更新入口，请先退出托盘再备份并替换 EXE。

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

本地默认构建从源码编译全部内容。维护者变更工程组件时，请在已安装 V21 SDK 和 PLCSIM Advanced V8.0 x64 API 的电脑执行 `.\Build.ps1 -RefreshEngine`，通过离线检查后，将组件源码、`eng/OpennessDesk.Engine.dll` 和 `eng/engine.sha256` 一同提交。DLL 仅含本项目的代码。清单可检测源码与缓存版本的意外不一致，不能代替对提交的审查。可在本机运行 `.\Build.ps1 -Hosted` 复现托管机流程。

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

### 交给本机 AI 助手

在面板或托盘菜单打开“AI 使用说明”，点击“复制 AI 引导词”。内容包含本机 EXE 和工程路径、PLC 名称、已保存权限、有效期、命令示例及失败处理要求。发送给外部服务前请检查这些路径和名称是否适合分享。该文本不代表一次具体操作指令。工具不会自动向 AI 服务发送数据。

## 命令与权限

**同一工程中已保存的所有 PLC 共用一套权限、现场直接授权期限和源文件根目录。** 每台 PLC 分别保存绑定方式、目标和访问密码。给仿真 PLC 开通下载权限时，同一列表中绑定的真实 PLC 也会获得该权限。

切换到其他工程时，面板将新工程的现场权限重置为禁止。保存后再配置绑定目标和现场权限。保存前可点击“撤销修改”恢复原工程及其设置。

用 `permissions` 查看已保存的 PLC 列表和默认项。每条工程命令只选择一台 PLC。可在命令名后加 `--plc <名称>` 临时指定目标，不改变已保存的默认项。名称区分大小写，必须唯一匹配。假设默认 PLC 为 `Main`，另有一台 `Sub`，可分别读取状态。

```powershell
& $desk status
& $desk status --plc Sub
```

列出实例、刷新网卡、搜索 PLC 和单独核对设备无需 OpennessDesk 授权或逐次确认，仍受 Windows 和所用 Siemens 组件的访问限制。其余权限项可选“禁止”“每次确认”或“直接授权”。组合操作检查所有依赖项，任一项被禁止或已过期都会阻止执行。直接授权适用于同一 Windows 账户下所有能调用此工具的程序。

在[现场权限页](docs/permissions.png)可以为下载和启停设置直接授权期限，可选 30 分钟、2 小时、8 小时或长期。到期后相关操作被禁止。授权保存在当前用户的 `%LOCALAPPDATA%\OpennessDesk\permissions.bin`，使用 Windows DPAPI 保护。操作记录 `history.tsv` 位于同一目录，含本机路径及操作目标，不要公开。

| 命令 | 用途 | 所需权限 |
| --- | --- | --- |
| `status` | 查看工程、PLC 类型、块统计和本机 PN/IE 网卡 | 读取工程 |
| `instances` | 列出本机已上电的 Softbus 实例及接口，无需保存工程，不接受 `--plc` | 无需工具授权 |
| `adapters` | 读取所选 PLC 的工程 CPU 型号和博图列出的 PN/IE 网卡，不搜索设备 | 无需工具授权 |
| `search` | 在所选 PLC 已保存的网卡上搜索设备，仅适用于真实 PLC 和 TCP/IP 仿真 PLC | 无需工具授权 |
| `probe` | 单独核对已绑定的网络设备或本机 Softbus 实例 | 无需工具授权 |
| `export` | 导出工程快照 | 导出快照 |
| `archive` | 新建工程归档 | 工程归档 |
| `trial` | 还原归档，在副本中按需导入、编译并重开检查 | 副本试编、工程归档 |
| `compile` | 编译并保存原工程 | 编译原工程、工程归档 |
| `apply` | 先验证副本，再导入、编译并保存原工程 | 写回原工程、副本试编、编译原工程、工程归档 |
| `download-changes` | 软件增量下载 | 软件增量下载、工程归档 |
| `download-software` | 完整软件下载 | 完整软件下载、工程归档 |
| `download-all` | 硬件和软件下载 | 硬件和软件下载、工程归档 |

执行 `probe` 或下载前，须完整绑定所选 PLC，并在博图界面中打开已保存的工程，保持离线且没有未保存的修改。**三种下载都会在提交前自动核对目标**，无需预先执行 `search` 或 `probe`。核对失败时不会提交下载，也不会切换绑定方式或网卡。

工程归档和快照分别保存在当前用户的 `Documents\OpennessDesk\Archives` 和 `Documents\OpennessDesk\Exports`。原工程写入前先自行保存手头的修改。写入失败时应检查博图是否还有未保存的改动。

退出码 `0` 表示命令完成，`1` 表示操作失败，`2` 表示参数错误，`3` 表示取消或访问被拒。工具不会自动重试下载。导出不完整时仍会保留 `manifest.tsv` 供排查。编译出现错误或警告会阻止本次保存。每次归档都会新建目录，副本和导出文件需要自行保管和清理。

## 准备导入

每个参数指向源文件根目录内的一份文件。`scl`、`udt` 用于 UTF-8 源码，`block`、`type`、`tags` 用于博图导出的 XML。使用 `类型:相对路径[:组名]`，省略组名时保留已有对象所在组，新对象放到根组。OPC UA 接口使用 `ua:相对路径.xml:接口名`，明确指定目标接口。

```powershell
$inputs = @('udt:Types/Example.udt', 'scl:Blocks/Example.scl')
& $desk inspect @inputs
& $desk trial @inputs
```

示例文件名需换成自己的文件。先检查 `inspect` 列出的对象和摘要，再检查 `trial` 的编译结果。确认要修改原工程后，才使用 `apply` 和同一组输入。副本试编不能证明现场行为安全。

## 查找设备和配置目标

在“项目设置”中读取工程 PLC，打开“现场 PLC”页，点击对应行的“指定地址”，选择绑定方式。这里的操作不会更改默认 PLC。

![现场 PLC 列表示例，使用模拟数据](docs/field.png)

### Softbus 仿真 PLC

1. 在本机 S7-PLCSIM Advanced 中将 Online Access 设为 `PLCSIM`（Softbus），启动与工程 CPU 对应的实例。已上电且处于 STOP 的实例也可选择。
2. 在“指定地址”中选择“Softbus 仿真 PLC”。窗口自动列出本机已上电的实例，每个接口一行。实例有变化时点击“刷新实例”。
3. 选中目标实例及接口，如 `X1`。核对 CPU 订货号、状态和 IP，确认 IP 与工程中该接口一致。**无需选择网卡或填写 MAC**。点击“确定”，再点击“保存设置”。

![选择 Softbus 实例，使用模拟数据](docs/softbus.png)

也可通过安装版运行 `& $desk instances` 独立列出本机实例，无需打开博图或保存工程。若找不到可用实例，请先检查 `& $desk doctor` 中的仿真 API 安装状态、实例供电及通信模式。实例 IP 缺失、重复或订货号不匹配时，请核实仿真组态后再刷新。绑定操作不会创建、上电、关闭实例或自动修改 IP。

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

## 许可

本仓库代码采用 [MIT 许可证](LICENSE)。Siemens 产品及其组件遵循各自的许可条款。
