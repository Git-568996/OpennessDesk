using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Entry = OpennessDesk.DirectDelete.Entry;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        private static void CheckDirectDelete()
        {
            DirectDelete Select(params string[] specs) =>
                DirectDelete.Parse(specs.SelectMany(s => new[] { "--object", s }).ToArray());
            foreach (var bad in new[] { null, "", "FB", "FB:", "FC:-1", "OB:0", "FB:+1", "FC:01", "OB: 1",
                "OB:2147483648", "fb:4", "DB:9", "ArrayDB:2", "FB:1:", "FC:1:Name:Extra", "FB:4:Wrong*",
                "FB:4:X?", "UDT:", "UDT:A:B", "UDT:.", "UDT:..", "UDT: All", "UDT:--save", "UDT:A/B",
                "UDT:Name\r\n", "UDT:A\u2028B", "Tag:Table", "Tag::X", "Tag:/Table:X", "Tag:A/:X",
                "Tag:Table:", "Tag:.\\Table:X", "Tag:../Table:X", "Tag:A//B:X", "Tag:A/*:X", "Tag:A:[X]",
                "Tag:A: B", "Table:All", "Tag:A:B:C" })
                Reject<ArgumentException>(() => Select(bad));
            Reject<ArgumentException>(() => DirectDelete.Parse(null));
            Reject<ArgumentException>(() => Select());
            Reject<ArgumentException>(() => DirectDelete.Parse(new[] { "--object" }));
            Reject<ArgumentException>(() => DirectDelete.Parse(new[] { "--all", "FB:4" }));
            Reject<ArgumentException>(() => Select("FB:4", "FB:4:Worker"));
            Reject<ArgumentException>(() => Select("GlobalDB:5", "InstanceDB:5"));
            Reject<ArgumentException>(() => Select("UDT:Shape", "UDT:shape"));
            Reject<ArgumentException>(() => Select("Tag:A/B:Name", "Tag:a/b:Name"));

            var live = new List<Entry>();
            var removed = new List<string>();
            var log = new List<string>();
            string denied = null;
            Action<string> after = null;
            Entry Add(string kind, int number, string name, string path = "", string address = null)
            {
                Entry entry = null;
                void CheckItem()
                {
                    if (name == denied || !live.Contains(entry)) throw new InvalidDataException("Unavailable " + name);
                }
                void Remove()
                {
                    removed.Add(name);
                    live.Remove(entry);
                    after?.Invoke(name);
                }
                entry = new Entry(kind, number, name, path, CheckItem, Remove, address: address, native: new object());
                live.Add(entry);
                return entry;
            }
            void Reset()
            {
                denied = null;
                after = null;
                log.Clear();
                removed.Clear();
                live.Clear();
                Add("OB", 6, "Tick");
                Add("FB", 6, "Worker");
                Add("FC", 6, "Read");
                Add("InstanceDB", 7, "State");
                Add("GlobalDB", 8, "Buffer");
                Add("UDT", 0, "记录", "Words");
                Add("Table", 0, "Signals", "Aux");
                Add("Tag", 0, "Pilot", "Aux/Signals", "%M0.0");
                Add("Tag", 0, "Keep", "Aux/Signals", "%M0.1");
            }
            void Run(DirectDelete op, Action guard = null) => op.Run(live.ToArray, guard ?? (() => { }), log.Add);
            var plan = Select("OB:6", "FC:6:Read", "InstanceDB:7:State", "FB:6", "GlobalDB:8",
                "UDT:记录", "Tag:Aux/Signals:Pilot");
            Reset();
            Check(plan.Objects.Contains("2. FC:6:Read") && plan.Summary.Contains(plan.Objects),
                "direct object summary preserves the caller order");
            denied = "Pilot";
            var visited = new List<string>();
            plan.Inspect(live.ToArray, () => { }, (text, native) =>
            {
                visited.Add(text);
                Check(native != null && live.Any(e => e.Native == native), "read exact selected object");
            });
            Check(visited.Count == 7 && visited.Last() == "Tag:Aux/Signals:Pilot" && removed.Count == 0,
                "read-only lookups never call mutation checks or remove objects");
            Reject<InvalidDataException>(() => Run(plan));
            Check(removed.Count == 0, "all targets checked before any mutation");
            denied = null;
            Run(plan);
            Check(removed.SequenceEqual(new[] { "Tick", "Read", "State", "Worker", "Buffer", "记录", "Pilot" }) &&
                live.Select(t => t.Name).SequenceEqual(new[] { "Signals", "Keep" }) &&
                log.Count(l => l.Contains("DeleteReturned")) == 7 && log.Last().Contains("Commit=Pending"),
                "delete only the selected objects in supplied order, leaving table and sibling tag");

            Reset();
            foreach (string mismatch in new[] { "OB:9", "FB:6:worker", "InstanceDB:8", "GlobalDB:7", "UDT:Unknown",
                "Tag:Signals:Pilot", "Tag:Aux/signals:Pilot", "Tag:Aux/Signals:pilot" })
            {
                var bad = Select("FC:6", mismatch);
                Reject<InvalidDataException>(() => Run(bad));
                Reject<InvalidDataException>(() => bad.Inspect(live.ToArray, () => { },
                    (text, item) => { throw new Exception("partial read"); }));
            }
            Add("FB", 6, "Another", "Sub");
            Add("UDT", 0, "记录", "Elsewhere");
            Add("Tag", 0, "Pilot", "Aux/Signals", "%M0.4");
            foreach (var ambiguous in new[] { "FB:6:Worker", "UDT:记录", "Tag:Aux/Signals:Pilot" })
                Reject<InvalidDataException>(() => Run(Select(ambiguous)));
            Check(removed.Count == 0, "ambiguous and wrong selectors cannot operate on a partial set");

            Reset();
            after = name => denied = "Read";
            Reject<InvalidDataException>(() => Run(plan));
            Check(removed.SequenceEqual(new[] { "Tick" }), "recheck the next target after the previous native call");
            Reset();
            after = name => { throw new InvalidOperationException("native error"); };
            Reject<InvalidOperationException>(() => Run(plan));
            Check(removed.Count == 1 && !log.Any(l => l.Contains("DeleteReturned")), "propagate native failure");
            Reset();
            Reject<UnauthorizedAccessException>(() => Run(plan, () =>
            {
                if (log.Any(l => l.Contains("DeletePending"))) throw new UnauthorizedAccessException();
            }));
            Check(removed.Count == 0, "authorization revocation stops the native call");
            foreach (string change in new[] { "cascade", "added", "rename", "address", "no-op" })
            {
                Reset();
                after = name =>
                {
                    if (change == "added") Add("FB", 9, "New");
                    else if (change == "no-op") Add("OB", 6, name);
                    else
                    {
                        live.RemoveAll(e => e.Name == "Keep");
                        if (change == "rename") Add("Tag", 0, "Changed", "Aux/Signals", "%M0.1");
                        if (change == "address") Add("Tag", 0, "Keep", "Aux/Signals", "%M0.3");
                    }
                };
                Reject<InvalidDataException>(() => Run(Select("OB:6")));
                Check(!log.Any(l => l.Contains("DeleteVerified")), "reject unexpected transaction result " + change);
            }
        }
    }
}
