using System;
using static WebApplication2.MainClasses.clsEnum;

namespace WebApplication2.DataBaseTable
{
    /// <summary>tbl_PaymentTerminal. All DateTime values are UTC.</summary>
    public class TblPaymentTerminal
    {
        public Guid Guid { get; set; }
        public string Code { get; set; }
        public string AName { get; set; }
        public string EName { get; set; }
        public TerminalProvider Provider { get; set; }
        public TerminalConnectionMode ConnectionMode { get; set; }
        public int BranchID { get; set; }
        public int? BankID { get; set; }

        public string Tid { get; set; }
        public string Mid { get; set; }
        // Never return to clients; expose HasSecureKey instead.
        public string MerchantSecureKeyEncrypted { get; set; }
        public bool HasSecureKey => !string.IsNullOrEmpty(MerchantSecureKeyEncrypted);
        public string CurrencyNumericCode { get; set; }
        public byte CurrencyDecimals { get; set; }

        public string SoapEndpointUrl { get; set; }

        public Guid? PosAgentGuid { get; set; }
        public string ComPortName { get; set; }
        public int BaudRate { get; set; } = 115200;
        public int DataBits { get; set; } = 8;
        public int Parity { get; set; }        // System.IO.Ports.Parity: 0 None
        public int StopBits { get; set; } = 1; // System.IO.Ports.StopBits: 1 One

        public int AckTimeoutSec { get; set; } = 5;
        public int ResponseTimeoutSec { get; set; } = 60; // max 120
        public int RetryCount { get; set; } = 3;

        public byte PrintPosReceipt { get; set; }  // 0 none, 1 merchant, 2 customer, 3 both
        public byte ReceiptNoteMode { get; set; }  // 0-4 (web)
        public int PrinterWidth { get; set; } = 40;
        public bool SendMirrorMessages { get; set; } = true;

        public bool IsActive { get; set; } = true;
        public string LastHealthStatus { get; set; }
        public DateTime? LastHealthCheckAt { get; set; }

        public int CompanyID { get; set; }
        public int CreationUserID { get; set; }
        public DateTime CreationDate { get; set; }
        public int? ModificationUserID { get; set; }
        public DateTime? ModificationDate { get; set; }
        public byte[] RowVersion { get; set; }
    }

    /// <summary>tbl_PosAgent — desktop POS device that bridges a USB/serial terminal.</summary>
    public class TblPosAgent
    {
        public Guid Guid { get; set; }
        public string Name { get; set; }
        public string MachineName { get; set; }
        // Main DB tbl_DesktopDevice.DeviceGuid (cross-database, no FK).
        public Guid? DeviceGuid { get; set; }
        public string ApiKeyHash { get; set; }
        public DateTime? LastSeenAt { get; set; }
        public string AgentVersion { get; set; }
        // Computed column: LastSeenAt within the last 60 seconds. Read-only.
        public bool IsOnline { get; set; }
        public bool IsActive { get; set; } = true;

        public int CompanyID { get; set; }
        public int CreationUserID { get; set; }
        public DateTime CreationDate { get; set; }
        public int? ModificationUserID { get; set; }
        public DateTime? ModificationDate { get; set; }
    }

    /// <summary>tbl_CashDrawerPaymentTerminal — one or more active terminals per cash drawer + payment method.</summary>
    public class TblCashDrawerPaymentTerminal
    {
        public Guid Guid { get; set; }
        public int CashDrawerID { get; set; }
        public int PaymentMethodID { get; set; }
        public Guid PaymentTerminalGuid { get; set; }
        public bool IsActive { get; set; } = true;

        public int CompanyID { get; set; }
        public int CreationUserID { get; set; }
        public DateTime CreationDate { get; set; }
        public int? ModificationUserID { get; set; }
        public DateTime? ModificationDate { get; set; }
    }

    /// <summary>tbl_CardPaymentTransaction — audit + state. Never store full PAN, encrypted card blobs, or the secure key.</summary>
    public class TblCardPaymentTransaction
    {
        public Guid Guid { get; set; }
        public string IdempotencyKey { get; set; }
        public string EcrReference { get; set; }
        public CardTxnType TxnType { get; set; }
        public CardTxnStatus Status { get; set; }

        public Guid PaymentTerminalGuid { get; set; }
        public int? CashDrawerID { get; set; }
        public Guid? POSSessionGuid { get; set; }
        public int UserID { get; set; }
        public int BranchID { get; set; }
        public int? PaymentMethodID { get; set; }

        public Guid? InvoiceGuid { get; set; }
        public string DraftReference { get; set; }
        public Guid? OriginalTransactionGuid { get; set; }

        public decimal RequestedAmount { get; set; }
        public decimal? ApprovedAmount { get; set; }
        public string CurrencyCode { get; set; }

        public string ResponseCode { get; set; }
        public string ResponseText { get; set; }
        public string Rrn { get; set; }
        public string AuthCode { get; set; }
        public string PosInvoiceNumber { get; set; }
        public string BatchNumber { get; set; }
        public string Stan { get; set; }

        public string MaskedPan { get; set; }
        public string CardScheme { get; set; }
        public string IssuerName { get; set; }
        public string CardType { get; set; }
        public CardEntryMode? EntryMode { get; set; }
        public int? CvmMethod { get; set; } // 0 Unknown, 1 Signature, 2 Online PIN, 3 Offline PIN, 9 No CVM

        public bool IsDcc { get; set; }
        public string DccJson { get; set; }
        public string EmvAid { get; set; }
        public string EmvAppName { get; set; }
        public string EmvTvr { get; set; }

        public string ReceiptText { get; set; }
        public string RawRequestMasked { get; set; }
        public string RawResponseMasked { get; set; }
        public string ErrorMessage { get; set; }

        public bool AmountMismatch { get; set; }
        public int RecoveryAttempts { get; set; }
        public DateTime? LastRecoveryAt { get; set; }
        public string LastTerminalMessage { get; set; }
        // Approved but not linked to an invoice in time.
        public DateTime? OrphanFlaggedAt { get; set; }
        // Supervisor review clears Unknown / orphan / mismatch blocks on the drawer.
        public int? ReviewedByUserID { get; set; }
        public DateTime? ReviewedAt { get; set; }
        public string ReviewNote { get; set; }

        public int CompanyID { get; set; }
        public DateTime CreationDate { get; set; }
        public DateTime? SentAt { get; set; }
        public DateTime? CompletedAt { get; set; }
        public byte[] RowVersion { get; set; }
    }

    /// <summary>tbl_TerminalSettlement.</summary>
    public class TblTerminalSettlement
    {
        public Guid Guid { get; set; }
        public Guid PaymentTerminalGuid { get; set; }
        public Guid? POSSessionGuid { get; set; }
        public int UserID { get; set; }
        public string EcrReference { get; set; }
        public CardTxnStatus Status { get; set; }
        public string ResponseCode { get; set; }
        public string ResponseText { get; set; }
        public string BatchNumber { get; set; }
        public string RawResponseMasked { get; set; }

        public int CompanyID { get; set; }
        public DateTime CreationDate { get; set; }
    }
}
