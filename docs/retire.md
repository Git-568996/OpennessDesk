# 在还原副本上退役 PLC 块

适用于把一组旧程序块从试编副本中移除，同时按需导入新程序。每次 `trial` 或 `trial-download` 都从本次原工程归档重新还原。原工程只用于核对和归档。不会把副本改动写回原工程。

## 先列出候选块

在已保存的源文件根目录中准备 `Old.tsv`。下面的名称和依赖仅为示例。使用 UTF-8，允许文件头 BOM，列间用一个制表符。表头、大小写和列数固定，不加空行或注释。路径须是根目录内的相对路径，拒绝重解析点。输入上限为 1 MiB。

```tsv
PLC	Kind	Number	Name
Lab	OB	30	OldCycle
Lab	InstanceDB	12	OldState
Lab	FB	12	OldLogic
```

- `PLC` 必须与命令中 `--plc` 指定的已保存 PLC 软件名逐字相同。每次只允许一台。
- `Kind` 只允许 `OB`、`InstanceDB`、`FB`。不接受泛称 `DB`、全局 DB、FC、类型、组、系统块、受保护的目标或安全程序语言。`Number` 是不带符号和前导零的正整数。
- `Name` 为完整块名，不支持通配符。不允许重名、同类同号或与增量导入的块重名。DB 共用编号空间。已知编号冲突的块 XML 会在文件预检时报错。博图实际分配的块号还会在副本上核对。
- 按删除顺序列出，**先列引用方**。本例为 OB 使用实例 DB 并调用 FB，实例 DB 属于该 FB。所有引用方均须列在被引用块之前，包括未被代码调用的实例 DB。工具不自动补齐、重排、递归删除或解除引用。

## 预检和预审

以下每行单独执行。`$desk` 指向已获许可且支持此功能的安装版。`scl:New.scl` 表示可选的普通增量输入，仅退役时省略。多个输入的顺序沿用试编规则。

```powershell
& $desk inspect --plc Lab --review-retire Old.tsv scl:New.scl
& $desk trial --plc Lab --review-retire Old.tsv scl:New.scl
```

`inspect` 只检查文件、命名、引用方列的格式和顺序，列出本次清单及输入的 SHA-256。它不连接博图，无法证明实际依赖关系、身份或授权有效。

`trial --review-retire` 需要 `trial` 和 `archive`。程序在本次副本中核对候选块，执行指定增量导入、编译和重开复核，不执行删除或下载。预审通过后，在本次 `trial` 目录新建 `RetireReview.tsv`，控制台和操作日志给出路径和摘要。若原有块已经有清单外引用，即便增量导入打算移除该引用也会在导入前拒绝。

受审文件比候选文件多两列。不要把四列候选文件交给 `--retire`。也不要使用 `status` 的 `StructureSHA256` 或整个 XML 文件的摘要填充身份列。

| 列 | 核对内容 |
| --- | --- |
| `IdentitySHA256` | 64 位大写十六进制。按版本标识、已绑定工程路径、CPU 型号、PLC、组路径、块名、种类、编号、语言、实例所属类型，以及按 ID 排序的全部 V21 指纹计算。任一项变化即失配 |
| `ReferencedBy` | 该块的直接引用方集合，按清单顺序列出 `Kind#Number`，使用英文逗号连接。无引用方填 `-`。本例依次为 `-`、`OB#30`、`OB#30,InstanceDB#12`，实际以副本解析结果为准 |

工具使用[西门子 V21 块指纹服务](https://docs.tia.siemens.cloud/r/en-us/v21/tia-portal-openness-api-for-automation-of-engineering-workflows/tia-portal-openness-api/functions-for-accessing-the-data-of-a-plc-device/blocks/changing-blocks-using-fingerprints)核对用户程序内容。它查询每个目标的全部交叉引用，递归检查成员和每个引用位置，按[引用方向](https://docs.tia.siemens.cloud/r/en-us/v21/displaying-cross-references/structure-of-the-cross-reference-list)识别 `UsedBy`、`TypeInstance` 和对应的 `Uses`、`InstanceType`，另扫当前 PLC 的实例 DB。相同引用方多次调用只记一个依赖。调用者必须能通过工程对象确认属于本 PLC 的清单，不能仅凭名字判定。普通向外使用的变量或保留块无需删除。无法确认方向、入边、实例关系、指纹、根对象或引用位置时拒绝。

从 1.3.6 起，实例 DB 和 FB 的成员可以共用同一个 PLC 数据类型（UDT）。工具仅在当前 PLC 中找到唯一同名、对象相符且状态一致的 `PlcType` 时，才将指向它的 `Uses` 或 `InstanceType` 识别为正向类型依赖。共享类型不进入退役清单，实例 DB 对所属 FB 的依赖仍保留。即使同一对象已有明确的正向引用，其他位置的反向或未知类型引用仍会阻止退役。

### 实例 DB 与所属 FB 的方向

按 [V21 实例 DB 说明](https://docs.tia.siemens.cloud/r/en-us/v21/programming-basics/blocks-in-the-user-program/instance-data-blocks?contentId=qlit1RUsR5c7B9PaQ90WPg)，FB 的声明决定实例 DB 结构。清单按依赖方向写作 `实例 DB → 所属 FB`，先退役实例 DB。即使没有调用点，也会按 `InstanceOfName` 独立检查实例。检查覆盖保留的所属 FB，删除实例 DB 前会再次查询两侧。

| 相对当前查询对象的关系 | 常规依赖方向 |
| --- | --- |
| `Uses`、`InstanceType` | 当前对象 → 关联对象 |
| `UsedBy`、`TypeInstance` | 关联对象 → 当前对象 |

从 1.3.7 起，只有同时符合以下条件，工具才把表面反向的类型声明按 `实例 DB → 所属 FB` 归并，并在日志中记录 `Rule=InstanceDeclaration` 和原始方向 `Raw`。

- 双方是本 PLC 内已核实的实例 DB 和 FB，实例归属逐字匹配。归属缺失、块与 UDT 同名导致歧义或根类型关系与归属不符时中止。
- 两端是块根对象，显示名称与工程对象名称一致，该位置没有指向第三方的别名。
- 该位置为 `TypeInstance` 或 `InstanceType`，访问方式明确为 `Declaration`。

[Openness V21 交叉引用接口](https://docs.tia.siemens.cloud/r/zh-cn/v21/tia-portal-openness-用于工程组态工作流自动化的-api/tia-portal-openness-api/plc-设备的数据访问函数/用于访问-plc-服务的函数/获取-step7-的交叉引用)对成员可能只提供文本。程序逐层扫描，不将成员位置合并成块根声明。普通 `Uses`、`UsedBy`、读写或调用仍按各自方向处理，未知关系会中止。如果 FB 确实访问自己的实例 DB，就同时存在两个相反方向的依赖，交换行序也无法通过。

若预审被拒绝，请核对 `Query`、`ReferenceType`、`Access`、`Peer`、`Scope`、`Depth` 和 `ReferenceLocation`。双向依赖还会列出 `Opposite`。实际工程中的枚举值和层级仍需在 V21 预审日志中核实。对象名、成员路径、位置和设备名可能含有工程标识，分享前请先脱敏。

**人工核对必须覆盖工具看不到的关系。** [西门子说明](https://docs.tia.siemens.cloud/r/en-us/v21/editing-project-data/using-cross-references/using-cross-references)指出可显示的对象与所安装产品有关。交叉引用无法证明没有运行时动态寻址、工程外部访问或未建模的订阅。删除 OB 还可能导致[对应事件不再被处理](https://docs.tia.siemens.cloud/r/en-us/v21/creating-and-managing-blocks/managing-blocks/deleting-blocks-offline)。核对替代逻辑、事件分配、实例数据和依赖后，再将审阅通过的文件原样复制到已授权的源目录中。清单摘要用于比对字节，审批由操作者在本次确认窗口完成。

## 在副本执行

在“离线工程”单独设置“副本块退役”。该项默认禁止，只有“禁止”和“每次确认”两种选择，快捷授权不包含此项。即使其他权限都是 `Allow`，每次实际退役也须本人确认。预审和上次试编都不会授权下一次删除。

```powershell
& $desk inspect --plc Lab --retire RetireReview.tsv scl:New.scl
& $desk trial --plc Lab --retire RetireReview.tsv scl:New.scl
```

逐项核对窗口中的工程、PLC、模式、删除顺序、名称和编号、指纹、引用方及增量输入。受审文件绑定退役对象和依赖。增量文件的路径、对象和摘要在本次命令中另行展示，须与预审时逐一比对。本次文件只读入一次，确认之后磁盘上的编辑不会改变本次操作。

需要前置类型编译时，`inspect` 和 `trial` 可在 `--plc Lab` 后先写 `--compile-types`，接着写退役选项及 TSV，最后按顺序列出前置类型和其余文件。`trial-download` 沿用原有单次导入方式，不接受 `--compile-types`。

仅在已获准对指定本机 Softbus 实例下载全部软件时，可使用下列形式。需要 `retire`、`trial-download`、`trial`、`archive`、`download-software`。如另获启停许可，将相应 `--stop`、`--start` 放在 `--retire` 之前。

```powershell
& $desk trial-download --plc Lab --retire RetireReview.tsv scl:New.scl
```

不接受既有工程副本、替代归档、网卡、实体 PLC 或 TCP/IP 仿真目标。`apply`、`compile` 和所有 `download-*` 命令拒绝两种退役选项。单独输入 `retire` 也会被拒绝。

## 执行顺序和失败处理

1. 复核授权、原工程路径、离线和已保存状态，创建 `Before.zap21` 并校验本次摘要。仅在受控还原目录内的新副本操作。原工程保持独占。
2. 在增量导入前核对基线。保留既有导入事务的防误删检查。释放导入事务后完整编译，再次核对身份、引用和顺序。编译有警告、错误或块不一致均停止。
3. 仅执行模式另开删除事务。每个块删除前复核权限、副本路径、身份和剩余引用。删除结束核对全部保留用户块，防止额外删除、重命名、替换、移动或改变内容。提交前再次核对授权和事务状态。编译、保存均在事务释放后执行。
4. 复编和保留块核对成功才保存本次副本。关闭、重开同一路径，在复编前后再次核对保留块指纹和退役结果，并比较块和类型清单。仿真下载还会在验证归档前再核对，沿用原有的本机实例 ID、接口、目标、权限和回调限制。
5. 失败即停止，不自动重试、改用原工程、替操作者保存或丢弃修改。已提交的导入事务或已保存的副本可能仍然存在。下载提交后的异常应单独检查 `TIA`、回调和 `CPUActual`，不能据此假定目标未变化。

在“操作日志”按结果“副本块退役”或关键字 `ManifestSHA256` 查询。结合相邻的 `scope=Copy`、归档路径、摘要和命令退出码判断结果。

| 日志 | 含义 |
| --- | --- |
| `Captured` | 本次输入已读入，仍需权限和本人确认 |
| `Baseline`、`BeforeRetire` | 记录导入前和删除前的身份、引用及清单顺序 |
| `DeleteCheck`、`DeletePending`、`DeleteReturned` | 开始逐块复核、准备调用删除、删除已返回。此时尚未提交 |
| `AfterRetire`、`Transaction`、`CommittedParts` | 判断事务是否请求并成功释放。段数包含已提交的导入阶段 |
| `Save`、`Modified` | 区分未调用保存、调用结果未知、复核成功和采样到的工程状态 |
| `ReopenBeforeCompile`、`Reopened`、`BeforeVerifiedArchive` | 重开及复编后的保留块检查、下载归档前检查。`Check=Started` 仅表示开始，须见同阶段 `Check=Passed` |
| `ReviewOnly` | 预审文件路径和 SHA-256，未执行退役 |

## 验证边界

离线测试使用合成块、模拟事务、临时权限包和隐藏窗口，覆盖授权、路径、依赖、顺序、目标变化、撤权、连带删除、提交失败和重开差异。SDK 编译通过只说明接口可编译。

尚待在另获授权的隔离测试工程核实 V21 对各类块返回的指纹和成员引用、无界面副本内交叉引用刷新、事务内逐块复核、重开稳定性及本机 Softbus 下载。若环境不提供所需证据，工具会中止。不得通过降低核对要求或切换目标继续。
