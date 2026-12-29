using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Siemens.Simatic.Simulation.Runtime;
using Manager = Siemens.Simatic.Simulation.Runtime.SimulationRuntimeManager;

namespace OpennessDesk
{
    // A detached row per CPU interface. Runtime IDs are session-local and never saved as grants.
    internal sealed class SimEndpoint
    {
        internal readonly string Name, Cpu, Article, State, Interface, IP;
        internal readonly int Id;

        internal SimEndpoint(string name, string cpu, string article, string state, string simInterface, string ip, int id = 0)
        {
            Name = name;
            Cpu = cpu;
            Article = (article ?? "").TrimEnd('\0').Trim();
            State = state;
            Interface = simInterface;
            IP = ip ?? "";
            Id = id;
        }

        internal bool MatchesArticle(string model)
        {
            const string prefix = "OrderNumber:";
            return Article.Length > 0 && model != null && model.StartsWith(prefix, StringComparison.Ordinal) &&
                model.Substring(prefix.Length).Split('/')[0].Replace(" ", "") == Article.Replace(" ", "");
        }

        internal string BlockReason(PlcInfo plc, SimEndpoint[] all)
        {
            if (State != "Run" && State != "Stop" && State != "Freeze" && State != "Hold")
                return "实例状态不稳定，请稍后刷新。";
            if (!MatchesArticle(plc.CpuType))
                return "仿真实例与工程 CPU 的订货号不匹配，请核对型号。";
            try { Policy.ValidateIp(IP); }
            catch (InvalidDataException) { return "此实例没有可核对的 IPv4 地址，请先在仿真器中配置。"; }
            if (all.Count(x => x.IP == IP) != 1 ||
                all.Any(x => string.Equals(x.Name, Name, StringComparison.OrdinalIgnoreCase) &&
                    (x.Id != Id || x.Name != Name)) ||
                all.Count(x => x.Name == Name && x.Interface == Interface) != 1)
                return "Softbus 实例名、接口或 IP 不唯一，请核对仿真组态后刷新。";
            return "";
        }

        internal void Assign(PlcInfo plc)
        {
            plc.Kind = BindingKind.Softbus;
            plc.InstanceName = Name;
            plc.SimInterface = Interface;
            plc.IP = IP;
            plc.Adapter = plc.Mac = "";
            plc.Number = 1;
        }
    }

    internal static class Softbus
    {
        internal const string ApiName = "Siemens.Simatic.Simulation.Runtime.Api.x64";
        internal static readonly string ApiPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
            @"Siemens\PLCSIMADV\API\8.0", ApiName + ".dll");

        internal static SimEndpoint[] List()
        {
            if (!File.Exists(ApiPath))
                throw new InvalidOperationException("未找到 S7-PLCSIM Advanced V8.0 的本机 x64 API，请检查安装。");
            try { return ReadRuntime(); }
            catch (InvalidOperationException) { throw; }
            catch (Exception ex)
            {
                throw new InvalidOperationException("无法读取本机 PLCSIM Advanced 实例，请确认运行时可用后刷新。" +
                    ex.GetBaseException().Message, ex);
            }
        }

        // Keep this SDK optional. No SDK type crosses the method boundary or is needed by network modes.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static SimEndpoint[] ReadRuntime()
        {
            if (!Paths.Same(typeof(Manager).Assembly.Location, ApiPath) ||
                !Manager.IsInitialized || !Manager.IsRuntimeManagerAvailable)
                throw new InvalidOperationException("本机 PLCSIM Advanced 运行时不可用，请检查安装并启动仿真实例。");
            var registered = Manager.RegisteredInstanceInfo;
            if (registered.Length == 0) return Array.Empty<SimEndpoint>();
            if (Manager.NetworkMode != ENetworkMode.Softbus)
                throw new InvalidOperationException("本机 PLCSIM Advanced 正在使用 TCP/IP，请选择 TCP/IP 仿真 PLC。");
            var rows = new List<SimEndpoint>();
            foreach (var info in registered)
            {
                // CreateInterface attaches a client to an existing instance. Dispose releases only this client.
                using (var instance = Manager.CreateInterface(info.ID))
                {
                    if (instance.ID != info.ID || instance.Name != info.Name)
                        throw new InvalidOperationException("读取期间仿真实例已变化，请刷新。");
                    var state = instance.OperatingState;
                    if (state == EOperatingState.Off) continue;
                    if (instance.CommunicationInterface != ECommunicationInterface.Softbus)
                        throw new InvalidOperationException("无法确认实例使用 Softbus，请检查仿真通信方式并刷新。");
                    var ips = instance.ControllerIP;
                    var cpu = instance.CPUType.ToString();
                    var article = instance.ArticleNumber;
                    // Preserve the original IE index. Verify the corresponding X interface independently in TIA.
                    for (int i = 0; i < Math.Max(1, ips.Length); i++)
                        rows.Add(new SimEndpoint(info.Name, cpu, article, state.ToString(), "X" + (i + 1),
                            ips.ElementAtOrDefault(i), info.ID));
                }
            }
            var current = Manager.RegisteredInstanceInfo;
            if (Manager.NetworkMode != ENetworkMode.Softbus || registered.Length != current.Length ||
                registered.Any(r => !current.Any(c => r.ID == c.ID && r.Name == c.Name)))
                throw new InvalidOperationException("读取期间仿真实例已变化，请刷新。");
            return rows.OrderBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.Interface).ToArray();
        }

        internal static SimEndpoint Verify(Policy policy, SimEndpoint[] all, int? expectedId = null)
        {
            var matches = all.Where(x => x.Name == policy.InstanceName && x.Interface == policy.SimInterface).ToArray();
            if (policy.Kind != BindingKind.Softbus || matches.Length != 1 ||
                matches[0].IP != policy.IP || (expectedId.HasValue && expectedId.Value != matches[0].Id))
                throw new InvalidOperationException("已绑定的 Softbus 实例不可用或目标已变化，请刷新实例并重新核对。");
            var match = matches[0];
            string reason = match.BlockReason(policy.Plcs.Single(x => x.Name == policy.PlcName), all);
            if (reason.Length != 0) throw new InvalidOperationException(reason);
            return match;
        }
    }
}
