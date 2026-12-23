using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace OpennessDesk
{
    internal static class Updates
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
            internal string Url => "https://github.com/" + Repo + "/releases/download/v" + Version.ToString(3) + "/" + Asset;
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

        internal static Release Parse(string json)
        {
            object Value(Dictionary<string, object> obj, string key) =>
                obj != null && obj.TryGetValue(key, out var value) ? value : null;
            var serializer = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024, RecursionLimit = 32 };
            var data = serializer.DeserializeObject(json) as Dictionary<string, object>;
            Require(false.Equals(Value(data, "draft")) && false.Equals(Value(data, "prerelease")), "仅支持已发布的稳定版。");
            var tag = Value(data, "tag_name") as string ?? "";
            if (!Regex.IsMatch(tag, @"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z") ||
                !Version.TryParse(tag.Substring(1) + ".0", out var version) ||
                version.Major > 65534 || version.Minor > 65534 || version.Build > 65534 ||
                tag != "v" + version.ToString(3))
                throw new InvalidDataException("发布标签必须为 v主版本.次版本.修订号。");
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
            return uri.OriginalString.StartsWith("https://" + uri.Host + uri.AbsolutePath, StringComparison.Ordinal);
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

        private static async Task<byte[]> Fetch(Release asset, CancellationToken token)
        {
            int limit = asset?.Size ?? 1024 * 1024;
            using (var handler = new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false,
                SslProtocols = System.Security.Authentication.SslProtocols.Tls12
            })
            using (var client = new HttpClient(handler))
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("OpennessDesk/" + Current.ToString(3));
                client.DefaultRequestHeaders.Accept.ParseAdd(asset == null ? "application/vnd.github+json" : "application/octet-stream");
                client.DefaultRequestHeaders.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
                var url = new Uri(asset?.Url ?? Latest);
                for (int hop = 0; hop <= 1; hop++)
                {
                    using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                    {
                        if (hop == 0 && asset != null && response.StatusCode == HttpStatusCode.Redirect)
                        {
                            url = response.Headers.Location;
                            Require(ValidRedirect(url), "GitHub 发布文件重定向地址不受信任。");
                            continue;
                        }
                        if (response.StatusCode == HttpStatusCode.NotFound)
                            throw new InvalidDataException("暂未找到公开稳定版或对应发布文件。");
                        Require(response.StatusCode == HttpStatusCode.OK, "GitHub 请求失败，HTTP " + (int)response.StatusCode + "。");
                        Require(!(response.Content.Headers.ContentLength > limit), "发布内容超过允许大小。");
                        using (token.Register(response.Dispose))
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var output = new MemoryStream())
                        {
                            var buffer = new byte[32768];
                            int n;
                            while ((n = await stream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
                            {
                                Require(output.Length + n <= limit, "下载超过预期大小。");
                                output.Write(buffer, 0, n);
                            }
                            return output.ToArray();
                        }
                    }
                }
            }
            throw new InvalidDataException("禁止多次重定向。");
        }

        private static async Task<Release> Check(CancellationToken token)
        {
            byte[] data = await Fetch(null, token).ConfigureAwait(false);
            return Parse(new UTF8Encoding(false, true).GetString(data));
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

        internal static void Add(TabControl tabs)
        {
            var accent = Color.FromArgb(0, 99, 125);
            var warning = Color.FromArgb(157, 58, 21);
            var page = new TabPage("版本更新") { BackColor = Color.White, AutoScroll = true, Padding = new Padding(16, 12, 16, 12) };
            var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            page.Controls.Add(layout);
            Label Note(string text, Color color)
            {
                var label = new Label { Text = text, AutoSize = true, UseMnemonic = false, ForeColor = color, Margin = new Padding(0, 4, 0, 6) };
                layout.Controls.Add(label);
                return label;
            }
            var title = Note("OpennessDesk    ·    当前版本 v" + Current.ToString(3), accent);
            title.Font = new Font("Microsoft YaHei UI", 12, FontStyle.Bold);
            Note("手动检查 GitHub 稳定版    ·    " + Repo + "    ·    仅在点击时联网", page.ForeColor);
            var controls = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = Padding.Empty };
            layout.Controls.Add(controls);
            Button AddButton(string caption, bool enabled)
            {
                var button = new Button {
                    Text = caption, AutoSize = true, Enabled = enabled, FlatStyle = FlatStyle.Flat, ForeColor = accent,
                    Margin = new Padding(0, 4, 10, 8), Padding = new Padding(8, 3, 8, 3)
                };
                controls.Controls.Add(button);
                return button;
            }
            var check = AddButton("检查更新", true);
            var download = AddButton("下载并校验", false);
            var apply = AddButton("安装并重启", false);
            var cancel = AddButton("取消", false);
            var status = Note("尚未检查。工具只接受带有 GitHub SHA-256 摘要的新版发布文件。", accent);
            var info = new TextBox {
                Dock = DockStyle.Top, Multiline = true, ReadOnly = true, WordWrap = true, Height = 74,
                BackColor = Color.FromArgb(241, 247, 249), BorderStyle = BorderStyle.FixedSingle, ScrollBars = ScrollBars.Vertical,
                Text = "发布文件    " + Asset + "\r\n安装目录    " + Paths.Home
            };
            layout.Controls.Add(info);
            Note("安装后程序将重启。新版需重新核对博图允许列表和应用权限。更新不会自动授予任何权限。", warning);
            Note("旧程序将备份到安装目录。需要回退时请退出所有实例，将相应版本的 .bak 文件恢复为 OpennessDesk.exe。", page.ForeColor);

            Release offered = null;
            byte[] verified = null;
            CancellationTokenSource pending = null;
            async Task Run(bool fetchAsset)
            {
                if (pending != null) return;
                var source = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                pending = source;
                cancel.Enabled = true;
                check.Enabled = download.Enabled = apply.Enabled = false;
                status.ForeColor = accent;
                status.Text = fetchAsset ? "正在复核版本并下载发布文件…" : "正在检查 GitHub 稳定版…";
                verified = null;
                if (!fetchAsset) { offered = null; info.Clear(); }
                try
                {
                    var latest = await Check(source.Token);
                    source.Token.ThrowIfCancellationRequested();
                    if (fetchAsset)
                    {
                        Require(offered != null && latest.Version == offered.Version && latest.Size == offered.Size &&
                            latest.Digest == offered.Digest, "发布信息已改变，请重新检查。");
                        byte[] data = await Fetch(latest, source.Token);
                        source.Token.ThrowIfCancellationRequested();
                        Verify(data, latest);
                        verified = data;
                        status.Text = "SHA-256 校验通过。点击安装后将再次核实文件与版本。";
                    }
                    else
                    {
                        offered = latest;
                        info.Text = $"最新稳定版    v{latest.Version.ToString(3)}    ·    {latest.Size:N0} 字节\r\nSHA-256    {latest.Digest}\r\n安装目录    {Paths.Home}";
                        status.Text = latest.Version > Current ? "发现新版，可下载并校验。" :
                            latest.Version == Current ? "已是最新稳定版。" : "当前版本较新，不允许降级。";
                    }
                }
                catch (Exception ex)
                {
                    if (page.IsDisposed) return;
                    status.ForeColor = warning;
                    status.Text = source.IsCancellationRequested ? "已取消或请求超时，未安装更新。" :
                        ex is InvalidDataException ? ex.Message : "未能完成请求，请检查网络和发布信息后重试。";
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
            page.Disposed += (s, e) => pending?.Cancel();
            apply.Click += (s, e) => {
                try
                {
                    Ready();
                    if (verified == null || offered == null) return;
                    string text = $"安装 v{offered.Version.ToString(3)} 并重启 OpennessDesk？\r\n\r\n" +
                        $"来源    GitHub / {Repo}\r\n文件    {Paths.Installed}\r\nSHA-256    {offered.Digest}\r\n\r\n" +
                        "旧程序会保留为同目录下的 .bak 备份。新版需重新核对博图允许列表并设置权限。";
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
