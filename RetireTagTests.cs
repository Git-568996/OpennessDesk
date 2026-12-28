using System;
using System.IO;
using System.Linq;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        private static void CheckRetireTags()
        {
            foreach (string area in new[] { "%M", "%I", "%Q" })
            {
                foreach (var spec in new[] { ("Bool", "0.7"), ("Byte", "B0"), ("SInt", "B1"), ("USInt", "B2"),
                    ("Char", "B3"), ("Word", "W2"), ("Int", "W8"), ("UInt", "W0"),
                    ("DWord", "D12"), ("DInt", "D22"), ("UDInt", "D2"), ("Real", "D0") })
                    RetireTagRules.ValidateAddress(spec.Item1, area + spec.Item2);
            }
            foreach (string address in new[] { null, "", "M0.1", "%m0.1", "%M0", "%M.7", "%M0.8", "%M0.01",
                "%M00.1", "%M-1.0", "%QX0.1", "%IB0.0", "%DB1.DBX0.0", "%M0.0:P", "%I0.0\n", "%M65536.0" })
                Reject<InvalidDataException>(() => RetireTagRules.ValidateAddress("Bool", address));
            foreach (var spec in new[] { ("Word", "%MB8"), ("Real", "%MW0"), ("Int", "%IW2.0"), ("Int", "%IW65535"),
                ("Byte", "%QB100000"), ("UDT", "%ID0"), ("DInt", "%MD65533"), ("BOOL", "%M0.1") })
                Reject<InvalidDataException>(() => RetireTagRules.ValidateAddress(spec.Item1, spec.Item2));

            RetireBlock Tag(string name, string type, string address) =>
                new RetireBlock(name, "Tag", 0, "Area/Table", null, "identity", type, address);
            var bit = Tag("Pilot", "Bool", "%Q4.7");
            var word = Tag("Raw", "Word", "%QW3");
            Check(bit.Key == "Tag#%Q4.7" && bit.Slot == bit.Key, "PLC tag address slot");
            RetireTagRules.RequireSeparate(bit, new[] { bit, Tag("Adjacent", "Bool", "%Q4.6"),
                Tag("Earlier", "Word", "%QW2"), Tag("Next", "Byte", "%QB5"),
                Tag("OtherArea", "Bool", "%I4.7"), Tag("Unrelated", "Struct", "%M0.0") });
            RetireTagRules.RequireSeparate(word, new[] { word, Tag("Left", "Bool", "%Q2.7"),
                Tag("Right", "Bool", "%Q5.0"), Tag("Distinct", "DInt", "%ID2") });
            foreach (var alias in new[] { Tag("Mask", "Byte", "%QB4"), Tag("Exact", "Bool", "%Q4.7"),
                Tag("DWord", "Real", "%QD1"), word, Tag("Unknown", "Struct", "%Q0.0"),
                Tag("NoAddress", "Bool", ""), Tag("UnknownArea", "Bool", "%P4.7") })
                Reject<InvalidDataException>(() => RetireTagRules.RequireSeparate(bit, new[] { bit, alias }));
            Reject<InvalidDataException>(() => RetireTagRules.RequireSeparate(word, new[] { word, bit }));

            RetireTagRules.RequirePrivate("Tag", false, false, false, false);
            for (int flags = 1; flags <= 15; flags++)
                Reject<InvalidDataException>(() => RetireTagRules.RequirePrivate("Tag",
                    (flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0, (flags & 8) != 0));
            var nodes = new[] { ("Tag", 0, ""), ("Tag/Child", 0, ""), ("Tag/Child/Member", 0, "") };
            RetireTagRules.RequireIdle("Tag", 1, true, nodes);
            Reject<InvalidDataException>(() => RetireTagRules.RequireIdle("Tag", 1, true, nodes.Take(0)));
            Reject<InvalidDataException>(() => RetireTagRules.RequireIdle("Tag", 1, false, nodes));
            foreach (int count in new[] { 0, 2 })
                Reject<InvalidDataException>(() => RetireTagRules.RequireIdle("Tag", count, true, nodes));
            foreach (var refInfo in new[] { ("Tag", 1, "Unknown"), ("Tag/Child", 1, "MissingLocation"),
                ("Tag/Child/Member", 2, "UsedBy"), ("Tag/Child", 1, "Uses") })
                Reject<InvalidDataException>(() => RetireTagRules.RequireIdle("Tag", 1, true, nodes.Concat(new[] { refInfo })));

            string Hash(string project = "p", string cpu = "c", string plc = "Main", string unit = null,
                string table = "Group/Table", string name = "Pilot", string type = "Bool", string address = "%Q4.7",
                bool defaults = false, bool safety = false, bool access = false, bool visible = false, bool write = false,
                string text = "灯", bool reverse = false)
            {
                var comments = new[] { ("en-US", "Lamp"), ("zh-CN", text) };
                return RetireTagRules.Fingerprint(project, cpu, plc, unit, table, defaults, name, type, address,
                    safety, access, visible, write, reverse ? comments.Reverse() : comments);
            }
            string original = Hash();
            Check(original.Length == 64 && original == Hash(reverse: true), "tag identity is independent of language order");
            foreach (string changed in new[] { Hash(project: "p2"), Hash(cpu: "c2"), Hash(plc: "Sub"), Hash(unit: "Local"),
                Hash(table: "Other/Table"), Hash(name: "pilot"), Hash(type: "Byte"), Hash(address: "%Q4.6"),
                Hash(defaults: true), Hash(safety: true), Hash(access: true), Hash(visible: true), Hash(write: true),
                Hash(text: "新") })
                Check(changed != original, "tag identity binds the project, owner, tag, access flags and comments");
            Check(Hash(address: null) != Hash(address: ""), "missing and empty tag properties differ");
        }
    }
}
