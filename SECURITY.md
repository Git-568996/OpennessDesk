# 安全与授权

OpennessDesk 使用当前 Windows 账户的权限访问博图。现场下载和启停回调尚未在真实设备上验证。请在受控的工程站和隔离测试环境中评估适用性。

## 三层授权

- **Windows** 控制账户能否使用 Openness。请由管理员按需管理本机 `Siemens TIA Openness` 组。
- **博图** 控制哪个应用可以附加。管理员选择“全部选是”后，授权适用于本机所有博图实例。V21 起允许列表跨版本共享。EXE 路径、修改时间或文件内容变化会触发重新确认。详见 [Siemens Openness V21 防火墙说明](https://docs.tia.siemens.cloud/r/es-es/v21/tia-portal-openness-api-para-la-automatizacion-de-flujos-de-trabajo-de-ingenieria/tia-portal-openness-api/funciones-generales/firewall-de-tia-portal-openness?contentId=w4xSJpb0Irub0DAMfJKD_g)。
- **工具面板** 限制工程、PLC、现场目标和操作。直接授权后，同一 Windows 账户下的程序也可以调用。面板无法隔离同账户下的恶意进程。脚本、AI 助手及其宿主仍受各自的执行权限控制。

仅信任已检查来源和路径的专用 EXE。不要给通用脚本宿主授予长期访问权限。建议日常只直接授权确有需要的离线操作，写回原工程保留逐次确认，现场权限平时保持禁用。

## 多台 PLC 的授权范围

选择工程或点击“刷新 PLC”时，面板只读取工程内的 PLC 名称和 CPU 型号，不搜索现场网络。保存前请核对完整列表。**已保存列表中的所有 PLC 共用权限、有效期和源文件根目录。** 工程新增 PLC 或更改名称、CPU 型号后，请刷新列表并重新确认授权范围。

每条工程命令只选择一台 PLC，省略 `--plc` 时使用默认项。工程归档仍包含整个工程。同一账户下的程序可指定列表内的其他 PLC。请用 `permissions` 检查默认项和完整列表。PN/IE 网卡名称及序号、现场 IP、MAC 和密码按 PLC 分别绑定。未绑定现场地址的 PLC 无法执行 `probe` 或下载。

刷新网卡（`adapters`）、搜索 PLC（`search`）和单独核对设备（`probe`）无需 OpennessDesk 授权或逐次确认，同一账户下的程序也可调用，仍受 Windows 和博图的访问限制。刷新网卡不会发送发现请求。主动搜索时，面板只使用当前选中的网卡，命令行只使用目标 PLC 已保存的网卡。搜索结果不会自动绑定设备或授予下载权限。

三种下载均需相应的下载权限和工程归档权限。每次提交下载前，工具都会通过指定的 PN/IE 网卡访问现场网络并强制核对目标。

单独核对和下载前核对都要求已绑定 CPU 型号、网卡、IP 和 MAC，且工程 CPU 的接口地址与绑定 IP 唯一匹配。现场发现结果中，必须只有一台设备同时匹配绑定的 IP 和 MAC，且其他设备不能占用其中任一地址。核对失败时不会提交下载。

## 密码与更新

PLC 访问密码按当前 Windows 用户使用 DPAPI 加密，并绑定工程、PLC 名、CPU 型号、网卡和目标 IP/MAC。密文在受保护的权限文件中，不进入命令行、日志和 AI 说明。同一 Windows 用户下运行的其他程序可能拥有相同的系统权限，请勿把此功能视为账户间隔离的替代品。

仅在已授权的下载流程中，经目标核对后，才响应安全连接上的指定密码验证。仅支持访问密码和允许单密码方式的身份验证，不处理仅允许用户名登录的要求、主密钥、证书信任或新密码设置。未支持的回调会中止操作。单次请求失败时请检查目标，不要循环重试。

在线更新信任本仓库的 GitHub 正式发布。SHA-256 用于检查发布文件完整性，无法防御发布账户被接管。检查更新、下载和安装都由用户主动发起。升级后请核实程序来源和路径，重新确认权限。

## 现场使用前

1. 独立核对现场设备、工程版本、PLC 软件名称和 CPU 类型。核对 IP、MAC 与本机网卡。网络发现结果仅代表采集当时的状态，不能替代对实物和证书的核验。
2. 确认人员和设备处于可安全下载的状态，落实现场联锁、停机和恢复措施。软件增量下载也可能立即改变输出。离线工程归档无法恢复 PLC 的全部运行时数据。
3. 分别评估下载范围、是否允许停机及是否允许下载后启动。可选的启停参数只允许博图在相应回调中作出选择，不能保证回调发生或 CPU 已达到预期状态。详见 [Siemens V21 下载过程中的 CPU 启停](https://docs.tia.siemens.cloud/r/en-us/v21/tia-portal-openness-api-for-automation-of-engineering-workflows/tia-portal-openness-api/functions-for-accessing-the-data-of-a-plc-device/functions-for-downloading-data-to-plc-device/running-and-stopping-plc)。
4. 下载结束后独立确认 CPU 运行状态、诊断信息和现场输出。若出现超时、异常或回调被拒，先按可能已部分执行处理，查明实际状态后再决定是否继续。

## 撤销权限

在面板中将对应操作改为“禁止”并保存，列表中的所有 PLC 同时生效。点击“禁止下载和启停”并保存可禁止下载及启停回调。通过 `permissions` 核对生效结果。撤销授权或授权到期均不影响刷新网卡、搜索 PLC 和单独核对设备，也无法撤回已经提交的下载或代替紧急停止。

如需撤销博图对 EXE 的长期信任，先结束相关操作并退出工具。由管理员核对 `HKEY_LOCAL_MACHINE\SOFTWARE\Siemens\Automation\Openness\AllowList` 中匹配此 EXE 路径的条目，仅移除对应授权。保留其他程序的条目。重新附加时应再次出现博图确认提示。详见 [V21 允许列表变更](https://docs.tia.siemens.cloud/r/en-us/v21/readme-tia-portal-openness/major-changes-for-long-term-stability-in-tia-portal-openness-v21)。

## 报告安全问题

请优先使用仓库提供的私密安全报告渠道。若未启用，可先公开请求维护者提供私密联系方式。请勿在公开问题中上传工程文件、设备标识、网络配置、归档、权限文件或含有敏感信息的日志。建议使用虚构工程和脱敏步骤描述问题。
