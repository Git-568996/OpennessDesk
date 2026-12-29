using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        // Optional local test only. Bind loopback at a port assigned by the OS.
        // No certificate store, proxy, TIA session, customer credentials or PLC.
        private static void CheckWebTls()
        {
            using (var key = new RSACng(2048))
            {
                var req = new CertificateRequest("CN=fixture.invalid", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                // Schannel needs a key container for the server. A non-persistent
                // PFX import deletes that test key when the certificate is disposed.
                using (var generated = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-30), DateTimeOffset.UtcNow.AddMinutes(30)))
                using (var cert = new X509Certificate2(generated.Export(X509ContentType.Pfx), (string)null, X509KeyStorageFlags.UserKeySet))
                using (var sha = SHA256.Create())
                {
                    string pin = BitConverter.ToString(sha.ComputeHash(cert.RawData)).Replace("-", "");
                    foreach (string scenario in new[] { "ok", "wrong-leaf", "redirect", "invalid-body-type" })
                        CheckTlsReply(cert, pin, scenario);
                }
            }
            Console.WriteLine("PASS pinned HTTPS loopback checks");
        }

        private static void CheckTlsReply(X509Certificate2 cert, string pin, string scenario)
        {
            const string data = "[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"Plc.ReadOperatingMode\"}]";
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(1);
            try
            {
                var remote = (IPEndPoint)listener.LocalEndpoint;
                bool received = false, guarded = false;
                Console.WriteLine("Loopback " + scenario);
                var server = Task.Run(() => {
                    try
                    {
                        using (var client = listener.AcceptTcpClient())
                        using (var tls = new SslStream(client.GetStream(), false))
                        {
                            client.SendTimeout = client.ReceiveTimeout = 5000;
                            tls.AuthenticateAsServer(cert, false, SslProtocols.Tls12, false);
                            var reader = new StreamReader(tls, Encoding.ASCII);
                            string first = reader.ReadLine();
                            received = first != null;
                            if (!received) return;
                            if (first != "POST /api/jsonrpc HTTP/1.1") throw new Exception("Unexpected request");
                            bool auth = false;
                            string line;
                            while (!string.IsNullOrEmpty(line = reader.ReadLine()))
                                if (line.Equals("X-Auth-Token: simulated", StringComparison.OrdinalIgnoreCase)) auth = true;
                            var buffer = new char[data.Length];
                            if (!auth || reader.ReadBlock(buffer, 0, buffer.Length) != buffer.Length || new string(buffer) != data)
                                throw new Exception("Header or payload mismatch");
                            string status = scenario == "redirect" ? "307 Temporary Redirect\r\nLocation: /wrong" : "200 OK";
                            string type = scenario == "invalid-body-type" ? "text/plain" : "application/json; charset=UTF-8";
                            var reply = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: " + type +
                                "\r\nConnection: close\r\nTransfer-Encoding: chunked\r\n\r\n2\r\n[]\r\n0\r\n\r\n");
                            tls.Write(reply, 0, reply.Length);
                        }
                    }
                    catch (Exception e) when (scenario == "wrong-leaf" && (e is IOException || e is AuthenticationException)) { }
                    catch (Exception e) { Console.Error.WriteLine("Test peer: " + e); throw; }
                });
                byte[] Send() => WebTransport.SendPinned(remote, IPAddress.Loopback,
                    scenario == "wrong-leaf" ? new string('1', 64) : pin,
                    Encoding.ASCII.GetBytes(data), "simulated", () => guarded = true);
                if (scenario == "ok")
                    Check(Encoding.ASCII.GetString(Send()) == "[]", "TLS POST and chunked reply");
                else if (scenario == "wrong-leaf")
                    Reject<InvalidOperationException>(() => Send());
                else Reject<InvalidDataException>(() => Send());
                Check(server.Wait(12000) && !listener.Pending(), "no redirect/replay " + scenario);
                Check(received == (scenario != "wrong-leaf") && guarded == received, "pin before application data " + scenario);
            }
            finally { listener.Stop(); }
        }
    }
}
