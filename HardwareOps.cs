using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.CustomDataTypes;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;

namespace OpennessDesk
{
    // Scope comes from the caller's selected PLC. No service, method or CLR
    // type is supplied by the caller. Attribute names come from the object.
    internal sealed class HardwareOps
    {
        private static readonly string[] Reads = { "hw-tree", "hw-export", "hw-show", "hw-read", "hw-slots", "hw-subnets", "hw-catalog", "hw-gsd-read" };
        private static readonly string[] Changes = { "hw-set", "hw-write", "hw-plug", "hw-move", "hw-copy", "hw-remove", "hw-change",
            "hw-connect", "hw-new-subnet", "hw-disconnect", "hw-link", "hw-unlink", "hw-gsd-write" };
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private readonly string action;
        private readonly string[] args;
        internal bool Writes => Changes.Contains(action);
        internal static bool Handles(string action) => Reads.Contains(action) || Changes.Contains(action);
        private static bool IsValue(string action, int i) =>
            action == "hw-set" && i > 0 && i % 2 == 0 || action == "hw-write" && i % 3 == 2;
        internal string Summary => action + " " + string.Join(" ", args.Select((s, i) =>
            IsValue(action, i) && Sensitive(args[i - 1]) || action == "hw-gsd-write" && i == 3 ? "[隐藏]" : Field(s)));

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
                if (IsValue(action, i)) continue;
                Expect(!string.IsNullOrWhiteSpace(args[i]) && !args[i].StartsWith("--", StringComparison.Ordinal));
            }
            switch (action)
            {
                case "hw-tree": case "hw-subnets": Expect(args.Length == 0); break;
                case "hw-export": Expect(args.Length <= 1); break;
                case "hw-read": case "hw-write":
                    int stride = action == "hw-read" ? 2 : 3;
                    Expect(args.Length != 0 && args.Length % stride == 0);
                    var keys = new HashSet<(string, string)>();
                    for (int i = 0; i < args.Length; i += stride)
                    {
                        ValidatePath(args[i]);
                        Expect(keys.Add((args[i], args[i + 1])));
                    }
                    break;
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

        internal static bool Sensitive(string name)
        {
            string key = new string(name.Where(char.IsLetterOrDigit).ToArray());
            return new[] { "Password", "Passphrase", "Passwd", "Credential", "Secret", "Token", "PrivateKey",
                "Community", "SharedKey", "AuthKey", "ApiKey", "UserName", "Passcode", "密码", "密钥", "口令" }
                .Any(part => key.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static string Field(string value)
        {
            // EscapeDataString on .NET Framework limits the input length per call.
            if (value == null) return "";
            if (value.Length <= 16000) return Uri.EscapeDataString(value);
            var text = new System.Text.StringBuilder();
            for (int i = 0; i < value.Length;)
            {
                int count = Math.Min(value.Length - i, 16000);
                if (i + count < value.Length && char.IsHighSurrogate(value[i + count - 1])) count--;
                text.Append(Uri.EscapeDataString(value.Substring(i, count)));
                i += count;
            }
            return text.ToString();
        }
        private static string Show(string key, object value) => Sensitive(key) ? "[hidden]" : Field(ValueText(value));

        // All keys have to be readable and writable on the selected object.
        // Verify the complete batch after the last write, including unchanged keys.
        internal void Apply(Func<string, (string Access, Type Type, object Value)> read,
            Action<List<KeyValuePair<string, object>>> write, Action guard, Action<string> report)
        {
            if (action != "hw-set") throw new InvalidOperationException("该请求不是属性写入。");
            ApplyMany(p => p, (p, k) => read(k), (p, changes) => write(changes), guard, report);
        }

        internal void ApplyMany<T>(Func<string, T> resolve,
            Func<T, string, (string Access, Type Type, object Value)> read,
            Action<T, List<KeyValuePair<string, object>>> write, Action guard, Action<string> report) where T : class
        {
            if (action != "hw-set" && action != "hw-write")
                throw new InvalidOperationException("该请求不是硬件属性写入。");
            var objects = new Dictionary<string, T>(StringComparer.Ordinal);
            var pending = new List<(string Path, string Key, object Value)>();
            T Target(string path)
            {
                var target = objects[path];
                // A mode change can replace a nested structure or reorder a table.
                // Don't accept a detached proxy that still returns the old values.
                if (path.Contains("/attribute:"))
                {
                    var current = resolve(path);
                    if (!target.Equals(current)) throw new InvalidDataException("硬件属性组或表行目标已变化 " + path);
                    return current;
                }
                return target;
            }
            bool single = action == "hw-set";
            for (int i = 1; i < args.Length; i += single ? 2 : 3)
            {
                string path = single ? args[0] : args[i - 1];
                if (!objects.TryGetValue(path, out T obj))
                {
                    guard();
                    obj = resolve(path);
                    if (obj == null || objects.Values.Any(obj.Equals))
                        throw new InvalidDataException("硬件对象缺失或多个路径指向同一目标 " + path);
                    objects.Add(path, obj);
                }
                string key = args[i];
                var before = read(obj, key);
                if (before.Access != "ReadWrite")
                    throw new InvalidDataException($"属性未公开双向读写能力 Path={path} Attribute={Field(key)} Access={before.Access}");
                object value = ParseValue(before.Type, args[i + 1]);
                pending.Add((path, key, value));
                report($"Path={path} Attribute={Field(key)} Before={Show(key, before.Value)} Requested={Show(key, value)}");
            }
            // Keep command-line order. Adjacent writes on the same object share one SDK call.
            for (int i = 0; i < pending.Count;)
            {
                string path = pending[i].Path;
                var batch = new List<KeyValuePair<string, object>>();
                while (i < pending.Count && pending[i].Path == path)
                {
                    var change = pending[i++];
                    batch.Add(new KeyValuePair<string, object>(change.Key, change.Value));
                }
                guard();
                write(Target(path), batch);
            }
            guard();
            foreach (var entry in pending)
            {
                var after = read(Target(entry.Path), entry.Key);
                bool matches = (after.Access == "ReadWrite" || after.Access == "Read") &&
                    (entry.Value is byte[] bytes ? after.Value is byte[] actual && bytes.SequenceEqual(actual) :
                        entry.Value.Equals(after.Value));
                report($"Path={entry.Path} Attribute={Field(entry.Key)} ReadBack={Show(entry.Key, after.Value)} Match={matches}");
                if (!matches) throw new InvalidDataException("硬件属性写后回读与指定值不符 " + entry.Path + " " + Field(entry.Key));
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

        internal static string GroupPath(string path, string key) => path + "/attribute:" + Field(key);
        internal static bool Below(string root, string path) => root == null || path == root ||
            path.StartsWith(root + "/", StringComparison.Ordinal);

        private static bool Scalar(Type type)
        {
            if (type == null) return false;
            type = Nullable.GetUnderlyingType(type) ?? type;
            return type.IsEnum || type == typeof(byte[]) || type == typeof(Guid) || type == typeof(TimeSpan) ||
                type == typeof(string) || type == typeof(DateTime) || type == typeof(decimal) ||
                (type.IsPrimitive && type != typeof(IntPtr) && type != typeof(UIntPtr));
        }

        internal static string AttributeLine(string path, string key, string access, IEnumerable<Type> supported,
            object value, string unavailable = null)
        {
            var types = supported?.Where(t => t != null).Distinct().ToList() ?? new List<Type>();
            bool read = access == "Read" || access == "ReadWrite", hidden = Sensitive(key);
            if (!read || hidden || unavailable != null) value = null;
            Type current = value?.GetType();
            if (current != null && !types.Contains(current)) types.Add(current);
            var choices = types.Where(t => t.IsEnum).SelectMany(Enum.GetNames).Distinct().ToArray();
            bool canSet = access == "ReadWrite" && unavailable == null &&
                Scalar(current ?? (types.Count == 1 ? types[0] : null));
            string result = hidden ? "Value=[hidden]" : !read ? "Unreadable=True" :
                unavailable != null ? "Unavailable=" + Field(unavailable) :
                $"ValueType={current?.FullName ?? "-"} Value={Show(key, value)}";
            return $"Path={path} Attribute={Field(key)} Source=GetAttributeInfos Access={access} CanSet={canSet} Types=" +
                string.Join(",", types.Select(t => Field(t.FullName))) + " " + result +
                (choices.Length == 0 ? "" : " Choices=" + string.Join(",", choices.Select(Field)));
        }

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

            private bool OtherPlc(DeviceItem item) => !cpu.Equals(item) &&
                item.GetService<SoftwareContainer>()?.Software is PlcSoftware;

            private bool LocalPort(NetworkPort port)
            {
                IEngineeringObject parent = port.OwnedBy;
                while (parent is DeviceItem item)
                {
                    if (OtherPlc(item)) return false;
                    parent = item.Parent;
                }
                return root.Equals(parent);
            }

            // The key is an SDK Type, never a name supplied by a command. Other
            // advertised services are listed as metadata only.
            private static readonly Dictionary<Type, Func<IEngineeringServiceProvider, IEngineeringObject>> Features =
                new Dictionary<Type, Func<IEngineeringServiceProvider, IEngineeringObject>>
            {
                [typeof(GsdDevice)] = p => p.GetService<GsdDevice>(),
                [typeof(GsdDeviceItem)] = p => p.GetService<GsdDeviceItem>(),
                [typeof(AddressController)] = p => p.GetService<AddressController>(),
                [typeof(HwIdentifierController)] = p => p.GetService<HwIdentifierController>(),
                [typeof(FrontPanelDisplay)] = p => p.GetService<FrontPanelDisplay>(),
                [typeof(ImConnection)] = p => p.GetService<ImConnection>(),
                [typeof(ResourceAssignment)] = p => p.GetService<ResourceAssignment>(),
                [typeof(PcInterfaceAssignment)] = p => p.GetService<PcInterfaceAssignment>(),
                [typeof(MrpInstancesOwner)] = p => p.GetService<MrpInstancesOwner>()
            };

            internal void Dump(string path, bool recursive)
            {
                if (path != null) Resolve<IEngineeringObject>(path);
                Walk(path, Header, recursive, true);
            }

            internal void Tree() => Walk(null, Header);

            private void Header(string path, IEngineeringObject obj)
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
                else if (obj is TableData table) detail = " Rows=" + table.Rows.Count;
                else if (obj is GsdDeviceItem) detail = " RecordService=GetPrmData,SetPrmData";
                Console.WriteLine($"Path={path} Kind={obj.GetType().Name}{detail}");
            }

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

            private void Walk(string filter, Action<string, IEngineeringObject> visit, bool recursive = false, bool describe = false)
            {
                bool Selected(string path) => filter == null || filter == path || recursive && Below(filter, path);
                bool Under(string prefix) => filter == null || filter.StartsWith(prefix, StringComparison.Ordinal) ||
                    recursive && Below(filter, prefix);
                int missing = 0, count = 0, attributes = 0;
                void Read(string path, Action action)
                {
                    try { action(); }
                    catch (EngineeringException ex) when (filter == null || describe)
                    {
                        missing++;
                        Console.WriteLine($"Path={path} Unavailable={ex.GetType().Name}");
                    }
                }
                void Add(string path, IEngineeringObject item, int depth = 0)
                {
                    if (!Selected(path) && !Under(path + "/")) return;
                    if (depth > 32)
                    {
                        if (!describe) throw new InvalidDataException("硬件属性嵌套过深 " + path);
                        missing++;
                        Console.WriteLine($"Path={path} Unavailable=DepthLimit");
                        return;
                    }
                    if (Selected(path))
                    {
                        count++;
                        Read(path, () => visit(path, item));
                    }
                    bool output = describe && Selected(path);
                    bool groups = Under(path + "/attribute:") && (filter != null || describe);
                    if (output || groups) Read(path, () => {
                        foreach (var info in item.GetAttributeInfos().OrderBy(i => i.Name, StringComparer.Ordinal))
                        {
                            string child = GroupPath(path, info.Name);
                            bool follow = groups && (Selected(child) || Under(child + "/"));
                            if (!output && !follow) continue;
                            object value = null;
                            string error = null;
                            if (Readable(info) && !Sensitive(info.Name))
                            {
                                try { value = item.GetAttribute(info.Name); }
                                catch (EngineeringException ex) when (describe)
                                {
                                    missing++;
                                    error = ex.GetType().Name;
                                    if (!output) Console.WriteLine($"Path={child} Unavailable={error}");
                                }
                            }
                            bool group = value is TableData || value is StructuredData;
                            if (output)
                            {
                                attributes++;
                                Console.WriteLine(AttributeLine(path, info.Name, info.AccessMode.ToString(), info.SupportedTypes, value, error)
                                    + (group ? " GroupPath=" + child : ""));
                            }
                            if (group && follow) Add(child, (IEngineeringObject)value, depth + 1);
                        }
                    });
                    if (output) Read(path, () => {
                        foreach (var info in item.GetCompositionInfos())
                            Console.WriteLine($"Path={path} Composition={Field(info.Name)} Type={info.Type?.FullName}");
                    });
                    if (item is TableData table && Under(path + "/row:")) Read(path + "/row", () => {
                        int index = 0;
                        foreach (var row in table.Rows) Add(path + "/row:" + (index++).ToString(Invariant), row, depth + 1);
                    });
                    if (item is IEngineeringServiceProvider provider && (output || Under(path + "/service:")))
                        Read(path, () => {
                            foreach (var service in provider.GetServiceInfos())
                            {
                                var type = service.Type;
                                bool known = Features.TryGetValue(type, out var get);
                                string child = path + "/service:" + type.Name;
                                string route = known ? child : type == typeof(NetworkInterface) && item is DeviceItem
                                    ? path + "/interface" : "-";
                                if (output) Console.WriteLine($"Path={path} Service={type.FullName} ServicePath={route}");
                                if (!known || !Selected(child) && !Under(child + "/")) continue;
                                Read(child, () => {
                                    var feature = get(provider);
                                    if (feature != null) Add(child, feature, depth + 1);
                                    else if (describe)
                                    {
                                        missing++;
                                        Console.WriteLine($"Path={child} Unavailable=NullService");
                                    }
                                });
                            }
                        });
                    if (item is MrpInstancesOwner mrp && Under(path + "/mrp:")) Read(path + "/mrp", () => {
                        foreach (var instance in mrp.MrpInstances) Add(path + "/mrp:" + Field(instance.Name), instance);
                    });
                    if (item is IoController controller && Under(path + "/address:"))
                        Read(path + "/address", () => Addresses(path, controller.Addresses));
                    if (item is TransferArea area && Under(path + "/address:"))
                        Read(path + "/address", () => Addresses(path, area.LocalAddresses));
                    if (item is MulticastableTransferArea multicast && Under(path + "/address:"))
                        Read(path + "/address", () => Addresses(path, multicast.Addresses));
                }
                void Addresses(string path, AddressComposition addresses)
                {
                    foreach (var a in addresses)
                        Add(path + "/address:" + a.IoType + ":" + a.StartAddress.ToString(Invariant), a);
                }
                void Branch(HardwareObject obj, string path)
                {
                    Add(path, obj);
                    if (Under(path + "/id:")) Read(path + "/id", () => {
                        foreach (var id in obj.HwIdentifiers) Add(path + "/id:" + id.Identifier.ToString(Invariant), id);
                    });
                    if (obj is DeviceItem module)
                    {
                        if (Under(path + "/address:")) Read(path + "/address", () => Addresses(path, module.Addresses));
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
                                foreach (var p in net.Ports)
                                    if (LocalPort(p)) Add(network + "/port:" + Field(p.OwnedBy.Name), p);
                            });
                            if (Under(network + "/controller:")) Read(network + "/controller", () => {
                                int i = 0;
                                foreach (var c in net.IoControllers) Add(network + "/controller:" + (i++).ToString(Invariant), c);
                            });
                            if (Under(network + "/connector:")) Read(network + "/connector", () => {
                                int i = 0;
                                foreach (var c in net.IoConnectors) Add(network + "/connector:" + (i++).ToString(Invariant), c);
                            });
                            if (Under(network + "/transfer:")) Read(network + "/transfer", () => {
                                foreach (var a in net.TransferAreas) Add(network + "/transfer:" + Field(a.Name), a);
                            });
                            if (Under(network + "/multicast:")) Read(network + "/multicast", () => {
                                foreach (var a in net.MulticastableTransferAreas) Add(network + "/multicast:" + Field(a.Name), a);
                            });
                        });
                    }
                    if (!Under(path + "/item:")) return;
                    foreach (var child in obj.DeviceItems)
                    {
                        string next = ModulePath(path, child.Name, child.PositionNumber);
                        if (Selected(next) || Under(next + "/")) Read(next, () => {
                            if (!OtherPlc(child)) Branch(child, next);
                            else if (describe || filter == null) Console.WriteLine($"Path={next} Skipped=OtherPlc");
                        });
                    }
                }
                guard();
                Branch(root, "device");
                guard();
                if (describe) Console.WriteLine($"ExportComplete={missing == 0 && count > 0} Objects={count} Attributes={attributes} Unavailable={missing}");
                else if (filter == null) Console.WriteLine($"TreeComplete={missing == 0} Unavailable={missing}");
            }
        }

        private static bool Readable(EngineeringAttributeInfo info) =>
            info.AccessMode == EngineeringAttributeAccessMode.Read || info.AccessMode == EngineeringAttributeAccessMode.ReadWrite;

        private static (string, Type, object) ReadAttribute(IEngineeringObject obj, string key)
        {
            var info = Unique(obj.GetAttributeInfos().Where(a => a.Name == key), key);
            if (!Readable(info)) return (info.AccessMode.ToString(), null, null);
            object value = obj.GetAttribute(key);
            var types = info.SupportedTypes?.Distinct().ToArray() ?? Array.Empty<Type>();
            return (info.AccessMode.ToString(), value?.GetType() ?? (types.Length == 1 ? types[0] : null), value);
        }

        internal void Execute(PlcSoftware plc, DeviceItem cpu, Device[] devices, Project project, Action guard,
            Action<string> audit = null)
        {
            guard();
            if (!plc.Equals(cpu.GetService<SoftwareContainer>()?.Software))
                throw new InvalidDataException("硬件命令的 PLC 与 CPU 不符。");
            var owner = Unique(devices.Where(d => Items(d).Any(cpu.Equals)), "PLC.Device");
            var scope = new DeviceScope(owner, cpu, guard);
            Action<string> report = Writes && audit != null ? audit : Console.WriteLine;
            report($"Hardware={action} Device={Field(owner.Name)} PLC={Field(plc.Name)} " +
                $"CPU={Field(cpu.TypeIdentifier)} Write={Writes}");
            guard();
            switch (action)
            {
                case "hw-tree":
                    scope.Tree();
                    break;
                case "hw-show": case "hw-export":
                    scope.Dump(args.FirstOrDefault(), action == "hw-export");
                    break;
                case "hw-read":
                    var resolved = new Dictionary<string, IEngineeringObject>(StringComparer.Ordinal);
                    for (int i = 0; i < args.Length; i += 2)
                    {
                        string path = args[i], key = args[i + 1];
                        if (!resolved.TryGetValue(path, out var obj)) resolved.Add(path, obj = scope.Resolve<IEngineeringObject>(path));
                        var info = Unique(obj.GetAttributeInfos().Where(a => a.Name == key), path + " " + Field(key));
                        object value = Readable(info) && !Sensitive(key) ? obj.GetAttribute(key) : null;
                        Console.WriteLine(AttributeLine(path, key, info.AccessMode.ToString(), info.SupportedTypes, value)
                            + (value is StructuredData || value is TableData ? " GroupPath=" + GroupPath(path, key) : ""));
                    }
                    break;
                case "hw-set": case "hw-write":
                    try
                    {
                        ApplyMany<IEngineeringObject>(scope.Resolve<IEngineeringObject>, ReadAttribute,
                            (obj, values) => obj.SetAttributes(values), guard, report);
                    }
                    catch (EngineeringException ex) when (args.Where((s, i) => IsValue(action, i + 1)).Any(Sensitive))
                    {
                        throw new InvalidDataException("敏感硬件属性操作失败，已隐藏原生错误详情 " + ex.GetType().Name);
                    }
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
                    Connect(scope.Resolve<Node>(args[0]), project, guard, report);
                    break;
                case "hw-link": case "hw-unlink":
                    Link(scope.Resolve<NetworkPort>(args[0]), scope.Resolve<NetworkPort>(args[1]), guard, report);
                    break;
                case "hw-gsd-read": case "hw-gsd-write":
                    Parameters(scope.Resolve<DeviceItem>(args[0]), guard, report);
                    break;
                case "hw-plug": case "hw-move": case "hw-copy": case "hw-change": case "hw-remove":
                    Module(scope, owner, guard, report);
                    break;
                default: throw new ArgumentException("未知硬件操作。");
            }
            guard();
            if (Writes && (!Items(owner).Any(cpu.Equals) || !plc.Equals(cpu.GetService<SoftwareContainer>()?.Software)))
                throw new InvalidDataException("硬件修改后无法核实原 PLC 目标。");
        }

        private void Module(DeviceScope scope, Device owner, Action guard, Action<string> report)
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
                report("Removed=" + Field(name));
                return;
            }
            if (action == "hw-change")
            {
                guard();
                source.ChangeType(args[1]);
                guard();
                var current = scope.Resolve<DeviceItem>(args[0]);
                if (current.TypeIdentifier != args[1]) throw new InvalidDataException("模块类型回读不符。");
                report("TypeIdentifier=" + Field(current.TypeIdentifier));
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
            report($"Module={Field(installed.Name)} TypeIdentifier={Field(type)} Position={slot}");
        }

        private void Connect(Node node, Project project, Action guard, Action<string> report)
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
            report($"Node={Field(node.Name)} Connected={actual != null} Subnet={Field(actual?.Name)}");
        }

        private void Link(NetworkPort port, NetworkPort peer, Action guard, Action<string> report)
        {
            bool connect = action == "hw-link";
            guard();
            if (connect) port.ConnectToPort(peer);
            else port.DisconnectFromPort(peer);
            guard();
            if (port.ConnectedPorts.Any(peer.Equals) != connect || peer.ConnectedPorts.Any(port.Equals) != connect)
                throw new InvalidDataException("网络端口连接回读不符。");
            report($"Port={args[0]} Peer={args[1]} Connected={connect}");
        }

        private void Parameters(DeviceItem module, Action guard, Action<string> report)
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
            string result = $"Record={record} Offset={offset} Length={length}";
            if (Writes) report(result + " Match=True");
            Console.WriteLine(result + " Hex=" + ValueText(actual));
        }
    }
}
