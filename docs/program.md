# 在打开的离线工程中编辑程序对象

适用于 OpennessDesk 2.0.0。先在博图界面打开绑定的 V21 工程并保持离线。用 `permissions` 确认工程、PLC 名、源目录和当前权限。以下命令中的 `Bench`、对象、地址和数值均为示例，每行独立使用。

**离线代码修改 `program` 包括删除。** 直接编辑不会自动检查引用、安排依赖、预编译、下载或保存。AI 或操作者决定改动范围与执行次序。需要归档时先执行 `archive`。要验证副本可用 [trial 和 apply](apply-import.md)，需要按引用和清单核对删除时可用[严格退役](retire.md)。

- 使用 `--plc` 精确选中已保存的 PLC。写入成功后，默认只提交到当前博图会话。可紧跟 `--save`，沿用本次权限并在成功时保存。工程开始时如有未保存修改，带 `--save` 的操作停止。
- 单独执行 `save --plc Bench` 会保存整个工程，包括手动编辑及其他 PLC 的修改，需要离线 `hardware` 和 `program`。未确认修改来源时请先检查状态。
- 只读命令不需要单独开启权限。编译使用离线 `deploy`，即使绑定了真实 PLC 也不会下载。直接授权无需再确认。多项每次确认合并为一次。
- 每次命令只操作指定对象或指定源内的声明。退出码 0 表示命令成功，1 为执行失败，2 为参数错误，3 为被拒绝或取消。失败时检查命令记录、事务及保存状态，勿盲目重试。

## 查看和定位

```powershell
OpennessDesk.exe plc-list --plc Bench
OpennessDesk.exe plc-show --plc Bench FB:8:Valve
OpennessDesk.exe plc-show --plc Bench GlobalDB:15:Settings
OpennessDesk.exe plc-show --plc Bench Member:GlobalDB:15:Settings:Limit
OpennessDesk.exe references --plc Bench --object FB:8:Valve
```

`plc-list` 列出用户组、程序块、UDT、变量表、变量、常量和外部源。组路径从各自的根组开始，用 `/` 分隔，含空格时将整个参数放入引号。`plc-show` 返回当前对象公开的属性和访问模式。对 DB 还会列出接口公开的成员名。只接受对象实际返回的成员名，不推断成员别名或绝对地址。

| 对象 | 示例 |
| --- | --- |
| 程序块 | `OB:1:Cycle`、`FB:8:Valve`、`FC:4:Filter`、`InstanceDB:9:ValveData`、`GlobalDB:15:Settings` |
| 类型 | `UDT:Config` |
| 组 | `BlockGroup:Units`、`TypeGroup:Records`、`TagGroup:IO`、`SourceGroup:Sources` |
| 表、变量、常量 | `Table:IO/Signals`、`Tag:IO/Signals:Ready`、`Constant:IO/Signals:Max` |
| 外部源 | `Source:Sources/Valve.scl` |

引用服务无法定位对端时返回 `Check=Rejected` 和缺失项。此结果不代表没有引用。直接删除仍使用[指定清单和次序](bridge.md)。

## 新建、改名和删除

```powershell
OpennessDesk.exe plc-create --plc Bench --save BlockGroup:Units
OpennessDesk.exe plc-create --plc Bench FB:8:Valve SCL Units
OpennessDesk.exe plc-create --plc Bench InstanceDB:9:ValveData Valve Units
OpennessDesk.exe plc-create --plc Bench TagGroup:IO
OpennessDesk.exe plc-create --plc Bench Table:IO/Signals
OpennessDesk.exe plc-create --plc Bench Tag:IO/Signals:Ready Bool %I0.0
OpennessDesk.exe plc-create --plc Bench Constant:IO/Signals:Max Int 12
OpennessDesk.exe rename --plc Bench FB:8:Valve ValveControl
OpennessDesk.exe plc-set --plc Bench Tag:IO/Signals:Ready LogicalAddress %I0.1
OpennessDesk.exe plc-set --plc Bench Constant:IO/Signals:Max Value 16
OpennessDesk.exe plc-remove --plc Bench Constant:IO/Signals:Max
OpennessDesk.exe delete --plc Bench --object Tag:IO/Signals:Ready
```

`plc-create` 要求父组或表已存在。FB 指定语言 `SCL`、`LAD`、`FBD` 或 `STL`，实例 DB 指定所属 FB 名，最后可给出已有的块组路径。实际可用语言和编号以当前 CPU 和博图返回为准。OB、FC、全局 DB、UDT 以及带完整代码的 FB 用 `import` 导入源文件或 XML。变量和常量分别提供数据类型及地址或值。

`rename` 写入名称，`plc-set` 修改单个公开可读写属性，按原属性类型转换并回读。表和组的删除用 `plc-remove`，仅接受空组、非默认空表、单个用户常量或外部源。不会递归清空。程序块、类型和变量的删除使用 `delete --object`。

## DB 起始值与跨组重建

```powershell
OpennessDesk.exe db-start --plc Bench GlobalDB:15:Settings Control/Limit 50
OpennessDesk.exe move-recreate --plc Bench FB:8:Valve Units/Valves
OpennessDesk.exe move-recreate --plc Bench UDT:Config /
```

- `db-start` 对全局 DB 的 V21 Interface/v5 导出按 Static 区下的成员逐层定位。使用 `/` 分隔内嵌结构。只处理直接可定位的叶成员标量，不展开数组元素、实例 DB 或共享类型。以博图 XML 中的值格式输入。导入后核对整个导出对象。此操作仅改离线起始值。
- **`move-recreate` 会删除旧对象并在目标组重新导入。内部对象标识可能改变。** 仅接受带名称和编号的用户块或 UDT。第二个参数是已有组路径，根组写 `/`。需要保留内部标识或工程外关联时请勿使用。操作前可先归档并核对引用。
- 两条命令都在当前事务内使用本次导出的单个对象，保留 `Before.xml`、`Input.xml` 和成功导出时的 `After.xml`。按名称、类型、块号、组和 XML 内容核对，博图拒绝、字段缺失、格式归一后回读不一致均不请求提交。XML 相同不能证明工程外引用不受影响。

## 外部源和编译

```powershell
OpennessDesk.exe source-add --plc Bench Source:Sources/Valve.scl units/Valve.scl
OpennessDesk.exe source-generate --plc Bench Source:Sources/Valve.scl
OpennessDesk.exe compile-only --plc Bench --object FB:8:Valve
OpennessDesk.exe compile-only --plc Bench --types
OpennessDesk.exe compile-only --plc Bench --hardware
OpennessDesk.exe compile-only --plc Bench
```

`source-add` 从绑定源目录读取相对路径的 SCL 或 UDT，捕获字节并记录摘要，保留为工程内外部源。`source-generate` 按选定的工程内源生成其所有声明，先核对源内容及覆盖范围。直接按文件导入且无需保留工程内源时，使用 `import`。

`compile-only --object` 请求指定对象的原生编译服务。服务缺失时明确停止，不会自动扩大编译范围。其余三种形式分别请求类型组、CPU 设备项和 PLC 软件编译。程序报告范围、错误和警告，实际编译依赖由博图决定。

本版在 V21 公共 SDK 上编译，并使用合成数据验证命令、授权、参数、起始值处理及事务失败分支。未对真实博图工程进行写入或回读实测。
