using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace OpennessDesk
{
    // One session per CLI command. Only WebOps can choose application methods.
    // The wire delegate is replaced with an in-memory stub in both test suites.
    internal sealed class WebApi
    {
        internal sealed class RemoteError : InvalidOperationException
        {
            internal RemoteError(string method, int code)
                : base("Web API " + method + " 返回错误 Code=" + code.ToString(CultureInfo.InvariantCulture) +
                    "。请核对 CPU 服务、账户权限和参数。") { }
        }

        internal const int MaxResponseBytes = 4 * 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly string[] Methods = {
            "Plc.ReadOperatingMode", "Plc.RequestChangeOperatingMode", "PlcProgram.Browse",
            "PlcProgram.Read", "PlcProgram.Write", "DiagnosticBuffer.Browse"
        };
        private readonly JavaScriptSerializer json = new JavaScriptSerializer {
            MaxJsonLength = MaxResponseBytes, RecursionLimit = 48
        };
        private readonly Func<byte[], string, bool, byte[]> exchange;
        private readonly Action guard;
        private string token;
        private int serial;

        internal WebApi(Func<byte[], string, bool, byte[]> exchange, Action guard)
        {
            this.exchange = exchange;
            this.guard = guard;
        }

        internal static void Execute(Request request, Policy policy, Action guard)
        {
            if (request.Web == null || request.PlcName != policy.PlcName || !request.Field || request.Download ||
                !policy.HasTarget || policy.Kind == BindingKind.Softbus)
                throw new UnauthorizedAccessException("Web API 目标与已核对的请求不符。");
            guard();
            var credential = WebCredential.Open(policy);
            var wire = new WebTransport(policy, credential.Fingerprint, guard);
            void Report(string text)
            {
                Paths.Log(request.Command, text);
                Console.WriteLine(text);
            }
            var api = new WebApi(wire.Post, guard);
            api.Run(credential, call => request.Web.Execute(call, guard, Report), Report);
        }

        internal void Run(WebCredential credentials, Action<Func<string, object, object>> perform, Action<string> report)
        {
            if (serial != 0) throw new InvalidOperationException("Web 会话不能复用。");
            guard();
            var data = Send("Api.Login", new { user = credentials.User, password = credentials.Password })
                as Dictionary<string, object>;
            if (data == null || !data.TryGetValue("token", out object value) || !(value is string auth) ||
                auth.Length == 0 || auth.Length > 4096 || auth.Any(c => c < 33 || c > 126))
                throw new InvalidDataException("Web API 未返回有效会话令牌。");
            token = auth;
            bool closed = false;
            try
            {
                report("WebSession=Authenticated");
                perform(Call);
            }
            finally
            {
                // Best-effort cleanup of the same pinned session only, including
                // after a grant expires. Never mask an operation error or repeat a write.
                try { closed = Send("Api.Logout", null) is bool result && result; }
                catch (Exception) { }
                finally { token = null; }
                if (!closed)
                {
                    const string warning = "WebSession=LogoutUnverified  无法核实会话注销。请核对结果，勿自动重试。";
                    try { report(warning); } catch (Exception) { Console.Error.WriteLine(warning); }
                }
            }
            if (closed) report("WebSession=LogoutAcknowledged");
        }

        private object Call(string method, object parameters)
        {
            if (token == null || !Methods.Contains(method))
                throw new UnauthorizedAccessException("该方法不属于本次 Web API 会话。");
            guard();
            return Send(method, parameters);
        }

        private object Send(string method, object parameters)
        {
            int id = checked(++serial);
            var rpc = new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id }, { "method", method } };
            if (parameters != null) rpc.Add("params", parameters);
            var body = Utf8.GetBytes(json.Serialize(new[] { rpc }));
            byte[] reply = null;
            try
            {
                reply = exchange(body, token, method == "Api.Logout");
                if (reply == null || reply.Length == 0 || reply.Length > MaxResponseBytes) throw InvalidResponse(method);
                object response;
                try { response = json.DeserializeObject(Utf8.GetString(reply)); }
                catch (Exception) { throw InvalidResponse(method); }
                // One-element batches are used for every call, including login/logout.
                var list = response as object[];
                if (list == null || list.Length != 1 || !(list[0] is Dictionary<string, object> row) ||
                    !row.TryGetValue("jsonrpc", out object version) || !Equals(version, "2.0") ||
                    !row.TryGetValue("id", out object responseId) || !Equals(responseId, id))
                    throw InvalidResponse(method);
                bool success = row.TryGetValue("result", out object result);
                if (row.TryGetValue("error", out object error))
                {
                    if (success || !(error is Dictionary<string, object> fields) ||
                        !fields.TryGetValue("code", out object code) || !(code is int number))
                        throw InvalidResponse(method);
                    // Never forward unaudited server messages, response bodies, usernames,
                    // token values, or the request (which may contain credentials).
                    throw new RemoteError(method, number);
                }
                if (!success) throw InvalidResponse(method);
                return result;
            }
            finally
            {
                Array.Clear(body, 0, body.Length);
                if (reply != null) Array.Clear(reply, 0, reply.Length);
            }
        }

        private static InvalidDataException InvalidResponse(string method) =>
            new InvalidDataException("Web API " + method + " 的 JSON-RPC 响应格式、数量或请求编号不符。");
    }
}
