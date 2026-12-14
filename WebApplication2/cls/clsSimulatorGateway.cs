using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using static WebApplication2.MainClasses.clsEnum;

namespace WebApplication2.cls
{
    /// <summary>
    /// Card terminal simulator (ConnectionMode = Simulator). Outcome is chosen by the amount's cents:
    /// .00 approve · .01 decline (05) · .02 timeout → recovery approves · .03 timeout → recovery declines ·
    /// .04 approved with a different amount · .05 terminal offline. Any other cents approve.
    /// </summary>
    public class SimulatorGateway : IPaymentTerminalGateway
    {
        const int MaxRememberedTransactions = 5000;

        // What "really" happened on the simulated terminal, by ECR reference — used by status recovery.
        readonly ConcurrentDictionary<string, (TerminalTxnResult Result, DateTime At)> _terminalLog =
            new ConcurrentDictionary<string, (TerminalTxnResult, DateTime)>(StringComparer.OrdinalIgnoreCase);
        readonly ConcurrentDictionary<string, CancellationTokenSource> _activeSales =
            new ConcurrentDictionary<string, CancellationTokenSource>();
        int _invoiceCounter;
        int _batchCounter = 1;

        public bool SupportsCancel => true;

        static string Key(TerminalContext t) => t.CompanyID + ":" + t.Terminal.Guid;

        public async Task<TerminalHealthResult> HealthCheckAsync(TerminalContext t, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            await Task.Delay(RandomNumberGenerator.GetInt32(150, 400), ct);
            return new TerminalHealthResult { IsOnline = true, Message = "Simulator ready", LatencyMs = sw.ElapsedMilliseconds };
        }

        public Task<TerminalTxnResult> SaleAsync(TerminalContext t, TerminalSaleRequest r, Action<TerminalMirrorMessage> onMessage, CancellationToken ct) =>
            RunFinancialAsync(t, r, "SALE", onMessage, ct);

        public Task<TerminalTxnResult> RefundAsync(TerminalContext t, TerminalSaleRequest r, Action<TerminalMirrorMessage> onMessage, CancellationToken ct) =>
            RunFinancialAsync(t, r, "REFUND", onMessage, ct);

        public async Task<TerminalTxnResult> VoidAsync(TerminalContext t, string posInvoiceNumber, string ecrRef, CancellationToken ct)
        {
            await Task.Delay(1500, ct);
            var original = _terminalLog.Values.FirstOrDefault(v =>
                v.Result.Outcome == TerminalOutcome.Approved && v.Result.PosInvoiceNumber == posInvoiceNumber);
            if (original.Result == null)
                return Remember(ecrRef, Declined("12", "INVALID TRANSACTION"));
            var result = Approved(original.Result.ApprovedAmount ?? 0);
            result.PosInvoiceNumber = posInvoiceNumber;
            return Remember(ecrRef, result);
        }

        public async Task<TerminalSettleResult> SettleAsync(TerminalContext t, string ecrRef, CancellationToken ct)
        {
            await Task.Delay(2000, ct);
            int batch = Interlocked.Increment(ref _batchCounter) - 1;
            return new TerminalSettleResult
            {
                IsApproved = true,
                ResponseCode = "00",
                ResponseText = "SETTLEMENT SUCCESSFUL",
                BatchNumber = batch.ToString("000000", CultureInfo.InvariantCulture),
                RawResponseMasked = "{\"simulator\":true,\"msg\":\"SETTLE\",\"code\":\"00\"}",
            };
        }

        public async Task<TerminalTxnResult> GetStatusAsync(TerminalContext t, RecoveryQuery q, CancellationToken ct)
        {
            await Task.Delay(800, ct);
            if (!string.IsNullOrWhiteSpace(q.EcrReference) && _terminalLog.TryGetValue(q.EcrReference, out var entry))
                return Clone(entry.Result);
            if (!string.IsNullOrWhiteSpace(q.PosInvoiceNumber))
            {
                var byInvoice = _terminalLog.Values.FirstOrDefault(v => v.Result.PosInvoiceNumber == q.PosInvoiceNumber.Trim());
                if (byInvoice.Result != null) return Clone(byInvoice.Result);
            }
            return TerminalTxnResult.Unknown("Transaction not found on the terminal (simulator).");
        }

        public Task<bool> CancelAsync(TerminalContext t, CancellationToken ct)
        {
            if (_activeSales.TryGetValue(Key(t), out var cts))
            {
                cts.Cancel();
                return Task.FromResult(true);
            }
            return Task.FromResult(false);
        }

        async Task<TerminalTxnResult> RunFinancialAsync(TerminalContext t, TerminalSaleRequest r, string msg, Action<TerminalMirrorMessage> onMessage, CancellationToken ct)
        {
            decimal amount = TerminalAmount.Round(r.Amount, r.CurrencyDecimals);
            int cents = (int)(decimal.Truncate(Math.Round(amount * 100m, 0, MidpointRounding.AwayFromZero)) % 100m);

            if (cents == 5)
            {
                await Task.Delay(700, ct);
                return TerminalTxnResult.Fail("Terminal " + t.Terminal.Code + " is not reachable (simulator).");
            }

            using var cancel = new CancellationTokenSource();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, cancel.Token);
            string key = Key(t);
            _activeSales[key] = cancel;
            try
            {
                int totalMs = RandomNumberGenerator.GetInt32(3000, 8001);
                bool mirror = t.Terminal.SendMirrorMessages;
                if (mirror) onMessage?.Invoke(new TerminalMirrorMessage { Title = msg, Text = "Present, insert or swipe card" });
                await Task.Delay(totalMs * 4 / 10, linked.Token);
                if (mirror) onMessage?.Invoke(new TerminalMirrorMessage { Title = msg, Text = "Enter PIN" });
                await Task.Delay(totalMs * 35 / 100, linked.Token);
                if (mirror) onMessage?.Invoke(new TerminalMirrorMessage { Title = msg, Text = "Processing, please wait" });
                await Task.Delay(totalMs * 25 / 100, linked.Token);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                return Remember(r.EcrReference, new TerminalTxnResult
                {
                    Outcome = TerminalOutcome.Cancelled,
                    ResponseCode = "CN",
                    ResponseText = "CANCELLED BY OPERATOR",
                });
            }
            finally
            {
                _activeSales.TryRemove(key, out _);
            }

            switch (cents)
            {
                case 1:
                    return Remember(r.EcrReference, Declined("05", "DO NOT HONOUR"));
                case 2:
                    Remember(r.EcrReference, Approved(amount));
                    return TerminalTxnResult.Unknown("No response from terminal (simulated timeout).");
                case 3:
                    Remember(r.EcrReference, Declined("51", "INSUFFICIENT FUNDS"));
                    return TerminalTxnResult.Unknown("No response from terminal (simulated timeout).");
                case 4:
                    decimal partial = amount > 1m ? amount - 1m : TerminalAmount.Round(amount / 2m, r.CurrencyDecimals);
                    return Remember(r.EcrReference, Approved(partial));
                default:
                    return Remember(r.EcrReference, Approved(amount));
            }
        }

        TerminalTxnResult Approved(decimal amount)
        {
            int invoice = Interlocked.Increment(ref _invoiceCounter);
            return new TerminalTxnResult
            {
                Outcome = TerminalOutcome.Approved,
                ResponseCode = "00",
                ResponseText = "APPROVED",
                ApprovedAmount = amount,
                Rrn = RandomDigits(12),
                AuthCode = RandomDigits(6),
                PosInvoiceNumber = invoice.ToString("000000", CultureInfo.InvariantCulture),
                BatchNumber = _batchCounter.ToString("000000", CultureInfo.InvariantCulture),
                Stan = RandomDigits(6),
                MaskedPan = "476173******0010",
                CardScheme = "VISA",
                IssuerName = "Simulator Bank",
                CardType = "L",
                EntryMode = CardEntryMode.Contactless,
                CvmMethod = 9,
                EmvAid = "A0000000031010",
                EmvAppName = "VISA CREDIT",
                EmvTvr = "0000000000",
                ReceiptText = "*** SIMULATOR ***\nAPPROVED\nAMOUNT " + amount.ToString("0.000", CultureInfo.InvariantCulture),
                RawResponseMasked = "{\"simulator\":true,\"code\":\"00\"}",
            };
        }

        static TerminalTxnResult Declined(string code, string text) => new TerminalTxnResult
        {
            Outcome = TerminalOutcome.Declined,
            ResponseCode = code,
            ResponseText = text,
            MaskedPan = "476173******0010",
            CardScheme = "VISA",
            RawResponseMasked = "{\"simulator\":true,\"code\":\"" + code + "\"}",
        };

        TerminalTxnResult Remember(string ecrRef, TerminalTxnResult result)
        {
            if (!string.IsNullOrWhiteSpace(ecrRef))
            {
                if (_terminalLog.Count > MaxRememberedTransactions)
                {
                    foreach (var old in _terminalLog.Where(e => e.Value.At < DateTime.UtcNow.AddDays(-1)).Select(e => e.Key).ToList())
                        _terminalLog.TryRemove(old, out _);
                }
                _terminalLog[ecrRef] = (result, DateTime.UtcNow);
            }
            return Clone(result);
        }

        static TerminalTxnResult Clone(TerminalTxnResult r) => r.Clone();

        static string RandomDigits(int length)
        {
            var chars = new char[length];
            for (int i = 0; i < length; i++) chars[i] = (char)('0' + RandomNumberGenerator.GetInt32(10));
            return new string(chars);
        }
    }
}
