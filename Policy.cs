using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace OpennessDesk
{
    internal enum Mode { Deny, Ask, Allow }
    internal enum BindingKind { Physical, TcpIp, Softbus }

    internal enum PolicyPhase { Initial, Recheck, BeforeSave, AfterSave }
    internal enum PolicyStep { Read, Identity, Unprotect, Decode, Missing, Changed, Integrity, Write }

    // Only fixed descriptions go to the terminal, callback audit and panel. Do not
    // forward parser inputs, file paths, encrypted data or underlying exception text.
    internal sealed class PolicyReadException : InvalidOperationException
    {
        internal readonly PolicyPhase Phase;
        internal readonly PolicyStep Step;
        private readonly string revision;
        internal bool CanReset => Phase == PolicyPhase.Initial && revision != null &&
            (Step == PolicyStep.Unprotect || Step == PolicyStep.Decode);

        internal PolicyReadException(PolicyPhase phase, PolicyStep step, string revision = null)
            : base(Describe(phase, step))
        {
            Phase = phase;
            Step = step;
            this.revision = revision;
        }

        internal bool SameFailure(PolicyReadException other) => CanReset &&
            other.Phase == PolicyPhase.BeforeSave && Step == other.Step && revision == other.revision;

        internal static string Describe(PolicyPhase phase, PolicyStep step)
        {
            var version = System.Reflection.Assembly.GetEntryAssembly().GetName().Version.ToString(3);
            string when = phase == PolicyPhase.Initial ? "首次读取" : phase == PolicyPhase.Recheck ? "权限复核" :
                phase == PolicyPhase.BeforeSave ? "保存前核对" : "保存后复读";
            string why;
            switch (step)
            {
                case PolicyStep.Read: why = "无法读取配置文件，请检查文件占用和访问权限。"; break;
                case PolicyStep.Identity: why = "无法核对当前 EXE 的文件信息。"; break;
                case PolicyStep.Unprotect: why = "无法解密旧配置。请核对 Windows 账户，保留内置更新生成的原程序 .bak，并打开设置面板迁移。"; break;
                case PolicyStep.Integrity: why = "无法核验工程、密码或权限文件。请核对 Windows 账户和同一次保存的三份文件。"; break;
                case PolicyStep.Write: why = "无法写入或核验配置，请检查文件占用、磁盘空间和目录权限。"; break;
                case PolicyStep.Decode: why = "配置已解密，但格式或内容校验失败。"; break;
                case PolicyStep.Missing: why = "未找到配置文件。"; break;
                default: why = "配置已变化，请重新打开面板核对。"; break;
            }
            return $"OpennessDesk v{version}  权限配置{when}失败（{phase}/{step}）。" + why +
                (phase == PolicyPhase.AfterSave ? "文件已写入，请勿重复保存。" :
                    phase == PolicyPhase.BeforeSave ? "未覆盖原文件。" : "") +
                "如正在更新，请等更新完成。先用 doctor 核对版本，再用 permissions 检查配置，核实前请勿覆盖。";
        }
    }

    internal sealed class Operation
    {
        internal readonly string Key, Title, Detail;
        internal readonly bool Field;
        internal bool Simulation => Key == "trial-download" || Key.StartsWith("sim-", StringComparison.Ordinal);
        internal bool DefaultDeny => true;
        internal Operation(string key, string title, string detail, bool field = false)
        {
            Key = key; Title = title; Detail = detail; Field = field;
        }
    }

    internal sealed class PlcInfo
    {
        internal string Name, CpuType;
        internal BindingKind Kind;
        internal string Adapter = "", IP = "", Mac = "", PasswordBlob = "", WebBlob = "";
        internal string InstanceName = "", SimInterface = "";
        internal int Number = 1;
        internal string KindText => Kind == BindingKind.Softbus ? "Softbus 仿真 PLC" :
            Kind == BindingKind.TcpIp ? "TCP/IP 仿真 PLC" : "真实 PLC";
        internal string InterfaceText => Kind == BindingKind.Softbus ?
            (InstanceName.Length == 0 ? "未选实例" : $"{InstanceName}    {SimInterface}") :
            (Adapter.Length == 0 ? "未选网卡" : $"{Adapter}    #{Number}");
        internal string Target => KindText + "    " + InterfaceText +
            (IP.Length == 0 ? "    未绑定" : "    " + IP + (Mac.Length == 0 ? "" : "    " + Mac));
        internal bool HasTarget => !string.IsNullOrWhiteSpace(CpuType) && IP.Length > 0 &&
            (Kind == BindingKind.Softbus ? InstanceName.Length > 0 && SimInterface.Length > 0 :
                Adapter.Length > 0 && Mac.Length > 0);

        internal PlcInfo(string name, string cpuType)
        {
            Name = name;
            CpuType = cpuType;
        }

        internal PlcInfo Copy() => (PlcInfo)MemberwiseClone();
        public override string ToString() => Name;
    }

    internal sealed class Policy
    {
        internal static readonly Operation[] Actions = {
            new Operation("hardware", "离线 · 硬件组态", "修改硬件参数、增删模块、调整网络组态或导入 OPC UA 接口"),
            new Operation("program", "离线 · 代码修改", "在原工程或副本增改、删除程序对象，包括块、类型、变量表和外部源"),
            new Operation("deploy", "离线 · 编译下载", "仅编译离线工程或副本，不授权下载"),
            new Operation("sim-hardware", "仿真 · 硬件组态", "为仿真试编或副本下载导入 OPC UA 接口", true),
            new Operation("sim-program", "仿真 · 代码修改", "为仿真试编或副本下载导入、删除程序块、类型和变量", true),
            new Operation("sim-deploy", "仿真 · 编译下载", "仿真网络访问、编译下载、独立 RUN/STOP、运行值读写和诊断，Softbus 还允许上下电", true),
            new Operation("physical-hardware", "实机 · 硬件组态", "为已绑定实机试编副本时导入 OPC UA 接口", true),
            new Operation("physical-program", "实机 · 代码修改", "为已绑定实机试编副本时导入、删除程序块、类型和变量", true),
            new Operation("physical-deploy", "实机 · 编译下载", "实机网络访问、编译下载、独立 RUN/STOP、运行值读写和诊断，可能影响现场输出", true)
        };

        // Historical layouts are positional. Never construct them by filtering
        // the current list: changing an action must not reinterpret a saved grant.
        internal static readonly Operation[] V11Actions = {
            new Operation("status", "读取工程", "查看工程状态、程序统计和硬件组态，不修改工程"),
            new Operation("export", "导出快照", "导出程序、变量表、接口、硬件信息和地址"),
            new Operation("archive", "工程归档", "生成新的 .zap21 文件，不覆盖旧归档"),
            new Operation("trial", "副本验证", "从归档还原，在副本中预审、编译、保存和重开核对"),
            new Operation("copy-edit", "副本修改", "仅在还原副本导入或删除对象，不修改原工程"),
            new Operation("compile", "编译原工程", "编译所选 PLC，保存另需工程保存权限"),
            new Operation("code-edit", "代码修改", "在原工程新增、修改或删除块、类型和变量"),
            new Operation("configure", "组态配置", "在原工程修改硬件组态或 OPC UA 接口，不含下载"),
            new Operation("save", "工程保存", "保存整个原工程，包括其他 PLC 及已有的未保存修改"),
            new Operation("download-changes", "软件增量下载", "更新有变化的程序，可能立即影响运行", true),
            new Operation("download-software", "完整软件下载", "下载全部软件，可能改变数据及输出", true),
            new Operation("download-all", "硬件和软件下载", "更改设备组态与全部软件", true),
            new Operation("trial-download", "副本仿真下载", "仅本机 Softbus，另需副本验证、工程归档和仿真下载权限", true),
            new Operation("stop", "下载时停机", "允许 TIA 按需停止模块，影响现场输出", true),
            new Operation("start", "下载后启动", "允许 TIA 启动模块，可能使设备动作", true),
            new Operation("sim-download", "仿真下载", "允许向仿真 PLC 下载增量、完整软件或硬件和软件", true),
            new Operation("sim-stop", "仿真下载时停机", "允许 TIA 在仿真下载时按需停止虚拟 CPU", true),
            new Operation("sim-start", "仿真下载后启动", "允许 TIA 在仿真下载后启动虚拟 CPU", true)
        };

        internal static readonly Operation[] V10Actions = new[] {
            "status", "export", "archive", "trial", "copy-edit", "compile", "code-edit", "configure",
            "download-changes", "download-software", "download-all", "trial-download", "stop", "start"
        }.Select(key => V11Actions.Single(a => a.Key == key)).ToArray();
        internal static readonly Operation[] V9Actions = new[] {
            "status", "export", "archive", "trial", "retire", "cleanup", "pwm-apply", "compile", "apply",
            "download-changes", "download-software", "download-all", "trial-download", "stop", "start"
        }.Select(key => V11Actions.SingleOrDefault(a => a.Key == key) ?? new Operation(key, key, "")).ToArray();
        internal static readonly Operation[] V8Actions = V9Actions.Where(a => a.Key != "cleanup" && a.Key != "pwm-apply").ToArray();
        internal static readonly Operation[] BeforeRetire = V8Actions.Where(a => a.Key != "retire").ToArray();
        internal Dictionary<string, Mode> Modes = Actions.ToDictionary(a => a.Key, a => Mode.Deny);
        internal string Project = "", SourceRoot = "";
        internal PlcInfo[] Plcs { get; private set; } = Array.Empty<PlcInfo>();
        private PlcInfo selected;
        internal string PlcName => selected?.Name ?? "";
        internal string CpuType => selected?.CpuType ?? "";
        internal BindingKind Kind => selected?.Kind ?? BindingKind.Physical;
        internal string InstanceName => selected?.InstanceName ?? "";
        internal string SimInterface => selected?.SimInterface ?? "";
        internal string IP { get => selected?.IP ?? ""; set => selected.IP = value; }
        internal string Mac { get => selected?.Mac ?? ""; set => selected.Mac = value; }
        internal string PasswordBlob { get => selected?.PasswordBlob ?? ""; set => selected.PasswordBlob = value; }
        internal string WebBlob { get => selected?.WebBlob ?? ""; set => selected.WebBlob = value; }
        internal string Adapter { get => selected?.Adapter ?? ""; set => selected.Adapter = value; }
        internal int Number { get => selected?.Number ?? 1; set => selected.Number = value; }
        internal long Until;
        internal const string NoFile = "default";
        internal string Revision = NoFile;
        internal string Generation;
        internal bool FieldReview, NeedsUpgrade;

        internal void RequireReview()
        {
            FieldReview = true;
            Until = 0;
            foreach (var action in Actions) Modes[action.Key] = Mode.Deny;
        }
        internal string Target => selected?.Target ?? "未绑定";
        internal bool HasTarget => selected?.HasTarget == true;

        private static bool InvalidField(string value) =>
            value == null || value.Length > 255 || value.Any(char.IsControl);

        internal static void ValidateCard(string name, int number)
        {
            if (InvalidField(name) || name.Length == 0 || name != name.Trim() || number < 0)
                throw new InvalidDataException("请在“现场 PLC”中为所选 PLC 选择有效的 PN/IE 网卡。");
        }

        internal static void CheckNames(PlcInfo[] items)
        {
            if (items.Length == 0) throw new InvalidDataException("工程中未找到 PLC 软件。");
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var plc in items)
            {
                if (string.IsNullOrWhiteSpace(plc.Name) || InvalidField(plc.Name) || InvalidField(plc.CpuType))
                    throw new InvalidDataException("工程中的 PLC 软件名称或 CPU 型号无效。");
                if (!names.Add(plc.Name))
                    throw new InvalidDataException("工程中有重名的 PLC 软件，请先在博图中区分名称。" + plc.Name);
            }
        }

        internal void SetPlcs(PlcInfo[] items, string defaultName)
        {
            CheckNames(items);
            int index = Array.FindIndex(items, item => item.Name == defaultName);
            if (index < 0) throw new InvalidDataException("请选择工程中的默认 PLC。");
            Plcs = items;
            selected = items[index];
        }

        // This view selects a single address and credential. Grants and expiry belong to the project.
        internal Policy ForPlc(string name)
        {
            int index = Array.FindIndex(Plcs, item => item.Name == name);
            if (index < 0) throw new UnauthorizedAccessException("该 PLC 不在已保存的授权清单中。请刷新 PLC 并核对设置。");
            var view = (Policy)MemberwiseClone();
            view.selected = Plcs[index];
            return view;
        }

        internal static string NormalizeMac(string value) =>
            (value ?? "").Replace(":", "").Replace("-", "").Replace(".", "").ToUpperInvariant();

        internal static bool LocalPath(string path) =>
            Regex.IsMatch(path, @"^[A-Za-z]:\\") && path.IndexOf(':', 2) == -1 &&
            path == Path.GetFullPath(path) && path == path.Trim();

        private static void CheckProjectPath(string path)
        {
            if (InvalidField(path) || !LocalPath(path) ||
                !".ap21".Equals(Path.GetExtension(path), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择本地 TIA V21 工程（.ap21）。");
        }

        internal static void RequireProjectFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("请在项目设置中选择工程并保存。");
            CheckProjectPath(path);
            if (!File.Exists(path)) throw new FileNotFoundException("未找到所选的本地工程。", path);
            Paths.RejectLink(path);
        }

        internal void RequireProject()
        {
            Validate();
            RequireProjectFile(Project);
        }

        private static void CheckSourcePath(string path)
        {
            if (InvalidField(path) || !LocalPath(path) || Path.GetPathRoot(path) == path)
                throw new InvalidDataException("请选择专用的本地源文件目录。");
        }

        private static DirectoryInfo RequireSources(string path)
        {
            if (string.IsNullOrEmpty(path))
                throw new InvalidDataException("请先在“项目设置”选择源文件根目录并保存，再用 permissions 检查。");
            CheckSourcePath(path);
            Paths.RejectLink(path);
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException("源文件根目录不存在或不可访问。");
            return new DirectoryInfo(path);
        }

        internal DirectoryInfo Sources() => RequireSources(SourceRoot);

        // A read-only directory check. Never infer a root or enumerate unrelated source files.
        internal static string SourceStatus(string path, out bool available)
        {
            available = false;
            if (string.IsNullOrEmpty(path)) return "未配置。导入文件或使用清单前请在“项目设置”选择专用目录并保存。";
            try
            {
                RequireSources(path);
                available = true;
                return "可用。请用 inspect 只读预检具体输入。";
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException ||
                ex is UnauthorizedAccessException || ex is System.Security.SecurityException ||
                ex is ArgumentException || ex is NotSupportedException)
            {
                return "已配置但不可用。请核对本地目录、访问权限及路径中的链接。";
            }
        }

        internal void Validate()
        {
            if (Modes.Count != Actions.Length || Actions.Any(a => !Modes.ContainsKey(a.Key) ||
                    !Enum.IsDefined(typeof(Mode), Modes[a.Key])) || Until < 0 || Until > DateTime.MaxValue.Ticks ||
                InvalidField(Project) || InvalidField(SourceRoot))
                throw new InvalidDataException("权限配置无效。");
            if (Project.Length > 0) CheckProjectPath(Project);
            if (SourceRoot.Length > 0) CheckSourcePath(SourceRoot);
            if (Project.Length > 0 || Plcs.Length > 0) CheckNames(Plcs);
            var addresses = new HashSet<string>();
            var macs = new HashSet<string>();
            var instances = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var softbusAddresses = new HashSet<string>();
            bool field = Actions.Any(a => a.Field && Modes[a.Key] != Mode.Deny);
            foreach (var plc in Plcs)
            {
                if (!Enum.IsDefined(typeof(BindingKind), plc.Kind) || InvalidField(plc.IP) || InvalidField(plc.Mac) ||
                    InvalidField(plc.InstanceName) || InvalidField(plc.SimInterface) ||
                    plc.PasswordBlob == null || plc.PasswordBlob.Any(char.IsControl) ||
                    plc.WebBlob == null || plc.WebBlob.Any(char.IsControl))
                    throw new InvalidDataException("PLC 目标配置无效。");
                if (plc.WebBlob.Length != 0 && (Project.Length == 0 || plc.Kind == BindingKind.Softbus || !plc.HasTarget))
                    throw new InvalidDataException("PLC Web API 凭据仅可用于完整绑定的真实 PLC 或 TCP/IP 仿真 PLC。");
                if (plc.Kind == BindingKind.Softbus)
                {
                    if (plc.Adapter != "" || plc.Number != 1 || plc.Mac.Length > 0)
                        throw new InvalidDataException("Softbus 绑定不能包含网卡或 MAC。");
                    if (plc.InstanceName.Length == 0 && plc.SimInterface.Length == 0 && plc.IP.Length == 0 &&
                        plc.PasswordBlob.Length == 0) continue;
                    if (!plc.HasTarget || plc.InstanceName != plc.InstanceName.Trim() ||
                        !Regex.IsMatch(plc.SimInterface, @"^X[1-9][0-9]*\z"))
                        throw new InvalidDataException("请核对 " + plc.Name + " 的工程 CPU 型号并选择有效的 Softbus 实例和接口。");
                    ValidateIp(plc.IP);
                    if (!instances.Add(plc.InstanceName) || !softbusAddresses.Add(plc.IP))
                        throw new InvalidDataException("多台 PLC 不能绑定同一个 Softbus 实例或重复的仿真 IP。请核对 " + plc.Name);
                    continue;
                }
                if (plc.InstanceName.Length > 0 || plc.SimInterface.Length > 0)
                    throw new InvalidDataException("网卡绑定不能包含 Softbus 实例或接口。");
                if (plc.Adapter != "" || plc.Number < 0)
                {
                    ValidateCard(plc.Adapter, plc.Number);
                    if (!new NetworkCard(plc.Adapter, plc.Number).Supports(plc.Kind))
                        throw new InvalidDataException(plc.Name + " 的网卡与绑定方式不匹配，请重新选择。");
                }
                if (plc.IP.Length == 0 && plc.Mac.Length == 0 && plc.PasswordBlob.Length == 0) continue;
                ValidateAddress(plc.IP, plc.Mac);
                if (plc.PasswordBlob.Length != 0 && !plc.HasTarget)
                    throw new InvalidDataException("请核对 " + plc.Name + " 的工程 CPU 型号并为其选择 PN/IE 网卡。");
                if (!addresses.Add(plc.IP) || !macs.Add(NormalizeMac(plc.Mac)))
                    throw new InvalidDataException("多台 PLC 不能绑定相同的 IP 或 MAC。请核对 " + plc.Name);
            }
            if (!field) return;
            if (Project.Length == 0) throw new InvalidDataException("现场操作需要指定工程。");
            // Discovery needs a grant before a device can be bound. Probe and
            // download additionally require the selected PLC's complete binding.
        }

        internal static void ValidateIp(string ip)
        {
            if (!IPAddress.TryParse(ip, out var address) || address.ToString() != ip ||
                address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
                IPAddress.IsLoopback(address) || address.GetAddressBytes()[0] == 0 || address.GetAddressBytes()[0] >= 224)
                throw new InvalidDataException("请核实并填写 PLC 的单播 IPv4 地址。");
        }

        internal static void ValidateAddress(string ip, string mac)
        {
            ValidateIp(ip);
            mac = NormalizeMac(mac);
            if (!Regex.IsMatch(mac, @"^[A-F0-9]{12}\z") || mac == "000000000000" ||
                (Convert.ToByte(mac.Substring(0, 2), 16) & 1) != 0)
                throw new InvalidDataException("请填写 PLC 接口的单播 MAC 地址。");
        }

        internal Mode Effective(Operation action, long now)
        {
            Mode mode = Modes[action.Key];
            if (FieldReview) return Mode.Deny;
            return action.Field && mode == Mode.Allow && Until != 0 && now >= Until ? Mode.Deny : mode;
        }

        // Legacy layout for importing existing protected settings and round-trip tests only.
        internal const string Format = "OpennessDesk/12";

        internal byte[] Encode()
        {
            Validate();
            return Encoding.UTF8.GetBytes(string.Join("\n", new[] {
                Format, Project, SourceRoot, PlcName, Until.ToString(CultureInfo.InvariantCulture)
            }.Concat(Actions.Select(a => a.Key + "=" + Modes[a.Key]))
             .Concat(Plcs.SelectMany(plc => new[] { plc.Name, plc.CpuType, plc.Adapter,
                 plc.Number.ToString(CultureInfo.InvariantCulture), plc.IP, plc.Mac,
                 // Only the in-memory comparison and test representation uses this separator.
                 // Neither opaque envelope can contain a tab. Project XML never carries either.
                 plc.WebBlob.Length == 0 ? plc.PasswordBlob : plc.PasswordBlob + "\t" + plc.WebBlob,
                 plc.Kind.ToString(), plc.InstanceName, plc.SimInterface }))));
        }

        internal static Policy Decode(byte[] data)
        {
            var lines = new UTF8Encoding(false, true).GetString(data).Split('\n');
            const int header = 5;
            bool legacy = lines[0] == "OpennessDesk/4";
            // Missing grants stay at their default Deny. Never accept a newer
            // action embedded in an old format or infer a grant from trial.
            bool previous = legacy || lines[0] == "OpennessDesk/5";
            var actions = previous ? BeforeRetire.Where(a => a.Key != "trial-download").ToArray() :
                lines[0] == "OpennessDesk/6" ? BeforeRetire :
                lines[0] == "OpennessDesk/8" ? V8Actions :
                lines[0] == "OpennessDesk/9" ? V9Actions :
                lines[0] == "OpennessDesk/10" ? V10Actions :
                lines[0] == "OpennessDesk/11" ? V11Actions : Actions;
            int perPlc = legacy ? 7 : 10;
            int offset = header + actions.Length;
            if ((!previous && lines[0] != "OpennessDesk/6" && lines[0] != "OpennessDesk/8" &&
                lines[0] != "OpennessDesk/9" && lines[0] != "OpennessDesk/10" &&
                lines[0] != "OpennessDesk/11" && lines[0] != Format) ||
                lines.Length <= offset || (lines.Length - offset) % perPlc != 0)
                throw new InvalidDataException("权限文件格式不匹配。");
            var p = new Policy { Project = lines[1], SourceRoot = lines[2],
                Until = long.Parse(lines[4], CultureInfo.InvariantCulture) };
            p.LoadModes(lines, header, actions);
            var plcs = new List<PlcInfo>();
            for (int i = offset; i < lines.Length; i += perPlc)
            {
                var plc = new PlcInfo(lines[i], lines[i + 1]) {
                    Adapter = lines[i + 2], Number = int.Parse(lines[i + 3], CultureInfo.InvariantCulture),
                    IP = lines[i + 4], Mac = lines[i + 5]
                };
                if (legacy)
                {
                    if (new NetworkCard(plc.Adapter, plc.Number).Supports(BindingKind.TcpIp))
                        plc.Kind = BindingKind.TcpIp;
                }
                else
                {
                    if (!Enum.TryParse(lines[i + 7], out plc.Kind) || plc.Kind.ToString() != lines[i + 7])
                        throw new InvalidDataException("PLC 绑定方式无效。");
                    string credentials = lines[i + 6];
                    int separator = lines[0] == Format ? credentials.IndexOf('\t') : -1;
                    if (separator >= 0)
                    {
                        plc.PasswordBlob = credentials.Substring(0, separator);
                        plc.WebBlob = credentials.Substring(separator + 1);
                        if (plc.WebBlob.Length == 0) throw new InvalidDataException("PLC Web API 凭据缺失。");
                    }
                    else plc.PasswordBlob = credentials;
                    plc.InstanceName = lines[i + 8];
                    plc.SimInterface = lines[i + 9];
                }
                plcs.Add(plc);
            }
            p.SetPlcs(plcs.ToArray(), lines[3]);
            p.Validate();
            if (actions != Actions) p.RequireReview();
            return p;
        }

        internal void LoadModes(string[] lines, int offset, Operation[] actions)
        {
            foreach (var action in actions)
            {
                var entry = lines[offset++].Split('=');
                if (entry.Length != 2 || entry[0] != action.Key || !Enum.TryParse(entry[1], out Mode mode) ||
                    !Enum.IsDefined(typeof(Mode), mode) || mode.ToString() != entry[1] ||
                    (mode == Mode.Allow && (action.Key == "cleanup" || action.Key == "pwm-apply" ||
                        (actions == V10Actions && action.Key == "configure"))))
                    throw new InvalidDataException("权限项或值无效。");
                // Earlier grants and their time limits cannot activate a broader
                // category in the new target model. Still validate every entry.
                if (actions == Actions) Modes[action.Key] = mode;
            }
        }

        private static PolicyStore InstalledStore => new PolicyStore(Path.Combine(Paths.Home, "permissions.bin"), Paths.Exe);
        internal static Policy Read(PolicyPhase phase = PolicyPhase.Initial) => InstalledStore.Read(phase);

        internal static Policy OpenForEdit()
        {
            Paths.CheckInstalled();
            var store = InstalledStore;
            var p = store.ReadForEdit();
            if (!p.NeedsUpgrade) return p;
            using (var job = new System.Threading.Mutex(true, @"Local\OpennessDesk.Job", out bool created))
            {
                if (!created) throw new InvalidOperationException("工具正在处理工程操作，请等操作结束后再打开面板迁移设置。");
                return store.Migrate(p);
            }
        }

        internal void Save(string expected, PolicyReadException reset)
        {
            Paths.CheckInstalled();
            var saved = InstalledStore.Save(this, expected, reset);
            Revision = saved.Revision;
            Generation = saved.Generation;
        }
    }

    internal sealed class Request
    {
        internal readonly string Command, PlcName, RetirePath;
        internal readonly Operation[] Required;
        internal readonly string[] Sources;
        internal readonly bool Field, Download, CompileTypes, ReviewRetire;
        internal readonly bool ExportCurrent, BoundTrial;
        internal readonly BridgeRequest Bridge;
        internal readonly RuntimeOps Runtime;
        internal readonly WebOps Web;
        private readonly NetworkCard selectedCard;
        internal bool Discovery => Command == "adapters" || Command == "search";
        internal bool TrialDownload => Command == "trial-download";
        internal bool Cleanup => Command == "cleanup";
        internal bool Deletes => RetirePath != null && !ReviewRetire;
        internal bool VerifyTarget => Download || Command == "probe" || Runtime != null || Web != null;
        internal bool Includes(string name) => Required.Any(op => op.Key == name);

        internal Request(string[] args, NetworkCard card = null)
        {
            Command = args.FirstOrDefault() == "pwm-status" ? "hw-export" : args.FirstOrDefault();
            // Permission keys are not an executable command registry. Parse the
            // actual request first, then authorize the effects of its inputs.
            var keys = new List<string>();
            switch (Command)
            {
                case "import": case "delete": case "references": case "compile-only": case "save": break;
                case "adapters": case "search": case "probe": case "apply": break;
                case "status": case "export": case "archive": case "trial": case "compile":
                case "download-changes": case "download-software": case "download-all": case "trial-download":
                    keys.Add(Command);
                    break;
                case "cleanup": keys.Add("code-edit"); break;
                case "pwm-preview": case "pwm-verify": case "pwm-apply":
                    throw new ArgumentException("旧 PWM 专项表已停用。请用 hw-export 或 hw-read 取得实际字段，按公开路径使用 hw-set 或 hw-write，不会自动转换或执行旧表。");
                default:
                    if (!BridgeRequest.Supports(Command) && !RuntimeOps.Handles(Command) && !WebOps.Handles(Command))
                        throw new ArgumentException("无效命令。使用 help 查看支持的命令。");
                    break;
            }
            if (card != null && Command != "search") throw new ArgumentException("仅搜索可临时选择网卡。");
            selectedCard = card;
            Download = TrialDownload || Command.StartsWith("download-", StringComparison.Ordinal);
            Field = Command == "search" || Command == "probe" || Download || RuntimeOps.Handles(Command) || WebOps.Handles(Command);
            var rest = args.Skip(1).ToArray();
            if (rest.FirstOrDefault() == "--plc")
            {
                PlcName = rest.ElementAtOrDefault(1);
                if (string.IsNullOrWhiteSpace(PlcName) || PlcName.StartsWith("--", StringComparison.Ordinal) ||
                    PlcName.Any(char.IsControl))
                    throw new ArgumentException("请在 --plc 后指定一台 PLC 的完整名称。");
                rest = rest.Skip(2).ToArray();
            }
            if (rest.Contains("--plc")) throw new ArgumentException("--plc 只能在命令之后指定一次。");
            if (Command == "trial" && rest.FirstOrDefault() == "--bound")
            {
                if (PlcName == null) throw new ArgumentException("定向试编须用 trial --plc <名称> --bound 明确选择绑定。");
                BoundTrial = true;
                rest = rest.Skip(1).ToArray();
            }
            if (Command == "export" && rest.SequenceEqual(new[] { "--current" }))
            {
                if (PlcName == null) throw new ArgumentException("导出当前会话须用 export --plc <名称> --current。");
                ExportCurrent = true;
                rest = Array.Empty<string>();
            }
            if (WebOps.Handles(Command))
            {
                if (PlcName == null) throw new ArgumentException("Web API 命令须用 --plc 指定一台已绑定的 PLC。");
                Web = WebOps.Parse(Command, rest);
                Sources = Array.Empty<string>();
                Required = Array.Empty<Operation>();
                return;
            }
            if (RuntimeOps.Handles(Command))
            {
                if (PlcName == null) throw new ArgumentException("仿真操作须用 --plc 指定已绑定的 PLC。");
                Runtime = RuntimeOps.Parse(Command, rest);
                Sources = Array.Empty<string>();
                Required = Array.Empty<Operation>();
                return;
            }
            if (BridgeRequest.Supports(Command))
            {
                Bridge = new BridgeRequest(Command, PlcName, rest);
                Sources = Bridge.Inputs;
                Required = Bridge.Permissions.Select(k => Policy.V11Actions.Single(a => a.Key == k)).ToArray();
                return;
            }
            if (TrialDownload && PlcName == null)
                throw new ArgumentException("副本仿真下载必须用 --plc 明确指定已绑定的 Softbus PLC。");
            if (Cleanup && (PlcName == null || rest.Length != 2 || rest[0] != "--retire"))
                throw new ArgumentException("仅支持 cleanup --plc <名称> --retire <受审.tsv>。不接受导入、下载或其他选项。");
            if (Download)
            {
                int options = rest.TakeWhile(s => s == "--stop" || s == "--start").Count();
                foreach (string option in rest.Take(options))
                {
                    if (keys.Contains(option.Substring(2)))
                        throw new ArgumentException("仅支持可选的 --stop 和 --start，各限一次。");
                    keys.Add(option.Substring(2));
                }
                rest = rest.Skip(options).ToArray();
                if (TrialDownload) keys.AddRange(new[] { "trial", "download-software" });
            }
            CompileTypes = (Command == "trial" || Command == "apply") && rest.FirstOrDefault() == "--compile-types";
            if (CompileTypes) rest = rest.Skip(1).ToArray();
            ReviewRetire = rest.FirstOrDefault() == "--review-retire";
            if (ReviewRetire || rest.FirstOrDefault() == "--retire")
            {
                if (ReviewRetire && Command != "trial")
                    throw new ArgumentException("--review-retire 仅限 trial。");
                if ((Command != "trial" && !TrialDownload && !Cleanup) || PlcName == null)
                    throw new ArgumentException("退役预审仅限 trial，退役仅限 trial、trial-download 或 cleanup，必须用 --plc 明确指定 PLC。");
                RetirePath = rest.ElementAtOrDefault(1);
                if (string.IsNullOrWhiteSpace(RetirePath) || RetirePath.StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException("请在 " + rest[0] + " 后指定源目录内的 .tsv 清单。");
                ImportSyntax.RetireParts(RetirePath);
                rest = rest.Skip(2).ToArray();
            }
            if (Command != "trial" && Command != "apply" && !TrialDownload && rest.Length != 0)
                throw new ArgumentException("该命令不接受附加参数。");
            if (rest.Any(s => s.StartsWith("--", StringComparison.Ordinal)))
                throw new ArgumentException("请核对选项及顺序，各选项只可在输入清单之前指定一次。");
            if (CompileTypes && rest.Length == 0)
                throw new ArgumentException("--compile-types 须提供类型和后续输入。");
            if (Command == "apply" && rest.Length == 0) throw new ArgumentException("写回必须指定输入文件。");
            Sources = rest;
            if (Command == "apply")
            {
                var domains = Sources.Select(s => ImportSyntax.WritePermission(ImportSyntax.Parse(s).Kind)).ToArray();
                if (domains.Contains("code-edit")) keys.Add("code-edit");
                if (domains.Contains("configure")) keys.Add("configure");
            }
            else if (TrialDownload || RetirePath != null)
                foreach (var source in Sources) ImportSyntax.Parse(source);
            if (Sources.Length > 0 || Deletes) keys.Add("copy-edit");
            if (Command == "apply") keys.AddRange(new[] { "trial", "compile" });
            if (Cleanup) keys.AddRange(new[] { "trial", "archive", "compile" });
            if (Command == "apply" || Command == "compile" || Command == "trial" || Download) keys.Add("archive");
            if (Cleanup || Command == "apply" || Command == "compile") keys.Add("save");
            Required = keys.Select(k => Policy.V11Actions.Single(a => a.Key == k)).ToArray();
        }

        // Required describes execution steps (including --stop/--start). Only
        // the three domains below are authorizations. Derive them from the
        // actual target and inputs, never from a caller-supplied scope.
        internal IEnumerable<Operation> RequiredFor(Policy policy)
        {
            bool simulated = Command == "search" ? SearchCard(policy).Supports(BindingKind.TcpIp)
                : policy.Kind != BindingKind.Physical;
            string prefix = !Field && !BoundTrial ? "" : simulated ? "sim-" : "physical-";
            Operation Domain(string key) => Policy.Actions.Single(a => a.Key == prefix + key);
            // A standalone save persists the whole session. In contrast,
            // --save requires a clean starting point and inherits its operation.
            bool hardware = Command == "save" || Includes("configure");
            bool program = Command == "save" || Deletes || Includes("code-edit");
            foreach (string source in Sources)
            {
                string domain = ImportSyntax.WritePermission(ImportSyntax.Parse(source).Kind);
                hardware |= domain == "configure";
                program |= domain == "code-edit";
            }
            if (hardware) yield return Domain("hardware");
            if (program) yield return Domain("program");
            if (Field || Includes("compile") || Includes("trial")) yield return Domain("deploy");
        }

        // A selection made in the panel is scoped to this search. CLI searches use the saved PLC interface.
        internal NetworkCard SearchCard(Policy policy)
        {
            if (Command != "search") throw new InvalidOperationException("当前操作不是搜索。");
            if (selectedCard == null && policy.Kind == BindingKind.Softbus)
                throw new InvalidDataException("Softbus 目标不使用网卡搜索，请在“指定地址”中刷新仿真实例。");
            var card = selectedCard ?? new NetworkCard(policy.Adapter, policy.Number);
            Policy.ValidateCard(card.Name, card.Number);
            if (!card.Supports(BindingKind.Physical) && !card.Supports(BindingKind.TcpIp))
                throw new InvalidDataException("请选择真实 PLC 网卡或 PLCSIM 虚拟以太网卡进行搜索。");
            return card;
        }

        internal bool NeedsConfirmation(Policy policy, long now)
        {
            policy.Validate();
            if (PlcName != null && PlcName != policy.PlcName)
                throw new UnauthorizedAccessException("请求与当前 PLC 不匹配。");
            if (Discovery)
            {
                if (policy.Project.Length == 0) throw new InvalidDataException("请在项目设置中选择工程并保存。");
                if (Command == "adapters") return false;
                SearchCard(policy);
            }
            if (Web != null && policy.Kind == BindingKind.Softbus)
                throw new UnauthorizedAccessException("Web API 仅支持已绑定的实机或 TCP/IP 仿真。Softbus 使用 sim-* 命令。");
            if ((TrialDownload || Runtime != null) && (policy.Kind != BindingKind.Softbus || !policy.HasTarget))
                throw new UnauthorizedAccessException("此操作仅限已完整绑定的本机 Softbus 实例。");
            if ((VerifyTarget || BoundTrial) && (policy.Project.Length == 0 || !policy.HasTarget))
                throw new UnauthorizedAccessException("请先为 " + policy.PlcName + " 绑定网络目标或 Softbus 实例。");
            bool confirm = false;
            foreach (var action in RequiredFor(policy))
            {
                var mode = policy.Effective(action, now);
                if (mode == Mode.Deny)
                    throw new UnauthorizedAccessException("已禁止或授权已到期，操作取消。" + action.Title);
                confirm |= mode == Mode.Ask;
            }
            return confirm;
        }

        internal void Recheck(Policy approved)
        {
            Policy active = Policy.Read(PolicyPhase.Recheck);
            if (active.Revision != approved.Revision)
                throw new UnauthorizedAccessException(PolicyReadException.Describe(PolicyPhase.Recheck, PolicyStep.Changed));
            NeedsConfirmation(active.ForPlc(approved.PlcName), DateTime.UtcNow.Ticks);
        }
    }
}
