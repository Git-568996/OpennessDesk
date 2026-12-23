using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace OpennessDesk
{
    internal static class Paths
    {
        internal const string Api = @"C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48";
        internal static readonly string Exe = Assembly.GetEntryAssembly().Location;
        internal static readonly string Home = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "OpennessDesk");
        internal static readonly string Documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        internal static readonly string Installed = Path.Combine(Home, "OpennessDesk.exe");

        internal static bool Same(string a, string b) =>
            string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        internal static string Hash(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        internal static void RejectLink(string path)
        {
            for (var current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("固定目录不允许链接或重解析点。" + current);
        }

        internal static void CheckInstalled()
        {
            if (!Same(Exe, Installed)) throw new UnauthorizedAccessException("工程操作仅允许安装版。" + Installed);
            RejectLink(Home);
            RejectLink(Exe);
        }

        internal static DirectoryInfo NewFolder(string parent, string name)
        {
            RejectLink(parent);
            string path = Path.Combine(parent, name);
            if (Directory.Exists(path) || File.Exists(path)) throw new IOException("目录已存在。" + path);
            var dir = Directory.CreateDirectory(path);
            RejectLink(path);
            // In .NET Framework CreateDirectory can expose only the last segment via
            // ToString(). Openness V21 requires an absolute path for Archive and Retrieve.
            return new DirectoryInfo(dir.FullName);
        }

        internal static void Log(string action, string result)
        {
            string row = DateTimeOffset.Now.ToString("o") + "\t" + action + "\t" +
                result.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
            using (var mutex = new Mutex(false, @"Local\OpennessDesk.History"))
            {
                try
                {
                    if (!mutex.WaitOne(2000)) throw new IOException("操作日志正忙。");
                }
                catch (AbandonedMutexException) { /* This thread now owns the mutex. */ }
                try { File.AppendAllText(Path.Combine(Home, "history.tsv"), row + Environment.NewLine, Encoding.UTF8); }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }
}
