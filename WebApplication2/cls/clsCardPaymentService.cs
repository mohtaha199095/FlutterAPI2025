using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using WebApplication2.DataBaseTable;
using static WebApplication2.MainClasses.clsEnum;

namespace WebApplication2.cls
{
    public class CardPaymentCreateRequest
    {
        public string IdempotencyKey { get; set; }
        public int CashDrawerID { get; set; }
        public int PaymentMethodID { get; set; }
        /// <summary>Required only when more than one terminal is linked to the drawer + payment method.</summary>
        public Guid? PaymentTerminalGuid { get; set; }
        public Guid? POSSessionGuid { get; set; }
        public int BranchID { get; set; }
        public decimal Amount { get; set; }
        /// <summary>POS draft / invoice number shown on the terminal (trimmed to the terminal's limit).</summary>
        public string DraftReference { get; set; }
        /// <summary>Cashier note sent to the terminal as ReceiptNote. Blank is replaced with a short code.</summary>
        public string ReceiptNote { get; set; }
        public string UserName { get; set; }
        public string UserFullName { get; set; }
        public int UserID { get; set; }
        public int CompanyID { get; set; }
    }

    public enum CardPaymentCreateCode
    {
        Accepted = 1,
        Existing = 2,
        TerminalBusy = 3,
        DrawerBlocked = 4,
        Invalid = 5,
    }

    public class CardPaymentCreateResult
    {
        public CardPaymentCreateCode Code { get; set; }
        public string Message { get; set; }
        public Guid TransactionGuid { get; set; }
    }

    public class CardTerminalChoice
    {
        public Guid TerminalGuid { get; set; }
        public string TerminalCode { get; set; }
        public string TerminalAName { get; set; }
        public string TerminalEName { get; set; }
        public int ConnectionMode { get; set; }
        public bool IsOnline { get; set; }
        public bool SupportsCancel { get; set; }
        public int ResponseTimeoutSec { get; set; }
    }

    public class CardPaymentResolveResult
    {
        public bool RequiresTerminal { get; set; }
        public List<CardTerminalChoice> Terminals { get; set; } = new List<CardTerminalChoice>();
        public string Message { get; set; }
    }

    class CardPaymentJob
    {
        public int CompanyID { get; set; }
        public Guid TransactionGuid { get; set; }
        public Guid TerminalGuid { get; set; }
        public int CashDrawerID { get; set; }
        public TerminalSaleRequest Request { get; set; }
    }

    /// <summary>
    /// Card payment engine (singleton). HTTP requests only insert + enqueue; <see cref="CardPaymentWorker"/> talks to the
    /// terminal. One payment per terminal at a time (DB check + in-process lock). Unknown is always recovered, never declined.
    /// </summary>
    public class clsCardPaymentService
    {
        public const int MaxAutoRecoveryAttempts = 5;
        public const int OrphanMinutes = 10;
        const int MaxConcurrentPayments = 32;
        const int ImmediateRecoveryTries = 2;
        static readonly TimeSpan GatewayGrace = TimeSpan.FromSeconds(15);
        static readonly TimeSpan WorkerHeadroom = TimeSpan.FromSeconds(30);

        readonly PaymentTerminalGatewayFactory _factory;
        readonly ISecretProtector _protector;
        readonly IHubContext<PaymentsHub> _hub;
        readonly ILogger<clsCardPaymentService> _logger;
        readonly clsCardPaymentTransaction _data = new clsCardPaymentTransaction();
        readonly clsPaymentTerminal _terminals = new clsPaymentTerminal();

        readonly Channel<CardPaymentJob> _queue = Channel.CreateUnbounded<CardPaymentJob>();
        readonly ConcurrentDictionary<string, SemaphoreSlim> _terminalLocks = new ConcurrentDictionary<string, SemaphoreSlim>();
        // Queued or running in this process — recovery must not touch these.
        readonly ConcurrentDictionary<Guid, byte> _active = new ConcurrentDictionary<Guid, byte>();
        readonly SemaphoreSlim _concurrency = new SemaphoreSlim(MaxConcurrentPayments);

        public clsCardPaymentService(
            PaymentTerminalGatewayFactory factory,
            ISecretProtector protector,
            IHubContext<PaymentsHub> hub,
            ILogger<clsCardPaymentService> logger)
        {
            _factory = factory;
            _protector = protector;
            _hub = hub;
            _logger = logger;
        }

        internal ChannelReader<CardPaymentJob> Jobs => _queue.Reader;

        SemaphoreSlim TerminalLock(int companyId, Guid terminalGuid) =>
            _terminalLocks.GetOrAdd(companyId + ":" + terminalGuid, _ => new SemaphoreSlim(1, 1));

        TerminalContext Context(TblPaymentTerminal terminal) => new TerminalContext
        {
            Terminal = terminal,
            SecureKey = _protector.Unprotect(terminal.MerchantSecureKeyEncrypted),
        };

        // ------------------------------------------------------------------ cashier API

        public CardPaymentResolveResult ResolveTerminal(int cashDrawerId, int paymentMethodId, int companyId)
        {
            var (integrationType, terminalGuids) = _terminals.ResolvePaymentTerminals(cashDrawerId, paymentMethodId, companyId);
            var result = new CardPaymentResolveResult { RequiresTerminal = integrationType == (int)PaymentIntegrationType.CardTerminal };
            if (!result.RequiresTerminal) return result;

            foreach (Guid terminalGuid in terminalGuids)
            {
                TblPaymentTerminal terminal = _terminals.LoadPaymentTerminal(terminalGuid, companyId);
                if (terminal == null || !terminal.IsActive) continue;
                IPaymentTerminalGateway gateway = _factory.Resolve(terminal);
                result.Terminals.Add(new CardTerminalChoice
                {
                    TerminalGuid = terminal.Guid,
                    TerminalCode = terminal.Code,
                    TerminalAName = terminal.AName,
                    TerminalEName = terminal.EName,
                    ConnectionMode = (int)terminal.ConnectionMode,
                    SupportsCancel = gateway.SupportsCancel,
                    ResponseTimeoutSec = Math.Clamp(terminal.ResponseTimeoutSec, 10, 120),
                    IsOnline = !(gateway is UnavailableGateway),
                });
            }

            if (result.Terminals.Count == 0)
                result.Message = "No active card terminal is linked to this cash drawer for this payment method.";
            else if (!result.Terminals.Exists(t => t.IsOnline))
                result.Message = "This card terminal's connection mode is not available in this version yet.";
            return result;
        }

        public CardPaymentCreateResult CreateSale(CardPaymentCreateRequest req)
        {
            string invalid = ValidateCreate(req);
            if (invalid != null) return new CardPaymentCreateResult { Code = CardPaymentCreateCode.Invalid, Message = invalid };
            req.IdempotencyKey = req.IdempotencyKey.Trim();

            CardPaymentCreateResult existing = Existing(req);
            if (existing != null) return existing;

            var (integrationType, terminalGuids) = _terminals.ResolvePaymentTerminals(req.CashDrawerID, req.PaymentMethodID, req.CompanyID);
            if (integrationType != (int)PaymentIntegrationType.CardTerminal)
                return Invalid("This payment method is not linked to a card terminal.");
            if (terminalGuids.Count == 0)
                return Invalid("No active card terminal is linked to this cash drawer for this payment method.");

            Guid terminalGuid;
            if (req.PaymentTerminalGuid.HasValue && req.PaymentTerminalGuid.Value != Guid.Empty)
            {
                if (!terminalGuids.Contains(req.PaymentTerminalGuid.Value))
                    return Invalid("This card terminal is not linked to this cash drawer for this payment method.");
                terminalGuid = req.PaymentTerminalGuid.Value;
            }
            else if (terminalGuids.Count == 1)
                terminalGuid = terminalGuids[0];
            else
                return Invalid("More than one card terminal is linked to this cash drawer. Select the card terminal.");

            TblPaymentTerminal terminal = _terminals.LoadPaymentTerminal(terminalGuid, req.CompanyID);
            if (terminal == null || !terminal.IsActive) return Invalid("The card terminal is not active.");
            if (_factory.Resolve(terminal) is UnavailableGateway)
                return Invalid("This card terminal's connection mode is not available in this version yet.");
            if (TerminalLock(req.CompanyID, terminal.Guid).CurrentCount == 0)
                return new CardPaymentCreateResult { Code = CardPaymentCreateCode.TerminalBusy, Message = "Another card payment is in progress on this terminal." };

            decimal amount = TerminalAmount.Round(req.Amount, terminal.CurrencyDecimals);
            if (amount <= 0) return Invalid("Amount must be greater than zero.");

            var txn = new TblCardPaymentTransaction
            {
                Guid = Guid.NewGuid(),
                IdempotencyKey = req.IdempotencyKey,
                TxnType = CardTxnType.Sale,
                PaymentTerminalGuid = terminal.Guid,
                CashDrawerID = req.CashDrawerID,
                POSSessionGuid = req.POSSessionGuid,
                UserID = req.UserID,
                BranchID = req.BranchID > 0 ? req.BranchID : terminal.BranchID,
                PaymentMethodID = req.PaymentMethodID,
                DraftReference = string.IsNullOrWhiteSpace(req.DraftReference) ? null : req.DraftReference.Trim(),
                RequestedAmount = amount,
                CurrencyCode = terminal.CurrencyNumericCode,
                CompanyID = req.CompanyID,
            };

            CardPaymentInsertOutcome outcome = CardPaymentInsertOutcome.Duplicate;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                txn.EcrReference = clsCardPaymentTransaction.GenerateEcrReference(req.CashDrawerID);
                outcome = _data.InsertCardPaymentTransaction(txn);
                if (outcome != CardPaymentInsertOutcome.Duplicate) break;
                existing = Existing(req);
                if (existing != null) return existing;
                // Unique violation on EcrReference (random suffix collision) — try once more with a new reference.
            }

            switch (outcome)
            {
                case CardPaymentInsertOutcome.TerminalBusy:
                    return new CardPaymentCreateResult { Code = CardPaymentCreateCode.TerminalBusy, Message = "Another card payment is in progress on this terminal." };
                case CardPaymentInsertOutcome.DrawerBlocked:
                    return new CardPaymentCreateResult
                    {
                        Code = CardPaymentCreateCode.DrawerBlocked,
                        Message = "This cash drawer has an unresolved card payment. Recover it or ask a supervisor to review it first.",
                    };
                case CardPaymentInsertOutcome.Duplicate:
                    return Invalid("Could not create the card payment. Please try again.");
            }

            TryRegisterCompany(req.CompanyID);
            int maxInvoiceLength = terminal.ConnectionMode == TerminalConnectionMode.Web
                ? clsCardPaymentTransaction.WebInvoiceNumberMaxLength
                : clsCardPaymentTransaction.PrinterInvoiceNumberMaxLength;
            var job = new CardPaymentJob
            {
                CompanyID = req.CompanyID,
                TransactionGuid = txn.Guid,
                TerminalGuid = terminal.Guid,
                CashDrawerID = req.CashDrawerID,
                Request = new TerminalSaleRequest
                {
                    Amount = amount,
                    CurrencyCode = terminal.CurrencyNumericCode,
                    CurrencyDecimals = terminal.CurrencyDecimals,
                    EcrReference = txn.EcrReference,
                    InvoiceNumber = clsCardPaymentTransaction.FitInvoiceNumber(txn.DraftReference, maxInvoiceLength),
                    ReceiptNote = FitReceiptNote(req.ReceiptNote),
                    UserName = req.UserName,
                    UserFullName = req.UserFullName,
                },
            };
            _active[txn.Guid] = 0;
            _queue.Writer.TryWrite(job);
            _logger.LogInformation("Card payment {TransactionGuid} ({EcrReference}) queued for terminal {TerminalCode}.", txn.Guid, txn.EcrReference, terminal.Code);
            return new CardPaymentCreateResult { Code = CardPaymentCreateCode.Accepted, TransactionGuid = txn.Guid };
        }

        public async Task<(bool Ok, string Message)> CancelAsync(Guid transactionGuid, int companyId)
        {
            DataRow row = Row(_data.SelectCardPaymentTransaction(transactionGuid, companyId));
            if (row == null) return (false, "Card payment not found.");
            var status = (CardTxnStatus)Simulate.Integer32(row["Status"]);
            if (status == CardTxnStatus.Created)
            {
                // Still queued, never reached the terminal.
                var cancelled = new TerminalTxnResult { Outcome = TerminalOutcome.Cancelled, ResponseCode = "CN", ResponseText = "CANCELLED BEFORE SENDING" };
                if (_data.SaveCardPaymentResult(transactionGuid, CardTxnStatus.Cancelled, cancelled, false, companyId, CardTxnStatus.Created))
                {
                    await PushStatusAsync(transactionGuid, companyId);
                    return (true, "Card payment cancelled.");
                }
                status = (CardTxnStatus)Simulate.Integer32(Row(_data.SelectCardPaymentTransaction(transactionGuid, companyId))?["Status"]);
            }
            if (status != CardTxnStatus.Sent && status != CardTxnStatus.AwaitingCard)
                return (false, "This card payment is no longer in progress.");

            TblPaymentTerminal terminal = _terminals.LoadPaymentTerminal((Guid)row["PaymentTerminalGuid"], companyId);
            IPaymentTerminalGateway gateway = _factory.Resolve(terminal);
            if (!gateway.SupportsCancel) return (false, "Cancel is not supported for this terminal. Press Cancel on the card terminal.");

            bool sent = await gateway.CancelAsync(Context(terminal), CancellationToken.None);
            return sent ? (true, "Cancel request sent to the terminal.") : (false, "The terminal did not accept the cancel request.");
        }

        /// <summary>Manual recovery of an Unknown payment (cashier may supply the POS invoice number / RRN from the terminal slip).</summary>
        public async Task<(bool Ok, string Message)> RecoverAsync(Guid transactionGuid, int companyId, string posInvoiceNumber, string rrn)
        {
            DataRow row = Row(_data.SelectCardPaymentTransaction(transactionGuid, companyId));
            if (row == null) return (false, "Card payment not found.");
            if ((CardTxnStatus)Simulate.Integer32(row["Status"]) != CardTxnStatus.Unknown)
                return (false, "Only a payment with unknown status can be recovered.");
            if (_active.ContainsKey(transactionGuid)) return (false, "Recovery is already running for this payment.");

            Guid terminalGuid = (Guid)row["PaymentTerminalGuid"];
            SemaphoreSlim gate = TerminalLock(companyId, terminalGuid);
            if (!await gate.WaitAsync(TimeSpan.FromSeconds(5))) return (false, "The terminal is busy. Try again in a moment.");
            try
            {
                TblPaymentTerminal terminal = _terminals.LoadPaymentTerminal(terminalGuid, companyId);
                var query = new RecoveryQuery
                {
                    EcrReference = Simulate.String(row["EcrReference"]),
                    PosInvoiceNumber = string.IsNullOrWhiteSpace(posInvoiceNumber) ? Simulate.String(row["PosInvoiceNumber"]) : posInvoiceNumber.Trim(),
                    Rrn = string.IsNullOrWhiteSpace(rrn) ? Simulate.String(row["Rrn"]) : rrn.Trim(),
                    RequestedAmount = Money(row["RequestedAmount"]),
                };
                CardTxnStatus result = await RecoverCoreAsync(terminal, transactionGuid, Simulate.Integer32(row["CashDrawerID"]),
                    Money(row["RequestedAmount"]), query, CancellationToken.None);
                return result == CardTxnStatus.Unknown
                    ? (false, "The terminal did not confirm this payment yet. Try again or ask a supervisor to review it.")
                    : (true, "Payment status recovered.");
            }
            finally
            {
                gate.Release();
            }
        }

        public async Task<(bool Ok, string Message)> ReviewAsync(Guid transactionGuid, int userId, string note, int companyId)
        {
            if (string.IsNullOrWhiteSpace(note)) return (false, "A review note is required.");
            if (!_data.ReviewCardPaymentTransaction(transactionGuid, userId, note.Trim(), companyId))
                return (false, "This card payment cannot be reviewed (already reviewed or not in a reviewable state).");
            _logger.LogInformation("Card payment {TransactionGuid} reviewed by user {UserID}.", transactionGuid, userId);
            await PushStatusAsync(transactionGuid, companyId);
            return (true, "Review saved.");
        }

        public async Task<TerminalHealthResult> TestTerminalAsync(Guid terminalGuid, int companyId)
        {
            TblPaymentTerminal terminal = _terminals.LoadPaymentTerminal(terminalGuid, companyId);
            if (terminal == null) return new TerminalHealthResult { IsOnline = false, Message = "Card terminal not found." };

            SemaphoreSlim gate = TerminalLock(companyId, terminalGuid);
            if (!await gate.WaitAsync(0)) return new TerminalHealthResult { IsOnline = false, Message = "The terminal is busy with a payment." };
            TerminalHealthResult health;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(terminal.AckTimeoutSec, 5) + 10));
                health = await _factory.Resolve(terminal).HealthCheckAsync(Context(terminal), timeout.Token);
            }
            catch (OperationCanceledException)
            {
                health = new TerminalHealthResult { IsOnline = false, Message = "No response from the terminal." };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Card terminal {TerminalCode} health check failed.", terminal.Code);
                health = new TerminalHealthResult { IsOnline = false, Message = "Health check failed: " + ex.Message };
            }
            finally
            {
                gate.Release();
            }

            _terminals.UpdatePaymentTerminalHealth(terminalGuid, (health.IsOnline ? "Online" : "Offline") + (string.IsNullOrEmpty(health.Message) ? "" : " — " + health.Message), companyId);
            return health;
        }

        // ------------------------------------------------------------------ worker

        internal async Task ProcessAsync(CardPaymentJob job, CancellationToken stoppingToken)
        {
            await _concurrency.WaitAsync(stoppingToken);
            SemaphoreSlim gate = TerminalLock(job.CompanyID, job.TerminalGuid);
            bool locked = false;
            try
            {
                await gate.WaitAsync(stoppingToken);
                locked = true;
                await RunSaleAsync(job, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Server shutting down: row stays Created/Sent, the recovery worker resolves it after restart.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Card payment {TransactionGuid} processing failed.", job.TransactionGuid);
            }
            finally
            {
                if (locked) gate.Release();
                _active.TryRemove(job.TransactionGuid, out _);
                _concurrency.Release();
            }
        }

        async Task RunSaleAsync(CardPaymentJob job, CancellationToken stoppingToken)
        {
            TblPaymentTerminal terminal = _terminals.LoadPaymentTerminal(job.TerminalGuid, job.CompanyID);
            if (terminal == null || !terminal.IsActive)
            {
                _data.SaveCardPaymentResult(job.TransactionGuid, CardTxnStatus.Failed, TerminalTxnResult.Fail("The card terminal is not active."),
                    false, job.CompanyID, CardTxnStatus.Created);
                await PushStatusAsync(job.TransactionGuid, job.CompanyID);
                return;
            }

            IPaymentTerminalGateway gateway = _factory.Resolve(terminal);
            TerminalContext ctx;
            try
            {
                ctx = Context(terminal);
            }
            catch (Exception ex)
            {
                // Key ring lost or key re-created: nothing was sent, so fail now instead of holding the terminal.
                _logger.LogError(ex, "Card terminal {TerminalCode}: the merchant secure key could not be decrypted.", terminal.Code);
                _data.SaveCardPaymentResult(job.TransactionGuid, CardTxnStatus.Failed,
                    TerminalTxnResult.Fail("The terminal's secure key could not be read. Enter it again in the terminal settings."),
                    false, job.CompanyID, CardTxnStatus.Created);
                await PushStatusAsync(job.TransactionGuid, job.CompanyID);
                return;
            }
            if (!_data.MarkSent(job.TransactionGuid, job.CompanyID)) return;
            await PushStatusAsync(job.TransactionGuid, job.CompanyID);

            // Headroom over the gateway's own T2 + grace timeout, so the gateway (not this ceiling) decides the result.
            TimeSpan ceiling = TimeSpan.FromSeconds(Math.Clamp(terminal.ResponseTimeoutSec, 10, 120)) + GatewayGrace + WorkerHeadroom;
            TerminalTxnResult result;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
            {
                timeout.CancelAfter(ceiling);
                try
                {
                    result = await gateway.SaleAsync(ctx, job.Request, m => OnTerminalMessage(job, m), timeout.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    result = TerminalTxnResult.Unknown("No final response from the terminal within " + (int)ceiling.TotalSeconds + " seconds.");
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    // Already sent: a transport error here does not prove the card was not charged.
                    _logger.LogWarning(ex, "Card payment {TransactionGuid} lost connection to terminal {TerminalCode}.", job.TransactionGuid, terminal.Code);
                    result = TerminalTxnResult.Unknown("Connection to the terminal was lost after sending.");
                }
            }
            result ??= TerminalTxnResult.Unknown("The terminal returned no result.");

            var query = new RecoveryQuery
            {
                EcrReference = job.Request.EcrReference,
                PosInvoiceNumber = result.PosInvoiceNumber,
                Rrn = result.Rrn,
                RequestedAmount = job.Request.Amount,
            };

            if (result.Outcome == TerminalOutcome.Cancelled)
            {
                // Cancel may race with an approval on the terminal — confirm before closing the payment.
                TerminalTxnResult confirmed = await SafeStatusAsync(gateway, ctx, query, stoppingToken);
                if (confirmed.Outcome == TerminalOutcome.Approved || confirmed.Outcome == TerminalOutcome.Declined) result = confirmed;
            }

            if (result.Outcome == TerminalOutcome.Unknown)
            {
                _data.SaveCardPaymentResult(job.TransactionGuid, CardTxnStatus.Unknown, result, false, job.CompanyID,
                    CardTxnStatus.Sent, CardTxnStatus.AwaitingCard);
                await PushStatusAsync(job.TransactionGuid, job.CompanyID);
                for (int i = 0; i < ImmediateRecoveryTries && !stoppingToken.IsCancellationRequested; i++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
                    if (await RecoverCoreAsync(terminal, job.TransactionGuid, job.CashDrawerID, job.Request.Amount, query, stoppingToken) != CardTxnStatus.Unknown)
                        break;
                }
                return;
            }

            await ApplyResultAsync(job.TransactionGuid, job.CompanyID, job.Request.Amount, job.Request.CurrencyDecimals, result, CardTxnStatus.Sent, CardTxnStatus.AwaitingCard);
        }

        void OnTerminalMessage(CardPaymentJob job, TerminalMirrorMessage message)
        {
            if (message == null) return;
            string text = string.IsNullOrWhiteSpace(message.Text) ? message.Title : message.Text;
            try
            {
                _data.UpdateTerminalMessage(job.TransactionGuid, text, job.CompanyID);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not store terminal message for card payment {TransactionGuid}.", job.TransactionGuid);
            }
            _ = SendAsync(job.CompanyID, job.CashDrawerID, "TerminalMessage",
                new { transactionId = job.TransactionGuid, title = message.Title, text });
        }

        // ------------------------------------------------------------------ recovery / orphans (called by workers)

        public async Task RecoverStuckAsync(int companyId, CancellationToken ct)
        {
            DataTable rows = _data.SelectCardPaymentTransactionForRecovery(companyId, MaxAutoRecoveryAttempts);
            if (rows == null) return;
            foreach (DataRow row in rows.Rows)
            {
                if (ct.IsCancellationRequested) return;
                Guid guid = (Guid)row["Guid"];
                if (_active.ContainsKey(guid)) continue;

                var status = (CardTxnStatus)Simulate.Integer32(row["Status"]);
                Guid terminalGuid = (Guid)row["PaymentTerminalGuid"];
                int drawerId = Simulate.Integer32(row["CashDrawerID"]);
                decimal requested = Money(row["RequestedAmount"]);

                if (status == CardTxnStatus.Created)
                {
                    // Never marked Sent, so the terminal never received it — safe to fail.
                    if (_data.SaveCardPaymentResult(guid, CardTxnStatus.Failed,
                            TerminalTxnResult.Fail("Not sent to the terminal (server restarted). Please try again."), false, companyId, CardTxnStatus.Created))
                        await PushStatusAsync(guid, companyId);
                    continue;
                }

                SemaphoreSlim gate = TerminalLock(companyId, terminalGuid);
                if (!await gate.WaitAsync(0, ct)) continue;
                try
                {
                    if (_active.ContainsKey(guid)) continue;
                    if (status == CardTxnStatus.Sent || status == CardTxnStatus.AwaitingCard)
                    {
                        if (!_data.SaveCardPaymentResult(guid, CardTxnStatus.Unknown,
                                TerminalTxnResult.Unknown("No final response from the terminal (server restarted or connection lost)."),
                                false, companyId, CardTxnStatus.Sent, CardTxnStatus.AwaitingCard))
                            continue;
                        await PushStatusAsync(guid, companyId);
                    }

                    TblPaymentTerminal terminal = _terminals.LoadPaymentTerminal(terminalGuid, companyId);
                    if (terminal == null) continue;
                    var query = new RecoveryQuery
                    {
                        EcrReference = Simulate.String(row["EcrReference"]),
                        PosInvoiceNumber = Simulate.String(row["PosInvoiceNumber"]),
                        Rrn = Simulate.String(row["Rrn"]),
                        RequestedAmount = requested,
                    };
                    await RecoverCoreAsync(terminal, guid, drawerId, requested, query, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "Card payment {TransactionGuid} recovery failed.", guid);
                }
                finally
                {
                    gate.Release();
                }
            }
        }

        public async Task FlagOrphansAsync(int companyId)
        {
            DataTable rows = _data.FlagOrphanCardPaymentTransaction(companyId, OrphanMinutes);
            if (rows == null) return;
            foreach (DataRow row in rows.Rows)
            {
                Guid guid = (Guid)row["Guid"];
                _logger.LogWarning("Card payment {TransactionGuid} ({EcrReference}) approved but not linked to an invoice after {Minutes} minutes.",
                    guid, Simulate.String(row["EcrReference"]), OrphanMinutes);
                await SendAsync(companyId, Simulate.Integer32(row["CashDrawerID"]), "OrphanPaymentFlagged", new
                {
                    transactionId = guid,
                    approvedAmount = row["ApprovedAmount"] == DBNull.Value ? (decimal?)null : Money(row["ApprovedAmount"]),
                });
            }
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>Asks the terminal what happened. Approved/Declined/Cancelled close the payment; anything else stays Unknown.</summary>
        async Task<CardTxnStatus> RecoverCoreAsync(TblPaymentTerminal terminal, Guid guid, int cashDrawerId, decimal requested, RecoveryQuery query, CancellationToken ct)
        {
            _data.MarkRecoveryAttempt(guid, terminal.CompanyID);
            TerminalTxnResult r = await SafeStatusAsync(_factory.Resolve(terminal), Context(terminal), query, ct);
            if (r.Outcome == TerminalOutcome.Unknown || r.Outcome == TerminalOutcome.Failed)
            {
                _logger.LogInformation("Card payment {TransactionGuid} still unknown after status enquiry.", guid);
                return CardTxnStatus.Unknown;
            }
            if (r.Outcome == TerminalOutcome.Approved && _data.IsRrnUsedByAnotherPayment(guid, terminal.Guid, r.Rrn, terminal.CompanyID))
            {
                _logger.LogWarning("Card payment {TransactionGuid}: the terminal answered with RRN {Rrn}, which belongs to another payment. Left unknown.", guid, r.Rrn);
                return CardTxnStatus.Unknown;
            }
            return await ApplyResultAsync(guid, terminal.CompanyID, requested, terminal.CurrencyDecimals, r, CardTxnStatus.Unknown, CardTxnStatus.Sent, CardTxnStatus.AwaitingCard);
        }

        async Task<TerminalTxnResult> SafeStatusAsync(IPaymentTerminalGateway gateway, TerminalContext ctx, RecoveryQuery query, CancellationToken ct)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(ctx.Terminal.AckTimeoutSec, 5) + 25));
                return await gateway.GetStatusAsync(ctx, query, timeout.Token) ?? TerminalTxnResult.Unknown("No status returned.");
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Card terminal {TerminalCode} status enquiry failed.", ctx.Terminal.Code);
                return TerminalTxnResult.Unknown("Status enquiry failed.");
            }
        }

        async Task<CardTxnStatus> ApplyResultAsync(Guid guid, int companyId, decimal requested, int currencyDecimals, TerminalTxnResult r, params CardTxnStatus[] fromStatuses)
        {
            CardTxnStatus status;
            bool mismatch = false;
            switch (r.Outcome)
            {
                case TerminalOutcome.Approved:
                    status = CardTxnStatus.Approved;
                    decimal expected = TerminalAmount.Round(requested, currencyDecimals);
                    // DCC PosAmount is the cardholder currency. Minor-unit replies (1.235 as 1235) are the same sale.
                    r.ApprovedAmount = MerchantAmount(r.ApprovedAmount, expected, currencyDecimals, r.IsDcc);
                    mismatch = r.ApprovedAmount.Value != expected;
                    break;
                case TerminalOutcome.Declined: status = CardTxnStatus.Declined; break;
                case TerminalOutcome.Cancelled: status = CardTxnStatus.Cancelled; break;
                case TerminalOutcome.Failed: status = CardTxnStatus.Failed; break;
                default: status = CardTxnStatus.Unknown; break;
            }

            if (await SaveResultWithRetryAsync(guid, status, r, mismatch, companyId, fromStatuses))
            {
                _logger.LogInformation("Card payment {TransactionGuid} → {Status} ({ResponseCode}){Mismatch}.",
                    guid, status, r.ResponseCode, mismatch ? " amount mismatch" : "");
                await PushStatusAsync(guid, companyId);
            }
            return status;
        }

        /// <summary>
        /// A terminal answer must not be lost to a transient DB error (deadlock/timeout): retry, and if it still fails
        /// log the masked result so a supervisor can recover it from the log (web recovery needs the RRN).
        /// </summary>
        async Task<bool> SaveResultWithRetryAsync(Guid guid, CardTxnStatus status, TerminalTxnResult r, bool mismatch, int companyId,
            CardTxnStatus[] fromStatuses)
        {
            TimeSpan[] waits = { TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3) };
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (waits[attempt] > TimeSpan.Zero) await Task.Delay(waits[attempt]);
                    return _data.SaveCardPaymentResult(guid, status, r, mismatch, companyId, fromStatuses);
                }
                catch (Exception ex) when (attempt < waits.Length - 1)
                {
                    _logger.LogWarning(ex, "Card payment {TransactionGuid}: saving the terminal result failed, retrying.", guid);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "Card payment {TransactionGuid}: terminal result NOT saved. Status {Status}, amount {Amount}, RRN {Rrn}, auth {AuthCode}, terminal invoice {PosInvoiceNumber}, card {MaskedPan}.",
                        guid, status, r.ApprovedAmount, r.Rrn, r.AuthCode, r.PosInvoiceNumber, r.MaskedPan);
                    return false;
                }
            }
        }

        async Task PushStatusAsync(Guid guid, int companyId)
        {
            try
            {
                DataRow row = Row(_data.SelectCardPaymentTransaction(guid, companyId));
                if (row == null) return;
                await SendAsync(companyId, Simulate.Integer32(row["CashDrawerID"]), "PaymentStatusChanged", ToPayload(row));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not push status for card payment {TransactionGuid}.", guid);
            }
        }

        async Task SendAsync(int companyId, int cashDrawerId, string method, object payload)
        {
            try
            {
                await _hub.Clients.Group(PaymentsHub.DrawerGroup(companyId, cashDrawerId)).SendAsync(method, payload);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SignalR {Method} push failed.", method);
            }
        }

        /// <summary>Client-safe view of a transaction row (masked PAN only, no raw payloads).</summary>
        public static Dictionary<string, object> ToPayload(DataRow row)
        {
            var payload = new Dictionary<string, object>();
            foreach (DataColumn column in row.Table.Columns)
            {
                object value = row[column];
                if (value is DateTime at) value = DateTime.SpecifyKind(at, DateTimeKind.Utc);
                payload[column.ColumnName] = value == DBNull.Value ? null : value;
            }
            payload["StatusName"] = ((CardTxnStatus)Simulate.Integer32(row["Status"])).ToString();
            return payload;
        }

        /// <summary>Apex ReceiptNote is at most 240 characters. A blank note becomes a short code.</summary>
        static string FitReceiptNote(string note)
        {
            string text = (note ?? "").Trim();
            if (text.Length == 0) text = RandomReceiptNote();
            return text.Length <= 240 ? text : text.Substring(0, 240);
        }

        static string RandomReceiptNote()
        {
            const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            byte[] bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(6);
            var text = new System.Text.StringBuilder(6);
            foreach (byte b in bytes) text.Append(chars[b % chars.Length]);
            return text.ToString();
        }

        /// <summary>
        /// Amount to post on the invoice. Keeps the requested total when the terminal approved in the
        /// cardholder currency (DCC) or returned the same amount in minor units.
        /// </summary>
        static decimal MerchantAmount(decimal? reported, decimal expected, int decimals, bool isDcc)
        {
            if (isDcc || !reported.HasValue) return expected;
            decimal amount = reported.Value;
            if (TerminalAmount.Round(amount, decimals) == expected) return expected;
            int places = Math.Clamp(decimals, 0, 3);
            if (places > 0 && amount == decimal.Truncate(amount))
            {
                decimal factor = (decimal)Math.Pow(10, places);
                if (TerminalAmount.Round(amount / factor, decimals) == expected) return expected;
            }
            return TerminalAmount.Round(amount, decimals);
        }

        static DataRow Row(DataTable dt) => dt != null && dt.Rows.Count > 0 ? dt.Rows[0] : null;

        static decimal Money(object value) => value == null || value == DBNull.Value ? 0m : Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture);

        CardPaymentCreateResult Existing(CardPaymentCreateRequest req)
        {
            DataRow row = Row(_data.SelectCardPaymentTransactionByIdempotencyKey(req.IdempotencyKey, req.CompanyID));
            if (row == null) return null;
            return new CardPaymentCreateResult { Code = CardPaymentCreateCode.Existing, TransactionGuid = (Guid)row["Guid"] };
        }

        static CardPaymentCreateResult Invalid(string message) =>
            new CardPaymentCreateResult { Code = CardPaymentCreateCode.Invalid, Message = message };

        static string ValidateCreate(CardPaymentCreateRequest req)
        {
            if (req == null) return "Request is required.";
            if (req.CompanyID <= 0) return "Company is required.";
            if (req.UserID <= 0) return "User is required.";
            if (req.CashDrawerID <= 0) return "Cash drawer is required.";
            if (req.PaymentMethodID <= 0) return "Payment method is required.";
            if (req.Amount <= 0) return "Amount must be greater than zero.";
            string key = req.IdempotencyKey?.Trim() ?? "";
            if (key.Length < 8 || key.Length > 64) return "Idempotency key must be 8 to 64 characters.";
            return null;
        }

        void TryRegisterCompany(int companyId)
        {
            try
            {
                clsCardTerminalCompany.Register(companyId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not register company {CompanyID} for card payment workers.", companyId);
            }
        }
    }
}
