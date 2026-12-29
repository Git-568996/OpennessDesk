using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Json = System.Collections.Generic.Dictionary<string, object>;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        // Exercise the business layer in isolation. All replies are synthetic.
        internal static void CheckWebOps()
        {
            WebOps Plan(string command, params string[] args) => WebOps.Parse(command, args);
            foreach (string name in new[] { "web-status", "web-run", "web-stop", "web-browse", "web-diagnostics" })
                Check(WebOps.Handles(name) && Plan(name).Summary.Contains(name), "web action " + name);
            foreach (string name in new[] { null, "", "web-force", "web-call", "PlcProgram.Write",
                "web-login", "web-logout", "web-reset", "sim-status", "web-READ" })
            {
                Check(!WebOps.Handles(name), "unhandled web action");
                Reject<ArgumentException>(() => Plan(name));
            }
            foreach (string spec in new[] { "web-read", "web-read A B", "web-run Other", "web-stop --force",
                "web-status --plc B", "web-browse A B", "web-write A Bool", "web-write A Bool true extra",
                "web-watch Count 0 10", "web-watch Count 20 0", "web-watch Count 1001 1", "web-watch Count 3 30001",
                "web-watch Count 1 60001", "web-diagnostics -1", "web-diagnostics 101", "web-diagnostics 2 en_US",
                "web-diagnostics 0 zh-CN extra" })
                Reject<ArgumentException>(() => Plan(spec.Split(' ')[0], spec.Split(' ').Skip(1).ToArray()));
            foreach (var name in new[] { null, "", "*", ".A", "Db.", " A", "A\t", "A\u202eB", "Db.Name*",
                "Db..A", "Db[2]", "Db.Name[3]", "Db\".A", "Db.\"A\"", "%MW8", "#tmp", "host:443", new string('A', 513) })
                Reject<ArgumentException>(() => Plan("web-read", name));
            foreach (var invalid in new[] { ("Bool", "0"), ("Bool", "null"), ("Byte", "256"), ("LWord", "-1"),
                ("SInt", "-129"), ("Int", "32768"), ("DInt", "1.5"), ("UDInt", "-1"),
                ("ULInt", "18446744073709551616"), ("LInt", "9223372036854775808"), ("LReal", "NaN"),
                ("LReal", "1e999"), ("Real", "1e-100"), ("Real", "1e50"), ("Real", "1,25"),
                ("Word", "16#FFFF"), ("String", "hello"), ("unknown", "1") })
                Reject<ArgumentException>(() => Plan("web-write", "Input", invalid.Item1, invalid.Item2));

            var original = Console.Out;
            using (var output = new StringWriter())
            {
                Console.SetOut(output);
                try { CheckWebReplies(output); }
                finally { Console.SetOut(original); }
            }
        }

        private static void CheckWebReplies(StringWriter output)
        {
            var json = new JavaScriptSerializer();
            var log = new List<string>();
            const string mode = "Plc.ReadOperatingMode", change = "Plc.RequestChangeOperatingMode",
                browse = "PlcProgram.Browse", read = "PlcProgram.Read", write = "PlcProgram.Write";
            const string path = "Example.Count", wire = "\"Example\".Count", tag = "TestTag";
            WebOps Plan(string cmd, params string[] args) => WebOps.Parse(cmd, args);
            void Script(WebOps plan, params (string Name, object Result)[] script)
            {
                int index = 0;
                plan.Execute((method, args) => {
                    Check(script[index].Name == method, "web RPC order " + method);
                    if (method == mode) Check(args == null, "read mode has no parameters");
                    if (method == change)
                        Check(((Json)args).Count == 1 && (string)((Json)args)["mode"] ==
                            (plan.Summary.Contains("web-run") ? "run" : "stop"), "mode request");
                    return script[index++].Result;
                }, () => { }, log.Add);
                Check(index == script.Length, "web exact RPC count");
            }
            foreach (string status in new[] { "run", "stop", "startup", "hold", "unknown" })
                Script(Plan("web-status"), (mode, status));
            Script(Plan("web-run"), (mode, "run"));
            Script(Plan("web-stop"), (mode, "stop"));
            Script(Plan("web-run"), (mode, "stop"), (change, true), (mode, "startup"), (mode, "run"));
            Script(Plan("web-stop"), (mode, "run"), (change, true), (mode, "stop"));
            Check(log.Contains("Observed=stop") && log.Contains("Observed=run"), "mode readback");
            Reject<InvalidDataException>(() => Script(Plan("web-status"), (mode, "RUN")));
            Reject<InvalidOperationException>(() => Script(Plan("web-run"), (mode, "unknown")));
            Reject<InvalidOperationException>(() => Script(Plan("web-run"), (mode, "stop"), (change, "true")));
            Reject<InvalidOperationException>(() => Script(Plan("web-stop"), (mode, "run"), (change, true), (mode, "hold")));
            int mutations = 0;
            bool revoked = false;
            Reject<UnauthorizedAccessException>(() => Plan("web-run").Execute((method, args) => {
                if (method == mode) return "stop";
                ++mutations; return true;
            }, () => { if (revoked) throw new UnauthorizedAccessException(); }, line => revoked = line.Contains("Pending")));
            Check(mutations == 0, "guard before mode change");

            Json Db(string t = "int", string name = "Count", int db = 5) =>
                new Json { ["name"] = name, ["db_number"] = db, ["datatype"] = t };
            object[] Single(Json meta) => new object[] { meta };
            var root = new Json { ["name"] = "Example", ["db_number"] = 5, ["datatype"] = "datablock", ["has_children"] = true };
            var global = new Json { ["name"] = tag, ["area"] = "M", ["address"] = "%MW12", ["datatype"] = "word" };
            Plan("web-browse").Execute((method, args) => {
                Check(method == browse && ((Json)args).Count == 1 && Equals(((Json)args)["mode"], "children"),
                    "web root browse");
                return new object[] { root, global };
            }, () => { }, log.Add);
            Plan("web-browse", "Example").Execute((method, args) => {
                Check(method == browse && Equals(((Json)args)["mode"], "children") &&
                    Equals(((Json)args)["var"], "\"Example\""), "web children");
                return Single(Db());
            }, () => { }, log.Add);
            Check(output.ToString().Contains("Name=Count Type=int DB=5") && output.ToString().Contains("Name=TestTag"),
                "web browse metadata");
            Script(Plan("web-watch", path, "2", "1"), (browse, Single(Db())), (read, 3), (browse, Single(Db())), (read, 4));
            Check(output.ToString().Contains("Sample=2") && output.ToString().Contains("Value=4"), "watch fresh samples");
            Script(Plan("web-read", tag), (browse, Single(global)), (read, 6));
            Script(Plan("web-write", tag, "Word", "19"), (browse, Single(global)), (read, 6), (browse, Single(global)),
                (write, true), (browse, Single(global)), (read, 19));
            var readOnly = Db();
            readOnly.Add("read_only", true);
            Script(Plan("web-read", path), (browse, Single(readOnly)), (read, 1));
            foreach (object invalid in new object[] { null, Db(), Array.Empty<object>(), new object[] { Db(), Db() },
                Single(Db(name: "count")), Single(Db(db: 0)), Single(Db("unsupported")), Single(Db("word")),
                Single(readOnly), Single(global) })
                Reject<InvalidDataException>(() => Script(Plan("web-write", path, "Int", "2"), (browse, invalid)));
            foreach (var key in new[] { "has_children", "read_only", "array_dimensions", "block_type" })
            {
                var row = Db();
                row.Add(key, key == "has_children");
                Reject<InvalidDataException>(() => Script(Plan("web-read", path), (browse, Single(row))));
            }
            foreach (object bad in new object[] { null, "2", 42.5m, true, 32768, new object[] { 0, 1 } })
                Reject<InvalidDataException>(() => Script(Plan("web-read", path), (browse, Single(Db())), (read, bad)));
            Reject<InvalidDataException>(() => Script(Plan("web-read", path), (browse, Single(Db("lint"))), (read, 17)));
            Reject<InvalidDataException>(() => Script(Plan("web-write", path, "Int", "2"), (browse, Single(Db())), (read, 1),
                (browse, Single(Db(db: 7)))));

            foreach (var sample in new[] { ("Bool", "false", "false"), ("Byte", "255", "255"), ("SInt", "-128", "-128"),
                ("Int", "-32768", "-32768"), ("DInt", "-2147483648", "-2147483648"),
                ("LInt", "-9223372036854775808", "\"-9223372036854775808\""), ("USInt", "255", "255"),
                ("UInt", "65535", "65535"), ("UDInt", "4294967295", "4294967295"),
                ("ULInt", "18446744073709551615", "\"18446744073709551615\""), ("Word", "65535", "65535"),
                ("DWord", "4294967295", "4294967295"), ("LWord", "12345", "\"12345\""),
                ("Real", "1.25", "1.25"), ("LReal", "-0.125", "-0.125") })
            {
                var plan = Plan("web-write", wire, sample.Item1, sample.Item2);
                int n = 0;
                log.Clear();
                plan.Execute((method, args) => {
                    var p = (Json)args;
                    Check(Equals(p["var"], wire) && Equals(p["mode"], method == browse ? "var" : "simple"),
                        "exact symbol and request mode");
                    if (method == browse) return Single(Db(sample.Item1.ToLowerInvariant()));
                    if (method == read) return json.DeserializeObject(sample.Item3);
                    Check(method == write && p.Count == 3 && json.Serialize(p["value"]) == sample.Item3, "wire scalar " + sample.Item1);
                    ++n;
                    return true;
                }, () => { }, log.Add);
                Check(n == 1 && log.Last().Contains("Verified"), "one write and verified response");
            }
            var set = Plan("web-write", path, "Int", "3141");
            Check(set.ConfirmationValue.Contains("3141") && !set.Summary.Contains("3141"), "no value in audit summary");
            foreach (string fault in new[] { "timeout", "echo", "response", "readback", "replaced", "revoked", "audit" })
            {
                int calls = 0;
                bool pending = false;
                log.Clear();
                void Run() => set.Execute((method, args) => {
                    if (method == browse) return Single(Db(db: calls == 1 && fault == "replaced" ? 7 : 5));
                    if (method == read) return calls > 0 && fault != "readback" ? 3141 : 0;
                    ++calls;
                    if (fault == "timeout") throw new TimeoutException("3141");
                    if (fault == "echo") return "true";
                    return fault != "response";
                }, () => { if (pending && fault == "revoked") throw new UnauthorizedAccessException(); }, line => {
                    log.Add(line);
                    if (line.Contains("Pending")) pending = true;
                    if (fault == "audit") throw new IOException();
                });
                if (fault == "revoked") Reject<UnauthorizedAccessException>(Run);
                else if (fault == "audit") Reject<IOException>(Run);
                else
                {
                    try { Run(); throw new Exception("web write unexpectedly verified"); }
                    catch (InvalidOperationException e)
                    {
                        Check(!e.ToString().Contains("3141") && e.Message.Contains("勿自动重试"), "uncertain result sanitized");
                    }
                }
                Check(calls == (fault == "revoked" || fault == "audit" ? 0 : 1) &&
                    log.All(s => !s.Contains("3141") && !s.Contains("Verified")), "no duplicated or unverified write");
            }

            var diagnostic = new Json { ["count_current"] = 2, ["count_max"] = 10,
                ["last_modified"] = "2020-01-01T00:00:00.000000100Z" };
            const string query = "DiagnosticBuffer.Browse";
            Script(Plan("web-diagnostics", "0"), (query, diagnostic));
            diagnostic.Add("language", "en-US");
            diagnostic.Add("entries", Single(new Json { ["status"] = "incoming", ["short_text"] = "Test\nEvent",
                ["timestamp"] = diagnostic["last_modified"], ["event"] = new Json { ["textlist_id"] = 7, ["text_id"] = 9 } }));
            Plan("web-diagnostics", "1", "en-US").Execute((method, args) => {
                var p = (Json)args;
                Check(method == query && Equals(p["language"], "en-US") && Equals(p["count"], 1) &&
                    Equals(((Json)p["filters"])["mode"], "include"), "diagnostic parameters");
                return diagnostic;
            }, () => { }, log.Add);
            Check(output.ToString().Contains("Status=incoming TextListId=7 TextId=9 ShortText=Test%0AEvent"),
                "diagnostic text cannot inject rows");
            Reject<InvalidDataException>(() => Script(Plan("web-diagnostics", "0"), (query, diagnostic)));
        }
    }
}
