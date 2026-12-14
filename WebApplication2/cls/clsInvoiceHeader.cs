
using ClosedXML.Excel;
using System;
using System.Collections.Generic;
using System.Data;
using Microsoft.Data.SqlClient;
using System.Diagnostics;
using System.Net.NetworkInformation;
using WebApplication2.MainClasses;
using static WebApplication2.MainClasses.clsEnum;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using DocumentFormat.OpenXml.Presentation;
using System.Threading.Tasks;

namespace WebApplication2.cls
{
    public class clsInvoiceHeader
    {
        [HttpGet]
        [Route("DeleteInvoiceDetailsByHeaderGuid")]
        public bool DeleteInvoiceDetailsByHeaderGuid(string Guid, int CompanyID, SqlTransaction trn1 = null)
        {
            SqlConnection con = null;
            SqlTransaction trn = trn1;
            bool isOwnTransaction = trn1 == null;
            bool IsSaved = true;

            try
            {
                clsInvoiceDetails clsInvoiceDetails = new clsInvoiceDetails();
                clsInvoiceHeader clsInvoiceHeader = new clsInvoiceHeader();
                clsJournalVoucherHeader clsJournalVoucherHeader = new clsJournalVoucherHeader();
                clsJournalVoucherDetails clsJournalVoucherDetails = new clsJournalVoucherDetails();
                clsInvoiceDetailsLotsTracking clsInvoiceDetailsLotsTracking = new clsInvoiceDetailsLotsTracking();
                clsInvoiceDetailsLotsSerialNumber clsInvoiceDetailsLotsSerialNumber = new clsInvoiceDetailsLotsSerialNumber();

                if (isOwnTransaction)
                {
                    clsSQL clsSQL = new clsSQL();
                    con = new SqlConnection(clsSQL.CreateDataBaseConnectionString(CompanyID));
                    con.Open();
                    trn = con.BeginTransaction();
                }

                DataTable dt = clsInvoiceHeader.SelectInvoiceHeaderByGuid(
                    Guid,
                    Simulate.StringToDate("1900-01-01"),
                    Simulate.StringToDate("2300-01-01"),
                    0, 0, 0, 0,
                    trn
                );

                DataTable dtDetails = clsInvoiceDetails.SelectInvoiceDetailsByHeaderGuid(
                    Guid,
                    "00000000-0000-0000-0000-000000000000",
                    CompanyID,
                    trn);
                var purchaseItemGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (dtDetails != null)
                {
                    foreach (DataRow row in dtDetails.Rows)
                    {
                        int lineType = Simulate.Integer32(row["InvoiceTypeID"]);
                        if (lineType == (int)VoucherType.PurchaseInvoice ||
                            lineType == (int)VoucherType.GoodRecipt ||
                            lineType == (int)VoucherType.PurchaseInvoiceFromFinancing ||
                            lineType == (int)VoucherType.manufacturingOrderOutput)
                        {
                            purchaseItemGuids.Add(Simulate.String(row["ItemGuid"]));
                        }
                    }
                }

                clsInvoiceDetailsLotsTracking.DeleteInvoiceDetailsLotsTrackingByGuid(Simulate.Guid(Guid), CompanyID, trn);
                clsInvoiceDetailsLotsSerialNumber.DeleteInvoiceDetailsLotSerialNumberByGuid(Simulate.Guid(Guid), CompanyID, trn);

                bool detailsDeleted = clsInvoiceDetails.DeleteInvoiceDetailsByHeaderGuid(Guid, CompanyID, trn);

                if (!detailsDeleted)
                    IsSaved = false;

                IsSaved = clsInvoiceHeader.DeleteInvoiceHeaderByGuid(Guid, CompanyID, trn) && IsSaved;

                if (purchaseItemGuids.Count > 0)
                {
                    clsItems clsitems = new clsItems();
                    foreach (var itemGuid in purchaseItemGuids)
                    {
                        if (!string.IsNullOrWhiteSpace(itemGuid))
                            clsitems.RecalculateItemAverageCost(itemGuid, CompanyID, trn);
                    }
                }

                if (dt != null && dt.Rows.Count > 0)
                {
                    string JVGuid = Simulate.String(dt.Rows[0]["JVGuid"]);

                    if (!string.IsNullOrWhiteSpace(JVGuid))
                    {
                        bool jvHeaderDeleted = clsJournalVoucherHeader.DeleteJournalVoucherHeaderByID(JVGuid, CompanyID, trn);
                        bool jvDetailsDeleted = clsJournalVoucherDetails.DeleteJournalVoucherDetailsByParentId(JVGuid, CompanyID, trn);

                        if (!jvHeaderDeleted || !jvDetailsDeleted)
                            IsSaved = false;
                    }
                }

                if (isOwnTransaction)
                {
                    if (IsSaved)
                        trn.Commit();
                    else
                        trn.Rollback();
                }

                return IsSaved;
            }
            catch
            {
                if (isOwnTransaction && trn != null)
                    trn.Rollback();

                throw;
            }
            finally
            {
                if (isOwnTransaction && con != null)
                    con.Close();
            }
        }

        private static DateTime ResolveLotExpiryDate(bool trackExpiryDate, string expiryDate)
        {
            if (!trackExpiryDate || string.IsNullOrWhiteSpace(expiryDate))
                return Simulate.StringToDate("1900-01-01");

            return Simulate.StringToDate(expiryDate);
        }

        public ApiResponse<string> SaveInvoiceLineLotSerialDetails(
            DBInvoiceDetails detail,
            string detailGuid,
            string invoiceGuid,
            int companyId,
            int userId,
            SqlTransaction trn)
        {
            if (!(detail.TrackLot || detail.TrackSerial || detail.TrackExpiryDate))
                return ApiResponse<string>.Ok("", "");

            if (string.IsNullOrWhiteSpace(detail.LotDetails) || detail.LotDetails == "[]")
                return ApiResponse<string>.Fail("Lot/serial/expiry details are required.");

            List<LotDetails>? savedItems;
            try
            {
                savedItems = System.Text.Json.JsonSerializer.Deserialize<List<LotDetails>>(detail.LotDetails);
            }
            catch (Exception ex)
            {
                return ApiResponse<string>.Fail("Invalid LotDetails JSON: " + ex.Message);
            }

            if (savedItems == null || savedItems.Count == 0)
                return ApiResponse<string>.Fail("LotDetails is empty.");

            clsInvoiceDetailsLotsSerialNumber clsInvoiceDetailsLotsSerialNumber = new clsInvoiceDetailsLotsSerialNumber();
            clsInvoiceDetailsLotsTracking clsInvoiceDetailsLotsTracking = new clsInvoiceDetailsLotsTracking();
            var serialNumbersInInvoice = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int tt = 0; tt < savedItems.Count; tt++)
            {
                if (detail.TrackLot && string.IsNullOrWhiteSpace(savedItems[tt].lotNumber))
                    return ApiResponse<string>.Fail("Lot number is required.");

                if (detail.TrackExpiryDate && string.IsNullOrWhiteSpace(savedItems[tt].expiryDate))
                    return ApiResponse<string>.Fail("Expiry date is required.");

                string lotNumber = detail.TrackLot
                    ? Simulate.String(savedItems[tt].lotNumber).Trim()
                    : string.Empty;
                DateTime expiryDate = ResolveLotExpiryDate(detail.TrackExpiryDate, savedItems[tt].expiryDate);

                var lotGuid = clsInvoiceDetailsLotsTracking.InsertInvoiceDetailsLotsTracking(
                    Simulate.Guid(detailGuid),
                    detail.ItemGuid,
                    detail.InvoiceTypeID,
                    Simulate.Guid(invoiceGuid),
                    lotNumber,
                    expiryDate,
                    Simulate.decimal_(savedItems[tt].quantity),
                    companyId,
                    userId,
                    trn);

                if (string.IsNullOrWhiteSpace(lotGuid))
                    return ApiResponse<string>.Fail("Failed to save lot tracking.");

                var serialNumbers = savedItems[tt].serialNumbers ?? new List<string>();
                for (int j = 0; j < serialNumbers.Count; j++)
                {
                    string serialNumber = Simulate.String(serialNumbers[j]).Trim();
                    if (string.IsNullOrWhiteSpace(serialNumber))
                        return ApiResponse<string>.Fail("Serial number cannot be empty.");

                    if (!serialNumbersInInvoice.Add(serialNumber))
                        return ApiResponse<string>.Fail($"Duplicate serial number in invoice: {serialNumber}");

                    if (clsInvoiceDetailsLotsSerialNumber.SerialNumberExists(
                            serialNumber, companyId, Simulate.Guid(invoiceGuid), trn))
                        return ApiResponse<string>.Fail($"Serial number already exists: {serialNumber}");

                    int inserted = clsInvoiceDetailsLotsSerialNumber.InsertInvoiceDetailsLotSerialNumber(
                        Simulate.Guid(detailGuid),
                        detail.ItemGuid,
                        detail.InvoiceTypeID,
                        Simulate.Guid(invoiceGuid),
                        Simulate.Guid(lotGuid),
                        serialNumber,
                        true,
                        companyId,
                        userId,
                        trn);

                    if (inserted == 0)
                        return ApiResponse<string>.Fail("Failed to save serial number.");
                }
            }

            return ApiResponse<string>.Ok("", "");
        }

        /// <summary>
        /// Validates an optional card terminal payment for a POS sale (inside the save transaction) and switches the
        /// bank sub-account to the terminal's bank. Returns an error message, or null.
        /// </summary>
        public string CheckCardPayment(string cardPaymentTransactionGuid, int invoiceTypeID, int cashID, int paymentMethodID,
            decimal totalInvoice, int companyID, SqlTransaction trn, ref int bankid, out Guid cardPaymentGuid,
            Guid existingInvoiceGuid = default)
        {
            cardPaymentGuid = Guid.Empty;
            if (existingInvoiceGuid != Guid.Empty)
            {
                DataRow linked = new clsCardPaymentTransaction().SelectCardPaymentLinkedToInvoice(existingInvoiceGuid, companyID, trn);
                if (linked != null)
                {
                    // Already paid on the card terminal: an update (or a retried save) must keep the same payment.
                    Guid linkedGuid = (Guid)linked["Guid"];
                    if (!string.IsNullOrWhiteSpace(cardPaymentTransactionGuid) &&
                        !(Guid.TryParse(cardPaymentTransactionGuid, out Guid requested) && requested == linkedGuid))
                        return "This invoice is already paid by another card payment.";
                    if (Simulate.Integer32(linked["PaymentMethodID"]) != paymentMethodID)
                        return "This invoice was paid on the card terminal. Its payment method cannot be changed.";
                    decimal approved = Convert.ToDecimal(linked["ApprovedAmount"], System.Globalization.CultureInfo.InvariantCulture);
                    if (TerminalAmount.Round(totalInvoice, Simulate.Integer32(linked["CurrencyDecimals"])) != approved)
                        return "This invoice was paid on the card terminal. Its total cannot be changed.";
                    int linkedBank = linked["BankID"] == DBNull.Value ? 0 : Simulate.Integer32(linked["BankID"]);
                    if (linkedBank > 0) bankid = linkedBank;
                    return null;
                }
            }
            if (string.IsNullOrWhiteSpace(cardPaymentTransactionGuid))
            {
                if (invoiceTypeID != (int)clsEnum.VoucherType.POSSalesInvoice) return null;
                object integrationType = new clsSQL().ExecuteScalar(
                    "SELECT IntegrationType FROM tbl_PaymentMethod WHERE ID = @ID",
                    new[] { new SqlParameter("@ID", SqlDbType.Int) { Value = paymentMethodID } },
                    new clsSQL().CreateDataBaseConnectionString(companyID), trn);
                return Simulate.Integer32(integrationType) == (int)clsEnum.PaymentIntegrationType.CardTerminal
                    ? "This payment method must be paid on the card terminal. Update the POS app and try again."
                    : null;
            }
            if (!Guid.TryParse(cardPaymentTransactionGuid, out cardPaymentGuid) || cardPaymentGuid == Guid.Empty)
                return "Invalid card payment reference.";
            if (invoiceTypeID != (int)clsEnum.VoucherType.POSSalesInvoice)
                return "Card terminal payments can only be used on POS sales invoices.";

            string error = new clsCardPaymentTransaction().CheckCardPaymentForInvoice(
                cardPaymentGuid, cashID, paymentMethodID, totalInvoice, companyID, trn, out int terminalBankId);
            if (error != null) return error;
            if (terminalBankId > 0) bankid = terminalBankId;
            return null;
        }

        public ApiResponse<string> InsertInvoiceHeaderWithDetails(int branchID,int CostCenterID, int storeID, int businessPartnerID
           , int cashID, int bankid, string refNo, int invoiceNo, decimal headerDiscount
           , int invoiceTypeID, bool isCounted, string note, int companyID,
           decimal totalTax, string pOSDayGuid, string relatedInvoiceGuid,
           decimal totalDiscount, int paymentMethodID,
           string pOSSessionGuid, decimal totalInvoice,
           DateTime invoiceDate, int creationUserId, int accountID, int tableID, int status,
             int CurrencyID, decimal CurrencyBaseAmount, decimal CurrencyRate,
           [FromBody] string DetailsList, SqlTransaction trn, bool bypassApprovalCheck = false,
           string clientRequestId = null, string budgetOverrideReason = "",
           decimal packingAmount = 0, decimal roundingDiscount = 0, string cardPaymentTransactionGuid = null)

        {
            try
            {
                Guid? parsedClientRequestId = null;
                if (!string.IsNullOrWhiteSpace(clientRequestId))
                {
                    Guid tmp;
                    if (Guid.TryParse(clientRequestId, out tmp) && tmp != Guid.Empty)
                        parsedClientRequestId = tmp;
                }

                // Idempotent POS queue retry: same clientRequestId → same invoice.
                if (parsedClientRequestId.HasValue)
                {
                    string existingGuid = SelectInvoiceGuidByClientRequestId(
                        parsedClientRequestId.Value, companyID, trn);
                    if (!string.IsNullOrWhiteSpace(existingGuid))
                        return ApiResponse<string>.Ok(existingGuid, "Invoice already saved (idempotent).");
                }

                if (Guid.TryParse(cardPaymentTransactionGuid, out Guid retriedCardGuid) && retriedCardGuid != Guid.Empty)
                {
                    string linkedInvoiceGuid = new clsCardPaymentTransaction().SelectLinkedInvoiceGuid(retriedCardGuid, cashID, companyID, trn);
                    if (!string.IsNullOrEmpty(linkedInvoiceGuid))
                        return ApiResponse<string>.Ok(linkedInvoiceGuid, "Invoice already saved (idempotent).");
                }

                string cardError = CheckCardPayment(cardPaymentTransactionGuid, invoiceTypeID, cashID, paymentMethodID,
                    totalInvoice, companyID, trn, ref bankid, out Guid cardPaymentGuid);
                if (cardError != null)
                    return ApiResponse<string>.Fail(cardError);

                DBInvoiceHeader dbInvoiceHeader = new DBInvoiceHeader
                {
                    BranchID = Simulate.Integer32(branchID),
                    StoreID = Simulate.Integer32(storeID),
                    CompanyID = Simulate.Integer32(companyID),
                    CreationUserID = Simulate.Integer32(creationUserId),
                    InvoiceDate = Simulate.StringToDate(invoiceDate),
                    BusinessPartnerID = Simulate.Integer32(businessPartnerID),
                    CashID = Simulate.Integer32(cashID),
                    BankID = Simulate.Integer32(bankid),
                    status = Simulate.Integer32(status),
                    tableID = Simulate.Integer32(tableID),
                    CreationDate = DateTime.Now,
                    RefNo = Simulate.String(refNo),
                    HeaderDiscount = Simulate.decimal_(headerDiscount),
                    InvoiceNo = Simulate.Integer32(invoiceNo),
                    InvoiceTypeID = Simulate.Integer32(invoiceTypeID),
                    IsCounted = Simulate.Bool(isCounted),
                    Note = Simulate.String(note),
                    TotalTax = Simulate.decimal_(totalTax),
                    POSDayGuid = Simulate.Guid(pOSDayGuid),
                    RelatedInvoiceGuid = Simulate.Guid(relatedInvoiceGuid),
                    TotalDiscount = Simulate.decimal_(totalDiscount),
                    PaymentMethodID = Simulate.Integer32(paymentMethodID),
                    POSSessionGuid = Simulate.Guid(pOSSessionGuid),
                    TotalInvoice = Simulate.decimal_(totalInvoice),
                    PackingAmount = Simulate.decimal_(packingAmount),
                    RoundingDiscount = Simulate.decimal_(roundingDiscount),
                    AccountID = accountID,
                    Guid = Simulate.Guid(""),
                    CurrencyID = Simulate.Integer32(CurrencyID),
                    CurrencyBaseAmount = Simulate.decimal_(CurrencyBaseAmount),
                    CurrencyRate = Simulate.decimal_(CurrencyRate),
                    ClientRequestId = parsedClientRequestId,

                };

                List<DBInvoiceDetails> details;
                try
                {
                    details = JsonConvert.DeserializeObject<List<DBInvoiceDetails>>(DetailsList);
                }
                catch (Exception ex)
                {
                    return ApiResponse<string>.Fail("Invalid DetailsList JSON: " + ex.Message);
                }
                if (details.Count == 0)
                    return ApiResponse<string>.Fail("Invoice details are empty.");
                clsInvoiceHeader clsInvoiceHeader = new clsInvoiceHeader();
                clsInvoiceDetails clsInvoiceDetails = new clsInvoiceDetails();

                 
             

                 
                try
                {
                    // POS desktop clients may pre-assign InvoiceNo = CashDrawerID * 1_000_000 + seq
                    // so they can print before InsertInvoiceHeader returns. Honor that number when
                    // valid; otherwise keep global MAX+1 for all other documents.
                    int requestedInvoiceNo = Simulate.Integer32(invoiceNo);
                    bool isPosInvoiceType =
                        invoiceTypeID == (int)clsEnum.VoucherType.POSSalesInvoice
                        || invoiceTypeID == (int)clsEnum.VoucherType.POSSalesInvoicereturn;

                    if (isPosInvoiceType && requestedInvoiceNo > 0)
                    {
                        string numberError = ValidateAndAssignPosDrawerInvoiceNumber(
                            dbInvoiceHeader, requestedInvoiceNo, companyID, trn);
                        if (numberError != null)
                            return ApiResponse<string>.Fail(numberError);
                    }
                    else
                    {
                        dbInvoiceHeader.InvoiceNo = clsInvoiceHeader.SelectMaxInvoiceNumber(
                            Simulate.Integer32(invoiceTypeID),
                            Simulate.Integer32(branchID),
                            Simulate.Integer32(companyID),
                            trn);
                    }

                    bool forceBudgetApproval = false;
                    BudgetCheckResult budgetCheck = null;
                    if (!bypassApprovalCheck &&
                        (invoiceTypeID == (int)clsEnum.VoucherType.PurchaseInvoice ||
                         invoiceTypeID == (int)clsEnum.VoucherType.PurchaseInvoiceFromFinancing))
                    {
                        int purchaseAcc = 0;
                        try
                        {
                            DataTable dtAcc = new cls_AccountSetting().SelectAccountSetting(0, (int)clsEnum.AccountMainSetting.PurchaseAccount, companyID, trn);
                            if (dtAcc != null && dtAcc.Rows.Count > 0)
                                purchaseAcc = Simulate.Integer32(dtAcc.Rows[0]["AccountID"]);
                        }
                        catch { }
                        if (purchaseAcc <= 0) purchaseAcc = accountID;
                        var spend = new List<BudgetSpendLine>();
                        if (purchaseAcc > 0 && totalInvoice > 0)
                        {
                            spend.Add(new BudgetSpendLine
                            {
                                AccountID = purchaseAcc,
                                CostCenterID = CostCenterID,
                                BranchID = branchID,
                                Amount = totalInvoice,
                            });
                        }
                        string blocked = new clsBudgetControl().ApplyGate(
                            companyID, invoiceTypeID, invoiceDate, branchID, CostCenterID, spend,
                            budgetOverrideReason, out forceBudgetApproval, out budgetCheck);
                        if (blocked != null)
                            return ApiResponse<string>.Fail(blocked);
                    }

                    int documentStatus;
                    if (bypassApprovalCheck)
                        documentStatus = Simulate.Integer32(status);
                    else
                    {
                        clsApprovalEngine approvalEngine = new clsApprovalEngine();
                        documentStatus = approvalEngine.ResolveInitialDocumentStatus(
                            companyID, invoiceTypeID, branchID, totalInvoice);
                        if (forceBudgetApproval)
                            documentStatus = (int)clsEnum.DocumentStatus.Draft;
                    }

                  string  invoiceGuid = clsInvoiceHeader.InsertInvoiceHeader(dbInvoiceHeader, trn, documentStatus);
                    if (string.IsNullOrWhiteSpace(invoiceGuid))
                        return ApiResponse<string>.Fail("Failed to insert invoice header.");

                    if (cardPaymentGuid != Guid.Empty &&
                        !new clsCardPaymentTransaction().LinkCardPaymentToInvoice(cardPaymentGuid, Simulate.Guid(invoiceGuid), companyID, trn))
                        return ApiResponse<string>.Fail("Card payment could not be linked to the invoice. Please try again.");


                    




                        for (int i = 0; i < details.Count; i++)
                        {
                            string detailGuid = clsInvoiceDetails.InsertInvoiceDetails(details[i], invoiceGuid, trn);
                        if (string.IsNullOrWhiteSpace(detailGuid))
                            return ApiResponse<string>.Fail($"Failed to insert invoice line #{i + 1}.");
                        if (detailGuid.StartsWith("ERR:", StringComparison.Ordinal))
                            return ApiResponse<string>.Fail($"Failed to insert invoice line #{i + 1}: {detailGuid.Substring(4)}");

                        details[i].Guid = Simulate.Guid(detailGuid);

                            if (detailGuid != "" && (details[i].TrackLot || details[i].TrackSerial || details[i].TrackExpiryDate))
                            {
                            var lotSaveResult = clsInvoiceHeader.SaveInvoiceLineLotSerialDetails(
                                details[i], detailGuid, invoiceGuid, companyID, creationUserId, trn);
                            if (!lotSaveResult.Success)
                                return lotSaveResult;
                        }

                        }

                    if (documentStatus == (int)clsEnum.DocumentStatus.Posted)
                    {
                        string stockError = clsInvoiceHeader.ValidateStockAvailability(details, companyID, trn);
                        if (!string.IsNullOrEmpty(stockError))
                            return ApiResponse<string>.Fail(stockError);

                        try
                        {
                            new clsManufacturingOps().AssertMoReceiptAllowedIfLinked(
                                Simulate.String(relatedInvoiceGuid), invoiceTypeID, companyID, trn);
                        }
                        catch (Exception ex)
                        {
                            return ApiResponse<string>.Fail(ex.Message);
                        }

                        clsInvoiceHeader.ApplyManufacturingIssueAvgCosts(details, companyID, trn);
                        clsInvoiceHeader.ApplyPurchaseCostUpdates(details, companyID, trn);

                        var jvOk = clsInvoiceHeader.InsertInvoiceJournalVoucher(details, accountID, paymentMethodID, cashID, bankid, businessPartnerID, headerDiscount, Simulate.Integer32(branchID), Simulate.Integer32(CostCenterID), Simulate.String(note), Simulate.Integer32(companyID), Simulate.StringToDate(invoiceDate), creationUserId, invoiceTypeID, invoiceGuid, CurrencyID, CurrencyRate, trn);
                        if (!jvOk)
                            return ApiResponse<string>.Fail("Invoice saved, but failed to create Journal Voucher.");

                        clsInvoiceHeader.ApplyInvoiceTableStatusOnPost(
                            tableID, invoiceTypeID, companyID, trn);

                        clsInvoiceHeader.RefreshStockBalanceForDetails(details, companyID, trn);
                    }

                    if (forceBudgetApproval && !string.IsNullOrWhiteSpace(invoiceGuid))
                    {
                        new clsBudget().SetBudgetOverride("tbl_InvoiceHeader", invoiceGuid, companyID, true, budgetOverrideReason, trn);
                        // Submit after caller commits — mark flag now; submit in controller after commit
                    }

                    string okMsg = "Invoice saved successfully.";
                    if (forceBudgetApproval)
                    {
                        okMsg = "BUDGET_OVERRIDE_PENDING:" + invoiceGuid;
                        if (budgetCheck?.Breaches != null && budgetCheck.Breaches.Count > 0)
                            okMsg += "|" + Newtonsoft.Json.JsonConvert.SerializeObject(budgetCheck.Breaches);
                    }
                    return ApiResponse<string>.Ok(invoiceGuid, okMsg);
                }
                catch (Exception ex)
                {

                    return ApiResponse<string>.Fail("Unhandled error while saving invoice: " + ex.Message);

                }
            }
            catch (Exception ex)
            {
                return ApiResponse<string>.Fail("Unhandled error while saving invoice: " + ex.Message);

            }
        }









      

        public string SelectInvoiceGuidByClientRequestId(Guid clientRequestId, int companyId, SqlTransaction trn = null)
        {
            try
            {
                if (clientRequestId == Guid.Empty) return "";
                clsSQL clsSQL = new clsSQL();
                SqlParameter[] prm =
                {
                    new SqlParameter("@ClientRequestId", SqlDbType.UniqueIdentifier) { Value = clientRequestId },
                    new SqlParameter("@CompanyID", SqlDbType.Int) { Value = companyId },
                };
                object result = clsSQL.ExecuteScalar(
                    @"SELECT TOP 1 Guid FROM tbl_InvoiceHeader
                      WHERE ClientRequestId = @ClientRequestId
                        AND (CompanyID = @CompanyID OR @CompanyID = 0)",
                    prm,
                    clsSQL.CreateDataBaseConnectionString(companyId),
                    trn);
                return Simulate.String(result);
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// Band size for POS drawer-prefixed invoice numbers:
        /// InvoiceNo = CashDrawerID * BandSize + sequence (1..BandSize-1).
        /// </summary>
        public const int PosInvoiceNumberBandSize = 1000000;

        public static int BuildPosDrawerInvoiceNumber(int cashDrawerId, int sequence)
        {
            if (cashDrawerId <= 0) throw new ArgumentOutOfRangeException(nameof(cashDrawerId));
            if (cashDrawerId > 2147)
                throw new ArgumentOutOfRangeException(nameof(cashDrawerId),
                    "Cash drawer id is too large for prefixed invoice numbers.");
            if (sequence <= 0 || sequence >= PosInvoiceNumberBandSize)
                throw new ArgumentOutOfRangeException(nameof(sequence));
            return checked(cashDrawerId * PosInvoiceNumberBandSize + sequence);
        }

        public static int GetPosDrawerIdFromInvoiceNumber(int invoiceNo)
        {
            if (invoiceNo <= 0) return 0;
            return invoiceNo / PosInvoiceNumberBandSize;
        }

        public static int GetPosSequenceFromInvoiceNumber(int invoiceNo)
        {
            if (invoiceNo <= 0) return 0;
            return invoiceNo % PosInvoiceNumberBandSize;
        }

        public static string FormatPosInvoiceNumberDisplay(int invoiceNo)
        {
            int drawerId = GetPosDrawerIdFromInvoiceNumber(invoiceNo);
            int seq = GetPosSequenceFromInvoiceNumber(invoiceNo);
            if (drawerId <= 0 || seq <= 0) return Simulate.String(invoiceNo);
            return drawerId.ToString() + "-" + seq.ToString();
        }

        /// <summary>
        /// Validate client-supplied POS invoice number is in the cash drawer's band and unused.
        /// Assigns <see cref="DBInvoiceHeader.InvoiceNo"/> on success; returns error message on failure.
        /// </summary>
        public string ValidateAndAssignPosDrawerInvoiceNumber(
            DBInvoiceHeader header, int requestedInvoiceNo, int companyId, SqlTransaction trn)
        {
            if (header == null) return "Invalid invoice header.";
            int cashDrawerId = Simulate.Integer32(header.CashID);
            if (cashDrawerId <= 0)
                return "Cash drawer is required for POS invoice numbers.";
            if (requestedInvoiceNo <= 0)
                return "POS invoice number must be greater than zero.";

            int expectedPrefix = cashDrawerId;
            int actualPrefix = GetPosDrawerIdFromInvoiceNumber(requestedInvoiceNo);
            int sequence = GetPosSequenceFromInvoiceNumber(requestedInvoiceNo);
            if (actualPrefix != expectedPrefix || sequence <= 0)
            {
                return "Invoice number " + requestedInvoiceNo
                    + " is not in cash drawer " + cashDrawerId + " range.";
            }

            if (InvoiceNumberExists(
                    requestedInvoiceNo,
                    Simulate.Integer32(header.InvoiceTypeID),
                    Simulate.Integer32(header.BranchID),
                    companyId,
                    trn))
            {
                return "Invoice number " + requestedInvoiceNo + " already exists.";
            }

            header.InvoiceNo = requestedInvoiceNo;
            return null;
        }

        public bool InvoiceNumberExists(
            int invoiceNo, int invoiceTypeId, int branchId, int companyId, SqlTransaction trn = null)
        {
            try
            {
                clsSQL clsSQL = new clsSQL();
                SqlParameter[] prm =
                {
                    new SqlParameter("@InvoiceNo", SqlDbType.Int) { Value = invoiceNo },
                    new SqlParameter("@InvoiceTypeID", SqlDbType.Int) { Value = invoiceTypeId },
                    new SqlParameter("@BranchID", SqlDbType.Int) { Value = branchId },
                    new SqlParameter("@CompanyID", SqlDbType.Int) { Value = companyId },
                };
                object result = clsSQL.ExecuteScalar(
                    @"SELECT TOP 1 1 FROM tbl_InvoiceHeader WITH (UPDLOCK, HOLDLOCK)
                      WHERE InvoiceNo = @InvoiceNo
                        AND (CompanyID = @CompanyID OR @CompanyID = 0)
                        AND (BranchID = @BranchID OR @BranchID = 0)
                        AND (InvoiceTypeID = @InvoiceTypeID OR @InvoiceTypeID = 0)",
                    prm,
                    clsSQL.CreateDataBaseConnectionString(companyId),
                    trn);
                return result != null && result != DBNull.Value;
            }
            catch
            {
                return true; // fail closed — treat as exists so insert is rejected safely
            }
        }

        /// <summary>
        /// Highest InvoiceNo already used in the cash drawer band for this company/branch/type.
        /// Returns 0 when the band is empty (client should start at drawerId * BandSize + 1).
        /// </summary>
        public int SelectMaxInvoiceNumberInDrawerBand(
            int invoiceTypeId, int branchId, int companyId, int cashDrawerId, SqlTransaction trn = null)
        {
            if (cashDrawerId <= 0) return 0;
            int bandMin = cashDrawerId * PosInvoiceNumberBandSize;
            int bandMax = bandMin + PosInvoiceNumberBandSize - 1;
            try
            {
                clsSQL clsSQL = new clsSQL();
                SqlParameter[] prm =
                {
                    new SqlParameter("@InvoiceTypeID", SqlDbType.Int) { Value = invoiceTypeId },
                    new SqlParameter("@CompanyID", SqlDbType.Int) { Value = companyId },
                    new SqlParameter("@BranchID", SqlDbType.Int) { Value = branchId },
                    new SqlParameter("@BandMin", SqlDbType.Int) { Value = bandMin },
                    new SqlParameter("@BandMax", SqlDbType.Int) { Value = bandMax },
                };
                DataTable dt = clsSQL.ExecuteQueryStatement(
                    @"SELECT MAX(InvoiceNo) FROM tbl_InvoiceHeader WITH (UPDLOCK, HOLDLOCK)
                      WHERE (CompanyID = @CompanyID OR @CompanyID = 0)
                        AND (BranchID = @BranchID OR @BranchID = 0)
                        AND (InvoiceTypeID = @InvoiceTypeID OR @InvoiceTypeID = 0)
                        AND InvoiceNo >= @BandMin AND InvoiceNo <= @BandMax",
                    clsSQL.CreateDataBaseConnectionString(companyId),
                    prm,
                    trn);
                if (dt != null && dt.Rows.Count > 0)
                    return Simulate.Integer32(dt.Rows[0][0]);
                return 0;
            }
            catch
            {
                throw;
            }
        }

        public int SelectMaxInvoiceNumber( int InvoiceTypeID, int BranchID, int CompanyID, SqlTransaction trn = null)
        {
            try
            {
                clsSQL clsSQL = new clsSQL();

                SqlParameter[] prm =
                 {
                 
   new SqlParameter("@InvoiceTypeID", SqlDbType.Int) { Value = InvoiceTypeID },
        new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
          new SqlParameter("@BranchID", SqlDbType.Int) { Value = BranchID },
                };
                // UPDLOCK + HOLDLOCK take a serializable range lock over the matching
                // (company/branch/type) rows for the lifetime of the surrounding transaction.
                // This serializes concurrent number allocation so two simultaneous inserts can
                // no longer read the same MAX and produce duplicate invoice numbers.
                // NOTE: requires being called inside a transaction (trn), which the insert path does.
                DataTable dt = clsSQL.ExecuteQueryStatement(@"select max(InvoiceNo) from tbl_InvoiceHeader with (UPDLOCK, HOLDLOCK) where 
(CompanyID=@CompanyID or @CompanyID=0 )
and (BranchID=@BranchID or @BranchID=0 )
and (InvoiceTypeID=@InvoiceTypeID or @InvoiceTypeID=0 ) 
                     ", clsSQL.CreateDataBaseConnectionString(CompanyID), prm, trn);


                int maxNumber = 0;

                if (dt != null && dt.Rows.Count > 0) {

                    maxNumber = Simulate.Integer32(dt.Rows[0][0]);
                }
                maxNumber = maxNumber + 1;

                return maxNumber;
            }
            catch (Exception ex)
            {

                throw;
            }


        }

        public DataTable SelectInvoiceHeaderByGuid(string guid, DateTime date1, DateTime date2, int InvoiceTypeID, int BranchID,  int TableID, int CompanyID, SqlTransaction trn = null)
        {
            try
            {
                clsSQL clsSQL = new clsSQL();

                SqlParameter[] prm =
                 {
                    new SqlParameter("@Guid", SqlDbType.UniqueIdentifier) { Value = Simulate.Guid( guid) },
 new SqlParameter("@date1", SqlDbType.DateTime) { Value =Simulate.StringToDate(  date1 )},
  new SqlParameter("@date2", SqlDbType.DateTime) { Value = Simulate.StringToDate(  date2 )},
   new SqlParameter("@InvoiceTypeID", SqlDbType.Int) { Value = InvoiceTypeID },
        new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
          new SqlParameter("@BranchID", SqlDbType.Int) { Value = BranchID },
              new SqlParameter("@TableID", SqlDbType.Int) { Value = TableID },


          
                };
                DataTable dt = clsSQL.ExecuteQueryStatement(@"select tbl_InvoiceHeader.* 
, tbl_PaymentMethod.AName as PaymentMethodAName 
, tbl_BusinessPartner.AName as BusinessPartnerAName
, tbl_Branch.AName as BranchAName
, tbl_CashDrawer.AName as CashDrawerAName
, tbl_JournalVoucherTypes.AName as JournalVoucherTypesAName

from tbl_InvoiceHeader 
left join tbl_PaymentMethod on tbl_PaymentMethod.ID = tbl_InvoiceHeader.PaymentMethodID 
left join tbl_BusinessPartner on tbl_BusinessPartner.id = tbl_InvoiceHeader.BusinessPartnerID
left join tbl_Branch on tbl_Branch.id = tbl_InvoiceHeader.BranchID
left join tbl_CashDrawer on tbl_CashDrawer.ID = tbl_InvoiceHeader.CashID
left join  tbl_JournalVoucherTypes on tbl_JournalVoucherTypes.id =tbl_InvoiceHeader.InvoiceTypeID
 
where 
(tbl_InvoiceHeader.Guid=@Guid or @Guid='00000000-0000-0000-0000-000000000000' )  
and (tbl_InvoiceHeader.CompanyID=@CompanyID or @CompanyID=0 )
and (tbl_InvoiceHeader.BranchID=@BranchID or @BranchID=0 ) and (TableID=@TableID or @TableID=0 )
and (tbl_InvoiceHeader.InvoiceTypeID=@InvoiceTypeID or @InvoiceTypeID=0 )
and cast( tbl_InvoiceHeader.InvoiceDate as date) between  cast(@date1 as date) and  cast(@date2 as date) 
                     ", clsSQL.CreateDataBaseConnectionString(CompanyID), prm, trn);

                return dt;
            }
            catch (Exception ex)
            {

                throw;
            }


        }

        public bool DeleteInvoiceHeaderByGuid(string guid,int CompanyID, SqlTransaction trn)
        {
            try
            {
                clsSQL clsSQL = new clsSQL();

                SqlParameter[] prm =
                 { new SqlParameter("@guid", SqlDbType.UniqueIdentifier) { Value = Simulate.Guid( guid) },

                };
                int A = clsSQL.ExecuteNonQueryStatement(@"delete from tbl_InvoiceHeader where (guid=@guid  )", clsSQL.CreateDataBaseConnectionString(CompanyID), prm , trn);

                if (A > 0)
                    clsAuditService.LogDelete(0, CompanyID, "Invoice", "tbl_InvoiceHeader", 0, guid);

                return true;
            }
            catch (Exception ex)
            {

                return false;
            }


        }
        public string InsertInvoiceHeader(DBInvoiceHeader DbInvoiceHeader, SqlTransaction trn, int documentStatus = 2)
        {
            try
            {
                SqlParameter[] prm =
                   { new SqlParameter("@InvoiceNo", SqlDbType.Int) { Value = DbInvoiceHeader.InvoiceNo },
                    new SqlParameter("@InvoiceDate", SqlDbType.DateTime) { Value = DbInvoiceHeader.InvoiceDate },
                    new SqlParameter("@PaymentMethodID", SqlDbType.Int) { Value = DbInvoiceHeader.PaymentMethodID },
                    new SqlParameter("@BranchID", SqlDbType.Int) { Value = DbInvoiceHeader.BranchID },
                    new SqlParameter("@Note", SqlDbType.NVarChar,-1) { Value = DbInvoiceHeader.Note },
                    new SqlParameter("@BusinessPartnerID", SqlDbType.Int) { Value = DbInvoiceHeader.BusinessPartnerID },
                    new SqlParameter("@StoreID", SqlDbType.Int) { Value = DbInvoiceHeader.StoreID },
                    new SqlParameter("@InvoiceTypeID", SqlDbType.Int) { Value = DbInvoiceHeader.InvoiceTypeID },
                    new SqlParameter("@IsCounted", SqlDbType.Bit) { Value = DbInvoiceHeader.IsCounted },
                    new SqlParameter("@JVGuid", SqlDbType.UniqueIdentifier) { Value = DbInvoiceHeader.JVGuid },
                    new SqlParameter("@TotalTax", SqlDbType.Decimal) { Value = DbInvoiceHeader.TotalTax },
                    new SqlParameter("@HeaderDiscount", SqlDbType.Decimal) { Value = DbInvoiceHeader.HeaderDiscount },
                    new SqlParameter("@TotalDiscount", SqlDbType.Decimal) { Value = DbInvoiceHeader.TotalDiscount },
                    new SqlParameter("@TotalInvoice", SqlDbType.Decimal) { Value = DbInvoiceHeader.TotalInvoice },
                    new SqlParameter("@PackingAmount", SqlDbType.Decimal) { Value = DbInvoiceHeader.PackingAmount },
                    new SqlParameter("@RoundingDiscount", SqlDbType.Decimal) { Value = DbInvoiceHeader.RoundingDiscount },
                    new SqlParameter("@RefNo", SqlDbType.NVarChar,-1) { Value = DbInvoiceHeader.RefNo },
                    new SqlParameter("@RelatedInvoiceGuid", SqlDbType.UniqueIdentifier) { Value = DbInvoiceHeader.RelatedInvoiceGuid },
                    new SqlParameter("@CashID", SqlDbType.Int) { Value = DbInvoiceHeader.CashID },
                                  new SqlParameter("@BankID", SqlDbType.Int) { Value = DbInvoiceHeader.BankID },
                    new SqlParameter("@POSDayGuid", SqlDbType.UniqueIdentifier) { Value = DbInvoiceHeader.POSDayGuid },
                    new SqlParameter("@POSSessionGuid", SqlDbType.UniqueIdentifier  ) { Value = DbInvoiceHeader.POSSessionGuid },
                    new SqlParameter("@CompanyID", SqlDbType.Int) { Value = DbInvoiceHeader.CompanyID },
                      new SqlParameter("@AccountID", SqlDbType.Int) { Value = DbInvoiceHeader.AccountID },

                    new SqlParameter("@CreationUserId", SqlDbType.Int) { Value = DbInvoiceHeader.CreationUserID },
                    new SqlParameter("@CreationDate", SqlDbType.DateTime) { Value = DateTime.Now },
                        new SqlParameter("@status", SqlDbType.Int) { Value = DbInvoiceHeader.status },
                                new SqlParameter("@tableID", SqlDbType.Int) { Value = DbInvoiceHeader.tableID },
 new SqlParameter("@CurrencyID", SqlDbType.Int) { Value = DbInvoiceHeader.CurrencyID },
     new SqlParameter("@CurrencyRate", SqlDbType.Decimal) { Value = DbInvoiceHeader.CurrencyRate },
       new SqlParameter("@CurrencyBaseAmount", SqlDbType.Decimal) { Value = DbInvoiceHeader.CurrencyBaseAmount },
       new SqlParameter("@DocumentStatus", SqlDbType.Int) { Value = documentStatus },
       new SqlParameter("@ClientRequestId", SqlDbType.UniqueIdentifier) {
           Value = (object)DbInvoiceHeader.ClientRequestId ?? DBNull.Value
       },
            };

                string a = @"insert into tbl_invoiceHeader (InvoiceNo,InvoiceDate,PaymentMethodID,BranchID,Note,BusinessPartnerID,StoreID
,InvoiceTypeID,IsCounted,JVGuid,TotalTax,HeaderDiscount,TotalDiscount,TotalInvoice,PackingAmount,RoundingDiscount,RefNo,RelatedInvoiceGuid
,CashID,BankID,POSDayGuid,POSSessionGuid,AccountID,CompanyID,CreationUserID,CreationDate,tableID,
status,CurrencyID,CurrencyRate,CurrencyBaseAmount,DocumentStatus,ClientRequestId)  
OUTPUT INSERTED.Guid  
values (@InvoiceNo,@InvoiceDate,@PaymentMethodID,@BranchID,@Note,@BusinessPartnerID,@StoreID
,@InvoiceTypeID,@IsCounted,@JVGuid,@TotalTax,@HeaderDiscount,@TotalDiscount,@TotalInvoice,@PackingAmount,@RoundingDiscount,@RefNo,@RelatedInvoiceGuid
,@CashID,@BankID,@POSDayGuid,@POSSessionGuid,@AccountID,@CompanyID,@CreationUserID,@CreationDate,@tableID,@status
,@CurrencyID,@CurrencyRate,@CurrencyBaseAmount,@DocumentStatus,@ClientRequestId)";
                clsSQL clsSQL = new clsSQL();
                string myGuid = Simulate.String(clsSQL.ExecuteScalar(a, prm, clsSQL.CreateDataBaseConnectionString(DbInvoiceHeader.CompanyID), trn));
                if (!string.IsNullOrEmpty(myGuid))
                    clsAuditService.LogInsert(DbInvoiceHeader.CreationUserID, DbInvoiceHeader.CompanyID, "Invoice", "tbl_InvoiceHeader", DbInvoiceHeader.InvoiceNo, Simulate.String(DbInvoiceHeader.InvoiceNo));
                return myGuid;

            }
            catch (Exception ex)
            {
                if (DbInvoiceHeader.ClientRequestId.HasValue &&
                    ex.Message != null &&
                    ex.Message.IndexOf("UX_tbl_InvoiceHeader_ClientRequestId", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string existing = SelectInvoiceGuidByClientRequestId(
                        DbInvoiceHeader.ClientRequestId.Value,
                        DbInvoiceHeader.CompanyID,
                        trn);
                    if (!string.IsNullOrWhiteSpace(existing))
                        return existing;
                }

                return "";
            }
        }
       

        public string UpdateInvoiceHeader(DBInvoiceHeader DbInvoiceHeader,int CompanyID, SqlTransaction trn)
        {
            try
            {
                clsSQL clsSQL = new clsSQL();

                SqlParameter[] prm =
                   {new SqlParameter("@Guid", SqlDbType.UniqueIdentifier) { Value = DbInvoiceHeader.Guid },
                    new SqlParameter("@InvoiceNo", SqlDbType.Int) { Value = DbInvoiceHeader.InvoiceNo },
                    new SqlParameter("@InvoiceDate", SqlDbType.DateTime) { Value = DbInvoiceHeader.InvoiceDate },
                    new SqlParameter("@PaymentMethodID", SqlDbType.Int) { Value = DbInvoiceHeader.PaymentMethodID },
                    new SqlParameter("@BranchID", SqlDbType.Int) { Value = DbInvoiceHeader.BranchID },
                    new SqlParameter("@Note", SqlDbType.NVarChar,-1) { Value =  DbInvoiceHeader.Note },
                    new SqlParameter("@BusinessPartnerID", SqlDbType.Int) { Value = DbInvoiceHeader.BusinessPartnerID },
                    new SqlParameter("@StoreID", SqlDbType.Int) { Value = DbInvoiceHeader.StoreID },
                    new SqlParameter("@InvoiceTypeID", SqlDbType.Int) { Value = DbInvoiceHeader.InvoiceTypeID },
                    new SqlParameter("@IsCounted", SqlDbType.Bit) { Value = DbInvoiceHeader.IsCounted },

                    new SqlParameter("@TotalTax", SqlDbType.Decimal) { Value = DbInvoiceHeader.TotalTax },
                    new SqlParameter("@HeaderDiscount", SqlDbType.Decimal) { Value = DbInvoiceHeader.HeaderDiscount },
                    new SqlParameter("@TotalDiscount", SqlDbType.Decimal) { Value = DbInvoiceHeader.TotalDiscount },
                    new SqlParameter("@TotalInvoice", SqlDbType.Decimal) { Value = DbInvoiceHeader.TotalInvoice },
                    new SqlParameter("@PackingAmount", SqlDbType.Decimal) { Value = DbInvoiceHeader.PackingAmount },
                    new SqlParameter("@RoundingDiscount", SqlDbType.Decimal) { Value = DbInvoiceHeader.RoundingDiscount },
                    new SqlParameter("@RefNo", SqlDbType.NVarChar,-1) { Value = DbInvoiceHeader.RefNo },
                    new SqlParameter("@RelatedInvoiceGuid", SqlDbType.UniqueIdentifier) { Value = DbInvoiceHeader.RelatedInvoiceGuid },
                    new SqlParameter("@CashID", SqlDbType.Int) { Value = DbInvoiceHeader.CashID },

                     new SqlParameter("@BankID", SqlDbType.Int) { Value = DbInvoiceHeader.BankID },
                    
                    new SqlParameter("@POSDayGuid", SqlDbType.UniqueIdentifier) { Value = DbInvoiceHeader.POSDayGuid },
                    new SqlParameter("@POSSessionGuid", SqlDbType.UniqueIdentifier  ) { Value = DbInvoiceHeader.POSSessionGuid },

                    new SqlParameter("@AccountID", SqlDbType.Int) { Value = DbInvoiceHeader.AccountID },

                     new SqlParameter("@ModificationUserID", SqlDbType.Int) { Value = DbInvoiceHeader.ModificationUserID },
                    new SqlParameter("@ModificationDate", SqlDbType.DateTime) { Value = DateTime.Now },


                          new SqlParameter("@status", SqlDbType.Int) { Value = DbInvoiceHeader.status },
                                new SqlParameter("@tableID", SqlDbType.Int) { Value = DbInvoiceHeader.tableID },

   new SqlParameter("@CurrencyID", SqlDbType.Int) { Value = DbInvoiceHeader.CurrencyID },
     new SqlParameter("@CurrencyRate", SqlDbType.Decimal) { Value = DbInvoiceHeader.CurrencyRate },
       new SqlParameter("@CurrencyBaseAmount", SqlDbType.Decimal) { Value = DbInvoiceHeader.CurrencyBaseAmount },

 

    };
                string a = @"update tbl_invoiceHeader set  

 InvoiceNo =@InvoiceNo,InvoiceDate=@InvoiceDate,PaymentMethodID=@PaymentMethodID,BranchID=@BranchID,Note=@Note,BusinessPartnerID=@BusinessPartnerID,StoreID=@StoreID
,InvoiceTypeID=@InvoiceTypeID,IsCounted=@IsCounted, TotalTax=@TotalTax,HeaderDiscount=@HeaderDiscount,TotalDiscount=@TotalDiscount
,TotalInvoice=@TotalInvoice,PackingAmount=@PackingAmount,RoundingDiscount=@RoundingDiscount,RefNo=@RefNo,RelatedInvoiceGuid=@RelatedInvoiceGuid
,CashID=@CashID,  BankID=@BankID, tableID=@tableID, status=@status,CurrencyID=@CurrencyID , CurrencyRate=@CurrencyRate,
CurrencyBaseAmount=@CurrencyBaseAmount,


POSDayGuid=@POSDayGuid,POSSessionGuid=@POSSessionGuid,AccountID=@AccountID,ModificationUserID=@ModificationUserID,ModificationDate=@ModificationDate   
 where Guid=@guid";

                string A = Simulate.String(clsSQL.ExecuteNonQueryStatement(a, clsSQL.CreateDataBaseConnectionString(CompanyID), prm, trn));
                if (Simulate.Integer32(A) > 0)
                    clsAuditService.LogUpdate(Simulate.Integer32(DbInvoiceHeader.ModificationUserID), CompanyID, "Invoice", "tbl_InvoiceHeader", DbInvoiceHeader.InvoiceNo, Simulate.String(DbInvoiceHeader.InvoiceNo));
                return A;


            }
            catch (Exception ex)
            {

                return "";
            }
        }

        public string UpdateInvoiceHeaderJVGuid(string Guid, string JVGuid,int CompanyID, SqlTransaction trn)
        {
            try
            {
                clsSQL clsSQL = new clsSQL();

                SqlParameter[] prm =
                   {new SqlParameter("@Guid", SqlDbType.UniqueIdentifier) { Value =Simulate.Guid( Guid) },
                    new SqlParameter("@JVGuid", SqlDbType.UniqueIdentifier) { Value = Simulate.Guid(JVGuid) },

                };
                string a = @"update tbl_invoiceHeader set  

  
 JVGuid=@JVGuid  
 where Guid=@guid";

                string A = Simulate.String(clsSQL.ExecuteNonQueryStatement(a, clsSQL.CreateDataBaseConnectionString(CompanyID), prm, trn));
                return A;


            }
            catch (Exception ex)
            {

                return "";
            }
        }
        public bool InsertInvoiceJournalVoucher(List<DBInvoiceDetails> invoiceDetails, int AccountID, 
            int PaymentMethodID, int cashID,int bankID, int businessPartnerID, decimal HeaderDiscount, int BranchID,int CostCenterID,
            string Notes, int CompanyID, DateTime VoucherDate, int CreationUserId, int InvoiceType, string InvoiceGuid,
            int CurrencyID ,decimal CurrencyRate,  SqlTransaction trn)
        {

            try
            {
                clsPaymentMethod clsPaymentMethod = new clsPaymentMethod();
                DataTable dtPaymentMethod = clsPaymentMethod.SelectPaymentMethodByID(PaymentMethodID,"","",CompanyID);
                int PaymentMethodTypeID = 0;
                if (PaymentMethodID>0 &&dtPaymentMethod != null && dtPaymentMethod.Rows.Count > 0)
                {//   Cash = 1,       Debit = 2,          Bank = 3, 
                    if (Simulate.Bool(dtPaymentMethod.Rows[0]["IsCash"])) {
                        PaymentMethodTypeID = 1;
                    }else if (Simulate.Bool(dtPaymentMethod.Rows[0]["IsBank"]))
                    {
                        PaymentMethodTypeID = 3;
                    }
                    else if (Simulate.Bool(dtPaymentMethod.Rows[0]["IsDebit"]))
                    {
                        PaymentMethodTypeID = 2;
                    }


                }

                if (InvoiceType == (int)clsEnum.VoucherType.SalesInvoice ||
                    InvoiceType == (int)clsEnum.VoucherType.SalesRefund ||
                    InvoiceType == (int)clsEnum.VoucherType.PurchaseInvoice ||
                            InvoiceType == (int)clsEnum.VoucherType.PurchaseInvoiceFromFinancing ||
                    InvoiceType == (int)clsEnum.VoucherType.PurchaseRefund ||
                    InvoiceType == (int)clsEnum.VoucherType.GoodIssue ||
                    InvoiceType == (int)clsEnum.VoucherType.GoodRecipt ||
                    InvoiceType == (int)clsEnum.VoucherType.POSSalesInvoice ||
                    InvoiceType == (int)clsEnum.VoucherType.POSSalesInvoicereturn || 
                    InvoiceType == (int)clsEnum.VoucherType.manufacturingOrderOutput ||
                    InvoiceType == (int)clsEnum.VoucherType.manufacturingOrderInput)
                {
                    clsInvoiceHeader clsInvoiceHeader = new clsInvoiceHeader();
                    clsJournalVoucherHeader clsJournalVoucherHeader = new clsJournalVoucherHeader();
                    DataTable dtInvoiceHeader = clsInvoiceHeader.SelectInvoiceHeaderByGuid(InvoiceGuid, Simulate.StringToDate("1900-01-01"), Simulate.StringToDate("2300-01-01"), 0, 0, 0, 0,trn);
                    string JVGuid = "";
                    if (dtInvoiceHeader != null && dtInvoiceHeader.Rows.Count > 0)
                    {

                        JVGuid = Simulate.String(dtInvoiceHeader.Rows[0]["JVGuid"]);

                    }
                    decimal packingAmount = 0;
                    decimal roundingDiscount = 0;
                    if (dtInvoiceHeader != null && dtInvoiceHeader.Rows.Count > 0)
                    {
                        if (dtInvoiceHeader.Columns.Contains("PackingAmount"))
                            packingAmount = Simulate.decimal_(dtInvoiceHeader.Rows[0]["PackingAmount"]);
                        if (dtInvoiceHeader.Columns.Contains("RoundingDiscount"))
                            roundingDiscount = Simulate.decimal_(dtInvoiceHeader.Rows[0]["RoundingDiscount"]);
                    }

                    DataTable dtMaxJVNumber = clsJournalVoucherHeader.SelectMaxJVNo(JVGuid, InvoiceType, CompanyID, trn);
                    int MaxJVNumber = 0;
                    if (dtMaxJVNumber != null && dtMaxJVNumber.Rows.Count > 0)
                    {

                        MaxJVNumber = Simulate.Integer32(dtMaxJVNumber.Rows[0][0]);
                    }
                    if (JVGuid == "" || JVGuid == Simulate.Guid("").ToString())
                    {

                        MaxJVNumber = MaxJVNumber + 1;

                        JVGuid = clsJournalVoucherHeader.InsertJournalVoucherHeader(BranchID, 0, Notes, Simulate.String(MaxJVNumber), InvoiceType, CompanyID, VoucherDate, CreationUserId, "", 0, trn);
                    }
                    else
                    {
                        clsJournalVoucherHeader.UpdateJournalVoucherHeader(BranchID, 0, Notes, Simulate.String(MaxJVNumber),
                            InvoiceType, VoucherDate, JVGuid, CreationUserId, "", 0,CompanyID, trn);


                    }

                    clsInvoiceHeader.UpdateInvoiceHeaderJVGuid(InvoiceGuid, JVGuid,CompanyID, trn);
                    cls_AccountSetting cls_AccountSetting = new cls_AccountSetting();
                    DataTable dtAccountSetting = cls_AccountSetting.SelectAccountSetting(0, 0, CompanyID, trn);
                    int SalesInvoiceAcc = 0;
                    int PurchaseInvoiceAcc = 0;
                    int PurchaseRefundAcc = 0;
                    int SalesRefundAcc = 0;
                    int CashAccount = 0; 
                    int BankAccount = 0;
                    int InventoryAcc = 0;
                    int PurchaseDiscountAcc = 0;
                    int SalesDiscountAcc = 0;
                    int CustomerAccount = 0;
                    int VendorAccount = 0;
                    int PurchaseTaxAccount = 0;
                    int SalesTaxAccount = 0;
                    int SpecialPurchaseTaxAccount = 0;
                    int SpecialSalesTaxAccount = 0;
                    int COGSAccount = 0;
                    if (dtAccountSetting != null && dtAccountSetting.Rows.Count > 0)
                    {

                        PurchaseDiscountAcc = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.PurchaseDiscount), 2);
                        PurchaseInvoiceAcc = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.PurchaseAccount), 2);
                        PurchaseRefundAcc = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.PurchaseReturnAccount), 2);
                        PurchaseTaxAccount = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.PurchaseTaxAccount), 2);
                        SpecialPurchaseTaxAccount = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.SpecialPurchaseTaxAccount), 2);
                        SalesInvoiceAcc = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.SalesAccount), 2);
                        SalesRefundAcc = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.SalesReturnAccount), 2);
                        SalesDiscountAcc = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.SalesDiscount), 2);
                        SalesTaxAccount = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.SalesTaxAccount), 2);
                        SpecialSalesTaxAccount = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.SpecialSalesTaxAccount), 2);
                        CashAccount = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.CashAccount), 2);
                        BankAccount = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.Banks), 2);
                        COGSAccount = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.COGS), 2);

                        InventoryAcc = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.Inventory), 2);
                        CustomerAccount = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.CustomerAccount), 2);
                        VendorAccount = GetValueFromDT(dtAccountSetting, "AccountRefID", Simulate.String((int)clsEnum.AccountMainSetting.VendorAccount), 2);

                        // Perpetual inventory model: purchases move the Inventory asset directly
                        // instead of a separate purchase expense / purchase-return account, so the
                        // Inventory GL account reconciles with on-hand stock value. Gated behind a
                        // flag that defaults to the legacy periodic behaviour (see clsInventoryConfig).
                        if (clsInventoryConfig.UsePerpetualInventory && InventoryAcc > 0)
                        {
                            PurchaseInvoiceAcc = InventoryAcc;
                            PurchaseRefundAcc = InventoryAcc;
                        }

                        clsJournalVoucherDetails clsJournalVoucherDetails = new clsJournalVoucherDetails();
                        clsJournalVoucherDetails.DeleteJournalVoucherDetailsByParentId(JVGuid, CompanyID, trn);



                        decimal TotalSales = 0;
                        decimal TotalSalesTax = 0;
                        decimal TotalSalesSpecialTax = 0;
                        decimal TotalDiscount = 0;
                        decimal TotalCosts = 0;
                        for (int i = 0; i < invoiceDetails.Count; i++)
                        {if (InvoiceType == (int)clsEnum.VoucherType.POSSalesInvoice || InvoiceType == (int)clsEnum.VoucherType.POSSalesInvoicereturn) {
                                TotalDiscount = TotalDiscount + (invoiceDetails[i].DiscountAfterTaxAmountAll);
                            } else {
                                TotalDiscount = TotalDiscount + (invoiceDetails[i].DiscountBeforeTaxAmountAll);
                            }

                            TotalCosts = TotalCosts + (invoiceDetails[i].AVGCostPerUnit * invoiceDetails[i].TotalQTY);
                                TotalSales = TotalSales + (invoiceDetails[i].PriceBeforeTax * invoiceDetails[i].Qty);
                            TotalSalesTax = TotalSalesTax + (invoiceDetails[i].TaxAmount);

                            TotalSalesSpecialTax = TotalSalesSpecialTax + (invoiceDetails[i].SpecialTaxAmount);

                        }
                        TotalDiscount = TotalDiscount + HeaderDiscount;
                        if (InvoiceType == (int)clsEnum.VoucherType.POSSalesInvoice ||
                            InvoiceType == (int)clsEnum.VoucherType.POSSalesInvoicereturn)
                        {
                            TotalDiscount = TotalDiscount + roundingDiscount;
                        }
                        int businessPartnerAccount = CustomerAccount;
                        clsBusinessPartner clsBusinessPartner = new clsBusinessPartner();
                        DataTable dtbusinesspartnerType = clsBusinessPartner.SelectBusinessPartner(businessPartnerID, 0, "", "", "", "", -1, CompanyID);

                        if (dtbusinesspartnerType != null && dtbusinesspartnerType.Rows.Count > 0)
                        {
                            if (Simulate.Integer32(dtbusinesspartnerType.Rows[0]["type"]) == (int)clsEnum.BusinessPartner.Vendor)
                            {

                                businessPartnerAccount = VendorAccount;
                            }

                        }
                        if ( InvoiceType == (int)clsEnum.VoucherType.SalesInvoice)
                        {//COGS
                            if (TotalCosts>0) {

                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, COGSAccount, 0,
                             TotalCosts * CurrencyRate,//                             Debit,
                            0,//                    Credit
                              TotalCosts * CurrencyRate,//              Total,
                              CurrencyID, CurrencyRate, TotalCosts,
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);

                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, InventoryAcc, 0,
                                                0,//                             Debit,
                                                    TotalCosts * CurrencyRate,//                    Credit
                                                  0-(  TotalCosts * CurrencyRate),//              Total,
                                                    CurrencyID, CurrencyRate,0- TotalCosts,
                                                    BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);

                            }
                            //Credit Sales without Tax
                            if (TotalSales > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesInvoiceAcc, 0,
                              0,//                             Debit,
                              TotalSales * CurrencyRate,//                    Credit
                              (0 - TotalSales) * CurrencyRate,//              Total,
                              CurrencyID,CurrencyRate, (0 - TotalSales),
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                            }
                            //===========================================

                            // Credit Sales Tax 
                            if (TotalSalesTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesTaxAccount, 0,
                              0,//                             Debit,
                              TotalSalesTax * CurrencyRate,//                    Credit
                              (0 - TotalSalesTax) * CurrencyRate,//              Total,
                              CurrencyID, CurrencyRate, (0 - TotalSalesTax),
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                            }
                            //===========================================

                            // Credit  Special Sales Tax 
                            if (TotalSalesSpecialTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SpecialSalesTaxAccount, 0,
                              0,//                             Debit,
                              TotalSalesSpecialTax * CurrencyRate,//                    Credit
                              (0 - TotalSalesSpecialTax) * CurrencyRate,//              Total,
                               CurrencyID, CurrencyRate, (0 - TotalSalesSpecialTax),
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================



                            // Debit  Discount ID 
                            if (TotalDiscount > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesDiscountAcc, 0,
                     TotalDiscount * CurrencyRate,//                             Debit,
                             0,//                    Credit
                           TotalDiscount * CurrencyRate,//              Total,
                            CurrencyID, CurrencyRate, TotalDiscount,
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                            }
                            //===========================================


                            // Debit Customer ID 
                            if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,
                    ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//                             Debit,
                             0,//                    Credit
                          (  TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//              Total,
                             CurrencyID, CurrencyRate,( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount),
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "",trn);
                            }
                            //===========================================
                            if (PaymentMethodTypeID == (int)clsEnum.PaymentMethod.Cash)
                            {    // Credit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,
                         0,//                             Debit,
                               ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//                    Credit
                           (  0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)) * CurrencyRate,//              Total,
                               CurrencyID, CurrencyRate,( 0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)),
                                  BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                                }
                                // Debit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, CashAccount, cashID,
                        ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//                             Debit,
                                 0,//                    Credit
                               (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//              Total,
                                  CurrencyID, CurrencyRate,( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount),
                                 BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                                }

                            }
                            else if (PaymentMethodTypeID == (int)clsEnum.PaymentMethod.Bank)
                            {    // Credit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,
                         0,//                             Debit,
                               ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//                    Credit
                             (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)) * CurrencyRate,//              Total,
                             CurrencyID, CurrencyRate,( 0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)),
                             BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                                }
                                // Debit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, BankAccount, bankID,
                        ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//                             Debit,
                                 0,//                    Credit
                              ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//              Total,
                                 CurrencyID, CurrencyRate, (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount),
                                BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                                }

                            }
                        }
                        else if ( InvoiceType == (int)clsEnum.VoucherType.POSSalesInvoice)
                        {// COGS
                            if (TotalCosts > 0)
                            {

                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, COGSAccount, 0,
                             TotalCosts * CurrencyRate,//                             Debit,
                            0,//                    Credit
                              TotalCosts * CurrencyRate,//              Total,
                              CurrencyID, CurrencyRate, TotalCosts,
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);

                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, InventoryAcc, 0,
                                                0,//                             Debit,
                                                    TotalCosts * CurrencyRate,//                    Credit
                                                  0 - (TotalCosts * CurrencyRate),//              Total,
                                                    CurrencyID, CurrencyRate, 0 - TotalCosts,
                                                    BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);

                            }
                            //Credit Sales without Tax
                            if (TotalSales > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesInvoiceAcc, 0,
                              0,//                             Debit,
                              TotalSales  ,//                    Credit
                              (0 - TotalSales) ,//              Total,
                              CurrencyID, CurrencyRate, (0 - TotalSales) /CurrencyRate ,
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================

                            // Credit Sales Tax 
                            if (TotalSalesTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesTaxAccount, 0,
                              0,//                             Debit,
                              TotalSalesTax ,//                    Credit
                              (0 - TotalSalesTax) ,//              Total,
                              CurrencyID, CurrencyRate, (0 - TotalSalesTax) / CurrencyRate,
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================

                            // Credit  Special Sales Tax 
                            if (TotalSalesSpecialTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SpecialSalesTaxAccount, 0,
                              0,//                             Debit,
                              TotalSalesSpecialTax ,//                    Credit
                              (0 - TotalSalesSpecialTax) ,//              Total,
                               CurrencyID, CurrencyRate, (0 - TotalSalesSpecialTax) / CurrencyRate,
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================



                            // Debit  Discount ID 
                            if (TotalDiscount > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesDiscountAcc, 0,
                     TotalDiscount ,//                             Debit,
                             0,//                    Credit
                            TotalDiscount ,//              Total,
                            CurrencyID, CurrencyRate, TotalDiscount / CurrencyRate,
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            if (packingAmount > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesInvoiceAcc, 0,
                              0,
                              packingAmount,
                              (0 - packingAmount),
                              CurrencyID, CurrencyRate, (0 - packingAmount) / CurrencyRate,
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================


                            // Debit Customer ID 
                            if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,
                    ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) ,//                             Debit,
                             0,//                    Credit
                           ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) ,//              Total,
                             CurrencyID, CurrencyRate, (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) / CurrencyRate,
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================
                            if (PaymentMethodTypeID == (int)clsEnum.PaymentMethod.Cash)
                            {    // Credit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,
                         0,//                             Debit,
                              (  TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) ,//                    Credit
                            ( 0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)) ,//              Total,
                               CurrencyID, CurrencyRate, (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)) / CurrencyRate,
                                  BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                                }
                                // Debit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, CashAccount, cashID,
                        ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) ,//                             Debit,
                                 0,//                    Credit
                             (  TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) ,//              Total,
                                  CurrencyID, CurrencyRate, (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) / CurrencyRate,
                                 BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                                }

                            }
                            else if (PaymentMethodTypeID == (int)clsEnum.PaymentMethod.Bank)
                            {    // Credit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,
                         0,//                             Debit,
                               ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) ,//                    Credit
                            ( 0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)) ,//              Total,
                             CurrencyID, CurrencyRate, (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)) / CurrencyRate,
                             BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                                }
                                // Debit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, BankAccount, bankID,
                         (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount),//                             Debit,
                                 0,//                    Credit
                              ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) ,//              Total,
                                 CurrencyID, CurrencyRate, (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) / CurrencyRate,
                                BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                                }

                            }
                        }
                        else if (InvoiceType == (int)clsEnum.VoucherType.SalesRefund )
                        {
                            //COGS
                            if (TotalCosts > 0)
                            {

                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, InventoryAcc , 0,
                             TotalCosts * CurrencyRate,//                             Debit,
                            0,//                    Credit
                              TotalCosts * CurrencyRate,//              Total,
                              CurrencyID, CurrencyRate, TotalCosts,
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);

                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, COGSAccount, 0,
                                                0,//                             Debit,
                                                    TotalCosts * CurrencyRate,//                    Credit
                                                  0 - (TotalCosts * CurrencyRate),//              Total,
                                                    CurrencyID, CurrencyRate, 0 - TotalCosts,
                                                    BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);

                            }

                            //Credit Sales without Tax
                            if (TotalSales > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesRefundAcc, 0,
                             TotalSales * CurrencyRate,//                                 Debit,
                                         0,//      Credit
                               TotalSales * CurrencyRate,//              Total,
                               CurrencyID, CurrencyRate, TotalSales ,
                             BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================

                            // Credit Sales Tax 
                            if (TotalSalesTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesTaxAccount, 0,
                             TotalSalesTax * CurrencyRate,//                    Debit
                                    0,//                           Credit  ,

                                TotalSalesTax * CurrencyRate,//              Total,
                             CurrencyID, CurrencyRate, TotalSalesTax , BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================

                            // Credit  Special Sales Tax 
                            if (TotalSalesSpecialTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SpecialSalesTaxAccount, 0,
                                       TotalSalesSpecialTax * CurrencyRate,//           Debit         
                              0,//                          Credit   ,

                               TotalSalesSpecialTax * CurrencyRate,//              Total,
                               CurrencyID, CurrencyRate, TotalSalesSpecialTax ,
                             BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================



                            // Debit  Discount ID 
                            if (TotalDiscount > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesDiscountAcc, 0,

                             0,//               Debit     
                              TotalDiscount * CurrencyRate,//           Credit                  ,
                         (0 - TotalDiscount) * CurrencyRate,//              Total,
                           CurrencyID, CurrencyRate, (0 - TotalDiscount) ,
                          BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================


                            // Debit Customer ID 
                            if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,

                             0,//                  Debit  
                                  (   TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//    Credit                         ,
                        (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)) * CurrencyRate,//              Total,
                          CurrencyID, CurrencyRate, (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount))
                          ,
                         BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================
                            if (PaymentMethodTypeID == (int)clsEnum.PaymentMethod.Cash)
                            {    // Credit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,
                         (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//  Debit                 
                                        0,//                         Credit    ,

                              (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//              Total,
                                CurrencyID, CurrencyRate, (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)
                                 ,
                               BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                                }
                                // Debit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, CashAccount, cashID,
                        0,//                 Debit   
                                       ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//              Credit               ,

                         (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)) * CurrencyRate,//              Total,
                                 CurrencyID, CurrencyRate,
                                 (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)) ,
                                 BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                                }

                            }
                            else if (PaymentMethodTypeID == (int)clsEnum.PaymentMethod.Bank)
                            {    // Credit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,
                        ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//  Debit                 
                                        0,//                         Credit    ,

                              (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//              Total,
                               CurrencyID, CurrencyRate, (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)
                                ,
                               BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                                }
                                // Debit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, BankAccount, bankID,
                        0,//                 Debit   
                                      (  TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//              Credit               ,

                         (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount))* CurrencyRate,//              Total,
                                 CurrencyID, CurrencyRate,
                                 (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount))  
                                 , BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                                }

                            }
                        }
                        else if ( InvoiceType == (int)clsEnum.VoucherType.POSSalesInvoicereturn)
                        {//COGS
                            if (TotalCosts > 0)
                            {

                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, InventoryAcc , 0,
                             TotalCosts * CurrencyRate,//                             Debit,
                            0,//                    Credit
                              TotalCosts * CurrencyRate,//              Total,
                              CurrencyID, CurrencyRate, TotalCosts,
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);

                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, COGSAccount, 0,
                                                0,//                             Debit,
                                                    TotalCosts * CurrencyRate,//                    Credit
                                                  0 - (TotalCosts * CurrencyRate),//              Total,
                                                    CurrencyID, CurrencyRate, 0 - TotalCosts,
                                                    BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);

                            }

                            //Credit Sales without Tax
                            if (TotalSales > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesRefundAcc, 0,
                             TotalSales,//                                 Debit,
                                         0,//      Credit
                               TotalSales,//              Total,
                               CurrencyID, CurrencyRate, TotalSales/CurrencyRate,
                             BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================

                            // Credit Sales Tax 
                            if (TotalSalesTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesTaxAccount, 0,
                             TotalSalesTax,//                    Debit
                                    0,//                           Credit  ,

                                TotalSalesTax,//              Total,
                             CurrencyID, CurrencyRate, TotalSalesTax/CurrencyRate, BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================

                            // Credit  Special Sales Tax 
                            if (TotalSalesSpecialTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SpecialSalesTaxAccount, 0,
                                       TotalSalesSpecialTax,//           Debit         
                              0,//                          Credit   ,

                               TotalSalesSpecialTax,//              Total,
                               CurrencyID, CurrencyRate, TotalSalesSpecialTax/CurrencyRate,
                             BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "",trn);
                            }
                            //===========================================



                            // Debit  Discount ID 
                            if (TotalDiscount > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesDiscountAcc, 0,

                             0,//               Debit     
                              TotalDiscount,//           Credit                  ,
                         (0 - TotalDiscount),//              Total,
                           CurrencyID, CurrencyRate, (0 - TotalDiscount)/CurrencyRate,
                          BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                            }
                            if (packingAmount > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesRefundAcc, 0,
                              packingAmount,
                              0,
                              packingAmount,
                              CurrencyID, CurrencyRate, packingAmount / CurrencyRate,
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================


                            // Debit Customer ID 
                            if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,

                             0,//                  Debit  
                                     TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount,//    Credit                         ,
                        (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)),//              Total,
                          CurrencyID, CurrencyRate, (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount))/CurrencyRate,
                         BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                            }
                            //===========================================
                            if (PaymentMethodTypeID == (int)clsEnum.PaymentMethod.Cash)
                            {    // Credit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,
                         TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount,//  Debit                 
                                        0,//                         Credit    ,

                              (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount),//              Total,
                                CurrencyID, CurrencyRate, (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)/CurrencyRate,
                               BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                                }
                                // Debit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, CashAccount, cashID,
                        0,//                 Debit   
                                        TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount,//              Credit               ,

                         (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)),//              Total,
                                 CurrencyID, CurrencyRate, (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount))/CurrencyRate,
                                 BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                                }

                            }
                            else if (PaymentMethodTypeID == (int)clsEnum.PaymentMethod.Bank)
                            {    // Credit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,
                         TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount,//  Debit                 
                                        0,//                         Credit    ,

                              (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount),//              Total,
                               CurrencyID, CurrencyRate, (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)/CurrencyRate,
                               BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                                }
                                // Debit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, BankAccount, bankID,
                        0,//                 Debit   
                                        TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount,//              Credit               ,

                         (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)),//              Total,
                                 CurrencyID, CurrencyRate, (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount))/CurrencyRate
                                 , BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                                }

                            }
                        }
                        else if (InvoiceType == (int)clsEnum.VoucherType.PurchaseInvoice  || InvoiceType == (int)clsEnum.VoucherType.PurchaseInvoiceFromFinancing)
                        {

                            //Credit Sales without Tax
                            if (TotalSales > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, PurchaseInvoiceAcc, 0,
                             TotalSales * CurrencyRate,//                                 Debit,
                                         0,//      Credit
                               TotalSales*  CurrencyRate,//              Total,
                          CurrencyID, CurrencyRate, TotalSales,
                         BranchID, CostCenterID, VoucherDate, Notes, CompanyID, CreationUserId,"", trn);
                            }
                            //===========================================

                            // Credit Sales Tax 
                            if (TotalSalesTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, PurchaseTaxAccount, 0,
                             TotalSalesTax * CurrencyRate,//                    Debit
                                    0,//                           Credit  ,

                                TotalSalesTax * CurrencyRate,//              Total,
                            CurrencyID, CurrencyRate, TotalSalesTax,
                           BranchID, CostCenterID, VoucherDate, Notes, CompanyID, CreationUserId,"", trn);
                            }
                            //===========================================

                            // Credit  Special Sales Tax 
                            if (TotalSalesSpecialTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SpecialPurchaseTaxAccount, 0,
                                       TotalSalesSpecialTax * CurrencyRate,//           Debit         
                              0,//                          Credit   ,

                               TotalSalesSpecialTax * CurrencyRate,//              Total,
                         CurrencyID, CurrencyRate, TotalSalesSpecialTax, BranchID, CostCenterID, VoucherDate, Notes, CompanyID, CreationUserId,"", trn);
                            }
                            //===========================================



                            // Debit  Discount ID 
                            if (TotalDiscount > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, PurchaseDiscountAcc, 0,

                             0,//               Debit     
                              TotalDiscount * CurrencyRate,//           Credit                  ,
                         (0 - TotalDiscount) * CurrencyRate,//              Total,
                           CurrencyID, CurrencyRate, (0 - TotalDiscount), BranchID, CostCenterID, VoucherDate, Notes, CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================


                            // Debit Customer ID 
                            if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount,
                                    businessPartnerID,

                             0,//                  Debit  
                                   (  TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//    Credit                         ,
                        (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)) * CurrencyRate,//              Total,
                           CurrencyID, CurrencyRate, (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)),
                          BranchID, CostCenterID, VoucherDate, Notes, CompanyID, CreationUserId,"", trn);
                            }
                            //===========================================



                            if (PaymentMethodTypeID == (int)clsEnum.PaymentMethod.Cash)
                            {    // Credit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,
                         (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//  Debit                 
                                        0,//                         Credit    ,

                              (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//              Total,
                               CurrencyID, CurrencyRate, (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount), BranchID, CostCenterID, VoucherDate, Notes, CompanyID, CreationUserId,"", trn);
                                }
                                // Debit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, CashAccount, cashID,
                        0,//                 Debit   
                                       ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//              Credit               ,

                         (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)) * CurrencyRate,//              Total,
                          CurrencyID, CurrencyRate, (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)),
                         BranchID, CostCenterID, VoucherDate, Notes, CompanyID, CreationUserId,"", trn);
                                }

                            }
                            else if (PaymentMethodTypeID == (int)clsEnum.PaymentMethod.Bank)
                            {    // Credit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,
                        ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//  Debit                 
                                        0,//                         Credit    ,

                              (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//              Total,
                                 CurrencyID, CurrencyRate, (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)
                                 , BranchID, CostCenterID, VoucherDate, Notes, CompanyID, CreationUserId, "", trn);
                                }
                                // Debit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, BankAccount, bankID,
                        0,//                 Debit   
                                      (  TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount )* CurrencyRate,//              Credit               ,

                         (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)) * CurrencyRate,//              Total,
                                CurrencyID, CurrencyRate, (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount))
                                , BranchID, CostCenterID, VoucherDate, Notes, CompanyID, CreationUserId, "", trn);
                                }

                            }

                        }
                        else if (InvoiceType == (int)clsEnum.VoucherType.PurchaseRefund)
                        {

                            //Credit Sales without Tax
                            if (TotalSales > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, PurchaseRefundAcc, 0,
                                       0, //                                 Debit,
                                       TotalSales * CurrencyRate,//      Credit
                           (0 - TotalSales) *   CurrencyRate,//              Total,
                              CurrencyID, CurrencyRate, (0 - TotalSales)
                              , BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================

                            // Credit Sales Tax 
                            if (TotalSalesTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, PurchaseTaxAccount, 0,
                               0, //                    Debit
                               TotalSalesTax * CurrencyRate,//                           Credit  ,

                               (0 - TotalSalesTax) * CurrencyRate,//              Total,
                         CurrencyID, CurrencyRate, (0 - TotalSalesTax),
                         BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                            }
                            //===========================================

                            // Credit  Special Sales Tax 
                            if (TotalSalesSpecialTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SpecialPurchaseTaxAccount, 0,
                                    0,//           Debit         
                         TotalSalesSpecialTax * CurrencyRate,   //                          Credit   ,

                             (0 - TotalSalesSpecialTax) * CurrencyRate,//              Total,
                               CurrencyID, CurrencyRate, (0 - TotalSalesSpecialTax),
                             BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                            }
                            //===========================================



                            // Debit  Discount ID 
                            if (TotalDiscount > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, PurchaseDiscountAcc, 0,

                            TotalDiscount * CurrencyRate,//               Debit     
                            0,  //           Credit                  ,
                          TotalDiscount * CurrencyRate,//              Total,
                            CurrencyID, CurrencyRate, TotalDiscount, BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                            }
                            //===========================================


                            // Debit Customer ID 
                            if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,

                         (  TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//                  Debit  
                               0,     //    Credit                         ,
                        (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//              Total,
                       CurrencyID, CurrencyRate, (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount),
                       BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                            }
                            //===========================================
                            if (PaymentMethodTypeID == (int)clsEnum.PaymentMethod.Cash)
                            {    // Credit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,
                              0,  //  Debit                 
                              ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//                         Credit    ,

                     (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)) * CurrencyRate,//              Total,
                    CurrencyID, CurrencyRate, (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)),
                  BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                                }
                                // Debit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, CashAccount, cashID,
                                 ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,  //                 Debit   
                                   0,//              Credit               ,

                           (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//              Total,
                                CurrencyID, CurrencyRate, (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)
                                , BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                                }

                            }
                            else if (PaymentMethodTypeID == (int)clsEnum.PaymentMethod.Bank)
                            {    // Credit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, businessPartnerAccount, businessPartnerID,
                              0,  //  Debit                 
                              ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//                         Credit    ,

                     (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)) * CurrencyRate,//              Total,
                               CurrencyID, CurrencyRate, (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)),
                               BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                                }
                                // Debit  Cash ID 
                                if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                                {
                                    clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, BankAccount, bankID,
                                 ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,  //                 Debit   
                                   0,//              Credit               ,

                           (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount),//              Total,
                                  CurrencyID, CurrencyRate, (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount),
                                 BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                                }

                            }

                        }
                        else if (InvoiceType == (int)clsEnum.VoucherType.GoodIssue || InvoiceType == (int)clsEnum.VoucherType.manufacturingOrderInput)
                        {
                            //Credit store without Tax
                            if (TotalSales > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, InventoryAcc, 0,
                              0,//                             Debit,
                              TotalSales * CurrencyRate,//                    Credit
                              (0 - TotalSales) * CurrencyRate,//              Total,
                                CurrencyID, CurrencyRate, (0 - TotalSales),
                              BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================

                            // Credit Sales Tax 
                            if (TotalSalesTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesTaxAccount, 0,
                              0,//                             Debit,
                              TotalSalesTax * CurrencyRate,//                    Credit
                              (0 - TotalSalesTax) * CurrencyRate,//              Total,
                           CurrencyID, CurrencyRate, (0 - TotalSalesTax),
                          BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "",trn);
                            }
                            //===========================================

                            // Credit  Special Sales Tax 
                            if (TotalSalesSpecialTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SpecialSalesTaxAccount, 0,
                              0,//                             Debit,
                              TotalSalesSpecialTax * CurrencyRate,//                    Credit
                              (0 - TotalSalesSpecialTax) * CurrencyRate,//              Total,
                           CurrencyID, CurrencyRate, (0 - TotalSalesSpecialTax),
                           BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                            }
                            //===========================================



                            // Debit  Discount ID 
                            if (TotalDiscount > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesDiscountAcc, 0,
                     TotalDiscount * CurrencyRate,//                             Debit,
                             0,//                    Credit
                           TotalDiscount * CurrencyRate,//              Total,
                            CurrencyID, CurrencyRate, TotalDiscount, BranchID, 
                            0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================


                            // Debit Account ID 
                            if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, AccountID, 0,
                    ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//                             Debit,
                             0,//                    Credit
                           ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//              Total,
                               CurrencyID, CurrencyRate,( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount), BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "",trn);
                            }

                        }
                        else if (InvoiceType == (int)clsEnum.VoucherType.GoodRecipt || InvoiceType == (int)clsEnum.VoucherType.manufacturingOrderOutput)
                        {
                            //Credit store without Tax
                            if (TotalSales > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, InventoryAcc, 0,
                               TotalSales * CurrencyRate, //                             Debit,
                               0,//                    Credit
                                TotalSales * CurrencyRate,//              Total,
                        CurrencyID, CurrencyRate, TotalSales,
                       BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                            }
                            //===========================================

                            // Credit Sales Tax 
                            if (TotalSalesTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesTaxAccount, 0,
                               TotalSalesTax * CurrencyRate,//                             Debit,
                          0,  //                    Credit
                                TotalSalesTax * CurrencyRate,//              Total,
                             CurrencyID, CurrencyRate, TotalSalesTax,
                            BranchID, 0, VoucherDate, "", CompanyID, CreationUserId,"", trn);
                            }
                            //===========================================

                            // Credit  Special Sales Tax 
                            if (TotalSalesSpecialTax > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SpecialSalesTaxAccount, 0,
                             TotalSalesSpecialTax * CurrencyRate,//                             Debit,
                             0,  //                    Credit
                              TotalSalesSpecialTax * CurrencyRate,//              Total,
                            CurrencyID, CurrencyRate, TotalSalesSpecialTax, BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "", trn);
                            }
                            //===========================================



                            // Debit  Discount ID 
                            if (TotalDiscount > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, SalesDiscountAcc, 0,
                        0, //                             Debit,
                        TotalDiscount * CurrencyRate,//                    Credit
                          (0 - TotalDiscount) * CurrencyRate,//              Total,
                            CurrencyID, CurrencyRate, (0 - TotalDiscount),
                          BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "",trn);
                            }
                            //===========================================


                            // Debit Account ID 
                            if ((TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) > 0)
                            {
                                clsJournalVoucherDetails.InsertJournalVoucherDetails(JVGuid, 0, AccountID, 0,
                        0, //                             Debit,
                       ( TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount) * CurrencyRate,//                    Credit
                        (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)) * CurrencyRate,//              Total,
                            CurrencyID, CurrencyRate, (0 - (TotalSales + TotalSalesTax + TotalSalesSpecialTax - TotalDiscount + packingAmount)),
                            BranchID, 0, VoucherDate, "", CompanyID, CreationUserId, "",trn);
                            }

                        }

                        // Balance assertion: only report success when total debit == total credit
                        // (and the signed total nets to zero). When this returns false the caller
                        // rolls the whole transaction back, so an unbalanced JV can never be committed.
                        if (clsJournalVoucherHeader.CheckJVMatch(JVGuid,CompanyID, trn)) { return true; }
                        else
                        {
                            return false;

                        }


                    }
                    else
                    {
                        return false;
                    }


                }
                else { return true; }







            }
            catch (Exception)
            {
                return false;

            }
        }
        public int GetValueFromDT(DataTable dt, string Col, string Value, int NeededColIndex)
        {
            try
            {
                string searchExpression = Col + "  =  " + Value;
                DataRow[] foundRows = dt.Select(searchExpression);
                if (foundRows.Length > 0)
                {

                    return Simulate.Integer32(foundRows[0].ItemArray[2]);
                }
                else { return 0; }
            }
            catch (Exception)
            {

                return 0;
            }

        }


        public bool UpdateDocumentStatus(string guid, int documentStatus, int userId, int companyId, SqlTransaction trn = null)
        {
            try
            {
                clsSQL clsSQL = new clsSQL();
                SqlParameter[] prm =
                {
                    new SqlParameter("@Guid", SqlDbType.UniqueIdentifier) { Value = Simulate.Guid(guid) },
                    new SqlParameter("@DocumentStatus", SqlDbType.Int) { Value = documentStatus },
                    new SqlParameter("@UserId", SqlDbType.Int) { Value = userId },
                };

                string sql = @"
UPDATE tbl_InvoiceHeader SET
    DocumentStatus = @DocumentStatus,
    PostedDate = CASE WHEN @DocumentStatus = 2 THEN GETDATE() ELSE PostedDate END,
    PostedByUserId = CASE WHEN @DocumentStatus = 2 THEN @UserId ELSE PostedByUserId END,
    SubmittedByUserId = CASE WHEN @DocumentStatus = 1 THEN @UserId ELSE SubmittedByUserId END,
    SubmittedDate = CASE WHEN @DocumentStatus = 1 THEN GETDATE() ELSE SubmittedDate END
WHERE Guid = @Guid";

                return clsSQL.ExecuteNonQueryStatement(sql, clsSQL.CreateDataBaseConnectionString(companyId), prm, trn) > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Marks the invoice as printed and increments PrintCount.
        /// Safe to call on every print / reprint (first print and later reprints).
        /// </summary>
        public bool MarkInvoiceAsPrinted(string guid, int userId, int companyId, SqlTransaction trn = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(guid) ||
                    guid == "00000000-0000-0000-0000-000000000000")
                {
                    return false;
                }

                clsSQL clsSQL = new clsSQL();
                SqlParameter[] prm =
                {
                    new SqlParameter("@Guid", SqlDbType.UniqueIdentifier) { Value = Simulate.Guid(guid) },
                    new SqlParameter("@UserId", SqlDbType.Int) { Value = userId },
                };

                string sql = @"
UPDATE tbl_InvoiceHeader SET
    IsPrinted = 1,
    PrintedDate = GETDATE(),
    PrintedByUserId = @UserId,
    PrintCount = ISNULL(PrintCount, 0) + 1
WHERE Guid = @Guid";

                return clsSQL.ExecuteNonQueryStatement(sql, clsSQL.CreateDataBaseConnectionString(companyId), prm, trn) > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Keeps tbl_StockBalance in sync after a counted document posts.
        /// Source of truth remains invoice details; this refreshes the snapshot cache.
        /// </summary>
        public void RefreshStockBalanceForDetails(List<DBInvoiceDetails> details, int companyId, SqlTransaction trn)
        {
            if (details == null || details.Count == 0) return;
            clsStockBalance bal = new clsStockBalance();
            HashSet<string> seen = new HashSet<string>();
            for (int i = 0; i < details.Count; i++)
            {
                if (!details[i].IsCounted) continue;
                string itemGuid = Simulate.String(details[i].ItemGuid);
                if (string.IsNullOrWhiteSpace(itemGuid)) continue;
                int storeId = details[i].StoreID;
                string key = itemGuid + "|" + storeId;
                if (!seen.Add(key)) continue;
                bal.Refresh(itemGuid, storeId, details[i].BranchID, companyId, trn);
            }
        }

        // Enforces negative-stock control: for items flagged IsStockItem and
        // AllowNegativeStock = false, the resulting on-hand (per item + store) must not be
        // negative once these lines are applied. Call AFTER detail lines are inserted so the
        // on-hand reflects the document's effect. Returns "" when valid, otherwise an error
        // message describing the first offending item. Only runs for counted documents.
        public string ValidateStockAvailability(List<DBInvoiceDetails> details, int companyId, SqlTransaction trn)
        {
            if (details == null || details.Count == 0) return "";
            clsItems clsitems = new clsItems();

            // Distinct (item, store) pairs touched by this document.
            HashSet<string> checkedPairs = new HashSet<string>();
            for (int i = 0; i < details.Count; i++)
            {
                if (!details[i].IsCounted) continue;
                string itemGuid = Simulate.String(details[i].ItemGuid);
                if (string.IsNullOrWhiteSpace(itemGuid)) continue;
                int storeId = details[i].StoreID;
                string pairKey = itemGuid + "|" + storeId;
                if (!checkedPairs.Add(pairKey)) continue;

                DataTable flags = clsitems.GetItemStockFlags(itemGuid, companyId, trn);
                if (flags == null || flags.Rows.Count == 0) continue;
                bool isStockItem = Simulate.Bool(flags.Rows[0]["IsStockItem"]);
                bool allowNegative = Simulate.Bool(flags.Rows[0]["AllowNegativeStock"]);
                if (!isStockItem || allowNegative) continue;

                decimal onHand = clsitems.GetOnHandQty(itemGuid, storeId, companyId, trn);
                if (onHand < 0)
                {
                    string name = Simulate.String(flags.Rows[0]["AName"]);
                    return $"Insufficient stock for item '{name}'. On-hand would become {onHand:N2}, and the item does not allow negative stock.";
                }
            }
            return "";
        }

        public void ApplyPurchaseCostUpdates(List<DBInvoiceDetails> details, int companyId, SqlTransaction trn)
        {
            if (details == null) return;
            clsItems clsitems = new clsItems();
            for (int i = 0; i < details.Count; i++)
            {
                if (details[i].InvoiceTypeID == (int)clsEnum.VoucherType.PurchaseInvoice ||
                    details[i].InvoiceTypeID == (int)clsEnum.VoucherType.GoodRecipt ||
                    details[i].InvoiceTypeID == (int)clsEnum.VoucherType.PurchaseInvoiceFromFinancing ||
                    details[i].InvoiceTypeID == (int)clsEnum.VoucherType.manufacturingOrderOutput)
                {
                    clsitems.UpdateItemCost(
                        details[i].ItemGuid.ToString(),
                        details[i].TotalQTY,
                        details[i].PriceBeforeTax - details[i].DiscountBeforeTaxAmountPcs,
                        companyId,
                        trn);
                }
            }
        }

        /// <summary>
        /// MO material issue (25) must relieve inventory at weighted-average cost so WIP,
        /// Inventory GL, and later variance settle on the same basis (not last purchase price).
        /// Rewrites line PriceBeforeTax / TotalLine / AVGCostPerUnit before JV posting.
        /// </summary>
        public void ApplyManufacturingIssueAvgCosts(List<DBInvoiceDetails> details, int companyId, SqlTransaction trn)
        {
            if (details == null || details.Count == 0) return;
            bool anyMoIssue = false;
            for (int i = 0; i < details.Count; i++)
            {
                if (details[i].InvoiceTypeID == (int)clsEnum.VoucherType.manufacturingOrderInput)
                {
                    anyMoIssue = true;
                    break;
                }
            }
            if (!anyMoIssue) return;

            clsItems clsitems = new clsItems();
            clsSQL clsSQL = new clsSQL();
            for (int i = 0; i < details.Count; i++)
            {
                if (details[i].InvoiceTypeID != (int)clsEnum.VoucherType.manufacturingOrderInput)
                    continue;

                string itemGuid = Simulate.String(details[i].ItemGuid);
                if (string.IsNullOrWhiteSpace(itemGuid)) continue;

                decimal avg = clsitems.GetAvgCost(itemGuid, companyId, trn);
                if (avg <= 0)
                    avg = details[i].PriceBeforeTax - details[i].DiscountBeforeTaxAmountPcs;
                if (avg < 0) avg = 0;

                decimal qty = details[i].Qty;
                if (qty <= 0) qty = details[i].TotalQTY;
                decimal lineTotal = avg * qty;

                details[i].PriceBeforeTax = avg;
                details[i].DiscountBeforeTaxAmountPcs = 0;
                details[i].DiscountBeforeTaxAmountAll = 0;
                details[i].AVGCostPerUnit = avg;
                details[i].TotalLine = lineTotal;

                if (details[i].Guid == Guid.Empty) continue;

                SqlParameter[] prm =
                {
                    new SqlParameter("@Guid", SqlDbType.UniqueIdentifier) { Value = details[i].Guid },
                    new SqlParameter("@CompanyID", SqlDbType.Int) { Value = companyId },
                    new SqlParameter("@Price", SqlDbType.Decimal) { Value = avg },
                    new SqlParameter("@Avg", SqlDbType.Decimal) { Value = avg },
                    new SqlParameter("@TotalLine", SqlDbType.Decimal) { Value = lineTotal },
                };
                clsSQL.ExecuteNonQueryStatement(@"
UPDATE tbl_InvoiceDetails SET
    PriceBeforeTax = @Price,
    DiscountBeforeTaxAmountPcs = 0,
    DiscountBeforeTaxAmountAll = 0,
    AVGCostPerUnit = @Avg,
    TotalLine = @TotalLine
WHERE Guid = @Guid AND (CompanyID = @CompanyID OR @CompanyID = 0)",
                    clsSQL.CreateDataBaseConnectionString(companyId), prm, trn);
            }
        }

        public void ApplyInvoiceTableStatusOnPost(int tableId, int invoiceTypeId, int companyId, SqlTransaction trn)
        {
            if (tableId <= 0) return;
            clsBranchFloorsTables tables = new clsBranchFloorsTables();
            if (invoiceTypeId == 19)
                tables.UpdateBranchFloorsTablesStatus(companyId, tableId, 1, trn);
            else
                tables.UpdateBranchFloorsTablesStatus(companyId, tableId, 2, trn);
        }

        public List<DBInvoiceDetails> MapInvoiceDetailsFromTable(DataTable dt)
        {
            var list = new List<DBInvoiceDetails>();
            if (dt == null) return list;
            foreach (DataRow row in dt.Rows)
            {
                list.Add(new DBInvoiceDetails
                {
                    Guid = Simulate.Guid(Simulate.String(row["Guid"])),
                    HeaderGuid = Simulate.Guid(Simulate.String(row["HeaderGuid"])),
                    RowIndex = Simulate.Integer32(row["RowIndex"]),
                    ItemGuid = Simulate.Guid(Simulate.String(row["ItemGuid"])),
                    ItemName = Simulate.String(row["ItemName"]),
                    Qty = Simulate.Decimal(row["Qty"]),
                    PriceBeforeTax = Simulate.Decimal(row["PriceBeforeTax"]),
                    DiscountBeforeTaxAmountPcs = Simulate.Decimal(row["DiscountBeforeTaxAmountPcs"]),
                    DiscountBeforeTaxAmountAll = Simulate.Decimal(row["DiscountBeforeTaxAmountAll"]),
                    TaxID = Simulate.Integer32(row["TaxID"]),
                    TaxPercentage = Simulate.Decimal(row["TaxPercentage"]),
                    TaxAmount = Simulate.Decimal(row["TaxAmount"]),
                    SpecialTaxID = Simulate.Integer32(row["SpecialTaxID"]),
                    SpecialTaxPercentage = Simulate.Decimal(row["SpecialTaxPercentage"]),
                    SpecialTaxAmount = Simulate.Decimal(row["SpecialTaxAmount"]),
                    PriceAfterTaxPcs = Simulate.Decimal(row["PriceAfterTaxPcs"]),
                    DiscountAfterTaxAmountPcs = Simulate.Decimal(row["DiscountAfterTaxAmountPcs"]),
                    DiscountAfterTaxAmountAll = Simulate.Decimal(row["DiscountAfterTaxAmountAll"]),
                    HeaderDiscountAfterTaxAmount = Simulate.Decimal(row["HeaderDiscountAfterTaxAmount"]),
                    HeaderDiscountTax = Simulate.Decimal(row["HeaderDiscountTax"]),
                    FreeQty = Simulate.Decimal(row["FreeQty"]),
                    TotalQTY = Simulate.Decimal(row["TotalQTY"]),
                    ServiceBeforeTax = Simulate.Decimal(row["ServiceBeforeTax"]),
                    ServiceTaxAmount = Simulate.Decimal(row["ServiceTaxAmount"]),
                    ServiceAfterTax = Simulate.Decimal(row["ServiceAfterTax"]),
                    TotalLine = Simulate.Decimal(row["TotalLine"]),
                    BranchID = Simulate.Integer32(row["BranchID"]),
                    StoreID = Simulate.Integer32(row["StoreID"]),
                    CompanyID = Simulate.Integer32(row["CompanyID"]),
                    InvoiceTypeID = Simulate.Integer32(row["InvoiceTypeID"]),
                    IsCounted = Simulate.Bool(row["IsCounted"]),
                    InvoiceDate = Simulate.StringToDate(row["InvoiceDate"]),
                    BusinessPartnerID = Simulate.Integer32(row["BusinessPartnerID"]),
                    ItemBatchsGuid = Simulate.Guid(Simulate.String(row["ItemBatchsGuid"])),
                    AVGCostPerUnit = Simulate.Decimal(row["AVGCostPerUnit"]),
                    TrackLot = row.Table.Columns.Contains("TrackLot") && Simulate.Bool(row["TrackLot"]),
                    TrackSerial = row.Table.Columns.Contains("TrackSerial") && Simulate.Bool(row["TrackSerial"]),
                    TrackExpiryDate = row.Table.Columns.Contains("TrackExpiryDate") && Simulate.Bool(row["TrackExpiryDate"]),
                    UOMQTY = Simulate.Decimal(row["UOMQTY"]),
                    UOMID = Simulate.Integer32(row["UOMID"]),
                    UOMFactor = Simulate.Decimal(row["UOMFactor"]),
                });
            }
            return list;
        }

        public bool PostInvoiceDocument(string invoiceGuid, int userId, int companyId, SqlTransaction trn)
        {
            DataTable dt = SelectInvoiceHeaderByGuid(
                invoiceGuid,
                Simulate.StringToDate("1900-01-01"),
                Simulate.StringToDate("2300-01-01"),
                0, 0, 0, companyId,
                trn);
            if (dt == null || dt.Rows.Count == 0) return false;

            DataRow row = dt.Rows[0];
            int documentStatus = row.Table.Columns.Contains("DocumentStatus")
                ? Simulate.Integer32(row["DocumentStatus"])
                : (int)clsEnum.DocumentStatus.Posted;
            if (documentStatus == (int)clsEnum.DocumentStatus.Posted) return true;

            int invoiceTypeId = Simulate.Integer32(row["InvoiceTypeID"]);
            int branchId = Simulate.Integer32(row["BranchID"]);
            int accountId = Simulate.Integer32(row["AccountID"]);
            int paymentMethodId = Simulate.Integer32(row["PaymentMethodID"]);
            int cashId = Simulate.Integer32(row["CashID"]);
            int bankId = Simulate.Integer32(row["BankID"]);
            int businessPartnerId = Simulate.Integer32(row["BusinessPartnerID"]);
            decimal headerDiscount = Simulate.Decimal(row["HeaderDiscount"]);
            string note = Simulate.String(row["Note"]);
            DateTime invoiceDate = Simulate.StringToDate(row["InvoiceDate"]);
            int tableId = Simulate.Integer32(row["tableID"]);
            int currencyId = Simulate.Integer32(row["CurrencyID"]);
            decimal currencyRate = Simulate.Decimal(row["CurrencyRate"]);
            int creationUserId = Simulate.Integer32(row["CreationUserId"]);

            DataTable dtDetails = new clsInvoiceDetails().SelectInvoiceDetailsByHeaderGuid(invoiceGuid, "", companyId, trn);
            List<DBInvoiceDetails> details = MapInvoiceDetailsFromTable(dtDetails);
            if (details.Count == 0) return false;

            string stockError = ValidateStockAvailability(details, companyId, trn);
            if (!string.IsNullOrEmpty(stockError)) return false;

            string relatedMo = Simulate.String(row["RelatedInvoiceGuid"]);
            new clsManufacturingOps().AssertMoReceiptAllowedIfLinked(relatedMo, invoiceTypeId, companyId, trn);

            ApplyManufacturingIssueAvgCosts(details, companyId, trn);
            ApplyPurchaseCostUpdates(details, companyId, trn);

            bool jvOk = InsertInvoiceJournalVoucher(
                details, accountId, paymentMethodId, cashId, bankId, businessPartnerId,
                headerDiscount, branchId, 0, note, companyId, invoiceDate, creationUserId,
                invoiceTypeId, invoiceGuid, currencyId, currencyRate, trn);
            if (!jvOk) return false;

            ApplyInvoiceTableStatusOnPost(tableId, invoiceTypeId, companyId, trn);
            RefreshStockBalanceForDetails(details, companyId, trn);

            DataTable dtAfter = SelectInvoiceHeaderByGuid(
                invoiceGuid,
                Simulate.StringToDate("1900-01-01"),
                Simulate.StringToDate("2300-01-01"),
                0, 0, 0, companyId,
                trn);
            if (dtAfter != null && dtAfter.Rows.Count > 0)
            {
                string jvGuid = Simulate.String(dtAfter.Rows[0]["JVGuid"]);
                if (!string.IsNullOrWhiteSpace(jvGuid) &&
                    jvGuid != "00000000-0000-0000-0000-000000000000")
                {
                    new clsJournalVoucherHeader().UpdateDocumentStatus(
                        jvGuid, (int)clsEnum.DocumentStatus.Posted, userId, companyId, trn);
                }
            }

            return UpdateDocumentStatus(invoiceGuid, (int)clsEnum.DocumentStatus.Posted, userId, companyId, trn);
        }

        public const string PosInvoiceWipeConfirmPhrase = "DELETE POS FOREVER";
        public const int PosInvoiceWipeMaxSpanDays = 366;

        public DataTable SelectPosInvoicesForWipe(DateTime fromDate, DateTime toDate, int companyId, SqlTransaction trn = null)
        {
            clsSQL clsSQL = new clsSQL();
            SqlParameter[] prm =
            {
                new SqlParameter("@date1", SqlDbType.DateTime) { Value = Simulate.StringToDate(fromDate) },
                new SqlParameter("@date2", SqlDbType.DateTime) { Value = Simulate.StringToDate(toDate) },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = companyId },
                new SqlParameter("@PosSales", SqlDbType.Int) { Value = (int)VoucherType.POSSalesInvoice },
                new SqlParameter("@PosReturn", SqlDbType.Int) { Value = (int)VoucherType.POSSalesInvoicereturn },
            };
            return clsSQL.ExecuteQueryStatement(@"
SELECT Guid, InvoiceNo, InvoiceTypeID, TotalInvoice, InvoiceDate, CashID, BranchID
FROM tbl_InvoiceHeader
WHERE CompanyID = @CompanyID
  AND InvoiceTypeID IN (@PosSales, @PosReturn)
  AND CAST(InvoiceDate AS date) BETWEEN CAST(@date1 AS date) AND CAST(@date2 AS date)
ORDER BY InvoiceDate, InvoiceNo",
                clsSQL.CreateDataBaseConnectionString(companyId), prm, trn);
        }

        string ValidatePosWipeRange(DateTime fromDate, DateTime toDate)
        {
            DateTime from = Simulate.StringToDate(fromDate).Date;
            DateTime to = Simulate.StringToDate(toDate).Date;
            if (from > to)
                return "From date cannot be after To date.";
            if ((to - from).TotalDays > PosInvoiceWipeMaxSpanDays)
                return $"Date range cannot exceed {PosInvoiceWipeMaxSpanDays} days.";
            return null;
        }

        public ApiResponse<PosInvoiceWipePreview> PreviewPosInvoiceWipe(
            int companyId, int userId, DateTime fromDate, DateTime toDate)
        {
            if (!new clsEmployee().IsEmployeeAdmin(userId, companyId))
                return ApiResponse<PosInvoiceWipePreview>.Fail("Only admin users can preview POS invoice wipe.");

            string rangeError = ValidatePosWipeRange(fromDate, toDate);
            if (rangeError != null)
                return ApiResponse<PosInvoiceWipePreview>.Fail(rangeError);

            DataTable dt = SelectPosInvoicesForWipe(fromDate, toDate, companyId);
            var preview = new PosInvoiceWipePreview();
            if (dt == null || dt.Rows.Count == 0)
                return ApiResponse<PosInvoiceWipePreview>.Ok(preview, "No POS invoices in range.");

            int posSales = (int)VoucherType.POSSalesInvoice;
            var samples = new List<string>();
            foreach (DataRow row in dt.Rows)
            {
                int typeId = Simulate.Integer32(row["InvoiceTypeID"]);
                decimal total = Simulate.Decimal(row["TotalInvoice"]);
                int invoiceNo = Simulate.Integer32(row["InvoiceNo"]);
                preview.Count++;
                preview.TotalAmount += total;
                if (typeId == posSales) preview.SalesCount++;
                else preview.ReturnCount++;
                if (samples.Count < 8)
                    samples.Add(FormatPosInvoiceNumberDisplay(invoiceNo));
            }
            if (dt.Rows.Count > 8)
            {
                for (int i = Math.Max(8, dt.Rows.Count - 3); i < dt.Rows.Count; i++)
                {
                    string label = FormatPosInvoiceNumberDisplay(Simulate.Integer32(dt.Rows[i]["InvoiceNo"]));
                    if (!samples.Contains(label))
                        samples.Add(label);
                }
            }
            preview.SampleInvoiceNos = string.Join(", ", samples);
            return ApiResponse<PosInvoiceWipePreview>.Ok(preview, "OK");
        }

        public ApiResponse<PosInvoiceWipeResult> ExecutePosInvoiceWipe(
            int companyId, int userId, DateTime fromDate, DateTime toDate, string confirmPhrase)
        {
            if (!new clsEmployee().IsEmployeeAdmin(userId, companyId))
                return ApiResponse<PosInvoiceWipeResult>.Fail("Only admin users can wipe POS invoices.");

            if (!string.Equals(Simulate.String(confirmPhrase).Trim(), PosInvoiceWipeConfirmPhrase, StringComparison.Ordinal))
                return ApiResponse<PosInvoiceWipeResult>.Fail("Confirmation phrase is incorrect.");

            string rangeError = ValidatePosWipeRange(fromDate, toDate);
            if (rangeError != null)
                return ApiResponse<PosInvoiceWipeResult>.Fail(rangeError);

            clsSQL clsSQL = new clsSQL();
            SqlConnection con = new SqlConnection(clsSQL.CreateDataBaseConnectionString(companyId));
            con.Open();
            SqlTransaction trn = con.BeginTransaction();
            try
            {
                DataTable dt = SelectPosInvoicesForWipe(fromDate, toDate, companyId, trn);
                var result = new PosInvoiceWipeResult();
                if (dt == null || dt.Rows.Count == 0)
                {
                    trn.Commit();
                    return ApiResponse<PosInvoiceWipeResult>.Ok(result, "No POS invoices in range.");
                }

                clsInvoiceDetails clsInvoiceDetails = new clsInvoiceDetails();
                var stockDetails = new List<DBInvoiceDetails>();
                var cardPay = new clsCardPaymentTransaction();

                foreach (DataRow row in dt.Rows)
                {
                    string guid = Simulate.String(row["Guid"]);
                    if (string.IsNullOrWhiteSpace(guid))
                    {
                        trn.Rollback();
                        return ApiResponse<PosInvoiceWipeResult>.Fail("Invoice guid missing.");
                    }

                    DataTable dtDetails = clsInvoiceDetails.SelectInvoiceDetailsByHeaderGuid(
                        guid, "00000000-0000-0000-0000-000000000000", companyId, trn);
                    stockDetails.AddRange(MapInvoiceDetailsFromTable(dtDetails));

                    cardPay.ClearInvoiceLink(Simulate.Guid(guid), companyId, trn);

                    if (!DeleteInvoiceDetailsByHeaderGuid(guid, companyId, trn))
                    {
                        trn.Rollback();
                        return ApiResponse<PosInvoiceWipeResult>.Fail(
                            "Failed deleting POS invoice " + FormatPosInvoiceNumberDisplay(Simulate.Integer32(row["InvoiceNo"])) + ".");
                    }
                    result.DeletedCount++;
                }

                RefreshStockBalanceForDetails(stockDetails, companyId, trn);
                trn.Commit();
                return ApiResponse<PosInvoiceWipeResult>.Ok(result, "POS invoices wiped successfully.");
            }
            catch (Exception ex)
            {
                try { trn.Rollback(); } catch { }
                return ApiResponse<PosInvoiceWipeResult>.Fail("Wipe failed: " + ex.Message);
            }
            finally
            {
                con.Close();
            }
        }

        public ApiResponse<PosInvoiceWipeGuidList> ListPosInvoiceWipeGuids(
            int companyId, int userId, DateTime fromDate, DateTime toDate)
        {
            if (!new clsEmployee().IsEmployeeAdmin(userId, companyId))
                return ApiResponse<PosInvoiceWipeGuidList>.Fail("Only admin users can wipe POS invoices.");

            string rangeError = ValidatePosWipeRange(fromDate, toDate);
            if (rangeError != null)
                return ApiResponse<PosInvoiceWipeGuidList>.Fail(rangeError);

            DataTable dt = SelectPosInvoicesForWipe(fromDate, toDate, companyId);
            var list = new PosInvoiceWipeGuidList();
            if (dt == null || dt.Rows.Count == 0)
                return ApiResponse<PosInvoiceWipeGuidList>.Ok(list, "No POS invoices in range.");

            foreach (DataRow row in dt.Rows)
            {
                string guid = Simulate.String(row["Guid"]);
                if (!string.IsNullOrWhiteSpace(guid))
                    list.Guids.Add(guid);
            }
            return ApiResponse<PosInvoiceWipeGuidList>.Ok(list, "OK");
        }

        public ApiResponse<PosInvoiceWipeResult> WipeOnePosInvoice(
            int companyId, int userId, string invoiceGuid, string confirmPhrase)
        {
            if (!new clsEmployee().IsEmployeeAdmin(userId, companyId))
                return ApiResponse<PosInvoiceWipeResult>.Fail("Only admin users can wipe POS invoices.");

            if (!string.Equals(Simulate.String(confirmPhrase).Trim(), PosInvoiceWipeConfirmPhrase, StringComparison.Ordinal))
                return ApiResponse<PosInvoiceWipeResult>.Fail("Confirmation phrase is incorrect.");

            string guid = Simulate.String(invoiceGuid);
            if (string.IsNullOrWhiteSpace(guid) || guid == "00000000-0000-0000-0000-000000000000")
                return ApiResponse<PosInvoiceWipeResult>.Fail("Invoice guid is required.");

            try
            {
                return WipePosInvoicesBatch(
                    companyId, userId, new List<string> { guid }, confirmPhrase, skipAuth: true);
            }
            catch (Exception ex)
            {
                return ApiResponse<PosInvoiceWipeResult>.Fail("Wipe failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Deletes many POS invoices on one open connection/transaction.
        /// Used by the background wipe job so production does not open a new connection per invoice.
        /// </summary>
        public ApiResponse<PosInvoiceWipeResult> WipePosInvoicesBatch(
            int companyId,
            int userId,
            IList<string> invoiceGuids,
            string confirmPhrase,
            bool skipAuth = false)
        {
            if (!skipAuth)
            {
                if (!new clsEmployee().IsEmployeeAdmin(userId, companyId))
                    return ApiResponse<PosInvoiceWipeResult>.Fail("Only admin users can wipe POS invoices.");

                if (!string.Equals(Simulate.String(confirmPhrase).Trim(), PosInvoiceWipeConfirmPhrase, StringComparison.Ordinal))
                    return ApiResponse<PosInvoiceWipeResult>.Fail("Confirmation phrase is incorrect.");
            }

            if (invoiceGuids == null || invoiceGuids.Count == 0)
                return ApiResponse<PosInvoiceWipeResult>.Ok(new PosInvoiceWipeResult { DeletedCount = 0 }, "No invoices.");

            clsSQL clsSQL = new clsSQL();
            string conString = clsSQL.CreateDataBaseConnectionString(companyId);
            if (string.IsNullOrWhiteSpace(conString))
                return ApiResponse<PosInvoiceWipeResult>.Fail("Database connection string is empty for this company.");

            var result = new PosInvoiceWipeResult();
            var stockDetails = new List<DBInvoiceDetails>();
            var cardPay = new clsCardPaymentTransaction();
            clsInvoiceDetails clsInvoiceDetails = new clsInvoiceDetails();

            SqlConnection con = new SqlConnection(conString);
            con.Open();
            SqlTransaction trn = con.BeginTransaction();
            try
            {
                foreach (string rawGuid in invoiceGuids)
                {
                    string guid = Simulate.String(rawGuid);
                    if (string.IsNullOrWhiteSpace(guid) || guid == "00000000-0000-0000-0000-000000000000")
                        continue;

                    DataTable dt = SelectInvoiceHeaderByGuid(
                        guid,
                        Simulate.StringToDate("1900-01-01"),
                        Simulate.StringToDate("2300-01-01"),
                        0, 0, 0, companyId, trn);
                    if (dt == null || dt.Rows.Count == 0)
                        continue;

                    int typeId = Simulate.Integer32(dt.Rows[0]["InvoiceTypeID"]);
                    if (typeId != (int)VoucherType.POSSalesInvoice &&
                        typeId != (int)VoucherType.POSSalesInvoicereturn)
                    {
                        trn.Rollback();
                        return ApiResponse<PosInvoiceWipeResult>.Fail(
                            "Only POS invoices can be wiped (" +
                            FormatPosInvoiceNumberDisplay(Simulate.Integer32(dt.Rows[0]["InvoiceNo"])) + ").");
                    }

                    DataTable dtDetails = clsInvoiceDetails.SelectInvoiceDetailsByHeaderGuid(
                        guid, "00000000-0000-0000-0000-000000000000", companyId, trn);
                    stockDetails.AddRange(MapInvoiceDetailsFromTable(dtDetails));

                    cardPay.ClearInvoiceLink(Simulate.Guid(guid), companyId, trn);

                    if (!DeleteInvoiceDetailsByHeaderGuid(guid, companyId, trn))
                    {
                        trn.Rollback();
                        return ApiResponse<PosInvoiceWipeResult>.Fail(
                            "Failed deleting POS invoice " +
                            FormatPosInvoiceNumberDisplay(Simulate.Integer32(dt.Rows[0]["InvoiceNo"])) + ".");
                    }

                    result.DeletedCount++;
                }

                try
                {
                    RefreshStockBalanceForDetails(stockDetails, companyId, trn);
                }
                catch
                {
                    // Invoice rows are already deleted in this transaction; stock snapshot can be rebuilt later.
                }

                trn.Commit();
                return ApiResponse<PosInvoiceWipeResult>.Ok(result, "OK");
            }
            catch (Exception ex)
            {
                try { trn.Rollback(); } catch { }
                return ApiResponse<PosInvoiceWipeResult>.Fail("Wipe batch failed: " + ex.Message);
            }
            finally
            {
                try { con.Close(); } catch { }
                try { con.Dispose(); } catch { }
            }
        }


    }

    public class PosInvoiceWipePreview
    {
        public int Count { get; set; }
        public int SalesCount { get; set; }
        public int ReturnCount { get; set; }
        public decimal TotalAmount { get; set; }
        public string SampleInvoiceNos { get; set; } = "";
    }

    public class PosInvoiceWipeResult
    {
        public int DeletedCount { get; set; }
    }

    public class PosInvoiceWipeGuidList
    {
        public List<string> Guids { get; set; } = new List<string>();
    }

    public class DBInvoiceHeader
    {


        public Guid? Guid { get; set; }
        public int InvoiceNo { get; set; }
        public DateTime InvoiceDate { get; set; }
        public int PaymentMethodID { get; set; }
        public int BranchID { get; set; }
        public string Note { get; set; }
        public int BusinessPartnerID { get; set; }
        public int StoreID { get; set; }
        public int InvoiceTypeID { get; set; }
        public bool IsCounted { get; set; }
        public Guid JVGuid { get; set; }
        public decimal TotalTax { get; set; }
        public decimal HeaderDiscount { get; set; }
        public decimal TotalDiscount { get; set; }
        public decimal TotalInvoice { get; set; }
        public decimal PackingAmount { get; set; }
        public decimal RoundingDiscount { get; set; }

        public string RefNo { get; set; }
        public Guid RelatedInvoiceGuid { get; set; }
        public int CashID { get; set; }
        public int BankID { get; set; }
        public int tableID { get; set; }
        public int status { get; set; }
      


        public Guid POSDayGuid { get; set; }
        public Guid POSSessionGuid { get; set; }
        public int CompanyID { get; set; }
        public int AccountID { get; set; }
        public int CreationUserID { get; set; }
        public DateTime CreationDate { get; set; }
        public int? ModificationUserID { get; set; }
        public DateTime? ModificationDate { get; set; }
        public int CurrencyID { get; set; }
        public decimal CurrencyRate { get; set; }
        public decimal CurrencyBaseAmount { get; set; }
        /// <summary>Optional POS client UUID for idempotent offline-queue sync.</summary>
        public Guid? ClientRequestId { get; set; }
        
    }
}
