using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Siemens.Engineering;
using Siemens.Engineering.Connection;
using Siemens.Engineering.Download;
using Siemens.Engineering.Download.Configurations;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Online.Configurations;

namespace OpennessDesk
{
    // Materialize values while attached. No Siemens objects cross the UI thread boundary.
    internal sealed class NetworkCard
    {
        internal const string VirtualEthernet = "Siemens PLCSIM Virtual Ethernet Adapter";
        internal const string LocalSimulator = "PLCSIM";
        internal readonly string Name;
        internal readonly int Number;
        internal NetworkCard(string name, int number) { Name = name; Number = number; }
        internal bool Matches(string name, int number) => Name == name && Number == number;
        internal bool Supports(BindingKind kind)
        {
            if (string.IsNullOrWhiteSpace(Name)) return false;
            if (kind == BindingKind.TcpIp) return Name.Equals(VirtualEthernet, StringComparison.OrdinalIgnoreCase);
            return kind == BindingKind.Physical && Name.IndexOf("PLCSIM", StringComparison.OrdinalIgnoreCase) < 0;
        }
        public override string ToString() => $"{Name}    #{Number}";
    }

    internal sealed class Station
    {
        internal readonly string Name, Series, Address, Mac;
        private static string Clean(string s) => new string((s ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        internal Station(string name, string series, string ip, string mac)
        {
            Name = Clean(name);
            Series = Clean(series);
            Address = ip ?? "";
            Mac = mac ?? "";
        }
        internal string BlockReason(IEnumerable<Station> devices)
        {
            try { Policy.ValidateAddress(Address, Mac); }
            catch (InvalidDataException) { return "设备没有有效的单播 IPv4 和 MAC 地址，无法填入。"; }
            if (devices.Count(d => d.Address == Address || Policy.NormalizeMac(d.Mac) == Policy.NormalizeMac(Mac)) != 1)
                return "搜索结果中 IP 或 MAC 重复，请先核实设备。";
            return "";
        }
        public override string ToString() => $"{Name}\t{Series}\t{Clean(Address)}\t{Clean(Mac)}";
    }

    internal sealed class NetworkResult
    {
        internal NetworkCard[] Cards = new NetworkCard[0];
        internal Station[] Stations = new Station[0];
        internal string CpuType = "";
    }

    // No persistent online session. The two CPU selections exist only within an authorized download.
    internal sealed class Field
    {
        private readonly Request request;
        private readonly CallbackTrace audit;
        private readonly PlcPassword password;
        private readonly BindingKind kind;
        private bool stopCallback, startCallback, selectedStop, selectedStart;
        private string Selections => $" StopCallback={stopCallback} StartCallback={startCallback}" +
            $" StopSelected={selectedStop} StartSelected={selectedStart} Rejected={audit.Rejected}" + audit.Summary;

        private Field(Request request, CallbackTrace audit, PlcPassword password, BindingKind kind)
        {
            this.request = request;
            this.audit = audit;
            this.password = password;
            this.kind = kind;
        }

        internal static void ListInterfaces(DeviceItem cpu)
        {
            var cards = Interfaces(cpu).ToArray();
            if (cards.Length == 0) Console.WriteLine("PN/IE unavailable");
            foreach (var nic in cards) Console.WriteLine($"PN/IE   {nic.Name}   #{nic.Number}");
        }

        private static IEnumerable<ConfigurationPcInterface> Interfaces(DeviceItem cpu)
        {
            var mode = cpu.GetService<DownloadProvider>()?.Configuration.Modes.Find("PN/IE");
            if (mode != null)
                foreach (var nic in mode.PcInterfaces) yield return nic;
        }

        internal static NetworkResult Adapters(DeviceItem cpu)
        {
            var cards = Interfaces(cpu).Select(n => new NetworkCard(n.Name, n.Number)).ToArray();
            Console.WriteLine("CPU " + cpu.TypeIdentifier);
            foreach (var card in cards) Console.WriteLine("PN/IE   " + card);
            return new NetworkResult { Cards = cards, CpuType = cpu.TypeIdentifier };
        }

        internal static NetworkResult Search(DeviceItem cpu, NetworkCard card, Action check)
        {
            var matches = Interfaces(cpu).Where(n => card.Matches(n.Name, n.Number)).ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException("选定的网卡不存在或不唯一。请刷新网卡并重新选择。");
            check();
            var devices = matches[0].GetAccessibleDevices()
                .Select(d => new Station(d.Name, d.DeviceSeries, d.Address, d.MACAddress)).ToArray();
            check();
            Console.WriteLine("Name\tSeries\tAddress\tMAC");
            foreach (var device in devices) Console.WriteLine(device);
            return new NetworkResult { Stations = devices };
        }

        internal static void VerifyIdentity(Policy p, IEnumerable<KeyValuePair<string, string>> results)
        {
            var mac = Policy.NormalizeMac(p.Mac);
            var matches = results.Where(r => r.Key == p.IP || Policy.NormalizeMac(r.Value) == mac).ToArray();
            if (matches.Length != 1 || matches[0].Key != p.IP || Policy.NormalizeMac(matches[0].Value) != mac)
                throw new InvalidOperationException("找不到唯一匹配 IP 和 MAC 的现场设备，未下载。");
        }

        internal static DownloadOptions Options(Request request)
        {
            switch (request.Command)
            {
                case "download-changes": return DownloadOptions.SoftwareOnlyChanges;
                case "trial-download":
                case "download-software": return DownloadOptions.Software;
                case "download-all": return DownloadOptions.Software | DownloadOptions.Hardware;
                default: throw new InvalidOperationException("未授权的下载类型。");
            }
        }

        internal static IEnumerable<DeviceItem> Walk(DeviceItem item) =>
            new[] { item }.Concat(item.DeviceItems.SelectMany(Walk));

        internal static TargetForSoftwareSelections SoftwareTarget(BindingKind kind)
        {
            switch (kind)
            {
                case BindingKind.Physical: return TargetForSoftwareSelections.CPU;
                case BindingKind.TcpIp:
                case BindingKind.Softbus: return TargetForSoftwareSelections.PlcSimulationAdvanced;
                default: throw new InvalidOperationException("未知的 PLC 绑定方式。");
            }
        }

        // A V21 node may be "X1 : PN(LAN)" while its download path is "1 X1".
        internal static bool MatchesInterface(string node, string target, string expected)
        {
            var label = Regex.Match(node ?? "", @"^(X[1-9][0-9]*)(?=\s|:|$)").Value;
            return label.Length > 0 && (expected.Length == 0 || label == expected) &&
                Regex.IsMatch(target ?? "", @"^(?:[0-9]+\s+)?" + label + @"\z");
        }

        internal static void RequireRoute(Request request, Policy policy, int? trialInstance)
        {
            if (!request.VerifyTarget) throw new UnauthorizedAccessException("仅设备核对和下载命令可访问指定目标。");
            if (trialInstance.HasValue != request.TrialDownload ||
                (request.TrialDownload && (policy.Kind != BindingKind.Softbus || !policy.HasTarget ||
                    request.PlcName != policy.PlcName)))
                throw new UnauthorizedAccessException("副本下载只能使用本次验证的副本和已绑定的本机 Softbus 实例。");
        }

        internal static void Run(DeviceItem cpu, Request request, Policy policy, Action check, ProjectTrace trace,
            Action ready, int? trialInstance = null)
        {
            RequireRoute(request, policy, trialInstance);
            check();
            trace.RequireClean("BeforeTarget");
            var provider = cpu.GetService<DownloadProvider>() ?? throw new InvalidOperationException("无下载服务。");
            var config = provider.Configuration;
            var mode = config.Modes.Find("PN/IE") ?? throw new InvalidOperationException("缺少 PN/IE。");
            var nodes = Walk(cpu).Select(i => i.GetService<NetworkInterface>()).Where(n => n != null)
                .SelectMany(n => n.Nodes).Where(n => n.GetAttribute("Address") as string == policy.IP).ToArray();
            if (nodes.Length != 1) throw new InvalidOperationException("工程中的 CPU 接口地址必须与授权 IP 唯一匹配。");
            if (config.EnableLegacyCommunication) throw new InvalidOperationException("不允许关闭 TLS。");
            check();
            bool local = policy.Kind == BindingKind.Softbus;
            ConfigurationPcInterface nic;
            Action guard = check;
            SimEndpoint endpoint = null;
            if (local)
            {
                endpoint = Softbus.Verify(policy, Softbus.List(), trialInstance);
                var interfaces = mode.PcInterfaces.Where(n => n.Name == NetworkCard.LocalSimulator).ToArray();
                if (interfaces.Length != 1)
                    throw new InvalidOperationException("博图未提供唯一的 PN/IE → PLCSIM 接口，请确认已启动 Softbus 实例。");
                nic = interfaces[0];
                guard = () => {
                    check();
                    Softbus.Verify(policy, Softbus.List(), endpoint.Id);
                };
            }
            else
            {
                var card = new NetworkCard(policy.Adapter, policy.Number);
                if (!card.Supports(policy.Kind)) throw new InvalidOperationException("绑定方式与网卡不匹配。");
                nic = mode.PcInterfaces.SingleOrDefault(n => card.Matches(n.Name, n.Number))
                    ?? throw new InvalidOperationException("指定的 PN/IE 网卡和序号不匹配。");
                VerifyIdentity(policy, nic.GetAccessibleDevices().Select(d =>
                    new KeyValuePair<string, string>(d.Address, d.MACAddress)));
            }

            var targets = nic.TargetInterfaces.ToArray();
            if (local || targets.Length != 1)
                targets = targets.Where(t => MatchesInterface(nodes[0].Name, t.Name, policy.SimInterface)).ToArray();
            if (targets.Length != 1)
                throw new InvalidOperationException("无法唯一匹配工程 IP 对应的 CPU 接口，请核对 X 接口和目标。");
            var target = targets[0];
            Console.WriteLine("PN/IE match " + policy.Target + "    " + target.Name);
            trace.RequireClean("TargetMatched");
            if (!request.Download)
            {
                guard();
                ready();
                trace.RequireClean("ProbeComplete");
                return;
            }

            ConfigurationAddress address = null;
            // The local overload takes the matched target explicitly. Do not additionally
            // apply a project connection configuration or retry with a configured default.
            if (!local)
            {
                address = target.Addresses.SingleOrDefault(a => a.Address == policy.IP)
                    ?? target.Addresses.Create(policy.IP);
                if (address.Address != policy.IP) throw new InvalidOperationException("未能固定下载地址。");
            }
            trace.RequireClean(local ? "ExplicitSoftbusTarget" : "AddressSelected");
            using (var password = new PlcPassword(policy, policy.PasswordBlob))
            {
                var options = Options(request);
                void Output(string message)
                {
                    Console.WriteLine(message);
                    Paths.Log(request.Command, message);
                }
                var audit = new CallbackTrace(guard, Output);
                var callbacks = new Field(request, audit, password, policy.Kind);
                config.OnlineLegitimation += callbacks.Authenticate;
                try
                {
                    DownloadResult result = null;
                    var actual = DownloadAttempt.Submit(trace, () => {
                        ready();
                        guard();
                        Paths.Log(request.Command, "submitting " + policy.Target);
                    }, () => {
                        try
                        {
                            result = local
                                ? provider.Download(target, callbacks.Prepare, callbacks.Finish, options)
                                : provider.Download(target, address, callbacks.Prepare, callbacks.Finish, options);
                            return $"TIA={result.State} errors={result.ErrorCount} warnings={result.WarningCount}";
                        }
                        catch (Exception ex) { throw audit.Error(ex); }
                    }, () => callbacks.Selections, () => local
                        ? Softbus.Verify(policy, Softbus.List(), endpoint.Id).State : null, Output);
                    if (audit.Rejected) throw audit.Error();
                    Report(result.Messages);
                    if (result.State == DownloadResultState.Error || result.ErrorCount > 0)
                        throw new InvalidOperationException("下载未成功或有被拒绝的回调。可能已部分执行，请核实设备，勿自动重试。");
                    if (local && actual == null)
                        throw new InvalidOperationException("下载已提交，无法确认同一虚拟 CPU 的实际状态。请人工核实，勿自动重试。");
                    if (callbacks.selectedStart && local && actual != "Run")
                        Console.Error.WriteLine("已选择启动，但采样时虚拟 CPU 尚未处于 Run。请人工核实，勿自动重试。");
                    if (!local) Console.WriteLine("网卡模式下未核实 CPU 实际运行状态。");
                }
                finally
                {
                    config.OnlineLegitimation -= callbacks.Authenticate;
                    trace.Observe("AfterUnsubscribe");
                }
            }
        }

        private static void Report(IEnumerable<DownloadResultMessage> messages)
        {
            foreach (var message in messages)
            {
                Console.WriteLine(message.State + " " + message.Message);
                Report(message.Messages);
            }
        }

        private void Authenticate(OnlineConfiguration challenge)
        {
            if (challenge is TlsVerificationConfiguration cert)
                audit.Select("Authenticate", challenge, TlsVerificationConfigurationSelection.NonTrusted,
                    value => cert.CurrentSelection = value, refuse: true);
            else if (challenge is OnlineReadAccessPassword || challenge is OnlineAuthenticationConfiguration)
                audit.Credential("Authenticate", challenge, () => password.TryOnline(challenge));
            else audit.Refuse("Authenticate", challenge);
        }

        internal static void PrepareStop(Request request, CallbackTrace audit, object item, Action<StopModulesSelections> set)
        {
            // No permission means no setter, including NoAction. Abort the delegate.
            if (!request.Includes("stop")) audit.Refuse("Prepare", item, "StopNotAuthorized");
            else audit.Select("Prepare", item, StopModulesSelections.StopAll, set);
        }

        private void Prepare(DownloadConfiguration item)
        {
            if (item is StopModules stop)
            {
                stopCallback = true;
                PrepareStop(request, audit, item, value => {
                    stop.CurrentSelection = value;
                    selectedStop = true;
                });
            }
            else if (item is ModuleReadAccessPassword || item is ModuleWriteAccessPassword)
                audit.Credential("Prepare", item, () => password.TryPrepare(item));
            else if (item is TargetForSoftware target)
                audit.Select("Prepare", item, SoftwareTarget(kind), value => target.CurrentSelection = value);
            else if (item is CheckBeforeDownload test) audit.CheckBefore(item, value => test.Checked = value);
            else if (item is DataBlockReinitializationOrKeepActualValues db)
                audit.Select("Prepare", item, DataBlockReinitializationOrKeepActualValuesSelections.KeepActualValues,
                    value => db.CurrentSelection = value);
            else if (item is AllBlocksDownload all && request.Command != "download-changes")
                audit.Select("Prepare", item, AllBlocksDownloadSelections.DownloadAllBlocks,
                    value => all.CurrentSelection = value);
            else if (item is ConsistentBlocksDownload blocks)
                audit.Select("Prepare", item, ConsistentBlocksDownloadSelections.ConsistentDownload,
                    value => blocks.CurrentSelection = value);
            else if (kind != BindingKind.Physical && request.Command != "download-changes" &&
                item is AlarmTextLibrariesDownload alarms)
                audit.Select("Prepare", item, AlarmTextLibrariesDownloadSelections.ConsistentDownload,
                    value => alarms.CurrentSelection = value);
            else if (item is LoadIdentificationData identification)
                audit.Select("Prepare", item, LoadIdentificationDataSelections.LoadNothing,
                    value => identification.CurrentSelection = value);
            else if (item is UserManagementDownload users)
                audit.Select("Prepare", item, UserManagementPreDownloadSelections.KeepOnlineUserManagementData,
                    value => users.CurrentSelection = value);
            else audit.Refuse("Prepare", item);
        }

        private void Finish(DownloadConfiguration item)
        {
            if (item is StartModules start)
            {
                startCallback = true;
                bool allow = request.Includes("start");
                audit.Select("Finish", item, allow ? StartModulesSelections.StartModule : StartModulesSelections.NoAction,
                    value => {
                        start.CurrentSelection = value;
                        selectedStart = allow;
                    });
            }
            else audit.Refuse("Finish", item);
        }
    }
}
