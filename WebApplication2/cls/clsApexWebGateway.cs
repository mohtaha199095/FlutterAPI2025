using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using static WebApplication2.MainClasses.clsEnum;

namespace WebApplication2.cls
{
    /// <summary>appsettings "CardTerminals:ApexWeb". Defaults match the WCF service shown in ApexECR doc v1.07.</summary>
    public class ApexWebSettings
    {
        public string ServiceNamespace { get; set; } = "http://tempuri.org/";
        public string DataNamespace { get; set; } = "http://schemas.datacontract.org/2004/07/";
        public string ContractName { get; set; } = "IEcrComInterface";
        public string RequestParameterName { get; set; } = "webReq";
        /// <summary>Read SOAP actions, parameter names and field order from the server's ?singleWsdl / ?wsdl.</summary>
        public bool DiscoverWsdl { get; set; } = true;
        public int ConnectTimeoutSec { get; set; } = 10;
        public string VoidTransactionType { get; set; } = "VOID";
    }

    /// <summary>
    /// Section 5: ApexECR web service (SOAP 1.1, WCF). The server routes the request to the terminal by TID.
    /// Requests are written by hand because the WSDL is not part of the vendor document; when the server publishes
    /// its WSDL the contract (actions, parameter names, field order, field types) is read from it.
    /// WCF DataContract fields must arrive in schema order (alphabetical by default) — out-of-order fields are dropped silently.
    /// </summary>
    public class ApexWebGateway : IPaymentTerminalGateway
    {
        public const string HttpClientName = "ApexWeb";
        const string SoapEnvelopeNs = "http://schemas.xmlsoap.org/soap/envelope/";
        const string XsiNs = "http://www.w3.org/2001/XMLSchema-instance";
        static readonly TimeSpan ContractTtl = TimeSpan.FromHours(1);
        static readonly TimeSpan MissingContractTtl = TimeSpan.FromMinutes(5);

        readonly IHttpClientFactory _http;
        readonly ILogger<ApexWebGateway> _logger;
        readonly ApexWebSettings _settings;
        readonly ConcurrentDictionary<string, (ApexWebContract Contract, DateTime At)> _contracts =
            new ConcurrentDictionary<string, (ApexWebContract, DateTime)>(StringComparer.OrdinalIgnoreCase);

        public ApexWebGateway(IHttpClientFactory http, IConfiguration configuration, ILogger<ApexWebGateway> logger)
        {
            _http = http;
            _logger = logger;
            _settings = configuration?.GetSection("CardTerminals:ApexWeb").Get<ApexWebSettings>() ?? new ApexWebSettings();
        }

        public bool SupportsCancel => true;

        // ------------------------------------------------------------------ gateway

        public async Task<TerminalHealthResult> HealthCheckAsync(TerminalContext t, CancellationToken ct)
        {
            string invalid = ValidateConfig(t);
            if (invalid != null) return new TerminalHealthResult { IsOnline = false, Message = invalid };

            var sw = Stopwatch.StartNew();
            string endpoint = t.Terminal.SoapEndpointUrl.Trim();
            int? httpStatus;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(t.Terminal.AckTimeoutSec, 5) + 10));
                using var response = await Client().GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                httpStatus = (int)response.StatusCode;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                return new TerminalHealthResult { IsOnline = false, Message = "ApexECR server not reachable: " + Describe(ex), LatencyMs = sw.ElapsedMilliseconds };
            }
            long latency = sw.ElapsedMilliseconds;

            ApexWebContract contract = await ContractAsync(endpoint, ct, refresh: true);
            var message = new StringBuilder("ApexECR server reachable (HTTP " + httpStatus + ")");
            if (contract.Discovered)
            {
                if (!contract.HasSoap11Binding)
                    return new TerminalHealthResult
                    {
                        IsOnline = false,
                        LatencyMs = latency,
                        Message = "The ApexECR service does not offer a SOAP 1.1 (basicHttpBinding) endpoint. Ask Apex for the basic HTTP endpoint URL.",
                    };
                string[] missing = new[] { "Sale", "Enquiry", "CancelLastRequest" }.Where(op => !contract.Actions.ContainsKey(op)).ToArray();
                if (missing.Length > 0)
                    return new TerminalHealthResult
                    {
                        IsOnline = false,
                        LatencyMs = latency,
                        Message = "The service at this URL is not ApexECR (missing operations: " + string.Join(", ", missing) + ").",
                    };
                message.Append(" · service description read");
            }
            else
            {
                message.Append(" · service description not published, using the documented contract");
            }
            if (endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                message.Append(" · warning: not using HTTPS");
            return new TerminalHealthResult { IsOnline = true, Message = message.ToString(), LatencyMs = latency };
        }

        public Task<TerminalTxnResult> SaleAsync(TerminalContext t, TerminalSaleRequest r, Action<TerminalMirrorMessage> onMessage, CancellationToken ct) =>
            FinancialAsync(t, "SALE", r.Amount, r.CurrencyDecimals, r.InvoiceNumber, r.EcrReference, null, r.UserName, r.UserFullName, r.ReceiptNote, onMessage, ct);

        public Task<TerminalTxnResult> RefundAsync(TerminalContext t, TerminalSaleRequest r, Action<TerminalMirrorMessage> onMessage, CancellationToken ct) =>
            FinancialAsync(t, "REFUND", r.Amount, r.CurrencyDecimals, r.InvoiceNumber, r.EcrReference, null, r.UserName, r.UserFullName, r.ReceiptNote, onMessage, ct);

        public Task<TerminalTxnResult> VoidAsync(TerminalContext t, string posInvoiceNumber, string ecrRef, CancellationToken ct) =>
            FinancialAsync(t, string.IsNullOrWhiteSpace(_settings.VoidTransactionType) ? "VOID" : _settings.VoidTransactionType.Trim(),
                null, t.Terminal.CurrencyDecimals, null, ecrRef, posInvoiceNumber, null, null, null, null, ct);

        public async Task<TerminalSettleResult> SettleAsync(TerminalContext t, string ecrRef, CancellationToken ct)
        {
            string invalid = ValidateConfig(t);
            if (invalid != null) return new TerminalSettleResult { IsApproved = false, ResponseText = invalid };

            var request = new SoapFields { ["Config"] = ConfigFields(t, null, null) };
            SoapCallResult call = await CallAsync(t, "Settlement", request, LongTimeout(t), ct);
            if (call.Kind != SoapCallKind.Response)
                return new TerminalSettleResult { IsApproved = false, ResponseText = call.Error, RawResponseMasked = call.RawResponseMasked };

            bool webOk = IsWebSuccess(call.Field("WebResponseStatus"));
            string posStatus = call.Field("PosRespStatus");
            return new TerminalSettleResult
            {
                IsApproved = webOk && (string.IsNullOrEmpty(posStatus) || posStatus == "1"),
                ResponseCode = call.Field("PosRespCode"),
                ResponseText = webOk ? call.Field("PosRespText") : NonEmpty(call.Field("WebResponseErrorDesc"), "Settlement failed."),
                BatchNumber = call.Field("PosBatchNumber"),
                RawResponseMasked = call.RawResponseMasked,
            };
        }

        /// <summary>Enquiry needs the terminal invoice number and RRN (from the result or the cashier's slip); no reference lookup exists on the web interface.</summary>
        public async Task<TerminalTxnResult> GetStatusAsync(TerminalContext t, RecoveryQuery q, CancellationToken ct)
        {
            string invoice = q?.PosInvoiceNumber?.Trim() ?? "";
            string rrn = q?.Rrn?.Trim() ?? "";
            if (invoice.Length == 0 || rrn.Length == 0)
                return TerminalTxnResult.Unknown("Enter the terminal invoice number and RRN from the card slip to check this payment.");
            string invalid = ValidateConfig(t);
            if (invalid != null) return TerminalTxnResult.Unknown(invalid);

            var request = new SoapFields
            {
                ["Config"] = ConfigFields(t, null, null),
                ["OrigAuthCode"] = "",
                ["OrigInvoiceNumber"] = invoice,
                ["OrigRrn"] = rrn,
                ["Printer"] = PrinterFields(t, "", q.EcrReference, null),
            };
            SoapCallResult call = await CallAsync(t, "Enquiry", request, LongTimeout(t), ct);
            if (call.Kind != SoapCallKind.Response)
                return WithRaw(TerminalTxnResult.Unknown(call.Error), call);

            TerminalTxnResult mapped = MapFinancial(call);
            if (mapped.Outcome != TerminalOutcome.Approved && mapped.Outcome != TerminalOutcome.Declined && mapped.Outcome != TerminalOutcome.Cancelled
                && !IsWebSuccess(call.Field("WebResponseStatus")))
                return WithRaw(TerminalTxnResult.Unknown(NonEmpty(call.Field("WebResponseErrorDesc"), "Transaction not found on the terminal.")), call);

            TerminalTxnResult result = mapped;
            string returnedInvoice = call.Field("PosInvoiceNumber");
            if (!string.IsNullOrEmpty(returnedInvoice) && TrimZeros(returnedInvoice) != TrimZeros(invoice))
                return WithRaw(TerminalTxnResult.Unknown("The terminal returned a different transaction (invoice " + returnedInvoice + ")."), call);
            return result;
        }

        public async Task<bool> CancelAsync(TerminalContext t, CancellationToken ct)
        {
            if (ValidateConfig(t) != null) return false;
            var request = new SoapFields { ["Config"] = ConfigFields(t, null, null) };
            SoapCallResult call = await CallAsync(t, "CancelLastRequest", request, TimeSpan.FromSeconds(Math.Max(t.Terminal.AckTimeoutSec, 5) + 10), ct);
            return call.Kind == SoapCallKind.Response && IsWebSuccess(call.Field("WebResponseStatus"));
        }

        // ------------------------------------------------------------------ financial

        async Task<TerminalTxnResult> FinancialAsync(TerminalContext t, string transactionType, decimal? amount, int currencyDecimals,
            string ecrInvoiceNumber, string ecrReference, string originalInvoiceNumber, string userName, string userFullName,
            string receiptNote, Action<TerminalMirrorMessage> onMessage, CancellationToken ct)
        {
            string invalid = ValidateConfig(t);
            if (invalid != null) return TerminalTxnResult.Fail(invalid);

            var request = new SoapFields
            {
                ["Config"] = ConfigFields(t, userName, userFullName),
                ["Printer"] = PrinterFields(t, ecrInvoiceNumber, ecrReference, receiptNote),
                ["TransactionType"] = transactionType,
            };
            if (amount.HasValue) request["EcrAmount"] = TerminalAmount.Format(amount.Value, currencyDecimals);
            if (!string.IsNullOrWhiteSpace(originalInvoiceNumber)) request["InvoiceNumber"] = Fit(originalInvoiceNumber, 6);

            onMessage?.Invoke(new TerminalMirrorMessage { Title = transactionType, Text = "Follow the instructions on the card terminal" });
            SoapCallResult call = await CallAsync(t, "Sale", request, LongTimeout(t), ct);
            switch (call.Kind)
            {
                case SoapCallKind.NotSent:
                    return WithRaw(TerminalTxnResult.Fail(call.Error), call);
                case SoapCallKind.Unknown:
                    return WithRaw(TerminalTxnResult.Unknown(call.Error), call);
            }

            TerminalTxnResult mapped = MapFinancial(call);
            // The terminal can approve and print, then Apex still returns a failed web status or a
            // broken receipt. A host approval in the same reply is the sale; the web error is not.
            if (mapped.Outcome == TerminalOutcome.Approved || mapped.Outcome == TerminalOutcome.Declined || mapped.Outcome == TerminalOutcome.Cancelled)
            {
                if (!IsWebSuccess(call.Field("WebResponseStatus")))
                    _logger.LogWarning(
                        "ApexECR {Operation} for terminal {TerminalCode}: web status {WebStatus} ({WebError}) ignored because the terminal result is {Outcome} / {PosText}.",
                        transactionType, t.Terminal.Code, call.Field("WebResponseStatus"), call.Field("WebResponseErrorDesc"), mapped.Outcome, call.Field("PosRespText"));
                return mapped;
            }

            if (!IsWebSuccess(call.Field("WebResponseStatus")))
            {
                string desc = NonEmpty(call.Field("WebResponseErrorDesc"), "The ApexECR server could not process the request.");
                // Failed means "never processed" only when the server refused before reaching the terminal;
                // anything else (lost terminal link, cancel race, timeout) may still have charged the card.
                return WithRaw(LooksLikePreSendRejection(desc) && !LooksLikeTimeout(desc)
                    ? TerminalTxnResult.Fail(desc)
                    : TerminalTxnResult.Unknown(desc), call);
            }
            return mapped;
        }

        /// <summary>
        /// Terminal decision first. PosRespStatus 1 is approved and 0 is declined.
        /// If that status is missing or -1, host code 00 or text starting with APPROVAL still counts:
        /// the slip has already printed.
        /// </summary>
        static TerminalTxnResult MapFinancial(SoapCallResult call)
        {
            string posStatus = (call.Field("PosRespStatus") ?? "").Trim();
            string code = (call.Field("PosRespCode") ?? "").Trim();
            string text = call.Field("PosRespText") ?? "";
            TerminalOutcome outcome = ClassifyTerminal(posStatus, code, text);

            var r = new TerminalTxnResult
            {
                Outcome = outcome,
                ResponseCode = Fit(code, 10),
                ResponseText = Fit(outcome == TerminalOutcome.Unknown && string.IsNullOrEmpty(text) ? "The terminal did not report a final result." : text, 200),
                Rrn = Fit(call.Field("PosRRN"), 20),
                AuthCode = Fit(call.Field("PosAuthCode"), 10),
                PosInvoiceNumber = Fit(call.Field("PosInvoiceNumber"), 30),
                BatchNumber = Fit(call.Field("PosBatchNumber"), 10),
                Stan = Fit(call.Field("PosStan"), 10),
                MaskedPan = TerminalAmount.MaskPan(call.Field("PosPan")),
                CardScheme = Fit(call.Field("PosIssuerName"), 30),
                IssuerName = Fit(call.Field("PosIssuerName"), 50),
                EntryMode = EntryMode(call.Field("PosCardEntryModeId")),
                CvmMethod = int.TryParse(call.Field("PosCVMId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int cvm) ? cvm : (int?)null,
                EmvAid = Fit(call.Field("PosEmvAid"), 32),
                EmvAppName = Fit(call.Field("PosEmvAppName"), 50),
                EmvTvr = Fit(call.Field("PosEmvTVR"), 20),
                ReceiptText = NullIfEmpty(call.Field("PosReceipt")?.Trim()),
                RawRequestMasked = call.RawRequestMasked,
                RawResponseMasked = call.RawResponseMasked,
            };
            if (outcome == TerminalOutcome.Unknown) r.ErrorMessage = r.ResponseText;

            if (outcome == TerminalOutcome.Approved &&
                decimal.TryParse(call.Field("PosAmount"), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal approved))
                r.ApprovedAmount = approved;

            string dcc = call.Field("PosDccIndicatorId");
            r.IsDcc = dcc == "3" || string.Equals(dcc, "Y", StringComparison.OrdinalIgnoreCase);
            if (r.IsDcc)
                r.DccJson = JsonSerializer.Serialize(new
                {
                    amount = call.Field("PosDccAmount"),
                    currencyCode = call.Field("PosDccCurrencyCode"),
                    currencySymbol = call.Field("PosDccCurrencySymbol"),
                    rate = call.Field("PosDccRate"),
                    markup = call.Field("PosDccMarkup"),
                    commission = call.Field("PosDccCommission"),
                });
            return r;
        }

        static TerminalOutcome ClassifyTerminal(string posStatus, string code, string text)
        {
            if (posStatus == "1" || posStatus.Equals("true", StringComparison.OrdinalIgnoreCase)
                || posStatus.Equals("approved", StringComparison.OrdinalIgnoreCase))
                return TerminalOutcome.Approved;
            if (posStatus == "0" || posStatus.Equals("false", StringComparison.OrdinalIgnoreCase)
                || posStatus.Equals("declined", StringComparison.OrdinalIgnoreCase))
                return IsCancelText(text) ? TerminalOutcome.Cancelled : TerminalOutcome.Declined;
            if (IsHostApproved(code, text)) return TerminalOutcome.Approved;
            return TerminalOutcome.Unknown;
        }

        static bool IsHostApproved(string code, string text)
        {
            string c = (code ?? "").Trim();
            if (c == "00" || c == "000") return true;
            string t = (text ?? "").Trim();
            if (t.Length == 0) return false;
            if (t.StartsWith("NOT ", StringComparison.OrdinalIgnoreCase)) return false;
            if (t.IndexOf("DECLIN", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (t.IndexOf("FAIL", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            return t.StartsWith("APPROV", StringComparison.OrdinalIgnoreCase);
        }

        static CardEntryMode? EntryMode(string value) =>
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && id >= 0 && id <= 6 ? (CardEntryMode)id : (CardEntryMode?)null;

        static bool IsCancelText(string text) =>
            !string.IsNullOrEmpty(text) && (text.IndexOf("CANCEL", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            text.IndexOf("ABORT", StringComparison.OrdinalIgnoreCase) >= 0);

        static bool LooksLikeTimeout(string text) =>
            !string.IsNullOrEmpty(text) && (text.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            text.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            text.IndexOf("time out", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            text.IndexOf("no response", StringComparison.OrdinalIgnoreCase) >= 0);

        static readonly string[] PreSendRejections =
        {
            "invalid", "mandatory", "required", "missing", "not registered", "not found", "not configured",
            "not connected", "offline", "unreachable", "busy", "unauthori", "authentication", "secure key",
        };

        /// <summary>Validation / terminal-not-available errors the server raises before the terminal sees the request.</summary>
        static bool LooksLikePreSendRejection(string text) =>
            !string.IsNullOrEmpty(text) && PreSendRejections.Any(k => text.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>Doc shows both "Success"/"Failed" and 0/99.</summary>
        internal static bool IsWebSuccess(string status) =>
            string.Equals(status?.Trim(), "Success", StringComparison.OrdinalIgnoreCase) || status?.Trim() == "0";

        // ------------------------------------------------------------------ request fields

        static SoapFields ConfigFields(TerminalContext t, string userName, string userFullName) => new SoapFields
        {
            ["EcrCurrencyCode"] = t.Terminal.CurrencyNumericCode,
            ["EcrTillerFullName"] = Fit(userFullName ?? userName ?? "", 30),
            ["EcrTillerUserName"] = Fit(userName ?? "", 30),
            ["MerchantSecureKey"] = t.SecureKey,
            ["Mid"] = t.Terminal.Mid?.Trim(),
            ["Tid"] = t.Terminal.Tid?.Trim(),
        };

        static SoapFields PrinterFields(TerminalContext t, string invoiceNumber, string referenceNumber, string receiptNote)
        {
            // Apex: 0 does not print the note. 1–4 are print positions (before/after header or footer).
            // A cashier note with mode 0 is printed after the footer so the terminal receives it.
            string note = Fit(receiptNote ?? "", 240);
            int mode = t.Terminal.ReceiptNoteMode;
            if (note.Length > 0 && mode == 0) mode = 4;
            return new SoapFields
            {
                ["EnablePrintPosReceipt"] = new SoapNumberFlag(t.Terminal.PrintPosReceipt),
                ["EnablePrintReceiptNote"] = mode.ToString(CultureInfo.InvariantCulture),
                ["InvoiceNumber"] = Fit(invoiceNumber ?? "", 30),
                ["PrinterWidth"] = (t.Terminal.PrinterWidth > 0 ? t.Terminal.PrinterWidth : 40).ToString(CultureInfo.InvariantCulture),
                ["ReceiptNote"] = note,
                ["ReferenceNumber"] = Fit(referenceNumber ?? "", 30),
            };
        }

        static string ValidateConfig(TerminalContext t)
        {
            var terminal = t?.Terminal;
            if (terminal == null) return "Card terminal not found.";
            if (!Uri.TryCreate(terminal.SoapEndpointUrl?.Trim(), UriKind.Absolute, out Uri uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return "The ApexECR service URL is not valid.";
            if (string.IsNullOrWhiteSpace(terminal.Tid)) return "The terminal ID (TID) is missing.";
            if (string.IsNullOrWhiteSpace(terminal.Mid)) return "The merchant ID (MID) is missing.";
            if (string.IsNullOrWhiteSpace(t.SecureKey)) return "The merchant secure key is missing.";
            if (string.IsNullOrWhiteSpace(terminal.CurrencyNumericCode)) return "The terminal currency code is missing.";
            return null;
        }

        static TimeSpan LongTimeout(TerminalContext t) => TimeSpan.FromSeconds(Math.Clamp(t.Terminal.ResponseTimeoutSec, 10, 120) + 15);

        // ------------------------------------------------------------------ SOAP transport

        HttpClient Client()
        {
            HttpClient client = _http.CreateClient(HttpClientName);
            client.Timeout = Timeout.InfiniteTimeSpan;
            return client;
        }

        async Task<SoapCallResult> CallAsync(TerminalContext t, string operation, SoapFields request, TimeSpan timeout, CancellationToken ct)
        {
            string endpoint = t.Terminal.SoapEndpointUrl.Trim();
            ApexWebContract contract = await ContractAsync(endpoint, ct);
            XDocument envelope = BuildEnvelope(contract, operation, request, _settings);
            string body = envelope.ToString(SaveOptions.DisableFormatting);
            string rawRequestMasked = MaskEnvelope(envelope);
            string action = contract.Actions.TryGetValue(operation, out string discovered)
                ? discovered
                : contract.ServiceNamespace.TrimEnd('/') + "/" + _settings.ContractName + "/" + operation;

            var sw = Stopwatch.StartNew();
            HttpResponseMessage response;
            string text;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeout);
            try
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(body, new UTF8Encoding(false), "text/xml"),
                };
                message.Headers.TryAddWithoutValidation("SOAPAction", "\"" + action + "\"");
                response = await Client().SendAsync(message, linked.Token);
                text = await response.Content.ReadAsStringAsync(linked.Token);
            }
            catch (HttpRequestException ex) when (NeverSent(ex))
            {
                _logger.LogWarning("ApexECR {Operation} for terminal {TerminalCode} not sent: {Reason}", operation, t.Terminal.Code, Describe(ex));
                return SoapCallResult.Failure(SoapCallKind.NotSent, "Cannot connect to the ApexECR server: " + Describe(ex), rawRequestMasked);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning("ApexECR {Operation} for terminal {TerminalCode} timed out after {Seconds}s.", operation, t.Terminal.Code, (int)timeout.TotalSeconds);
                return SoapCallResult.Failure(SoapCallKind.Unknown, "No response from the ApexECR server within " + (int)timeout.TotalSeconds + " seconds.", rawRequestMasked);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && !(ex is OperationCanceledException))
            {
                _logger.LogWarning("ApexECR {Operation} for terminal {TerminalCode} lost the connection: {Reason}", operation, t.Terminal.Code, Describe(ex));
                return SoapCallResult.Failure(SoapCallKind.Unknown, "Connection to the ApexECR server was lost: " + Describe(ex), rawRequestMasked);
            }

            using (response)
            {
                int status = (int)response.StatusCode;
                _logger.LogInformation("ApexECR {Operation} for terminal {TerminalCode}: HTTP {Status} in {Ms} ms.", operation, t.Terminal.Code, status, sw.ElapsedMilliseconds);
                return InterpretResponse(status, text, rawRequestMasked);
            }
        }

        /// <summary>HTTP/SOAP outcome → call kind. Only errors that prove the request was not processed are NotSent.</summary>
        internal static SoapCallResult InterpretResponse(int httpStatus, string text, string rawRequestMasked)
        {
            XDocument doc = null;
            try { if (!string.IsNullOrWhiteSpace(text)) doc = XDocument.Parse(text); } catch (System.Xml.XmlException) { }
            string rawResponseMasked = doc != null ? MaskEnvelope(doc) : MaskRawText(text);

            // The printed receipt sometimes contains a raw "&" or "<", which makes the whole SOAP
            // document unreadable. The approval fields sit before that receipt and can still be read.
            if (doc == null && httpStatus >= 200 && httpStatus <= 299)
            {
                Dictionary<string, string> salvaged = SalvageFields(text);
                if (salvaged != null)
                    return new SoapCallResult
                    {
                        Kind = SoapCallKind.Response,
                        Fields = salvaged,
                        RawRequestMasked = rawRequestMasked,
                        RawResponseMasked = rawResponseMasked,
                    };
            }

            XElement soapBody = doc?.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Body");
            XElement fault = soapBody?.Elements().FirstOrDefault(e => e.Name.LocalName == "Fault");
            if (fault != null)
            {
                string faultCode = Descendant(fault, "faultcode") ?? Descendant(fault, "Value") ?? "";
                string faultText = Descendant(fault, "faultstring") ?? Descendant(fault, "Text") ?? "SOAP fault";
                bool rejected = new[] { "ActionNotSupported", "ContractFilter", "DeserializationFailed", "InvalidMessage", "EndpointNotFound", "BadRequest" }
                    .Any(k => faultCode.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0 || faultText.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);
                return SoapCallResult.Failure(rejected ? SoapCallKind.NotSent : SoapCallKind.Unknown,
                    "ApexECR server error: " + Fit(faultText, 300), rawRequestMasked, rawResponseMasked);
            }

            if (httpStatus == 400 || httpStatus == 401 || httpStatus == 403 || httpStatus == 404 || httpStatus == 405 ||
                httpStatus == 415 || httpStatus == 503)
                return SoapCallResult.Failure(SoapCallKind.NotSent, "The ApexECR server rejected the request (HTTP " + httpStatus + ").", rawRequestMasked, rawResponseMasked);

            XElement operationResponse = soapBody?.Elements().FirstOrDefault();
            if (httpStatus < 200 || httpStatus > 299 || operationResponse == null)
                return SoapCallResult.Failure(SoapCallKind.Unknown, "Unexpected response from the ApexECR server (HTTP " + httpStatus + ").", rawRequestMasked, rawResponseMasked);

            // Result may be flat (Enquiry sample) or nested under CardData / EmvData / DccData (Sale sample).
            XElement result = operationResponse.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith("Result", StringComparison.Ordinal)) ?? operationResponse;
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (XElement leaf in result.Descendants().Where(e => !e.HasElements))
            {
                if (fields.ContainsKey(leaf.Name.LocalName)) continue;
                bool nil = string.Equals((string)leaf.Attribute(XName.Get("nil", XsiNs)), "true", StringComparison.OrdinalIgnoreCase);
                fields[leaf.Name.LocalName] = nil ? "" : leaf.Value.Trim();
            }
            return new SoapCallResult
            {
                Kind = SoapCallKind.Response,
                Fields = fields,
                RawRequestMasked = rawRequestMasked,
                RawResponseMasked = rawResponseMasked,
            };
        }

        /// <summary>Connection could not be opened (DNS, refused, TLS, connect timeout) — the server never received the request.</summary>
        static bool NeverSent(HttpRequestException ex)
        {
            switch (ex.HttpRequestError)
            {
                case HttpRequestError.NameResolutionError:
                case HttpRequestError.ConnectionError:
                case HttpRequestError.SecureConnectionError:
                case HttpRequestError.ProxyTunnelError:
                    return true;
            }
            for (Exception e = ex; e != null; e = e.InnerException)
                if (e is TimeoutException && e.Message.IndexOf("ConnectTimeout", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        static string Describe(Exception ex)
        {
            Exception inner = ex;
            while (inner.InnerException != null && !(inner is TimeoutException)) inner = inner.InnerException;
            return Fit(inner.Message, 200);
        }

        internal static XDocument BuildEnvelope(ApexWebContract contract, string operation, SoapFields request, ApexWebSettings settings)
        {
            XNamespace soap = SoapEnvelopeNs;
            XNamespace service = contract.ServiceNamespace;
            string parameterName = settings.RequestParameterName;
            string rootType = null;
            if (contract.Parameters.TryGetValue(operation, out var parameter))
            {
                parameterName = parameter.Name;
                rootType = parameter.TypeName;
            }

            var parameterElement = new XElement(service + parameterName,
                new XAttribute(XNamespace.Xmlns + "a", contract.DataNamespace),
                new XAttribute(XNamespace.Xmlns + "i", XsiNs));
            AppendFields(parameterElement, contract, rootType, contract.DataNamespace, request);

            return new XDocument(
                new XElement(soap + "Envelope",
                    new XAttribute(XNamespace.Xmlns + "s", SoapEnvelopeNs),
                    new XElement(soap + "Body",
                        new XElement(service + operation, parameterElement))));
        }

        static void AppendFields(XElement parent, ApexWebContract contract, string typeName, string ns, SoapFields fields)
        {
            ApexWebType type = typeName != null && contract.Types.TryGetValue(typeName, out var known) ? known : null;
            XNamespace fieldNs = type?.Namespace ?? ns;
            IEnumerable<string> names = type != null
                ? type.Elements.Select(e => e.Name).Where(fields.ContainsKey)
                : fields.Keys.OrderBy(k => k, StringComparer.Ordinal);

            foreach (string name in names)
            {
                object value = fields[name];
                if (value == null) continue;
                string elementType = type?.Elements.FirstOrDefault(e => e.Name == name).TypeName;
                switch (value)
                {
                    case SoapFields nested:
                        var child = new XElement(fieldNs + name);
                        AppendFields(child, contract, elementType, fieldNs.NamespaceName, nested);
                        parent.Add(child);
                        break;
                    case SoapNumberFlag flag:
                        // Doc shows EnablePrintPosReceipt as bool in the sample and 0–3 in the table: follow the WSDL when known.
                        bool asBoolean = string.Equals(elementType, "boolean", StringComparison.OrdinalIgnoreCase);
                        parent.Add(new XElement(fieldNs + name, asBoolean ? (flag.Value > 0 ? "true" : "false") : flag.Value.ToString(CultureInfo.InvariantCulture)));
                        break;
                    default:
                        parent.Add(new XElement(fieldNs + name, Convert.ToString(value, CultureInfo.InvariantCulture)));
                        break;
                }
            }
        }

        static readonly string[] SecretElements = { "MerchantSecureKey" };

        /// <summary>PCI: secure key hidden, encrypted card blobs removed, PAN masked. Only this form may be stored.</summary>
        internal static string MaskEnvelope(XDocument source)
        {
            var copy = new XDocument(source);
            foreach (XElement e in copy.Descendants().ToList())
            {
                string name = e.Name.LocalName;
                if (SecretElements.Contains(name, StringComparer.OrdinalIgnoreCase)) e.Value = "***";
                else if (name.IndexOf("Encrypted", StringComparison.OrdinalIgnoreCase) >= 0) e.Remove();
                else if (string.Equals(name, "PosPan", StringComparison.OrdinalIgnoreCase) && !e.HasElements) e.Value = TerminalAmount.MaskPan(e.Value) ?? "";
            }
            string text = copy.ToString(SaveOptions.DisableFormatting);
            return text.Length > 16000 ? text.Substring(0, 16000) : text;
        }

        // ------------------------------------------------------------------ WSDL discovery

        async Task<ApexWebContract> ContractAsync(string endpoint, CancellationToken ct, bool refresh = false)
        {
            if (!refresh && _contracts.TryGetValue(endpoint, out var cached) &&
                DateTime.UtcNow - cached.At < (cached.Contract.Discovered ? ContractTtl : MissingContractTtl))
                return cached.Contract;

            ApexWebContract contract = null;
            if (_settings.DiscoverWsdl)
            {
                foreach (string suffix in new[] { "?singleWsdl", "?wsdl" })
                {
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        timeout.CancelAfter(TimeSpan.FromSeconds(8));
                        using var response = await Client().GetAsync(endpoint.Split('?')[0] + suffix, timeout.Token);
                        if (!response.IsSuccessStatusCode) continue;
                        string wsdl = await response.Content.ReadAsStringAsync(timeout.Token);
                        contract = ApexWebContract.FromWsdl(wsdl, _settings);
                        if (contract != null) break;
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        _logger.LogDebug("ApexECR WSDL {Suffix} not available: {Reason}", suffix, ex.Message);
                    }
                }
            }
            contract ??= ApexWebContract.Defaults(_settings);
            _contracts[endpoint] = (contract, DateTime.UtcNow);
            return contract;
        }

        // ------------------------------------------------------------------ helpers

        static TerminalTxnResult WithRaw(TerminalTxnResult r, SoapCallResult call)
        {
            r.RawRequestMasked = call.RawRequestMasked;
            r.RawResponseMasked = call.RawResponseMasked;
            return r;
        }

        static readonly string[] SalvageNames =
        {
            "WebResponseStatus", "WebResponseErrorDesc", "PosRespStatus", "PosRespCode", "PosRespText",
            "PosAmount", "PosRRN", "PosAuthCode", "PosInvoiceNumber", "PosBatchNumber", "PosStan",
            "PosIssuerName", "PosDccIndicatorId",
        };

        /// <summary>Reads decision fields from a SOAP body the XML parser rejected. Returns null when none are present.</summary>
        static Dictionary<string, string> SalvageFields(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in SalvageNames)
            {
                Match match = Regex.Match(text, "<(?:[\\w.]+:)?" + name + ">([^<]*)</(?:[\\w.]+:)?" + name + ">", RegexOptions.IgnoreCase);
                if (!match.Success) continue;
                fields[name] = WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
            }
            return fields.ContainsKey("PosRespStatus") || fields.ContainsKey("PosRespCode") || fields.ContainsKey("PosRespText")
                ? fields
                : null;
        }

        static string MaskRawText(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            text = Regex.Replace(text, "(<(?:[\\w.]+:)?PosPan>)[^<]*(</(?:[\\w.]+:)?PosPan>)", "$1***$2", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, "(<(?:[\\w.]+:)?MerchantSecureKey>)[^<]*(</(?:[\\w.]+:)?MerchantSecureKey>)", "$1***$2", RegexOptions.IgnoreCase);
            return text.Length > 16000 ? text.Substring(0, 16000) : text;
        }

        static string Descendant(XElement e, string localName) =>
            e.Descendants().FirstOrDefault(d => d.Name.LocalName == localName && !d.HasElements)?.Value?.Trim();

        static string Fit(string value, int max) =>
            string.IsNullOrEmpty(value) ? value : value.Length <= max ? value : value.Substring(0, max);

        static string NonEmpty(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        static string NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;
        static string TrimZeros(string value) => (value ?? "").Trim().TrimStart('0');
    }

    /// <summary>Ordered request fields; values are strings, nested <see cref="SoapFields"/> or <see cref="SoapNumberFlag"/>.</summary>
    public class SoapFields : Dictionary<string, object>
    {
        public SoapFields() : base(StringComparer.Ordinal) { }
    }

    /// <summary>Numeric flag that the WSDL may declare as boolean.</summary>
    public sealed class SoapNumberFlag
    {
        public SoapNumberFlag(int value) { Value = value; }
        public int Value { get; }
    }

    public enum SoapCallKind
    {
        Response = 1,
        /// <summary>The request provably never reached the service. Safe to retry.</summary>
        NotSent = 2,
        /// <summary>Sent, outcome not known.</summary>
        Unknown = 3,
    }

    public class SoapCallResult
    {
        public SoapCallKind Kind { get; set; }
        public Dictionary<string, string> Fields { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Error { get; set; }
        public string RawRequestMasked { get; set; }
        public string RawResponseMasked { get; set; }

        public string Field(string name) => Fields.TryGetValue(name, out string value) ? value : null;

        public static SoapCallResult Failure(SoapCallKind kind, string error, string rawRequestMasked, string rawResponseMasked = null) =>
            new SoapCallResult { Kind = kind, Error = error, RawRequestMasked = rawRequestMasked, RawResponseMasked = rawResponseMasked };
    }

    public class ApexWebType
    {
        public string Namespace { get; set; }
        public List<(string Name, string TypeName)> Elements { get; } = new List<(string, string)>();
    }

    /// <summary>What the service expects: SOAP actions, request parameter per operation, DataContract field order and types.</summary>
    public class ApexWebContract
    {
        public bool Discovered { get; set; }
        public bool HasSoap11Binding { get; set; }
        public string ServiceNamespace { get; set; }
        public string DataNamespace { get; set; }
        public Dictionary<string, string> Actions { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, (string Name, string TypeName)> Parameters { get; } = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        public Dictionary<string, ApexWebType> Types { get; } = new Dictionary<string, ApexWebType>(StringComparer.Ordinal);

        public static ApexWebContract Defaults(ApexWebSettings s) => new ApexWebContract
        {
            ServiceNamespace = s.ServiceNamespace,
            DataNamespace = s.DataNamespace,
            HasSoap11Binding = true,
        };

        public static ApexWebContract FromWsdl(string wsdl, ApexWebSettings s)
        {
            XDocument doc;
            try { doc = XDocument.Parse(wsdl); } catch (System.Xml.XmlException) { return null; }
            XElement definitions = doc.Root;
            if (definitions == null || definitions.Name.LocalName != "definitions") return null;

            const string wsdlSoap11 = "http://schemas.xmlsoap.org/wsdl/soap/";
            const string xsd = "http://www.w3.org/2001/XMLSchema";
            var contract = new ApexWebContract
            {
                Discovered = true,
                ServiceNamespace = (string)definitions.Attribute("targetNamespace") ?? s.ServiceNamespace,
                DataNamespace = s.DataNamespace,
            };

            foreach (XElement binding in definitions.Elements().Where(e => e.Name.LocalName == "binding"))
            {
                bool soap11 = binding.Elements(XName.Get("binding", wsdlSoap11)).Any();
                if (!soap11) continue;
                contract.HasSoap11Binding = true;
                foreach (XElement op in binding.Elements().Where(e => e.Name.LocalName == "operation"))
                {
                    string name = (string)op.Attribute("name");
                    string action = (string)op.Element(XName.Get("operation", wsdlSoap11))?.Attribute("soapAction");
                    if (!string.IsNullOrEmpty(name) && action != null && !contract.Actions.ContainsKey(name)) contract.Actions[name] = action;
                }
            }

            foreach (XElement schema in doc.Descendants(XName.Get("schema", xsd)))
            {
                string schemaNs = (string)schema.Attribute("targetNamespace") ?? "";
                foreach (XElement type in schema.Elements(XName.Get("complexType", xsd)))
                {
                    string typeName = (string)type.Attribute("name");
                    if (string.IsNullOrEmpty(typeName) || contract.Types.ContainsKey(typeName)) continue;
                    var t = new ApexWebType { Namespace = schemaNs };
                    foreach (XElement el in SequenceElements(type, xsd)) t.Elements.Add(((string)el.Attribute("name"), LocalType(el)));
                    contract.Types[typeName] = t;
                }
                if (schemaNs != contract.ServiceNamespace) continue;
                foreach (XElement element in schema.Elements(XName.Get("element", xsd)))
                {
                    string opName = (string)element.Attribute("name");
                    XElement complex = element.Element(XName.Get("complexType", xsd));
                    XElement first = complex == null ? null : SequenceElements(complex, xsd).FirstOrDefault();
                    if (string.IsNullOrEmpty(opName) || first == null) continue;
                    contract.Parameters[opName] = ((string)first.Attribute("name"), LocalType(first));
                    string typeRef = (string)first.Attribute("type");
                    int colon = typeRef?.IndexOf(':') ?? -1;
                    if (opName == "Sale" && colon > 0)
                    {
                        string ns = first.GetNamespaceOfPrefix(typeRef.Substring(0, colon))?.NamespaceName;
                        if (!string.IsNullOrEmpty(ns)) contract.DataNamespace = ns;
                    }
                }
            }
            return contract;
        }

        static IEnumerable<XElement> SequenceElements(XElement complexType, string xsd) =>
            complexType.Descendants(XName.Get("sequence", xsd)).FirstOrDefault()?.Elements(XName.Get("element", xsd))
            ?? Enumerable.Empty<XElement>();

        static string LocalType(XElement element)
        {
            string type = (string)element.Attribute("type");
            if (string.IsNullOrEmpty(type)) return null;
            int colon = type.IndexOf(':');
            return colon >= 0 ? type.Substring(colon + 1) : type;
        }
    }
}
