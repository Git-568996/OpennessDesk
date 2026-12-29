using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Json = System.Collections.Generic.Dictionary<string, object>;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        private static void CheckWebApi()
        {
            // Fixed, synthetic endpoint. Never open a network socket or a real project.
            var p = new Policy { Project = @"C:\Fixtures\Desk.ap21" };
            p.SetPlcs(new[] { new PlcInfo("Bench", "Synthetic") { IP = "192.0.2.19",
                Adapter = "Lab", Mac = "02:00:00:00:00:19" } }, "Bench");
            byte[] leaf = Encoding.ASCII.GetBytes("test certificate");
            string pin;
            using (var hash = SHA256.Create()) pin = BitConverter.ToString(hash.ComputeHash(leaf)).Replace("-", "");
            var now = DateTime.UtcNow;
            bool Valid(string expected, byte[] der, DateTime at) =>
                WebTransport.Pinned(expected, der, now.AddDays(-1), now.AddDays(1), at);
            Check(Valid(pin, leaf, now) && !Valid(pin, leaf.Reverse().ToArray(), now) &&
                !Valid(new string('0', 64), leaf, now) && !Valid(pin, null, now) && !Valid(pin, new byte[0], now) &&
                !Valid(pin, leaf, now.AddDays(-2)) && !Valid(pin, leaf, now.AddDays(2)), "pin must match one valid leaf");
            WebTransport.Route Route(string name = "Lab", string host = "192.0.2.10", string id = "A", int index = 7) =>
                new WebTransport.Route(id, name, name, index, IPAddress.Parse(host), IPAddress.Parse("255.255.255.0"));
            var route = Route();
            var ip = IPAddress.Parse(p.IP);
            WebTransport.Route Resolve(params WebTransport.Route[] list) =>
                WebTransport.Select(list, p.Adapter, p.Kind, ip, 7, route);
            Check(Resolve(route, Route("Other", "192.0.2.5", "X", 6)) == route, "pin selected Windows interface");
            Reject<InvalidDataException>(() => Resolve());
            Reject<InvalidDataException>(() => Resolve(route, Route(host: "192.0.2.11")));
            Reject<InvalidDataException>(() => Resolve(Route("Other")));
            Reject<InvalidDataException>(() => Resolve(Route(host: p.IP)));
            Reject<InvalidDataException>(() => Resolve(Route(host: "198.51.100.7")));
            Reject<InvalidDataException>(() => Resolve(Route(id: "B")));
            Reject<InvalidDataException>(() => Resolve(Route(index: 8)));
            Reject<InvalidDataException>(() => Resolve(Route(host: "192.0.2.21")));
            var sim = Route(NetworkCard.VirtualEthernet);
            Check(WebTransport.Select(new[] { sim }, sim.Name, BindingKind.TcpIp, ip, 7, null) == sim,
                "explicit virtual route");
            Reject<InvalidDataException>(() => WebTransport.Select(new[] { sim }, sim.Name, BindingKind.Physical, ip, 7, null));
            Reject<InvalidDataException>(() => WebTransport.Select(new[] { route }, p.Adapter, BindingKind.TcpIp, ip, 7, null));
            Reject<InvalidDataException>(() => WebTransport.Select(new[] { route }, p.Adapter, BindingKind.Softbus, ip, 7, null));
            Reject<InvalidDataException>(() => WebTransport.Select(new[] { route }, p.Adapter, p.Kind, ip, 12, null));
            Check(WebTransport.ReadBody(new MemoryStream(leaf), -1).SequenceEqual(leaf), "chunked response");
            Reject<InvalidDataException>(() => WebTransport.ReadBody(new MemoryStream(leaf), leaf.Length + 1));
            Reject<InvalidDataException>(() => WebTransport.ReadBody(new MemoryStream(leaf), WebApi.MaxResponseBytes + 1));
            Reject<InvalidDataException>(() => WebTransport.ReadBody(new MemoryStream(new byte[WebApi.MaxResponseBytes + 1]), -1));

            const string account = "MockUser", password = "sample-not-a-secret", session = "MockSession==";
            p.WebBlob = WebCredential.Seal(p, account, password, pin);
            var credentials = WebCredential.Open(p);
            var json = new JavaScriptSerializer();
            byte[] Encode(object row) => Encoding.UTF8.GetBytes(json.Serialize(new[] { row }));
            byte[] Result(int id, object result) => Encode(new { id, result, jsonrpc = "2.0" });
            var audit = new List<string>();
            var calls = new List<string>();
            var buffers = new List<byte[]>();
            int checksMade = 0;
            bool failLogout = false;
            Func<int, byte[]> login = id => Result(id, new { token = session });
            Func<int, byte[]> operation = id => Result(id, "run");
            byte[] Transport(byte[] body, string token, bool logout)
            {
                buffers.Add(body);
                var batch = (object[])json.DeserializeObject(Encoding.UTF8.GetString(body));
                var row = (Json)batch.Single();
                string method = (string)row["method"];
                int id = (int)row["id"];
                calls.Add(method);
                Check(id == calls.Count && (string)row["jsonrpc"] == "2.0" && logout == (method == "Api.Logout"),
                    "monotonic JSON-RPC ID and logout boundary");
                byte[] response;
                if (method == "Api.Login")
                {
                    var auth = (Json)row["params"];
                    Check(token == null && id == 1 && auth.Count == 2 && (string)auth["user"] == account &&
                        (string)auth["password"] == password, "only login receives account credentials");
                    response = login(id);
                }
                else
                {
                    Check(token == session && !Encoding.UTF8.GetString(body).Contains(password), "session header only");
                    if (logout && failLogout) throw new IOException();
                    response = logout ? Result(id, true) : operation(id);
                }
                buffers.Add(response);
                return response;
            }
            WebApi Create(Action check = null)
            {
                audit.Clear();
                calls.Clear();
                buffers.Clear();
                return new WebApi(Transport, check ?? (() => { checksMade++; }));
            }
            void Status(Func<string, object, object> call) => Check((string)call("Plc.ReadOperatingMode", null) == "run", "status");
            var api = Create();
            api.Run(credentials, Status, audit.Add);
            Check(calls.SequenceEqual(new[] { "Api.Login", "Plc.ReadOperatingMode", "Api.Logout" }) && checksMade == 2,
                "one login and logout per invocation");
            Check(buffers.All(b => b.All(v => v == 0)) && !audit.Any(a => a.Contains(account) || a.Contains(password) ||
                a.Contains(session)), "clear wire buffers and avoid credential audit");
            Reject<InvalidOperationException>(() => api.Run(credentials, Status, audit.Add));
            var invalid = Create();
            Reject<UnauthorizedAccessException>(() => invalid.Run(credentials, call => call("Api.Login", null), audit.Add));
            Check(calls.SequenceEqual(new[] { "Api.Login", "Api.Logout" }), "no arbitrary RPC");
            int stage = 0;
            var revoked = Create(() => { if (++stage == 2) throw new UnauthorizedAccessException(); });
            Reject<UnauthorizedAccessException>(() => revoked.Run(credentials, Status, audit.Add));
            Check(calls.SequenceEqual(new[] { "Api.Login", "Api.Logout" }), "cleanup after revocation, no operation");
            failLogout = true;
            Create().Run(credentials, Status, audit.Add);
            Check(audit.Last().Contains("LogoutUnverified") && calls.Count == 3, "no repeat after failed logout");
            operation = id => throw new TimeoutException();
            Reject<TimeoutException>(() => Create().Run(credentials, call => call("PlcProgram.Write", new { value = 1 }), audit.Add));
            Check(calls.Count == 3 && calls.Count(c => c == "PlcProgram.Write") == 1, "uncertain write submitted once");
            failLogout = false;
            foreach (var reply in new Func<int, byte[]>[] {
                id => Result(id + 1, "run"), id => new byte[0], id => new byte[] { 0xff },
                id => Encoding.UTF8.GetBytes("[]"), id => Encoding.UTF8.GetBytes("[{},{}]"),
                id => Encode(new { jsonrpc = "1.0", id, result = "run" }),
                id => Encode(new { jsonrpc = "2.0", id }),
                id => Encode(new { jsonrpc = "2.0", id, result = "run", error = new { code = -1 } }) })
            {
                operation = reply;
                Reject<InvalidDataException>(() => Create().Run(credentials, Status, audit.Add));
                Check(calls.Last() == "Api.Logout", "malformed response never skips logout");
            }
            operation = id => Encode(new { jsonrpc = "2.0", id, error = new { code = -32602, message = password } });
            try { Create().Run(credentials, Status, audit.Add); throw new Exception("missing RPC error"); }
            catch (InvalidOperationException e)
            {
                Check(!e.Message.Contains(password) && e.Message.Contains("-32602"), "only numeric error is forwarded");
            }
            var run = WebOps.Parse("web-run", Array.Empty<string>());
            operation = id => id == 2 ? Result(id, "stop") :
                Encode(new { jsonrpc = "2.0", id, error = new { code = 17, message = password } });
            try
            {
                Create().Run(credentials, call => run.Execute(call, () => {}, audit.Add), audit.Add);
                throw new Exception("missing change-mode error");
            }
            catch (InvalidOperationException e)
            {
                Check(e.Message.Contains("Code=17") && !e.Message.Contains(password) &&
                    calls.SequenceEqual(new[] { "Api.Login", "Plc.ReadOperatingMode", "Plc.RequestChangeOperatingMode", "Api.Logout" }),
                    "request once, keep safe error code and logout");
            }
            foreach (string bad in new[] { "", "x\r\nHeader: y", "ab c", new string('z', 4097) })
            {
                login = id => Result(id, new { token = bad });
                Reject<InvalidDataException>(() => Create().Run(credentials, Status, audit.Add));
                Check(calls.SequenceEqual(new[] { "Api.Login" }), "invalid session cannot submit");
            }
        }
    }
}
