using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace OpennessDesk
{
    internal static partial class Updates
    {
        private const string Releases = "https://github.com/" + Repo + "/releases/";
        private static string AssetUrl(Version version, string file) =>
            Releases + "download/v" + version.ToString(3) + "/" + file;

        internal sealed class Result
        {
            internal readonly Release Release;
            internal readonly string Detail;
            internal Result(Release release, string detail) { Release = release; Detail = detail; }
        }

        // One instance per panel. The UI serializes requests and cancels them on disposal.
        internal sealed class Source : IDisposable
        {
            private const string Changed = "发布信息已改变，请重新检查更新。";
            private readonly HttpClient client;
            private readonly Func<DateTimeOffset> clock;
            private Result cached;
            private DateTimeOffset checkedAt, retryAt, webRetryAt;
            private string limitNotice, webNotice;

            internal Source() : this(new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false,
                SslProtocols = System.Security.Authentication.SslProtocols.Tls12
            }, () => DateTimeOffset.UtcNow) { }

            internal Source(HttpMessageHandler handler, Func<DateTimeOffset> clock)
            {
                this.clock = clock;
                client = new HttpClient(handler);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("OpennessDesk/" + Current.ToString(3));
                client.DefaultRequestHeaders.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            }

            public void Dispose() => client.Dispose();

            private async Task<HttpResponseMessage> Send(HttpMethod method, string url, string accept, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (url != Latest && webNotice != null && clock() < webRetryAt)
                    throw new InvalidDataException(webNotice);
                using (var request = new HttpRequestMessage(method, url))
                {
                    request.Headers.Accept.ParseAdd(accept);
                    return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                }
            }

            private static async Task<byte[]> Read(HttpResponseMessage response, int limit, CancellationToken token)
            {
                Require(response.Content != null, "GitHub 返回了空内容。");
                Require(!(response.Content.Headers.ContentLength > limit), "发布内容超过允许大小。");
                using (token.Register(response.Dispose))
                using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var output = new MemoryStream())
                {
                    var buffer = new byte[Math.Min(limit + 1, 32768)];
                    int n;
                    while ((n = await stream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
                    {
                        Require(output.Length + n <= limit, "下载超过预期大小。");
                        output.Write(buffer, 0, n);
                    }
                    return output.ToArray();
                }
            }

            private static string Header(HttpResponseMessage response, string name) =>
                response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

            // A plain 403 may be an access denial. Never treat that alone as permission to switch sources.
            private static string RateLimit(HttpResponseMessage response, DateTimeOffset now, out DateTimeOffset until)
            {
                until = now;
                int code = (int)response.StatusCode;
                bool exhausted = Header(response, "X-RateLimit-Remaining") == "0";
                // The last successful API response can already signal the next quota window.
                if (code != 403 && code != 429 && !(code == 200 && exhausted)) return null;
                var retry = response.Headers.RetryAfter;
                if (code == 403 && !exhausted && retry == null) return null;

                if (retry?.Date != null) until = retry.Date.Value;
                if (retry?.Delta != null && retry.Delta.Value <= DateTimeOffset.MaxValue - now)
                    until = now + retry.Delta.Value;
                if ((exhausted || retry == null) && long.TryParse(Header(response, "X-RateLimit-Reset"),
                    NumberStyles.None, CultureInfo.InvariantCulture, out var epoch) &&
                    epoch <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                {
                    var reset = DateTimeOffset.FromUnixTimeSeconds(epoch);
                    if (reset > until) until = reset;
                }

                string reason = exhausted ? "匿名请求额度已用完" : "请求过于频繁";
                string notice = code == 200 ? "本次查询已用完 GitHub 匿名额度。" : $"GitHub 限流（HTTP {code}），{reason}。";
                if (until > now) return notice + "预计恢复时间 " +
                    until.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) + "。";
                until = now.AddMinutes(1);
                return notice + "未提供有效恢复时间，请至少等待 1 分钟。";
            }

            private void Expect(HttpResponseMessage response, HttpStatusCode expected, string step, bool web = true)
            {
                if (response.StatusCode == expected) return;
                if (web && (response.StatusCode == HttpStatusCode.Forbidden || (int)response.StatusCode == 429))
                {
                    webNotice = RateLimit(response, clock(), out webRetryAt);
                    if (webNotice != null) throw new InvalidDataException(step + "时遇到" + webNotice);
                }
                var message = step + "失败，HTTP " + (int)response.StatusCode + "。";
                if (response.StatusCode == HttpStatusCode.Forbidden)
                    message += "访问被拒绝，请核对网络代理和访问权限。";
                if (response.StatusCode == HttpStatusCode.NotFound)
                    message += "暂未找到公开稳定版或对应发布文件。";
                throw new InvalidDataException(message);
            }

            // Secondary limits may have neither Retry-After nor a depleted primary quota.
            // Never display the body (it may contain the user's public IP).
            private static async Task<bool> SecondaryLimit(HttpResponseMessage response, CancellationToken token)
            {
                if (response.Content?.Headers.ContentType?.MediaType != "application/json") return false;
                try
                {
                    var bytes = await Read(response, 8192, token).ConfigureAwait(false);
                    var parser = new JavaScriptSerializer { MaxJsonLength = 8192, RecursionLimit = 8 };
                    var data = parser.DeserializeObject(Encoding.UTF8.GetString(bytes)) as Dictionary<string, object>;
                    return data != null && data.TryGetValue("message", out var value) && value is string message &&
                        message.StartsWith("You have exceeded a secondary rate limit", StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is InvalidOperationException ||
                    ex is IOException || ex is HttpRequestException || ex is OperationCanceledException || ex is FormatException)
                {
                    return false;
                }
            }

            // Leave time within the panel's overall timeout to check the public release site.
            private async Task<Result> Api(CancellationToken token)
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(12));
                    using (var response = await Send(HttpMethod.Get, Latest, "application/vnd.github+json", timeout.Token)
                        .ConfigureAwait(false))
                    {
                        limitNotice = RateLimit(response, clock(), out retryAt);
                        if (response.StatusCode == HttpStatusCode.Forbidden && limitNotice == null &&
                            await SecondaryLimit(response, timeout.Token).ConfigureAwait(false))
                        {
                            retryAt = clock().AddMinutes(1);
                            limitNotice = "GitHub 二次限流（HTTP 403），未提供恢复时间，请至少等待 1 分钟。";
                        }
                        token.ThrowIfCancellationRequested();
                        if (limitNotice != null && response.StatusCode != HttpStatusCode.OK) return null;
                        if ((int)response.StatusCode >= 500 && (int)response.StatusCode <= 599) return null;
                        Expect(response, HttpStatusCode.OK, "查询 GitHub API", web: false);
                        var bytes = await Read(response, 1024 * 1024, timeout.Token).ConfigureAwait(false);
                        try
                        {
                            var release = Parse(new UTF8Encoding(false, true).GetString(bytes));
                            return new Result(release, limitNotice == null ? "GitHub API" : limitNotice + "\r\nGitHub API");
                        }
                        catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is FormatException)
                        {
                            throw new InvalidDataException("GitHub API 返回的发布信息格式无效。");
                        }
                    }
                }
            }

            // Only consume the canonical redirect as data. No arbitrary URL from the response is followed.
            private async Task<Version> LatestTag(CancellationToken token)
            {
                using (var response = await Send(HttpMethod.Get, Releases + "latest", "text/html", token).ConfigureAwait(false))
                {
                    Expect(response, HttpStatusCode.Redirect, "查询 GitHub 发布页");
                    const string prefix = Releases + "tag/";
                    var link = response.Headers.Location?.OriginalString ?? "";
                    Require(link.StartsWith(prefix, StringComparison.Ordinal), "GitHub 最新版本链接不属于指定仓库。");
                    return ParseTag(link.Substring(prefix.Length));
                }
            }

            private async Task<HttpResponseMessage> FileResponse(Version version, string name, HttpMethod method,
                CancellationToken token)
            {
                var response = await Send(method, AssetUrl(version, name), "application/octet-stream", token).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.Redirect) return response;
                Uri cdn;
                using (response)
                {
                    cdn = response.Headers.Location;
                    Require(ValidRedirect(cdn), "GitHub 发布文件重定向地址不受信任。");
                }
                return await Send(method, cdn.OriginalString, "application/octet-stream", token).ConfigureAwait(false);
            }

            private async Task<string> Manifest(Version version, CancellationToken token)
            {
                using (var response = await FileResponse(version, "SHA256SUMS", HttpMethod.Get, token).ConfigureAwait(false))
                {
                    Expect(response, HttpStatusCode.OK, "读取 SHA256SUMS");
                    var bytes = await Read(response, 512, token).ConfigureAwait(false);
                    // Exact two-entry ASCII format emitted by .github/workflows/build.yml.
                    var match = Regex.Match(Encoding.ASCII.GetString(bytes),
                        @"\A([a-f0-9]{64})  OpennessDesk\.exe\n[a-f0-9]{64}  LICENSE\n\z");
                    Require(match.Success, "发布校验清单格式错误，已拒绝更新。");
                    return match.Groups[1].Value.ToUpperInvariant();
                }
            }

            private async Task<Release> WebRelease(CancellationToken token)
            {
                var version = await LatestTag(token).ConfigureAwait(false);
                var digest = await Manifest(version, token).ConfigureAwait(false);
                using (var response = await FileResponse(version, Asset, HttpMethod.Head, token).ConfigureAwait(false))
                {
                    Expect(response, HttpStatusCode.OK, "核对发布文件大小");
                    long size = response.Content?.Headers.ContentLength ?? 0;
                    Require(size > 0 && size <= MaxAsset, "发布文件大小无效。");
                    return new Release(version, digest, (int)size);
                }
            }

            private bool Fresh(DateTimeOffset now) => cached != null && now >= checkedAt &&
                now - checkedAt < TimeSpan.FromMinutes(5) && (limitNotice == null || now < retryAt);

            internal async Task<Result> Check(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                var now = clock();
                if (Fresh(now)) return new Result(cached.Release, "缓存 · " + cached.Detail);
                cached = null;
                Result result = null;
                if (limitNotice == null || now >= retryAt)
                {
                    limitNotice = null;
                    try { result = await Api(token).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException ||
                        ex is IOException || ex is ObjectDisposedException)
                    {
                        // Transport failure or API-only timeout. Invalid metadata never selects another source.
                        token.ThrowIfCancellationRequested();
                    }
                }
                token.ThrowIfCancellationRequested();
                if (result == null)
                {
                    string reason = limitNotice ?? "GitHub API 暂时不可用。";
                    try
                    {
                        var release = await WebRelease(token).ConfigureAwait(false);
                        result = new Result(release, reason + "\r\n备用来源 · GitHub 发布页及 SHA256SUMS");
                    }
                    catch (Exception ex) when (ex is InvalidDataException || ex is HttpRequestException || ex is IOException)
                    {
                        token.ThrowIfCancellationRequested();
                        throw new InvalidDataException(reason + "备用查询失败。" +
                            (ex is InvalidDataException ? ex.Message : "请检查网络后重试。"));
                    }
                }
                token.ThrowIfCancellationRequested();
                checkedAt = clock();
                cached = new Result(result.Release, result.Detail + " · 查询于 " +
                    checkedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture));
                return cached;
            }

            internal async Task<byte[]> Download(Release offered, CancellationToken token)
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    Require(offered != null && offered.Version > Current && offered == cached?.Release, Changed);
                    if (Fresh(clock()))
                    {
                        // Even with a fresh offer, recheck the stable tag and manifest before fetching bytes.
                        Require(await LatestTag(token).ConfigureAwait(false) == offered.Version, Changed);
                        Require(await Manifest(offered.Version, token).ConfigureAwait(false) == offered.Digest, Changed);
                    }
                    else
                    {
                        var latest = (await Check(token).ConfigureAwait(false)).Release;
                        Require(latest.Version == offered.Version && latest.Size == offered.Size &&
                            latest.Digest == offered.Digest, Changed);
                    }
                    using (var response = await FileResponse(offered.Version, Asset, HttpMethod.Get, token).ConfigureAwait(false))
                    {
                        Expect(response, HttpStatusCode.OK, "下载发布文件");
                        long? size = response.Content?.Headers.ContentLength;
                        Require(!size.HasValue || size == offered.Size, "下载大小与发布信息不一致。");
                        byte[] bytes = await Read(response, offered.Size, token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        Verify(bytes, offered);
                        return bytes;
                    }
                }
                catch (Exception ex)
                {
                    cached = null;
                    token.ThrowIfCancellationRequested();
                    if (ex is HttpRequestException || ex is IOException)
                        throw new InvalidDataException("下载请求失败，请核对网络后重新检查更新。");
                    throw;
                }
            }
        }
    }
}
