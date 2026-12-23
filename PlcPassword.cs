using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Siemens.Engineering.Download.Configurations;
using Siemens.Engineering.Online.Configurations;

namespace OpennessDesk
{
    // One instance per download. The target is captured before any Siemens callback.
    internal sealed class PlcPassword : IDisposable
    {
        private readonly byte[] entropy;
        private readonly string ciphertext;
        private readonly HashSet<Type> attempted = new HashSet<Type>();
        private readonly object gate = new object();
        private SecureString secret;
        private bool disposed;

        private static string Target(Policy p) => string.Join("\n",
            "OpennessDesk/PLC-access/v1", p.Project?.ToUpperInvariant(), p.PlcName, p.CpuType,
            p.IP, Policy.NormalizeMac(p.Mac), p.Adapter, p.Number.ToString(CultureInfo.InvariantCulture));

        internal static bool SameTarget(Policy a, Policy b) =>
            a != null && b != null && Target(a) == Target(b);

        private static byte[] Binding(Policy p)
        {
            // Policy validation excludes control characters in every field of the binding.
            p.Validate();
            if (string.IsNullOrWhiteSpace(p.Project) || string.IsNullOrWhiteSpace(p.CpuType) ||
                string.IsNullOrWhiteSpace(p.Adapter) || p.Adapter != p.Adapter.Trim())
                throw new InvalidDataException("请先指定工程、PLC、CPU 类型和网卡，再保存访问密码。");
            Policy.ValidateAddress(p.IP, p.Mac);
            return new UTF8Encoding(false, true).GetBytes(Target(p));
        }

        internal static string Seal(Policy p, string password)
        {
            if (string.IsNullOrEmpty(password) || password.Length > 65536 || password.IndexOf('\0') >= 0)
                throw new InvalidDataException("PLC 访问密码为空、过长或包含空字符。");
            byte[] binding = Binding(p);
            byte[] plain;
            try { plain = new UnicodeEncoding(false, false, true).GetBytes(password); }
            catch (EncoderFallbackException) { throw new InvalidDataException("PLC 访问密码包含无效字符。"); }
            try
            {
                return Convert.ToBase64String(ProtectedData.Protect(plain, binding, DataProtectionScope.CurrentUser));
            }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        internal PlcPassword(Policy p, string ciphertext)
        {
            this.ciphertext = ciphertext;
            if (!string.IsNullOrEmpty(ciphertext)) entropy = Binding(p);
        }

        private SecureString Open()
        {
            byte[] plain;
            try
            {
                plain = ProtectedData.Unprotect(Convert.FromBase64String(ciphertext), entropy,
                    DataProtectionScope.CurrentUser);
            }
            catch (Exception e) when (e is CryptographicException || e is FormatException)
            {
                throw new CryptographicException("无法读取当前目标的 PLC 访问密码，请重新设置。");
            }
            try
            {
                if (plain.Length == 0 || plain.Length > 131072 || plain.Length % 2 != 0)
                    throw new CryptographicException("PLC 访问密码数据无效。");
                var value = new SecureString();
                try
                {
                    // The DPAPI payload contains UTF-16LE code units. Never reconstruct a managed string.
                    for (int i = 0; i < plain.Length; i += 2)
                        value.AppendChar((char)(plain[i] | (plain[i + 1] << 8)));
                    value.MakeReadOnly();
                    return value;
                }
                catch { value.Dispose(); throw; }
            }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        private bool Submit<T>(bool secure, Action<SecureString> send)
        {
            lock (gate)
            {
                if (disposed || !secure || !attempted.Add(typeof(T))) return false;
                if (secret == null) secret = Open();
                send(secret);
                return true;
            }
        }

        internal bool TryOnline(OnlineConfiguration challenge)
        {
            if (string.IsNullOrEmpty(ciphertext)) return false;
            if (challenge is OnlineReadAccessPassword read)
                return Submit<OnlineReadAccessPassword>(read.IsSecureCommunication, read.SetPassword);
            if (!(challenge is OnlineAuthenticationConfiguration auth) || !auth.IsSecureCommunication ||
                auth.GetSupportedAuthenticationTypes()?.Any(t => t.CurrentUserType == UserType.PasswordOnly) != true)
                return false;
            return Submit<OnlineAuthenticationConfiguration>(auth.IsSecureCommunication, password => {
                var credentials = auth.OnlineCredentials;
                credentials.Type = UserType.PasswordOnly;
                credentials.SetPassword(password);
            });
        }

        internal bool TryPrepare(DownloadConfiguration challenge)
        {
            if (string.IsNullOrEmpty(ciphertext)) return false;
            // Other DownloadPasswordConfiguration subclasses may provision a new secret on the PLC.
            if (challenge is ModuleReadAccessPassword read)
                return Submit<ModuleReadAccessPassword>(read.IsSecureCommunication, read.SetPassword);
            if (challenge is ModuleWriteAccessPassword write)
                return Submit<ModuleWriteAccessPassword>(write.IsSecureCommunication, write.SetPassword);
            return false;
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                secret?.Dispose();
                secret = null;
            }
        }
    }
}
