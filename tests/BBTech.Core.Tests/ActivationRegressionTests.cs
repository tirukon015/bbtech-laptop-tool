using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// Activation must fail loudly and safely, never silently. Versions 1.8.0 and 2.0.0 could not activate at all because
    /// the activation screen read WPF text boxes from a worker thread; the source rule below keeps that from returning.
    /// The Hub-side cases (valid, wrong, reused, expired, rate-limited, revoked codes) are in the server tests.
    /// </summary>
    public sealed class ActivationRegressionTests
    {
        private sealed class Handler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _f;
            public Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> f) { _f = f; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => _f(r, ct);
        }

        private static HttpClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> f, TimeSpan? timeout = null)
            => new HttpClient(new Handler(f)) { Timeout = timeout ?? TimeSpan.FromSeconds(30) };

        private static HttpResponseMessage Json(HttpStatusCode code, string json) =>
            new HttpResponseMessage(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        [Fact]
        public async Task HubUnavailable_IsAnError_NotASilentSuccess()
        {
            var http = Client((r, ct) => throw new HttpRequestException("No connection could be made"));
            await Assert.ThrowsAsync<HttpRequestException>(() => PlatformSyncClient.EnrollAsync("https://hub.test", "ABCD-EFGH-JKLM", "2.1.1", http));
        }

        [Fact]
        public async Task ATimeout_IsAnError()
        {
            var http = Client(async (r, ct) => { await Task.Delay(TimeSpan.FromSeconds(10), ct); return Json(HttpStatusCode.OK, "{}"); }, TimeSpan.FromMilliseconds(200));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PlatformSyncClient.EnrollAsync("https://hub.test", "ABCD-EFGH-JKLM", "2.1.1", http));
        }

        [Theory]
        [InlineData("not json at all")]
        [InlineData("{\"registration_id\":\"BBT-USB-0001\",\"generation\":1}")]                                     // no credential
        [InlineData("{\"registration_id\":\"nonsense\",\"api_key\":\"0123456789abcdef0123456789\",\"generation\":1}")] // bad id
        [InlineData("{\"registration_id\":\"BBT-USB-0001\",\"api_key\":\"0123456789abcdef0123456789\",\"generation\":0}")]
        public async Task AMalformedSuccessReply_IsRefused_AndNothingIsAccepted(string body)
        {
            var http = Client((r, ct) => Task.FromResult(Json(HttpStatusCode.OK, body)));
            await Assert.ThrowsAsync<SyncRefusedException>(() => PlatformSyncClient.EnrollAsync("https://hub.test", "ABCD-EFGH-JKLM", "2.1.1", http));
        }

        [Fact]
        public async Task ARefusedCode_CarriesTheHubsMessage()
        {
            var http = Client((r, ct) => Task.FromResult(Json(HttpStatusCode.BadRequest, "{\"error\":\"INVALID_CODE\",\"message\":\"This code is not valid, already used or expired.\"}")));
            var ex = await Assert.ThrowsAsync<SyncRefusedException>(() => PlatformSyncClient.EnrollAsync("https://hub.test", "ABCD-EFGH-JKLM", "2.1.1", http));
            Assert.Contains("already used or expired", ex.Message);
        }

        [Theory]
        [InlineData("http://inspection.example")]   // plain HTTP to a remote host
        [InlineData("ftp://127.0.0.1")]
        [InlineData("")]
        public async Task OnlyHttpsOrLocalTestAddresses_AreAccepted(string url)
        {
            var http = Client((r, ct) => throw new InvalidOperationException("must not be called"));
            await Assert.ThrowsAsync<ArgumentException>(() => PlatformSyncClient.EnrollAsync(url, "ABCD-EFGH-JKLM", "2.1.1", http));
        }

        [Fact]
        public async Task AValidReply_IsAccepted()
        {
            string sent = null;
            var http = Client(async (r, ct) =>
            {
                sent = await r.Content.ReadAsStringAsync();
                return Json(HttpStatusCode.OK, "{\"registration_id\":\"BBT-USB-0007\",\"api_key\":\"test-only-key-0123456789abcdef\",\"generation\":3,\"label\":\"Bench\"}");
            });
            var e = await PlatformSyncClient.EnrollAsync("https://hub.test/", "ABCD-EFGH-JKLM", "2.1.1", http);
            Assert.Equal("BBT-USB-0007", e.RegistrationId.ToString());
            Assert.Equal(3, e.Generation);
            Assert.Contains("\"code\":\"ABCD-EFGH-JKLM\"", sent);
        }

        /// <summary>
        /// Source rule: no Task.Run(...) in the desktop app may read a WPF control's value inside its lambda (that throws
        /// "The calling thread cannot access this object"). Read the value first, on the UI thread.
        /// </summary>
        [Fact]
        public void NoDesktopCode_ReadsWpfControlValues_InsideTaskRun()
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            while (root != null && !Directory.Exists(Path.Combine(root, "src", "BBTech.LaptopTool"))) root = Path.GetDirectoryName(root);
            Assert.NotNull(root);
            var offenders = new System.Collections.Generic.List<string>();
            foreach (var file in Directory.GetFiles(Path.Combine(root, "src", "BBTech.LaptopTool"), "*.cs", SearchOption.AllDirectories)
                                          .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)))
            {
                string src = File.ReadAllText(file);
                foreach (Match m in Regex.Matches(src, @"Task\.Run\("))
                {
                    int depth = 0, i = m.Index + m.Length - 1, end = -1;
                    for (; i < src.Length; i++)
                    {
                        if (src[i] == '(') depth++;
                        else if (src[i] == ')' && --depth == 0) { end = i; break; }
                    }
                    if (end < 0) continue;
                    string body = src.Substring(m.Index, end - m.Index);
                    if (Regex.IsMatch(body, @"\b\w+\.(Text|IsChecked|SelectedItem|SelectedValue|SelectedIndex|Password)\b(?!\s*=)"))
                        offenders.Add(Path.GetFileName(file) + " line " + (src.Take(m.Index).Count(c => c == '\n') + 1));
                }
            }
            Assert.True(offenders.Count == 0, "Task.Run reads a WPF control value: " + string.Join(", ", offenders));
        }
    }
}
