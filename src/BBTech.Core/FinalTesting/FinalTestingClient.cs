using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BBTech.Core.Integration;
using BBTech.Core.Records;

namespace BBTech.Core.FinalTesting
{
    /// <summary>The error codes of the ITMS Final Testing API (contract v1), and the ones this program adds for what never reached ITMS.</summary>
    public static class FinalCode
    {
        public const string Unauthorized = "UNAUTHORIZED";
        public const string PersonNotRecognised = "PERSON_NOT_RECOGNISED";
        public const string PersonLocked = "PERSON_LOCKED";
        public const string NotPermitted = "NOT_PERMITTED";
        public const string LaptopNotFound = "LAPTOP_NOT_FOUND";
        public const string SerialMismatch = "SERIAL_MISMATCH";
        public const string RecordConflict = "RECORD_CONFLICT";
        public const string StageNotAllowed = "STAGE_NOT_ALLOWED";
        public const string NotApproved = "NOT_APPROVED";
        public const string FinalTestNotPassed = "FINAL_TEST_NOT_PASSED";
        public const string AlreadyDelivered = "ALREADY_DELIVERED";
        public const string ValidationError = "VALIDATION_ERROR";
        public const string InvalidJson = "INVALID_JSON";
        public const string NotSupported = "NOT_SUPPORTED";
        public const string ServerError = "SERVER_ERROR";
        // Added by this program.
        public const string NetworkError = "NETWORK_ERROR";
        public const string Timeout = "TIMEOUT";
        /// <summary>ITMS answered, but not in the form of the contract. Never treated as success.</summary>
        public const string BadAnswer = "BAD_ANSWER";
        public const string NotAuthorized = "NOT_AUTHORIZED";
        public const string InsecureAddress = "INSECURE_ADDRESS";
        /// <summary>The same request is already on its way; nothing was sent a second time.</summary>
        public const string Busy = "BUSY";
        /// <summary>This program's own rules stopped the request before it was sent.</summary>
        public const string NotAllowedHere = "NOT_ALLOWED_HERE";

        public const string NotSupportedSentence = "This ITMS does not support Final Testing updates yet. Nothing was changed in ITMS. Ask your administrator to update ITMS.";

        /// <summary>The sentence staff read for an answer that is not a success. Never an address, a key or a personal code.</summary>
        public static string Sentence(string code, int? httpStatus, string itmsSentence)
        {
            string said = Clean(itmsSentence);
            string says = said.Length > 0 ? " ITMS says: " + said : "";
            switch (code)
            {
                case Unauthorized: return "ITMS did not accept this USB's authorization. Nothing was changed in ITMS. Ask your administrator to check the ITMS connection in the Inspection Hub.";
                case PersonNotRecognised: return "ITMS did not recognise this login and personal code. Check both and try again.";
                case PersonLocked: return "Too many wrong tries: ITMS has locked this personal code for now. Ask your administrator.";
                case NotPermitted: return "ITMS does not allow this person to do this step." + says;
                case LaptopNotFound: return "ITMS no longer finds this laptop. Nothing was changed. Find the laptop in ITMS again.";
                case SerialMismatch: return "ITMS has a different hardware serial on record for this laptop. Nothing was updated. Check that this is the right laptop." + says;
                case RecordConflict: return "ITMS already has this record with other content, or for another laptop. Nothing was changed." + says;
                case StageNotAllowed: return "ITMS does not allow this step at the laptop's current stage." + says;
                case NotApproved: return "Final QC has not approved this laptop in ITMS yet, so it cannot be marked as shipped." + says;
                case FinalTestNotPassed: return "The Final Testing of this laptop is not passed in ITMS, so it cannot be marked as shipped." + says;
                case AlreadyDelivered: return "ITMS shows this laptop as already delivered. Nothing was changed." + says;
                case ValidationError: return "ITMS did not accept the content." + (says.Length > 0 ? says : " Check the answers and try again.");
                case InvalidJson: return "ITMS could not read what this program sent. Nothing was changed. Tell your administrator.";
                case NotSupported: return NotSupportedSentence;
                case ServerError: return "ITMS had a problem and did not confirm anything. Try again: sending the same again is safe.";
                case NetworkError: return "ITMS could not be reached. Check the internet connection and try again: sending the same again is safe.";
                case Timeout: return "ITMS did not answer in time. Try again: sending the same again is safe.";
                case BadAnswer: return "ITMS answered in a way this program does not understand, so nothing is shown as done. Try again, or tell your administrator.";
                default:
                    return "ITMS did not confirm this (HTTP " + (httpStatus == null ? "none" : httpStatus.Value.ToString(CultureInfo.InvariantCulture)) + ")." + says;
            }
        }

        /// <summary>One line of ITMS's own sentence, short enough for the screen.</summary>
        internal static string Clean(string text)
        {
            string t = Regex.Replace(text ?? "", @"\s+", " ").Trim();
            return t.Length > 300 ? t.Substring(0, 300) : t;
        }
    }

    /// <summary>The outcome of one request to ITMS. <see cref="Ok"/> is true only when ITMS answered HTTP 2xx with "success": true.</summary>
    public sealed class FinalReply<T> where T : class
    {
        public bool Ok { get; set; }
        public T Value { get; set; }
        /// <summary>The contract's code, or one of this program's own (<see cref="FinalCode"/>). Empty on success.</summary>
        public string Code { get; set; } = "";
        /// <summary>The sentence for staff. Empty on success.</summary>
        public string Message { get; set; } = "";
        public int? HttpStatus { get; set; }
        /// <summary>
        /// True when it is not known whether ITMS processed the request (no connection, time-out, server fault, an answer
        /// that could not be read). The same request must then be sent again with the same ids. False means ITMS clearly
        /// refused it, or it was never sent.
        /// </summary>
        public bool Unconfirmed { get; set; }

        public static FinalReply<T> Fail(string code, string message, int? http = null, bool unconfirmed = false) =>
            new FinalReply<T> { Ok = false, Code = code ?? "", Message = message ?? "", HttpStatus = http, Unconfirmed = unconfirmed };

        internal FinalReply<TOther> As<TOther>() where TOther : class =>
            new FinalReply<TOther> { Ok = false, Code = Code, Message = Message, HttpStatus = HttpStatus, Unconfirmed = Unconfirmed };
    }

    /// <summary>The request bodies of the contract. Field names here are the contract's; nothing else is sent.</summary>
    public static class FinalRequests
    {
        private static Dictionary<string, object> New() => new Dictionary<string, object>(StringComparer.Ordinal);
        private static object NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        private static object TextMap(IDictionary<string, string> m) => m.ToDictionary(kv => kv.Key, kv => (object)kv.Value, StringComparer.Ordinal);

        /// <summary>At least one of the three. Never a model name.</summary>
        public static Dictionary<string, object> Lookup(string deviceId, string stockId, string hwSerial)
        {
            var b = New();
            if (!string.IsNullOrWhiteSpace(deviceId)) b["device_id"] = deviceId.Trim();
            if (!string.IsNullOrWhiteSpace(stockId)) b["stock_id"] = stockId.Trim();
            if (!string.IsNullOrWhiteSpace(hwSerial)) b["hw_serial"] = hwSerial.Trim();
            if (b.Count == 0) throw new ArgumentException("A lookup needs an ITMS laptop ID, a Stock ID or a hardware serial.");
            return b;
        }

        public static Dictionary<string, object> Person(string login, string code) => new Dictionary<string, object>(StringComparer.Ordinal) { ["login"] = (login ?? "").Trim(), ["code"] = code ?? "" };

        private static Dictionary<string, object> Signed(PersonCredential who) => Person(who.Login, who.Code);

        public static Dictionary<string, object> Submit(FinalTestingRecord r, PersonCredential tester)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));
            if (tester == null) throw new ArgumentNullException(nameof(tester));
            var b = New();
            b["record_id"] = r.RecordId;
            b["device_id"] = r.DeviceId;
            b["stock_id"] = r.StockId;
            b["hw_serial"] = r.HwSerial ?? "";
            b["tester"] = Signed(tester);
            b["result"] = r.Result;
            b["checklist"] = TextMap(FinalChecklist.CleanAnswers(r.Checklist, r.Answers));
            b["remarks"] = TextMap(FinalChecklist.CleanRemarks(r.Checklist, r.Remarks));
            b["notes"] = NullIfEmpty(r.Notes);
            b["issues"] = NullIfEmpty(r.Issues);
            b["return_stage"] = r.Result == FinalResult.Fail && !r.Sold ? NullIfEmpty(r.ReturnStage) : null;
            b["tested_at"] = r.TestedAt;
            b["tool"] = new Dictionary<string, object>(StringComparer.Ordinal) { ["version"] = r.ToolVersion ?? "", ["computer"] = r.Computer ?? "", ["usb"] = r.Usb ?? "" };
            b["results"] = (r.ToolResults ?? new List<FinalEvidence>()).Select(e => (object)new Dictionary<string, object>(StringComparer.Ordinal)
                { ["id"] = e.TestId, ["label"] = e.Label, ["status"] = e.Status, ["detail"] = e.Detail.Length > 300 ? e.Detail.Substring(0, 300) : e.Detail }).ToList();
            return b;
        }

        public static Dictionary<string, object> Ship(FinalTestingRecord r, PersonCredential op)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));
            if (op == null) throw new ArgumentNullException(nameof(op));
            var b = New();
            b["event_id"] = r.Shipment.EventId;
            b["device_id"] = r.DeviceId;
            b["stock_id"] = r.StockId;
            b["hw_serial"] = r.HwSerial ?? "";
            b["check_id"] = r.CheckId;
            b["record_id"] = NullIfEmpty(r.ShipRecordId);
            b["operator"] = Signed(op);
            b["remarks"] = NullIfEmpty(r.Shipment.Remarks);
            b["shipped_at"] = r.Shipment.ShippedAt;
            return b;
        }
    }

    /// <summary>
    /// Talks to <c>&lt;ITMS address&gt;/api/devices/final-testing/&lt;operation&gt;</c>, directly from this program, with
    /// the same address and key as Send to ITMS. The Inspection Hub never receives these bodies. Nothing is treated as
    /// done unless ITMS answered HTTP 2xx with "success": true. Log lines carry the operation, the status and the
    /// code only: never a body, a login or a personal code.
    /// </summary>
    public sealed class FinalTestingClient
    {
        public const string Path = "/api/devices/final-testing/";

        private readonly Func<string> _baseUrl;
        private readonly Func<string> _apiKey;
        private readonly HttpMessageHandler _handler;
        private readonly Action<string> _log;
        private static readonly HttpClient Shared = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        public FinalTestingClient(Func<string> baseUrlProvider, Func<string> apiKeyProvider, HttpMessageHandler customHandler = null, Action<string> diagnosticLogger = null)
        {
            _baseUrl = baseUrlProvider ?? (() => "");
            _apiKey = apiKeyProvider ?? (() => "");
            _handler = customHandler;
            _log = diagnosticLogger;
        }

        /// <summary>The client for the ITMS website the Inspection Hub gave this USB (address and key in memory only).</summary>
        public static FinalTestingClient For(ItmsAuthorization auth, HttpMessageHandler customHandler = null, Action<string> diagnosticLogger = null)
        {
            if (auth == null) throw new ArgumentNullException(nameof(auth));
            return new FinalTestingClient(() => auth.BaseUrl, () => auth.ApiKey, customHandler, diagnosticLogger)
                { AuthType = auth.AuthType, AuthHeader = auth.AuthHeader, AuthUser = auth.AuthUser, TimeoutSeconds = auth.TimeoutSeconds };
        }

        public string AuthType { get; set; } = "API_KEY";
        public string AuthHeader { get; set; } = "x-itms-api-key";
        public string AuthUser { get; set; } = "";
        public int TimeoutSeconds { get; set; } = 15;
        public string ToolVersion { get; set; } = "";

        public bool IsEnabled => !string.IsNullOrWhiteSpace(_baseUrl()) && !string.IsNullOrWhiteSpace(_apiKey());

        public async Task<FinalReply<FinalLookup>> LookupAsync(string deviceId, string stockId, string hwSerial)
        {
            var raw = await PostAsync("lookup", FinalRequests.Lookup(deviceId, stockId, hwSerial)).ConfigureAwait(false);
            if (!raw.Ok) return raw.As<FinalLookup>();
            return new FinalReply<FinalLookup> { Ok = true, HttpStatus = raw.HttpStatus, Value = FinalLookup.From(raw.Value) };
        }

        public async Task<FinalReply<ItmsPerson>> PersonAsync(string login, string code)
        {
            var raw = await PostAsync("person", FinalRequests.Person(login, code)).ConfigureAwait(false);
            if (!raw.Ok) return raw.As<ItmsPerson>();
            var person = ItmsPerson.From(J.O(raw.Value, "person"));
            if (person == null || person.Id.Length == 0) return FinalReply<ItmsPerson>.Fail(FinalCode.BadAnswer, FinalCode.Sentence(FinalCode.BadAnswer, raw.HttpStatus, null), raw.HttpStatus);
            return new FinalReply<ItmsPerson> { Ok = true, HttpStatus = raw.HttpStatus, Value = person };
        }

        public async Task<FinalReply<FinalSubmitAnswer>> SubmitAsync(FinalTestingRecord record, PersonCredential tester)
        {
            var raw = await PostAsync("submit", FinalRequests.Submit(record, tester)).ConfigureAwait(false);
            if (!raw.Ok) return raw.As<FinalSubmitAnswer>();
            var answer = FinalSubmitAnswer.From(raw.Value);
            // A success without the round it made is not a confirmation: the same record is sent again.
            if (answer.Round == null || answer.Round.CheckId.Length == 0 || answer.Next.Length == 0)
                return FinalReply<FinalSubmitAnswer>.Fail(FinalCode.BadAnswer, FinalCode.Sentence(FinalCode.BadAnswer, raw.HttpStatus, null), raw.HttpStatus, unconfirmed: true);
            return new FinalReply<FinalSubmitAnswer> { Ok = true, HttpStatus = raw.HttpStatus, Value = answer };
        }

        public async Task<FinalReply<FinalShipAnswer>> ShipAsync(FinalTestingRecord record, PersonCredential op)
        {
            var raw = await PostAsync("ship", FinalRequests.Ship(record, op)).ConfigureAwait(false);
            if (!raw.Ok) return raw.As<FinalShipAnswer>();
            var answer = FinalShipAnswer.From(raw.Value);
            if (answer.Shipment == null || answer.Shipment.ShipmentId.Length == 0)
                return FinalReply<FinalShipAnswer>.Fail(FinalCode.BadAnswer, FinalCode.Sentence(FinalCode.BadAnswer, raw.HttpStatus, null), raw.HttpStatus, unconfirmed: true);
            return new FinalReply<FinalShipAnswer> { Ok = true, HttpStatus = raw.HttpStatus, Value = answer };
        }

        private static FinalReply<Dictionary<string, object>> Failed(string code, int? http, string itmsSentence, bool unconfirmed) =>
            FinalReply<Dictionary<string, object>>.Fail(code, FinalCode.Sentence(code, http, itmsSentence), http, unconfirmed);

        private async Task<FinalReply<Dictionary<string, object>>> PostAsync(string operation, Dictionary<string, object> body)
        {
            if (!IsEnabled) return FinalReply<Dictionary<string, object>>.Fail(FinalCode.NotAuthorized, "The ITMS connection details are not available. Connect to the internet so the Inspection Hub can confirm this USB, then try again.");
            string baseUrl = (_baseUrl() ?? "").Trim().TrimEnd('/');
            string apiKey = (_apiKey() ?? "").Trim();
            string addressProblem = HttpItmsConnector.AddressProblem(baseUrl);
            if (addressProblem != null) return FinalReply<Dictionary<string, object>>.Fail(FinalCode.InsecureAddress, addressProblem);
            string endpoint = baseUrl + Path + operation;
            string json = CanonicalJson.Write(body);
            var sw = Stopwatch.StartNew();
            try
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
                var client = _handler != null ? new HttpClient(_handler, false) : Shared;
                using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(3, Math.Min(120, TimeoutSeconds)))))
                using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint))
                {
                    request.Headers.TryAddWithoutValidation("User-Agent", "BBTech-LaptopTool/" + (string.IsNullOrEmpty(ToolVersion) ? "1.0.0" : ToolVersion));
                    request.Headers.TryAddWithoutValidation("Accept", "application/json");
                    if (AuthType == "BEARER") request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
                    else if (AuthType == "BASIC") request.Headers.TryAddWithoutValidation("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes((AuthUser ?? "") + ":" + apiKey)));
                    else request.Headers.TryAddWithoutValidation(string.IsNullOrEmpty(AuthHeader) ? "x-itms-api-key" : AuthHeader, apiKey);
                    request.Headers.ExpectContinue = false;
                    request.Content = new StringContent(json, Encoding.UTF8, "application/json");

                    using (var response = await client.SendAsync(request, limit.Token).ConfigureAwait(false))
                    {
                        string text = response.Content == null ? "" : await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        int status = (int)response.StatusCode;
                        Dictionary<string, object> answer = null;
                        try { answer = CanonicalJson.ParseLenient(text ?? "") as Dictionary<string, object>; }
                        catch (FormatException) { /* not JSON: handled by the status below */ }
                        string code = J.S(answer, "code").Trim();
                        string said = J.S(answer, "error");
                        Log(operation, status, code, sw.ElapsedMilliseconds);

                        if (status >= 200 && status < 300)
                        {
                            if (answer != null && J.B(answer, "success")) return new FinalReply<Dictionary<string, object>> { Ok = true, Value = answer, HttpStatus = status };
                            // HTTP 2xx without "success": true is never shown as done.
                            return Failed(FinalCode.BadAnswer, status, said, unconfirmed: true);
                        }

                        // An older ITMS has no such route: its "not found" page is not JSON, or carries no laptop code.
                        if (status == 501 || status == 405 || code == FinalCode.NotSupported ||
                            (status == 404 && code != FinalCode.LaptopNotFound))
                            return Failed(FinalCode.NotSupported, status, null, unconfirmed: false);

                        if (status >= 500) return Failed(code.Length > 0 && code != FinalCode.ServerError ? code : FinalCode.ServerError, status, said, unconfirmed: true);
                        if (status == 408 || status == 429) return Failed(FinalCode.Timeout, status, said, unconfirmed: true);

                        if (code.Length == 0)
                            code = status == 401 ? FinalCode.Unauthorized : status == 403 ? FinalCode.NotPermitted : status == 423 ? FinalCode.PersonLocked
                                 : status == 422 ? FinalCode.ValidationError : status == 400 ? FinalCode.InvalidJson : "";
                        return Failed(code, status, said, unconfirmed: false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                Log(operation, null, FinalCode.Timeout, sw.ElapsedMilliseconds);
                return Failed(FinalCode.Timeout, null, null, unconfirmed: true);
            }
            catch (HttpRequestException)
            {
                Log(operation, null, FinalCode.NetworkError, sw.ElapsedMilliseconds);
                return Failed(FinalCode.NetworkError, null, null, unconfirmed: true);
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is InvalidOperationException || ex is System.Net.Sockets.SocketException)
            {
                Log(operation, null, FinalCode.NetworkError, sw.ElapsedMilliseconds);
                return Failed(FinalCode.NetworkError, null, null, unconfirmed: true);
            }
        }

        private void Log(string operation, int? status, string code, long ms)
        {
            if (_log == null) return;
            string safe = Regex.IsMatch(code ?? "", "^[A-Za-z0-9_]{1,40}$") ? code : "NONE";   // never the answer's text: it can repeat what was sent
            _log("ITMS Final Testing " + operation + " -> " + (status == null ? "no answer" : "HTTP " + status.Value.ToString(CultureInfo.InvariantCulture)) + ", code " + safe + ", " + ms.ToString(CultureInfo.InvariantCulture) + " ms");
        }
    }
}
