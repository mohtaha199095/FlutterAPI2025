using Microsoft.Data.SqlClient;
using System;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using WebApplication2.DataBaseTable;
using static WebApplication2.MainClasses.clsEnum;

namespace WebApplication2.cls
{
    public enum CardPaymentInsertOutcome
    {
        Inserted = 1,
        /// <summary>Same IdempotencyKey already exists — return that transaction, never send twice.</summary>
        Duplicate = 2,
        /// <summary>Another payment is in progress on this terminal (HTTP 409).</summary>
        TerminalBusy = 3,
        /// <summary>The drawer has an unresolved Unknown or orphan card payment.</summary>
        DrawerBlocked = 4,
    }

    public class clsCardPaymentTransaction
    {
        /// <summary>Columns safe to return to clients (no raw payloads).</summary>
        const string SafeColumns = @"
    c.Guid, c.IdempotencyKey, c.EcrReference, c.TxnType, c.Status, c.PaymentTerminalGuid,
    t.Code AS PaymentTerminalCode, t.AName AS PaymentTerminalAName, t.EName AS PaymentTerminalEName, t.ConnectionMode,
    c.CashDrawerID, c.POSSessionGuid, c.UserID, c.BranchID, c.PaymentMethodID, c.InvoiceGuid, c.DraftReference,
    c.OriginalTransactionGuid, c.RequestedAmount, c.ApprovedAmount, c.CurrencyCode, c.ResponseCode, c.ResponseText,
    c.Rrn, c.AuthCode, c.PosInvoiceNumber, c.BatchNumber, c.Stan, c.MaskedPan, c.CardScheme, c.IssuerName, c.CardType,
    c.EntryMode, c.CvmMethod, c.IsDcc, c.ReceiptText, c.ErrorMessage, c.AmountMismatch, c.RecoveryAttempts,
    c.LastRecoveryAt, c.LastTerminalMessage, c.OrphanFlaggedAt, c.ReviewedByUserID, c.ReviewedAt, c.ReviewNote,
    c.CompanyID, c.CreationDate, c.SentAt, c.CompletedAt";

        static SqlParameter Int(string name, int value) => new SqlParameter(name, SqlDbType.Int) { Value = value };
        static SqlParameter Id(string name, Guid value) => new SqlParameter(name, SqlDbType.UniqueIdentifier) { Value = value };
        static SqlParameter Text(string name, string value, int size) =>
            new SqlParameter(name, SqlDbType.NVarChar, size) { Value = string.IsNullOrEmpty(value) ? DBNull.Value : (object)Clip(value, size) };

        static string Clip(string value, int size) => size > 0 && value.Length > size ? value.Substring(0, size) : value;

        static string Con(int companyId) => new clsSQL().CreateDataBaseConnectionString(companyId);

        public DataTable SelectCardPaymentTransaction(Guid guid, int companyId)
        {
            clsSQL sql = new clsSQL();
            return sql.ExecuteQueryStatement("SELECT" + SafeColumns + @"
FROM tbl_CardPaymentTransaction c
INNER JOIN tbl_PaymentTerminal t ON t.Guid = c.PaymentTerminalGuid
WHERE c.Guid = @Guid", Con(companyId), new[] { Id("@Guid", guid) });
        }

        public DataTable SelectCardPaymentTransactionByIdempotencyKey(string idempotencyKey, int companyId)
        {
            clsSQL sql = new clsSQL();
            return sql.ExecuteQueryStatement("SELECT" + SafeColumns + @"
FROM tbl_CardPaymentTransaction c
INNER JOIN tbl_PaymentTerminal t ON t.Guid = c.PaymentTerminalGuid
WHERE c.IdempotencyKey = @IdempotencyKey", Con(companyId), new[] { Text("@IdempotencyKey", idempotencyKey, 64) });
        }

        /// <summary>
        /// Open items for a drawer: in progress, Unknown (not reviewed), and Approved but not linked to an invoice.
        /// Clients must resolve these before starting a new card sale (spec 8.4.5).
        /// </summary>
        public DataTable SelectOpenCardPaymentTransaction(int cashDrawerId, int companyId)
        {
            clsSQL sql = new clsSQL();
            return sql.ExecuteQueryStatement("SELECT" + SafeColumns + @"
FROM tbl_CardPaymentTransaction c
INNER JOIN tbl_PaymentTerminal t ON t.Guid = c.PaymentTerminalGuid
WHERE c.CashDrawerID = @CashDrawerID
  AND (c.Status IN (@Created, @Sent, @AwaitingCard)
       OR (c.ReviewedAt IS NULL AND c.Status = @Unknown)
       OR (c.ReviewedAt IS NULL AND c.Status = @Approved AND c.InvoiceGuid IS NULL))
ORDER BY c.CreationDate",
                Con(companyId),
                new[]
                {
                    Int("@CashDrawerID", cashDrawerId),
                    Int("@Created", (int)CardTxnStatus.Created),
                    Int("@Sent", (int)CardTxnStatus.Sent),
                    Int("@AwaitingCard", (int)CardTxnStatus.AwaitingCard),
                    Int("@Unknown", (int)CardTxnStatus.Unknown),
                    Int("@Approved", (int)CardTxnStatus.Approved),
                });
        }

        /// <summary>
        /// Inserts a Created sale unless the key is a duplicate, the terminal is busy, or the drawer is blocked.
        /// UPDLOCK/HOLDLOCK inside one transaction serializes concurrent requests for the same terminal/drawer.
        /// </summary>
        public CardPaymentInsertOutcome InsertCardPaymentTransaction(TblCardPaymentTransaction t)
        {
            SqlParameter[] prm =
            {
                Id("@Guid", t.Guid),
                Text("@IdempotencyKey", t.IdempotencyKey, 64),
                Text("@EcrReference", t.EcrReference, EcrReferenceMaxLength),
                Int("@TxnType", (int)t.TxnType),
                Int("@Status", (int)CardTxnStatus.Created),
                Id("@PaymentTerminalGuid", t.PaymentTerminalGuid),
                Int("@CashDrawerID", t.CashDrawerID ?? 0),
                new SqlParameter("@POSSessionGuid", SqlDbType.UniqueIdentifier) { Value = t.POSSessionGuid.HasValue ? (object)t.POSSessionGuid.Value : DBNull.Value },
                Int("@UserID", t.UserID),
                Int("@BranchID", t.BranchID),
                new SqlParameter("@PaymentMethodID", SqlDbType.Int) { Value = t.PaymentMethodID.HasValue ? (object)t.PaymentMethodID.Value : DBNull.Value },
                Text("@DraftReference", t.DraftReference, 50),
                new SqlParameter("@RequestedAmount", SqlDbType.Decimal) { Precision = 18, Scale = 3, Value = t.RequestedAmount },
                Text("@CurrencyCode", t.CurrencyCode, 3),
                Int("@CompanyID", t.CompanyID),
                Int("@Created", (int)CardTxnStatus.Created),
                Int("@Sent", (int)CardTxnStatus.Sent),
                Int("@AwaitingCard", (int)CardTxnStatus.AwaitingCard),
                Int("@Unknown", (int)CardTxnStatus.Unknown),
                Int("@Approved", (int)CardTxnStatus.Approved),
            };

            const string statement = @"
IF EXISTS (SELECT 1 FROM tbl_CardPaymentTransaction WITH (UPDLOCK, HOLDLOCK) WHERE IdempotencyKey = @IdempotencyKey)
BEGIN SELECT 2; RETURN; END

IF EXISTS (SELECT 1 FROM tbl_CardPaymentTransaction WITH (UPDLOCK, HOLDLOCK)
           WHERE PaymentTerminalGuid = @PaymentTerminalGuid AND Status IN (@Created, @Sent, @AwaitingCard))
BEGIN SELECT 3; RETURN; END

IF EXISTS (SELECT 1 FROM tbl_CardPaymentTransaction WITH (UPDLOCK, HOLDLOCK)
           WHERE CashDrawerID = @CashDrawerID AND ReviewedAt IS NULL
             AND (Status = @Unknown OR (Status = @Approved AND InvoiceGuid IS NULL AND OrphanFlaggedAt IS NOT NULL)))
BEGIN SELECT 4; RETURN; END

INSERT INTO tbl_CardPaymentTransaction
    (Guid, IdempotencyKey, EcrReference, TxnType, Status, PaymentTerminalGuid, CashDrawerID, POSSessionGuid, UserID, BranchID,
     PaymentMethodID, DraftReference, RequestedAmount, CurrencyCode, CompanyID, CreationDate)
VALUES
    (@Guid, @IdempotencyKey, @EcrReference, @TxnType, @Status, @PaymentTerminalGuid, @CashDrawerID, @POSSessionGuid, @UserID, @BranchID,
     @PaymentMethodID, @DraftReference, @RequestedAmount, @CurrencyCode, @CompanyID, SYSUTCDATETIME());
SELECT 1;";

            clsSQL sql = new clsSQL();
            string con = Con(t.CompanyID);
            using (SqlConnection connection = new SqlConnection(con))
            {
                connection.Open();
                using (SqlTransaction trn = connection.BeginTransaction())
                {
                    try
                    {
                        int outcome = Simulate.Integer32(sql.ExecuteScalar(statement, prm, con, trn));
                        trn.Commit();
                        return (CardPaymentInsertOutcome)outcome;
                    }
                    catch (SqlException ex) when (ex.Number == 2601 || ex.Number == 2627)
                    {
                        trn.Rollback();
                        return CardPaymentInsertOutcome.Duplicate;
                    }
                    catch
                    {
                        trn.Rollback();
                        throw;
                    }
                }
            }
        }

        public bool MarkSent(Guid guid, int companyId)
        {
            clsSQL sql = new clsSQL();
            return sql.ExecuteNonQueryStatement(@"
UPDATE tbl_CardPaymentTransaction SET Status = @Sent, SentAt = SYSUTCDATETIME()
WHERE Guid = @Guid AND Status = @Created",
                Con(companyId),
                new[] { Id("@Guid", guid), Int("@Sent", (int)CardTxnStatus.Sent), Int("@Created", (int)CardTxnStatus.Created) }) > 0;
        }

        /// <summary>First terminal prompt moves Sent → AwaitingCard; every prompt is kept for polling clients.</summary>
        public void UpdateTerminalMessage(Guid guid, string message, int companyId)
        {
            clsSQL sql = new clsSQL();
            sql.ExecuteNonQueryStatement(@"
UPDATE tbl_CardPaymentTransaction
SET LastTerminalMessage = @Message,
    Status = CASE WHEN Status = @Sent THEN @AwaitingCard ELSE Status END
WHERE Guid = @Guid AND Status IN (@Sent, @AwaitingCard)",
                Con(companyId),
                new[]
                {
                    Id("@Guid", guid), Text("@Message", message, 200),
                    Int("@Sent", (int)CardTxnStatus.Sent), Int("@AwaitingCard", (int)CardTxnStatus.AwaitingCard),
                });
        }

        /// <summary>Stores a gateway result. Only moves forward from the given statuses, so a late result never overwrites a newer one.</summary>
        public bool SaveCardPaymentResult(Guid guid, CardTxnStatus status, TerminalTxnResult r, bool amountMismatch, int companyId, params CardTxnStatus[] fromStatuses)
        {
            var fromList = new StringBuilder();
            var prm = new System.Collections.Generic.List<SqlParameter>
            {
                Id("@Guid", guid),
                Int("@Status", (int)status),
                new SqlParameter("@IsFinal", SqlDbType.Bit) { Value = status != CardTxnStatus.Unknown },
                new SqlParameter("@AmountMismatch", SqlDbType.Bit) { Value = amountMismatch },
                Text("@ResponseCode", r.ResponseCode, 10),
                Text("@ResponseText", r.ResponseText, 500),
                new SqlParameter("@ApprovedAmount", SqlDbType.Decimal) { Precision = 18, Scale = 3, Value = r.ApprovedAmount.HasValue ? (object)r.ApprovedAmount.Value : DBNull.Value },
                Text("@Rrn", r.Rrn, 20),
                Text("@AuthCode", r.AuthCode, 12),
                Text("@PosInvoiceNumber", r.PosInvoiceNumber, 30),
                Text("@BatchNumber", r.BatchNumber, 20),
                Text("@Stan", r.Stan, 12),
                Text("@MaskedPan", TerminalAmount.MaskPan(r.MaskedPan), 19),
                Text("@CardScheme", r.CardScheme, 50),
                Text("@IssuerName", r.IssuerName, 100),
                Text("@CardType", r.CardType, 10),
                new SqlParameter("@EntryMode", SqlDbType.Int) { Value = r.EntryMode.HasValue ? (object)(int)r.EntryMode.Value : DBNull.Value },
                new SqlParameter("@CvmMethod", SqlDbType.Int) { Value = r.CvmMethod.HasValue ? (object)r.CvmMethod.Value : DBNull.Value },
                new SqlParameter("@IsDcc", SqlDbType.Bit) { Value = r.IsDcc },
                Text("@DccJson", r.DccJson, -1),
                Text("@EmvAid", r.EmvAid, 32),
                Text("@EmvAppName", r.EmvAppName, 50),
                Text("@EmvTvr", r.EmvTvr, 10),
                Text("@ReceiptText", r.ReceiptText, -1),
                Text("@RawRequestMasked", r.RawRequestMasked, -1),
                Text("@RawResponseMasked", r.RawResponseMasked, -1),
                Text("@ErrorMessage", r.ErrorMessage, 1000),
            };
            for (int i = 0; i < fromStatuses.Length; i++)
            {
                fromList.Append(i == 0 ? "" : ", ").Append("@From").Append(i);
                prm.Add(Int("@From" + i, (int)fromStatuses[i]));
            }

            clsSQL sql = new clsSQL();
            return sql.ExecuteNonQueryStatement(@"
UPDATE tbl_CardPaymentTransaction SET
    Status = @Status,
    AmountMismatch = @AmountMismatch,
    ResponseCode = COALESCE(@ResponseCode, ResponseCode),
    ResponseText = COALESCE(@ResponseText, ResponseText),
    ApprovedAmount = COALESCE(@ApprovedAmount, ApprovedAmount),
    Rrn = COALESCE(@Rrn, Rrn),
    AuthCode = COALESCE(@AuthCode, AuthCode),
    PosInvoiceNumber = COALESCE(@PosInvoiceNumber, PosInvoiceNumber),
    BatchNumber = COALESCE(@BatchNumber, BatchNumber),
    Stan = COALESCE(@Stan, Stan),
    MaskedPan = COALESCE(@MaskedPan, MaskedPan),
    CardScheme = COALESCE(@CardScheme, CardScheme),
    IssuerName = COALESCE(@IssuerName, IssuerName),
    CardType = COALESCE(@CardType, CardType),
    EntryMode = COALESCE(@EntryMode, EntryMode),
    CvmMethod = COALESCE(@CvmMethod, CvmMethod),
    IsDcc = @IsDcc,
    DccJson = COALESCE(@DccJson, DccJson),
    EmvAid = COALESCE(@EmvAid, EmvAid),
    EmvAppName = COALESCE(@EmvAppName, EmvAppName),
    EmvTvr = COALESCE(@EmvTvr, EmvTvr),
    ReceiptText = COALESCE(@ReceiptText, ReceiptText),
    RawRequestMasked = COALESCE(@RawRequestMasked, RawRequestMasked),
    RawResponseMasked = COALESCE(@RawResponseMasked, RawResponseMasked),
    ErrorMessage = @ErrorMessage,
    CompletedAt = CASE WHEN @IsFinal = 1 THEN SYSUTCDATETIME() ELSE CompletedAt END
WHERE Guid = @Guid AND Status IN (" + fromList + ")",
                Con(companyId), prm.ToArray()) > 0;
        }

        public void MarkRecoveryAttempt(Guid guid, int companyId)
        {
            clsSQL sql = new clsSQL();
            sql.ExecuteNonQueryStatement(@"
UPDATE tbl_CardPaymentTransaction SET RecoveryAttempts = RecoveryAttempts + 1, LastRecoveryAt = SYSUTCDATETIME()
WHERE Guid = @Guid",
                Con(companyId), new[] { Id("@Guid", guid) });
        }

        /// <summary>
        /// Transactions the recovery worker should look at: Created but never sent (server restart),
        /// Sent/AwaitingCard past T2 + 60s (after the worker's own ceiling), and Unknown not yet reviewed with attempts left.
        /// </summary>
        public DataTable SelectCardPaymentTransactionForRecovery(int companyId, int maxAttempts)
        {
            clsSQL sql = new clsSQL();
            return sql.ExecuteQueryStatement(@"
SELECT c.Guid, c.Status, c.PaymentTerminalGuid, c.EcrReference, c.PosInvoiceNumber, c.Rrn, c.RequestedAmount, c.CashDrawerID
FROM tbl_CardPaymentTransaction c
INNER JOIN tbl_PaymentTerminal t ON t.Guid = c.PaymentTerminalGuid
WHERE (c.Status = @Created AND c.CreationDate < DATEADD(SECOND, -120, SYSUTCDATETIME()))
   OR (c.Status IN (@Sent, @AwaitingCard)
       AND c.SentAt < DATEADD(SECOND, -(t.ResponseTimeoutSec + 60), SYSUTCDATETIME()))
   OR (c.Status = @Unknown AND c.ReviewedAt IS NULL AND c.RecoveryAttempts < @MaxAttempts
       AND (c.LastRecoveryAt IS NULL OR c.LastRecoveryAt < DATEADD(SECOND, -60, SYSUTCDATETIME())))",
                Con(companyId),
                new[]
                {
                    Int("@Created", (int)CardTxnStatus.Created),
                    Int("@Sent", (int)CardTxnStatus.Sent),
                    Int("@AwaitingCard", (int)CardTxnStatus.AwaitingCard),
                    Int("@Unknown", (int)CardTxnStatus.Unknown),
                    Int("@MaxAttempts", maxAttempts),
                });
        }

        /// <summary>Rule 4.2.7: Approved but not linked to an invoice within the given minutes. Returns the newly flagged rows.</summary>
        public DataTable FlagOrphanCardPaymentTransaction(int companyId, int minutes)
        {
            clsSQL sql = new clsSQL();
            return sql.ExecuteQueryStatement(@"
UPDATE tbl_CardPaymentTransaction SET OrphanFlaggedAt = SYSUTCDATETIME()
OUTPUT inserted.Guid, inserted.CashDrawerID, inserted.ApprovedAmount, inserted.EcrReference
WHERE Status = @Approved AND InvoiceGuid IS NULL AND OrphanFlaggedAt IS NULL AND ReviewedAt IS NULL
  AND CompletedAt < DATEADD(MINUTE, -@Minutes, SYSUTCDATETIME())",
                Con(companyId),
                new[] { Int("@Approved", (int)CardTxnStatus.Approved), Int("@Minutes", minutes) });
        }

        /// <summary>Supervisor review of an Unknown, orphan, or amount-mismatch payment. Unblocks the drawer; does not change the status.</summary>
        public bool ReviewCardPaymentTransaction(Guid guid, int userId, string note, int companyId)
        {
            clsSQL sql = new clsSQL();
            return sql.ExecuteNonQueryStatement(@"
UPDATE tbl_CardPaymentTransaction
SET ReviewedByUserID = @UserID, ReviewedAt = SYSUTCDATETIME(), ReviewNote = @Note
WHERE Guid = @Guid AND ReviewedAt IS NULL
  AND (Status = @Unknown OR (Status = @Approved AND InvoiceGuid IS NULL))",
                Con(companyId),
                new[]
                {
                    Id("@Guid", guid), Int("@UserID", userId), Text("@Note", note, 500),
                    Int("@Unknown", (int)CardTxnStatus.Unknown), Int("@Approved", (int)CardTxnStatus.Approved),
                }) > 0;
        }

        /// <summary>
        /// Rule 4.2.6, step 1 (inside the invoice save transaction, row locked until commit): the payment must be
        /// Approved, not yet used, same drawer + payment method, amount = invoice total rounded to the terminal
        /// currency, and any amount mismatch reviewed. Returns an error message, or null with the terminal's bank.
        /// </summary>
        public string CheckCardPaymentForInvoice(Guid guid, int cashDrawerId, int paymentMethodId, decimal invoiceTotal,
            int companyId, SqlTransaction trn, out int bankId)
        {
            bankId = 0;
            clsSQL sql = new clsSQL();
            DataTable dt = sql.ExecuteQueryStatement(@"
SELECT c.Status, c.CashDrawerID, c.PaymentMethodID, c.ApprovedAmount, c.AmountMismatch, c.ReviewedAt, c.InvoiceGuid,
       t.BankID, t.CurrencyDecimals
FROM tbl_CardPaymentTransaction c WITH (UPDLOCK, ROWLOCK)
INNER JOIN tbl_PaymentTerminal t ON t.Guid = c.PaymentTerminalGuid
WHERE c.Guid = @Guid", Con(companyId), new[] { Id("@Guid", guid) }, trn);
            if (dt == null || dt.Rows.Count == 0) return "Card payment not found.";

            DataRow r = dt.Rows[0];
            if (r["InvoiceGuid"] != DBNull.Value) return "This card payment is already used on another invoice.";
            if (Simulate.Integer32(r["Status"]) != (int)CardTxnStatus.Approved) return "This card payment is not approved.";
            if (Simulate.Integer32(r["CashDrawerID"]) != cashDrawerId) return "This card payment belongs to another cash drawer.";
            if (Simulate.Integer32(r["PaymentMethodID"]) != paymentMethodId) return "This card payment was made with another payment method.";
            if (Simulate.Bool(r["AmountMismatch"]) && r["ReviewedAt"] == DBNull.Value)
                return "The terminal approved a different amount. A supervisor must review this card payment first.";

            decimal approved = Convert.ToDecimal(r["ApprovedAmount"], CultureInfo.InvariantCulture);
            decimal expected = TerminalAmount.Round(invoiceTotal, Simulate.Integer32(r["CurrencyDecimals"]));
            if (approved != expected)
                return "Card amount " + approved.ToString("0.###", CultureInfo.InvariantCulture)
                    + " does not match the invoice total " + expected.ToString("0.###", CultureInfo.InvariantCulture) + ".";

            bankId = r["BankID"] == DBNull.Value ? 0 : Simulate.Integer32(r["BankID"]);
            return null;
        }

        /// <summary>
        /// Invoice that already consumed this card payment on this drawer (the save was retried after its response
        /// was lost), or null. The same approved payment can only belong to one sale, so the retry is that sale.
        /// </summary>
        public string SelectLinkedInvoiceGuid(Guid guid, int cashDrawerId, int companyId, SqlTransaction trn)
        {
            clsSQL sql = new clsSQL();
            object value = sql.ExecuteScalar(@"
SELECT TOP 1 h.Guid
FROM tbl_CardPaymentTransaction c
INNER JOIN tbl_InvoiceHeader h ON h.Guid = c.InvoiceGuid
WHERE c.Guid = @Guid AND c.Status = @Linked AND c.CashDrawerID = @CashDrawerID",
                new[] { Id("@Guid", guid), Int("@Linked", (int)CardTxnStatus.LinkedToInvoice), Int("@CashDrawerID", cashDrawerId) },
                Con(companyId), trn);
            return value == null || value == DBNull.Value ? null : value.ToString();
        }

        /// <summary>Card payment already linked to this invoice (row locked until commit), or null.</summary>
        public DataRow SelectCardPaymentLinkedToInvoice(Guid invoiceGuid, int companyId, SqlTransaction trn)
        {
            clsSQL sql = new clsSQL();
            DataTable dt = sql.ExecuteQueryStatement(@"
SELECT TOP 1 c.Guid, c.PaymentMethodID, c.ApprovedAmount, t.BankID, t.CurrencyDecimals
FROM tbl_CardPaymentTransaction c WITH (UPDLOCK, ROWLOCK)
INNER JOIN tbl_PaymentTerminal t ON t.Guid = c.PaymentTerminalGuid
WHERE c.InvoiceGuid = @InvoiceGuid AND c.Status = @Linked", Con(companyId),
                new[] { Id("@InvoiceGuid", invoiceGuid), Int("@Linked", (int)CardTxnStatus.LinkedToInvoice) }, trn);
            return dt != null && dt.Rows.Count > 0 ? dt.Rows[0] : null;
        }

        /// <summary>True when another payment on the same terminal already holds this RRN (a slip can only prove one payment).</summary>
        public bool IsRrnUsedByAnotherPayment(Guid guid, Guid terminalGuid, string rrn, int companyId)
        {
            if (string.IsNullOrWhiteSpace(rrn)) return false;
            clsSQL sql = new clsSQL();
            object value = sql.ExecuteScalar(@"
SELECT COUNT(1) FROM tbl_CardPaymentTransaction
WHERE PaymentTerminalGuid = @TerminalGuid AND Rrn = @Rrn AND Guid <> @Guid
  AND Status IN (@Approved, @Linked, @Voided, @Refunded)",
                new[]
                {
                    Id("@Guid", guid), Id("@TerminalGuid", terminalGuid), Text("@Rrn", rrn.Trim(), 20),
                    Int("@Approved", (int)CardTxnStatus.Approved), Int("@Linked", (int)CardTxnStatus.LinkedToInvoice),
                    Int("@Voided", (int)CardTxnStatus.Voided), Int("@Refunded", (int)CardTxnStatus.Refunded),
                },
                Con(companyId), null);
            return Simulate.Integer32(value) > 0;
        }

        /// <summary>Rule 4.2.6, step 2: consume the Approved payment once (same transaction as the invoice insert/update).</summary>
        public bool LinkCardPaymentToInvoice(Guid guid, Guid invoiceGuid, int companyId, SqlTransaction trn)
        {
            clsSQL sql = new clsSQL();
            return sql.ExecuteNonQueryStatement(@"
UPDATE tbl_CardPaymentTransaction
SET InvoiceGuid = @InvoiceGuid, Status = @Linked
WHERE Guid = @Guid AND Status = @Approved AND InvoiceGuid IS NULL",
                Con(companyId),
                new[]
                {
                    Id("@Guid", guid), Id("@InvoiceGuid", invoiceGuid),
                    Int("@Linked", (int)CardTxnStatus.LinkedToInvoice), Int("@Approved", (int)CardTxnStatus.Approved),
                },
                trn) == 1;
        }

        /// <summary>Best-effort unlink when an invoice is permanently wiped. Does not throw.</summary>
        public void ClearInvoiceLink(Guid invoiceGuid, int companyId, SqlTransaction trn)
        {
            try
            {
                if (invoiceGuid == Guid.Empty) return;
                clsSQL sql = new clsSQL();
                sql.ExecuteNonQueryStatement(@"
UPDATE tbl_CardPaymentTransaction
SET InvoiceGuid = NULL,
    Status = CASE WHEN Status = @Linked THEN @Approved ELSE Status END
WHERE InvoiceGuid = @InvoiceGuid",
                    Con(companyId),
                    new[]
                    {
                        Id("@InvoiceGuid", invoiceGuid),
                        Int("@Linked", (int)CardTxnStatus.LinkedToInvoice),
                        Int("@Approved", (int)CardTxnStatus.Approved),
                    },
                    trn);
            }
            catch
            {
                // Wipe must not fail because of card-payment unlink.
            }
        }

        public const int EcrReferenceMaxLength = 30;
        public const int WebInvoiceNumberMaxLength = 6;
        public const int PrinterInvoiceNumberMaxLength = 30;

        const int DrawerCodeMaxLength = 12;
        const int RandomSuffixLength = 4;
        const string RandomAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

        /// <summary>tbl_CashDrawer has no Code column, so the drawer code is derived from its ID (e.g. 1 → D01).</summary>
        public static string BuildDrawerCode(int cashDrawerId)
        {
            return "D" + cashDrawerId.ToString("00", CultureInfo.InvariantCulture);
        }

        public static string GenerateEcrReference(int cashDrawerId)
        {
            return GenerateEcrReference(BuildDrawerCode(cashDrawerId), DateTime.UtcNow);
        }

        /// <summary>{DrawerCode}-{yyMMddHHmmss}-{4 random}, e.g. D01-261029143015-7K2Q. Always ASCII and ≤ 30 chars.</summary>
        public static string GenerateEcrReference(string drawerCode, DateTime utcNow)
        {
            var code = new StringBuilder();
            foreach (char c in (drawerCode ?? "").ToUpperInvariant())
            {
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                    code.Append(c);
            }
            string safeCode = code.Length == 0 ? "D00" : code.ToString();
            if (safeCode.Length > DrawerCodeMaxLength)
                safeCode = safeCode.Substring(safeCode.Length - DrawerCodeMaxLength);

            return safeCode + "-" + utcNow.ToString("yyMMddHHmmss", CultureInfo.InvariantCulture) + "-" + RandomSuffix();
        }

        /// <summary>
        /// Invoice number sent to the terminal: ≤ 6 chars for web InvoiceNumber, ≤ 30 for the printer field.
        /// Keeps the rightmost characters because the trailing digits are what distinguish invoices.
        /// </summary>
        public static string FitInvoiceNumber(string invoiceNumber, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(invoiceNumber) || maxLength <= 0) return "";
            string value = invoiceNumber.Trim();
            return value.Length <= maxLength ? value : value.Substring(value.Length - maxLength);
        }

        static string RandomSuffix()
        {
            var chars = new char[RandomSuffixLength];
            for (int i = 0; i < chars.Length; i++)
                chars[i] = RandomAlphabet[RandomNumberGenerator.GetInt32(RandomAlphabet.Length)];
            return new string(chars);
        }
    }
}
