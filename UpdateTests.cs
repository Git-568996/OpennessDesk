using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        // No transport underneath this handler. Record unexpected requests even if the
        // caller turns the handler exception into the failure the test is expecting.
        private sealed class UpdateScript : HttpMessageHandler
        {
            private readonly Queue<(string Request, HttpResponseMessage Reply)> steps =
                new Queue<(string, HttpResponseMessage)>();
            private string unexpected;
            internal Action<HttpRequestMessage> OnRequest;

            internal void Expect(string url, HttpResponseMessage reply, string method = "GET") =>
                steps.Enqueue((method + " " + url, reply));

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                string actual = request.Method.Method + " " + request.RequestUri.AbsoluteUri;
                if (steps.Count == 0 || steps.Peek().Request != actual)
                {
                    unexpected = actual;
                    throw new InvalidOperationException("Unexpected request " + actual);
                }
                var reply = steps.Dequeue().Reply;
                OnRequest?.Invoke(request);
                token.ThrowIfCancellationRequested();
                return Task.FromResult(reply);
            }

            internal void Done() => Check(unexpected == null && steps.Count == 0,
                "update requests: unexpected " + unexpected + ", pending " + steps.Count);
        }

        private static void UpdateChecks()
        {
            const string api = "https://api.github.com/repos/Git-568996/OpennessDesk/releases/latest";
            const string web = "https://github.com/Git-568996/OpennessDesk/releases/";
            const string latest = web + "latest", tag = web + "tag/v65000.1.0";
            const string files = web + "download/v65000.1.0/", sums = files + "SHA256SUMS", exe = files + "OpennessDesk.exe";
            const string cdn = "https://release-assets.githubusercontent.com/github-production-release-asset/1/12345678-1234-1234-1234-123456789abc";
            const string payload = "abc", digest = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
            string manifest = digest + "  OpennessDesk.exe\n" + new string('0', 64) + "  LICENSE\n";
            const string json = "{\"tag_name\":\"v65000.1.0\",\"draft\":false,\"prerelease\":false," +
                "\"assets\":[{\"name\":\"OpennessDesk.exe\",\"state\":\"uploaded\",\"size\":3," +
                "\"digest\":\"sha256:" + digest + "\",\"browser_download_url\":\"" + exe + "\"}]}";
            var now = new DateTimeOffset(2031, 1, 21, 12, 23, 34, TimeSpan.Zero);
            var token = CancellationToken.None;
            HttpResponseMessage Reply(int code, string text = "") => new HttpResponseMessage((HttpStatusCode)code) {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text))
            };
            HttpResponseMessage Redirect(string url)
            {
                var response = Reply(302);
                response.Headers.Location = new Uri(url);
                return response;
            }
            HttpResponseMessage Head(long size)
            {
                var response = Reply(200);
                response.Content.Headers.ContentLength = size;
                return response;
            }
            HttpResponseMessage Limit(int code = 429)
            {
                var response = Reply(code);
                if (code == 429) response.Headers.Add("Retry-After", "600");
                else
                {
                    response.Headers.Add("X-RateLimit-Remaining", "0");
                    response.Headers.Add("X-RateLimit-Reset", now.AddMinutes(10).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
                }
                return response;
            }
            void Scenario(Action<UpdateScript, Updates.Source> run)
            {
                var http = new UpdateScript();
                using (var source = new Updates.Source(http, () => now))
                {
                    run(http, source);
                    http.Done();
                }
            }
            Updates.Result Read(Updates.Source source) => source.Check(token).GetAwaiter().GetResult();
            byte[] Fetch(Updates.Source source, Updates.Release offer) => source.Download(offer, token).GetAwaiter().GetResult();

            foreach (int code in new[] { 403, 429 })
                Scenario((http, source) => {
                    void Fallback()
                    {
                        http.Expect(latest, Redirect(tag));
                        http.Expect(sums, Redirect(cdn));
                        http.Expect(cdn, Reply(200, manifest));
                        http.Expect(exe, Head(payload.Length), "HEAD");
                    }
                    http.Expect(api, Limit(code));
                    Fallback();
                    var initial = Read(source);
                    string reset = now.AddMinutes(10).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                    Check(initial.Release.Url == exe && initial.Release.Size == 3 && initial.Release.Digest == digest.ToUpperInvariant() &&
                        initial.Detail.Contains("备用") && initial.Detail.Contains("限流") && initial.Detail.Contains(reset),
                        "fallback source and local reset time for " + code);
                    now = now.AddSeconds(299);
                    Check(Read(source).Detail.Contains("缓存"), "cached release before five minutes");
                    http.Done();
                    now = now.AddSeconds(2);
                    Fallback();
                    Check(Read(source).Detail.Contains("备用"), "cache expired during cooldown");
                    now = now.AddMinutes(6);
                    http.Expect(api, Reply(200, json));
                    Check(Read(source).Detail.Contains("API"), "API resumes after cooldown");
                });

            Scenario((http, source) => {
                var ok = Reply(200, json);
                ok.Headers.Add("X-RateLimit-Remaining", "0");
                ok.Headers.Add("X-RateLimit-Reset", now.AddMinutes(15).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
                http.Expect(api, ok);
                Check(Read(source).Detail.Contains("用完"), "last successful request warns about quota");
                now = now.AddMinutes(6);
                http.Expect(latest, Redirect(tag));
                http.Expect(sums, Reply(200, manifest));
                const string signed = cdn + "?key=fixture&test=only";
                http.Expect(exe, Redirect(signed), "HEAD");
                http.Expect(signed, Head(3), "HEAD");
                var result = Read(source);
                Check(result.Detail.Contains("备用") && !result.Detail.Contains("key="), "fallback during full API quota");
                http.Expect(latest, Redirect(tag));
                http.Expect(sums, Reply(200, manifest));
                http.Expect(exe, Redirect(signed));
                http.Expect(signed, Reply(200, payload));
                Check(Fetch(source, result.Release).SequenceEqual(Encoding.UTF8.GetBytes(payload)), "fallback download");
            });

            Scenario((http, source) => {
                http.Expect(api, Limit());
                http.Expect(latest, Reply(429));
                for (int i = 0; i < 2; i++)
                {
                    try { Read(source); throw new Exception("unexpected release"); }
                    catch (InvalidDataException ex)
                    {
                        Check(ex.Message.Contains("限流") && ex.Message.Contains("备用") && ex.Message.Contains("1 分钟"),
                            "fallback failure retains both notices and delays recheck");
                    }
                }
                now = now.AddSeconds(61);
                http.Expect(latest, Redirect(tag));
                http.Expect(sums, Reply(200, manifest));
                http.Expect(exe, Head(3), "HEAD");
                Check(Read(source).Release.Url == exe, "independent quota windows");
            });

            foreach (string transient in new[] { "server", "network", "date" })
                Scenario((http, source) => {
                    var response = Reply(transient == "date" ? 429 : 503);
                    if (transient == "date")
                        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(now.AddHours(1));
                    if (transient == "network")
                        http.OnRequest = request => {
                            if (request.RequestUri.AbsoluteUri == api) throw new HttpRequestException("fixture");
                        };
                    http.Expect(api, response);
                    http.Expect(latest, Redirect(tag));
                    http.Expect(sums, Reply(200, manifest));
                    http.Expect(exe, Head(3), "HEAD");
                    string detail = Read(source).Detail;
                    Check(detail.Contains("备用") && (transient != "date" ||
                        detail.Contains(now.AddHours(1).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture))),
                        "transient API error " + transient);
                });

            foreach (string step in new[] { api, exe })
                Scenario((http, source) => {
                    using (var stop = new CancellationTokenSource())
                    {
                        http.OnRequest = r => { if (r.RequestUri.AbsoluteUri == step) stop.Cancel(); };
                        http.Expect(api, Reply(200, json));
                        if (step == api)
                            Reject<OperationCanceledException>(() => source.Check(stop.Token).GetAwaiter().GetResult());
                        else
                        {
                            var offer = Read(source).Release;
                            http.Expect(latest, Redirect(tag));
                            http.Expect(sums, Reply(200, manifest));
                            http.Expect(exe, Reply(200, payload));
                            Reject<OperationCanceledException>(() => source.Download(offer, stop.Token).GetAwaiter().GetResult());
                        }
                    }
                });

            Scenario((http, source) => {
                var secondary = Reply(403, "{\"message\":\"You have exceeded a secondary rate limit. PRIVATE\"}");
                secondary.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
                http.Expect(api, secondary);
                http.Expect(latest, Redirect(tag));
                http.Expect(sums, Reply(200, manifest));
                http.Expect(exe, Head(3), "HEAD");
                var result = Read(source);
                Check(result.Detail.Contains("二次限流") && !result.Detail.Contains("PRIVATE"), "redacted secondary limit");
            });

            foreach (int code in new[] { 403, 404, 200 })
                Scenario((http, source) => {
                    var denied = Reply(code, "{\"message\":\"Forbidden\"}");
                    denied.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
                    http.Expect(api, denied);
                    Reject<InvalidDataException>(() => Read(source));
                });

            foreach (string fault in new[] { "repo", "query", "duplicate", "format", "host", "hops", "size", "missing", "partial" })
                Scenario((http, source) => {
                    http.Expect(api, Limit());
                    http.Expect(latest, Redirect(fault == "repo" ? tag.Replace("Git-568996", "other") :
                        fault == "query" ? tag + "?next=other" : tag));
                    switch (fault)
                    {
                        case "duplicate": http.Expect(sums, Reply(200, manifest.Replace("LICENSE", "OpennessDesk.exe"))); break;
                        case "format": http.Expect(sums, Reply(200, manifest.Replace("  ", " "))); break;
                        case "host": http.Expect(sums, Redirect(cdn.Replace(".com/", ".com.example.org/"))); break;
                        case "hops":
                            http.Expect(sums, Redirect(cdn));
                            http.Expect(cdn, Redirect(cdn));
                            break;
                        case "missing":
                        case "partial":
                        case "size":
                            http.Expect(sums, Reply(200, manifest));
                            http.Expect(exe, fault == "missing" ? new HttpResponseMessage(HttpStatusCode.OK) :
                                fault == "partial" ? Reply(206) : Head(16 * 1024 * 1024 + 1), "HEAD");
                            break;
                    }
                    Reject<InvalidDataException>(() => Read(source));
                });

            foreach (string test in new[] { "fresh", "expired", "version", "digest", "tamper", "size", "cancel" })
                Scenario((http, source) => {
                    http.Expect(api, Reply(200, json));
                    var offer = Read(source).Release;
                    if (test == "cancel")
                    {
                        Reject<OperationCanceledException>(() => source.Download(offer, new CancellationToken(true)).GetAwaiter().GetResult());
                        return;
                    }
                    if (test == "expired")
                    {
                        now = now.AddMinutes(6);
                        http.Expect(api, Reply(200, json));
                    }
                    else
                    {
                        http.Expect(latest, Redirect(test == "version" ? tag.Replace("65000", "65001") : tag));
                        if (test != "version")
                            http.Expect(sums, Reply(200, test == "digest" ? manifest.Replace(digest, new string('a', 64)) : manifest));
                    }
                    if (test == "fresh" || test == "expired")
                    {
                        http.Expect(exe, Redirect(cdn));
                        http.Expect(cdn, Reply(200, payload));
                        Check(Fetch(source, offer).SequenceEqual(Encoding.UTF8.GetBytes(payload)), "verified download " + test);
                        return;
                    }
                    if (test == "tamper" || test == "size") http.Expect(exe, Reply(200, test == "tamper" ? "abd" : "abcd"));
                    Reject<InvalidDataException>(() => Fetch(source, offer));
                    http.Done();
                    http.Expect(api, Reply(200, json));
                    Check(Read(source).Release.Url == exe, "failed download clears cache " + test);
                });
        }
    }
}
