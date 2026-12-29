using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Cache;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace OpennessDesk
{
    // Dedicated PLC HTTPS client. The command line cannot supply an URL, port,
    // network interface, certificate, authentication token or custom header.
    internal sealed class WebTransport
    {
        private readonly IPAddress destination;
        private readonly string adapter, pin;
        private readonly BindingKind kind;
        private readonly Action guard;
        private readonly Route route;

        internal WebTransport(Policy policy, string fingerprint, Action guard)
        {
            policy.Validate();
            if (!policy.HasTarget || policy.Kind == BindingKind.Softbus)
                throw new InvalidDataException("Web API 需要完整的网卡、IP 和 MAC 绑定。");
            destination = IPAddress.Parse(policy.IP);
            adapter = policy.Adapter;
            kind = policy.Kind;
            pin = fingerprint;
            this.guard = guard;
            route = Resolve();
        }

        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint GetBestInterface(uint destinationAddress, out uint bestInterfaceIndex);

        internal sealed class Route
        {
            internal readonly string Id, Name, Description;
            internal readonly int Index;
            internal readonly IPAddress Address, Mask;
            internal Route(string id, string name, string description, int index, IPAddress address, IPAddress mask)
            {
                Id = id;
                Name = name;
                Description = description;
                Index = index;
                Address = address;
                Mask = mask;
            }

            internal bool Reaches(IPAddress target)
            {
                var remote = target.GetAddressBytes();
                var local = Address.GetAddressBytes();
                var mask = Mask?.GetAddressBytes();
                if (local.Length != 4 || remote.Length != 4 || mask == null || mask.Length != 4 ||
                    Address.Equals(target) || mask.All(b => b == 0) || IPAddress.IsLoopback(Address)) return false;
                for (int i = 0; i < 4; i++)
                    if ((local[i] & mask[i]) != (remote[i] & mask[i])) return false;
                return true;
            }
        }

        // TIA interface numbers are not Windows IP interface indexes. Prove
        // the Windows route and tie its source address to the saved NIC too.
        internal static Route Select(IEnumerable<Route> candidates, string adapter, BindingKind kind,
            IPAddress destination, uint best, Route prior)
        {
            var rows = candidates.ToArray();
            var found = rows.Where(r => (r.Name == adapter || r.Description == adapter) &&
                r.Reaches(destination)).ToArray();
            if (kind == BindingKind.Softbus || !new NetworkCard(adapter, 1).Supports(kind) ||
                found.Length != 1 || found[0].Index != best || best == 0 || rows.Any(r => r.Address.Equals(destination)))
                throw new InvalidDataException("Windows 路由、同网段本机地址与已绑定网卡无法唯一匹配。未发送 Web API 请求。");
            var match = found[0];
            bool virtualNic = match.Description == NetworkCard.VirtualEthernet;
            if (virtualNic != (kind == BindingKind.TcpIp) ||
                (prior != null && (match.Id != prior.Id || match.Index != prior.Index ||
                 !match.Address.Equals(prior.Address) || !match.Mask.Equals(prior.Mask))))
                throw new InvalidDataException("网卡类型、接口或源地址已改变，停止访问 Web API。");
            return match;
        }

        private Route Resolve()
        {
            if (GetBestInterface(BitConverter.ToUInt32(destination.GetAddressBytes(), 0), out uint best) != 0)
                throw new InvalidDataException("Windows 未找到目标 IP 路由。");
            var candidates = new List<Route>();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || !nic.Supports(NetworkInterfaceComponent.IPv4)) continue;
                var props = nic.GetIPProperties();
                int index = props.GetIPv4Properties().Index;
                foreach (var entry in props.UnicastAddresses)
                    if (entry.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                        candidates.Add(new Route(nic.Id, nic.Name, nic.Description, index, entry.Address, entry.IPv4Mask));
            }
            return Select(candidates, adapter, kind, destination, best, route);
        }

        // The operator explicitly binds a verified leaf certificate, including
        // installations using a PLC-generated self-signed certificate.
        internal static bool Pinned(string pin, byte[] der, DateTime from, DateTime until, DateTime now)
        {
            if (der == null || der.Length == 0 || now < from || now > until) return false;
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(der)).Replace("-", "") == pin;
        }

        private static bool CheckCertificate(X509Certificate certificate, SslPolicyErrors errors, string pin)
        {
            if (certificate == null || (errors & SslPolicyErrors.RemoteCertificateNotAvailable) != 0) return false;
            using (var leaf = new X509Certificate2(certificate))
            {
                foreach (var eku in leaf.Extensions.OfType<X509EnhancedKeyUsageExtension>())
                    if (!eku.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == "1.3.6.1.5.5.7.3.1")) return false;
                return Pinned(pin, leaf.RawData, leaf.NotBefore.ToUniversalTime(),
                    leaf.NotAfter.ToUniversalTime(), DateTime.UtcNow);
            }
        }

        internal static byte[] ReadBody(Stream source, long length)
        {
            if (source == null || length == 0 || length > WebApi.MaxResponseBytes)
                throw new InvalidDataException("Web API 响应缺失或过大。");
            var buf = new byte[8192];
            using (var result = new MemoryStream())
            {
                try
                {
                    int n;
                    while ((n = source.Read(buf, 0, buf.Length)) != 0)
                    {
                        if (result.Length + n > WebApi.MaxResponseBytes) throw new InvalidDataException("Web API 响应过大。");
                        result.Write(buf, 0, n);
                    }
                    if (length >= 0 && result.Length != length) throw new InvalidDataException("Web API 响应被截断。");
                    return result.ToArray();
                }
                finally
                {
                    Array.Clear(buf, 0, buf.Length);
                    Array.Clear(result.GetBuffer(), 0, (int)result.Length);
                }
            }
        }

        internal byte[] Post(byte[] body, string token, bool logout)
        {
            Resolve();
            return SendPinned(new IPEndPoint(destination, 443), route.Address, pin, body, token, logout ? null : guard);
        }

        internal static byte[] SendPinned(IPEndPoint target, IPAddress source, string pin, byte[] body,
            string token, Action beforeSend)
        {
            if (target.Port != 443 && !(IPAddress.IsLoopback(target.Address) && IPAddress.IsLoopback(source)))
                throw new InvalidDataException("PLC Web API 只接受固定 HTTPS 端口。");
            var endpoint = new UriBuilder("https", target.Address.ToString(), target.Port, "/api/jsonrpc").Uri;
            var req = WebRequest.CreateHttp(endpoint);
            req.Method = "POST";
            req.Proxy = null;
            req.AllowAutoRedirect = false;
            req.AllowWriteStreamBuffering = false;
            req.UseDefaultCredentials = false;
            req.KeepAlive = false;
            req.Pipelined = false;
            req.Timeout = 10000;
            req.ReadWriteTimeout = 10000;
            req.CachePolicy = new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
            req.ContentType = "application/json";
            req.Accept = "application/json";
            req.ContentLength = body.Length;
            if (token != null) req.Headers["X-Auth-Token"] = token;
            bool trusted = false, bound = false;
            req.ServerCertificateValidationCallback = (sender, cert, chain, errors) =>
                trusted = CheckCertificate(cert, errors, pin);
            req.ConnectionGroupName = Guid.NewGuid().ToString("N");
            var service = req.ServicePoint;
            var original = service.BindIPEndPointDelegate;
            bool expect = service.Expect100Continue;
            service.Expect100Continue = false;
            service.BindIPEndPointDelegate = (point, remote, retry) => {
                if (retry != 0 || !target.Equals(remote))
                    throw new InvalidOperationException("Web API 连接目标变化或绑定失败。");
                bound = true;
                return new IPEndPoint(source, 0);
            };
            try
            {
                using (var output = req.GetRequestStream())
                {
                    if (!trusted || !bound)
                        throw new InvalidDataException("未确认服务器证书或本机网卡。");
                    beforeSend?.Invoke();
                    output.Write(body, 0, body.Length);
                }
                using (var response = (HttpWebResponse)req.GetResponse())
                {
                    if (response.StatusCode != HttpStatusCode.OK || response.ResponseUri != endpoint ||
                        !response.ContentType.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Web API 需要 HTTPS 200 和 application/json 响应。");
                    using (var stream = response.GetResponseStream())
                        return ReadBody(stream, response.ContentLength);
                }
            }
            catch (WebException e)
            {
                using (var reply = e.Response as HttpWebResponse)
                    throw new InvalidOperationException("Web API HTTPS 失败 " + e.Status +
                        (reply == null ? "" : " HTTP=" + (int)reply.StatusCode) +
                        (trusted ? "" : "，未通过 TLS 连接或证书指纹核对") + "。");
            }
            finally
            {
                service.BindIPEndPointDelegate = original;
                service.Expect100Continue = expect;
                service.CloseConnectionGroup(req.ConnectionGroupName);
            }
        }
    }
}
