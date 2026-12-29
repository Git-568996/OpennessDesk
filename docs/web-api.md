# 通过 CPU Web API 操作已绑定的 PLC

以下命令供实机与 TCP/IP 仿真使用。执行 `web-run`、`web-stop` 或 `web-write` 可能直接影响设备输出。请先确认目标及现场条件。只需本机 Softbus 仿真时，使用[本机仿真命令](runtime.md)。

## 接入条件

1. 在博图中打开绑定的工程，保持离线且无未保存的修改。目标 CPU 须已配置 HTTPS 和 Web API，实际固件与仿真环境须提供所需方法。请对照 Siemens V21 的[机型与固件支持表](https://docs.tia.siemens.cloud/r/simatic_s7_1500_et_200mp_manual_collection_enus_21/comprehensive-information/cpu-function-manuals/web-server/api-application-programming-interface/supported-clients)。本版仅面向单 CPU，未实现 R/H 冗余选择。
2. 在 OpennessDesk 的“现场 PLC”页面点击“指定地址”，选择实机或 TCP/IP 仿真，指定网卡、IP 和 MAC。在“PLC Web API（可选）”区域配置登录信息。填写独立的 Web API 账户、密码和通过可信来源核对过的服务器证书 SHA-256 指纹，保存设置。可从已核实的服务器公钥证书（DER 或 PEM 编码的 `.cer`）读取指纹，或填写 64 个十六进制字符。点击“确定”并保存设置。Web 凭据和 TIA 下载密码分开保存。CLI 不接受密码、地址、证书、会话令牌或自定义 RPC 方法。
3. 实机需要 `physical-deploy`，TCP/IP 仿真需要 `sim-deploy`。选“直接授权”后直接执行，选“每次确认”时按本次命令确认。CPU 仍独立执行其账户授权，建议只授予下表实际需要的权限。

| 命令 | CPU 账户所需权限 | 行为 |
| --- | --- | --- |
| `web-status` | `read_diagnostics` | 读取 CPU 模式 |
| `web-run`、`web-stop` | `read_diagnostics`、`change_operating_mode` | 分别请求 STOP → RUN 或 RUN → STOP，回读状态 |
| `web-diagnostics [条数 [语言]]` | `read_diagnostics` | 查看诊断缓冲区和事件短文本 |
| `web-browse [符号]` | `read_value` | 不带符号时列出根级 DB 和变量，带符号时列出直接子项 |
| `web-read <符号>` | `read_value` | 读取一个标量 |
| `web-watch <符号> <次数> <间隔毫秒>` | `read_value` | 在同一会话中按次读取，逐次核对符号声明 |
| `web-write <符号> <PLC类型> <值>` | `read_value`、`write_value` | 校验声明及回读能力，写一次，再核对声明和数值 |

每条命令都要在动作后加 `--plc <名称>`。工具先用博图核对所选 CPU、接口与网络目标，再向绑定 IP 的 HTTPS 443 端口发起 Web API 请求。每条命令单独登录，结束时尝试注销。若注销无法确认，请核对会话和操作结果。

Windows 的最佳路由须经过已绑定的网卡，网卡名称或描述须匹配，且只有一个与目标同网段的本机 IPv4 地址可用。工具先核对目标 IP 和 MAC，随后将 HTTPS 连接绑定到该源地址，并核对服务器叶证书的指纹和有效期。支持预先核对过的自签名证书。无需向 Windows 安装证书。更换目标或证书后需要重新配置凭据。Web API 使用 CPU 本地用户。

## 查看变量和诊断

以下示例中的 `Bench`、`Example` 和 `Count` 均为虚构名称。

```powershell
OpennessDesk.exe web-status --plc Bench
OpennessDesk.exe web-diagnostics --plc Bench 10 zh-CN
OpennessDesk.exe web-browse --plc Bench
OpennessDesk.exe web-browse --plc Bench Example
OpennessDesk.exe web-read --plc Bench Example.Count
OpennessDesk.exe web-watch --plc Bench Example.Count 10 200
```

`web-diagnostics` 默认请求 20 条，最多 100 条。条数为 0 时只看缓冲区状态。默认语言为 `zh-CN`，也可指定工程已提供的语言，例如 `en-US`。输出包括当前及最大条数、最近变化时间，事件包含 UTC 时间、进入或退出状态、文本列表号、事件号和短文本。详见 [DiagnosticBuffer.Browse](https://docs.tia.siemens.cloud/r/simatic_s7_1500_et_200mp_manual_collection_enus_21/comprehensive-information/cpu-function-manuals/web-server/api-application-programming-interface/reading-diagnostics-and-service-data/diagnosticbuffer.browse)。

`web-watch` 支持 1 到 1000 次，相邻样本间等待 1 到 60000 毫秒，累计等待最多 60000 毫秒。API 请求和授权复核耗时另计，时间戳为工具读到值时的 UTC 时间。采样无法保证捕获每个 PLC 扫描周期。

使用 [PlcProgram.Browse](https://docs.tia.siemens.cloud/r/simatic_s7_1500_et_200mp_manual_collection_enus_21/comprehensive-information/cpu-function-manuals/web-server/api-application-programming-interface/reading-and-writing-process-data/plcprogram.browse) 查询符号。输入 `Counter` 或 `Example.Section.Count` 即可，工具会把后者编码成 `"Example".Section.Count`。名称区分大小写，每一段可用字母、数字和下划线，首字符不能是数字。当前不支持带空格的名称、绝对地址、数组下标、结构体整写和通配符。`Name`、`Address`、`Tag`、`ShortText` 等文本字段在输出中采用 URI 百分号编码，作为输入前须解码，例如 PowerShell 的 `[Uri]::UnescapeDataString($text)`。

## 单次写入与 CPU 启停

例如在已确认可写的测试变量上执行 `OpennessDesk.exe web-write --plc Bench Example.Count DInt 7`。工具用 [PlcProgram.Read](https://docs.tia.siemens.cloud/r/simatic_s7_1500_et_200mp_manual_collection_enus_21/comprehensive-information/cpu-function-manuals/web-server/api-application-programming-interface/reading-and-writing-process-data/plcprogram.read) 验证可回读，再用 [PlcProgram.Write](https://docs.tia.siemens.cloud/r/simatic_s7_1500_et_200mp_manual_collection_enus_21/comprehensive-information/cpu-function-manuals/web-server/api-application-programming-interface/reading-and-writing-process-data/plcprogram.write) 提交单个值。返回的符号必须唯一匹配，类型和大小写正确，DB 成员需有 DB 编号，全局写入需有地址与区信息。拒绝只读、声明变化和无法确定的响应。

输入类型按 PLC 声明填写。支持 `Bool` 的 `true` 或 `false`，十进制 `SInt`、`Int`、`DInt`、`LInt`、`USInt`、`UInt`、`UDInt`、`ULInt`、`Byte`、`Word`、`DWord`、`LWord`，以及用小数点 `.` 表示的有限 `Real`、`LReal`。工具按 Siemens 的 [simple 数据格式](https://docs.tia.siemens.cloud/r/simatic_s7_1500_et_200mp_manual_collection_enus_21/comprehensive-information/cpu-function-manuals/web-server/api-application-programming-interface/reading-and-writing-process-data/supported-data-types) 编码，64 位整数以十进制字符串传输。浮点数按所选精度比较，不能保证原始位模式传递。命令行和标准输出可能留存输入值和读数。

`OpennessDesk.exe web-run --plc Bench` 和 `OpennessDesk.exe web-stop --plc Bench` 独立调用 [Plc.RequestChangeOperatingMode](https://docs.tia.siemens.cloud/r/simatic_s7_1500_et_200mp_manual_collection_enus_21/comprehensive-information/cpu-function-manuals/web-server/api-application-programming-interface/reading-and-changing-the-operating-mode/plc.requestchangeoperatingmode?contentId=xXwWZFnp_tDx5GKd7p6x6Q)。已在目标状态时不重复提交。收到 `true` 后，通过 [Plc.ReadOperatingMode](https://docs.tia.siemens.cloud/r/simatic_s7_1500_et_200mp_manual_collection_enus_21/comprehensive-information/cpu-function-manuals/web-server/api-application-programming-interface/reading-and-changing-the-operating-mode/plc.readoperatingmode) 轮询实际状态，最多等 20 次、每次 250 毫秒，通信时间另计。`startup`、`hold`、`unknown` 不能作为切换的起始状态。操作受 CPU 模式选择开关等条件限制。

Siemens V21 的[公开方法表](https://docs.tia.siemens.cloud/r/simatic_s7_1500_et_200mp_manual_collection_enus_21/comprehensive-information/cpu-function-manuals/web-server/api-application-programming-interface/supported-clients)中未列出 Force。单次写入没有持续强制效果，PLC 程序可能随即改写。若超时、回读不符、授权中途失效或会话异常，操作可能已经生效。工具不会自动重发写入或启停请求，也不会自动撤销。请先独立核实 CPU 实际状态。
