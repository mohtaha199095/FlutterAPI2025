using Microsoft.Data.SqlClient;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.RegularExpressions;
using WebApplication2.DataBaseTable;
using static WebApplication2.MainClasses.clsEnum;

namespace WebApplication2.cls
{
    public class PaymentTerminalSaveRequest
    {
        public string Guid { get; set; }
        public string Code { get; set; }
        public string AName { get; set; }
        public string EName { get; set; }
        public int Provider { get; set; } = (int)TerminalProvider.ApexNetwork;
        public int ConnectionMode { get; set; }
        public int BranchID { get; set; }
        public int BankID { get; set; }
        public string Tid { get; set; }
        public string Mid { get; set; }
        // Write-only. Blank = keep the stored key.
        public string SecureKey { get; set; }
        public bool ClearSecureKey { get; set; }
        public string CurrencyNumericCode { get; set; }
        public int CurrencyDecimals { get; set; } = 2;
        public string SoapEndpointUrl { get; set; }
        public string PosAgentGuid { get; set; }
        public string ComPortName { get; set; }
        public int BaudRate { get; set; } = 115200;
        public int DataBits { get; set; } = 8;
        public int Parity { get; set; }
        public int StopBits { get; set; } = 1;
        public int AckTimeoutSec { get; set; } = 5;
        public int ResponseTimeoutSec { get; set; } = 60;
        public int RetryCount { get; set; } = 3;
        public int PrintPosReceipt { get; set; }
        public int ReceiptNoteMode { get; set; }
        public int PrinterWidth { get; set; } = 40;
        public bool SendMirrorMessages { get; set; } = true;
        public bool IsActive { get; set; } = true;
        // Base64 tbl_PaymentTerminal.RowVersion from the last select; empty on insert.
        public string RowVersion { get; set; }
        public int CompanyID { get; set; }
        public int UserID { get; set; }
    }

    public class clsPaymentTerminal
    {
        static readonly int[] AllowedBaudRates = { 9600, 19200, 38400, 57600, 115200 };

        public DataTable SelectPaymentTerminal(Guid guid, bool activeOnly, int CompanyID, SqlTransaction trn = null)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@Guid", SqlDbType.UniqueIdentifier) { Value = guid },
                new SqlParameter("@ActiveOnly", SqlDbType.Bit) { Value = activeOnly },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
            };

            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(@"
SELECT t.Guid, t.Code, t.AName, t.EName, t.Provider, t.ConnectionMode,
       t.BranchID, b.AName AS BranchAName, b.EName AS BranchEName,
       t.BankID, bk.AName AS BankAName, bk.EName AS BankEName,
       t.Tid, t.Mid,
       CAST(CASE WHEN ISNULL(t.MerchantSecureKeyEncrypted, N'') = N'' THEN 0 ELSE 1 END AS BIT) AS HasSecureKey,
       t.CurrencyNumericCode, t.CurrencyDecimals, t.SoapEndpointUrl,
       t.PosAgentGuid, a.Name AS PosAgentName, CAST(ISNULL(a.IsOnline, 0) AS BIT) AS IsAgentOnline,
       t.ComPortName, t.BaudRate, t.DataBits, t.Parity, t.StopBits,
       t.AckTimeoutSec, t.ResponseTimeoutSec, t.RetryCount,
       t.PrintPosReceipt, t.ReceiptNoteMode, t.PrinterWidth, t.SendMirrorMessages,
       t.IsActive, t.LastHealthStatus, t.LastHealthCheckAt,
       t.CompanyID, t.CreationUserID, t.CreationDate, t.ModificationUserID, t.ModificationDate, t.RowVersion
FROM tbl_PaymentTerminal t
LEFT JOIN tbl_Branch b ON b.ID = t.BranchID
LEFT JOIN tbl_Banks bk ON bk.ID = t.BankID
LEFT JOIN tbl_PosAgent a ON a.Guid = t.PosAgentGuid
WHERE (t.Guid = @Guid OR @Guid = '00000000-0000-0000-0000-000000000000')
  AND (t.IsActive = 1 OR @ActiveOnly = 0)
  AND (t.CompanyID = @CompanyID OR @CompanyID = 0)
ORDER BY t.Code", clsSQL.CreateDataBaseConnectionString(CompanyID), prm, trn);
        }

        /// <summary>Returns an empty string when valid, otherwise the first validation message.</summary>
        public string Validate(PaymentTerminalSaveRequest r, bool hasStoredSecureKey)
        {
            if (r.CompanyID <= 0 || r.UserID <= 0) return "Please sign in again.";

            string code = (r.Code ?? "").Trim();
            if (code.Length == 0) return "Please fill terminal code";
            if (code.Length > 30) return "Terminal code must be 30 characters or less";
            if (string.IsNullOrWhiteSpace(r.AName)) return "Please fill Arabic Name";
            if (r.AName.Trim().Length > 100 || (r.EName ?? "").Trim().Length > 100) return "Name must be 100 characters or less";

            if (!Enum.IsDefined(typeof(TerminalProvider), r.Provider)) return "Please select terminal provider";
            if (!Enum.IsDefined(typeof(TerminalConnectionMode), r.ConnectionMode)) return "Please select connection mode";
            var mode = (TerminalConnectionMode)r.ConnectionMode;

            if (r.BranchID <= 0) return "Please fill branch";
            if (mode != TerminalConnectionMode.Simulator && r.BankID <= 0) return "Please select the bank account for this terminal";

            string tid = (r.Tid ?? "").Trim();
            if (tid.Length == 0) return "Please fill TID";
            if (tid.Length > 8 || !Regex.IsMatch(tid, "^[A-Za-z0-9]+$")) return "TID must be up to 8 letters or digits";

            string mid = (r.Mid ?? "").Trim();
            if (mode == TerminalConnectionMode.Web && mid.Length == 0) return "Please fill MID";
            if (mid.Length > 15 || (mid.Length > 0 && !Regex.IsMatch(mid, "^[A-Za-z0-9]+$"))) return "MID must be up to 15 letters or digits";

            bool willHaveKey = !string.IsNullOrWhiteSpace(r.SecureKey) || (hasStoredSecureKey && !r.ClearSecureKey);
            if (mode == TerminalConnectionMode.Web && !willHaveKey) return "Please fill merchant secure key";

            if (!Regex.IsMatch((r.CurrencyNumericCode ?? "").Trim(), "^[0-9]{3}$")) return "Currency code must be 3 digits (e.g. 784 for AED)";
            if (r.CurrencyDecimals < 0 || r.CurrencyDecimals > 3) return "Currency decimals must be between 0 and 3";

            if (mode == TerminalConnectionMode.Web)
            {
                string url = (r.SoapEndpointUrl ?? "").Trim();
                if (url.Length == 0) return "Please fill SOAP endpoint URL";
                if (url.Length > 500
                    || !Uri.TryCreate(url, UriKind.Absolute, out Uri uri)
                    || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    return "SOAP endpoint URL must be a valid http or https address";
            }

            if (mode == TerminalConnectionMode.Serial)
            {
                if (!Regex.IsMatch((r.ComPortName ?? "").Trim(), "^COM[0-9]{1,3}$", RegexOptions.IgnoreCase)) return "COM port must look like COM7";
                if (!string.IsNullOrWhiteSpace(r.PosAgentGuid) && !System.Guid.TryParse(r.PosAgentGuid, out _)) return "Please select a valid POS device";
                if (!AllowedBaudRates.Contains(r.BaudRate)) return "Baud rate is not supported";
                if (r.DataBits != 7 && r.DataBits != 8) return "Data bits must be 7 or 8";
                if (r.Parity < 0 || r.Parity > 4) return "Parity is not supported";
                if (r.StopBits < 1 || r.StopBits > 3) return "Stop bits is not supported";
            }

            if (r.AckTimeoutSec < 1 || r.AckTimeoutSec > 30) return "ACK timeout must be between 1 and 30 seconds";
            if (r.ResponseTimeoutSec < 10 || r.ResponseTimeoutSec > 120) return "Response timeout must be between 10 and 120 seconds";
            if (r.RetryCount < 0 || r.RetryCount > 5) return "Retry count must be between 0 and 5";
            if (r.PrintPosReceipt < 0 || r.PrintPosReceipt > 3) return "Please select terminal receipt option";
            if (r.ReceiptNoteMode < 0 || r.ReceiptNoteMode > 4) return "Receipt note mode must be between 0 and 4";
            if (r.PrinterWidth < 20 || r.PrinterWidth > 80) return "Printer width must be between 20 and 80";

            return "";
        }

        static SqlParameter[] BuildSaveParameters(PaymentTerminalSaveRequest r, Guid guid, string encryptedKey, bool updateKey, byte[] rowVersion)
        {
            var mode = (TerminalConnectionMode)r.ConnectionMode;
            bool isWeb = mode == TerminalConnectionMode.Web;
            bool isSerial = mode == TerminalConnectionMode.Serial;
            Guid agentGuid = isSerial && System.Guid.TryParse(r.PosAgentGuid, out Guid g) ? g : System.Guid.Empty;

            return new[]
            {
                new SqlParameter("@Guid", SqlDbType.UniqueIdentifier) { Value = guid },
                new SqlParameter("@Code", SqlDbType.NVarChar, 30) { Value = r.Code.Trim() },
                new SqlParameter("@AName", SqlDbType.NVarChar, 100) { Value = r.AName.Trim() },
                new SqlParameter("@EName", SqlDbType.NVarChar, 100) { Value = (object)NullIfBlank(r.EName) ?? DBNull.Value },
                new SqlParameter("@Provider", SqlDbType.Int) { Value = r.Provider },
                new SqlParameter("@ConnectionMode", SqlDbType.Int) { Value = r.ConnectionMode },
                new SqlParameter("@BranchID", SqlDbType.Int) { Value = r.BranchID },
                new SqlParameter("@BankID", SqlDbType.Int) { Value = r.BankID > 0 ? (object)r.BankID : DBNull.Value },
                new SqlParameter("@Tid", SqlDbType.NVarChar, 8) { Value = r.Tid.Trim() },
                new SqlParameter("@Mid", SqlDbType.NVarChar, 15) { Value = (object)NullIfBlank(r.Mid) ?? DBNull.Value },
                new SqlParameter("@UpdateKey", SqlDbType.Bit) { Value = updateKey },
                new SqlParameter("@MerchantSecureKeyEncrypted", SqlDbType.NVarChar, -1) { Value = (object)encryptedKey ?? DBNull.Value },
                new SqlParameter("@CurrencyNumericCode", SqlDbType.NVarChar, 3) { Value = r.CurrencyNumericCode.Trim() },
                new SqlParameter("@CurrencyDecimals", SqlDbType.TinyInt) { Value = (byte)r.CurrencyDecimals },
                new SqlParameter("@SoapEndpointUrl", SqlDbType.NVarChar, 500) { Value = isWeb ? (object)r.SoapEndpointUrl.Trim() : DBNull.Value },
                new SqlParameter("@PosAgentGuid", SqlDbType.UniqueIdentifier) { Value = agentGuid != System.Guid.Empty ? (object)agentGuid : DBNull.Value },
                new SqlParameter("@ComPortName", SqlDbType.NVarChar, 20) { Value = isSerial ? (object)r.ComPortName.Trim().ToUpperInvariant() : DBNull.Value },
                new SqlParameter("@BaudRate", SqlDbType.Int) { Value = r.BaudRate },
                new SqlParameter("@DataBits", SqlDbType.Int) { Value = r.DataBits },
                new SqlParameter("@Parity", SqlDbType.Int) { Value = r.Parity },
                new SqlParameter("@StopBits", SqlDbType.Int) { Value = r.StopBits },
                new SqlParameter("@AckTimeoutSec", SqlDbType.Int) { Value = r.AckTimeoutSec },
                new SqlParameter("@ResponseTimeoutSec", SqlDbType.Int) { Value = r.ResponseTimeoutSec },
                new SqlParameter("@RetryCount", SqlDbType.Int) { Value = r.RetryCount },
                new SqlParameter("@PrintPosReceipt", SqlDbType.TinyInt) { Value = (byte)r.PrintPosReceipt },
                new SqlParameter("@ReceiptNoteMode", SqlDbType.TinyInt) { Value = (byte)r.ReceiptNoteMode },
                new SqlParameter("@PrinterWidth", SqlDbType.Int) { Value = r.PrinterWidth },
                new SqlParameter("@SendMirrorMessages", SqlDbType.Bit) { Value = r.SendMirrorMessages },
                new SqlParameter("@IsActive", SqlDbType.Bit) { Value = r.IsActive },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = r.CompanyID },
                new SqlParameter("@UserID", SqlDbType.Int) { Value = r.UserID },
                new SqlParameter("@RowVersion", SqlDbType.Binary, 8) { Value = (object)rowVersion ?? DBNull.Value },
            };
        }

        public Guid InsertPaymentTerminal(PaymentTerminalSaveRequest r, string encryptedKey)
        {
            Guid guid = System.Guid.NewGuid();
            clsSQL clsSQL = new clsSQL();
            clsSQL.ExecuteNonQueryStatement(@"
INSERT INTO tbl_PaymentTerminal
    (Guid, Code, AName, EName, Provider, ConnectionMode, BranchID, BankID, Tid, Mid, MerchantSecureKeyEncrypted,
     CurrencyNumericCode, CurrencyDecimals, SoapEndpointUrl, PosAgentGuid, ComPortName, BaudRate, DataBits, Parity, StopBits,
     AckTimeoutSec, ResponseTimeoutSec, RetryCount, PrintPosReceipt, ReceiptNoteMode, PrinterWidth, SendMirrorMessages,
     IsActive, CompanyID, CreationUserID, CreationDate)
VALUES
    (@Guid, @Code, @AName, @EName, @Provider, @ConnectionMode, @BranchID, @BankID, @Tid, @Mid, @MerchantSecureKeyEncrypted,
     @CurrencyNumericCode, @CurrencyDecimals, @SoapEndpointUrl, @PosAgentGuid, @ComPortName, @BaudRate, @DataBits, @Parity, @StopBits,
     @AckTimeoutSec, @ResponseTimeoutSec, @RetryCount, @PrintPosReceipt, @ReceiptNoteMode, @PrinterWidth, @SendMirrorMessages,
     @IsActive, @CompanyID, @UserID, SYSUTCDATETIME())",
                clsSQL.CreateDataBaseConnectionString(r.CompanyID),
                BuildSaveParameters(r, guid, encryptedKey, true, null));
            return guid;
        }

        /// <summary>Returns rows affected; 0 means the row was changed by someone else (RowVersion mismatch) or no longer exists.</summary>
        public int UpdatePaymentTerminal(PaymentTerminalSaveRequest r, Guid guid, string encryptedKey, bool updateKey, byte[] rowVersion)
        {
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteNonQueryStatement(@"
UPDATE tbl_PaymentTerminal SET
    Code = @Code,
    AName = @AName,
    EName = @EName,
    Provider = @Provider,
    ConnectionMode = @ConnectionMode,
    BranchID = @BranchID,
    BankID = @BankID,
    Tid = @Tid,
    Mid = @Mid,
    MerchantSecureKeyEncrypted = CASE WHEN @UpdateKey = 1 THEN @MerchantSecureKeyEncrypted ELSE MerchantSecureKeyEncrypted END,
    CurrencyNumericCode = @CurrencyNumericCode,
    CurrencyDecimals = @CurrencyDecimals,
    SoapEndpointUrl = @SoapEndpointUrl,
    PosAgentGuid = @PosAgentGuid,
    ComPortName = @ComPortName,
    BaudRate = @BaudRate,
    DataBits = @DataBits,
    Parity = @Parity,
    StopBits = @StopBits,
    AckTimeoutSec = @AckTimeoutSec,
    ResponseTimeoutSec = @ResponseTimeoutSec,
    RetryCount = @RetryCount,
    PrintPosReceipt = @PrintPosReceipt,
    ReceiptNoteMode = @ReceiptNoteMode,
    PrinterWidth = @PrinterWidth,
    SendMirrorMessages = @SendMirrorMessages,
    IsActive = @IsActive,
    ModificationUserID = @UserID,
    ModificationDate = SYSUTCDATETIME()
WHERE Guid = @Guid
  AND CompanyID = @CompanyID
  AND (@RowVersion IS NULL OR RowVersion = @RowVersion)",
                clsSQL.CreateDataBaseConnectionString(r.CompanyID),
                BuildSaveParameters(r, guid, encryptedKey, updateKey, rowVersion));
        }

        /// <summary>Returns an empty string when the terminal can be deactivated, otherwise the reason.</summary>
        public string CanDeactivate(Guid guid, int CompanyID)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@Guid", SqlDbType.UniqueIdentifier) { Value = guid },
                new SqlParameter("@Created", SqlDbType.Int) { Value = (int)CardTxnStatus.Created },
                new SqlParameter("@Sent", SqlDbType.Int) { Value = (int)CardTxnStatus.Sent },
                new SqlParameter("@AwaitingCard", SqlDbType.Int) { Value = (int)CardTxnStatus.AwaitingCard },
                new SqlParameter("@Unknown", SqlDbType.Int) { Value = (int)CardTxnStatus.Unknown },
                new SqlParameter("@Approved", SqlDbType.Int) { Value = (int)CardTxnStatus.Approved },
            };

            clsSQL clsSQL = new clsSQL();
            DataTable dt = clsSQL.ExecuteQueryStatement(@"
SELECT
    (SELECT COUNT(*) FROM tbl_CardPaymentTransaction
     WHERE PaymentTerminalGuid = @Guid
       AND (Status IN (@Created, @Sent, @AwaitingCard, @Unknown)
            OR (Status = @Approved AND InvoiceGuid IS NULL))) AS OpenTransactions,
    (SELECT COUNT(*) FROM tbl_CashDrawerPaymentTerminal
     WHERE PaymentTerminalGuid = @Guid AND IsActive = 1) AS ActiveLinks",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);

            if (dt == null || dt.Rows.Count == 0) return "";
            if (Simulate.Integer32(dt.Rows[0]["OpenTransactions"]) > 0)
                return "This terminal has card payments in progress or not yet linked to an invoice. Resolve them first.";
            if (Simulate.Integer32(dt.Rows[0]["ActiveLinks"]) > 0)
                return "This terminal is linked to cash drawers. Unlink it first.";
            return "";
        }

        public int DeactivatePaymentTerminal(Guid guid, int UserID, int CompanyID)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@Guid", SqlDbType.UniqueIdentifier) { Value = guid },
                new SqlParameter("@UserID", SqlDbType.Int) { Value = UserID },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteNonQueryStatement(@"
UPDATE tbl_PaymentTerminal
SET IsActive = 0, ModificationUserID = @UserID, ModificationDate = SYSUTCDATETIME()
WHERE Guid = @Guid AND CompanyID = @CompanyID",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        /// <summary>Full row including the encrypted key — for gateways only, never serialize to a client.</summary>
        public TblPaymentTerminal LoadPaymentTerminal(Guid guid, int CompanyID)
        {
            clsSQL clsSQL = new clsSQL();
            DataTable dt = clsSQL.ExecuteQueryStatement(@"
SELECT Guid, Code, AName, EName, Provider, ConnectionMode, BranchID, BankID, Tid, Mid, MerchantSecureKeyEncrypted,
       CurrencyNumericCode, CurrencyDecimals, SoapEndpointUrl, PosAgentGuid, ComPortName, BaudRate, DataBits, Parity, StopBits,
       AckTimeoutSec, ResponseTimeoutSec, RetryCount, PrintPosReceipt, ReceiptNoteMode, PrinterWidth, SendMirrorMessages,
       IsActive, LastHealthStatus, LastHealthCheckAt, CompanyID
FROM tbl_PaymentTerminal WHERE Guid = @Guid",
                clsSQL.CreateDataBaseConnectionString(CompanyID),
                new[] { new SqlParameter("@Guid", SqlDbType.UniqueIdentifier) { Value = guid } });
            if (dt == null || dt.Rows.Count == 0) return null;

            DataRow r = dt.Rows[0];
            return new TblPaymentTerminal
            {
                Guid = (Guid)r["Guid"],
                Code = Simulate.String(r["Code"]),
                AName = Simulate.String(r["AName"]),
                EName = Simulate.String(r["EName"]),
                Provider = (TerminalProvider)Simulate.Integer32(r["Provider"]),
                ConnectionMode = (TerminalConnectionMode)Simulate.Integer32(r["ConnectionMode"]),
                BranchID = Simulate.Integer32(r["BranchID"]),
                BankID = r["BankID"] == DBNull.Value ? (int?)null : Simulate.Integer32(r["BankID"]),
                Tid = Simulate.String(r["Tid"]),
                Mid = Simulate.String(r["Mid"]),
                MerchantSecureKeyEncrypted = r["MerchantSecureKeyEncrypted"] == DBNull.Value ? null : Simulate.String(r["MerchantSecureKeyEncrypted"]),
                CurrencyNumericCode = Simulate.String(r["CurrencyNumericCode"]),
                CurrencyDecimals = (byte)Simulate.Integer32(r["CurrencyDecimals"]),
                SoapEndpointUrl = Simulate.String(r["SoapEndpointUrl"]),
                PosAgentGuid = r["PosAgentGuid"] == DBNull.Value ? (Guid?)null : (Guid)r["PosAgentGuid"],
                ComPortName = Simulate.String(r["ComPortName"]),
                BaudRate = Simulate.Integer32(r["BaudRate"]),
                DataBits = Simulate.Integer32(r["DataBits"]),
                Parity = Simulate.Integer32(r["Parity"]),
                StopBits = Simulate.Integer32(r["StopBits"]),
                AckTimeoutSec = Simulate.Integer32(r["AckTimeoutSec"]),
                ResponseTimeoutSec = Simulate.Integer32(r["ResponseTimeoutSec"]),
                RetryCount = Simulate.Integer32(r["RetryCount"]),
                PrintPosReceipt = (byte)Simulate.Integer32(r["PrintPosReceipt"]),
                ReceiptNoteMode = (byte)Simulate.Integer32(r["ReceiptNoteMode"]),
                PrinterWidth = Simulate.Integer32(r["PrinterWidth"]),
                SendMirrorMessages = Simulate.Bool(r["SendMirrorMessages"]),
                IsActive = Simulate.Bool(r["IsActive"]),
                LastHealthStatus = Simulate.String(r["LastHealthStatus"]),
                CompanyID = Simulate.Integer32(r["CompanyID"]),
            };
        }

        /// <summary>
        /// Payment method integration type and the active terminals linked to drawer + method, ordered by code (empty when none).
        /// </summary>
        public (int IntegrationType, List<Guid> TerminalGuids) ResolvePaymentTerminals(int CashDrawerID, int PaymentMethodID, int CompanyID)
        {
            clsSQL clsSQL = new clsSQL();
            DataTable dt = clsSQL.ExecuteQueryStatement(@"
SELECT pm.IntegrationType, t.Guid AS PaymentTerminalGuid
FROM tbl_PaymentMethod pm
LEFT JOIN tbl_CashDrawerPaymentTerminal l
       ON l.PaymentMethodID = pm.ID AND l.CashDrawerID = @CashDrawerID AND l.IsActive = 1
LEFT JOIN tbl_PaymentTerminal t
       ON t.Guid = l.PaymentTerminalGuid AND t.IsActive = 1
WHERE pm.ID = @PaymentMethodID
ORDER BY t.Code",
                clsSQL.CreateDataBaseConnectionString(CompanyID),
                new[]
                {
                    new SqlParameter("@CashDrawerID", SqlDbType.Int) { Value = CashDrawerID },
                    new SqlParameter("@PaymentMethodID", SqlDbType.Int) { Value = PaymentMethodID },
                });
            var terminals = new List<Guid>();
            if (dt == null || dt.Rows.Count == 0) return (0, terminals);
            foreach (DataRow r in dt.Rows)
            {
                if (r["PaymentTerminalGuid"] != DBNull.Value && !terminals.Contains((Guid)r["PaymentTerminalGuid"]))
                    terminals.Add((Guid)r["PaymentTerminalGuid"]);
            }
            return (Simulate.Integer32(dt.Rows[0]["IntegrationType"]), terminals);
        }

        public void UpdatePaymentTerminalHealth(Guid guid, string status, int CompanyID)
        {
            clsSQL clsSQL = new clsSQL();
            clsSQL.ExecuteNonQueryStatement(@"
UPDATE tbl_PaymentTerminal SET LastHealthStatus = @Status, LastHealthCheckAt = SYSUTCDATETIME() WHERE Guid = @Guid",
                clsSQL.CreateDataBaseConnectionString(CompanyID),
                new[]
                {
                    new SqlParameter("@Guid", SqlDbType.UniqueIdentifier) { Value = guid },
                    new SqlParameter("@Status", SqlDbType.NVarChar, 200) { Value = (status ?? "").Length > 200 ? status.Substring(0, 200) : (status ?? "") },
                });
        }

        static string NullIfBlank(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
    }
}
