# 在本机直接操作 PLCSIM Advanced

选择已保存的工程和 PLC，将它绑定到已注册的本机 Softbus 实例。以下命令都使用“仿真 · 编译下载”权限（`sim-deploy`）。选择“允许”后可直接执行，选择“每次确认”时每条命令只确认一次。仿真上下电、RUN 和写入可能改变仿真输出。

执行前在博图中打开绑定的工程，确认工程离线且无未保存的修改。仿真实例可处于运行状态。每次都须指定 `--plc`。示例使用虚构 PLC 名 `Bench`，把符号替换为运行时实际列出的名称。以下各行独立使用。

```powershell
OpennessDesk.exe sim-status --plc Bench
OpennessDesk.exe sim-tags --plc Bench
OpennessDesk.exe sim-tags --plc Bench Example.
OpennessDesk.exe sim-read --plc Bench Example.Count
OpennessDesk.exe sim-watch --plc Bench Example.Count 10 200
OpennessDesk.exe sim-write --plc Bench Example.Count DInt 7
```

| 命令 | 行为 |
| --- | --- |
| `sim-status` | 核对状态。上电时还读取 CPU 类型、订货号、运行模式、时间倍率、仿真时钟和周期监视设置 |
| `sim-tags [前缀]` | 从运行时刷新 I、Q、M、DB 符号表，列出名称和类型等信息。前缀区分大小写。输出 `Tag=` 后的名称采用 URI 百分号编码，作为输入前先解码 |
| `sim-read <符号>` | 单次读取。结果含 UTC 采样时间、类型和值 |
| `sim-watch <符号> <次数> <间隔毫秒>` | 采样 1 到 1000 次，每两次之间等待 1 到 60000 毫秒，累计等待不超过 60000 毫秒。核验、通信耗时另计，不能用作周期精确测量 |
| `sim-write <符号> <PLC类型> <值>` | 复核目标、符号和声明类型，写一次后回读核对。无强制、保持或自动恢复。程序下一周期可能覆盖该值 |
| `sim-run` / `sim-stop` | 分别只接受 STOP → RUN 和 RUN → STOP，不下载 |
| `sim-power-off` | 仅在 Run、Stop、Freeze 或 Hold 下请求断电，保留注册。断电后若无法凭同一实例句柄核对 Off，会报告未确认 |
| `sim-power-on` | 仅适用于处于 Off 且仍能证实全部绑定信息的实例。上电后须观察到 Stop 或 Run，实例可能按自身设置直接运行 |

读写只接受唯一、大小写完全一致的标量符号。布尔型 `Bool` 使用 `true` 或 `false`。`SInt`、`Int`、`DInt`、`LInt`、`USInt`、`UInt`、`UDInt`、`ULInt`、`Byte`、`Word`、`DWord`、`LWord` 使用范围内的十进制整数。`Real`、`LReal` 使用有限数值，小数点为 `.`。写入类型需与 PLC 声明匹配，即便位宽相同也不能互换。仿真器拒绝访问或不公开符号时不会改用绝对地址。采样结果写到标准输出，命令行和终端记录可能留存数值。

## 核验与限制

工具先核对工程 CPU、IP、X 接口和 PN/IE 的 PLCSIM 路径，再用本机 PLCSIM Advanced V8.0 x64 公开运行时 API 核对 Softbus、实例名称、会话内 ID、订货号、接口与唯一 IP。未完整绑定、目标变化、出现冲突或权限失效时停止。不会扫描网卡、改通信模式、自动选择另一个实例、下载或保存工程。

断电后，运行时可能不再提供订货号、通信方式或 IP。此时不能通过 `sim-status` 或 `sim-power-on` 重新确认目标，需先在仿真器中核对实例并手动上电。已注册实例列表只有名称和 ID，无法据此确认新建或注销的目标。本版不提供新建、注销、复位或删除实例。

状态切换和写入只提交一次。若调用超时、核验失败或回读不符，实际操作可能已经发生。先核对仿真器状态和当前值，勿自动重试。日志区分提交前和回读结果。

运行功能依据 `Siemens.Simatic.Simulation.Runtime.Api.x64.dll` 的 `SimulationRuntimeManager`、`IInstance` 和随附 `SimulationRuntimeApi.h`。这些命令仅用于本机 Softbus。V21 的 `OnlineProvider` 连接状态不能证明 CPU 处于 RUN 或 STOP。TCP/IP 仿真或物理 CPU 的独立启停、在线符号读写及诊断缓冲区读取请使用 [PLC Web API](web-api.md)。下载命令中的 `--stop`、`--start` 仍只控制相应的下载回调。
