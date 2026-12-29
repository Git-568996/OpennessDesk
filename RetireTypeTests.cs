using System;
using System.IO;
using System.Linq;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        private static void CheckRetireTypes()
        {
            RetireTypeRules.RequireDefinition("Packet", true, true, false, true);
            foreach (var state in new[] { (false, true, false, true), (true, false, false, true),
                (true, true, true, true), (true, true, false, false) })
                Reject<InvalidDataException>(() => RetireTypeRules.RequireDefinition("Packet",
                    state.Item1, state.Item2, state.Item3, state.Item4));
            RetireTypeRules.RequireClear("Packet", "IsWriteProtected", false);
            foreach (var value in new object[] { null, "False", true, 0 })
                Reject<InvalidDataException>(() => RetireTypeRules.RequireClear("Packet", "IsSafety", value));

            var parts = new[] { ("Interface", "layout"), ("Comments", "notes"), ("Properties", "settings") };
            string Proof((string Id, string Value)[] values, string project = "Demo", string cpu = "System",
                string plc = "Bench", string path = "/Data", string name = "Packet", string ns = "", bool selected = true) =>
                RetireTypeRules.Fingerprint(project, cpu, plc, path, name, ns, selected, values);
            string reviewed = Proof(parts);
            Check(reviewed.Length == 64 && reviewed == Proof(parts.Reverse().ToArray()) &&
                reviewed == Proof(parts, selected: false), "UDT identity is independent of enumeration and selection");
            foreach (var different in new[] { Proof(parts, project: "Other"), Proof(parts, cpu: "Other"),
                Proof(parts, plc: "Other"), Proof(parts, path: "/Other"), Proof(parts, name: "packet"),
                Proof(parts, ns: "Other"), Proof(parts.Take(2).ToArray()), Proof(new[] { ("Interface", "changed"),
                    ("Comments", "notes"), ("Properties", "settings") }) })
                Check(reviewed != different, "UDT identity binds every scope and all native fingerprints");
            var linked = parts.Concat(new[] { ("LibraryType", "Revision") }).ToArray();
            Check(Proof(linked, selected: false) != reviewed, "retained library linkage participates in proof");
            Reject<InvalidDataException>(() => Proof(linked));
            foreach (var malformed in new[] { parts.Skip(1).ToArray(), parts.Concat(parts).ToArray(),
                new[] { ("Interface", " ") }, new[] { ("TextualInterface", "data") },
                new[] { ("Interface", "layout"), ("Comments", "") } })
                Reject<InvalidDataException>(() => Proof(malformed));

            string Global(string layout) => RetireBlock.Fingerprint("Demo", "System", "Bench", "/Data",
                "Buffer", "GlobalDB", 27, "DB", null, new[] { ("Interface", layout), ("Properties", "config") });
            Check(Global("stateA") != Global("stateB"), "GlobalDB identity binds the interface including start values");
            Reject<InvalidDataException>(() => RetireBlock.Fingerprint("Demo", "System", "Bench", "/Data",
                "Buffer", "GlobalDB", 27, "DB", null, new[] { ("Properties", "config") }));
        }
    }
}
