# 在离线工程核对 S7-1200 G2 的 PWM

**当前能导出证据、预览差异、在新副本编译保存并重开核对。自动写回尚未开放。** 目标是 TIA Portal V21 系列。西门子在 [G2 的 V21 手册表 4-1](https://cache.industry.siemens.com/dl/files/039/109995039/att_1349044/v1/s71200G2_motion_control_function_manual_en-US_en-US.pdf#page=23)列出了 CPU 1214C DC/DC/DC、订货号 6ES7214-1AH50-0XB0 和固件 V4.1。工具按实际绑定的完整 `TypeIdentifier` 匹配，未把这一型号或示例地址写成默认值。

## 如何使用

在支持这些命令的版本中，`$desk` 指向安装程序目录内的 EXE。先在 `permissions` 核对工程、目标 PLC、CPU 型号及源文件根目录。工程需离线且已保存。下列操作相互独立，不要按顺序自动执行。

| 命令示例 | 工具权限 | 行为 |
| --- | --- | --- |
| `& $desk pwm-status --plc Bench` | `status`、`export` | 读取原工程，输出字段、来源、缺失项及原始证据。返回 0 仅表示已生成报告 |
| `& $desk pwm-preview --plc Bench Pwm.tsv` | 同上 | 对比当前值和目标值，列出缺失项、冲突及不允许的变化，不归档、不编译 |
| `& $desk pwm-verify --plc Bench Pwm.tsv` | `status`、`export`、`archive`、`trial` | 归档，在全新还原副本编译硬件与软件、保存、关闭、重开，逐项核对。不会把清单写入副本 |
| `& $desk pwm-apply --plc Bench Pwm.tsv` | 核验的全部权限及 `configure`、`compile` | 要求原工程界面已打开。本版没有可验证的 G2 写入映射，即使授权也只预检，返回非零，不开启写事务 |

`pwm-apply` 归入“组态配置”权限 `configure`，默认禁止。1.7.0 支持直接授权，全部依赖为 `Allow` 时工具不再弹窗，有 `Ask` 时同一请求合并确认一次。授权不会增加已核实的硬件字段。**仅核对 PWM 时无需开放组态配置、代码修改、副本修改、原工程编译或保存权限。** `pwm-verify` 在副本内的编译与保存由“副本验证”权限 `trial` 覆盖。

全部命令只选一台已绑定 PLC。不接受用户提供的工程、副本、设备属性名、导入、清理、下载或启停参数。不会改动用户程序、就绪标志或其他输出逻辑。没有调用内部接口或操作博图界面。

## 清单

UTF-8 TSV，首行为下列表头。用一个制表符分隔，列名和顺序固定。文件不超过 1 MiB，放在已配置的源目录内，命令使用相对路径。以下为两路合成测试，`CPU` 和 `Channel` 须按实际报告填写，端子及用途须按电气设计独立确认。

```tsv
PLC	CPU	Channel	Enabled	Mode	Terminal	TimeBase	Period	Scale	Initial	VariablePeriod	Length	Word	HardwareId
Bench	OrderNumber:Example/V1.0	Pulse_1	true	PWM	%Q0.6	us	2000	1000	0	false	2	%QW1000	266
Bench	OrderNumber:Example/V1.0	Pulse_2	true	PWM	%Q0.7	us	2000	1000	0	false	2	%QW1002	267
```

- 每份清单 1 至 8 项。通道名和硬件标识各自唯一。清单不自动扩展至其他通道。
- 两个开关只接受小写 `true`、`false`。目标模式只接受 `PWM`。时基为 `us` 或 `ms`，周期为 1 至 65535 的整数时基单位。示例 2000 µs 对应 500 Hz。标度为 100、1000 或 10000，初始脉宽为 0 至该满量程的整数。
- 本版清单模型采用固定周期 2 字节、运行时可变周期 6 字节，输出首字用 `%QW`，物理端子用 `%Q字节.位`，硬件标识为十进制整数 1 至 65535。以上为工具支持的输入子集，不能用来断言某一 CPU、输出端子或负载支持相应频率和模式。
- 对完整字节范围和单个位做重叠检查，包含不同位宽的别名、其他通道、已知普通输出及硬件占用。只有明确归属同一通道且范围完全一致的资源才可复用。设备输出区和实际端子用途无法区分时会保守报告归属不明。示例中误填 `%Q1.1`，若有普通输出占用或已知端子不符会报告冲突。缺少这些证据也不能通过核验。

## 读懂报告

查看控制台输出的本次目录。状态、预览和写入预检在“文档”下的 `OpennessDesk/Exports`，副本核验在 `OpennessDesk/Archives`。含清单时根目录保留原始字节 `PwmManifest.tsv`，记录中有 SHA-256。原工程输出位于 `Original`。核验成功运行到保存和重开时还会生成 `CopySaved`、`CopyReopened`，每个目录分别包含以下文件。

| 文件 | 如何判断 |
| --- | --- |
| `PwmStatus.tsv` | 每个候选通道列出 11 项。字段级访问为 `ReadOnly`、`ReadWrite` 或 `Unknown`，后者包括未公开、读取失败和归属无法确认 |
| `PwmEvidence.tsv` | 绑定 CPU、同设备各级设备项与通道、服务元数据、相关动态属性、CPU 注册地址和硬件标识、硬件常量与输出标签。SDK 的原始读写标志仅对该属性有效 |
| `PwmDiff.tsv` | 提供清单时逐项列出当前值、目标值、来源和 `Equal`、`Different` 或 `Unknown` |
| `PwmIssues.txt` | 汇总缺失证据、不一致和已知资源冲突。未能确认资源覆盖范围也会单独报告 |

`Hw_Pwm` 常量仅用于发现候选。其名称和值必须唯一，且由绑定 CPU 注册的硬件标识唯一对应一个设备项，才报告 `HardwareId`。设备项输出区还要与同 CPU 的注册地址唯一匹配，才报告 `Length`。长度为 2 或 6 时报告输出首字 `Word`，它只是待核对的脉宽字地址。**这三项均按只读处理，无法据此证明已启用 PWM。** 没有唯一映射时只保留原始证据。

本版未找到可验证的 `Enabled`、`Mode`、`Terminal`、`TimeBase`、`Period`、`Scale`、`Initial`、`VariablePeriod` 映射。这些字段保持 `Unknown`。没有经确认的高速资源和间接访问完整占用表。因此当前 G2 预览和核验会给出报告并返回非零，即使软件编译无错误。退出码 1 表示未通过或执行失败，2 表示命令参数错误，3 表示授权被拒或取消。保留报告时请按工程资料保护设备名、标签名和地址。

副本核验以 [Siemens 对编译对象的说明](https://docs.tia.siemens.cloud/r/en-us/v20/tia-portal-openness-api-for-automation-of-engineering-workflows/tia-portal-openness-api/functions-for-projects-and-project-data/compiling-a-project)和本机 V21 公开 SDK 为依据，先对选定 CPU 的 `DeviceItem` 调用 `ICompilable`，再对该 `PlcSoftware` 编译。日志分别标记 `COPY_HW_CPU_DeviceItem`、`COPY_SW_PlcSoftware`。范围不包括其他 PLC 或全工程重建。服务缺失、编译错误或警告均阻止保存，详细编译消息见控制台。重开仅针对本次副本，重新读取工程对象并按同一清单核对。该流程尚未在实际 V21 工程运行。

## 为什么写入仍被阻止

- [V21 动态特性](https://docs.tia.siemens.cloud/r/zh-cn/v21/tia-portal-openness-用于工程组态工作流自动化的-api/tia-portal-openness-api/常规函数/动态特性)和[批量更改硬件参数](https://docs.tia.siemens.cloud/r/en-us/v21/tia-portal-openness-api-for-automation-of-engineering-workflows/tia-portal-openness-api/functions-on-devices/bulk-changing-hardware-parameters)提供对象自述和已支持属性的访问方法。仍须确认具体型号、固件、对象层级、字段语义、单位和写入顺序。
- 检查了 V21 PublicAPI 的 Base、Step7 公开元数据及随附的《TIA Portal Openness Hardware parameters》2025 年 11 月版。第 45 至 46 页的同名 PWM 参数属于 S7-1500 条目，不能直接套用到 G2。未找到本型号板载脉冲发生器完整的公开读写契约。
- [V21 CAx 的 GSD/GSDML 自定义属性交换](https://docs.tia.siemens.cloud/r/en-us/v21/tia-portal-openness-api-for-automation-of-engineering-workflows/export/import/importing/exporting-hardware-data/export/import-aml-file-with-gsd/gsdml-custom-attributes)没有给出该 G2 板载发生器的字段映射。未采用猜测的 AML 偏移、整站替换或任意属性写入。

## 人工核对

1. 在离线设备视图选中报告对应的 CPU，核对订货号和固件。在脉冲发生器属性逐路核对启用、PTO/PWM 模式和实际输出端子。
2. 对照接线、普通输出变量、其他高速资源和工艺对象确认端子专用。检查硬件标识、输出起始字及完整占用范围，核对与程序引用的一致性。
3. 核对时基、周期、脉宽标度、初值与运行时周期选项。若需修改，由操作者另行授权、归档并在博图完成。保存、重开后再次逐项核对。
4. 将可读证据与博图属性页交叉检查。硬件和软件编译通过不验证实际波形。不要用虚拟 PLC 代替端子测量，见 [Siemens 对 G2 板载 I/O 仿真支持的限制](https://docs.tia.siemens.cloud/r/simatic_et_200sp_manual_collection_zhcn_21/general-information/cpu-function-manuals/s7-plcsim-advanced/restrictions-messages-and-solution/restricted-support-for-onboard-i/o-devices-with-s7-1200-g2-instances)。
