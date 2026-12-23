using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        internal readonly string Name;
        internal readonly int Number;
        internal NetworkCard(string name, int number) { Name = name; Number = number; }
        internal bool Matches(string name, int number) => Name == name && Number == number;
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
        private readonly Action check;
        private readonly PlcPassword password;
        private bool selectedStop, selectedStart, rejected;

        private Field(Request request, Action check, PlcPassword password)
        {
            this.request = request;
            this.check = check;
            this.password = password;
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

        internal static NetworkResult Search(DeviceItem cpu, Policy policy, Action check)
        {
            var matches = Interfaces(cpu).Where(n => n.Name == policy.Adapter && n.Number == policy.Number).ToArray();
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
                case "download-software": return DownloadOptions.Software;
                case "download-all": return DownloadOptions.Software | DownloadOptions.Hardware;
                default: throw new InvalidOperationException("未授权的下载类型。");
            }
        }

        private static IEnumerable<DeviceItem> Walk(DeviceItem item) =>
            new[] { item }.Concat(item.DeviceItems.SelectMany(Walk));

        internal static void Run(DeviceItem cpu, Request request, Policy policy, Action check)
        {
            if (!request.Includes("probe")) throw new UnauthorizedAccessException("缺少核对设备权限。");
            var provider = cpu.GetService<DownloadProvider>() ?? throw new InvalidOperationException("无下载服务。");
            var config = provider.Configuration;
            var mode = config.Modes.Find("PN/IE") ?? throw new InvalidOperationException("缺少 PN/IE。");
            var nic = mode.PcInterfaces.SingleOrDefault(n => n.Name == policy.Adapter && n.Number == policy.Number)
                ?? throw new InvalidOperationException("指定的 PN/IE 网卡和序号不匹配。");
            var nodes = Walk(cpu).Select(i => i.GetService<NetworkInterface>()).Where(n => n != null)
                .SelectMany(n => n.Nodes).Where(n => n.GetAttribute("Address") as string == policy.IP).ToArray();
            if (nodes.Length != 1) throw new InvalidOperationException("工程中的 CPU 接口地址必须与授权 IP 唯一匹配。");
            if (config.EnableLegacyCommunication) throw new InvalidOperationException("不允许关闭 TLS。");
            check();
            VerifyIdentity(policy, nic.GetAccessibleDevices().Select(d =>
                new KeyValuePair<string, string>(d.Address, d.MACAddress)));
            Console.WriteLine("PN/IE match " + policy.Target);
            if (!request.Download) return;

            // Use the configured single PN interface and the explicit, already verified address.
            var target = nic.TargetInterfaces.Single();
            var address = target.Addresses.SingleOrDefault(a => a.Address == policy.IP)
                ?? target.Addresses.Create(policy.IP);
            if (address.Address != policy.IP) throw new InvalidOperationException("未能固定下载地址。");
            using (var password = new PlcPassword(policy, policy.PasswordBlob))
            {
                var callbacks = new Field(request, check, password);
                var options = Options(request);
                config.OnlineLegitimation += callbacks.Authenticate;
                try
                {
                    check();
                    Paths.Log(request.Command, "submitting " + policy.Target);
                    var result = provider.Download(target, address, callbacks.Prepare, callbacks.Finish, options);
                    string outcome = $"TIA={result.State} errors={result.ErrorCount} warnings={result.WarningCount}" +
                        $" StopSelected={callbacks.selectedStop} StartSelected={callbacks.selectedStart}";
                    Paths.Log(request.Command, outcome);
                    Console.WriteLine(outcome);
                    Report(result.Messages);
                    if (callbacks.rejected || result.State == DownloadResultState.Error || result.ErrorCount > 0)
                        throw new InvalidOperationException("下载未成功或有被拒绝的回调。");
                    Console.WriteLine("仅记录 TIA 下载结果及回调选择，CPU 实际运行状态未核实。");
                }
                catch
                {
                    Console.Error.WriteLine("下载有可能已经部分执行。请核实模块和 CPU 状态，禁止盲目重试。");
                    throw;
                }
                finally { config.OnlineLegitimation -= callbacks.Authenticate; }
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

        private void Reject(object challenge)
        {
            rejected = true;
            string type = challenge.GetType().Name;
            Paths.Log(request.Command, "refused " + type);
            throw new UnauthorizedAccessException("此下载要求额外处理，未自动接受。" + type);
        }

        private void Authenticate(OnlineConfiguration challenge)
        {
            check();
            if (rejected) throw new UnauthorizedAccessException();
            if (password.TryOnline(challenge)) return;
            if (challenge is TlsVerificationConfiguration cert)
                cert.CurrentSelection = TlsVerificationConfigurationSelection.NonTrusted;
            Reject(challenge);
        }

        private void Prepare(DownloadConfiguration item)
        {
            check();
            if (rejected) throw new UnauthorizedAccessException();
            if (password.TryPrepare(item)) return;
            if (item is StopModules stop)
            {
                if (!request.Includes("stop")) { stop.CurrentSelection = StopModulesSelections.NoAction; Reject(item); }
                Paths.Log(request.Command, "select StopAll");
                stop.CurrentSelection = StopModulesSelections.StopAll;
                selectedStop = true;
            }
            else if (item is TargetForSoftware target) target.CurrentSelection = TargetForSoftwareSelections.CPU;
            else if (item is CheckBeforeDownload test) test.Checked = true;
            else if (item is DataBlockReinitializationOrKeepActualValues db)
                db.CurrentSelection = DataBlockReinitializationOrKeepActualValuesSelections.KeepActualValues;
            else if (item is AllBlocksDownload all && request.Command != "download-changes")
                all.CurrentSelection = AllBlocksDownloadSelections.DownloadAllBlocks;
            else if (item is ConsistentBlocksDownload blocks)
                blocks.CurrentSelection = ConsistentBlocksDownloadSelections.ConsistentDownload;
            else if (item is LoadIdentificationData identification)
                identification.CurrentSelection = LoadIdentificationDataSelections.LoadNothing;
            else if (item is UserManagementDownload users)
                users.CurrentSelection = UserManagementPreDownloadSelections.KeepOnlineUserManagementData;
            else Reject(item);
        }

        private void Finish(DownloadConfiguration item)
        {
            check();
            if (rejected) throw new UnauthorizedAccessException();
            if (item is StartModules start)
            {
                selectedStart = request.Includes("start");
                Paths.Log(request.Command, selectedStart ? "select StartModule" : "no startup");
                start.CurrentSelection = selectedStart ? StartModulesSelections.StartModule : StartModulesSelections.NoAction;
            }
            else Reject(item);
        }
    }
}
