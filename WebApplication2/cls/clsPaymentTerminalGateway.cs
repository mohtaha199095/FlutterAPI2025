using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using WebApplication2.DataBaseTable;
using static WebApplication2.MainClasses.clsEnum;

namespace WebApplication2.cls
{
    /// <summary>Normalized outcome shared by every gateway (web, serial, simulator).</summary>
    public enum TerminalOutcome
    {
        Approved = 1,
        Declined = 2,
        /// <summary>The terminal never processed the request (transport / config error). Safe to retry.</summary>
        Failed = 3,
        /// <summary>Sent but no final answer. Never treat as declined — recover first.</summary>
        Unknown = 4,
        Cancelled = 5,
    }

    /// <summary>Terminal plus its decrypted secure key. Lives only in memory for one call; never logged or returned.</summary>
    public class TerminalContext
    {
        public TblPaymentTerminal Terminal { get; set; }
        public string SecureKey { get; set; }
        public int CompanyID => Terminal?.CompanyID ?? 0;
    }

    public class TerminalSaleRequest
    {
        public decimal Amount { get; set; }
        public string CurrencyCode { get; set; }
        public int CurrencyDecimals { get; set; }
        public string EcrReference { get; set; }
        public string InvoiceNumber { get; set; }
        /// <summary>Printed on the terminal receipt (Apex ReceiptNote, max 240). Empty keeps the previous blank note.</summary>
        public string ReceiptNote { get; set; }
        public string UserName { get; set; }
        public string UserFullName { get; set; }
    }

    public class RecoveryQuery
    {
        public string EcrReference { get; set; }
        public string PosInvoiceNumber { get; set; }
        public string Rrn { get; set; }
        public decimal RequestedAmount { get; set; }
    }

    /// <summary>Live prompt from the terminal ("Insert card", "Enter PIN"…).</summary>
    public class TerminalMirrorMessage
    {
        public string Title { get; set; }
        public string Text { get; set; }
    }

    public class TerminalTxnResult
    {
        public TerminalOutcome Outcome { get; set; }
        public string ResponseCode { get; set; }
        public string ResponseText { get; set; }
        public decimal? ApprovedAmount { get; set; }
        public string Rrn { get; set; }
        public string AuthCode { get; set; }
        public string PosInvoiceNumber { get; set; }
        public string BatchNumber { get; set; }
        public string Stan { get; set; }
        /// <summary>Masked only (first 6 / last 4). Gateways must mask before returning.</summary>
        public string MaskedPan { get; set; }
        public string CardScheme { get; set; }
        public string IssuerName { get; set; }
        public string CardType { get; set; }
        public CardEntryMode? EntryMode { get; set; }
        public int? CvmMethod { get; set; }
        public bool IsDcc { get; set; }
        public string DccJson { get; set; }
        public string EmvAid { get; set; }
        public string EmvAppName { get; set; }
        public string EmvTvr { get; set; }
        public string ReceiptText { get; set; }
        public string RawRequestMasked { get; set; }
        public string RawResponseMasked { get; set; }
        public string ErrorMessage { get; set; }

        public TerminalTxnResult Clone() => (TerminalTxnResult)MemberwiseClone();

        public static TerminalTxnResult Fail(string message) =>
            new TerminalTxnResult { Outcome = TerminalOutcome.Failed, ResponseText = message, ErrorMessage = message };

        public static TerminalTxnResult Unknown(string message) =>
            new TerminalTxnResult { Outcome = TerminalOutcome.Unknown, ResponseText = message, ErrorMessage = message };
    }

    public class TerminalHealthResult
    {
        public bool IsOnline { get; set; }
        public string Message { get; set; }
        public long LatencyMs { get; set; }
    }

    public class TerminalSettleResult
    {
        public bool IsApproved { get; set; }
        public string ResponseCode { get; set; }
        public string ResponseText { get; set; }
        public string BatchNumber { get; set; }
        public string RawResponseMasked { get; set; }
    }

    public interface IPaymentTerminalGateway
    {
        bool SupportsCancel { get; }
        Task<TerminalHealthResult> HealthCheckAsync(TerminalContext t, CancellationToken ct);
        Task<TerminalTxnResult> SaleAsync(TerminalContext t, TerminalSaleRequest r, Action<TerminalMirrorMessage> onMessage, CancellationToken ct);
        Task<TerminalTxnResult> RefundAsync(TerminalContext t, TerminalSaleRequest r, Action<TerminalMirrorMessage> onMessage, CancellationToken ct);
        Task<TerminalTxnResult> VoidAsync(TerminalContext t, string posInvoiceNumber, string ecrRef, CancellationToken ct);
        Task<TerminalSettleResult> SettleAsync(TerminalContext t, string ecrRef, CancellationToken ct);
        /// <summary>Serial: LAST_TXN_STATUS by ref. Web: Enquiry by POS invoice number + RRN.</summary>
        Task<TerminalTxnResult> GetStatusAsync(TerminalContext t, RecoveryQuery q, CancellationToken ct);
        /// <summary>Web: CancelLastRequest. Serial: not supported → false.</summary>
        Task<bool> CancelAsync(TerminalContext t, CancellationToken ct);
    }

    public class PaymentTerminalGatewayFactory
    {
        readonly SimulatorGateway _simulator;
        readonly ApexWebGateway _web;

        public PaymentTerminalGatewayFactory(SimulatorGateway simulator, ApexWebGateway web)
        {
            _simulator = simulator;
            _web = web;
        }

        public IPaymentTerminalGateway Resolve(TblPaymentTerminal terminal)
        {
            switch (terminal?.ConnectionMode)
            {
                case TerminalConnectionMode.Simulator:
                    return _simulator;
                case TerminalConnectionMode.Web:
                    return _web;
                case TerminalConnectionMode.Serial:
                    return new UnavailableGateway("Serial / USB card terminals are not available in this version yet.");
                default:
                    return new UnavailableGateway("Card terminal connection mode is not supported.");
            }
        }
    }

    /// <summary>Placeholder for modes not built yet. Never contacts a terminal, so every result is Failed (safe to retry).</summary>
    public class UnavailableGateway : IPaymentTerminalGateway
    {
        readonly string _message;
        public UnavailableGateway(string message) { _message = message; }

        public bool SupportsCancel => false;
        public Task<TerminalHealthResult> HealthCheckAsync(TerminalContext t, CancellationToken ct) =>
            Task.FromResult(new TerminalHealthResult { IsOnline = false, Message = _message });
        public Task<TerminalTxnResult> SaleAsync(TerminalContext t, TerminalSaleRequest r, Action<TerminalMirrorMessage> onMessage, CancellationToken ct) =>
            Task.FromResult(TerminalTxnResult.Fail(_message));
        public Task<TerminalTxnResult> RefundAsync(TerminalContext t, TerminalSaleRequest r, Action<TerminalMirrorMessage> onMessage, CancellationToken ct) =>
            Task.FromResult(TerminalTxnResult.Fail(_message));
        public Task<TerminalTxnResult> VoidAsync(TerminalContext t, string posInvoiceNumber, string ecrRef, CancellationToken ct) =>
            Task.FromResult(TerminalTxnResult.Fail(_message));
        public Task<TerminalSettleResult> SettleAsync(TerminalContext t, string ecrRef, CancellationToken ct) =>
            Task.FromResult(new TerminalSettleResult { IsApproved = false, ResponseText = _message });
        public Task<TerminalTxnResult> GetStatusAsync(TerminalContext t, RecoveryQuery q, CancellationToken ct) =>
            Task.FromResult(TerminalTxnResult.Unknown(_message));
        public Task<bool> CancelAsync(TerminalContext t, CancellationToken ct) => Task.FromResult(false);
    }

    public static class TerminalAmount
    {
        /// <summary>Rule 4.2.11: round to currency decimals, midpoint away from zero.</summary>
        public static decimal Round(decimal amount, int currencyDecimals) =>
            Math.Round(amount, Math.Clamp(currencyDecimals, 0, 3), MidpointRounding.AwayFromZero);

        /// <summary>Invariant format ("." separator, Latin digits) — Arabic locale must never leak into terminal payloads.</summary>
        public static string Format(decimal amount, int currencyDecimals) =>
            Round(amount, currencyDecimals).ToString("F" + Math.Clamp(currencyDecimals, 0, 3), CultureInfo.InvariantCulture);

        /// <summary>First 6 / last 4 digits only.</summary>
        public static string MaskPan(string pan)
        {
            if (string.IsNullOrWhiteSpace(pan)) return null;
            string digits = pan.Trim();
            if (digits.Contains('*')) return digits.Length > 19 ? digits.Substring(0, 19) : digits;
            if (digits.Length < 10) return new string('*', digits.Length);
            return digits.Substring(0, 6) + new string('*', digits.Length - 10) + digits.Substring(digits.Length - 4);
        }
    }
}
