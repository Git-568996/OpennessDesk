using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Siemens.Engineering;
using Siemens.Engineering.Download;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Simatic.Simulation.Runtime;
using Manager = Siemens.Simatic.Simulation.Runtime.SimulationRuntimeManager;

namespace OpennessDesk
{
    // One explicitly bound local simulator, one operation. No fallback to
    // network discovery, generic TIA online connections or another instance.
    internal sealed class RuntimeOps
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static readonly string[] Actions = { "sim-status", "sim-run", "sim-stop", "sim-power-on",
            "sim-power-off", "sim-tags", "sim-read", "sim-watch", "sim-write" };
        private static readonly Dictionary<string, string> Primitives =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { "Bool", "Bool" }, { "SInt", "Int8" }, { "Int", "Int16" }, { "DInt", "Int32" },
                { "LInt", "Int64" }, { "USInt", "UInt8" }, { "UInt", "UInt16" }, { "UDInt", "UInt32" },
                { "ULInt", "UInt64" }, { "Byte", "UInt8" }, { "Word", "UInt16" }, { "DWord", "UInt32" },
                { "LWord", "UInt64" }, { "Real", "Float" }, { "LReal", "Double" }
            };
        internal readonly string ActionName, Symbol, PlcType;
        internal readonly int Count, Interval;
        internal readonly object Value;
        internal static bool Handles(string action) => Actions.Contains(action);
        internal string ConfirmationValue => Value == null ? "" : "\r\n拟写入值   " + Format(Value);
        internal string Summary => $"仅本机已绑定的 Softbus 仿真 CPU   {ActionName}" +
            (Symbol == null ? "" : "\r\n符号   " + Symbol) +
            (Value == null ? "" : "\r\n写入类型   " + PlcType + "   仅写入一次，可能改变仿真输出。") +
            (ActionName == "sim-watch" ? $"\r\n采样 {Count} 次，间隔 {Interval} ms" : "") +
            (ActionName == "sim-power-on" ? "\r\n上电可能按实例设置直接进入 RUN。" : "");

        internal static RuntimeOps Parse(string action, string[] rest) => new RuntimeOps(action, rest);

        private RuntimeOps(string action, string[] args)
        {
            ActionName = action;
            int n = action == "sim-watch" || action == "sim-write" ? 3 : action == "sim-read" ? 1 : 0;
            if (!Handles(action) || args == null || (args.Length != n && !(action == "sim-tags" && args.Length == 1)) ||
                args.Any(s => string.IsNullOrWhiteSpace(s) || s.Trim() != s || s.Any(char.IsControl) ||
                    s.StartsWith("--", StringComparison.Ordinal)))
                throw new ArgumentException("仿真命令参数不符，使用 help 核对动作、符号、样本数或写入值。");
            Symbol = args.FirstOrDefault();
            if (Symbol != null && (Symbol.Length >= 300 || Symbol.Any(c => char.GetUnicodeCategory(c) == UnicodeCategory.Format) ||
                Symbol.IndexOfAny(new[] { '*', '?', '\u2028', '\u2029' }) >= 0))
                throw new ArgumentException("须指定单个仿真符号，不接受通配符或超长名称。");
            Count = 1;
            if (action == "sim-watch")
            {
                if (!int.TryParse(args[1], NumberStyles.None, Invariant, out Count) || Count < 1 || Count > 1000 ||
                    !int.TryParse(args[2], NumberStyles.None, Invariant, out Interval) || Interval < 1 || Interval > 60000 ||
                    (Count - 1) * Interval > 60000)
                    throw new ArgumentException("sim-watch <符号> <1..1000 次> <间隔毫秒>，累计等待不超过 60000 ms。");
            }
            if (action == "sim-write")
            {
                PlcType = args[1];
                if (!Primitives.TryGetValue(PlcType, out var primitive))
                    throw new ArgumentException("不支持的符号类型，只接受布尔值、整数、位串和浮点数。");
                Value = ParseScalar(primitive, args[2]);
            }
        }

        private static object ParseScalar(string primitive, string input)
        {
            const NumberStyles integer = NumberStyles.AllowLeadingSign;
            switch (primitive)
            {
                case "Bool": if (bool.TryParse(input, out bool b)) return b; break;
                case "Int8": if (sbyte.TryParse(input, integer, Invariant, out sbyte i8)) return i8; break;
                case "Int16": if (short.TryParse(input, integer, Invariant, out short i16)) return i16; break;
                case "Int32": if (int.TryParse(input, integer, Invariant, out int i32)) return i32; break;
                case "Int64": if (long.TryParse(input, integer, Invariant, out long i64)) return i64; break;
                case "UInt8": if (byte.TryParse(input, NumberStyles.None, Invariant, out byte u8)) return u8; break;
                case "UInt16": if (ushort.TryParse(input, NumberStyles.None, Invariant, out ushort u16)) return u16; break;
                case "UInt32": if (uint.TryParse(input, NumberStyles.None, Invariant, out uint u32)) return u32; break;
                case "UInt64": if (ulong.TryParse(input, NumberStyles.None, Invariant, out ulong u64)) return u64; break;
                case "Float":
                    if (float.TryParse(input, NumberStyles.Float, Invariant, out float f) &&
                        !float.IsNaN(f) && !float.IsInfinity(f)) return f;
                    break;
                case "Double":
                    if (double.TryParse(input, NumberStyles.Float, Invariant, out double d) &&
                        !double.IsNaN(d) && !double.IsInfinity(d)) return d;
                    break;
            }
            throw new ArgumentException("仿真写入值格式错误或超出所选数据类型范围。");
        }

        internal static void RequireBinding(Policy policy)
        {
            if (policy.Kind != BindingKind.Softbus || !policy.HasTarget)
                throw new UnauthorizedAccessException("运行时命令仅支持已完整绑定的本机 Softbus 仿真实例。");
        }

        internal void Execute(DeviceItem cpu, Policy p, Action guard)
        {
            guard();
            RequireBinding(p);
            if (cpu.TypeIdentifier != p.CpuType) throw new InvalidDataException("仿真目标 CPU 型号与工程不符。");
            var nodes = Field.Walk(cpu).Select(i => i.GetService<NetworkInterface>()).Where(n => n != null)
                .SelectMany(n => n.Nodes).Where(n => n.GetAttribute("Address") as string == p.IP).ToArray();
            var mode = cpu.GetService<DownloadProvider>()?.Configuration.Modes.Find("PN/IE");
            var cards = mode?.PcInterfaces.Where(n => n.Name == NetworkCard.LocalSimulator).ToArray();
            if (nodes.Length != 1 || cards == null || cards.Length != 1 ||
                cards[0].TargetInterfaces.Count(t => Field.MatchesInterface(nodes[0].Name, t.Name, p.SimInterface)) != 1)
                throw new InvalidDataException("无法唯一确认工程 IP、CPU 接口和 PN/IE → PLCSIM 路径。");
            if (!File.Exists(Softbus.ApiPath)) throw new InvalidOperationException("缺少本机 PLCSIM Advanced V8.0 x64 API。");
            guard();
            Attach(p, guard);
        }

        // Resolve the optional mixed-mode assembly only for a matching Softbus operation.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Attach(Policy policy, Action guard)
        {
            if (!Paths.Same(typeof(Manager).Assembly.Location, Softbus.ApiPath) ||
                !Manager.IsInitialized || !Manager.IsRuntimeManagerAvailable || Manager.NetworkMode != ENetworkMode.Softbus)
                throw new InvalidOperationException("本机 Softbus 运行时不可用。");
            int RegisteredId()
            {
                var found = Manager.RegisteredInstanceInfo.Where(r =>
                    string.Equals(r.Name, policy.InstanceName, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (found.Length != 1 || found[0].Name != policy.InstanceName)
                    throw new InvalidOperationException("已绑定的仿真实例未注册或不唯一。");
                return found[0].ID;
            }
            int id = RegisteredId();
            guard();
            using (var instance = Manager.CreateInterface(id))
            {
                void Pin()
                {
                    guard();
                    if (Manager.NetworkMode != ENetworkMode.Softbus || id != RegisteredId() || id != instance.ID ||
                        instance.Name != policy.InstanceName || instance.CommunicationInterface != ECommunicationInterface.Softbus)
                        throw new InvalidOperationException("仿真实例、ID 或通信方式已变化。");
                }
                string Verify()
                {
                    Pin();
                    var state = instance.OperatingState;
                    var addresses = instance.ControllerIP;
                    var seen = addresses.Select((ip, i) => new SimEndpoint(instance.Name, instance.CPUType.ToString(),
                        instance.ArticleNumber, state.ToString(), "X" + (i + 1), ip, id)).ToArray();
                    VerifyEndpoint(policy, id, state.ToString(), seen, Softbus.List());
                    Pin();
                    if (instance.OperatingState != state) throw new InvalidOperationException("核对期间仿真 CPU 状态已变化。");
                    return state.ToString();
                }
                string stateBefore = Verify();
                string endpoint = $"Instance={Uri.EscapeDataString(instance.Name)} ID={id} Interface={policy.SimInterface} IP={policy.IP}";
                void Audit(string line)
                {
                    Paths.Log(ActionName, endpoint + " " + line);
                    Console.WriteLine(endpoint + " " + line);
                }
                Audit("Before=" + stateBefore);
                if (ActionName == "sim-status")
                {
                    if (stateBefore != "Off")
                    {
                        instance.GetCycleTimeMonitoringMode(out var monitoring, out long max);
                        Console.WriteLine($"CPU={instance.CPUType} Article={Uri.EscapeDataString(instance.ArticleNumber.TrimEnd('\0'))} " +
                            $"Mode={instance.OperatingMode} Scale={instance.ScaleFactor.ToString("R", Invariant)} " +
                            $"Time={instance.SystemTime:O} CycleMonitoring={monitoring} MaxCycleNs={max}");
                    }
                    Audit("Observed=" + Verify());
                    return;
                }
                if (ActionName == "sim-read" || ActionName == "sim-tags" || ActionName == "sim-watch" || ActionName == "sim-write")
                {
                    if (stateBefore == "Off") throw new InvalidOperationException("仿真实例未上电，无法读取符号。");
                    Signals(instance, Verify, Audit);
                    return;
                }
                ChangeState(stateBefore, Verify, () => {
                    switch (ActionName)
                    {
                        case "sim-run": instance.Run(60000); break;
                        case "sim-stop": instance.Stop(60000); break;
                        case "sim-power-on":
                            var status = instance.PowerOn(60000);
                            if (status != ERuntimeErrorCode.OK)
                                throw new InvalidOperationException("上电返回 " + status + "，请核对实际状态。");
                            break;
                        case "sim-power-off": instance.PowerOff(60000); break;
                        default: throw new InvalidOperationException("未知运行操作。");
                    }
                }, () => {
                    Pin();
                    if (ActionName != "sim-power-off") return Verify();
                    // The instance may no longer expose the IP after shutdown.
                    // Only the exact pinned, still registered handle can attest Off.
                    return instance.OperatingState.ToString();
                }, Audit);
            }
        }

        // Off is accepted only when this same, already registered handle still
        // supplies its complete identity. Do not infer missing data from policy.
        internal static void VerifyEndpoint(Policy policy, int id, string state, SimEndpoint[] current, SimEndpoint[] active)
        {
            RequireBinding(policy);
            if (current.Length == 0 || current.Any(r => r.Id != id || r.Name != policy.InstanceName || r.State != state))
                throw new InvalidOperationException("无法确认仿真实例身份。");
            if (state != "Off")
            {
                var live = Softbus.Verify(policy, active, id);
                var pinned = Softbus.Verify(policy, current, id);
                if (live.State != state || live.Article != pinned.Article || live.Cpu != pinned.Cpu)
                    throw new InvalidOperationException("仿真实例信息发生变化。");
                return;
            }
            var match = current.Where(r => r.Interface == policy.SimInterface).ToArray();
            if (match.Length != 1 || match[0].IP != policy.IP || current.Count(r => r.IP == policy.IP) != 1 ||
                active.Any(r => r.Id == id || r.IP == policy.IP || string.Equals(r.Name, policy.InstanceName,
                    StringComparison.OrdinalIgnoreCase)) || !match[0].MatchesArticle(policy.CpuType))
                throw new InvalidOperationException("断电实例无法证明绑定的 CPU 型号、接口和唯一 IP。");
        }

        internal void ChangeState(string before, Func<string> verify, Action change, Func<string> readBack, Action<string> audit)
        {
            bool stable = before == "Stop" || before == "Run" || before == "Freeze" || before == "Hold";
            if (!(ActionName == "sim-power-on" && before == "Off" || ActionName == "sim-power-off" && stable ||
                ActionName == "sim-run" && before == "Stop" || ActionName == "sim-stop" && before == "Run"))
                throw new InvalidOperationException("当前 CPU 状态不支持所请求的切换 " + before);
            audit("Stage=Pending Action=" + ActionName);
            if (verify() != before) throw new InvalidOperationException("提交前 CPU 状态变化。");
            try
            {
                change();
                string after = readBack();
                audit("Stage=Returned Observed=" + after);
                if (ActionName == "sim-power-on" ? after != "Stop" && after != "Run" :
                    after != (ActionName == "sim-power-off" ? "Off" : ActionName == "sim-run" ? "Run" : "Stop"))
                    throw new InvalidOperationException("仿真 CPU 实际状态不符 " + after);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("已尝试切换仿真 CPU，未确认预期结果，勿自动重试。" + ex.Message, ex);
            }
        }

        internal static string Format(object value) => value is float f ? f.ToString("R", Invariant) :
            value is double d ? d.ToString("R", Invariant) : Convert.ToString(value, Invariant);

        internal static string Scalar(string type, string primitive)
        {
            if (!Primitives.TryGetValue(type, out var known) || known != primitive)
                throw new InvalidDataException("不支持此仿真符号的类型或基础类型 " + type + "/" + primitive);
            return known;
        }

        // Keep only the metadata used by the symbolic operation. An equal
        // name after a download does not guarantee an equal storage location.
        internal sealed class Signal
        {
            internal readonly string Name, Type, Primitive;
            internal readonly bool Array;
            internal readonly (string Area, uint Index, uint Parent, ushort Size, uint Offset, byte Bit) Address;

            internal Signal(string name, string type, string primitive, bool array,
                (string Area, uint Index, uint Parent, ushort Size, uint Offset, byte Bit) address)
            {
                Name = name;
                Type = type;
                Primitive = primitive;
                Array = array;
                Address = address;
            }
        }

        internal Signal SelectSignal(IEnumerable<Signal> signals, Signal expected = null)
        {
            var matches = signals.Where(t => string.Equals(t.Name, Symbol, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length != 1 || matches[0].Name != Symbol || matches[0].Array)
                throw new InvalidDataException("须指定唯一且大小写完全匹配的标量符号，请用 sim-tags 核对。");
            var actual = matches[0];
            Scalar(actual.Type, actual.Primitive);
            if (expected != null && (actual.Name != expected.Name || actual.Type != expected.Type ||
                actual.Primitive != expected.Primitive || actual.Address != expected.Address))
                throw new InvalidDataException("仿真符号身份变化。");
            return actual;
        }

        internal void WriteOnce(string type, string primitive, Action recheck, Action write, Func<object> readBack,
            Action<string> audit)
        {
            if (ActionName != "sim-write" || Value == null || !string.Equals(PlcType, type, StringComparison.OrdinalIgnoreCase) ||
                Scalar(type, primitive) != Primitives[PlcType])
                throw new InvalidDataException("指定类型与仿真符号声明不符。");
            audit("Stage=WritePending Tag=" + Uri.EscapeDataString(Symbol) + " Type=" + type);
            recheck();
            try
            {
                write();
                if (!Value.Equals(readBack())) throw new InvalidOperationException("立即回读值不符，可能已被程序更新。");
                audit("Stage=WriteVerified");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("写入可能已生效，未确认结果，勿自动重试。" + ex.Message, ex);
            }
        }

        private void Signals(IInstance instance, Func<string> verify, Action<string> audit)
        {
            STagInfo[] List()
            {
                verify();
                instance.UpdateTagList(ETagListDetails.IOMDB, false);
                return instance.TagInfos;
            }
            var tags = List();
            if (ActionName == "sim-tags")
            {
                int count = 0;
                foreach (var t in tags)
                {
                    if (Symbol != null && !t.Name.StartsWith(Symbol, StringComparison.Ordinal)) continue;
                    Console.WriteLine($"Tag={Uri.EscapeDataString(t.Name)} Area={t.Area} Type={t.DataType} " +
                        $"Primitive={t.PrimitiveDataType} Index={t.Index} Size={t.Size} Offset={t.Offset} Bit={t.Bit}");
                    ++count;
                }
                verify();
                audit("Tags=" + count);
                return;
            }
            IEnumerable<Signal> Candidates(STagInfo[] list) => list
                .Where(t => string.Equals(t.Name, Symbol, StringComparison.OrdinalIgnoreCase))
                .Select(t => new Signal(t.Name, t.DataType.ToString(), t.PrimitiveDataType.ToString(),
                    t.Dimension?.Any(d => d.Count != 0 || d.StartIndex != 0) == true,
                    (t.Area.ToString(), t.Index, t.ParentIndex, t.Size, t.Offset, t.Bit)));
            var initial = SelectSignal(Candidates(tags));
            string type = initial.Type, primitive = initial.Primitive;
            void Recheck()
            {
                SelectSignal(Candidates(List()), initial);
                verify();
            }
            object Read()
            {
                var value = instance.Read(Symbol);
                if (value.Type.ToString() != primitive) throw new InvalidDataException("回读值基础类型与符号表不符。");
                switch (primitive)
                {
                    case "Bool": return value.Bool;
                    case "Int8": return value.Int8;
                    case "Int16": return value.Int16;
                    case "Int32": return value.Int32;
                    case "Int64": return value.Int64;
                    case "UInt8": return value.UInt8;
                    case "UInt16": return value.UInt16;
                    case "UInt32": return value.UInt32;
                    case "UInt64": return value.UInt64;
                    case "Float": return value.Float;
                    case "Double": return value.Double;
                    default: throw new InvalidDataException("未知的标量类型。");
                }
            }
            void Write()
            {
                switch (primitive)
                {
                    case "Bool": instance.WriteBool(Symbol, (bool)Value); break;
                    case "Int8": instance.WriteInt8(Symbol, (sbyte)Value); break;
                    case "Int16": instance.WriteInt16(Symbol, (short)Value); break;
                    case "Int32": instance.WriteInt32(Symbol, (int)Value); break;
                    case "Int64": instance.WriteInt64(Symbol, (long)Value); break;
                    case "UInt8": instance.WriteUInt8(Symbol, (byte)Value); break;
                    case "UInt16": instance.WriteUInt16(Symbol, (ushort)Value); break;
                    case "UInt32": instance.WriteUInt32(Symbol, (uint)Value); break;
                    case "UInt64": instance.WriteUInt64(Symbol, (ulong)Value); break;
                    case "Float": instance.WriteFloat(Symbol, (float)Value); break;
                    case "Double": instance.WriteDouble(Symbol, (double)Value); break;
                    default: throw new InvalidDataException("未知的标量类型。");
                }
            }
            if (ActionName == "sim-write")
            {
                WriteOnce(type, primitive, Recheck, Write, () => { Recheck(); return Read(); }, audit);
                return;
            }
            for (int i = 0; i < Count; ++i)
            {
                if (i == 0) verify();
                else { Thread.Sleep(Interval); Recheck(); }
                var value = Read();
                Console.WriteLine($"Sample={i + 1} UTC={DateTime.UtcNow:O} Tag={Uri.EscapeDataString(Symbol)} " +
                    $"Type={type} Value={Format(value)}");
            }
            Recheck();
            audit("Samples=" + Count);
        }
    }
}
