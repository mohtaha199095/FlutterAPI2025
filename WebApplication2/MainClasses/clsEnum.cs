namespace WebApplication2.MainClasses
{
    public class clsEnum
    {

        public enum VoucherType : int
        {
            ManualJV = 1,
            PurchaseInvoice = 2,
            SalesInvoice = 3,
            SalesRefund = 4,
            SalesOffer = 5,
            PurchaseOffer = 6,
            PurchaseRefund = 7,
            GoodRecipt = 8,
            GoodIssue = 9, 
            POSSalesInvoice = 10, 
            POSSalesInvoicereturn = 11, 
            CashPayment = 12, 
            Cashrecivable = 13, 
            Finance=14, LoanScheduling = 15, RJBulkUpload = 16,
            POSCashPayment =17,
            POSCashRecipt= 18,
            pOSSalesTableOrder = 19,
            creditNote = 20,
            debitNote = 21,
            PurchaseInvoiceFromFinancing=22,
            Payroll=23,
            manufacturingOrder=24,
            manufacturingOrderInput=25,
            manufacturingOrderOutput=26,
            /// Note: 27-31 are reserved for HCM approval document types in tbl_JournalVoucherTypes.
            FixedAssetDepreciation = 32,
            FixedAssetDisposal = 33,
            /// Budget header approval document (not a GL JV type).
            Budget = 34,
            /// Capitalize purchase invoice line into fixed asset (Dr FA / Cr Inventory or Purchase).
            FixedAssetCapitalization = 35,

        }
        public enum AccountMainSetting : int
        {
            PurchaseAccount = 1,
            SalesAccount = 2,
            SalesReturnAccount = 3,
            PurchaseReturnAccount = 4,
            CashAccount = 5,
            VendorAccount = 6,
            CustomerAccount = 7,
            Inventory = 8,
            SalesTaxAccount = 9,
            SpecialSalesTaxAccount = 10,
            PurchaseTaxAccount = 11,
            SpecialPurchaseTaxAccount = 12,
            SalesDiscount = 13,
            PurchaseDiscount = 14,
            Banks = 15,
            IncomingCheuqesUPC = 16,
            OutgoingCheuqesUPC = 17,
            Employees = 18,
            COGS = 19,
            ManufacturingOrderInput = 20,
            ManufacturingOrderOutput = 21,
            ManufacturingOrderVariance = 22,
            FixedAssetCost = 23,
            AccumulatedDepreciation = 24,
            DepreciationExpense = 25,
            DisposalProceedsClearing = 26,
            GainLossOnDisposal = 27,

        }
        public enum PaymentMethod : int
        {
            Cash = 1,
            Debit = 2,
            Bank = 3,
        }
        public enum BusinessPartner : int
        {
            Customer = 1,
            Vendor = 2,
        }
        public enum SQLColumnDataType
        {
            Integer,
            Decimal,
            VarChar,
            DateTime,
            Bit,
            Binary,
            varbinarymax, guid,Time
        }
        public enum InvoiceTaxSubmitTypes : int
        {
            NoSubmit = 1,
            ManualSubmit = 2,
            AutomaticSubmit = 3,
            SubmitOnlyOnPrint = 4,
        }

        /// <summary>Document lifecycle for vouchers subject to approval workflow.</summary>
        public enum DocumentStatus : int
        {
            Draft = 0,
            PendingApproval = 1,
            Posted = 2,
            Rejected = 3,
            Cancelled = 4,
        }

        public enum ApprovalRequestStatus : int
        {
            Pending = 0,
            Approved = 1,
            Rejected = 2,
            Cancelled = 3,
        }

        public enum ApprovalActionType : int
        {
            Submit = 0,
            Approve = 1,
            Reject = 2,
            Cancel = 3,
            Escalate = 4,
        }

        public enum TerminalProvider : int
        {
            ApexNetwork = 1,
        }

        public enum TerminalConnectionMode : int
        {
            Web = 1,
            Serial = 2,
            Simulator = 99,
        }

        public enum CardTxnType : int
        {
            Sale = 1,
            Refund = 2,
            Void = 3,
            Settlement = 4,
            StatusQuery = 5,
        }

        public enum CardTxnStatus : int
        {
            Created = 1,
            Sent = 2,
            AwaitingCard = 3,
            Approved = 4,
            Declined = 5,
            Failed = 6,
            Unknown = 7,
            Cancelled = 8,
            LinkedToInvoice = 9,
            Voided = 10,
            Refunded = 11,
        }

        public enum PaymentIntegrationType : int
        {
            None = 0,
            CardTerminal = 1,
        }

        /// <summary>Normalized card entry mode. Web and serial vendor codes differ and must be mapped per provider.</summary>
        public enum CardEntryMode : int
        {
            Unknown = 0,
            Manual = 1,
            Swipe = 2,
            Chip = 3,
            Fallback = 4,
            Contactless = 5,
            Mobile = 6,
            QR = 7,
        }
    }
}
