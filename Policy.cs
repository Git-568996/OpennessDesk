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
        internal string Adapter = "", IP = "", Mac = "", PasswordBlob = "";
        internal int Number = 1;
        internal string InterfaceText => Adapter.Length == 0 ? "未选网卡" : $"{Adapter}    #{Number}";
        internal bool HasTarget => Adapter.Length > 0 && IP.Length > 0 && Mac.Length > 0 &&
            !string.IsNullOrWhiteSpace(CpuType);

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
            new Operation("stop", "下载时停机", "允许 TIA 按需停止模块，影响现场输出", true),
            new Operation("start", "下载后启动", "允许 TIA 启动模块，可能使设备动作", true)
        };

        internal Dictionary<string, Mode> Modes = Actions.ToDictionary(a => a.Key, a => a.Field ? Mode.Deny : Mode.Ask);
        internal string Project = "", SourceRoot = "";
        internal PlcInfo[] Plcs { get; private set; } = Array.Empty<PlcInfo>();
        private PlcInfo selected;
        internal string PlcName => selected?.Name ?? "";
        internal string CpuType => selected?.CpuType ?? "";
        internal string IP { get => selected?.IP ?? ""; set => selected.IP = value; }
        internal string Mac { get => selected?.Mac ?? ""; set => selected.Mac = value; }
        internal string PasswordBlob { get => selected?.PasswordBlob ?? ""; set => selected.PasswordBlob = value; }
        internal string Adapter { get => selected?.Adapter ?? ""; set => selected.Adapter = value; }
        internal int Number { get => selected?.Number ?? 1; set => selected.Number = value; }
        internal long Until;
        internal string Revision = "default";
        internal string Target => $"{IP}   {Mac}   PN/IE  {Adapter}  #{Number}";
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

        internal DirectoryInfo Sources()
        {
            if (SourceRoot.Length == 0) throw new InvalidDataException("请先选择源文件根目录并保存。");
            Paths.RejectLink(SourceRoot);
            if (!Directory.Exists(SourceRoot)) throw new DirectoryNotFoundException("源文件根目录不存在。");
            return new DirectoryInfo(SourceRoot);
        }

        internal void Validate()
        {
            if (Modes.Count != Actions.Length || Actions.Any(a => !Modes.ContainsKey(a.Key) ||
                    !Enum.IsDefined(typeof(Mode), Modes[a.Key])) || Until < 0 || Until > DateTime.MaxValue.Ticks ||
                InvalidField(Project) || InvalidField(SourceRoot))
                throw new InvalidDataException("权限配置无效。");
            if (Project.Length > 0) CheckProjectPath(Project);
            if (SourceRoot.Length > 0 && (!LocalPath(SourceRoot) || Path.GetPathRoot(SourceRoot) == SourceRoot))
                throw new InvalidDataException("请选择专用的本地源文件目录。");
            if (Project.Length > 0 || Plcs.Length > 0) CheckNames(Plcs);
            var addresses = new HashSet<string>();
            var macs = new HashSet<string>();
            bool field = Actions.Any(a => a.Field && Modes[a.Key] != Mode.Deny);
            foreach (var plc in Plcs)
            {
                if (plc.Adapter != "" || plc.Number < 0) ValidateCard(plc.Adapter, plc.Number);
                if (InvalidField(plc.IP) || InvalidField(plc.Mac) || plc.PasswordBlob == null || plc.PasswordBlob.Any(char.IsControl))
                    throw new InvalidDataException("PLC 目标配置无效。");
                if (plc.IP.Length == 0 && plc.Mac.Length == 0 && plc.PasswordBlob.Length == 0) continue;
                ValidateAddress(plc.IP, plc.Mac);
                if (plc.PasswordBlob.Length != 0 && !plc.HasTarget)
                    throw new InvalidDataException("请核对 " + plc.Name + " 的工程 CPU 型号并为其选择 PN/IE 网卡。");
                if (!addresses.Add(plc.IP) || !macs.Add(NormalizeMac(plc.Mac)))
                    throw new InvalidDataException("多台 PLC 不能绑定相同的 IP 或 MAC。请核对 " + plc.Name);
            }
            if (!field) return;
            if (Project.Length == 0) throw new InvalidDataException("现场操作需要指定工程。");
            // Other PLCs may have manually entered addresses and no interface yet.
            // Only a complete binding can be used for a probe or download.
            if (!Plcs.Any(plc => plc.HasTarget))
                throw new InvalidDataException("请先为需要下载的 PLC 绑定 CPU 型号、网卡、IP 和 MAC。");
        }

        internal static void ValidateAddress(string ip, string mac)
        {
            if (!IPAddress.TryParse(ip, out var address) || address.ToString() != ip ||
                address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
                IPAddress.IsLoopback(address) || address.GetAddressBytes()[0] == 0 || address.GetAddressBytes()[0] >= 224)
                throw new InvalidDataException("请核实并填写 PLC 的单播 IPv4 地址。");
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
        private const string Format = "OpennessDesk/4";
        private static string Settings => Path.Combine(Paths.Home, "permissions.bin");
        private static byte[] Entropy => Encoding.UTF8.GetBytes("OpennessDesk/v1\n" + Paths.Exe + "\n" +
            Paths.Hash(Paths.Exe) + "\n" + File.GetLastWriteTimeUtc(Paths.Exe).Ticks);

        internal byte[] Encode()
        {
            Validate();
            return Encoding.UTF8.GetBytes(string.Join("\n", new[] {
                Format, Project, SourceRoot, PlcName, Until.ToString(CultureInfo.InvariantCulture)
            }.Concat(Actions.Select(a => a.Key + "=" + Modes[a.Key]))
             .Concat(Plcs.SelectMany(plc => new[] { plc.Name, plc.CpuType, plc.Adapter,
                 plc.Number.ToString(CultureInfo.InvariantCulture), plc.IP, plc.Mac, plc.PasswordBlob }))));
        }

        internal static Policy Decode(byte[] data)
        {
            var lines = Encoding.UTF8.GetString(data).Split('\n');
            const int header = 5, perPlc = 7;
            int offset = header + Actions.Length;
            if (lines[0] != Format || lines.Length <= offset || (lines.Length - offset) % perPlc != 0)
                throw new InvalidDataException("权限文件格式不匹配。");
            var p = new Policy { Project = lines[1], SourceRoot = lines[2],
                Until = long.Parse(lines[4], CultureInfo.InvariantCulture) };
            for (int i = 0; i < Actions.Length; i++)
            {
                var entry = lines[i + header].Split('=');
                if (entry.Length != 2 || entry[0] != Actions[i].Key) throw new InvalidDataException("权限项不匹配。");
                p.Modes[entry[0]] = (Mode)Enum.Parse(typeof(Mode), entry[1]);
            }
            var plcs = new List<PlcInfo>();
            for (int i = offset; i < lines.Length; i += perPlc)
                plcs.Add(new PlcInfo(lines[i], lines[i + 1]) {
                    Adapter = lines[i + 2], Number = int.Parse(lines[i + 3], CultureInfo.InvariantCulture),
                    IP = lines[i + 4], Mac = lines[i + 5], PasswordBlob = lines[i + 6]
                });
            p.SetPlcs(plcs.ToArray(), lines[3]);
            p.Validate();
            return p;
        }

        internal static Policy Read()
        {
            if (!File.Exists(Settings)) return new Policy();
            var blob = File.ReadAllBytes(Settings);
            var p = Decode(ProtectedData.Unprotect(blob, Entropy, DataProtectionScope.CurrentUser));
            using (var sha = SHA256.Create()) p.Revision = Convert.ToBase64String(sha.ComputeHash(blob));
            return p;
        }

        internal void Save()
        {
            Paths.CheckInstalled();
            if (Project.Length == 0) throw new InvalidDataException("请先在项目设置中选择工程。");
            // Revocation must work even when the bound project or source volume has gone missing.
            // Validate changed paths on the panel. Always re-check them on actual use.
            var blob = ProtectedData.Protect(Encode(), Entropy, DataProtectionScope.CurrentUser);
            string tmp = Settings + "." + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(tmp, blob);
            if (File.Exists(Settings)) File.Replace(tmp, Settings, null);
            else File.Move(tmp, Settings);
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
            Download = Command.StartsWith("download-", StringComparison.Ordinal);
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
            Sources = new string[0];
            if (Command == "trial" || Command == "apply")
            {
                if (Command == "apply" && rest.Length == 0) throw new ArgumentException("写回必须指定输入文件。");
                Sources = rest;
            }
            else if (Download)
            {
                foreach (string option in rest)
                {
                    if ((option != "--stop" && option != "--start") || keys.Contains(option.Substring(2)))
                        throw new ArgumentException("仅支持可选的 --stop 和 --start，各限一次。");
                    keys.Add(option.Substring(2));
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
            var card = selectedCard ?? new NetworkCard(policy.Adapter, policy.Number);
            Policy.ValidateCard(card.Name, card.Number);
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
            if (VerifyTarget && (policy.Project.Length == 0 || !policy.HasTarget))
                throw new UnauthorizedAccessException("请先为 " + policy.PlcName + " 绑定 CPU 型号、网卡、IP 和 MAC。");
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
            Policy active = Policy.Read();
            if (active.Revision != approved.Revision)
                throw new UnauthorizedAccessException("操作期间权限已变更，已阻止后续步骤。");
            NeedsConfirmation(active.ForPlc(approved.PlcName), DateTime.UtcNow.Ticks);
        }
    }
}
