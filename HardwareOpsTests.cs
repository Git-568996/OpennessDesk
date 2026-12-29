using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        private enum TestWaveMode { Pulse, Train }
        [Flags] private enum TestPins { Left = 1, Right = 2 }

        // Pure command and value handling. No hardware catalog, SDK object,
        // TIA session, disk settings or real project is accessed.
        private static void CheckHardwareOps()
        {
            const string root = "device", item = "device/item:0:Station/item:1:Output%201";
            const string node = item + "/interface/node:Node", peer = item + "/interface/port:Second";
            const string channel = item + "/channel:Output:Digital:2";
            const string group = channel + "/attribute:Output%2FSettings", row = group + "/row:0";
            var specs = new[] {
                ("hw-tree", false, Array.Empty<string>()), ("hw-subnets", false, Array.Empty<string>()),
                ("hw-export", false, Array.Empty<string>()), ("hw-export", false, new[] { channel }),
                ("hw-read", false, new[] { row, "Interval", item + "/service:ResourceAssignment", "PlcPriority" }),
                ("hw-write", true, new[] { channel, "Enabled", "true", row, "Ticks", "200" }),
                ("hw-slots", false, new[] { root }), ("hw-catalog", false, new[] { "Demo", "Example:123" }),
                ("hw-show", false, new[] { item }), ("hw-gsd-read", false, new[] { item, "2", "0", "6" }),
                ("hw-set", true, new[] { item, "Mode", "Pulse" }), ("hw-remove", true, new[] { item }),
                ("hw-plug", true, new[] { root, "Example:123", "Output 1", "0" }),
                ("hw-copy", true, new[] { item, root, "2" }), ("hw-move", true, new[] { item, root, "3" }),
                ("hw-change", true, new[] { item, "Example:999" }),
                ("hw-connect", true, new[] { node, "Field" }), ("hw-new-subnet", true, new[] { node, "Other" }),
                ("hw-disconnect", true, new[] { node }),
                ("hw-link", true, new[] { item + "/interface/port:First", peer }),
                ("hw-unlink", true, new[] { item + "/interface/port:First", peer }),
                ("hw-gsd-write", true, new[] { item, "2", "1", "AA08ff" })
            };
            foreach (var (cmd, writes, args) in specs)
            {
                Check(HardwareOps.Handles(cmd) && HardwareOps.Parse(cmd, args).Writes == writes,
                    "hardware effect " + cmd);
                var req = new Request(new[] { cmd, "--plc", "Lab" }.Concat(args).ToArray());
                Check(req.RequiredFor(new Policy()).Select(op => op.Key).SequenceEqual(writes ? new[] { "hardware" } : Array.Empty<string>()),
                    "no per-feature permission " + cmd);
                if (writes)
                {
                    var saving = new Request(new[] { cmd, "--plc", "Lab", "--save" }.Concat(args).ToArray());
                    Check(saving.Bridge.Save && saving.RequiredFor(new Policy()).Single().Key == "hardware", "hardware save " + cmd);
                }
                else Reject<ArgumentException>(() => new Request(new[] { cmd, "--plc", "Lab", "--save" }.Concat(args).ToArray()));
                Reject<ArgumentException>(() => HardwareOps.Parse(cmd, new[] { "--extra" }.Concat(args).ToArray()));
            }
            Check(!HardwareOps.Handles(null) && !HardwareOps.Handles("hw-invoke"), "closed hardware commands");
            void Invalid(string command, params string[] args) =>
                Reject<ArgumentException>(() => HardwareOps.Parse(command, args));
            Invalid("hw-config");
            Invalid("hw-export", item, channel);
            Invalid("hw-export", "project");
            Invalid("hw-read");
            Invalid("hw-read", item, "Mode", channel);
            Invalid("hw-read", item, "Mode", item, "Mode");
            Invalid("hw-write");
            Invalid("hw-write", channel, "Mode");
            Invalid("hw-write", row, "Mode", "true", channel, "  ", "1");
            Invalid("hw-write", row, "Mode", "true", "remote", "Mode", "false");
            Invalid("hw-write", row, "Mode", "true", channel, "Mode", "false", row, "Mode", "true");
            Invalid("hw-write", row, "Mode", "A\rB");
            Invalid("hw-show", "other");
            Invalid("hw-show", root + "/../other");
            Invalid("hw-show", root + "//item:A");
            Invalid("hw-remove", root + "/*");
            Invalid("hw-set", item, "Enabled");
            Invalid("hw-set", item, "Enabled", "1", "Enabled", "0");
            Invalid("hw-set", item, "Name", "Another\nLine");
            Invalid("hw-move", item, root, "-2");
            Invalid("hw-copy", item, "../parent", "3");
            Invalid("hw-plug", root, "", "A", "2");
            Invalid("hw-link", peer, peer);
            Invalid("hw-gsd-read", item, "1", "0", "0");
            Invalid("hw-gsd-read", item, "1", "2147483647", "2");
            Invalid("hw-gsd-write", item, "1", "0", "AFE");
            Invalid("hw-gsd-write", item, "1", "0", "ZZ");
            Reject<InvalidDataException>(() => HardwareOps.Unique(Array.Empty<string>(), "x"));
            Reject<InvalidDataException>(() => HardwareOps.Unique(new[] { "x", "x" }, "x"));
            Check(HardwareOps.Unique(new[] { "x" }, "x") == "x", "one selected hardware object");
            Check(HardwareOps.ModulePath(HardwareOps.ModulePath(root, "Station", 0), "Output 1", 1) == item &&
                HardwareOps.ModulePath(root, "A/B", 1) == "device/item:1:A%2FB" &&
                HardwareOps.ModulePath(root, "A/B", 1) != HardwareOps.ModulePath(root, "A%2FB", 1),
                "hardware names and slashes do not alias another path or slot");
            Check(HardwareOps.GroupPath(channel, "Output/Settings") == group &&
                HardwareOps.GroupPath(channel, "Output%2FSettings") != group &&
                HardwareOps.Below(group, row) && HardwareOps.Below(row, row) &&
                !HardwareOps.Below(row, row + "1") && !HardwareOps.Below(group, item),
                "nested structure, table row, and exact subtree boundaries");
            string mode = HardwareOps.AttributeLine(row, "Wave Mode", "ReadWrite",
                new[] { typeof(TestWaveMode) }, TestWaveMode.Train);
            Check(mode.Contains("Path=" + row) && mode.Contains("Attribute=Wave%20Mode") &&
                mode.Contains("Access=ReadWrite CanSet=True") && mode.Contains("Choices=Pulse,Train") &&
                mode.Contains("Value=Train") && mode.Contains("Source=GetAttributeInfos"), "export enum and access");
            Check(HardwareOps.AttributeLine(channel, "Mode", "Read", null, true).Contains("CanSet=False") &&
                HardwareOps.AttributeLine(channel, "Mode", "Write", null, true).Contains("Unreadable=True") &&
                HardwareOps.AttributeLine(channel, "Mode", "ReadWrite", null, true, "Failure").Contains("CanSet=False") &&
                HardwareOps.AttributeLine(channel, "Mode", "ReadWrite", null, new object()).Contains("CanSet=False") &&
                HardwareOps.AttributeLine(channel, "Mode", "ReadWrite", new[] { typeof(int) }, null).Contains("CanSet=True"),
                "attribute facts distinguish unsupported, write-only, unreadable and nullable types");
            string large = new string('x', 15999) + "\U0001F4A1" + new string('x', 20000);
            Check(Uri.UnescapeDataString(HardwareOps.AttributeLine(row, "Note", "Read", null, large)).EndsWith(large,
                StringComparison.Ordinal), "long field across surrogate boundary");
            HardwareOps.VerifyModule(true, true, true, "A", "A", "Node", "Node");
            HardwareOps.VerifyModule(true, true, true, "A", "A", "Node copy", null);
            Reject<InvalidDataException>(() => HardwareOps.VerifyModule(false, true, true, "A", "A", "Node", null));
            Reject<InvalidDataException>(() => HardwareOps.VerifyModule(true, false, true, "A", "A", "Node", null));
            Reject<InvalidDataException>(() => HardwareOps.VerifyModule(true, true, false, "A", "A", "Node", null));
            Reject<InvalidDataException>(() => HardwareOps.VerifyModule(true, true, true, "A", "B", "Node", null));
            Reject<InvalidDataException>(() => HardwareOps.VerifyModule(true, true, true, "A", "A", "Other", "Node"));
            HardwareOps.VerifyRecord(new byte[] { 1, 2 }, 2, new byte[] { 1, 2 });
            Reject<InvalidDataException>(() => HardwareOps.VerifyRecord(null, 1, null));
            Reject<InvalidDataException>(() => HardwareOps.VerifyRecord(new byte[3], 2, null));
            Reject<InvalidDataException>(() => HardwareOps.VerifyRecord(new byte[] { 1, 2 }, 2, new byte[] { 2, 1 }));

            foreach (object sample in new object[] { " 控制 ", "", 'P', true, false, (byte)255, (sbyte)-123,
                (short)-7, (ushort)123, 4, 5u, long.MinValue, ulong.MaxValue, 123.75f, 2.5d, 1.2m,
                TimeSpan.FromTicks(20000), new DateTime(2000, 1, 1), TestWaveMode.Train, TestPins.Left | TestPins.Right, Guid.Empty })
            {
                string text = HardwareOps.ValueText(sample);
                Check(sample.Equals(HardwareOps.ParseValue(sample.GetType(), text)), "hardware roundtrip " + text);
            }
            Check((bool)HardwareOps.ParseValue(typeof(bool), "1") &&
                !(bool)HardwareOps.ParseValue(typeof(bool), "0") &&
                (int)HardwareOps.ParseValue(typeof(int?), "7") == 7, "bool and nullable scalar");
            Check(HardwareOps.ValueText(HardwareOps.ParseValue(typeof(byte[]), "Aa09")) == "AA09", "hex bytes");
            foreach (var bad in new[] { (typeof(byte), "256"), (typeof(uint), "-1"), (typeof(int), "2.3"),
                (typeof(float), "NaN"), (typeof(double), "Infinity"), (typeof(decimal), "1,250"),
                (typeof(bool), "enabled"), (typeof(TestWaveMode), "1"), (typeof(TestWaveMode), "train"),
                (typeof(TestWaveMode), "Pulse,Train"), (typeof(TestPins), "Left,Other"),
                (typeof(TimeSpan), "2ms"), (typeof(object), "99") })
                Reject<ArgumentException>(() => HardwareOps.ParseValue(bad.Item1, bad.Item2));

            var input = new[] { item, "Enabled", "true", "Mode", "Pulse", "Ticks", "3000" };
            var plan = HardwareOps.Parse("hw-set", input);
            input[6] = "9000";
            var store = new Dictionary<string, object> { ["Enabled"] = false, ["Mode"] = TestWaveMode.Train,
                ["Ticks"] = (ushort)20, ["Label"] = "Demo", ["Data"] = new byte[] { 1, 2 } };
            var events = new List<string>();
            int calls = 0;
            string blocked = null;
            (string, Type, object) Read(string key)
            {
                if (!store.TryGetValue(key, out var value)) throw new InvalidDataException("missing field");
                return (key == blocked ? "Read" : "ReadWrite", value.GetType(), value);
            }
            void Write(List<KeyValuePair<string, object>> changes)
            {
                calls++;
                foreach (var change in changes) store[change.Key] = change.Value;
            }
            void Apply(HardwareOps op) => op.Apply(Read, Write, () => { }, events.Add);
            blocked = "Ticks";
            Reject<InvalidDataException>(() => Apply(plan));
            blocked = null;
            Reject<InvalidDataException>(() => Apply(HardwareOps.Parse("hw-set", new[] { item, "Enabled", "1", "Hidden", "1" })));
            Reject<ArgumentException>(() => Apply(HardwareOps.Parse("hw-set", new[] { item, "Ticks", "65536" })));
            Reject<UnauthorizedAccessException>(() => plan.Apply(Read, Write, () => {
                throw new UnauthorizedAccessException();
            }, events.Add));
            Check(calls == 0, "fail before batch on missing, read-only, unrepresentable or revoked");
            Apply(plan);
            Check(calls == 1 && (bool)store["Enabled"] && (TestWaveMode)store["Mode"] == TestWaveMode.Pulse &&
                (ushort)store["Ticks"] == 3000 && events.Count(e => e.Contains("Match=True")) == 3,
                "snapshot arguments and read back all native scalar types in one batch");
            Apply(HardwareOps.Parse("hw-set", new[] { item, "Label", "", "Data", "0A0B" }));
            Check((string)store["Label"] == "" && ((byte[])store["Data"]).SequenceEqual(new byte[] { 10, 11 }),
                "empty string and byte array by value");
            Reject<InvalidDataException>(() => plan.Apply(Read, changes => {
                Write(changes);
                store["Ticks"] = (ushort)2999;
            }, () => { }, events.Add));
            Check(events.Last().Contains("Match=False"), "readback mismatch rejects transaction");
            var hidden = HardwareOps.Parse("hw-set", new[] { item, "Secret", "SyntheticText" });
            store.Add("Secret", "PreviousText");
            Apply(hidden);
            Check(!hidden.Summary.Contains("SyntheticText") &&
                events.All(e => !e.Contains("SyntheticText") && !e.Contains("PreviousText")), "sensitive values suppressed");
            foreach (string key in new[] { "SNMP_Read_Community", "Private-Key", "Pass_Word", "Token", "预共享密钥" })
                Check(HardwareOps.AttributeLine(row, key, "ReadWrite", null, "SyntheticText").Contains("Value=[hidden]") &&
                    !HardwareOps.Parse("hw-write", new[] { item, "Enabled", "1", row, key, "SyntheticText" })
                        .Summary.Contains("SyntheticText"), "sensitive attributes hidden " + key);
            Check(!HardwareOps.Parse("hw-gsd-write", new[] { item, "1", "1", "CAFE" }).Summary.Contains("CAFE"),
                "raw GSD bytes omitted in log");

            var tables = new Dictionary<string, Dictionary<string, object>> {
                [channel] = new Dictionary<string, object> { ["Slot"] = 7, ["Ticks"] = 180, ["Secret"] = "Original" },
                [row] = new Dictionary<string, object> { ["Ticks"] = 80 }
            };
            var ordered = new List<string>();
            (string, Type, object) Peek(string path, string key)
            {
                object cell = tables[path][key];
                return (path == blocked ? "Read" : "ReadWrite", cell.GetType(), cell);
            }
            void Put(string path, List<KeyValuePair<string, object>> changes)
            {
                ordered.Add(path + "=" + changes.Count);
                foreach (var change in changes) tables[path][change.Key] = change.Value;
            }
            var edit = HardwareOps.Parse("hw-write", new[] { channel, "Slot", "4", channel, "Ticks", "100",
                row, "Ticks", "22", channel, "Secret", "SyntheticText" });
            blocked = row;
            Reject<InvalidDataException>(() => edit.ApplyMany(p => p, Peek, Put, () => { }, events.Add));
            blocked = null;
            Reject<InvalidDataException>(() => edit.ApplyMany(p => channel, Peek, Put, () => { }, events.Add));
            Reject<InvalidDataException>(() => edit.ApplyMany(p => p == row ? null : p, Peek, Put, () => { }, events.Add));
            Check(ordered.Count == 0, "preflight entire batch before any write and detect path aliases");
            edit.ApplyMany(p => p, Peek, Put, () => { }, events.Add);
            Check(ordered.SequenceEqual(new[] { channel + "=2", row + "=1", channel + "=1" }) &&
                (int)tables[channel]["Ticks"] == 100 && (int)tables[row]["Ticks"] == 22 &&
                events.All(e => !e.Contains("SyntheticText") && !e.Contains("Original")),
                "group consecutive writes only, preserve order and mask secrets");
            Reject<InvalidDataException>(() => edit.ApplyMany(p => p, Peek, (p, changes) => {
                Put(p, changes);
                if (p == row) tables[channel]["Slot"] = 0;
            }, () => { }, events.Add));
            Check(events.Last().Contains("Match=False") && events.Last().Contains("Path=" + channel),
                "a later write changing an earlier attribute is rejected at final readback");
            ordered.Clear();
            Reject<UnauthorizedAccessException>(() => edit.ApplyMany(p => p, Peek, Put, () => {
                if (ordered.Count > 0) throw new UnauthorizedAccessException();
            }, events.Add));
            Check(ordered.Count == 1, "revocation between hardware writes prevents later batches");
            ordered.Clear();
            Reject<InvalidDataException>(() => edit.ApplyMany(
                p => p == row && ordered.Count > 0 ? row + "1" : p, Peek, Put, () => { }, events.Add));
            Check(ordered.Count == 1, "row replacement before second write is rejected");
            ordered.Clear();
            Reject<InvalidDataException>(() => edit.ApplyMany(
                p => p == row && ordered.Count == 3 ? row + "1" : p, Peek, Put, () => { }, events.Add));
            Check(ordered.Count == 3, "final readback requires the same nested attribute object");
        }
    }
}
