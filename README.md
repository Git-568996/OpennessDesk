# OpennessDesk

Windows desktop and command-line access to Siemens TIA Portal V21 through the native Openness API.

OpennessDesk 把常用工程操作集中到一个固定的 EXE。你可以在中文托盘面板中选择工程、目标 PLC 和各项权限，也可以让本机脚本或 AI 助手调用同一个命令行入口。

> **现场功能尚未在真实设备上验证。** 初次使用建议保留现场权限的默认禁用状态，在离线测试工程上完成检查。下载可能改变控制逻辑、数据和设备输出。请先阅读 [安全与授权说明](SECURITY.md)。

![首次启动的项目设置面板](docs/project.png)

## 构建与安装

需要 Windows x64、已安装的 TIA Portal V21 和 STEP 7、原生 Openness、.NET Framework 4.8 以及带 C# 编译器的 Visual Studio 2022 Build Tools。使用 Openness 的 Windows 账户须属于本机 `Siemens TIA Openness` 组。

在仓库根目录打开 PowerShell。仅构建时运行 `.\Build.ps1`，产物为 `build\OpennessDesk.exe`。日常使用请安装到固定位置。

```powershell
.\Build.ps1 -Install
$desk = Join-Path $env:LOCALAPPDATA 'OpennessDesk\OpennessDesk.exe'
& $desk doctor
& $desk settings
```

仓库不分发 Siemens SDK、运行库或授权。请使用本机已安装的 Siemens 组件。V21 的程序集和允许列表与早期版本有差异，详见 [Siemens V21 迁移说明](https://docs.tia.siemens.cloud/r/en-us/v21/readme-tia-portal-openness/major-changes-for-long-term-stability-in-tia-portal-openness-v21)。

## 第一次使用

1. 打开托盘面板，选择本地 `.ap21` 工程，填写 PLC 软件名称。需要导入文件时，再选择源文件根目录。点击“保存设置”并核对绑定目标。
2. 在博途中打开所选工程并保持离线。点击“连接博图并请求授权”。按钮只附加到打开的目标工程，核实后释放连接，不访问现场网络。
3. 核对博图弹窗中的程序路径。选择“是”只允许本次连接。希望复用此程序时，由管理员选择“全部选是”并完成 Windows 确认。后续继续使用同一安装文件，避免移动、覆盖或重复生成。
4. 运行下列命令查看状态、有效权限和供 AI 助手使用的引导词。`guide` 只提供说明，不授予权限。

```powershell
& $desk status
& $desk permissions
& $desk guide
& $desk help
```

双击安装版也可打开面板。关闭窗口或最小化会收至托盘，单击图标恢复面板，右键可重新请求授权、查看 AI 使用说明或退出。托盘退出后，命令行仍能读取已保存的权限。首次运行 `setup` 可传入工程和源目录两个绝对路径，仅预填表单，不自动保存或授权。

### 交给本机 AI 助手

在面板或托盘菜单打开“AI 使用说明”，点击“复制 AI 引导词”。内容包含本机 EXE 和工程路径、已保存权限、有效期、命令示例及失败处理要求。发送给外部服务前请检查这些本机路径是否适合分享。该文本不代表一次具体操作指令。工具不会自动向 AI 服务发送数据。

## 命令与权限

每项可选“禁止”“每次确认”或“直接授权”。组合操作检查所有依赖项，任一项被禁止或已过期都会阻止执行。直接授权适用于同一 Windows 账户下所有能调用此工具的程序。

现场直接授权可选择 30 分钟、2 小时、8 小时或长期。到期后相关操作被禁止。[查看现场设置界面](docs/field.png)。授权保存在当前用户的 `%LOCALAPPDATA%\OpennessDesk\permissions.bin`，使用 Windows DPAPI 保护。操作记录 `history.tsv` 位于同一目录，含本机路径及操作目标，不要公开。

| 命令 | 用途 | 额外需要的权限 |
| --- | --- | --- |
| `status` | 查看工程、PLC 类型、块统计和本机 PN/IE 网卡 | 无 |
| `export` | 导出工程快照 | 无 |
| `archive` | 新建工程归档 | 无 |
| `trial` | 还原归档，在副本中按需导入、编译并重开检查 | 归档 |
| `compile` | 编译并保存原工程 | 归档 |
| `apply` | 先验证副本，再导入、编译并保存原工程 | 归档、副本试编、编译原工程 |
| `probe` | 通过指定网卡核对现场目标 | 无 |
| `download-changes` | 软件增量下载 | 核对设备、归档 |
| `download-software` | 完整软件下载 | 核对设备、归档 |
| `download-all` | 硬件和软件下载 | 核对设备、归档 |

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

## 现场边界

现场操作还要求指定工程已在博图界面中打开。将 `status` 查到的 CPU 类型标识填入“CPU TypeIdentifier”，并独立核对现场 IP、MAC、PN/IE 网卡名称及序号。`probe` 会访问现场网络。当前下载流程要求所选网卡下存在唯一目标接口。无法自动处理的证书、身份验证、数据重置或特殊模块回调将中断操作。

下载可分别申请 `--stop` 和 `--start` 权限，仅在博图请求对应下载回调时生效。工具不提供独立 CPU 启停命令。具体限制与复核要求见 [SECURITY.md](SECURITY.md)。

## 许可

本仓库代码采用 [MIT 许可证](LICENSE)。Siemens 产品及其组件遵循各自的许可条款。
