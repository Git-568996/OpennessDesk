using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        private static void CheckWebCredential()
        {
            var p = new Policy { Project = @"C:\Example\Fixture.ap21" };
            var target = new PlcInfo("Lab", "Fixture/1") {
                IP = "192.0.2.56", Mac = "02:00:00:00:00:56", Adapter = "Fixture", Number = 2
            };
            p.SetPlcs(new[] { target }, "Lab");
            string user = "离线-" + Guid.NewGuid().ToString("N"), password = Guid.NewGuid() + " 甲乙 ",
                certificate = string.Concat(Enumerable.Repeat("aB12", 16));
            string login = PlcPassword.Seal(p, "different-download-secret");
            p.PasswordBlob = login;
            Reject<InvalidDataException>(() => WebCredential.Open(p));
            p.WebBlob = login;
            Reject<InvalidDataException>(() => WebCredential.Open(p));
            p.WebBlob = WebCredential.Seal(p, user, password, certificate);
            var loaded = Policy.Decode(p.Encode());
            var c = WebCredential.Open(loaded);
            Check(c.User == user && c.Password == password && c.Fingerprint == certificate.ToUpperInvariant() &&
                loaded.WebBlob == p.WebBlob && loaded.PasswordBlob == login && loaded.WebBlob != login &&
                loaded.Modes.Values.All(mode => mode == Mode.Deny), "Web credentials independent from download and grants");
            var xml = Encoding.UTF8.GetString(ProjectXml.Encode(p));
            var status = Program.PermissionStatus(p);
            Check(new[] { user, password, certificate, c.Fingerprint }.All(value =>
                !Encoding.UTF8.GetString(p.Encode()).Contains(value) && !xml.Contains(value) && !status.Contains(value)) &&
                !xml.Contains(p.WebBlob) && !status.Contains(p.WebBlob), "Web login and pin are private");
            var same = Policy.Decode(p.Encode());
            same.Project = same.Project.ToUpperInvariant();
            same.Mac = same.Mac.Replace(':', '-');
            same.PasswordBlob = "";
            Check(WebCredential.Open(same).Password == password, "equivalent target and no download password");
            var draft = Policy.Decode(p.Encode());
            draft.WebBlob = WebCredential.Seal(draft, user, password, string.Join(":", Enumerable.Repeat("aB", 32)));
            Check(WebCredential.Open(draft).Fingerprint == string.Concat(Enumerable.Repeat("AB", 32)),
                "certificate bytes accept colon-delimited hexadecimal");
            foreach (string invalid in new[] { null, "", certificate.Substring(0, 40), certificate + "0",
                "g" + certificate.Substring(1), "a:b" + certificate.Substring(2), certificate + "\u200B" })
                Reject<InvalidDataException>(() => WebCredential.Seal(p, user, password, invalid));
            Reject<InvalidDataException>(() => WebCredential.Seal(p, "", password, certificate));
            Reject<InvalidDataException>(() => WebCredential.Seal(p, user, null, certificate));
            Reject<InvalidDataException>(() => WebCredential.Seal(p, user + "\r", password, certificate));
            Reject<InvalidDataException>(() => WebCredential.Seal(p, user, password + "\0", certificate));
            foreach (var change in new Action<Policy>[] {
                x => x.Project = @"C:\Example\Other.ap21", x => x.Plcs[0].Name = "Other",
                x => x.Plcs[0].CpuType = "Fixture/2", x => x.IP = "192.0.2.55",
                x => x.Mac = "02:00:00:00:00:55", x => x.Number++, x => x.Adapter = "Other",
                x => { x.Plcs[0].Kind = BindingKind.TcpIp; x.Adapter = NetworkCard.VirtualEthernet; },
                x => x.WebBlob = "not-base64", x => {
                    var bytes = Convert.FromBase64String(x.WebBlob);
                    bytes[bytes.Length - 1] ^= 1;
                    x.WebBlob = Convert.ToBase64String(bytes);
                }
            })
            {
                var other = Policy.Decode(p.Encode());
                change(other);
                Reject<InvalidDataException>(() => WebCredential.Open(other));
            }
            foreach (var row in new[] {
                new PlcInfo("Virtual", "CPU") { Kind = BindingKind.Softbus, IP = "192.0.2.20",
                    InstanceName = "Virtual", SimInterface = "X1" },
                new PlcInfo("Unbound", "CPU") { IP = "192.0.2.20", Mac = "02:00:00:00:00:20" }
            })
            {
                var other = new Policy { Project = p.Project };
                other.SetPlcs(new[] { row }, row.Name);
                Reject<InvalidDataException>(() => WebCredential.Seal(other, user, password, certificate));
                row.WebBlob = p.WebBlob;
                Reject<InvalidDataException>(() => other.Validate());
                Reject<InvalidDataException>(() => WebCredential.Open(other));
            }
        }

        private static void CheckWebCertificateFile(string directory)
        {
            string file = Path.Combine(directory, "fixture.cer");
            using (var rsa = new RSACng(2048))
            {
                var request = new CertificateRequest("CN=fixture.invalid", rsa, HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1);
                using (var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)))
                {
                    File.WriteAllBytes(file, cert.RawData);
                    string pin = Paths.Hash(file);
                    Check(WebCredential.FromCertificate(file) == pin, "local DER certificate hashes exact public bytes");
                    File.WriteAllText(file, "-----BEGIN CERTIFICATE-----\r\n" + Convert.ToBase64String(cert.RawData,
                        Base64FormattingOptions.InsertLineBreaks) + "\r\n-----END CERTIFICATE-----\r\n");
                    Check(WebCredential.FromCertificate(file) == pin, "PEM hashes decoded public certificate");
                    File.AppendAllText(file, File.ReadAllText(file));
                    Reject<InvalidDataException>(() => WebCredential.FromCertificate(file));
                    File.WriteAllBytes(file, cert.RawData.Concat(new byte[] { 1 }).ToArray());
                    Reject<InvalidDataException>(() => WebCredential.FromCertificate(file));
                }
            }
            File.WriteAllText(file, "-----BEGIN PRIVATE KEY-----\nInvalid\n-----END PRIVATE KEY-----");
            Reject<InvalidDataException>(() => WebCredential.FromCertificate(file));
            Reject<InvalidDataException>(() => WebCredential.FromCertificate(file + ".pfx"));
            Reject<InvalidDataException>(() => WebCredential.FromCertificate(@"\\example.invalid\share\test.cer"));
        }
    }
}
