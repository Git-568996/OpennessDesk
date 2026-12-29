using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;

namespace OpennessDesk
{
    // Scope comes from the caller's selected PLC. No service, method or CLR
    // type is supplied by the caller. Attribute names come from the object.
    internal sealed class HardwareOps
    {
        private static readonly string[] Reads = { "hw-tree", "hw-show", "hw-slots", "hw-subnets", "hw-catalog", "hw-gsd-read" };
        private static readonly string[] Changes = { "hw-set", "hw-plug", "hw-move", "hw-copy", "hw-remove", "hw-change",
            "hw-connect", "hw-new-subnet", "hw-disconnect", "hw-link", "hw-unlink", "hw-gsd-write" };
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private readonly string action;
        private readonly string[] args;
        internal bool Writes => Changes.Contains(action);
        internal static bool Handles(string action) => Reads.Contains(action) || Changes.Contains(action);
        internal string Summary => action + " " + string.Join(" ", args.Select((s, i) =>
            action == "hw-set" && i > 0 && i % 2 == 0 && Sensitive(args[i - 1]) ? "[隐藏]" : Field(s)));

        private HardwareOps(string action, string[] args)
        {
            this.action = action;
            this.args = args;
        }

        internal static HardwareOps Parse(string action, string[] rest)
        {
            if (!Handles(action) || rest == null || rest.Any(s => s == null || s.Any(char.IsControl) ||
                s.IndexOfAny(new[] { '\u2028', '\u2029' }) >= 0))
                throw new ArgumentException("硬件命令、参数或控制字符无效。");
            string[] args = (string[])rest.Clone();
            void Expect(bool ok)
            {
                if (!ok) throw new ArgumentException(action + " 硬件命令参数不符，请核对 help。");
            }
            for (int i = 0; i < args.Length; ++i)
            {
                if (action == "hw-set" && i > 0 && i % 2 == 0) continue;
                Expect(!string.IsNullOrWhiteSpace(args[i]) && !args[i].StartsWith("--", StringComparison.Ordinal));
            }
            switch (action)
            {
                case "hw-tree": case "hw-subnets": Expect(args.Length == 0); break;
                case "hw-catalog": Expect(args.Length == 1 || args.Length == 2); break;
                case "hw-show": case "hw-slots": case "hw-remove": case "hw-disconnect": Expect(args.Length == 1); break;
                case "hw-link": case "hw-unlink":
                    Expect(args.Length == 2 && args[0] != args[1]);
                    break;
                case "hw-connect": case "hw-new-subnet": case "hw-change": Expect(args.Length == 2); break;
                case "hw-set":
                    Expect(args.Length >= 3 && args.Length % 2 == 1);
                    Expect(args.Where((s, i) => i % 2 == 1).Distinct(StringComparer.Ordinal).Count() == args.Length / 2);
                    break;
                case "hw-plug": case "hw-copy": case "hw-move":
                    Expect(args.Length == (action == "hw-plug" ? 4 : 3));
                    Index(args.Last());
                    break;
                case "hw-gsd-read": case "hw-gsd-write":
                    Expect(args.Length == 4);
                    int offset = Index(args[2]);
                    Index(args[1]);
                    int size = action == "hw-gsd-read" ? Index(args[3]) : Bytes(args[3]).Length;
                    Expect(size > 0 && offset <= int.MaxValue - size);
                    break;
            }
            if (args.Length != 0 && action != "hw-catalog")
            {
                ValidatePath(args[0]);
                if (action == "hw-copy" || action == "hw-move" || action == "hw-link" || action == "hw-unlink")
                    ValidatePath(args[1]);
            }
            return new HardwareOps(action, args);
        }

        private static int Index(string value)
        {
            if (int.TryParse(value, NumberStyles.None, Invariant, out int n)) return n;
            throw new ArgumentException("位置、记录号、字节偏移和长度须为非负十进制整数。");
        }

        private static void ValidatePath(string path)
        {
            if (path != "device" && (!path.StartsWith("device/", StringComparison.Ordinal) ||
                path.Split('/').Any(p => p.Length == 0 || p == "." || p == ".." || p.Contains("\\") || p.Contains("*"))))
                throw new ArgumentException("请从 hw-tree 复制完整的 Path。");
        }

        private static byte[] Bytes(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length % 2 != 0)
                throw new ArgumentException("字节串需要偶数位十六进制数字。");
            var data = new byte[value.Length / 2];
            for (int i = 0; i < data.Length; ++i)
                if (!byte.TryParse(value.Substring(i * 2, 2), NumberStyles.AllowHexSpecifier, Invariant, out data[i]))
                    throw new ArgumentException("字节串含非十六进制数字。");
            return data;
        }

        internal static object ParseValue(Type type, string value)
        {
            if (type == null || value == null) throw new ArgumentException("缺少公开属性的类型或新值。");
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type == typeof(string)) return value;
            if (type == typeof(byte[])) return Bytes(value);
            if (type == typeof(char) && value.Length == 1) return value[0];
            if (type.IsEnum)
            {
                string[] names = value.Split(',').Select(n => n.Trim()).ToArray();
                if ((names.Length == 1 || type.IsDefined(typeof(FlagsAttribute), false)) &&
                    names.All(n => Enum.IsDefined(type, n))) return Enum.Parse(type, value, false);
            }
            else if (type == typeof(bool))
            {
                if (value == "1" || value == "0") return value == "1";
                if (bool.TryParse(value, out bool flag)) return flag;
            }
            else if (type == typeof(TimeSpan) && TimeSpan.TryParseExact(value, "c", Invariant, out var interval)) return interval;
            else if (type == typeof(DateTime) && DateTime.TryParseExact(value, "O", Invariant,
                DateTimeStyles.RoundtripKind, out var date)) return date;
            else if (type == typeof(Guid) && Guid.TryParse(value, out var guid)) return guid;
            else if (type == typeof(float) && float.TryParse(value, NumberStyles.Float, Invariant, out var f) &&
                !float.IsNaN(f) && !float.IsInfinity(f)) return f;
            else if (type == typeof(double) && double.TryParse(value, NumberStyles.Float, Invariant, out var d) &&
                !double.IsNaN(d) && !double.IsInfinity(d)) return d;
            else if (type == typeof(decimal) && decimal.TryParse(value, NumberStyles.Float, Invariant, out var m)) return m;
            else if (type == typeof(sbyte) || type == typeof(byte) || type == typeof(short) || type == typeof(ushort) ||
                type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong))
            {
                try { return Convert.ChangeType(value, type, Invariant); }
                catch (FormatException) { }
                catch (OverflowException) { }
            }
            throw new ArgumentException("未支持此属性类型，或值与公开类型不符 " + type.FullName);
        }

        internal static string ValueText(object value)
        {
            if (value == null) return "<null>";
            if (value is byte[] bytes) return BitConverter.ToString(bytes).Replace("-", "");
            if (value is float f) return f.ToString("R", Invariant);
            if (value is double d) return d.ToString("R", Invariant);
            if (value is TimeSpan duration) return duration.ToString("c", Invariant);
            if (value is DateTime date) return date.ToString("O", Invariant);
            var type = value.GetType();
            return type.IsPrimitive || type.IsEnum || value is decimal || value is string || value is Guid
                ? Convert.ToString(value, Invariant) : "<" + type.FullName + ">";
        }

        internal static bool Sensitive(string name) =>
            new[] { "Password", "Passphrase", "Credential", "Secret", "Token", "PrivateKey", "CommunityString" }
                .Any(part => name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0);

        private static string Field(string value) => Uri.EscapeDataString(value ?? "");
        private static string Show(string key, object value) => Sensitive(key) ? "[hidden]" : Field(ValueText(value));

        // All keys have to be readable and writable on the selected object.
        // Verify the complete batch after the last write, including unchanged keys.
        internal void Apply(Func<string, (string Access, Type Type, object Value)> read,
            Action<List<KeyValuePair<string, object>>> write, Action guard, Action<string> report)
        {
            if (action != "hw-set") throw new InvalidOperationException("该请求不是属性写入。");
            var changes = new List<KeyValuePair<string, object>>();
            for (int i = 1; i < args.Length; i += 2)
            {
                string key = args[i];
                var before = read(key);
                if (before.Access != "ReadWrite")
                    throw new InvalidDataException($"属性未公开双向读写能力 {key} Access={before.Access}");
                object value = ParseValue(before.Type, args[i + 1]);
                changes.Add(new KeyValuePair<string, object>(key, value));
                report($"Attribute={Field(key)} Before={Show(key, before.Value)} Requested={Show(key, value)}");
            }
            guard();
            write(changes);
            guard();
            foreach (var entry in changes)
            {
                var after = read(entry.Key);
                bool matches = (after.Access == "ReadWrite" || after.Access == "Read") &&
                    (entry.Value is byte[] bytes ? after.Value is byte[] actual && bytes.SequenceEqual(actual) :
                        entry.Value.Equals(after.Value));
                report($"Attribute={Field(entry.Key)} ReadBack={Show(entry.Key, after.Value)} Match={matches}");
                if (!matches) throw new InvalidDataException("硬件属性写后回读与指定值不符 " + entry.Key);
            }
        }

        private static IEnumerable<DeviceItem> Items(HardwareObject owner)
        {
            foreach (var child in owner.DeviceItems)
            {
                yield return child;
                foreach (var item in Items(child)) yield return item;
            }
        }

        internal static T Unique<T>(IEnumerable<T> matches, string label) where T : class
        {
            var found = matches.Take(2).ToArray();
            if (found.Length != 1 || found[0] == null)
                throw new InvalidDataException("未找到唯一的硬件对象或公开属性 " + label);
            return found[0];
        }

        internal static string ModulePath(string parent, string name, int position) =>
            parent + "/item:" + position.ToString(Invariant) + ":" + Field(name);

        internal static void VerifyModule(bool plugged, bool inDevice, bool sameContainer, string type, string expected,
            string name, string requestedName)
        {
            if (!plugged || !inDevice || !sameContainer || type != expected ||
                (requestedName != null && name != requestedName))
                throw new InvalidDataException("插入后模块、设备、位置或型号回读不符。");
        }

        internal static void VerifyRecord(byte[] actual, int length, byte[] expected)
        {
            if (actual == null || actual.Length != length || (expected != null && !actual.SequenceEqual(expected)))
                throw new InvalidDataException("GSD 参数记录长度或数据回读不符。");
        }

        // Enumerate only the selected CPU's device composition. Associations
        // to other devices are reported but never traversed as writable paths.
        private sealed class DeviceScope
        {
            private readonly Device root;
            private readonly DeviceItem cpu;
            private readonly Action guard;
            internal DeviceScope(Device root, DeviceItem cpu, Action guard)
            {
                this.root = root;
                this.cpu = cpu;
                this.guard = guard;
            }

            internal void Tree() => Walk(null, (path, obj) =>
            {
                string detail = "";
                if (obj is HardwareObject hw)
                {
                    detail = $" Name={Field(hw.Name)} TypeIdentifier={Field(hw.TypeIdentifier)}";
                    if (hw is DeviceItem item)
                        detail += $" Position={item.PositionNumber} Classification={item.Classification} " +
                            $"SelectedCpu={cpu.Equals(item)} BuiltIn={item.IsBuiltIn} Plugged={item.IsPlugged}";
                }
                else if (obj is Address address)
                    detail = $" IoType={address.IoType} StartAddress={address.StartAddress} Length={address.Length}";
                else if (obj is Channel channel)
                    detail = $" IoType={channel.IoType} ChannelType={channel.Type} Number={channel.Number}";
                else if (obj is HwIdentifier id) detail = " Identifier=" + id.Identifier;
                else if (obj is Node node)
                    detail = $" Name={Field(node.Name)} NodeId={Field(node.NodeId)} NodeType={node.NodeType} " +
                        $"Subnet={Field(node.ConnectedSubnet?.Name)}";
                else if (obj is NetworkPort port) detail = $" Name={Field(port.OwnedBy.Name)} Connections={port.ConnectedPorts.Count}";
                else if (obj is NetworkInterface net) detail = " NetType=" + net.InterfaceType;
                Console.WriteLine($"Path={path} Kind={obj.GetType().Name}{detail}");
            });

            internal T Resolve<T>(string path) where T : class
            {
                var found = new List<IEngineeringObject>();
                Walk(path, (key, value) => { if (path == key) found.Add(value); });
                return Unique(found, path) as T ?? throw new InvalidDataException("硬件对象种类不匹配 " + path);
            }

            internal bool Exists(string path)
            {
                bool exists = false;
                Walk(path, (key, obj) => exists = true);
                return exists;
            }

            private void Walk(string filter, Action<string, IEngineeringObject> visit)
            {
                bool Under(string prefix) => filter == null || filter.StartsWith(prefix, StringComparison.Ordinal);
                int missing = 0;
                void Read(string path, Action action)
                {
                    try { action(); }
                    catch (Exception ex) when (filter == null && ex is EngineeringException)
                    {
                        missing++;
                        Console.WriteLine($"Path={path} Unavailable={ex.GetType().Name}");
                    }
                }
                void Add(string path, IEngineeringObject item)
                {
                    if (filter == null || filter == path) Read(path, () => visit(path, item));
                }
                void Branch(HardwareObject obj, string path)
                {
                    Add(path, obj);
                    if (Under(path + "/id:")) Read(path + "/id", () => {
                        foreach (var id in obj.HwIdentifiers) Add(path + "/id:" + id.Identifier.ToString(Invariant), id);
                    });
                    if (obj is DeviceItem module)
                    {
                        if (Under(path + "/address:")) Read(path + "/address", () => {
                            foreach (var a in module.Addresses)
                                Add(path + "/address:" + a.IoType + ":" + a.StartAddress.ToString(Invariant), a);
                        });
                        if (Under(path + "/channel:")) Read(path + "/channel", () => {
                            foreach (var c in module.Channels)
                                Add(path + "/channel:" + c.IoType + ":" + c.Type + ":" + c.Number.ToString(Invariant), c);
                        });
                        string network = path + "/interface";
                        if (Under(network)) Read(network, () => {
                            var net = module.GetService<NetworkInterface>();
                            if (net == null) return;
                            Add(network, net);
                            if (Under(network + "/node:")) Read(network + "/node", () => {
                                foreach (var n in net.Nodes) Add(network + "/node:" + Field(n.Name), n);
                            });
                            if (Under(network + "/port:")) Read(network + "/port", () => {
                                foreach (var p in net.Ports) Add(network + "/port:" + Field(p.OwnedBy.Name), p);
                            });
                            if (Under(network + "/controller:")) Read(network + "/controller", () => {
                                int i = 0;
                                foreach (var c in net.IoControllers) Add(network + "/controller:" + (i++).ToString(Invariant), c);
                            });
                            if (Under(network + "/connector:")) Read(network + "/connector", () => {
                                int i = 0;
                                foreach (var c in net.IoConnectors) Add(network + "/connector:" + (i++).ToString(Invariant), c);
                            });
                        });
                    }
                    if (!Under(path + "/item:")) return;
                    foreach (var child in obj.DeviceItems)
                    {
                        string next = ModulePath(path, child.Name, child.PositionNumber);
                        if (filter == null || filter == next || Under(next + "/")) Branch(child, next);
                    }
                }
                guard();
                Branch(root, "device");
                guard();
                if (filter == null) Console.WriteLine($"TreeComplete={missing == 0} Unavailable={missing}");
            }
        }

        private static void Describe(IEngineeringObject obj)
        {
            foreach (var info in obj.GetAttributeInfos().OrderBy(i => i.Name, StringComparer.Ordinal))
            {
                string key = info.Name;
                var types = info.SupportedTypes?.ToList() ?? new List<Type>();
                string result = "Unreadable=True";
                if (Sensitive(key)) result = "Value=[hidden]";
                else if (info.AccessMode == EngineeringAttributeAccessMode.Read ||
                    info.AccessMode == EngineeringAttributeAccessMode.ReadWrite)
                {
                    try
                    {
                        object value = obj.GetAttribute(key);
                        if (value != null && !types.Contains(value.GetType())) types.Add(value.GetType());
                        result = $"ValueType={value?.GetType().FullName ?? "-"} Value={Show(key, value)}";
                    }
                    catch (EngineeringException ex) { result = "Unavailable=" + ex.GetType().Name; }
                }
                string enums = string.Join(",", types.Where(t => t.IsEnum).SelectMany(Enum.GetNames).Distinct());
                Console.WriteLine($"Attribute={Field(key)} Access={info.AccessMode} Types=" +
                    string.Join(",", types.Select(t => t.FullName)) + " " + result +
                    (enums.Length == 0 ? "" : " Choices=" + enums));
            }
            foreach (var composition in obj.GetCompositionInfos()) Console.WriteLine("Composition=" + Field(composition.Name));
            if (obj is IEngineeringServiceProvider provider)
                foreach (var service in provider.GetServiceInfos()) Console.WriteLine("Service=" + service.Type.FullName);
        }

        private void Set(IEngineeringObject obj, Action guard)
        {
            (string, Type, object) Read(string key)
            {
                var info = Unique(obj.GetAttributeInfos().Where(a => a.Name == key), key);
                if (info.AccessMode != EngineeringAttributeAccessMode.Read &&
                    info.AccessMode != EngineeringAttributeAccessMode.ReadWrite) return (info.AccessMode.ToString(), null, null);
                object value = obj.GetAttribute(key);
                var types = info.SupportedTypes?.Distinct().ToArray() ?? Array.Empty<Type>();
                return (info.AccessMode.ToString(), value?.GetType() ?? (types.Length == 1 ? types[0] : null), value);
            }
            Apply(Read, values => obj.SetAttributes(values), guard, Console.WriteLine);
        }

        internal void Execute(PlcSoftware plc, DeviceItem cpu, Device[] devices, Project project, Action guard)
        {
            guard();
            if (!plc.Equals(cpu.GetService<SoftwareContainer>()?.Software))
                throw new InvalidDataException("硬件命令的 PLC 与 CPU 不符。");
            var owner = Unique(devices.Where(d => Items(d).Any(cpu.Equals)), "PLC.Device");
            var scope = new DeviceScope(owner, cpu, guard);
            Console.WriteLine($"Hardware={action} Device={Field(owner.Name)} PLC={Field(plc.Name)} " +
                $"CPU={Field(cpu.TypeIdentifier)} Write={Writes}");
            guard();
            switch (action)
            {
                case "hw-tree":
                    scope.Tree();
                    break;
                case "hw-show":
                    Describe(scope.Resolve<IEngineeringObject>(args[0]));
                    break;
                case "hw-set":
                    Set(scope.Resolve<IEngineeringObject>(args[0]), guard);
                    break;
                case "hw-slots":
                    foreach (var slot in scope.Resolve<HardwareObject>(args[0]).GetPlugLocations())
                        Console.WriteLine($"Position={slot.PositionNumber} Label={Field(slot.Label)}");
                    break;
                case "hw-catalog":
                    var catalog = (project.Parent as TiaPortal)?.HardwareCatalog ??
                        throw new InvalidOperationException("当前工程未提供可访问的硬件目录。");
                    var list = args.Length == 1 ? catalog.Find(args[0]) : catalog.Find(args[0], args[1]);
                    foreach (var entry in list)
                        Console.WriteLine($"TypeIdentifier={Field(entry.TypeIdentifier)} TypeName={Field(entry.TypeName)} " +
                            $"ArticleNumber={Field(entry.ArticleNumber)} Version={Field(entry.Version)} CatalogPath={Field(entry.CatalogPath)}");
                    Console.WriteLine("Entries=" + list.Count);
                    break;
                case "hw-subnets":
                    foreach (var net in project.Subnets)
                        Console.WriteLine($"Subnet={Field(net.Name)} NetType={net.NetType} TypeIdentifier={Field(net.TypeIdentifier)}");
                    break;
                case "hw-new-subnet": case "hw-connect": case "hw-disconnect":
                    Connect(scope.Resolve<Node>(args[0]), project, guard);
                    break;
                case "hw-link": case "hw-unlink":
                    Link(scope.Resolve<NetworkPort>(args[0]), scope.Resolve<NetworkPort>(args[1]), guard);
                    break;
                case "hw-gsd-read": case "hw-gsd-write":
                    Parameters(scope.Resolve<DeviceItem>(args[0]), guard);
                    break;
                case "hw-plug": case "hw-move": case "hw-copy": case "hw-change": case "hw-remove":
                    Module(scope, owner, guard);
                    break;
                default: throw new ArgumentException("未知硬件操作。");
            }
            guard();
            if (Writes && (!Items(owner).Any(cpu.Equals) || !plc.Equals(cpu.GetService<SoftwareContainer>()?.Software)))
                throw new InvalidDataException("硬件修改后无法核实原 PLC 目标。");
        }

        private void Module(DeviceScope scope, Device owner, Action guard)
        {
            DeviceItem source = action == "hw-plug" ? null : scope.Resolve<DeviceItem>(args[0]);
            if (source != null && new[] { source }.Concat(Items(source))
                .Any(item => item.GetService<SoftwareContainer>()?.Software != null))
                throw new InvalidDataException("此模块或其子项含软件容器，无法作为独立模块操作。");
            if (action == "hw-remove")
            {
                string name = source.Name;
                guard();
                source.Delete();
                guard();
                if (scope.Exists(args[0]))
                    throw new InvalidDataException("删除后模块仍存在 " + name);
                Console.WriteLine("Removed=" + Field(name));
                return;
            }
            if (action == "hw-change")
            {
                guard();
                source.ChangeType(args[1]);
                guard();
                var current = scope.Resolve<DeviceItem>(args[0]);
                if (current.TypeIdentifier != args[1]) throw new InvalidDataException("模块类型回读不符。");
                Console.WriteLine("TypeIdentifier=" + Field(current.TypeIdentifier));
                return;
            }
            var container = scope.Resolve<HardwareObject>(args[action == "hw-plug" ? 0 : 1]);
            int slot = Index(args.Last());
            string type = source == null ? args[1] : source.TypeIdentifier;
            bool possible = action == "hw-plug" ? container.CanPlugNew(type, args[2], slot) :
                action == "hw-move" ? container.CanPlugMove(source, slot) : container.CanPlugCopy(source, slot);
            if (!possible) throw new InvalidOperationException("博图未允许该模块的插入、移动或复制。");
            guard();
            var result = action == "hw-plug" ? container.PlugNew(type, args[2], slot) :
                action == "hw-move" ? container.PlugMove(source, slot) : container.PlugCopy(source, slot);
            guard();
            var installed = Unique(container.Items.Where(i => i.PositionNumber == slot && i.Equals(result)), args[0]);
            VerifyModule(installed.IsPlugged, Items(owner).Any(installed.Equals), container.Equals(installed.Container),
                installed.TypeIdentifier, type, installed.Name, action == "hw-plug" ? args[2] : null);
            Console.WriteLine($"Module={Field(installed.Name)} TypeIdentifier={Field(type)} Position={slot}");
        }

        private void Connect(Node node, Project project, Action guard)
        {
            Subnet expected = null;
            if (action == "hw-connect") expected = Unique(project.Subnets.Where(n => n.Name == args[1]), args[1]);
            guard();
            if (action == "hw-disconnect") node.DisconnectFromSubnet();
            else if (action == "hw-new-subnet") expected = node.CreateAndConnectToSubnet(args[1]);
            else node.ConnectToSubnet(expected);
            guard();
            var actual = node.ConnectedSubnet;
            if (action == "hw-disconnect" ? actual != null : actual == null || !actual.Equals(expected) || actual.Name != args[1])
                throw new InvalidDataException("网络节点与子网连接回读不符。");
            Console.WriteLine($"Node={Field(node.Name)} Connected={actual != null} Subnet={Field(actual?.Name)}");
        }

        private void Link(NetworkPort port, NetworkPort peer, Action guard)
        {
            bool connect = action == "hw-link";
            guard();
            if (connect) port.ConnectToPort(peer);
            else port.DisconnectFromPort(peer);
            guard();
            if (port.ConnectedPorts.Any(peer.Equals) != connect || peer.ConnectedPorts.Any(port.Equals) != connect)
                throw new InvalidDataException("网络端口连接回读不符。");
            Console.WriteLine($"Port={args[0]} Peer={args[1]} Connected={connect}");
        }

        private void Parameters(DeviceItem module, Action guard)
        {
            var gsd = module.GetService<GsdDeviceItem>() ??
                throw new InvalidOperationException("该模块不提供 GsdDeviceItem 参数服务。");
            int record = Index(args[1]), offset = Index(args[2]);
            var bytes = Writes ? Bytes(args[3]) : null;
            int length = bytes?.Length ?? Index(args[3]);
            guard();
            if (Writes)
            {
                gsd.SetPrmData(record, offset, bytes);
                guard();
            }
            var actual = gsd.GetPrmData(record, offset, length);
            VerifyRecord(actual, length, bytes);
            Console.WriteLine($"Record={record} Offset={offset} Length={length} Hex={ValueText(actual)}");
        }
    }
}
