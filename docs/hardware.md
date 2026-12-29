# 2.1.0 离线硬件组态

`hw-*` 命令直接操作博图 V21 界面中已打开的离线工程。用 `--plc` 指定已绑定的 PLC 软件名，工具核对 CPU 类型及所属设备。对象路径只能从这台设备出发。硬件目录为博图目录，现有子网列表来自当前工程。使用者和 AI 决定参数、单位、模块兼容性、端子占用和变更顺序。

硬件命令的行为以本机 V21 PublicAPI 的公开接口及实际返回值为准。本版已做 SDK 静态核对和合成离线回归，尚未在真实博图会话、设备或仿真中验证。以下示例使用虚构名称和参数，按需逐条调用。

## 授权和保存

- 离线读取无需额外工具授权。离线写入仅需 `hardware`。直接授权后无工具确认弹窗，`Ask` 时按本次请求确认。Windows、博图应用授权及调用宿主的限制仍然有效。
- 每条写命令独立执行事务，提交前回读。默认不保存、不归档、不试编，也不下载或启停。带 `--save` 时使用本次写入的权限，要求开始时无未保存改动。选项紧跟 PLC 名。只读命令不接受 `--save`。
- 需要编译时另用 `compile-only --plc Lab --hardware` 请求 CPU 设备项编译，或 `compile-only --plc Lab` 编译 PLC 软件，均需离线 `deploy`。核对输出中的 `CompileScope`、错误和警告。
- 多次编辑后单独调用 `save --plc Lab` 会保存**整个工程**，包括手工编辑和其他 PLC 的改动，需要 `hardware` 和 `program`。先确认全部修改均在本次任务范围内。后续命令失败不会撤回此前已提交的事务。

## 先列出硬件和可用属性

```powershell
$desk = Join-Path $env:LOCALAPPDATA 'OpennessDesk\OpennessDesk.exe'
& $desk permissions
& $desk hw-tree --plc Lab
& $desk hw-show --plc Lab device
& $desk hw-export --plc Lab | Set-Content -Encoding UTF8 .\Lab-hardware.txt
& $desk hw-subnets --plc Lab
```

`hw-tree` 列出设备项、硬件标识、地址、通道、网络接口及节点、端口、I/O 控制器与连接器、传输区、本地地址和支持的硬件服务。`SelectedCpu=True` 标明选中 CPU。`Skipped=OtherPlc` 标明跳过同一设备内其他 PLC 的分支。端口和传输区不会沿伙伴连接展开。`TreeComplete=False` 或 `Unavailable` 表示部分对象读取失败，不能据此判定设备没有该能力。

**原样复制 `Path`**，保留大小写及其中的百分号编码。路径起点为 `device`，设备项按位置号和名称标识。例如 `device/item:0:Station/item:1:Output%201` 中的模块名是 `Output 1`。新建、重命名、移动、变更地址或类型后请重新运行 `hw-tree`。当对象不存在、路径不唯一或种类不符时，工具会停止。

| 命令和参数 | 输出 |
| --- | --- |
| `hw-export [路径]` | 递归输出选定分支，省略路径时从整台设备开始。结果写到标准输出，可重定向保存 |
| `hw-show <路径>` | 只列该对象的公开属性、组合和服务，提供可继续查询的路径 |
| `hw-read <路径> <属性> [<路径> <属性> ...]` | 按输入顺序精确查询一个或多个属性。缺失、重名或原生读取出错时命令失败 |

每条属性记录带有对象 `Path` 和属性名 `Attribute`。`Source=GetAttributeInfos` 表明权限及类型元数据来自当前对象。`Types` 是候选或已读出的类型，`ValueType` 为这次 `GetAttribute` 返回的实际类型，`Value` 为原值的文本表示。`Choices` 列出枚举成员，实际可用选项仍由模块和当前模式决定。单个 `<类型名>` 是复杂值的占位符。

- `Access` 是 SDK 报告的访问方式。`CanSet=True` 表明该字段具有双向访问能力和工具能转换的类型。具体值、组合和范围是否可用，以实际写入与回读为准。`Unreadable=True` 表示未提供读权限。
- `GroupPath` 指向由公开属性返回的 `StructuredData` 或 `TableData`。前者可继续读取成员，后者按当前顺序从 `/row:0` 展开已有行。属性组支持嵌套。超过 32 层会报告 `DepthLimit`。本版不增删表行。
- `ServicePath` 给出支持展开的服务路径。除网络接口外，工具按实际声明展开 GSD 设备和模块、地址和硬件标识控制器、前面板显示、IM 连接、资源分配、PC 接口分配和 MRP 实例服务。`ServicePath=-` 的其他服务只报告类型。工具不接受调用者指定的 CLR 类型、方法或任意服务调用。
- `ExportComplete=False` 时请查找 `Unavailable` 和对应的 `Path`。`ExportComplete=True` 只表示已遍历范围内的查询未报错。未公开的组态项、主动隐藏的值和未展开的服务不会因此变成已知参数。

路径原样传入。其他字段传参时应先将 URI 百分号编码还原，例如 `[Uri]::UnescapeDataString('Output%201')`。导出和查询会跳过名称中识别到的密码、密钥、令牌等敏感字段，标为 `[hidden]`。日志记录写操作、属性前后值和回读结果，对识别出的敏感属性隐藏值，GSD 写入仅记录位置、长度及核对结果。工程名称、网络参数、目录结果、自由文本和 GSD 原始数据仍可能包含敏感信息，请妥善保管命令输出和日志，不要在命令行输入凭据。

## 修改公开属性

```powershell
$address = 'device/item:0:Station/item:1:Output%201/address:Output:4'
& $desk hw-show --plc Lab $address
# 仅在实际对象公开 StartAddress 且可读写，并已核对目标地址后执行
& $desk hw-set --plc Lab $address StartAddress 12
& $desk hw-tree --plc Lab
```

`hw-set <路径> <属性> <值> [<属性> <值> ...]` 对同一对象调用 `SetAttributes`。各属性须由 `GetAttributeInfos` 报告为 `ReadWrite`，名称精确匹配且不得重复。工具先检查本批属性及参数类型，再批量设置，最后逐项重新读取并比较。`Match=False`、字段缺失、原生异常或授权变化都会阻止正常提交。若更换模式后才出现其他参数，应先设置模式，重新查询后再决定下一批。

`hw-write <路径> <属性> <值> [<路径> <属性> <值> ...]` 在同一个事务内修改多个对象。以下示例使用虚构的通道和表字段。请先从实际导出复制路径，核对类型、单位和行内容。

```powershell
$channel = 'device/item:0:Station/item:1:Output%201/channel:Output:Digital:2'
& $desk hw-export --plc Lab $channel
$row = "$channel/attribute:Output%2FSettings/row:0"
& $desk hw-read --plc Lab $channel FilterEnabled $row Interval
& $desk hw-write --plc Lab $channel FilterEnabled true $row Interval 20
& $desk hw-read --plc Lab $channel FilterEnabled $row Interval
```

所有对象和属性会先统一查找和转换，随后按指定顺序执行，相邻的同一路径合并为一次设置。一个路径与属性的组合只能出现一次，多个路径不能指向同一对象。最后一批写完后重新核对**全部**属性，避免后写覆盖前值。嵌套属性组和表行还会重新按路径解析并核对对象身份。表行顺序和名称可能随其他编辑变化，不能把索引当作跨会话的固定标识。会改变路径或重建属性组的修改宜单独执行，再重新导出。

接受字符串、单字符、布尔值（`true`、`false`、`1`、`0`）、十进制整数、有限浮点数和小数（小数点用 `.`）、枚举精确名称、时间间隔（`c` 格式）、日期时间（`O` 格式）、GUID 和连续十六进制字节串。标志枚举可用逗号连接名称。没有已知标量类型、只写且无法核对或未公开的字段无法通过此命令设置。

## 模块、网络和 GSD 命令

完整语法为 `& $desk 命令 --plc Lab [--save] 参数`。命令中的型号是实际 `TypeIdentifier`。容器、模块、节点、端口均填写对应的 `Path`，位置号从 `hw-slots` 获取。

| 命令和参数 | 范围与回读 |
| --- | --- |
| `hw-catalog <过滤词> [兼容型号标识]` | 只读。通过当前会话的硬件目录查找型号、订货号、版本及目录路径 |
| `hw-slots <容器>` | 只读。列出 `GetPlugLocations` 返回的位置号和标签 |
| `hw-plug <容器> <型号> <模块名> <位置号>` | 检查 `CanPlugNew` 后插入，核对模块名、位置、容器和型号 |
| `hw-move <模块> <容器> <位置号>` | 检查 `CanPlugMove` 后移动，核对目标设备、容器、位置和型号 |
| `hw-copy <模块> <容器> <位置号>` | 检查 `CanPlugCopy` 后复制，报告博图分配的名称 |
| `hw-change <模块> <新型号>` | 调用 `ChangeType`，在原路径核对型号 |
| `hw-remove <模块>` | 删除该模块并核对原路径不再存在。模块的下级对象也可能被移除 |
| `hw-subnets` | 只读。列出工程现有子网名、类型和标识 |
| `hw-connect <节点> <子网名>` | 连接精确匹配的现有子网并核对节点实际连接 |
| `hw-new-subnet <节点> <子网名>` | 新建工程子网并将该节点连接到新子网，核对连接对象和名称 |
| `hw-disconnect <节点>` | 断开该节点与子网的连接，核对连接已解除 |
| `hw-link <端口> <对端端口>`、`hw-unlink <端口> <对端端口>` | 建立或断开选定设备内两个端口的拓扑连接，核对两端状态 |
| `hw-gsd-read <模块> <记录号> <字节偏移> <长度>` | 只读。要求模块提供 `GsdDeviceItem` 服务，输出指定记录的十六进制数据 |
| `hw-gsd-write <模块> <记录号> <字节偏移> <十六进制字节串>` | 调用公开的 `SetPrmData` 后用 `GetPrmData` 对照字节。以模块厂商资料确定记录结构和偏移 |

移动、复制、更换或删除仅用于独立模块，含软件容器的设备项及其上级不能按普通模块处理。设备外的其他站点不会作为该 PLC 的可写路径展开。子网变动可能影响其他站点的通信，修改设备地址后需另行核对已有网络绑定。工具不会自动切换设备目标。

## PWM、PTO 和高速计数器

旧 `pwm-status --plc Lab` 现为 `hw-export --plc Lab` 的兼容入口，返回通用硬件记录。旧 `pwm-preview`、`pwm-verify`、`pwm-apply` 不再执行专项表，也不会自动转换旧参数。迁移时先导出设备和通道，再用 `hw-read` 核对实际字段。确认属性可用后可调用 `hw-set` 或 `hw-write`，另行编译、保存、重开后按新路径查询。

Siemens 的 [V21 硬件说明](https://docs.tia.siemens.cloud/r/en-us/v21/what-s-new-in-tia-portal/what-s-new-in-v21/hardware-configuration)列出了 S7-1200 G2 的高速计数器和脉冲发生器。V21 公共 SDK 包含 `PwmOutputFormat`、`HscCountingEvent` 等枚举。本次核查没有找到可保证完整读写 G2 内置 PWM、PTO 或 HSC 参数的通用服务或交换格式。仅凭 SDK 中某个枚举、硬件标识、输出字地址、通道名或编译结果，无法得知当前 CPU 的启用状态、模式、端子、时基、周期、脉宽或计数方式。

[公开属性查询](https://docs.tia.siemens.cloud/r/en-us/v21/tia-portal-openness-api-for-automation-of-engineering-workflows/tia-portal-openness-api/general-functions/read-operations-for-attributes)和[模块通道](https://docs.tia.siemens.cloud/r/en-us/v21/tia-portal-openness-api-for-automation-of-engineering-workflows/tia-portal-openness-api/functions-for-accessing-devices-networks-and-connections/accessing-the-channels-of-a-module?contentId=GZUdRth01FO74WYuIha1nQ)以实际设备返回为准。Siemens 的[结构化表行示例](https://docs.tia.siemens.cloud/r/en-us/v20/tia-portal-openness-api-for-automation-of-engineering-workflows/tia-portal-openness-api/functions-for-accessing-the-data-of-a-plc-device/functions-for-accessing-plc-service/assigning-project-language-to-plc)说明了 `TableData.Rows` 的用法。[V21 CAx 数据交换](https://docs.tia.siemens.cloud/r/en-us/v21/editing-projects/creating-and-managing-projects/importing-and-exporting-cax-data)通常只带硬件结构、地址和网络等信息，未包含参数赋值。[CAx 自定义属性选项](https://docs.tia.siemens.cloud/r/en-us/v21/introduction-to-the-tia-portal/setting-the-tia-portal/overview-of-the-cax-settings)针对 GSD/GSDML 模块参数。不能把它或 GSD 记录接口当作 CPU 内置参数映射。

缺项时记录型号、固件、路径及未见的字段，在博图相应属性页核对。工具不会推测配置、修改用户程序或模拟界面点击。事务内回读仅说明当前离线对象返回的值，保存重开后的保留情况及真实输出需另行验证。
