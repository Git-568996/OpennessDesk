using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Units;

namespace OpennessDesk
{
    // Read the offline project only. Object names and dynamic attribute names
    // are discovery hints, never a schema for a particular CPU or firmware.
    internal static class PwmDiscovery
    {
        private static readonly Regex Pulse = Pattern(@"PWM|(?:^|[^a-z])PTO|Pulse(?:Generator|[_ -]*[0-9]+)|脉冲发生器|脉宽调制");
        private static readonly Regex Resource = Pattern(
            @"Pulse|HSC|HighSpeed(Counter|Output)|OperatingMode|DutyCycle|TimeBase|OutputFormat|CounterOutput|DigitalOutput");
        private static readonly Regex Sensitive = Pattern(
            @"Password|Passphrase|Credential|Secret|Private|Key|Certificate|Security|Crypto|Token|User|Login|Auth|Protect|Comment|Description|Url|Uri");
        private static Regex Pattern(string pattern) =>
            new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
        private static string Child(string path, string name) => path + "/" + Uri.EscapeDataString(name);

        private sealed class Item
        {
            internal string Path, Name;
            internal bool Candidate;
            internal HwIdentifier[] Ids;
            internal Address[] Outputs;
        }

        internal static PwmSnapshot Read(PlcSoftware software, DeviceItem cpu, Device device)
        {
            if (software == null || cpu == null || device == null ||
                !software.Equals(cpu.GetService<SoftwareContainer>()?.Software))
                throw new InvalidDataException("PWM 核查的 PLC 与 CPU 不匹配。");
            var report = new PwmSnapshot(software.Name, cpu.TypeIdentifier);
            string root = Uri.EscapeDataString(device.Name);
            var items = new List<Item>();
            var constants = new List<(string Name, string Path, long Id)>();
            var outputs = new List<(Address Address, string Path, int Start, int Length)>();
            int cpuCount = 0;
            HwIdentifier[] registeredIds = null;
            Address[] registeredAddresses = null;

            // A missing feature should not conceal the evidence from other
            // modules. Never include arbitrary SDK messages or object dumps.
            void Collect(string path, string part, Action read)
            {
                try { read(); }
                catch (Exception ex) { report.Missing($"{path} {part} {ex.GetType().Name}"); }
            }
            void Evidence(string path, string source, string key, object value, string mode = "Read") =>
                report.Evidence(path, source, key, value, mode);

            void Attributes(IEngineeringObject obj, string path, string source, bool pulseItem)
            {
                // Preserve the advertised scope even if none of its parameter
                // names are recognised. Service descriptions don't invoke services.
                if (obj is IEngineeringServiceProvider provider)
                    Collect(path, "Service metadata", () => {
                        foreach (var service in provider.GetServiceInfos())
                            Evidence(path, source, "AvailableService", service.Type.FullName, "Metadata");
                    });
                foreach (var info in obj.GetAttributeInfos())
                {
                    string key = info.Name;
                    if (Sensitive.IsMatch(key)) continue;
                    var access = info.AccessMode;
                    if (!(Pulse.IsMatch(key) || Resource.IsMatch(key) || key == "FirmwareVersion" || key == "ArticleNumber" ||
                        (pulseItem && Regex.IsMatch(key, @"\A(Enabled?|Active|Mode|Period|Scale|Terminal|CycleTime|Output)\z",
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))))
                    {
                        if (pulseItem) Evidence(path, source + ".Metadata", key, "未读取", access.ToString());
                        continue;
                    }
                    if ((access & EngineeringAttributeAccessMode.Read) == 0)
                    {
                        Evidence(path, source, key, "不可读", access.ToString());
                        report.Missing($"{path} {key} 不可读");
                        continue;
                    }
                    Collect(path, key, () => {
                        var value = obj.GetAttribute(key);
                        var type = value?.GetType();
                        if (type == null || !(type.IsEnum || type.IsPrimitive || value is decimal || value is string || value is TimeSpan))
                        {
                            report.Missing($"{path} {key} 非标量或无值");
                            Evidence(path, source, key, type?.Name ?? "null", access.ToString());
                            return;
                        }
                        Evidence(path, source + "." + type.Name, key, value, access.ToString());
                    });
                }
            }

            void Identifiers(HwIdentifier[] ids, string path, string source)
            {
                for (int i = 0; i < ids.Length; i++)
                {
                    string field = "Identifier[" + Number(i) + "]";
                    Collect(path, field, () => {
                        Evidence(path, source, field, ids[i].Identifier);
                        Evidence(path, source, field + ".ControllerCount", ids[i].HwIdentifierControllers.Count);
                    });
                }
            }

            void AddressInfo(Address address, string path, string source)
            {
                var io = address.IoType;
                int start = address.StartAddress, length = address.Length;
                var access = new Dictionary<string, string>(StringComparer.Ordinal);
                Collect(path, "AccessMode", () => {
                    foreach (var info in address.GetAttributeInfos())
                        access[info.Name] = info.AccessMode.ToString();
                });
                string Mode(string key) => access.TryGetValue(key, out string mode) ? mode : "Read";
                Evidence(path, source, "IoType", io);
                Evidence(path, source, "StartAddress", start, Mode("StartAddress"));
                Evidence(path, source, "Length", length, Mode("Length"));
                Collect(path, "AddressControllers", () =>
                    Evidence(path, source, "ControllerCount", address.AddressControllers.Count));
                if (io == AddressIoType.Output)
                {
                    if (start < 0 || length <= 0 || (long)start + length > 65536)
                        report.Missing(path + " 输出地址或长度不可用");
                    else if (!outputs.Any(o => o.Address.Equals(address)))
                        outputs.Add((address, path, start, length));
                }
                else if (io == AddressIoType.None) report.Missing(path + " 地址方向未知");
            }

            void Walk(DeviceItem item, string parent)
            {
                string name = item.Name, path = Child(parent, name);
                var entry = new Item { Name = name, Path = path, Candidate = Pulse.IsMatch(name) };
                items.Add(entry);
                bool bound = cpu.Equals(item);
                if (bound) cpuCount++;
                Evidence(path, "DeviceItem", "Name", name);
                Evidence(path, "DeviceItem", "BoundCpu", bound);
                Collect(path, "Identity", () => {
                    string type = item.TypeIdentifier;
                    entry.Candidate |= Pulse.IsMatch(type ?? "");
                    Evidence(path, "DeviceItem", "TypeIdentifier", type);
                    Evidence(path, "DeviceItem", "PositionNumber", item.PositionNumber);
                    Evidence(path, "DeviceItem", "Classification", item.Classification);
                    Evidence(path, "DeviceItem", "IsBuiltIn", item.IsBuiltIn);
                    Evidence(path, "DeviceItem", "IsPlugged", item.IsPlugged);
                });
                Collect(path, "HwIdentifiers", () => {
                    entry.Ids = item.HwIdentifiers.ToArray();
                    Identifiers(entry.Ids, path, "DeviceItem.HwIdentifiers");
                });
                Collect(path, "Addresses", () => {
                    var addresses = item.Addresses.ToArray();
                    for (int i = 0; i < addresses.Length; i++)
                    {
                        string at = path + "/Address[" + Number(i) + "]";
                        Collect(at, "Address", () => AddressInfo(addresses[i], at, "DeviceItem.Addresses"));
                    }
                    entry.Outputs = addresses.Where(a => a.IoType == AddressIoType.Output).ToArray();
                });
                Collect(path, "Attributes", () => Attributes(item, path, "DeviceItem.Attribute", entry.Candidate));
                Collect(path, "Channels", () => {
                    int index = 0;
                    foreach (var channel in item.Channels)
                    {
                        string at = path + "/Channel[" + Number(index++) + "]";
                        Collect(at, "Channel", () => {
                            Evidence(at, "Channel", "Number", channel.Number);
                            Evidence(at, "Channel", "IoType", channel.IoType);
                            Evidence(at, "Channel", "Type", channel.Type);
                            Attributes(channel, at, "Channel.Attribute", entry.Candidate);
                        });
                    }
                });
                Collect(path, "DeviceItems", () => {
                    foreach (var child in item.DeviceItems) Collect(path, "DeviceItem", () => Walk(child, path));
                });
            }

            void Tags(PlcTagTableGroup group, string parent)
            {
                foreach (var table in group.TagTables)
                {
                    string path = Child(parent, table.Name);
                    Collect(path, "SystemConstants", () => {
                        foreach (var k in table.SystemConstants)
                        {
                            string type = k.DataTypeName;
                            if (type == null || !type.StartsWith("Hw_", StringComparison.OrdinalIgnoreCase)) continue;
                            string name = k.Name, value = k.Value;
                            Evidence(path, "SystemConstants." + type, name, value);
                            if (!string.Equals(type, "Hw_Pwm", StringComparison.OrdinalIgnoreCase)) continue;
                            if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0)
                            {
                                report.Missing($"{path} {name} 的 Hw_Pwm 标识无法核实");
                                id = 0;
                            }
                            constants.Add((name, path, id));
                        }
                    });
                    Collect(path, "Tags", () => {
                        foreach (var tag in table.Tags)
                        {
                            string address = tag.LogicalAddress;
                            if (string.IsNullOrEmpty(address)) { report.Missing(path + " 存在未分配地址的变量"); continue; }
                            if (address.StartsWith("%M", StringComparison.Ordinal) || address.StartsWith("%I", StringComparison.Ordinal))
                                continue;
                            string owner = Child(path, tag.Name);
                            Evidence(owner, "PlcTag", "LogicalAddress", address);
                            Evidence(owner, "PlcTag", "DataTypeName", tag.DataTypeName);
                            Collect(owner, "Output", () => {
                                RetireTagRules.ValidateAddress(tag.DataTypeName, address);
                                int bits = address[2] == 'B' ? 8 : address[2] == 'W' ? 16 : address[2] == 'D' ? 32 : 1;
                                report.Output(address, bits, owner);
                            });
                        }
                    });
                }
                foreach (var g in group.Groups) Collect(parent, "TagTableGroup", () => Tags(g, Child(parent, g.Name)));
            }

            Evidence(root, "Device", "Name", device.Name);
            Collect(root, "TypeIdentifier", () => Evidence(root, "Device", "TypeIdentifier", device.TypeIdentifier));
            Collect(root, "HwIdentifiers", () => Identifiers(device.HwIdentifiers.ToArray(), root, "Device.HwIdentifiers"));
            Collect(root, "Attributes", () => Attributes(device, root, "Device.Attribute", false));
            // Pulse generators and onboard I/O need not be children of the CPU.
            foreach (var item in device.DeviceItems) Collect(root, "DeviceItem", () => Walk(item, root));
            if (cpuCount != 1) throw new InvalidDataException("PWM 核查未能在指定设备中唯一定位绑定 CPU。");
            Collect(root, "RegisteredHwIdentifiers", () => {
                registeredIds = cpu.GetService<HwIdentifierController>()?.RegisteredHwIdentifiers.ToArray();
                if (registeredIds == null) report.Missing("CPU 未提供硬件标识注册表");
                else Identifiers(registeredIds, root, "CPU.RegisteredHwIdentifiers");
            });
            Collect(root, "RegisteredAddresses", () => {
                registeredAddresses = cpu.GetService<AddressController>()?.RegisteredAddresses.ToArray();
                if (registeredAddresses == null) { report.Missing("CPU 未提供地址注册表"); return; }
                for (int i = 0; i < registeredAddresses.Length; i++)
                {
                    string at = root + "/RegisteredAddress[" + Number(i) + "]";
                    Collect(at, "Address", () => AddressInfo(registeredAddresses[i], at, "CPU.RegisteredAddresses"));
                }
            });
            Collect(root, "PLC tags", () => Tags(software.TagTableGroup, root + "/PLC"));
            Collect(root, "Units", () => {
                var provider = software.GetService<PlcUnitProvider>();
                if (provider == null) return;
                foreach (var unit in provider.UnitGroup.Units) Tags(unit.TagTableGroup, Child(root + "/Unit", unit.Name));
                foreach (var unit in provider.UnitGroup.SafetyUnits) Tags(unit.TagTableGroup, Child(root + "/Safety", unit.Name));
            });

            // Match the system constant by its hardware type AND numeric ID.
            // An address shared with a sibling, inferred from a name, or outside
            // the bound CPU's registrations must not be assigned to a generator.
            var owners = new Dictionary<Address, string>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var k in constants)
            {
                if (!names.Add(k.Name)) continue;
                report.Channel(k.Name, k.Path);
                Collect(k.Path, k.Name, () => {
                    if (k.Id == 0 || registeredIds == null ||
                        constants.Count(c => c.Id == k.Id || StringComparer.OrdinalIgnoreCase.Equals(c.Name, k.Name)) != 1)
                    { report.Missing(k.Name + " 的 Hw_Pwm 常量缺失或不唯一"); return; }
                    var ids = registeredIds.Where(id => id.Identifier == k.Id).ToArray();
                    if (ids.Length != 1 || ids[0].HwIdentifierControllers.Count != 1)
                    { report.Missing(k.Name + " 没有唯一匹配的 CPU 硬件标识"); return; }
                    var matched = items.Where(i => i.Ids != null && i.Ids.Any(id => ids[0].Equals(id))).ToArray();
                    if (matched.Length != 1 || matched[0].Ids.Length != 1)
                    { report.Missing(k.Name + " 无法唯一匹配设备项"); return; }
                    var item = matched[0];
                    item.Candidate = false;
                    report.Field(k.Name, "HardwareId", Number(k.Id), item.Path + " / Hw_Pwm", false);
                    if (item.Outputs?.Length != 1 || registeredAddresses == null ||
                        item.Outputs[0].AddressControllers.Count != 1 ||
                        registeredAddresses.Count(a => a.Equals(item.Outputs[0])) != 1 ||
                        items.Count(i => i.Outputs != null && i.Outputs.Any(a => a.Equals(item.Outputs[0]))) != 1)
                    { report.Missing(k.Name + " 输出地址归属未核实"); return; }
                    var range = outputs.Single(o => o.Address.Equals(item.Outputs[0]));
                    report.Field(k.Name, "Length", Number(range.Length), range.Path + " / Length", false);
                    if (range.Length != 2 && range.Length != 6)
                    { report.Missing(k.Name + " 无法判定脉宽字布局"); return; }
                    report.Field(k.Name, "Word", "%QW" + Number(range.Start),
                        range.Path + " / StartAddress (输出首字，未确认模式及实际用途)", false);
                    owners.Add(range.Address, k.Name);
                });
            }
            foreach (var item in items.Where(i => i.Candidate))
                if (names.Add(item.Name)) report.Channel(item.Name, item.Path);
                else report.Missing(item.Path + " 脉冲发生器候选名称重复，无法仅按名称匹配。");
            foreach (var output in outputs)
            {
                owners.TryGetValue(output.Address, out string channel);
                report.Output("%QB" + Number(output.Start), output.Length * 8, output.Path, channel);
            }
            report.Missing("公开属性和输出地址无法完整核实物理端子、其他高速资源及间接访问的占用关系。");
            return report;
        }
    }
}
