# 安全与授权

OpennessDesk 使用当前 Windows 账户的权限访问博图。现场下载和启停回调尚未在真实设备上验证。请在受控的工程站和隔离测试环境中评估适用性。

## 三层授权

- **Windows** 控制账户能否使用 Openness。请由管理员按需管理本机 `Siemens TIA Openness` 组。
- **博图** 控制哪个应用可以附加。管理员选择“全部选是”后，授权适用于本机所有博图实例。V21 起允许列表跨版本共享。EXE 路径、修改时间或文件内容变化会触发重新确认。详见 [Siemens Openness V21 防火墙说明](https://docs.tia.siemens.cloud/r/es-es/v21/tia-portal-openness-api-para-la-automatizacion-de-flujos-de-trabajo-de-ingenieria/tia-portal-openness-api/funciones-generales/firewall-de-tia-portal-openness?contentId=w4xSJpb0Irub0DAMfJKD_g)。
- **工具面板** 限制工程、PLC、现场目标和操作。直接授权后，同一 Windows 账户下的程序也可以调用。面板无法隔离同账户下的恶意进程。脚本、AI 助手及其宿主仍受各自的执行权限控制。

仅信任已检查来源和路径的专用 EXE。不要给通用脚本宿主授予长期访问权限。建议日常只直接授权确有需要的离线操作，写回原工程保留逐次确认，现场权限平时保持禁用。

## 多台 PLC 的授权范围

选择工程或点击“刷新 PLC”时，面板只读取工程内的 PLC 名称和 CPU 型号，不搜索现场网络。保存前请核对完整列表。**已保存列表中的所有 PLC 共用权限、有效期和源文件根目录。** 工程新增 PLC 或更改名称、CPU 型号后，请刷新列表并重新确认授权范围。

每条工程命令只选择一台 PLC。`trial-download` 必须显式指定 `--plc`，其他工程命令可使用默认项。工程归档仍包含整个工程。同一账户下的程序可指定列表内的其他 PLC。请用 `permissions` 检查默认项和完整列表。绑定方式、目标和密码按 PLC 分别保存。**仿真和真实目标共用常规下载及启停权限**，为仿真开启直接授权前，请核实列表中是否还绑定了真实设备。

列出实例（`instances`）、刷新网卡（`adapters`）、搜索 PLC（`search`）和单独核对目标（`probe`）无需 OpennessDesk 授权或逐次确认，同一账户下的程序也可调用，仍受 Windows 和所用 Siemens 组件的访问限制。安装版的 `instances` 可在没有保存工程时读取本机已上电的 Softbus 实例名、型号、状态、接口和 IP。列出实例和刷新网卡不会发送网络发现请求。搜索时，面板只使用当前选中的网卡，命令行只使用目标 PLC 已保存的网卡。发现结果不会自动绑定目标或授予下载权限。

## 三种绑定方式的核对范围

执行 `probe` 或下载前，应在博图界面打开指定工程，保存修改并保持离线。目标必须已完整绑定，工程 CPU 类型须与保存值一致，且工程中恰有一个 CPU 接口匹配绑定 IP。所有下载均需相应的下载权限和工程归档权限，提交前均会重新核对目标。核对失败时不会提交下载，也不会改用其他接口。

- **真实 PLC** 按 PN/IE 网卡名称和序号搜索，排除 PLCSIM 接口。请另行核实所选网卡实际连接的网络。
- **TCP/IP 仿真 PLC** 只允许 `Siemens PLCSIM Virtual Ethernet Adapter`。本机隔离仿真时，请在 PLCSIM Advanced 将 TCP/IP communication 设置为 `<Local>`，避免其他物理网卡与仿真实例同网段。工具不替操作者配置或验证网络隔离。参见[西门子控制面板设置](https://support.industry.siemens.com/cs/attachments/109997788/s7-plcsim_advanced_function_manual_en-US_en-US.pdf#page=56)和[本机通信要求](https://docs.tia.siemens.cloud/r/simatic_s7_1500_et_200mp_manual_collection_enus_21/comprehensive-information/cpu-function-manuals/s7-plcsim-advanced/communication-paths/local-communication)。
- **Softbus 仿真 PLC** 通过本机 PLCSIM Advanced V8.0 x64 API 读取已上电实例，按名称、CPU 订货号、X 接口、唯一 IP 核对，并匹配博图的 `PN/IE → PLCSIM` 目标接口。无需 MAC，不使用网卡搜索。工具不会创建、上电、关闭实例或自动修改 IP。实例重建或组态变更后，请刷新并重新核实绑定。

两种网卡模式都要求搜索结果中只有一台设备同时匹配 IP 和 MAC，且其他设备不能占用其中任一地址。Softbus 单独校验实例名和 IP 的唯一性。手工填写地址、保存草稿或曾经核对成功都不能跳过下载前的核对。

## 副本仿真下载

`trial-download` 默认禁止。权限格式升级为 `OpennessDesk/6`，能解密的旧版配置不会获得新增权限。EXE 信任和权限文件的保护范围不变。该命令同时检查副本试编、工程归档、完整软件下载和所选启停权限。任一依赖要求确认时，按本次 PLC、目标、输入及操作范围合并确认。归档需要确认时，先确认再归档。归档已直接授权时，先生成原工程归档，再按需确认其余操作。试编前完成确认，授权变更、过期或身份不符均阻止后续提交。

原工程在博图界面保持独占，原工程授权和密码绑定保持不变。副本仅来自本次原工程归档，在独立无界面博图中处理。工具拒绝指向原工程、目录外、重解析点或重开后不同路径的副本。两次编译均要求无错误和警告，并核对块类型、编号、名称及类型名称清单。清单比较不能证明程序语义等价。仅保存本次工具创建的副本，不替操作者处理原工程修改。请保护本机归档和副本目录，防止其他进程篡改。

试编前记录本机 Softbus 实例的运行时 ID，提交前和下载回调中在已有身份核对基础上再核对该 ID。仅使用唯一匹配的 PLCSIM 接口，不允许任何网卡或默认目标回退。实际 CPU 状态来自提交后同一实例的单次快照。虚拟 CPU 的外部连接和与其他软件的联动仍需由操作者确认隔离。

## 密码与更新

PLC 访问密码按当前 Windows 用户使用 DPAPI 加密，并绑定工程、PLC 名、CPU 型号、绑定方式和目标 IP。网卡模式还绑定网卡名称、序号和 CPU 接口 MAC，Softbus 还绑定实例名和 X 接口。更换绑定方式或目标时清除原密码。密文在受保护的权限文件中，不进入命令行、日志和 AI 说明。同一 Windows 用户下运行的其他程序可能拥有相同的系统权限，请勿把此功能视为账户间隔离的替代品。

仅在已授权的下载流程中，经目标核对后，才响应安全连接上的指定密码验证。仅支持访问密码和允许单密码方式的身份验证，不处理仅允许用户名登录的要求、主密钥、证书信任或新密码设置。未支持的回调会中止操作。单次请求失败时请检查目标，不要循环重试。

在线更新信任本仓库的 GitHub 正式发布。SHA-256 用于检查发布文件完整性，无法防御发布账户被接管。检查更新、下载和安装都由用户主动发起。升级后请核实程序来源和路径，重新确认权限。

版本检查优先使用 GitHub API 提供的稳定版信息及文件摘要。API 限流或暂时不可用时，备用查询只接受本仓库 `releases/latest` 指向的规范版本标签、该版本的 `SHA256SUMS` 校验清单和 EXE 响应长度。清单由仓库发布工作流生成。普通访问拒绝、发布信息异常、取消操作都不会触发备用查询。

面板只在内存中短时缓存成功的查询结果。缓存有效时，下载前会用发布页和清单复核版本和摘要。缓存过期时会重新查询。文件重定向仅允许一次，且必须指向受信任的 GitHub 资产服务。下载时校验长度及 SHA-256，安装时再次核对文件、程序集版本和架构。发现变化或核对失败会取消本次更新。

## 现场使用前

1. 独立核对现场设备、工程版本、PLC 软件名称和 CPU 类型。核对 IP、MAC 与本机网卡。网络发现结果仅代表采集当时的状态，不能替代对实物和证书的核验。
2. 确认人员和设备处于可安全下载的状态，落实现场联锁、停机和恢复措施。软件增量下载也可能立即改变输出。离线工程归档无法恢复 PLC 的全部运行时数据。
3. 分别评估下载范围、是否允许停机及是否允许下载后启动。可选的启停参数只允许博图在相应回调中作出选择，不能保证回调发生或 CPU 已达到预期状态。详见 [Siemens V21 下载过程中的 CPU 启停](https://docs.tia.siemens.cloud/r/en-us/v21/tia-portal-openness-api-for-automation-of-engineering-workflows/tia-portal-openness-api/functions-for-accessing-the-data-of-a-plc-device/functions-for-downloading-data-to-plc-device/running-and-stopping-plc)。
4. 下载结束后独立确认 CPU 运行状态、诊断信息和现场输出。若出现超时、异常或回调被拒，先按可能已部分执行处理，查明实际状态后再决定是否继续。

## 撤销权限

在面板中将对应操作改为“禁止”并保存，列表中的所有 PLC 同时生效。点击“禁止下载和启停”并保存可禁止下载及启停回调。通过 `permissions` 核对生效结果。撤销授权或授权到期均不影响列出实例、刷新网卡、搜索 PLC 和单独核对目标，也无法撤回已经提交的下载或代替紧急停止。

如需撤销博图对 EXE 的长期信任，先结束相关操作并退出工具。由管理员核对 `HKEY_LOCAL_MACHINE\SOFTWARE\Siemens\Automation\Openness\AllowList` 中匹配此 EXE 路径的条目，仅移除对应授权。保留其他程序的条目。重新附加时应再次出现博图确认提示。详见 [V21 允许列表变更](https://docs.tia.siemens.cloud/r/en-us/v21/readme-tia-portal-openness/major-changes-for-long-term-stability-in-tia-portal-openness-v21)。

## 报告安全问题

请优先使用仓库提供的私密安全报告渠道。若未启用，可先公开请求维护者提供私密联系方式。请勿在公开问题中上传工程文件、设备标识、网络配置、归档、权限文件或含有敏感信息的日志。建议使用虚构工程和脱敏步骤描述问题。
