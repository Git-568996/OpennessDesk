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

    internal sealed class Policy
    {
        internal static readonly Operation[] Actions = {
            new Operation("status", "读取工程", "工程状态、块统计及本机 PN/IE 接口"),
            new Operation("export", "导出快照", "块、类型、变量表、I/O 和 OPC UA 接口"),
            new Operation("archive", "工程归档", "生成新的 .zap21 文件，不覆盖旧归档"),
            new Operation("trial", "副本试编", "从归档还原，按清单导入并编译副本"),
            new Operation("compile", "编译原工程", "编译 PLC 软件并保存，先归档"),
            new Operation("apply", "写回原工程", "副本验证后导入、编译、保存并归档"),
            new Operation("search", "搜索 PLC", "只读搜索已选 PN/IE 网卡上的可访问设备", true),
            new Operation("probe", "核对设备", "在指定网卡核对目标 IP 和 MAC", true),
            new Operation("download-changes", "软件增量下载", "更新有变化的程序，可能立即影响运行", true),
            new Operation("download-software", "完整软件下载", "下载全部软件，可能改变数据及输出", true),
            new Operation("download-all", "硬件和软件下载", "更改设备组态与全部软件", true),
            new Operation("stop", "下载时停机", "允许 TIA 按需停止模块，影响现场输出", true),
            new Operation("start", "下载后启动", "允许 TIA 启动模块，可能使设备动作", true)
        };

        internal Dictionary<string, Mode> Modes = Actions.ToDictionary(a => a.Key, a => a.Field ? Mode.Deny : Mode.Ask);
        internal string Project = "", SourceRoot = "", PlcName = "Main", CpuType = "";
        internal string IP = "", Mac = "", Adapter = "";
        internal string PasswordBlob = "";
        internal int Number = 1;
        internal long Until;
        internal string Revision = "default";
        internal string Target => $"{IP}   {Mac}   PN/IE  {Adapter}  #{Number}";

        internal static string NormalizeMac(string value) =>
            (value ?? "").Replace(":", "").Replace("-", "").Replace(".", "").ToUpperInvariant();

        private static bool LocalPath(string path) =>
            Regex.IsMatch(path, @"^[A-Za-z]:\\") && path.IndexOf(':', 2) == -1 &&
            path == Path.GetFullPath(path) && path == path.Trim();

        internal void RequireProject()
        {
            Validate();
            if (Project.Length == 0) throw new InvalidDataException("请在项目设置中选择工程并保存。");
            if (!File.Exists(Project)) throw new FileNotFoundException("未找到已绑定的本地工程。", Project);
            Paths.RejectLink(Project);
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
                Number < 0 || new[] { IP, Mac, Adapter, Project, SourceRoot, PlcName, CpuType }.Any(v => v == null || v.Length > 255 || v.Any(char.IsControl)))
                throw new InvalidDataException("权限配置无效。");
            if (Project.Length > 0 && (!LocalPath(Project) ||
                !".ap21".Equals(Path.GetExtension(Project), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("请选择本地 TIA V21 工程（.ap21）。");
            if (SourceRoot.Length > 0 && (!LocalPath(SourceRoot) || Path.GetPathRoot(SourceRoot) == SourceRoot))
                throw new InvalidDataException("请选择专用的本地源文件目录。");
            if (string.IsNullOrWhiteSpace(PlcName)) throw new InvalidDataException("请填写 PLC 软件名称。");
            if (!Actions.Any(a => a.Field && Modes[a.Key] != Mode.Deny)) return;
            if (Project.Length == 0) throw new InvalidDataException("现场操作需要指定工程。");
            if (string.IsNullOrWhiteSpace(Adapter) || Adapter != Adapter.Trim())
                throw new InvalidDataException("请到“现场 PLC”刷新并选择 PN/IE 网卡。");
            // Search can run before a controller has been selected. Every other field grant needs a target.
            if (!Actions.Any(a => a.Field && a.Key != "search" && Modes[a.Key] != Mode.Deny)) return;
            if (string.IsNullOrWhiteSpace(CpuType))
                throw new InvalidDataException("核对设备或下载需要指定 CPU TypeIdentifier。");
            ValidateAddress(IP, Mac);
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
        private static string Settings => Path.Combine(Paths.Home, "permissions.bin");
        private static byte[] Entropy => Encoding.UTF8.GetBytes("OpennessDesk/v1\n" + Paths.Exe + "\n" +
            Paths.Hash(Paths.Exe) + "\n" + File.GetLastWriteTimeUtc(Paths.Exe).Ticks);

        internal byte[] Encode()
        {
            Validate();
            return Encoding.UTF8.GetBytes(string.Join("\n", new[] {
                Project, SourceRoot, PlcName, CpuType, IP, Mac, Adapter, Number.ToString(CultureInfo.InvariantCulture), Until.ToString(CultureInfo.InvariantCulture)
            }.Concat(Actions.Select(a => a.Key + "=" + Modes[a.Key])).Concat(new[] { PasswordBlob })));
        }

        internal static Policy Decode(byte[] data)
        {
            var lines = Encoding.UTF8.GetString(data).Split('\n');
            if (lines.Length != 10 + Actions.Length) throw new InvalidDataException("权限文件格式不匹配。");
            var p = new Policy { Project = lines[0], SourceRoot = lines[1], PlcName = lines[2], CpuType = lines[3],
                IP = lines[4], Mac = lines[5], Adapter = lines[6],
                Number = int.Parse(lines[7], CultureInfo.InvariantCulture),
                Until = long.Parse(lines[8], CultureInfo.InvariantCulture), PasswordBlob = lines[lines.Length - 1] };
            for (int i = 0; i < Actions.Length; i++)
            {
                var entry = lines[i + 9].Split('=');
                if (entry.Length != 2 || entry[0] != Actions[i].Key) throw new InvalidDataException("权限项不匹配。");
                p.Modes[entry[0]] = (Mode)Enum.Parse(typeof(Mode), entry[1]);
            }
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
        internal readonly string Command;
        internal readonly Operation[] Required;
        internal readonly string[] Sources;
        internal readonly bool Field, Download;
        internal bool Includes(string name) => Required.Any(op => op.Key == name);

        internal Request(string[] args)
        {
            Command = args.FirstOrDefault();
            string permission = Command == "adapters" ? "status" : Command;
            var task = Policy.Actions.SingleOrDefault(a => a.Key == permission);
            if (task == null || Command == "stop" || Command == "start")
                throw new ArgumentException("无效命令。使用 help 查看支持的命令，启停仅限下载过程。");
            Field = task.Field;
            Download = Command.StartsWith("download-", StringComparison.Ordinal);
            var keys = new List<string> { permission };
            var rest = args.Skip(1).ToArray();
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
                keys.Add("probe");
            }
            else if (rest.Length != 0) throw new ArgumentException("该命令不接受附加参数。");

            if (Command == "apply") keys.AddRange(new[] { "trial", "compile" });
            if (Command == "apply" || Command == "compile" || Command == "trial" || Download) keys.Add("archive");
            Required = keys.Select(k => Policy.Actions.Single(a => a.Key == k)).ToArray();
        }

        internal bool NeedsConfirmation(Policy policy, long now)
        {
            policy.Validate();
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
            NeedsConfirmation(active, DateTime.UtcNow.Ticks);
        }
    }
}
