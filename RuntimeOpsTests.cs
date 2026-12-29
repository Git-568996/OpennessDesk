using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        // Exercise only the detached target checks and injected state/readback
        // callbacks. No native runtime, workstation state or simulator needed.
        internal static void CheckRuntimeOps()
        {
            RuntimeOps Parse(string name, params string[] args) => RuntimeOps.Parse(name, args);
            foreach (string name in new[] { "sim-status", "sim-run", "sim-stop", "sim-power-on", "sim-power-off", "sim-tags" })
                Check(RuntimeOps.Handles(name) && Parse(name).Summary.Contains(name), "runtime command " + name);
            foreach (string invalid in new[] { "sim-create", "sim-remove", "sim-reset", "cpu-run", "sim-start",
                "sim-download", "sim-deploy", "sim-WRITE", "run" })
            {
                Check(!RuntimeOps.Handles(invalid), "unsupported runtime action");
                Reject<ArgumentException>(() => Parse(invalid));
            }
            const string sym = "Line.Ready";
            Check(Parse("sim-tags", "Line.").Symbol == "Line." && Parse("sim-read", sym).Count == 1 &&
                Parse("sim-watch", sym, "101", "600").Interval == 600, "runtime read forms");
            foreach (string spec in new[] { "sim-tags a b", "sim-read", "sim-read *", "sim-read --start", "sim-write Value 9",
                "sim-watch Ready 0 1", "sim-watch Ready 3 30001", "sim-watch Ready 1 0", "sim-watch Ready 1001 1",
                "sim-watch Ready 1 60001", "sim-watch Ready -1 1", "sim-run Other", "sim-stop --plc Bench", "sim-power-on --force" })
                Reject<ArgumentException>(() => RuntimeOps.Parse(spec.Split(' ')[0], spec.Split(' ').Skip(1).ToArray()));
            foreach (string bad in new[] { null, " ", "A\nB", "A\u202EB", "Name ", "A*", new string('n', 300) })
                Reject<ArgumentException>(() => Parse("sim-read", bad));
            var preview = Parse("sim-write", sym, "Int", "3141");
            Check(preview.ConfirmationValue.Contains("3141") && !preview.Summary.Contains("3141") &&
                Parse("sim-read", sym).ConfirmationValue == "", "write value visible only to the operator");
            RuntimeOps.Signal Signal(string name = sym, string type = "Int", string primitive = "Int16", bool array = false,
                string area = "DB", uint index = 7, uint parent = 3, ushort size = 2, uint offset = 4, byte bit = 0) =>
                new RuntimeOps.Signal(name, type, primitive, array, (area, index, parent, size, offset, bit));
            var known = Signal();
            Check(preview.SelectSignal(new[] { Signal("Line.Other"), known }, Signal()) == known,
                "recheck exact symbolic target");
            Reject<InvalidDataException>(() => preview.SelectSignal(Array.Empty<RuntimeOps.Signal>()));
            Reject<InvalidDataException>(() => preview.SelectSignal(new[] { known, Signal(sym.ToLowerInvariant()) }));
            foreach (var drift in new[] { Signal("Line.Other"), Signal(sym.ToUpperInvariant()), Signal(array: true),
                Signal(type: "Struct", primitive: "Struct"), Signal(type: "UInt", primitive: "UInt16"), Signal(primitive: "UInt16"),
                Signal(area: "Q"), Signal(index: 11), Signal(parent: 1), Signal(size: 4), Signal(offset: 8), Signal(bit: 1) })
                Reject<InvalidDataException>(() => preview.SelectSignal(new[] { drift }, known));
            int attempts = 0;
            Reject<InvalidOperationException>(() => preview.WriteOnce("Int", "Int16", () => { },
                () => { ++attempts; throw new TimeoutException(); }, () => preview.Value, ignored => { }));
            Reject<InvalidOperationException>(() => preview.WriteOnce("Int", "Int16", () => { },
                () => ++attempts, () => throw new TimeoutException(), ignored => { }));
            Reject<InvalidDataException>(() => Parse("sim-write", sym, "Word", "1").WriteOnce("UInt", "UInt16",
                () => { }, () => ++attempts, () => (ushort)1, ignored => { }));
            Check(attempts == 2, "no retry after uncertain write result or same-width type fallback");

            const string ip = "192.0.2.10";
            const string model = "OrderNumber:6ES7 000-0XX00-0XX0/V1.0";
            SimEndpoint Endpoint(string name = "Sandbox", string x = "X1", string address = ip, int id = 7,
                string article = "6ES7000-0XX00-0XX0", string state = "Stop") =>
                new SimEndpoint(name, "Example", article, state, x, address, id);
            var plc = new PlcInfo("Lab", model);
            Endpoint().Assign(plc);
            var policy = new Policy();
            policy.SetPlcs(new[] { plc }, plc.Name);
            foreach (string state in new[] { "Stop", "Run", "Off" })
            {
                var e = Endpoint(state: state);
                var active = state == "Off" ? Array.Empty<SimEndpoint>() : new[] { e };
                void Verify(SimEndpoint[] pinned, SimEndpoint[] inventory) =>
                    RuntimeOps.VerifyEndpoint(policy, 7, state, pinned, inventory);
                Verify(new[] { e }, active);
                foreach (var mismatch in new[] { Endpoint("Other", state: state), Endpoint(x: "X2", state: state),
                    Endpoint(address: "", state: state), Endpoint(id: 11, state: state), Endpoint(article: "Wrong", state: state),
                    Endpoint(state: "Booting"), Endpoint(address: "192.0.2.9", state: state) })
                    Reject<InvalidOperationException>(() => Verify(new[] { mismatch }, active));
                Reject<InvalidOperationException>(() => Verify(Array.Empty<SimEndpoint>(), active));
                Reject<InvalidOperationException>(() => Verify(new[] { e, e }, active));
                Reject<InvalidOperationException>(() => Verify(new[] { e }, active.Concat(new[] { Endpoint("Other", id: 9) }).ToArray()));
            }
            foreach (var kind in new[] { BindingKind.Physical, BindingKind.TcpIp, BindingKind.Softbus })
            {
                var other = new Policy();
                other.SetPlcs(new[] { new PlcInfo("Other", model) { Kind = kind } }, "Other");
                Reject<UnauthorizedAccessException>(() => RuntimeOps.RequireBinding(other));
            }
            foreach (var pair in new[] { ("sim-run", "Stop", "Run"), ("sim-stop", "Run", "Stop"),
                ("sim-power-on", "Off", "Run"), ("sim-power-on", "Off", "Stop"), ("sim-power-off", "Run", "Off") })
            {
                var plan = Parse(pair.Item1);
                int writes = 0;
                var log = new List<string>();
                void Change(string observed, string after) => plan.ChangeState(pair.Item2,
                    () => observed, () => writes++, () => after, log.Add);
                Reject<InvalidOperationException>(() => Change("Startup", pair.Item3));
                Reject<InvalidOperationException>(() => plan.ChangeState("Booting", () => "Booting", () => writes++, () => pair.Item3, log.Add));
                Reject<UnauthorizedAccessException>(() => plan.ChangeState(pair.Item2, () => throw new UnauthorizedAccessException(),
                    () => writes++, () => pair.Item3, log.Add));
                Check(writes == 0, "runtime guard before call");
                Change(pair.Item2, pair.Item3);
                Check(writes == 1 && log.Last().Contains("Observed=" + pair.Item3), "observed runtime state");
                Reject<InvalidOperationException>(() => Change(pair.Item2, "Startup"));
                Check(writes == 2, "runtime no retry on state mismatch");
            }

            foreach (var valid in new[] { ("Bool", "Bool", "true"), ("SInt", "Int8", "-128"), ("Int", "Int16", "-32768"),
                ("DInt", "Int32", "-2147483648"), ("LInt", "Int64", "-9223372036854775808"),
                ("USInt", "UInt8", "255"), ("UInt", "UInt16", "65535"), ("UDInt", "UInt32", "4294967295"),
                ("ULInt", "UInt64", "18446744073709551615"), ("Real", "Float", "1.25"), ("LReal", "Double", "-1.25"),
                ("Byte", "UInt8", "39"), ("Word", "UInt16", "300"), ("DWord", "UInt32", "4099"), ("LWord", "UInt64", "0") })
            {
                var plan = Parse("sim-write", "Sample", valid.Item1, valid.Item3);
                Check(RuntimeOps.Scalar(valid.Item1, valid.Item2) == valid.Item2 &&
                    RuntimeOps.Format(plan.Value).ToLowerInvariant() == valid.Item3, "runtime scalar " + valid.Item1);
                int writes = 0;
                var log = new List<string>();
                void Submit(string type, string primitive, object value, Action pin) =>
                    plan.WriteOnce(type, primitive, pin, () => writes++, () => value, log.Add);
                Reject<InvalidDataException>(() => Submit("Unknown", valid.Item2, plan.Value, () => { }));
                Reject<InvalidDataException>(() => Submit(valid.Item1, "Unknown", plan.Value, () => { }));
                Reject<UnauthorizedAccessException>(() => Submit(valid.Item1, valid.Item2, plan.Value, () => throw new UnauthorizedAccessException()));
                Check(writes == 0, "runtime write requires matching type and authorization");
                Submit(valid.Item1, valid.Item2, plan.Value, () => { });
                Check(writes == 1 && log.Last() == "Stage=WriteVerified", "runtime single write verified");
                Reject<InvalidOperationException>(() => Submit(valid.Item1, valid.Item2, null, () => { }));
                Check(writes == 2, "mismatched readback never retries");
            }
            foreach (var invalid in new[] { ("Bool", "1"), ("Time", "20"), ("Byte", "-1"), ("Word", "65536"),
                ("SInt", "128"), ("Int", "32768"), ("UInt", "-2"), ("DInt", "2.2"), ("LInt", "9223372036854775808"),
                ("Real", "NaN"), ("Real", "1e900"), ("LReal", "-Infinity"), ("LReal", "2,3"), ("DWord", "16#FF") })
                Reject<ArgumentException>(() => Parse("sim-write", sym, invalid.Item1, invalid.Item2));
        }
    }
}
