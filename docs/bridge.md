# 在离线原工程中连续设计

2.0.0 按操作和目标授权。操作者指定范围，AI 判断依赖、输入顺序及是否需要先归档或验证副本。OpennessDesk 核对授权、工程、PLC 和命令参数，调用博图并报告结果。以下均为虚构示例，直接命令仅经过离线回归，仍需在获准的 V21 测试工程中验证。

## 设置一次，按需调用

1. 在博图 V21 界面打开已绑定的原工程，保持所选 PLC 离线。由操作者在面板核对工程、PLC 列表和源文件根目录。若博图要求应用授权，由操作者完成。
2. 在“操作权限”的“离线”列中按需选择“直接授权”并保存。仅编程和编译可选代码修改 `program` 与编译下载 `deploy`。代码修改包含删除，离线编译不会下载。修改组态或 OPC UA 接口需要硬件组态 `hardware`，单独保存已有修改需要 `hardware` 和 `program`。仿真和实机两列可以保持禁止。
3. 在正常 Windows 会话中逐条执行命令，检查退出码和输出后再决定下一步。

```powershell
$desk = Join-Path $env:LOCALAPPDATA 'OpennessDesk\OpennessDesk.exe'
& $desk doctor
& $desk permissions
& $desk help
& $desk status --plc Lab
```

命令所需权限全部为 `Allow` 时，工具不弹确认框。有 `Ask` 时同一请求合并确认一次。有 `Deny`、权限失效或目标不符时停止。博图对应用的授权与 AI 宿主的执行审批各自独立。直接授权适用于同一 Windows 账户下可调用该 EXE 的程序，工程中已保存的各台 PLC 共用这套权限。详见[安全与授权](../SECURITY.md)。

## 读取和修改

以下调用都必须在命令名后写 `--plc` 和区分大小写的软件名称。它们不会附带归档、副本验证或下载。更多操作见[程序编辑](program.md)、[硬件组态](hardware.md)和[仿真运行](runtime.md)。

| 命令 | 所需权限 | 结果 |
| --- | --- | --- |
| `export --plc Lab --current` | 无 | 导出当前界面的工程快照，包含尚未保存的修改，不保存工程 |
| `references` | 无 | 返回原生交叉引用的源层级、方向、位置及访问方式 |
| `import` | 代码、类型、变量表需 `program`，OPC UA 接口需 `hardware`，混合输入两者都要 | 按参数顺序导入，不编译 |
| `delete` | `program` | 按参数顺序删除明确指定的对象，不编译 |
| `compile-only` | `deploy` | 默认编译 PLC 软件。`--types` 编译类型组，`--hardware` 请求 CPU 设备项编译服务，`--object` 指定一个块或类型 |
| `save` | `hardware` 和 `program` | 保存整个原工程 |

**导入、删除和编译默认不保存。** 它们会操作当前打开的工程，可以沿用之前尚未保存的修改。各条命令独立执行，后续失败不会撤销前面已提交的事务。

例如，先导入新类型、编译类型组，再导入使用者。所有文件路径相对于面板中保存的源目录。

```powershell
& $desk import --plc Lab udt:Frame.udt
& $desk compile-only --plc Lab --types
& $desk import --plc Lab scl:Decode.scl
& $desk compile-only --plc Lab
```

`CompileScope` 标明编译范围。检查 `errors`、`warnings` 和消息详情。编译错误会阻止同一命令中的保存，只有警告时仍可成功。CPU 设备项编译结果不能证明具体硬件参数已按设计设置。输入仍按[导入格式](../README.md#准备导入)核对，`tags:` 会覆盖导入变量表，使用前请对照整表。

需要在保存前查看结果时，使用 `& $desk export --plc Lab --current`，核对 `CurrentSession=True`、`Modified` 和 `manifest.tsv`。普通 `export` 仍要求工程没有未保存修改。导出快照供分析使用，不能替代可还原的工程归档。

## 按对象查询和删除

```powershell
& $desk references --plc Lab --object InstanceDB:12:State --object FB:8:Control --object UDT:Frame
```

每个 `--object` 只选一个普通用户对象。块写成 `类型:编号[:名称]`，支持 `OB`、`FC`、`FB`、`InstanceDB` 和 `GlobalDB`。省略名称时仅按种类和编号定位，建议带上预期名称，防止编号已被复用。UDT 用 `UDT:类型名`。单个标签用 `Tag:组/表:标签名`，根目录下的表写成 `Tag:表:标签名`。不支持通配符。

核对每个查询末尾的 `Complete=True` 和命令退出码。字段中的特殊字符用 URI 百分号编码。`References` 和 `Locations` 是服务报告的关系数和位置数。AI 需结合代码和接口声明判断方向、实例归属和保留使用方，另查动态寻址、HMI 和外部使用。查询成功不代表对象可删。

若看到 `Complete=False Check=Rejected`，本次查询不完整。`Peer=Unresolved Underlying=NotRead` 表示交叉引用对端缺少可定位信息，工具没有继续读取其底层对象。根据 `Query`、`Missing`、`Source` 和位置核查原始引用，不能把已有输出当成全部使用者。

仅在任务明确包含删除、已决定对象及顺序时执行，例如以下两个独立请求。

```powershell
& $desk delete --plc Lab --object InstanceDB:12:State --object FB:8:Control
& $desk delete --plc Lab --object Tag:Aux/Signals:Pilot
```

工具先定位本次请求的全部对象，在同一事务中逐项核对并调用原生删除，提交前核对剩余用户对象。它不按引用关系自动补项或重排，也不代查标签是否空闲。需要工具检查引用、绑定身份摘要并在副本实删验证时，可另选[受审退役流程](retire.md)。

## 按已绑定目标试编副本

普通 `trial` 使用离线列。加 `--bound` 时，工具按这台 PLC 已保存的完整绑定选择仿真或实机列，在本次还原副本试编。命令不会写回原工程、访问目标网络或下载。以下为带程序输入的示例。

```powershell
& $desk trial --plc Lab --bound scl:Decode.scl
```

| 目标 | 必需 | 有程序、类型或变量表输入时加选 | 有 OPC UA 输入时加选 |
| --- | --- | --- | --- |
| 仿真 | `sim-deploy` | `sim-program` | `sim-hardware` |
| 实机 | `physical-deploy` | `physical-program` | `physical-hardware` |

混合输入需同时开两项修改权限。若要分段导入类型，`--compile-types` 放在 `--bound` 后、输入文件前。仿真和实机的编译下载权限也覆盖该类目标的网络核对和下载。仅做离线设计时可直接用普通 `trial`，保持仿真和实机权限禁止。

## 何时保存

- **多步修改后**，先核实所有待保存改动都在任务范围内，再执行 `& $desk save --plc Lab`。这会保存**整个工程**，包括手工编辑和其他 PLC 的未保存修改。`--plc` 只选择此次命令的目标，不能限制博图的保存范围。
- **单步完成并保存**，在 PLC 名之后紧跟 `--save`，如 `& $desk import --plc Lab --save scl:Decode.scl`。`import`、`delete`、`compile-only` 都支持此选项，沿用相应操作的权限。开始时若工程已有未保存修改，请求会中止。导入或删除带 `--save` 时不会先编译。
- **需要预先归档或验证副本**，在工程无未保存改动时按任务选用 `archive`、`trial` 或[带副本验证的 apply](apply-import.md)。不要为了运行这些命令擅自保存或丢弃他人的修改。

退出码 `0` 表示该命令成功，`1` 表示执行失败，`2` 表示参数错误，`3` 表示授权被拒或取消。失败时核对阶段、`CommittedParts`、`Save` 和 `Modified`。提交后保存失败仍可能留下修改，保留当前会话及日志，查明状态后再决定下一步。
