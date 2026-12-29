using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace OpennessDesk
{
    // Never use, display or fall back to a TIA download password here.
    internal sealed class WebCredential
    {
        internal readonly string User, Password, Fingerprint;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        private WebCredential(string user, string password, string fingerprint)
        {
            if (string.IsNullOrWhiteSpace(user) || user.Length > 65536 || user.Any(char.IsControl) ||
                string.IsNullOrEmpty(password) || password.Length > 65536 || password.Any(char.IsControl))
                throw new InvalidDataException("请完整输入 PLC Web API 用户名和密码，不允许控制字符。");
            string value = (fingerprint ?? "").Trim();
            if (!Regex.IsMatch(value, @"\A[0-9a-fA-F]{2}(?:[ :\-]?[0-9a-fA-F]{2}){31}\z"))
                throw new InvalidDataException("请核对服务器证书 SHA-256 指纹，须为 64 位十六进制数。");
            User = user;
            Password = password;
            Fingerprint = value.Replace(" ", "").Replace(":", "").Replace("-", "").ToUpperInvariant();
        }

        private static byte[] Binding(Policy p)
        {
            if (p == null || !p.HasTarget || string.IsNullOrWhiteSpace(p.Project) ||
                (p.Kind != BindingKind.Physical && p.Kind != BindingKind.TcpIp))
                throw new InvalidDataException("使用 Web API 前请完整绑定真实 PLC 或 TCP/IP 仿真 PLC。");
            p.Validate();
            return Utf8.GetBytes(string.Join("\n", "OpennessDesk/PLC-Web-API/v1", "https:443",
                p.Project.ToUpperInvariant(), p.PlcName, p.CpuType, p.Kind.ToString(), p.IP,
                Policy.NormalizeMac(p.Mac), p.Adapter, p.Number.ToString(CultureInfo.InvariantCulture)));
        }

        internal static string Seal(Policy p, string user, string password, string fingerprint)
        {
            var scope = Binding(p);
            var value = new WebCredential(user, password, fingerprint);
            byte[] plain = null;
            try
            {
                // One zero-delimited buffer. Do not create a combined plaintext string.
                int n = Utf8.GetByteCount(user), m = Utf8.GetByteCount(password);
                plain = new byte[n + 1 + m + 1 + 64];
                Utf8.GetBytes(user, 0, user.Length, plain, 0);
                Utf8.GetBytes(password, 0, password.Length, plain, n + 1);
                Utf8.GetBytes(value.Fingerprint, 0, 64, plain, n + m + 2);
                return Convert.ToBase64String(ProtectedData.Protect(plain, scope, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) when (ex is EncoderFallbackException || ex is CryptographicException)
            {
                throw new InvalidDataException("无法保护 PLC Web API 凭据，请核对输入及 Windows 账户。");
            }
            finally { if (plain != null) Array.Clear(plain, 0, plain.Length); }
        }

        internal static WebCredential Open(Policy p)
        {
            var scope = Binding(p);
            if (string.IsNullOrEmpty(p.WebBlob))
                throw new InvalidDataException("请在“现场 PLC”的“指定地址”中为此目标设置 Web API 登录信息和证书指纹。");
            byte[] plain = null;
            try
            {
                plain = ProtectedData.Unprotect(Convert.FromBase64String(p.WebBlob), scope, DataProtectionScope.CurrentUser);
                int n = Array.IndexOf(plain, (byte)0);
                int end = n < 0 ? -1 : Array.IndexOf(plain, (byte)0, n + 1);
                if (n <= 0 || end <= n + 1 || plain.Length != end + 65) throw new InvalidDataException();
                return new WebCredential(Utf8.GetString(plain, 0, n), Utf8.GetString(plain, n + 1, end - n - 1),
                    Utf8.GetString(plain, end + 1, 64));
            }
            catch (Exception ex) when (ex is CryptographicException || ex is FormatException ||
                ex is DecoderFallbackException || ex is InvalidDataException)
            {
                throw new InvalidDataException("无法读取当前目标的 Web API 凭据，请核对绑定并重新输入。");
            }
            finally { if (plain != null) Array.Clear(plain, 0, plain.Length); }
        }

        // Read one public certificate from disk only. No store import, trust changes or network lookup.
        internal static string FromCertificate(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !Policy.LocalPath(path) ||
                    !string.Equals(Path.GetExtension(path), ".cer", StringComparison.OrdinalIgnoreCase) ||
                    new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Network)
                    throw new InvalidDataException();
                Paths.RejectLink(path);
                byte[] data;
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (input.Length == 0 || input.Length > 1024 * 1024) throw new InvalidDataException();
                    data = new byte[(int)input.Length];
                    for (int offset = 0; offset < data.Length;)
                    {
                        int read = input.Read(data, offset, data.Length - offset);
                        if (read == 0) throw new EndOfStreamException();
                        offset += read;
                    }
                }
                if (data[0] != 0x30)
                {
                    const string begin = "-----BEGIN CERTIFICATE-----", end = "-----END CERTIFICATE-----";
                    string pem = Utf8.GetString(data).TrimStart('\uFEFF').Trim();
                    if (!pem.StartsWith(begin, StringComparison.Ordinal) || !pem.EndsWith(end, StringComparison.Ordinal))
                        throw new InvalidDataException();
                    data = Convert.FromBase64String(pem.Substring(begin.Length, pem.Length - begin.Length - end.Length));
                }
                if (data.Length == 0 || data[0] != 0x30 || X509Certificate2.GetCertContentType(data) != X509ContentType.Cert)
                    throw new InvalidDataException();
                using (var cert = new X509Certificate2(data))
                using (var hash = SHA256.Create())
                {
                    if (cert.HasPrivateKey || !cert.RawData.SequenceEqual(data)) throw new InvalidDataException();
                    return BitConverter.ToString(hash.ComputeHash(data)).Replace("-", "");
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is InvalidDataException || ex is ArgumentException || ex is NotSupportedException ||
                ex is FormatException || ex is CryptographicException || ex is System.Security.SecurityException)
            {
                throw new InvalidDataException("无法读取证书。请选择本地单张公开 X.509 服务器证书（.cer，DER 或 PEM 编码）。");
            }
        }
    }
}
