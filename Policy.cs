using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OpennessDesk
{
    internal enum Mode { Deny, Ask, Allow }
    internal enum BindingKind { Physical, TcpIp, Softbus }

    internal enum PolicyPhase { Initial, Recheck, BeforeSave, AfterSave }
    internal enum PolicyStep { Read, Identity, Unprotect, Decode, Missing, Changed }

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
                case PolicyStep.Unprotect: why = "无法解密配置。可能与程序更新、Windows 账户变化或文件损坏有关。"; break;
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
        internal Operation(string key, string title, string detail, bool field = false)
        {
            Key = key; Title = title; Detail = detail; Field = field;
        }
    }

    internal sealed class PlcInfo
    {
        internal string Name, CpuType;
        internal BindingKind Kind;
        internal string Adapter = "", IP = "", Mac = "", PasswordBlob = "";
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
            new Operation("status", "读取工程", "工程状态、块统计及本机 PN/IE 接口"),
            new Operation("export", "导出快照", "块、类型、变量表、I/O 和 OPC UA 接口"),
            new Operation("archive", "工程归档", "生成新的 .zap21 文件，不覆盖旧归档"),
            new Operation("trial", "副本试编", "从归档还原，按清单导入并编译副本"),
            new Operation("compile", "编译原工程", "编译 PLC 软件并保存，先归档"),
            new Operation("apply", "写回原工程", "副本验证后导入、编译、保存并归档"),
            new Operation("download-changes", "软件增量下载", "更新有变化的程序，可能立即影响运行", true),
            new Operation("download-software", "完整软件下载", "下载全部软件，可能改变数据及输出", true),
            new Operation("download-all", "硬件和软件下载", "更改设备组态与全部软件", true),
            new Operation("trial-download", "副本仿真下载", "仅本机 Softbus，另需副本试编、归档和完整软件下载权限", true),
            new Operation("stop", "下载时停机", "允许 TIA 按需停止模块，影响现场输出", true),
            new Operation("start", "下载后启动", "允许 TIA 启动模块，可能使设备动作", true)
        };

        internal Dictionary<string, Mode> Modes = Actions.ToDictionary(a => a.Key, a => a.Field ? Mode.Deny : Mode.Ask);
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
        internal string Adapter { get => selected?.Adapter ?? ""; set => selected.Adapter = value; }
        internal int Number { get => selected?.Number ?? 1; set => selected.Number = value; }
        internal long Until;
        internal const string NoFile = "default";
        internal string Revision = NoFile;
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

        private static bool LocalPath(string path) =>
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
            if (string.IsNullOrEmpty(path)) return "未配置。导入前请在“项目设置”选择专用目录并保存。";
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
                    plc.PasswordBlob == null || plc.PasswordBlob.Any(char.IsControl))
                    throw new InvalidDataException("PLC 目标配置无效。");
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
            // Only a complete binding can be used for a probe or download.
            if (!Plcs.Any(plc => plc.HasTarget))
                throw new InvalidDataException("请先为需要下载的 PLC 绑定网络目标或 Softbus 实例。");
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
            return action.Field && mode == Mode.Allow && Until != 0 && now >= Until ? Mode.Deny : mode;
        }

        // No command line policy setter. A changed binary or relocated installation cannot inherit grants.
        private const string Format = "OpennessDesk/6";
        private static string Settings => Path.Combine(Paths.Home, "permissions.bin");
        private static byte[] Entropy(string exe) => Encoding.UTF8.GetBytes("OpennessDesk/v1\n" + exe + "\n" +
            Paths.Hash(exe) + "\n" + File.GetLastWriteTimeUtc(exe).Ticks);

        internal byte[] Encode()
        {
            Validate();
            return Encoding.UTF8.GetBytes(string.Join("\n", new[] {
                Format, Project, SourceRoot, PlcName, Until.ToString(CultureInfo.InvariantCulture)
            }.Concat(Actions.Select(a => a.Key + "=" + Modes[a.Key]))
             .Concat(Plcs.SelectMany(plc => new[] { plc.Name, plc.CpuType, plc.Adapter,
                 plc.Number.ToString(CultureInfo.InvariantCulture), plc.IP, plc.Mac, plc.PasswordBlob,
                 plc.Kind.ToString(), plc.InstanceName, plc.SimInterface }))));
        }

        internal static Policy Decode(byte[] data)
        {
            var lines = new UTF8Encoding(false, true).GetString(data).Split('\n');
            const int header = 5;
            bool legacy = lines[0] == "OpennessDesk/4";
            // v4 and v5 have no grant for trial downloads. Keep the default Deny.
            bool previous = legacy || lines[0] == "OpennessDesk/5";
            var actions = previous ? Actions.Where(a => a.Key != "trial-download").ToArray() : Actions;
            int perPlc = legacy ? 7 : 10;
            int offset = header + actions.Length;
            if ((!previous && lines[0] != Format) || lines.Length <= offset || (lines.Length - offset) % perPlc != 0)
                throw new InvalidDataException("权限文件格式不匹配。");
            var p = new Policy { Project = lines[1], SourceRoot = lines[2],
                Until = long.Parse(lines[4], CultureInfo.InvariantCulture) };
            for (int i = 0; i < actions.Length; i++)
            {
                var entry = lines[i + header].Split('=');
                if (entry.Length != 2 || entry[0] != actions[i].Key) throw new InvalidDataException("权限项不匹配。");
                if (!Enum.TryParse(entry[1], out Mode mode) || mode.ToString() != entry[1])
                    throw new InvalidDataException("权限值无效。");
                p.Modes[entry[0]] = mode;
            }
            // v4 had neither a binding kind nor a credential scoped to that kind.
            if (legacy)
            {
                foreach (var action in Actions.Where(a => a.Field)) p.Modes[action.Key] = Mode.Deny;
                p.Until = 0;
            }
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
                    plc.PasswordBlob = lines[i + 6];
                    plc.InstanceName = lines[i + 8];
                    plc.SimInterface = lines[i + 9];
                }
                plcs.Add(plc);
            }
            p.SetPlcs(plcs.ToArray(), lines[3]);
            p.Validate();
            return p;
        }

        internal static Policy Read(PolicyPhase phase = PolicyPhase.Initial) => ReadFile(Settings, Paths.Exe, phase);

        internal static Policy ReadFile(string file, string exe, PolicyPhase phase = PolicyPhase.Initial)
        {
            var step = PolicyStep.Read;
            string revision = null;
            try
            {
                var blob = File.ReadAllBytes(file);
                using (var sha = SHA256.Create()) revision = Convert.ToBase64String(sha.ComputeHash(blob));
                step = PolicyStep.Identity;
                var entropy = Entropy(exe);
                step = PolicyStep.Unprotect;
                var data = ProtectedData.Unprotect(blob, entropy, DataProtectionScope.CurrentUser);
                step = PolicyStep.Decode;
                var p = Decode(data);
                p.Revision = revision;
                return p;
            }
            catch (Exception ex) when (step == PolicyStep.Read &&
                (ex is FileNotFoundException || ex is DirectoryNotFoundException))
            {
                if (phase == PolicyPhase.Initial || phase == PolicyPhase.BeforeSave) return new Policy();
                throw new PolicyReadException(phase, PolicyStep.Missing);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is System.Security.SecurityException || ex is CryptographicException || ex is InvalidDataException ||
                ex is ArgumentException || ex is OverflowException || ex is FormatException || ex is NotSupportedException)
            {
                throw new PolicyReadException(phase, step, revision);
            }
        }

        // A reset decision applies only to the unreadable file that prompted it.
        // Refuse to replace it if the error clears or another panel has saved since.
        internal static void CheckSaveBase(string file, string exe, string expected, PolicyReadException reset)
        {
            try
            {
                var active = ReadFile(file, exe, PolicyPhase.BeforeSave);
                if (reset == null && active.Revision == expected) return;
            }
            catch (PolicyReadException ex) when (reset != null && reset.SameFailure(ex)) { return; }
            throw new PolicyReadException(PolicyPhase.BeforeSave, PolicyStep.Changed);
        }

        internal void Save(string expected, PolicyReadException reset)
        {
            Paths.CheckInstalled();
            if (Project.Length == 0) throw new InvalidDataException("请先在项目设置中选择工程。");
            // Revocation must work even when the bound project or source volume has gone missing.
            // Validate changed paths on the panel. Always re-check them on actual use.
            var blob = ProtectedData.Protect(Encode(), Entropy(Paths.Exe), DataProtectionScope.CurrentUser);
            CheckSaveBase(Settings, Paths.Exe, expected, reset);
            string tmp = Settings + "." + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(tmp, blob);
            if (reset != null || expected != NoFile) File.Replace(tmp, Settings, null);
            else File.Move(tmp, Settings);
            var saved = Read(PolicyPhase.AfterSave);
            using (var sha = SHA256.Create())
                if (saved.Revision != Convert.ToBase64String(sha.ComputeHash(blob)))
                    throw new PolicyReadException(PolicyPhase.AfterSave, PolicyStep.Changed);
            Revision = saved.Revision;
        }
    }

    internal sealed class Request
    {
        internal readonly string Command, PlcName;
        internal readonly Operation[] Required;
        internal readonly string[] Sources;
        internal readonly bool Field, Download;
        private readonly NetworkCard selectedCard;
        internal bool Discovery => Command == "adapters" || Command == "search";
        internal bool TrialDownload => Command == "trial-download";
        internal bool VerifyTarget => Download || Command == "probe";
        internal bool Includes(string name) => Required.Any(op => op.Key == name);

        internal Request(string[] args, NetworkCard card = null)
        {
            Command = args.FirstOrDefault();
            var task = Policy.Actions.SingleOrDefault(a => a.Key == Command);
            if ((!Discovery && Command != "probe" && task == null) || Command == "stop" || Command == "start")
                throw new ArgumentException("无效命令。使用 help 查看支持的命令，启停仅限下载过程。");
            if (card != null && Command != "search") throw new ArgumentException("仅搜索可临时选择网卡。");
            selectedCard = card;
            // Network reads still require the open TIA UI session, even without a permission entry.
            Field = Command == "search" || Command == "probe" || task?.Field == true;
            Download = TrialDownload || Command.StartsWith("download-", StringComparison.Ordinal);
            var keys = new List<string>();
            if (task != null) keys.Add(Command);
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
            if (TrialDownload && PlcName == null)
                throw new ArgumentException("副本仿真下载必须用 --plc 明确指定已绑定的 Softbus PLC。");
            Sources = new string[0];
            if (Command == "trial" || Command == "apply")
            {
                if (Command == "apply" && rest.Length == 0) throw new ArgumentException("写回必须指定输入文件。");
                Sources = rest;
            }
            else if (Download)
            {
                int options = TrialDownload
                    ? rest.TakeWhile(s => s.StartsWith("--", StringComparison.Ordinal)).Count() : rest.Length;
                foreach (string option in rest.Take(options))
                {
                    if ((option != "--stop" && option != "--start") || keys.Contains(option.Substring(2)))
                        throw new ArgumentException("仅支持可选的 --stop 和 --start，各限一次。");
                    keys.Add(option.Substring(2));
                }
                if (TrialDownload)
                {
                    keys.AddRange(new[] { "trial", "download-software" });
                    Sources = rest.Skip(options).ToArray();
                    if (Sources.Any(s => s.StartsWith("--", StringComparison.Ordinal)))
                        throw new ArgumentException("启停选项需在试编输入之前指定。");
                    foreach (var source in Sources) ImportSyntax.Parse(source);
                }
            }
            else if (rest.Length != 0) throw new ArgumentException("该命令不接受附加参数。");

            if (Command == "apply") keys.AddRange(new[] { "trial", "compile" });
            if (Command == "apply" || Command == "compile" || Command == "trial" || Download) keys.Add("archive");
            Required = keys.Select(k => Policy.Actions.Single(a => a.Key == k)).ToArray();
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
                if (Command == "search") SearchCard(policy);
                return false;
            }
            if (TrialDownload && (policy.Kind != BindingKind.Softbus || !policy.HasTarget))
                throw new UnauthorizedAccessException("副本仿真下载仅限已完整绑定的本机 Softbus 实例。");
            if (VerifyTarget && (policy.Project.Length == 0 || !policy.HasTarget))
                throw new UnauthorizedAccessException("请先为 " + policy.PlcName + " 绑定网络目标或 Softbus 实例。");
            bool confirm = false;
            foreach (var action in Required)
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
