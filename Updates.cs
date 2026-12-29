using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using static OpennessDesk.Appearance;

namespace OpennessDesk
{
    internal static partial class Updates
    {
        private const string Repo = "Git-568996/OpennessDesk";
        private const string Latest = "https://api.github.com/repos/" + Repo + "/releases/latest";
        private const string Asset = "OpennessDesk.exe";
        private const int MaxAsset = 16 * 1024 * 1024;
        private static readonly Version Current = Assembly.GetExecutingAssembly().GetName().Version;
        private static Func<bool> unsaved;
        private static Action exit;
        private static Release installed;
        private static string backup;

        internal static void Bind(Func<bool> hasUnsavedChanges, Action exitPanel)
        {
            unsaved = hasUnsavedChanges;
            exit = exitPanel;
        }

        internal sealed class Release
        {
            internal readonly Version Version;
            internal readonly string Digest;
            internal readonly int Size;
            internal string Url => AssetUrl(Version, Asset);
            internal Release(Version version, string digest, int size)
            {
                Version = version;
                Digest = digest;
                Size = size;
            }
        }

        private static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidDataException(message);
        }

        private static Version ParseTag(string tag)
        {
            if (!Regex.IsMatch(tag, @"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z") ||
                !Version.TryParse(tag.Substring(1) + ".0", out var version) ||
                version.Major > 65534 || version.Minor > 65534 || version.Build > 65534 ||
                tag != "v" + version.ToString(3))
                throw new InvalidDataException("发布标签必须为 v主版本.次版本.修订号。");
            return version;
        }

        internal static Release Parse(string json)
        {
            object Value(Dictionary<string, object> obj, string key) =>
                obj != null && obj.TryGetValue(key, out var value) ? value : null;
            var serializer = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024, RecursionLimit = 32 };
            var data = serializer.DeserializeObject(json) as Dictionary<string, object>;
            Require(false.Equals(Value(data, "draft")) && false.Equals(Value(data, "prerelease")), "仅支持已发布的稳定版。");
            var version = ParseTag(Value(data, "tag_name") as string ?? "");
            var assets = Value(data, "assets") as object[] ?? Array.Empty<object>();
            var matches = assets.OfType<Dictionary<string, object>>()
                .Where(a => Asset.Equals(Value(a, "name"))).ToArray();
            Require(matches.Length == 1 && "uploaded".Equals(Value(matches[0], "state")), "未找到唯一、完整的 OpennessDesk.exe 发布文件。");
            var asset = matches[0];
            string hash = Value(asset, "digest") as string ?? "";
            Require(Regex.IsMatch(hash, @"\Asha256:[0-9a-fA-F]{64}\z"), "GitHub 未提供有效的 SHA-256 摘要，已拒绝更新。");
            if (!(Value(asset, "size") is int size) || size < 1 || size > MaxAsset)
                throw new InvalidDataException("发布文件大小无效。");
            var release = new Release(version, hash.Substring(7).ToUpperInvariant(), size);
            Require(release.Url.Equals(Value(asset, "browser_download_url")), "下载地址与指定仓库、版本或文件名不符。");
            return release;
        }

        // Only the exact release URL may redirect, and only once to GitHub's binary asset service.
        internal static bool ValidRedirect(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
                uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return false;
            if (uri.Host != "release-assets.githubusercontent.com" && uri.Host != "objects.githubusercontent.com") return false;
            if (!Regex.IsMatch(uri.AbsolutePath, @"\A/github-production-release-asset/[0-9]+/[0-9a-fA-F-]{36}\z") ||
                !Guid.TryParseExact(uri.Segments.Last(), "D", out var id) || id == Guid.Empty) return false;
            string path = "https://" + uri.Host + uri.AbsolutePath;
            return uri.OriginalString == path || uri.OriginalString.StartsWith(path + "?", StringComparison.Ordinal);
        }

        internal static void Verify(byte[] bytes, Release release)
        {
            Require(release != null && release.Version > Current, "仅允许安装高于当前版本的稳定版。");
            Require(bytes != null && bytes.Length == release.Size && bytes.Length > 0 && bytes.Length <= MaxAsset,
                "下载大小与 GitHub 发布信息不一致。");
            using (var sha = SHA256.Create())
                Require(BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "") == release.Digest,
                    "SHA-256 校验失败，已拒绝安装。");
        }

        private static void CheckFile(string file, Release release)
        {
            Paths.RejectLink(file);
            Require(new FileInfo(file).Length == release.Size && Paths.Hash(file) == release.Digest, "安装文件校验失败。");
            // Inspect the manifest without loading or executing downloaded code.
            var name = AssemblyName.GetAssemblyName(file);
            Require(name.Name == "OpennessDesk" && name.Version == release.Version &&
                name.ProcessorArchitecture == ProcessorArchitecture.Amd64, "安装文件的程序名、架构或版本与发布信息不符。");
        }

        private static void Ready()
        {
            Paths.CheckInstalled();
            Require(exit != null && unsaved != null && installed == null, "请在安装版权限面板内执行更新。");
            Require(!unsaved(), "请先保存设置或撤销未保存的修改。");
        }

        private static void Install(Release release, byte[] data)
        {
            Ready();
            Verify(data, release);
            using (var job = new Mutex(true, @"Local\OpennessDesk.Job", out var created))
            {
                Require(created, "有操作正在进行，请等操作结束后再安装。");
                string id = Guid.NewGuid().ToString("N");
                string temp = Path.Combine(Paths.Home, "update-" + id + ".tmp");
                backup = Path.Combine(Paths.Home, "OpennessDesk-v" + Current.ToString(3) + "-" + id + ".bak");
                string prior = Paths.Hash(Paths.Installed);
                Require(AssemblyName.GetAssemblyName(Paths.Installed).Version == Current, "安装版已变化，请重启面板。");
                bool staged = false;
                try
                {
                    using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        staged = true;
                        stream.Write(data, 0, data.Length);
                        stream.Flush(true);
                    }
                    CheckFile(temp, release);
                    Ready();
                    Require(Paths.Hash(Paths.Installed) == prior && !File.Exists(backup), "安装目录已变化，已取消更新。");
                    try { File.Replace(temp, Paths.Installed, backup); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        // Windows may permit a rename of a mapped image but deny ReplaceFile.
                        // Only retry when all three paths still have their initial state.
                        if (File.Exists(backup) || !File.Exists(Paths.Installed) || Paths.Hash(Paths.Installed) != prior) throw;
                        CheckFile(temp, release);
                        File.Move(Paths.Installed, backup);
                        File.Move(temp, Paths.Installed);
                    }
                    staged = false;
                    Require(Paths.Hash(backup) == prior, "旧版备份校验失败，请检查安装目录。");
                    CheckFile(Paths.Installed, release);
                    installed = release;
                }
                catch
                {
                    if (!File.Exists(Paths.Installed) && File.Exists(backup) && Paths.Hash(backup) == prior)
                        File.Move(backup, Paths.Installed);
                    throw;
                }
                finally
                {
                    if (staged && File.Exists(temp)) File.Delete(temp);
                    job.ReleaseMutex();
                }
            }
        }

        // Called only after the main window has exited and its Settings mutex has been released.
        internal static void RestartIfNeeded()
        {
            if (installed == null) return;
            try
            {
                using (File.Open(Paths.Installed, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    CheckFile(Paths.Installed, installed);
                    using (var process = Process.Start(new ProcessStartInfo(Paths.Installed, "settings") {
                        UseShellExecute = false, WorkingDirectory = Paths.Home, CreateNoWindow = true
                    }))
                        Require(process != null, "无法启动新版。");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法启动新版，请退出所有实例，核实安装目录后用以下备份恢复 OpennessDesk.exe。\r\n" +
                    backup + "\r\n" + ex.Message, "OpennessDesk 更新", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        internal const string StorageNotice = "工程路径、源目录和 PLC 绑定保留在本机明文 XML 中。请限制配置目录的读取权限。" +
            "密码按当前用户和目标单独加密，操作权限独立保护。";
        private const string UpgradeScope = "更新期间请暂停命令。升级后下载（含副本）和启停一律禁止。核对 PLC 绑定后，请在“现场权限”重新选择并保存。" +
            "仿真和真实设备分别授权。副本修改、代码修改、组态配置和工程保存已禁止。其他离线直接授权改为每次确认，禁止项保持禁止。";
        private const string UpgradeReview = "重启后先运行 doctor 和 permissions，单独核对博图允许列表。";
        private const string UpgradeBackup = "请保留旧程序的 OpennessDesk-v*.bak。首次打开设置时由原 Windows 用户自动迁移可解密的旧包，并保留加密备份。失败时请勿覆盖。";

        internal static string InstallPrompt(Release release, string target) =>
            $"安装 v{release.Version.ToString(3)} 并重启 OpennessDesk？\r\n\r\n" +
            $"来源    GitHub / {Repo}\r\n文件    {target}\r\nSHA-256    {release.Digest}\r\n\r\n" +
            UpgradeScope + "\r\n" + UpgradeReview + "\r\n" + StorageNotice + "\r\n" + UpgradeBackup;

        internal static void Add(TabControl tabs, Source server = null)
        {
            var releases = server ?? new Source();
            var accent = Accent;
            var warning = Warning;
            var page = new TabPage("版本更新") { BackColor = Canvas, ForeColor = Ink, AutoScroll = true };
            var layout = Card();
            layout.Padding = new Padding(22, 20, 22, 20);
            page.AutoScrollMinSize = new Size(440, 0);
            page.Controls.Add(layout);
            Label Note(string text, Color color)
            {
                var label = new Label { Text = text, AutoSize = true, UseMnemonic = false, ForeColor = color, Margin = new Padding(0, 4, 0, 6) };
                layout.Controls.Add(label);
                return label;
            }
            var title = Note("OpennessDesk    ·    当前版本 v" + Current.ToString(3), Ink);
            title.Font = new Font(Body.FontFamily, 12, FontStyle.Bold);
            Note("GitHub 稳定版    ·    " + Repo + "    ·    手动检查，结果最多缓存 5 分钟", Muted);
            var controls = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0, 10, 0, 12) };
            layout.Controls.Add(controls);
            Button AddButton(string caption, bool enabled)
            {
                var button = Command(caption, enabled ? accent : (Color?)null);
                button.Enabled = enabled;
                button.Margin = new Padding(0, 0, 10, 0);
                controls.Controls.Add(button);
                return button;
            }
            var check = AddButton("检查更新", true);
            var download = AddButton("下载并校验", false);
            var apply = AddButton("安装并重启", false);
            var cancel = AddButton("取消", false);
            var status = Note("尚未检查。下载前会复核版本，并用 GitHub 摘要或发布清单校验文件。", accent);
            status.AccessibleName = "更新状态";
            string initial = "发布文件    " + Asset + "\r\n安装目录    " + Desktop.Home;
            var info = new TextBox {
                AccessibleName = "更新详情", Multiline = true, ReadOnly = true, WordWrap = true, Height = 7 * Body.Height,
                ForeColor = Ink, ScrollBars = ScrollBars.Vertical,
                Text = initial
            };
            var infoFrame = Inset(info);
            infoFrame.Margin = new Padding(0, 8, 0, 14);
            layout.Controls.Add(infoFrame);
            var scope = Notice(UpgradeScope);
            scope.AccessibleName = "更新影响";
            layout.Controls.Add(scope);
            Note(UpgradeReview, Ink).AccessibleName = "更新后核对";
            Note(StorageNotice, Muted).AccessibleName = "更新后配置";
            Note(UpgradeBackup, Ink).AccessibleName = "更新备份";
            layout.SizeChanged += (s, e) => {
                int width = layout.ClientSize.Width - layout.Padding.Horizontal;
                if (width > 0)
                    foreach (var label in layout.Controls.OfType<Label>())
                        label.MaximumSize = new Size(width, 0);
            };

            Release offered = null;
            byte[] verified = null;
            CancellationTokenSource pending = null;
            async Task Run(bool fetchAsset)
            {
                if (pending != null || (fetchAsset && offered == null)) return;
                var source = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                pending = source;
                cancel.Enabled = true;
                check.Enabled = download.Enabled = apply.Enabled = false;
                status.ForeColor = accent;
                status.Text = fetchAsset ? "正在复核版本并下载发布文件…" : "正在检查 GitHub 稳定版…";
                verified = null;
                if (!fetchAsset) { offered = null; info.Text = initial; }
                try
                {
                    if (fetchAsset)
                    {
                        byte[] data = await releases.Download(offered, source.Token);
                        source.Token.ThrowIfCancellationRequested();
                        verified = data;
                        status.Text = "已复核版本，SHA-256 校验通过。点击安装后将再次核实文件与版本。";
                    }
                    else
                    {
                        var result = await releases.Check(source.Token);
                        source.Token.ThrowIfCancellationRequested();
                        var latest = result.Release;
                        offered = latest;
                        info.Text = result.Detail + $"\r\n最新稳定版    v{latest.Version.ToString(3)}" +
                            $"    ·    {latest.Size:N0} 字节\r\nSHA-256    {latest.Digest}" +
                            "\r\n安装目录    " + Desktop.Home;
                        info.Select(0, 0);
                        status.Text = latest.Version > Current ? "发现新版，可下载并校验。" :
                            latest.Version == Current ? "已是最新稳定版。" : "当前版本较新，不允许降级。";
                    }
                }
                catch (Exception ex)
                {
                    if (page.IsDisposed) return;
                    offered = null;
                    verified = null;
                    info.Text = initial;
                    status.ForeColor = warning;
                    status.Text = source.IsCancellationRequested ? "已取消或请求超时，未安装更新。请重新检查更新。" :
                        ex is InvalidDataException ? ex.Message : "未能完成请求，请核对网络后重新检查更新。";
                }
                finally
                {
                    pending = null;
                    source.Dispose();
                    if (!page.IsDisposed)
                    {
                        check.Enabled = true;
                        cancel.Enabled = false;
                        download.Enabled = offered != null && offered.Version > Current && verified == null;
                        apply.Enabled = verified != null;
                    }
                }
            }
            check.Click += async (s, e) => await Run(false);
            download.Click += async (s, e) => await Run(true);
            cancel.Click += (s, e) => pending?.Cancel();
            page.Disposed += (s, e) => {
                pending?.Cancel();
                releases.Dispose();
            };
            apply.Click += (s, e) => {
                try
                {
                    Ready();
                    if (verified == null || offered == null) return;
                    string text = InstallPrompt(offered, Paths.Installed);
                    if (!Panel.Confirm("安装更新并重启", text, false, page.FindForm())) return;
                    Install(offered, verified);
                    exit();
                }
                catch (Exception ex)
                {
                    status.ForeColor = warning;
                    status.Text = "无法完成安装。" + ex.Message;
                }
            };
            tabs.TabPages.Add(page);
        }
    }
}
