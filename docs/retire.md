# 退役 PLC 块、UDT 和单个变量

本文介绍可选的受审清单流程。若 AI 已确定删除范围和顺序，可改用[直接查询与删除](bridge.md)，无需生成受审表。直接删除只操作当前打开的离线原工程，默认不保存。它不执行下述工程依赖核验。

**在受审清单流程中，`cleanup` 会删除并保存原工程中的对象。** `trial` 和 `trial-download` 只修改本次还原副本。后者会向已绑定的本机 Softbus 实例下载副本的全部软件。请按任务选用，切勿把下面的示例连成批处理。

| 操作 | 工具权限 | 结果 |
| --- | --- | --- |
| `inspect` | 无 | 只检查文件、格式及摘要，不连接博图，不验证实际引用或授权 |
| `trial --review-retire` | `deploy` | 编译还原副本并生成受审清单，不删除 |
| `trial --retire` | `program` 和 `deploy` | 只在副本删除、编译、保存和重开验证 |
| `trial-download --retire` | `sim-program` 和 `sim-deploy` | 副本验证通过后向已绑定的本机 Softbus 实例下载全部软件 |
| `cleanup --retire` | `program` 和 `deploy` | 本次副本实际删除并验证通过后，清理并保存整个离线原工程，不下载 |

带增量导入时，`trial` 的代码和类型输入需要 `program`，OPC UA 接口需要 `hardware`。`trial-download` 对应 `sim-program` 和 `sim-hardware`。混合输入须同时具备两类修改权限。`cleanup` 不接受增量导入。

2.1.0 的普通离线副本和原工程共用离线权限。若在 `trial --plc Lab` 后紧跟 `--bound` 做[定向试编](bridge.md#按已绑定目标试编副本)，则按绑定的仿真或实机列核对上表中的权限。仅在副本执行，不连接目标、不下载、不写回原工程。仿真下载另用 `trial-download`。

全部所需权限直接授权时不再确认，包括删除。有 `Ask` 时，同一请求合并确认一次，有 `Deny` 或授权到期则中止。执行前请核对工程、PLC、范围、顺序和摘要。升级后用 `permissions` 核对生效的权限，并从候选表重新预审。

## 1. 准备候选清单

以下为虚构示例。`$desk` 指向支持这些命令的安装版。用 `& $desk permissions` 核对工程、CPU 型号、PLC 软件名、源文件根目录和权限。所有退役命令都必须用 `--plc` 指定一台已保存的 PLC，区分大小写。连接博图时，原工程必须离线且无未保存改动。

把 `Old.tsv` 放在源文件根目录内，命令使用相对路径，拒绝重解析点。清单不超过 1 MiB，UTF-8 可带开头 BOM，换行用 LF 或 CRLF。列间用一个制表符，表头、顺序和大小写固定，不加空行或注释。

```tsv
PLC	Kind	Number	Name	Table	DataType	Address
Lab	OB	30	Cycle	-	-	-
Lab	FC	10	Measure	-	-	-
Lab	InstanceDB	10	State	-	-	-
Lab	FB	10	Control	-	-	-
Lab	FB	11	Stage	-	-	-
Lab	GlobalDB	24	Buffer	-	-	-
Lab	UDT	-	Frame	-	-	-
Lab	UDT	-	Packet	-	-	-
Lab	Tag	-	Lamp	Area/Flags	Bool	%M4.0
```

- **块**支持 `OB`、`FC`、`InstanceDB`、`GlobalDB`、`FB`。编号为无前导零的正整数，所有 DB 共用编号空间。核实实际对象种类，不能把实例 DB、数组 DB 或其他 DB 当成全局 DB。
- **PLC 用户数据类型**用 `UDT`，`Number` 填 `-`，`Name` 填精确的类型名。仅接受所选 PLC 普通类型组内可唯一核实、未保护且一致的 `PlcStruct`。不支持系统类型、软件单元内的类型、组或整组删除。全局 DB 和 UDT 目标如有关联库指纹、可见保护或安全标志、存在同名歧义或缺失接口指纹，均停止。
- 块和 UDT 的扩展后三列均填 `-`。名称不得重复、含通配符或与本次导入的块或类型同名。拒绝受保护目标和不支持的安全程序语言。
- **单个 PLC 变量**用 `Tag`，编号填 `-`。`Table` 为 PLC 变量表组下的相对表路径，层级用 `/`。只删指定变量，保留变量表。软件单元内的变量不能选作目标，仍参与地址重叠检查。
- 目标变量的 `LogicalAddress` 须允许读写，`IsSafety`、`ExternalAccessible`、`ExternalVisible`、`ExternalWritable` 均为假。根对象须唯一匹配，根及所有子项均无引用。即使引用方也列入清单，仍拒绝。地址与其他变量重叠或无法排除重叠时停止。

| `DataType` | `Address` 格式示例，区可为 `%I`、`%Q`、`%M` |
| --- | --- |
| `Bool` | `%M4.0`，位号 0 至 7 |
| `Byte`、`SInt`、`USInt`、`Char` | `%IB2` |
| `Word`、`Int`、`UInt` | `%MW6` |
| `DWord`、`DInt`、`UDInt`、`Real` | `%QD8` |

**清单兼容。** 块和 UDT 可用四列候选表 `PLC`、`Kind`、`Number`、`Name`。标签和下述多重实例链请用七列候选表。两种候选表对局部成员投影采用相同的核验规则。不得自行给旧受审表补列或移除证据列。

## 2. 预检、预审和人工复核

```powershell
& $desk inspect --plc Lab --review-retire Old.tsv
& $desk trial --plc Lab --review-retire Old.tsv
```

`trial` 从本次归档还原，检查导入前基线及编译后的身份和依赖。预审通过后在本次 `trial` 目录生成 `RetireReview.tsv`。按 `ReviewOnly` 日志中的路径和 SHA-256 找到文件。四列候选表通常生成六列受审表，七列候选表通常生成十列受审表。四列候选若有已证实的局部成员投影，会自动补齐占位列，生成扩展受审表。遇到下述 UDT 成员声明证据时，两种候选表都会生成十一列受审表。缺少必要证据的旧受审表必须重新预审。

| 受审列 | 复核内容 |
| --- | --- |
| `IdentitySHA256` | 64 位大写十六进制。绑定原工程路径、CPU、PLC 和对象身份。块包括组路径、名称、种类、编号、语言、实例归属和全部[V21 块指纹](https://docs.tia.siemens.cloud/r/en-us/v21/tia-portal-openness-api-for-automation-of-engineering-workflows/tia-portal-openness-api/functions-for-accessing-the-data-of-a-plc-device/blocks/changing-blocks-using-fingerprints)。变量包括表路径、名称、类型、地址、访问标记及多语言注释 |
| `ReferencedBy` | 按清单顺序用英文逗号连接直接引用方。块用 `Kind#Number`，类型用 `UDT#` 加转义后的名称，如 `UDT#Frame`。名称中的逗号和百分号分别编码为 `%2C` 和 `%25`。无引用填 `-`。标签必须为 `-` |
| `OwnerReadsSHA256` | 保留原列名，现绑定实例 DB 上已证明的局部读取及写入，包括成员路径、行列、方向和重复位置。其他行填 `-` |
| `DeclarationSHA256` | 按查询对象记录 UDT 成员声明摘要，保留位置、方向、重复次数和相关对象身份。若另查了清单外的所属 FB，该查询也计入相应实例行。没有声明证据的行填 `-` |

**引用方在前。** 假定示例中 `Cycle` 调用 `Measure`，两者都使用 `State` 并调用 `Control`，`State` 是 `Control` 的实例。则 `State` 的 `ReferencedBy` 为 `OB#30,FC#10`，`Control` 的为 `OB#30,FC#10,InstanceDB#10`。重复调用同一目标只计一个引用方。即使没有调用点，也要检查实例 DB 对所属 FB 的依赖。

工具逐层检查[V21 交叉引用](https://docs.tia.siemens.cloud/r/zh-cn/v21/tia-portal-openness-用于工程组态工作流自动化的-api/tia-portal-openness-api/plc-设备的数据访问函数/用于访问-plc-服务的函数/获取-step7-的交叉引用)的位置和方向。清单外对象对目标的引用、自引用、未解决的循环依赖或无法确认的实例归属都会阻止退役。工具不会自动补项、重排或解除引用。普通向外调用和已核实的共享 UDT 不要求一同退役。

**数据依赖示例。** 若 `Buffer` 使用 `Frame`，`Frame` 内嵌 `Packet`，顺序为 `Buffer → Frame → Packet`。在仅有这两条边时，后两项的 `ReferencedBy` 依次为 `GlobalDB#24`、`UDT#Frame`。如果保留的块、类型或标签仍使用 `Packet`，应把 `Packet` 留在工程中。不得为了通过预审擅自把保留对象加入清单。

工具核实[交叉引用服务](https://docs.tia.siemens.cloud/r/zh-cn/v21/tia-portal-openness-用于工程组态工作流自动化的-api/tia-portal-openness-api/plc-设备的数据访问函数/用于访问-plc-服务的函数/访问-step7-上的交叉引用服务)返回的对象与当前 PLC 清点结果一致。使用方的 `Uses` 或 `InstanceType` 与类型侧的 `UsedBy` 或 `TypeInstance` 形成使用方到类型的依赖。另查实例的 `InstanceOfName` 和标签类型。UDT 身份绑定工程、CPU、PLC、分组、命名空间、名称及所有原生指纹。缺少可核实的根、代理、方向、成员归属或服务时停止。全局 DB 和 UDT 的成员访问始终保留依赖。

- **实例声明。** 仅当实例归属、块根对象、名称和关系均匹配，且类型关系明确为 `Declaration` 时，才把表面反向的声明归入“实例 DB → 所属 FB”。日志保留 `Rule=InstanceDeclaration` 及原方向 `Raw`。
- **多重实例投影。** 若 `Control` 内声明了 `Stage` 的实例，交叉引用也可能显示 `State → Stage`。扩展表要求从所属 FB 出发，能用清单内的直接 FB 实例声明逐级证明该路径。只接受方向正确的根类型关系及 `Declaration` 或 `Multiinstance`。该关系的诊断信息包含 `Rule=MultiInstance Path=FB#10→FB#11`。这条依赖仍计入 `Stage` 的引用方，本例为 `InstanceDB#10,FB#10`。普通调用、同名对象或共享 UDT 不能证明该路径。
- **所属 FB 局部成员投影。** 例如 `#Memo` 和 `#Pack.Bin := ...`，仅接受同一清单内的实例 DB 与所属 FB。先核对同 PLC 的根对象、`InstanceOfName` 和直接 `InstanceType` 声明。成员侧必须是 `UsedBy` 的 `Read` 或 `Write`，无真实别名代理，完整成员路径与相对名逐层匹配。日志里的 `Direct` 单独不能证明这是局部访问。
- **位置证据。** 工具在事务外临时导出两个块的 V21 XML。只支持优化访问的单编译单元 SCL FB、简单 ASCII 标识符、双方声明一致的 `Static`、`Output` 及可展开的嵌套结构。用 `Ln`、`Cl` 精确匹配结构化 `LocalVariable`、路径和读写方向。顶层坐标在 `#`，嵌套坐标在末级成员起点。核实后记录 `Rule=LocalProjection`，单独绑定证据，删除前复查两个块的指纹、引用和位置摘要。
- **拒绝边界。** 显式全限定实例访问、另一个实例、FB 侧另报的实际访问和外部使用者不能按局部投影折叠。缺少坐标、代理冲突、路径不全、动态局部下标、复合写入、不支持的语法或无法证明的别名都不能获得该例外。不要通过删除证据列、倒排真实环或放宽权限规避检查。

核对 OB 的事件替代逻辑、实例数据、动态寻址、HMI、外部访问和订阅。交叉引用只能反映工具能读取的关系。核对后将受审文件原样复制到已保存的源目录，再运行 `& $desk inspect --plc Lab --retire RetireReview.tsv`。文件哈希用于比对原始字节，不能代替操作授权。

### UDT 成员声明核验

使用上面的四列或七列候选表。只预审时，执行完第 2 节的 `inspect` 和 `trial --review-retire` 后停下，核对 `ReviewOnly` 和受审表。没有生成表时，从候选表重新开始。

例如实例 DB `State` 的所属 FB 为 `Control`，两者的静态成员 `Memo` 都声明为 `"Packet"`。交叉引用可能把 `Memo` 写在 `ReferencedAsName` 中，同时给出 `@"Control".Memo ▶ Data type`。工具按位置逐条检查。

1. 使用方的 `InstanceType` 或类型根的反向 `TypeInstance` 必须带 `Declaration`。核实当前 PLC 根对象、对端代理、精确名称、方向及成员路径。相对名不能带别名代理、地址或其他位置。单独出现同名成员不能证明归属。显式读写和其他位置分别处理。
2. 用本次 V21 单对象 XML 核对接口分区、成员层级、类型名及有序字段布局。实例 DB 还需要唯一所属 FB、直接根实例关系、`InstanceOfName` 及一致的成员声明子树。FC 可核对 `InOut` 和 `Temp`。全局 DB、UDT 和嵌套结构逐层核对。经过具名 UDT 时，每层都须取得对应的独立类型定义和指纹。
3. 日志中的 `Rule=UdtDeclaration` 保留原始方向、位置和类型。示例中即使只有实例 DB 报告，仍记录 `State → Packet` 和 `Control → Packet`，并保留 `State → Control`。若全部获准退役，顺序为 `State → Control → Packet`。若保留 FB，须保留它使用的类型。中间类型的依赖见 `NestedDeclaration`。同一类型用在多个字段时，`ReferencedBy` 只列一次引用方，摘要保留每个位置。
4. 预审通过时查找 `ReviewFormat=Declaration`。工具在两次预检、预审副本重开后核对证据。执行受审清单时在逐项删除前复核仍应存在的声明，包括只有类型侧报告的位置。事务内只复用与当前指纹匹配的本次证据，禁止补导 XML。`cleanup` 仍须通过本次副本实删复核并具备离线 `program` 和 `deploy` 权限。

当前仅核验明确的相对成员路径、带引号的无命名空间类型及定长一维 UDT 数组声明，如 `Array[1..5] of "Packet"`。不解析动态下标或猜测其他语言的位置格式。缺少成员层级、类型身份、代理或一致的 XML 时停止，检查 `Check=Rejected`、`Query`、`Source`、`AliasName` 和 `ReferenceLocation`。若实际接口返回了其他形态，保留本地诊断供核查。预审失败不代表后续行已查完。

## 3. 按目标执行

**只验证副本**时使用以下命令。

```powershell
& $desk trial --plc Lab --retire RetireReview.tsv
```

如需增量导入，在 `inspect`、预审和副本执行命令末尾追加相同输入，例如 `scl:New.scl`，逐项核对路径、顺序和摘要。受审清单不绑定增量文件。导入前已存在的外部引用会直接阻止执行。含 `Tag` 时禁止同时导入 `tags:` 变量表。需要分段编译时，`inspect` 和 `trial` 可在 PLC 名后、退役选项前加 `--compile-types`，文件先列全部类型，再列其他输入。

**仅在另获本机仿真下载许可时**使用下列命令。原工程须已在博图界面打开。仅接受绑定的本机 Softbus 实例，不接受实体 PLC、TCP/IP 仿真、现成副本或 `--compile-types`。仅当任务明确要求允许下载时启停，才将 `--stop`、`--start` 放在 `--retire` 之前。启停回调包含在 `sim-deploy` 中。

```powershell
& $desk trial-download --plc Lab --retire RetireReview.tsv
```

**仅在明确获准删除并保存原工程时**使用 `cleanup`。先在博图 V21 界面打开已绑定的原工程，确保只有一个匹配的会话。此命令只接受以下参数组合，禁止附加导入、预审、下载和启停。`apply`、`compile`、常规 `download-*` 均不接受退役选项。

```powershell
& $desk cleanup --plc Lab --retire RetireReview.tsv
```

1. 工具取得独占访问，核对原工程、CPU 和 PLC，把本次确认的清单原始字节存为 `CleanupManifest.tsv`。核对对象与引用后，创建写前归档 `Before.zap21` 并记录摘要。
2. 从本次归档还原新副本，按清单逐项实际删除，核对保留块和变量。涉及全局 DB 或 UDT 时也核对保留类型的身份。编译、保存、关闭并重开副本，在复编前后再次核对。编译错误、警告或对象不一致即停止。先前的 `trial` 或同一文件的其他执行不能复用。
3. 重新核对并以只读方式锁定源清单和写前归档，复核授权和原工程基线。即使只删块，`cleanup` 也会将 PLC 变量纳入基线。仅在本次副本和原工程的 `BaselineSHA256` 及受审结果一致后，才记录 `RehearsalVerified`，进入原工程删除事务。逐项检查身份、剩余引用和权限，提交前核对保留对象，防止连带删除或更改。
4. 事务释放后编译原工程，与副本比较块和类型清单。保存后在原窗口复核保留对象，生成 `Final.zap21`。工具只重开副本，原工程窗口保持打开。

## 4. 核对结果和恢复

按命令、`ManifestSHA256` 和时间定位日志，区分 `scope=Copy` 与 `scope=Original`。本次目录见 `CleanupBaseline` 的 `Folder`，通常在“文档”下的 `OpennessDesk/Archives`。成功时应能核对 `stage=Saved Check=Passed`、`Final.zap21` 摘要、`CleanupCompleted`、原窗口连接释放结果和 `ExitCode=0`。`Check=Started`、`DeleteReturned` 或副本成功都不能证明原工程已保存。

| 观察结果 | 处理 |
| --- | --- |
| 预审或依赖被拒绝 | 核对 `Query`、`Scope`、`Source`、`ReferenceType`、`Access`、`ReferenceLocation` 及 `Opposite`。图已完整取得时按 `Check=Rejected` 查看每组冲突。身份或引用证据获取失败会立即停止，修正后重新预审 |
| `Peer=Unresolved Underlying=NotRead` | 对端设备、名称或位置信息不完整，未读取该对端的底层对象。检查 `Missing`、源路径和全部位置。即使同一对象另有正常位置，仍保留这条未核实的引用，不能据此删除 |
| `Transaction=CommitUnknown`、`DisposeFailed` 或 `CommittedParts` 大于零但未保存 | 保持原界面打开，核对同一 PID、工程、PLC 和 `Modified`。勿直接保存、丢弃或重试。获准时用 `status --plc Lab` 辅助核查，结构摘要无法证明已回滚 |
| `Save=Called` 或 `Returned` | 保存结果或保存后复核未确认。`Save=Verified` 表示保存和复核已完成，此后即使最终归档或断开失败，也不能假设原工程未改变 |
| 仿真下载提交后异常 | 核对博图、回调及 `CPUActual`，不得假定仿真目标未改变 |

**失败不会自动还原。** 保留日志、清单、归档及副本。需要恢复时，由操作者核对 `Before.zap21` 的路径和 SHA-256，另行授权后还原到独立目录比对，再决定如何处理原工程。不要用副本直接覆盖原工程。分享日志前请脱敏。

离线合成测试覆盖清单、权限、依赖、事务和重开差异。目标工程中的指纹、交叉引用、删除后的刷新行为和 Softbus 下载仍需在获准环境中验证。缺少必要证据时停止。
