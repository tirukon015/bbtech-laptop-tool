using System;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BBTech.Core.Export;
using BBTech.Core.Models;

namespace BBTech.Core.Integration
{
    /// <summary>
    /// Real HTTP connector to the ITMS /api/devices/requests endpoint.
    /// Provides idempotent submissions using the submission's RequestId.
    /// Captures safe diagnostics (without secrets) and exposes rich HTTP status details.
    /// </summary>
    public sealed class HttpItmsConnector : ItmsConnectorBase
    {
        private readonly Func<string> _baseUrlProvider;
        private readonly Func<string> _apiKeyProvider;
        private readonly HttpMessageHandler _customHandler;
        private readonly Action<string> _diagnosticLogger;

        public HttpItmsConnector(
            Func<string> baseUrlProvider,
            Func<string> apiKeyProvider,
            HttpMessageHandler customHandler = null,
            Action<string> diagnosticLogger = null)
        {
            _baseUrlProvider = baseUrlProvider ?? (() => "");
            _apiKeyProvider = apiKeyProvider ?? (() => "");
            _customHandler = customHandler;
            _diagnosticLogger = diagnosticLogger;
        }

        /// <summary>Shared by every sending; its own time limit is not used (each request has its own).</summary>
        private static readonly HttpClient SharedClient = new HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

        /// <summary>How the key is presented, as the Hub's API profile says: API_KEY in <see cref="AuthHeader"/>, BEARER or BASIC.</summary>
        public string AuthType { get; set; } = "API_KEY";
        public string AuthHeader { get; set; } = "x-itms-api-key";
        public string AuthUser { get; set; } = "";
        public int TimeoutSeconds { get; set; } = 15;

        public override bool IsEnabled
        {
            get
            {
                var url = _baseUrlProvider();
                var key = _apiKeyProvider();
                return !string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(key);
            }
        }

        public override async Task<ItmsSendResult> SendDeviceAsync(ItmsSubmission submission)
        {
            if (submission == null)
            {
                return ItmsSendResult.Failed("No submission payload provided.");
            }

            if (!IsEnabled)
            {
                return ItmsSendResult.NotEnabled();
            }

            var requestId = submission.RequestId;

            string jsonPayload;
            if (submission.Detection != null)
            {
                jsonPayload = ItmsPayload.BuildInspectionPayload(submission.Detection, requestId, traceability: submission.Traceability, salesChannel: submission.SalesChannel);
            }
            else
            {
                var root = new JsonObject
                {
                    { "schema_version", "1.0" },
                    { "request_id", requestId },
                    { "source", "bbtech-laptop-tool" },
                    { "tool_version", "1.0.0" },
                    { "inspection_date", DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
                    { "inspection_time", DateTime.UtcNow.ToString("HH:mm:ss", CultureInfo.InvariantCulture) },
                    { "overall_result", "DETECTED" },
                    { "device", submission.Device.ToJsonObject() },
                };
                if (BBTech.Core.Testing.SalesChannels.Normalize(submission.SalesChannel) != null) root.Add("fc_shp", BBTech.Core.Testing.SalesChannels.Normalize(submission.SalesChannel));
                if (submission.Traceability != null) { root.Add("bbtech_traceability", submission.Traceability); root.Add("traceability_sha256", submission.TraceabilitySha256); }
                jsonPayload = JsonWriter.Serialize(root);
            }

            return await SendJsonAsync(requestId, jsonPayload, submission.Detection?.ToolVersion).ConfigureAwait(false);
        }

        /// <summary>Null when the address may be used; otherwise why not. ITMS is reached over HTTPS only (plain HTTP to this computer is for tests).</summary>
        public static string AddressProblem(string baseUrl)
        {
            if (!Uri.TryCreate((baseUrl ?? "").Trim(), UriKind.Absolute, out Uri u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp))
                return "The ITMS address from the Inspection Hub is not valid. Ask your administrator to check API management.";
            if (u.Scheme != Uri.UriSchemeHttps && !u.IsLoopback)
                return "The ITMS address from the Inspection Hub does not use a secure connection (HTTPS), so nothing was sent. Ask your administrator to check API management.";
            return null;
        }

        /// <summary>
        /// Sends an already built contract 1.0 payload. A waiting request is sent again with exactly the text it was
        /// first built with, so ITMS sees the same request id and does not add the laptop twice.
        /// </summary>
        public async Task<ItmsSendResult> SendJsonAsync(string requestId, string jsonPayload, string toolVersion = null)
        {
            if (!IsEnabled) return ItmsSendResult.NotEnabled();
            var baseUrl = (_baseUrlProvider() ?? "").Trim().TrimEnd('/');
            var apiKey = (_apiKeyProvider() ?? "").Trim();
            string addressProblem = AddressProblem(baseUrl);
            if (addressProblem != null) return ItmsSendResult.Failed(addressProblem, serverCode: "INSECURE_ADDRESS");
            var endpoint = baseUrl + "/api/devices/requests";

            var sw = Stopwatch.StartNew();

            try
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }

                // One connection pool for every sending of this run: the connection to ITMS stays open, so a second
                // laptop (or a retry) does not pay for the name lookup and the TCP and TLS handshakes again. The key
                // travels in this one request's headers only, never in the shared client.
                var client = _customHandler != null ? new HttpClient(_customHandler, false) : SharedClient;
                using (var limit = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(3, Math.Min(120, TimeoutSeconds)))))
                using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint))
                {
                    var version = toolVersion;
                    request.Headers.TryAddWithoutValidation("User-Agent", "BBTech-LaptopTool/" + (string.IsNullOrEmpty(version) ? "1.0.0" : version));
                    if (AuthType == "BEARER") request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
                    else if (AuthType == "BASIC") request.Headers.TryAddWithoutValidation("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes((AuthUser ?? "") + ":" + apiKey)));
                    else request.Headers.TryAddWithoutValidation(string.IsNullOrEmpty(AuthHeader) ? "x-itms-api-key" : AuthHeader, apiKey);
                    request.Headers.ExpectContinue = false;   // no extra round trip before the body is sent

                    request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                    using (var response = await client.SendAsync(request, limit.Token).ConfigureAwait(false))
                    {
                        sw.Stop();
                        var elapsedMs = sw.ElapsedMilliseconds;
                        var responseBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        int statusCode = (int)response.StatusCode;
                        string reason = response.ReasonPhrase ?? "";

                        // Parse server error and machine code if present in JSON
                        string serverError = null;
                        var errMatch = Regex.Match(responseBody, @"""error""\s*:\s*""([^""]+)""");
                        if (errMatch.Success) serverError = errMatch.Groups[1].Value;
                        if (string.IsNullOrEmpty(serverError))
                        {
                            var msgMatch = Regex.Match(responseBody, @"""message""\s*:\s*""([^""]+)""");
                            if (msgMatch.Success) serverError = msgMatch.Groups[1].Value;
                        }

                        string serverCode = null;
                        var codeMatch = Regex.Match(responseBody, @"""code""\s*:\s*""([^""]+)""");
                        if (codeMatch.Success) serverCode = codeMatch.Groups[1].Value;

                        string safeDiag = string.Format(
                            CultureInfo.InvariantCulture,
                            "ITMS HTTP POST {0} -> Status: {1} ({2}), Elapsed: {3}ms, RequestId: {4}, Code: {5}",
                            endpoint,
                            statusCode,
                            reason,
                            elapsedMs,
                            requestId,
                            Regex.IsMatch(serverCode ?? "", "^[A-Za-z0-9_]{1,40}$") ? serverCode : "NONE");   // never the answer's text: it can repeat what was sent

                        _diagnosticLogger?.Invoke(safeDiag);

                        // 1. HTTP 200–299: Success
                        if (response.IsSuccessStatusCode)
                        {
                            long reqNo = 0;
                            var reqNoMatch = Regex.Match(responseBody, @"""request_no""\s*:\s*(\d+)");
                            if (reqNoMatch.Success) long.TryParse(reqNoMatch.Groups[1].Value, out reqNo);

                            string status = "";
                            var statusMatch = Regex.Match(responseBody, @"""status""\s*:\s*""([^""]+)""");
                            if (statusMatch.Success) status = statusMatch.Groups[1].Value;

                            string receipt = reqNo > 0 ? "Request #" + reqNo : "Received";
                            string msg = reqNo > 0
                                ? (status == "already_received" ? "Already received by ITMS as Request #" + reqNo : "Queued in ITMS as Request #" + reqNo)
                                : "Successfully received by ITMS.";

                            var received = ItmsSendResult.Received(receipt, msg, statusCode, safeDiag);
                            var echo = System.Text.RegularExpressions.Regex.Match(responseBody ?? "", @"""traceability_sha256""\s*:\s*""([A-Fa-f0-9]{64})""");
                            if (echo.Success) received.EchoedTraceabilitySha256 = echo.Groups[1].Value.ToLowerInvariant();
                            return received;
                        }

                        // 2. HTTP 401 / 403: Authentication failure (client credential issue, not retryable)
                        if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                        {
                            return ItmsSendResult.Failed(
                                "ITMS authentication failed (HTTP " + statusCode + "). ITMS did not accept this USB's authorization. Please contact the system administrator.",
                                statusCode,
                                "UNAUTHORIZED",
                                isRetryable: false,
                                diagnosticSummary: safeDiag);
                        }

                        // 3. HTTP 400 / 413 / 422: Validation or payload rejected (client issue, do not blind-retry)
                        if (statusCode == 400 || statusCode == 413 || statusCode == 422)
                        {
                            string errDetail = !string.IsNullOrEmpty(serverError)
                                ? serverError
                                : "Validation rejected by ITMS (HTTP " + statusCode + ").";
                            return ItmsSendResult.Rejected(errDetail, statusCode, serverCode, safeDiag);
                        }

                        // 4. HTTP 503: Service Unavailable / Misconfigured (transient / retryable with detailed diagnostics)
                        if (statusCode == 503)
                        {
                            string msg;
                            if (serverCode == "SERVER_MISCONFIGURED")
                            {
                                msg = "ITMS is temporarily unavailable (HTTP 503 SERVER_MISCONFIGURED): " +
                                      (!string.IsNullOrEmpty(serverError) ? serverError : "the server is not configured to accept Laptop Tool submissions.") +
                                      " Check ITMS server configuration or try again later.";
                            }
                            else if (!string.IsNullOrEmpty(serverError))
                            {
                                msg = string.Format(
                                    CultureInfo.InvariantCulture,
                                    "ITMS is temporarily unavailable (HTTP 503{0}): {1}. Try again later.",
                                    !string.IsNullOrEmpty(serverCode) ? " " + serverCode : "",
                                    serverError);
                            }
                            else
                            {
                                msg = "ITMS is temporarily unavailable (HTTP 503 Service Unavailable). The service may be restarting or undergoing maintenance. Try again later.";
                            }

                            return ItmsSendResult.Failed(msg, statusCode, serverCode, isRetryable: true, diagnosticSummary: safeDiag);
                        }

                        // 5. HTTP 500 / 502: Internal Server Error / Bad Gateway (retryable with existing request ID)
                        if (statusCode == 500 || statusCode == 502)
                        {
                            string msg = !string.IsNullOrEmpty(serverError)
                                ? string.Format(CultureInfo.InvariantCulture, "ITMS server error (HTTP {0}{1}): {2}. Try again.", statusCode, !string.IsNullOrEmpty(serverCode) ? " " + serverCode : "", serverError)
                                : string.Format(CultureInfo.InvariantCulture, "ITMS server error (HTTP {0} {1}). Try again; resending the same request is safe.", statusCode, reason);

                            return ItmsSendResult.Failed(msg, statusCode, serverCode, isRetryable: true, diagnosticSummary: safeDiag);
                        }

                        // 6. HTTP 504: Gateway Timeout (retryable)
                        if (statusCode == 504)
                        {
                            return ItmsSendResult.Failed(
                                "ITMS gateway timed out (HTTP 504 Gateway Timeout). The server took too long to respond. Try again.",
                                statusCode,
                                serverCode ?? "GATEWAY_TIMEOUT",
                                isRetryable: true,
                                diagnosticSummary: safeDiag);
                        }

                        // 7. Other HTTP status codes
                        string genericMsg = !string.IsNullOrEmpty(serverError)
                            ? string.Format(CultureInfo.InvariantCulture, "ITMS responded with HTTP {0} ({1}): {2}", statusCode, reason, serverError)
                            : string.Format(CultureInfo.InvariantCulture, "ITMS responded with HTTP {0} ({1}).", statusCode, reason);

                        return ItmsSendResult.Failed(genericMsg, statusCode, serverCode, isRetryable: false, diagnosticSummary: safeDiag);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                sw.Stop();
                string diag = string.Format(CultureInfo.InvariantCulture, "ITMS HTTP POST {0} -> Timed out after {1}ms, RequestId: {2}", endpoint, sw.ElapsedMilliseconds, requestId);
                _diagnosticLogger?.Invoke(diag);
                return ItmsSendResult.Failed(
                    "The connection to ITMS timed out. Check the internet connection and try again.",
                    httpStatusCode: null,
                    serverCode: "TIMEOUT",
                    isRetryable: true,
                    diagnosticSummary: diag);
            }
            catch (HttpRequestException ex)
            {
                sw.Stop();
                string diag = string.Format(CultureInfo.InvariantCulture, "ITMS HTTP POST {0} -> Network error after {1}ms, RequestId: {2}, Message: {3}", endpoint, sw.ElapsedMilliseconds, requestId, ex.Message);
                _diagnosticLogger?.Invoke(diag);
                return ItmsSendResult.Failed(
                    "ITMS could not be reached. Check the internet connection and try again.",
                    httpStatusCode: null,
                    serverCode: "NETWORK_ERROR",
                    isRetryable: true,
                    diagnosticSummary: diag);
            }
            catch (Exception ex)
            {
                sw.Stop();
                string diag = string.Format(CultureInfo.InvariantCulture, "ITMS HTTP POST {0} -> Unexpected error after {1}ms, RequestId: {2}, Message: {3}", endpoint, sw.ElapsedMilliseconds, requestId, ex.Message);
                _diagnosticLogger?.Invoke(diag);
                return ItmsSendResult.Failed(
                    "The laptop could not be sent to ITMS because of an unexpected problem. Try again; the details are in the application log.",
                    httpStatusCode: null,
                    serverCode: "UNEXPECTED",
                    isRetryable: false,
                    diagnosticSummary: diag);
            }
        }

        private static string TruncateSafe(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string clean = Regex.Replace(text, @"\s+", " ").Trim();
            if (clean.Length <= maxLen) return clean;
            return clean.Substring(0, maxLen) + "…";
        }

        public override Task<ItmsSendResult> SendBatchAsync(ItmsBatchPayload batch) =>
            Task.FromResult(ItmsSendResult.Failed("Batch submission is not supported. Submissions are processed one laptop at a time."));

        public override Task<ItmsSendResult> GetStatusAsync(string requestId) =>
            Task.FromResult(ItmsSendResult.RequestSent("Waiting for ITMS to confirm receipt."));
    }
}
