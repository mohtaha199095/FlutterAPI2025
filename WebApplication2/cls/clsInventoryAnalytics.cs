using Microsoft.Data.SqlClient;
using System;
using System.Data;

namespace WebApplication2.cls
{
    public class clsInventoryAnalytics
    {
        public DataTable SelectSerialTrackingReport(Guid ItemGuid, int InvoiceType, string SerialNumber,
            DateTime date1, DateTime date2, int CompanyID)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@ItemGuid", SqlDbType.UniqueIdentifier) { Value = ItemGuid },
                new SqlParameter("@InvoiceType", SqlDbType.Int) { Value = InvoiceType },
                new SqlParameter("@SerialNumber", SqlDbType.NVarChar, 200) { Value = SerialNumber ?? "" },
                new SqlParameter("@date1", SqlDbType.DateTime) { Value = date1 },
                new SqlParameter("@date2", SqlDbType.DateTime) { Value = date2 },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT
                    s.SerialNumber,
                    i.AName AS ItemsAName,
                    i.EName AS ItemsEName,
                    lt.LotNumber,
                    lt.ExpiryDate,
                    h.InvoiceNo,
                    CAST(h.InvoiceDate AS DATE) AS InvoiceDate,
                    jvt.AName AS JournalVoucherTypesAName,
                    b.AName AS BranchAName,
                    st.AName AS StoreAName,
                    bp.AName AS BusinessPartnerAName,
                    CASE WHEN s.Status = 1 THEN N'Active' ELSE N'Inactive' END AS SerialStatus
                  FROM tbl_InvoiceDetailsLotsSerialNumber s
                  INNER JOIN tbl_InvoiceDetailsLotsTracking lt ON lt.Guid = s.LotGuid
                  INNER JOIN tbl_InvoiceHeader h ON h.Guid = s.InvoiceGuid
                  INNER JOIN tbl_InvoiceDetails d ON d.Guid = s.InvoiceDetailsGuid
                  INNER JOIN tbl_Items i ON i.Guid = s.ItemGuid
                  LEFT JOIN tbl_JournalVoucherTypes jvt ON jvt.id = h.InvoiceTypeID
                  LEFT JOIN tbl_Branch b ON b.ID = h.BranchID
                  LEFT JOIN tbl_Store st ON st.ID = h.StoreID
                  LEFT JOIN tbl_BusinessPartner bp ON bp.ID = h.BusinessPartnerID
                  WHERE (s.CompanyID = @CompanyID OR @CompanyID = 0)
                    AND (s.ItemGuid = @ItemGuid OR @ItemGuid = '00000000-0000-0000-0000-000000000000')
                    AND (h.InvoiceTypeID = @InvoiceType OR @InvoiceType = 0)
                    AND (@SerialNumber = '' OR s.SerialNumber LIKE '%' + @SerialNumber + '%')
                    AND h.InvoiceDate BETWEEN @date1 AND @date2
                  ORDER BY h.InvoiceDate DESC, s.SerialNumber",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectExpiryLotsReport(Guid ItemGuid, int InvoiceType, string LotNumber,
            int DaysAhead, DateTime date1, DateTime date2, int CompanyID)
        {
            if (DaysAhead <= 0) DaysAhead = 90;
            SqlParameter[] prm =
            {
                new SqlParameter("@ItemGuid", SqlDbType.UniqueIdentifier) { Value = ItemGuid },
                new SqlParameter("@InvoiceType", SqlDbType.Int) { Value = InvoiceType },
                new SqlParameter("@LotNumber", SqlDbType.NVarChar, 200) { Value = LotNumber ?? "" },
                new SqlParameter("@DaysAhead", SqlDbType.Int) { Value = DaysAhead },
                new SqlParameter("@date1", SqlDbType.DateTime) { Value = date1 },
                new SqlParameter("@date2", SqlDbType.DateTime) { Value = date2 },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT
                    i.AName AS ItemsAName,
                    i.EName AS ItemsEName,
                    lt.LotNumber,
                    lt.ExpiryDate,
                    DATEDIFF(DAY, CAST(GETDATE() AS DATE), CAST(lt.ExpiryDate AS DATE)) AS DaysToExpiry,
                    lt.QTY * jvt.QTYFactor AS QTY,
                    st.AName AS StoreAName,
                    b.AName AS BranchAName,
                    h.InvoiceNo,
                    CAST(h.InvoiceDate AS DATE) AS InvoiceDate,
                    jvt.AName AS JournalVoucherTypesAName,
                    bp.AName AS BusinessPartnerAName
                  FROM tbl_InvoiceDetailsLotsTracking lt
                  INNER JOIN tbl_InvoiceHeader h ON h.Guid = lt.InvoiceGuid
                  INNER JOIN tbl_InvoiceDetails d ON d.Guid = lt.InvoiceDetailsGuid
                  INNER JOIN tbl_Items i ON i.Guid = lt.ItemGuid
                  LEFT JOIN tbl_JournalVoucherTypes jvt ON jvt.id = h.InvoiceTypeID
                  LEFT JOIN tbl_Branch b ON b.ID = h.BranchID
                  LEFT JOIN tbl_Store st ON st.ID = h.StoreID
                  LEFT JOIN tbl_BusinessPartner bp ON bp.ID = h.BusinessPartnerID
                  WHERE (lt.CompanyID = @CompanyID OR @CompanyID = 0)
                    AND lt.ExpiryDate IS NOT NULL
                    AND CAST(lt.ExpiryDate AS DATE) > '1900-01-02'
                    AND (lt.ItemGuid = @ItemGuid OR @ItemGuid = '00000000-0000-0000-0000-000000000000')
                    AND (h.InvoiceTypeID = @InvoiceType OR @InvoiceType = 0)
                    AND (@LotNumber = '' OR lt.LotNumber LIKE '%' + @LotNumber + '%')
                    AND h.InvoiceDate BETWEEN @date1 AND @date2
                    AND DATEDIFF(DAY, CAST(GETDATE() AS DATE), CAST(lt.ExpiryDate AS DATE)) <= @DaysAhead
                  ORDER BY lt.ExpiryDate ASC, lt.LotNumber",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectInvoiceTaxSummaryReport(int InvoiceType, int BranchID, int BusinessPartnerID,
            DateTime date1, DateTime date2, int CompanyID)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@InvoiceType", SqlDbType.Int) { Value = InvoiceType },
                new SqlParameter("@BranchID", SqlDbType.Int) { Value = BranchID },
                new SqlParameter("@BusinessPartnerID", SqlDbType.Int) { Value = BusinessPartnerID },
                new SqlParameter("@date1", SqlDbType.DateTime) { Value = date1 },
                new SqlParameter("@date2", SqlDbType.DateTime) { Value = date2 },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT
                    h.InvoiceNo,
                    CAST(h.InvoiceDate AS DATE) AS InvoiceDate,
                    jvt.AName AS JournalVoucherTypesAName,
                    bp.AName AS BusinessPartnerAName,
                    b.AName AS BranchAName,
                    SUM(d.TaxAmount) AS TaxAmount,
                    SUM(d.SpecialTaxAmount) AS SpecialTaxAmount,
                    SUM(d.TaxAmount + d.SpecialTaxAmount) AS TotalLineTax,
                    MAX(h.HeaderDiscount) AS HeaderDiscount,
                    MAX(h.TotalDiscount) AS TotalDiscount,
                    MAX(h.TotalTax) AS HeaderTotalTax,
                    MAX(h.TotalInvoice) AS TotalInvoice
                  FROM tbl_InvoiceHeader h
                  INNER JOIN tbl_InvoiceDetails d ON d.HeaderGuid = h.Guid
                  LEFT JOIN tbl_JournalVoucherTypes jvt ON jvt.id = h.InvoiceTypeID
                  LEFT JOIN tbl_BusinessPartner bp ON bp.ID = h.BusinessPartnerID
                  LEFT JOIN tbl_Branch b ON b.ID = h.BranchID
                  WHERE (h.CompanyID = @CompanyID OR @CompanyID = 0)
                    AND h.IsCounted = 1
                    AND (h.InvoiceTypeID = @InvoiceType OR @InvoiceType = 0)
                    AND (h.BranchID = @BranchID OR @BranchID = 0)
                    AND (h.BusinessPartnerID = @BusinessPartnerID OR @BusinessPartnerID = 0)
                    AND h.InvoiceDate BETWEEN @date1 AND @date2
                  GROUP BY h.Guid, h.InvoiceNo, h.InvoiceDate, jvt.AName, bp.AName, b.AName
                  ORDER BY h.InvoiceDate DESC, h.InvoiceNo",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectInventoryOperationsSummary(int CompanyID)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT
                    (SELECT COUNT(*) FROM tbl_Items WHERE CompanyID = @CompanyID AND IsActive = 1) AS ActiveItems,
                    (SELECT COUNT(*) FROM tbl_InvoiceDetailsLotsSerialNumber WHERE CompanyID = @CompanyID) AS TrackedSerials,
                    (SELECT COUNT(*) FROM tbl_InvoiceDetailsLotsTracking lt
                       WHERE lt.CompanyID = @CompanyID
                         AND lt.ExpiryDate IS NOT NULL
                         AND CAST(lt.ExpiryDate AS DATE) > '1900-01-02'
                         AND DATEDIFF(DAY, CAST(GETDATE() AS DATE), CAST(lt.ExpiryDate AS DATE)) BETWEEN 0 AND 30) AS ExpiringLots30,
                    (SELECT COUNT(*) FROM tbl_InvoiceDetailsLotsTracking lt
                       WHERE lt.CompanyID = @CompanyID
                         AND lt.ExpiryDate IS NOT NULL
                         AND CAST(lt.ExpiryDate AS DATE) > '1900-01-02'
                         AND DATEDIFF(DAY, CAST(GETDATE() AS DATE), CAST(lt.ExpiryDate AS DATE)) < 0) AS ExpiredLots,
                    ISNULL((SELECT SUM(d.TotalQTY * jvt.QTYFactor)
                       FROM tbl_InvoiceDetails d
                       INNER JOIN tbl_JournalVoucherTypes jvt ON jvt.id = d.InvoiceTypeID
                       WHERE d.CompanyID = @CompanyID AND d.IsCounted = 1), 0) AS NetStockQty,
                    (SELECT COUNT(*) FROM tbl_InvoiceDetailsLotsTracking WHERE CompanyID = @CompanyID) AS TotalLotRecords",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectInventoryOperationsPeriodSummary(int CompanyID, DateTime date1, DateTime date2)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                new SqlParameter("@date1", SqlDbType.DateTime) { Value = date1 },
                new SqlParameter("@date2", SqlDbType.DateTime) { Value = date2 },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT
                    ISNULL(SUM(CASE WHEN jvt.QTYFactor > 0 THEN d.TotalQTY * jvt.QTYFactor ELSE 0 END), 0) AS InQty,
                    ISNULL(SUM(CASE WHEN jvt.QTYFactor < 0 THEN ABS(d.TotalQTY * jvt.QTYFactor) ELSE 0 END), 0) AS OutQty,
                    ISNULL(SUM(d.TotalQTY * jvt.QTYFactor), 0) AS NetMovement,
                    COUNT(DISTINCT h.Guid) AS InvoiceCount
                  FROM tbl_InvoiceDetails d
                  INNER JOIN tbl_InvoiceHeader h ON h.Guid = d.HeaderGuid
                  INNER JOIN tbl_JournalVoucherTypes jvt ON jvt.id = d.InvoiceTypeID
                  WHERE d.CompanyID = @CompanyID
                    AND d.IsCounted = 1
                    AND h.InvoiceDate BETWEEN @date1 AND @date2",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectInventoryMovementTrend(int CompanyID, DateTime date1, DateTime date2)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                new SqlParameter("@date1", SqlDbType.DateTime) { Value = date1 },
                new SqlParameter("@date2", SqlDbType.DateTime) { Value = date2 },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT
                    CASE
                      WHEN DATEDIFF(DAY, @date1, @date2) <= 31 THEN FORMAT(h.InvoiceDate, 'yyyy-MM-dd')
                      ELSE FORMAT(h.InvoiceDate, 'yyyy-MM')
                    END AS Month,
                    SUM(CASE WHEN jvt.QTYFactor > 0 THEN d.TotalQTY * jvt.QTYFactor ELSE 0 END) AS InQty,
                    SUM(CASE WHEN jvt.QTYFactor < 0 THEN ABS(d.TotalQTY * jvt.QTYFactor) ELSE 0 END) AS OutQty
                  FROM tbl_InvoiceDetails d
                  INNER JOIN tbl_InvoiceHeader h ON h.Guid = d.HeaderGuid
                  INNER JOIN tbl_JournalVoucherTypes jvt ON jvt.id = d.InvoiceTypeID
                  WHERE d.CompanyID = @CompanyID
                    AND d.IsCounted = 1
                    AND h.InvoiceDate BETWEEN @date1 AND @date2
                  GROUP BY CASE
                      WHEN DATEDIFF(DAY, @date1, @date2) <= 31 THEN FORMAT(h.InvoiceDate, 'yyyy-MM-dd')
                      ELSE FORMAT(h.InvoiceDate, 'yyyy-MM')
                    END
                  ORDER BY Month",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectInventoryTopItemsByMovement(int CompanyID, int TopN, DateTime date1, DateTime date2)
        {
            if (TopN <= 0) TopN = 10;
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                new SqlParameter("@TopN", SqlDbType.Int) { Value = TopN },
                new SqlParameter("@date1", SqlDbType.DateTime) { Value = date1 },
                new SqlParameter("@date2", SqlDbType.DateTime) { Value = date2 },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT TOP (@TopN)
                    i.AName AS Name,
                    i.EName,
                    SUM(ABS(d.TotalQTY * jvt.QTYFactor)) AS Total,
                    SUM(d.TotalQTY * jvt.QTYFactor) AS NetQty
                  FROM tbl_InvoiceDetails d
                  INNER JOIN tbl_InvoiceHeader h ON h.Guid = d.HeaderGuid
                  INNER JOIN tbl_JournalVoucherTypes jvt ON jvt.id = d.InvoiceTypeID
                  INNER JOIN tbl_Items i ON i.Guid = d.ItemGuid
                  WHERE d.CompanyID = @CompanyID
                    AND d.IsCounted = 1
                    AND h.InvoiceDate BETWEEN @date1 AND @date2
                  GROUP BY i.Guid, i.AName, i.EName
                  ORDER BY Total DESC",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectInventoryUpcomingExpiry(int CompanyID, int TopN)
        {
            if (TopN <= 0) TopN = 10;
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                new SqlParameter("@TopN", SqlDbType.Int) { Value = TopN },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT TOP (@TopN)
                    i.AName AS Name,
                    i.EName,
                    lt.LotNumber,
                    lt.ExpiryDate,
                    DATEDIFF(DAY, CAST(GETDATE() AS DATE), CAST(lt.ExpiryDate AS DATE)) AS DaysToExpiry,
                    lt.QTY AS Total
                  FROM tbl_InvoiceDetailsLotsTracking lt
                  INNER JOIN tbl_Items i ON i.Guid = lt.ItemGuid
                  WHERE lt.CompanyID = @CompanyID
                    AND lt.ExpiryDate IS NOT NULL
                    AND CAST(lt.ExpiryDate AS DATE) > '1900-01-02'
                    AND DATEDIFF(DAY, CAST(GETDATE() AS DATE), CAST(lt.ExpiryDate AS DATE)) >= 0
                  ORDER BY lt.ExpiryDate ASC",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectInvoiceAnalyticsSummary(int CompanyID, DateTime date1, DateTime date2)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                new SqlParameter("@date1", SqlDbType.DateTime) { Value = date1 },
                new SqlParameter("@date2", SqlDbType.DateTime) { Value = date2 },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT
                    ISNULL(SUM(CASE WHEN h.InvoiceTypeID IN (3, 10, 19)
                      THEN h.TotalInvoice ELSE 0 END), 0) AS SalesMTD,
                    ISNULL(SUM(CASE WHEN h.InvoiceTypeID IN (2, 22, 8)
                      THEN h.TotalInvoice ELSE 0 END), 0) AS PurchaseMTD,
                    ISNULL(SUM(CASE WHEN h.InvoiceTypeID IN (3, 10, 19)
                      THEN 1 ELSE 0 END), 0) AS SalesCountMTD,
                    ISNULL(SUM(CASE WHEN h.InvoiceTypeID IN (2, 22, 8)
                      THEN 1 ELSE 0 END), 0) AS PurchaseCountMTD,
                    ISNULL(SUM(ISNULL(h.TotalTax, 0)), 0) AS TaxMTD,
                    ISNULL(SUM(ISNULL(h.TotalDiscount, 0)), 0) AS DiscountMTD
                  FROM tbl_InvoiceHeader h
                  WHERE h.CompanyID = @CompanyID
                    AND h.IsCounted = 1
                    AND h.InvoiceDate BETWEEN @date1 AND @date2",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectInvoiceAnalyticsMonthlyTrend(int CompanyID, DateTime date1, DateTime date2)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                new SqlParameter("@date1", SqlDbType.DateTime) { Value = date1 },
                new SqlParameter("@date2", SqlDbType.DateTime) { Value = date2 },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT
                    CASE
                      WHEN DATEDIFF(DAY, @date1, @date2) <= 31 THEN FORMAT(h.InvoiceDate, 'yyyy-MM-dd')
                      ELSE FORMAT(h.InvoiceDate, 'yyyy-MM')
                    END AS Month,
                    SUM(CASE WHEN h.InvoiceTypeID IN (3, 10, 19) THEN h.TotalInvoice ELSE 0 END) AS Sales,
                    SUM(CASE WHEN h.InvoiceTypeID IN (2, 22, 8) THEN h.TotalInvoice ELSE 0 END) AS Purchases
                  FROM tbl_InvoiceHeader h
                  WHERE h.CompanyID = @CompanyID
                    AND h.IsCounted = 1
                    AND h.InvoiceDate BETWEEN @date1 AND @date2
                  GROUP BY CASE
                      WHEN DATEDIFF(DAY, @date1, @date2) <= 31 THEN FORMAT(h.InvoiceDate, 'yyyy-MM-dd')
                      ELSE FORMAT(h.InvoiceDate, 'yyyy-MM')
                    END
                  ORDER BY Month",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectInvoiceAnalyticsTaxBreakdown(int CompanyID, DateTime date1, DateTime date2)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                new SqlParameter("@date1", SqlDbType.DateTime) { Value = date1 },
                new SqlParameter("@date2", SqlDbType.DateTime) { Value = date2 },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT
                    SUM(d.TaxAmount) AS RegularTax,
                    SUM(d.SpecialTaxAmount) AS SpecialTax,
                    SUM(d.TaxAmount + d.SpecialTaxAmount) AS TotalTax
                  FROM tbl_InvoiceDetails d
                  INNER JOIN tbl_InvoiceHeader h ON h.Guid = d.HeaderGuid
                  WHERE d.CompanyID = @CompanyID
                    AND h.IsCounted = 1
                    AND h.InvoiceDate BETWEEN @date1 AND @date2",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectInvoiceAnalyticsPaymentMix(int CompanyID, DateTime date1, DateTime date2)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                new SqlParameter("@date1", SqlDbType.DateTime) { Value = date1 },
                new SqlParameter("@date2", SqlDbType.DateTime) { Value = date2 },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT
                    CASE WHEN ISNULL(pm.AName, '') = '' THEN N'Unknown' ELSE pm.AName END AS Name,
                    COUNT(*) AS Total,
                    ISNULL(SUM(h.TotalInvoice), 0) AS Value
                  FROM tbl_InvoiceHeader h
                  LEFT JOIN tbl_PaymentMethod pm ON pm.ID = h.PaymentMethodID
                  WHERE h.CompanyID = @CompanyID
                    AND h.IsCounted = 1
                    AND h.InvoiceDate BETWEEN @date1 AND @date2
                  GROUP BY CASE WHEN ISNULL(pm.AName, '') = '' THEN N'Unknown' ELSE pm.AName END
                  ORDER BY Value DESC",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectInvoiceAnalyticsRecentInvoices(int CompanyID, int TopN, DateTime date1, DateTime date2)
        {
            if (TopN <= 0) TopN = 8;
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                new SqlParameter("@TopN", SqlDbType.Int) { Value = TopN },
                new SqlParameter("@date1", SqlDbType.DateTime) { Value = date1 },
                new SqlParameter("@date2", SqlDbType.DateTime) { Value = date2 },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT TOP (@TopN)
                    h.InvoiceNo,
                    CAST(h.InvoiceDate AS DATE) AS InvoiceDate,
                    jvt.AName AS InvoiceTypeName,
                    bp.AName AS BusinessPartnerAName,
                    h.TotalInvoice,
                    h.TotalTax,
                    h.TotalDiscount
                  FROM tbl_InvoiceHeader h
                  LEFT JOIN tbl_JournalVoucherTypes jvt ON jvt.id = h.InvoiceTypeID
                  LEFT JOIN tbl_BusinessPartner bp ON bp.ID = h.BusinessPartnerID
                  WHERE h.CompanyID = @CompanyID
                    AND h.IsCounted = 1
                    AND h.InvoiceDate BETWEEN @date1 AND @date2
                  ORDER BY h.InvoiceDate DESC, h.InvoiceNo DESC",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        // ============================================================
        // Inventory Valuation & Health
        // On-hand qty is the source of truth: SUM(TotalQTY * QTYFactor) over
        // counted lines (matching the costing/operations basis). Stock value
        // uses the item's current weighted-average cost (tbl_Items.AVGCostPerUnit).
        // All queries are optionally scoped to a single store (@StoreID = 0 => all).
        // ============================================================

        public DataTable SelectInventoryValuationSummary(int CompanyID, int StoreID)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                new SqlParameter("@StoreID", SqlDbType.Int) { Value = StoreID },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"WITH OnHand AS (
                    SELECT i.Guid,
                           ISNULL(i.AVGCostPerUnit, 0) AS AvgCost,
                           ISNULL(SUM(d.TotalQTY * jvt.QTYFactor), 0) AS OnHandQty,
                           MAX(CASE WHEN jvt.QTYFactor < 0 THEN h.InvoiceDate END) AS LastOutDate
                    FROM tbl_Items i
                    LEFT JOIN tbl_InvoiceDetails d
                           ON d.ItemGuid = i.Guid AND d.IsCounted = 1
                          AND (@StoreID = 0 OR d.StoreID = @StoreID)
                          AND (d.CompanyID = @CompanyID OR @CompanyID = 0)
                    LEFT JOIN tbl_InvoiceHeader h ON h.Guid = d.HeaderGuid
                    LEFT JOIN tbl_JournalVoucherTypes jvt ON jvt.id = d.InvoiceTypeID
                    WHERE (i.CompanyID = @CompanyID OR @CompanyID = 0)
                    GROUP BY i.Guid, i.AVGCostPerUnit
                  )
                  SELECT
                    ISNULL(SUM(CASE WHEN OnHandQty > 0 THEN OnHandQty * AvgCost ELSE 0 END), 0) AS TotalInventoryValue,
                    ISNULL(SUM(OnHandQty), 0) AS TotalOnHandQty,
                    SUM(CASE WHEN OnHandQty > 0 THEN 1 ELSE 0 END) AS ItemsInStock,
                    SUM(CASE WHEN OnHandQty < 0 THEN 1 ELSE 0 END) AS NegativeStockItems,
                    SUM(CASE WHEN OnHandQty = 0 THEN 1 ELSE 0 END) AS ZeroStockItems,
                    SUM(CASE WHEN OnHandQty > 0
                              AND (LastOutDate IS NULL
                                   OR DATEDIFF(DAY, LastOutDate, GETDATE()) >= 90)
                             THEN 1 ELSE 0 END) AS DeadStockItems
                  FROM OnHand",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectInventoryValueByStore(int CompanyID)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT
                    CASE WHEN ISNULL(st.AName, '') = '' THEN N'Unassigned' ELSE st.AName END AS Name,
                    ISNULL(SUM(d.TotalQTY * jvt.QTYFactor * ISNULL(i.AVGCostPerUnit, 0)), 0) AS Value
                  FROM tbl_InvoiceDetails d
                  INNER JOIN tbl_JournalVoucherTypes jvt ON jvt.id = d.InvoiceTypeID
                  INNER JOIN tbl_Items i ON i.Guid = d.ItemGuid
                  LEFT JOIN tbl_Store st ON st.ID = d.StoreID
                  WHERE (d.CompanyID = @CompanyID OR @CompanyID = 0)
                    AND d.IsCounted = 1
                  GROUP BY CASE WHEN ISNULL(st.AName, '') = '' THEN N'Unassigned' ELSE st.AName END
                  HAVING SUM(d.TotalQTY * jvt.QTYFactor * ISNULL(i.AVGCostPerUnit, 0)) > 0
                  ORDER BY Value DESC",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectTopItemsByValue(int CompanyID, int TopN, int StoreID)
        {
            if (TopN <= 0) TopN = 10;
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                new SqlParameter("@TopN", SqlDbType.Int) { Value = TopN },
                new SqlParameter("@StoreID", SqlDbType.Int) { Value = StoreID },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT TOP (@TopN)
                    i.AName AS Name,
                    i.EName,
                    ISNULL(SUM(d.TotalQTY * jvt.QTYFactor), 0) AS Total,
                    ISNULL(SUM(d.TotalQTY * jvt.QTYFactor), 0) * ISNULL(i.AVGCostPerUnit, 0) AS Value
                  FROM tbl_Items i
                  LEFT JOIN tbl_InvoiceDetails d
                         ON d.ItemGuid = i.Guid AND d.IsCounted = 1
                        AND (@StoreID = 0 OR d.StoreID = @StoreID)
                        AND (d.CompanyID = @CompanyID OR @CompanyID = 0)
                  LEFT JOIN tbl_JournalVoucherTypes jvt ON jvt.id = d.InvoiceTypeID
                  WHERE (i.CompanyID = @CompanyID OR @CompanyID = 0)
                  GROUP BY i.Guid, i.AName, i.EName, i.AVGCostPerUnit
                  HAVING ISNULL(SUM(d.TotalQTY * jvt.QTYFactor), 0) * ISNULL(i.AVGCostPerUnit, 0) > 0
                  ORDER BY Value DESC",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectInventoryTurnover(int CompanyID, DateTime date1, DateTime date2, int StoreID)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                new SqlParameter("@StoreID", SqlDbType.Int) { Value = StoreID },
                new SqlParameter("@date1", SqlDbType.DateTime) { Value = date1 },
                new SqlParameter("@date2", SqlDbType.DateTime) { Value = date2 },
            };
            clsSQL clsSQL = new clsSQL();
            // COGS = cost of stock that left in the period (outbound lines valued at the
            // cost recorded on the line). Current inventory value is used as a proxy for
            // average inventory; the Flutter layer derives turnover ratio and days on hand.
            return clsSQL.ExecuteQueryStatement(
                @"SELECT
                    ISNULL((SELECT SUM(d.TotalQTY * ABS(jvt.QTYFactor) * ISNULL(d.AVGCostPerUnit, 0))
                            FROM tbl_InvoiceDetails d
                            INNER JOIN tbl_InvoiceHeader h ON h.Guid = d.HeaderGuid
                            INNER JOIN tbl_JournalVoucherTypes jvt ON jvt.id = d.InvoiceTypeID
                            WHERE d.IsCounted = 1 AND jvt.QTYFactor < 0
                              AND (d.CompanyID = @CompanyID OR @CompanyID = 0)
                              AND (@StoreID = 0 OR d.StoreID = @StoreID)
                              AND h.InvoiceDate BETWEEN @date1 AND @date2), 0) AS Cogs,
                    ISNULL((SELECT SUM(CASE WHEN q.OnHandQty > 0 THEN q.OnHandQty * q.AvgCost ELSE 0 END)
                            FROM (
                              SELECT ISNULL(i.AVGCostPerUnit, 0) AS AvgCost,
                                     ISNULL(SUM(d.TotalQTY * jvt.QTYFactor), 0) AS OnHandQty
                              FROM tbl_Items i
                              LEFT JOIN tbl_InvoiceDetails d
                                     ON d.ItemGuid = i.Guid AND d.IsCounted = 1
                                    AND (@StoreID = 0 OR d.StoreID = @StoreID)
                                    AND (d.CompanyID = @CompanyID OR @CompanyID = 0)
                              LEFT JOIN tbl_JournalVoucherTypes jvt ON jvt.id = d.InvoiceTypeID
                              WHERE (i.CompanyID = @CompanyID OR @CompanyID = 0)
                              GROUP BY i.Guid, i.AVGCostPerUnit
                            ) q), 0) AS InventoryValue,
                    DATEDIFF(DAY, @date1, @date2) AS PeriodDays",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectStockValuationReport(int CompanyID, int StoreID, Guid ItemGuid)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                new SqlParameter("@StoreID", SqlDbType.Int) { Value = StoreID },
                new SqlParameter("@ItemGuid", SqlDbType.UniqueIdentifier) { Value = ItemGuid },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT
                    i.AName AS ItemName,
                    i.EName AS ItemNameEn,
                    ISNULL(SUM(d.TotalQTY * jvt.QTYFactor), 0) AS OnHandQty,
                    ISNULL(i.AVGCostPerUnit, 0) AS AvgCost,
                    CAST(ISNULL(SUM(d.TotalQTY * jvt.QTYFactor), 0) * ISNULL(i.AVGCostPerUnit, 0) AS DECIMAL(18,2)) AS StockValue
                  FROM tbl_Items i
                  LEFT JOIN tbl_InvoiceDetails d
                         ON d.ItemGuid = i.Guid AND d.IsCounted = 1
                        AND (@StoreID = 0 OR d.StoreID = @StoreID)
                        AND (d.CompanyID = @CompanyID OR @CompanyID = 0)
                  LEFT JOIN tbl_JournalVoucherTypes jvt ON jvt.id = d.InvoiceTypeID
                  WHERE (i.CompanyID = @CompanyID OR @CompanyID = 0)
                    AND (@ItemGuid = '00000000-0000-0000-0000-000000000000' OR i.Guid = @ItemGuid)
                  GROUP BY i.Guid, i.AName, i.EName, i.AVGCostPerUnit
                  HAVING ISNULL(SUM(d.TotalQTY * jvt.QTYFactor), 0) <> 0
                  ORDER BY StockValue DESC",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectSlowMovingItems(int CompanyID, int Days, int StoreID)
        {
            if (Days <= 0) Days = 90;
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                new SqlParameter("@StoreID", SqlDbType.Int) { Value = StoreID },
                new SqlParameter("@Days", SqlDbType.Int) { Value = Days },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"WITH OnHand AS (
                    SELECT d.ItemGuid, SUM(d.TotalQTY * jvt.QTYFactor) AS OnHandQty
                    FROM tbl_InvoiceDetails d
                    INNER JOIN tbl_JournalVoucherTypes jvt ON jvt.id = d.InvoiceTypeID
                    WHERE d.IsCounted = 1
                      AND (d.CompanyID = @CompanyID OR @CompanyID = 0)
                      AND (@StoreID = 0 OR d.StoreID = @StoreID)
                    GROUP BY d.ItemGuid
                  ),
                  LastOut AS (
                    SELECT d.ItemGuid, MAX(h.InvoiceDate) AS LastOutDate
                    FROM tbl_InvoiceDetails d
                    INNER JOIN tbl_InvoiceHeader h ON h.Guid = d.HeaderGuid
                    INNER JOIN tbl_JournalVoucherTypes jvt ON jvt.id = d.InvoiceTypeID
                    WHERE d.IsCounted = 1 AND jvt.QTYFactor < 0
                      AND (d.CompanyID = @CompanyID OR @CompanyID = 0)
                      AND (@StoreID = 0 OR d.StoreID = @StoreID)
                    GROUP BY d.ItemGuid
                  )
                  SELECT
                    i.AName AS ItemName,
                    i.EName AS ItemNameEn,
                    oh.OnHandQty,
                    ISNULL(i.AVGCostPerUnit, 0) AS AvgCost,
                    CAST(oh.OnHandQty * ISNULL(i.AVGCostPerUnit, 0) AS DECIMAL(18,2)) AS StockValue,
                    CAST(lo.LastOutDate AS DATE) AS LastSaleDate,
                    ISNULL(DATEDIFF(DAY, lo.LastOutDate, GETDATE()), 9999) AS DaysIdle
                  FROM OnHand oh
                  INNER JOIN tbl_Items i ON i.Guid = oh.ItemGuid
                  LEFT JOIN LastOut lo ON lo.ItemGuid = oh.ItemGuid
                  WHERE oh.OnHandQty > 0
                    AND (lo.LastOutDate IS NULL OR DATEDIFF(DAY, lo.LastOutDate, GETDATE()) >= @Days)
                  ORDER BY DaysIdle DESC, StockValue DESC",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public DataTable SelectReorderReport(int CompanyID, int StoreID)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                new SqlParameter("@StoreID", SqlDbType.Int) { Value = StoreID },
            };
            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(
                @"SELECT * FROM (
                    SELECT
                      i.AName AS ItemName,
                      i.EName AS ItemNameEn,
                      CASE WHEN ISNULL(st.AName, '') = '' THEN N'All Stores' ELSE st.AName END AS StoreName,
                      r.ReorderPointQty,
                      r.MinQty,
                      r.MaxQty,
                      r.SafetyStockQty,
                      r.ReorderQty AS SuggestedOrderQty,
                      ISNULL((SELECT SUM(d.TotalQTY * jvt.QTYFactor)
                              FROM tbl_InvoiceDetails d
                              INNER JOIN tbl_JournalVoucherTypes jvt ON jvt.id = d.InvoiceTypeID
                              WHERE d.IsCounted = 1 AND d.ItemGuid = i.Guid
                                AND (d.CompanyID = @CompanyID OR @CompanyID = 0)
                                AND (r.WarehouseID = 0 OR d.StoreID = r.WarehouseID)), 0) AS OnHandQty
                    FROM tbl_ItemReorder r
                    INNER JOIN tbl_Items i ON i.Guid = TRY_CONVERT(uniqueidentifier, r.ItemGuid)
                    LEFT JOIN tbl_Store st ON st.ID = r.WarehouseID
                    WHERE r.IsActive = 1
                      AND (r.CompanyID = @CompanyID OR @CompanyID = 0)
                      AND (@StoreID = 0 OR r.WarehouseID = @StoreID OR r.WarehouseID = 0)
                  ) q
                  WHERE q.OnHandQty <= q.ReorderPointQty
                  ORDER BY (q.ReorderPointQty - q.OnHandQty) DESC",
                clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        /// <summary>
        /// Same day/time window semantics as cash/invoice sales reports:
        /// calendar date on InvoiceDate, optional clock filter on CreationDate.
        /// </summary>
        private static TimeSpan? TryParseTimeOfDay(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            if (TimeSpan.TryParse(value.Trim(), out TimeSpan ts))
                return new TimeSpan(ts.Hours, ts.Minutes, 0);

            string[] parts = value.Trim().Split(':');
            if (parts.Length >= 2
                && int.TryParse(parts[0], out int hour)
                && int.TryParse(parts[1], out int minute)
                && hour >= 0 && hour <= 23
                && minute >= 0 && minute <= 59)
            {
                return new TimeSpan(hour, minute, 0);
            }

            return null;
        }

        private static void ResolveTimeFilter(string Time1, string Time2,
            out bool hasTimeFilter, out TimeSpan? timeFrom, out TimeSpan? timeTo)
        {
            timeFrom = TryParseTimeOfDay(Time1);
            timeTo = TryParseTimeOfDay(Time2);
            bool isFullDay = timeFrom.HasValue && timeTo.HasValue
                && timeFrom.Value.Hours == 0 && timeFrom.Value.Minutes == 0
                && timeTo.Value.Hours == 23 && timeTo.Value.Minutes == 59;
            hasTimeFilter = timeFrom.HasValue && timeTo.HasValue && !isFullDay;
            if (timeTo.HasValue)
                timeTo = new TimeSpan(timeTo.Value.Hours, timeTo.Value.Minutes, 59);
        }

        private static SqlParameter[] DateTimeFilterParams(DateTime date1, DateTime date2, string Time1, string Time2)
        {
            ResolveTimeFilter(Time1, Time2, out bool hasTimeFilter, out TimeSpan? timeFrom, out TimeSpan? timeTo);
            return new[]
            {
                new SqlParameter("@date1", SqlDbType.DateTime) { Value = date1 },
                new SqlParameter("@date2", SqlDbType.DateTime) { Value = date2 },
                new SqlParameter("@HasTimeFilter", SqlDbType.Bit) { Value = hasTimeFilter },
                new SqlParameter("@Time1", SqlDbType.Time) { Value = (object?)timeFrom ?? DBNull.Value },
                new SqlParameter("@Time2", SqlDbType.Time) { Value = (object?)timeTo ?? DBNull.Value },
            };
        }

        /// <summary>
        /// Date = cast(InvoiceDate as date). Optional time = CreationDate (POS clock).
        /// </summary>
        private static string DateRangeAndTimeFilterSql(string headerAlias)
        {
            return $@"
                    AND CAST({headerAlias}.InvoiceDate AS DATE) BETWEEN CAST(@date1 AS DATE) AND CAST(@date2 AS DATE)
                    AND (
                          @HasTimeFilter = 0
                          OR (
                                @Time1 <= @Time2
                                AND CAST(ISNULL({headerAlias}.CreationDate, {headerAlias}.InvoiceDate) AS TIME)
                                    BETWEEN @Time1 AND @Time2
                              )
                          OR (
                                @Time1 > @Time2
                                AND ISNULL({headerAlias}.CreationDate, {headerAlias}.InvoiceDate) >=
                                    DATEADD(SECOND, DATEDIFF(SECOND, 0, CAST(@Time1 AS DATETIME)),
                                            CAST(CAST(@date1 AS DATE) AS DATETIME))
                                AND ISNULL({headerAlias}.CreationDate, {headerAlias}.InvoiceDate) <=
                                    DATEADD(SECOND, DATEDIFF(SECOND, 0, CAST(@Time2 AS DATETIME)),
                                            CAST(CASE WHEN CAST(@date1 AS DATE) = CAST(@date2 AS DATE)
                                                      THEN DATEADD(DAY, 1, CAST(@date1 AS DATE))
                                                      ELSE CAST(@date2 AS DATE) END AS DATETIME))
                              )
                        )";
        }

        /// <summary>
        /// Warehouse sales by item or item category.
        /// GroupByMode: 0 = Item, 1 = Category.
        /// LayoutMode: 0 = Period total, 1 = Daily rows (SaleDate) for client pivot.
        /// InvoiceType 0 = sales/refund set (3, 10, 11, 19).
        /// </summary>
        public DataTable SelectSalesByItemOrGroup(
            int GroupByMode, int LayoutMode,
            int BranchID, int StoreID, int CategoryID, Guid ItemGuid, int InvoiceType,
            DateTime date1, DateTime date2, int CompanyID, string Time1 = "", string Time2 = "")
        {
            var prmList = new System.Collections.Generic.List<SqlParameter>
            {
                new SqlParameter("@BranchID", SqlDbType.Int) { Value = BranchID },
                new SqlParameter("@StoreID", SqlDbType.Int) { Value = StoreID },
                new SqlParameter("@CategoryID", SqlDbType.Int) { Value = CategoryID },
                new SqlParameter("@ItemGuid", SqlDbType.UniqueIdentifier) { Value = ItemGuid },
                new SqlParameter("@InvoiceType", SqlDbType.Int) { Value = InvoiceType },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
            };
            prmList.AddRange(DateTimeFilterParams(date1, date2, Time1, Time2));
            SqlParameter[] prm = prmList.ToArray();

            string salesTypeFilter = @"
                    AND (
                          (@InvoiceType <> 0 AND h.InvoiceTypeID = @InvoiceType)
                       OR (@InvoiceType = 0 AND h.InvoiceTypeID IN (3, 10, 11, 19))
                        )";

            string commonWhere = $@"
                  WHERE (h.CompanyID = @CompanyID OR @CompanyID = 0)
                    AND h.IsCounted = 1
                    {DateRangeAndTimeFilterSql("h")}
                    AND (h.BranchID = @BranchID OR @BranchID = 0)
                    AND (d.StoreID = @StoreID OR @StoreID = 0)
                    AND (ISNULL(i.CategoryID, 0) = @CategoryID OR @CategoryID = 0)
                    AND (@ItemGuid = '00000000-0000-0000-0000-000000000000' OR d.ItemGuid = @ItemGuid)
                    {salesTypeFilter}";

            string qtyExpr = "SUM(d.Qty * -1 * j.QTYFactor)";
            string salesExpr = "SUM(d.TotalLine * -1 * j.QTYFactor)";
            string avgExpr = $@"CASE WHEN {qtyExpr} = 0 THEN 0
                        ELSE CAST({salesExpr} / NULLIF({qtyExpr}, 0) AS DECIMAL(18,4)) END";

            string sql;
            if (GroupByMode == 1)
            {
                // By category
                if (LayoutMode == 1)
                {
                    sql = $@"
SELECT
  ISNULL(c.ID, 0) AS CategoryID,
  ISNULL(NULLIF(LTRIM(RTRIM(c.AName)), ''), ISNULL(c.EName, N'Uncategorized')) AS CategoryName,
  CAST(h.InvoiceDate AS DATE) AS SaleDate,
  {qtyExpr} AS Qty,
  {avgExpr} AS AvgPrice,
  {salesExpr} AS Sales
FROM tbl_InvoiceHeader h
INNER JOIN tbl_InvoiceDetails d ON d.HeaderGuid = h.Guid
LEFT JOIN tbl_Items i ON i.Guid = d.ItemGuid
LEFT JOIN tbl_ItemsCategory c ON c.ID = i.CategoryID
LEFT JOIN tbl_JournalVoucherTypes j ON j.ID = h.InvoiceTypeID
{commonWhere}
GROUP BY c.ID, c.AName, c.EName, CAST(h.InvoiceDate AS DATE)
HAVING {qtyExpr} <> 0 OR {salesExpr} <> 0
ORDER BY CategoryName, SaleDate";
                }
                else
                {
                    sql = $@"
SELECT
  ISNULL(c.ID, 0) AS CategoryID,
  ISNULL(NULLIF(LTRIM(RTRIM(c.AName)), ''), ISNULL(c.EName, N'Uncategorized')) AS CategoryName,
  {qtyExpr} AS Qty,
  {avgExpr} AS AvgPrice,
  {salesExpr} AS Sales
FROM tbl_InvoiceHeader h
INNER JOIN tbl_InvoiceDetails d ON d.HeaderGuid = h.Guid
LEFT JOIN tbl_Items i ON i.Guid = d.ItemGuid
LEFT JOIN tbl_ItemsCategory c ON c.ID = i.CategoryID
LEFT JOIN tbl_JournalVoucherTypes j ON j.ID = h.InvoiceTypeID
{commonWhere}
GROUP BY c.ID, c.AName, c.EName
HAVING {qtyExpr} <> 0 OR {salesExpr} <> 0
ORDER BY Sales DESC";
                }
            }
            else
            {
                // By item
                if (LayoutMode == 1)
                {
                    sql = $@"
SELECT
  CAST(d.ItemGuid AS NVARCHAR(50)) AS ItemGuid,
  ISNULL(i.Barcode, N'') AS Barcode,
  ISNULL(NULLIF(LTRIM(RTRIM(i.AName)), ''), ISNULL(i.EName, N'')) AS ItemName,
  ISNULL(c.ID, 0) AS CategoryID,
  ISNULL(NULLIF(LTRIM(RTRIM(c.AName)), ''), ISNULL(c.EName, N'Uncategorized')) AS CategoryName,
  CAST(h.InvoiceDate AS DATE) AS SaleDate,
  {qtyExpr} AS Qty,
  {avgExpr} AS AvgPrice,
  {salesExpr} AS Sales
FROM tbl_InvoiceHeader h
INNER JOIN tbl_InvoiceDetails d ON d.HeaderGuid = h.Guid
LEFT JOIN tbl_Items i ON i.Guid = d.ItemGuid
LEFT JOIN tbl_ItemsCategory c ON c.ID = i.CategoryID
LEFT JOIN tbl_JournalVoucherTypes j ON j.ID = h.InvoiceTypeID
{commonWhere}
GROUP BY d.ItemGuid, i.Barcode, i.AName, i.EName, c.ID, c.AName, c.EName, CAST(h.InvoiceDate AS DATE)
HAVING {qtyExpr} <> 0 OR {salesExpr} <> 0
ORDER BY ItemName, SaleDate";
                }
                else
                {
                    sql = $@"
SELECT
  CAST(d.ItemGuid AS NVARCHAR(50)) AS ItemGuid,
  ISNULL(i.Barcode, N'') AS Barcode,
  ISNULL(NULLIF(LTRIM(RTRIM(i.AName)), ''), ISNULL(i.EName, N'')) AS ItemName,
  ISNULL(c.ID, 0) AS CategoryID,
  ISNULL(NULLIF(LTRIM(RTRIM(c.AName)), ''), ISNULL(c.EName, N'Uncategorized')) AS CategoryName,
  {qtyExpr} AS Qty,
  {avgExpr} AS AvgPrice,
  {salesExpr} AS Sales
FROM tbl_InvoiceHeader h
INNER JOIN tbl_InvoiceDetails d ON d.HeaderGuid = h.Guid
LEFT JOIN tbl_Items i ON i.Guid = d.ItemGuid
LEFT JOIN tbl_ItemsCategory c ON c.ID = i.CategoryID
LEFT JOIN tbl_JournalVoucherTypes j ON j.ID = h.InvoiceTypeID
{commonWhere}
GROUP BY d.ItemGuid, i.Barcode, i.AName, i.EName, c.ID, c.AName, c.EName
HAVING {qtyExpr} <> 0 OR {salesExpr} <> 0
ORDER BY Sales DESC";
                }
            }

            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(sql, clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        /// <summary>
        /// Warehouse transfers as paired Good Issue (9) + Good Receipt (8) with RefNo = WHTRANSFER.
        /// </summary>
        public DataTable SelectWarehouseTransferSummary(
            int BranchID, int FromStoreID, int ToStoreID,
            DateTime date1, DateTime date2, int CompanyID, string Time1 = "", string Time2 = "")
        {
            var prmList = new System.Collections.Generic.List<SqlParameter>
            {
                new SqlParameter("@BranchID", SqlDbType.Int) { Value = BranchID },
                new SqlParameter("@FromStoreID", SqlDbType.Int) { Value = FromStoreID },
                new SqlParameter("@ToStoreID", SqlDbType.Int) { Value = ToStoreID },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
            };
            prmList.AddRange(DateTimeFilterParams(date1, date2, Time1, Time2));
            SqlParameter[] prm = prmList.ToArray();

            string sql = $@"
SELECT
  CAST(gi.InvoiceDate AS DATE) AS TransferDate,
  ISNULL(gi.InvoiceNo, N'') AS IssueNo,
  ISNULL(gr.InvoiceNo, N'') AS ReceiptNo,
  ISNULL(NULLIF(LTRIM(RTRIM(fs.AName)), ''), ISNULL(fs.EName, N'')) AS FromStore,
  ISNULL(NULLIF(LTRIM(RTRIM(ts.AName)), ''), ISNULL(ts.EName, N'')) AS ToStore,
  ISNULL(gi.Note, N'') AS Note,
  ISNULL((SELECT SUM(d.Qty) FROM tbl_InvoiceDetails d WHERE d.HeaderGuid = gi.Guid), 0) AS Qty,
  CAST(ISNULL(gi.TotalInvoice, 0) AS DECIMAL(18,2)) AS TransferValue,
  ISNULL(NULLIF(LTRIM(RTRIM(e.AName)), ''), ISNULL(e.EName, N'')) AS CreatedBy
FROM tbl_InvoiceHeader gi
INNER JOIN tbl_InvoiceHeader gr
  ON gr.RelatedInvoiceGuid = gi.Guid
 AND gr.RefNo = N'WHTRANSFER'
 AND gr.InvoiceTypeID = 8
LEFT JOIN tbl_Store fs ON fs.ID = gi.StoreID
LEFT JOIN tbl_Store ts ON ts.ID = gr.StoreID
LEFT JOIN tbl_employee e ON e.ID = gi.CreationUserID
WHERE gi.RefNo = N'WHTRANSFER'
  AND gi.InvoiceTypeID = 9
  AND gi.IsCounted = 1
  AND (gi.CompanyID = @CompanyID OR @CompanyID = 0)
  {DateRangeAndTimeFilterSql("gi")}
  AND (gi.BranchID = @BranchID OR @BranchID = 0)
  AND (gi.StoreID = @FromStoreID OR @FromStoreID = 0)
  AND (gr.StoreID = @ToStoreID OR @ToStoreID = 0)
ORDER BY gi.InvoiceDate DESC, gi.InvoiceNo DESC";

            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(sql, clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        /// <summary>
        /// Refunds / returns (Sales Refund=4, POS return=11).
        /// GroupByMode: 0 = Item, 1 = Cashier, 2 = Store.
        /// InvoiceType 0 = both refund types.
        /// </summary>
        public DataTable SelectRefundsReturnsReport(
            int GroupByMode, int BranchID, int StoreID, int CashierID,
            Guid ItemGuid, int InvoiceType,
            DateTime date1, DateTime date2, int CompanyID, string Time1 = "", string Time2 = "")
        {
            var prmList = new System.Collections.Generic.List<SqlParameter>
            {
                new SqlParameter("@BranchID", SqlDbType.Int) { Value = BranchID },
                new SqlParameter("@StoreID", SqlDbType.Int) { Value = StoreID },
                new SqlParameter("@CashierID", SqlDbType.Int) { Value = CashierID },
                new SqlParameter("@ItemGuid", SqlDbType.UniqueIdentifier) { Value = ItemGuid },
                new SqlParameter("@InvoiceType", SqlDbType.Int) { Value = InvoiceType },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
            };
            prmList.AddRange(DateTimeFilterParams(date1, date2, Time1, Time2));
            SqlParameter[] prm = prmList.ToArray();

            string typeFilter = @"
                    AND (
                          (@InvoiceType <> 0 AND h.InvoiceTypeID = @InvoiceType)
                       OR (@InvoiceType = 0 AND h.InvoiceTypeID IN (4, 11))
                        )";

            string commonWhere = $@"
                  WHERE (h.CompanyID = @CompanyID OR @CompanyID = 0)
                    AND h.IsCounted = 1
                    {DateRangeAndTimeFilterSql("h")}
                    AND (h.BranchID = @BranchID OR @BranchID = 0)
                    AND (d.StoreID = @StoreID OR @StoreID = 0)
                    AND (h.CreationUserID = @CashierID OR @CashierID = 0)
                    AND (@ItemGuid = '00000000-0000-0000-0000-000000000000' OR d.ItemGuid = @ItemGuid)
                    {typeFilter}";

            string qtyExpr = "SUM(ABS(d.Qty))";
            string amountExpr = "SUM(ABS(d.TotalLine))";
            string countExpr = "COUNT(DISTINCT h.Guid)";

            string sql;
            if (GroupByMode == 1)
            {
                sql = $@"
SELECT
  ISNULL(h.CreationUserID, 0) AS CashierID,
  ISNULL(NULLIF(LTRIM(RTRIM(e.AName)), ''), ISNULL(e.EName, N'User ' + CAST(ISNULL(h.CreationUserID,0) AS NVARCHAR(20)))) AS CashierName,
  {qtyExpr} AS RefundQty,
  CAST({amountExpr} AS DECIMAL(18,2)) AS RefundAmount,
  {countExpr} AS InvoiceCount
FROM tbl_InvoiceHeader h
INNER JOIN tbl_InvoiceDetails d ON d.HeaderGuid = h.Guid
LEFT JOIN tbl_employee e ON e.ID = h.CreationUserID
{commonWhere}
GROUP BY h.CreationUserID, e.AName, e.EName
HAVING {qtyExpr} <> 0 OR {amountExpr} <> 0
ORDER BY RefundAmount DESC";
            }
            else if (GroupByMode == 2)
            {
                sql = $@"
SELECT
  ISNULL(d.StoreID, 0) AS StoreID,
  ISNULL(NULLIF(LTRIM(RTRIM(st.AName)), ''), ISNULL(st.EName, N'')) AS StoreName,
  {qtyExpr} AS RefundQty,
  CAST({amountExpr} AS DECIMAL(18,2)) AS RefundAmount,
  {countExpr} AS InvoiceCount
FROM tbl_InvoiceHeader h
INNER JOIN tbl_InvoiceDetails d ON d.HeaderGuid = h.Guid
LEFT JOIN tbl_Store st ON st.ID = d.StoreID
{commonWhere}
GROUP BY d.StoreID, st.AName, st.EName
HAVING {qtyExpr} <> 0 OR {amountExpr} <> 0
ORDER BY RefundAmount DESC";
            }
            else
            {
                sql = $@"
SELECT
  CAST(d.ItemGuid AS NVARCHAR(50)) AS ItemGuid,
  ISNULL(i.Barcode, N'') AS Barcode,
  ISNULL(NULLIF(LTRIM(RTRIM(i.AName)), ''), ISNULL(i.EName, N'')) AS ItemName,
  ISNULL(NULLIF(LTRIM(RTRIM(c.AName)), ''), ISNULL(c.EName, N'Uncategorized')) AS CategoryName,
  {qtyExpr} AS RefundQty,
  CAST({amountExpr} AS DECIMAL(18,2)) AS RefundAmount,
  {countExpr} AS InvoiceCount
FROM tbl_InvoiceHeader h
INNER JOIN tbl_InvoiceDetails d ON d.HeaderGuid = h.Guid
LEFT JOIN tbl_Items i ON i.Guid = d.ItemGuid
LEFT JOIN tbl_ItemsCategory c ON c.ID = i.CategoryID
{commonWhere}
GROUP BY d.ItemGuid, i.Barcode, i.AName, i.EName, c.AName, c.EName
HAVING {qtyExpr} <> 0 OR {amountExpr} <> 0
ORDER BY RefundAmount DESC";
            }

            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(sql, clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        /// <summary>
        /// Gross margin = Sales - COGS (line AVGCostPerUnit, fallback item avg cost).
        /// GroupByMode: 0 = Item, 1 = Category.
        /// InvoiceType 0 = sales/refund set (3, 10, 11, 19).
        /// </summary>
        public DataTable SelectGrossMarginByItem(
            int GroupByMode, int BranchID, int StoreID, int CategoryID,
            Guid ItemGuid, int InvoiceType,
            DateTime date1, DateTime date2, int CompanyID, string Time1 = "", string Time2 = "")
        {
            var prmList = new System.Collections.Generic.List<SqlParameter>
            {
                new SqlParameter("@BranchID", SqlDbType.Int) { Value = BranchID },
                new SqlParameter("@StoreID", SqlDbType.Int) { Value = StoreID },
                new SqlParameter("@CategoryID", SqlDbType.Int) { Value = CategoryID },
                new SqlParameter("@ItemGuid", SqlDbType.UniqueIdentifier) { Value = ItemGuid },
                new SqlParameter("@InvoiceType", SqlDbType.Int) { Value = InvoiceType },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
            };
            prmList.AddRange(DateTimeFilterParams(date1, date2, Time1, Time2));
            SqlParameter[] prm = prmList.ToArray();

            string salesTypeFilter = @"
                    AND (
                          (@InvoiceType <> 0 AND h.InvoiceTypeID = @InvoiceType)
                       OR (@InvoiceType = 0 AND h.InvoiceTypeID IN (3, 10, 11, 19))
                        )";

            string commonWhere = $@"
                  WHERE (h.CompanyID = @CompanyID OR @CompanyID = 0)
                    AND h.IsCounted = 1
                    {DateRangeAndTimeFilterSql("h")}
                    AND (h.BranchID = @BranchID OR @BranchID = 0)
                    AND (d.StoreID = @StoreID OR @StoreID = 0)
                    AND (ISNULL(i.CategoryID, 0) = @CategoryID OR @CategoryID = 0)
                    AND (@ItemGuid = '00000000-0000-0000-0000-000000000000' OR d.ItemGuid = @ItemGuid)
                    {salesTypeFilter}";

            string qtyExpr = "SUM(d.Qty * -1 * j.QTYFactor)";
            string salesExpr = "SUM(d.TotalLine * -1 * j.QTYFactor)";
            string cogsExpr = @"SUM(d.Qty * -1 * j.QTYFactor * ISNULL(NULLIF(d.AVGCostPerUnit, 0), ISNULL(i.AVGCostPerUnit, 0)))";
            string marginExpr = $"({salesExpr}) - ({cogsExpr})";
            string marginPctExpr = $@"CASE WHEN {salesExpr} = 0 THEN 0
                        ELSE CAST((({salesExpr}) - ({cogsExpr})) * 100.0 / NULLIF({salesExpr}, 0) AS DECIMAL(18,2)) END";

            string sql;
            if (GroupByMode == 1)
            {
                sql = $@"
SELECT
  ISNULL(c.ID, 0) AS CategoryID,
  ISNULL(NULLIF(LTRIM(RTRIM(c.AName)), ''), ISNULL(c.EName, N'Uncategorized')) AS CategoryName,
  {qtyExpr} AS Qty,
  CAST({salesExpr} AS DECIMAL(18,2)) AS Sales,
  CAST({cogsExpr} AS DECIMAL(18,2)) AS COGS,
  CAST({marginExpr} AS DECIMAL(18,2)) AS GrossMargin,
  {marginPctExpr} AS MarginPct
FROM tbl_InvoiceHeader h
INNER JOIN tbl_InvoiceDetails d ON d.HeaderGuid = h.Guid
LEFT JOIN tbl_Items i ON i.Guid = d.ItemGuid
LEFT JOIN tbl_ItemsCategory c ON c.ID = i.CategoryID
LEFT JOIN tbl_JournalVoucherTypes j ON j.ID = h.InvoiceTypeID
{commonWhere}
GROUP BY c.ID, c.AName, c.EName
HAVING {qtyExpr} <> 0 OR {salesExpr} <> 0
ORDER BY GrossMargin DESC";
            }
            else
            {
                sql = $@"
SELECT
  CAST(d.ItemGuid AS NVARCHAR(50)) AS ItemGuid,
  ISNULL(i.Barcode, N'') AS Barcode,
  ISNULL(NULLIF(LTRIM(RTRIM(i.AName)), ''), ISNULL(i.EName, N'')) AS ItemName,
  ISNULL(NULLIF(LTRIM(RTRIM(c.AName)), ''), ISNULL(c.EName, N'Uncategorized')) AS CategoryName,
  {qtyExpr} AS Qty,
  CAST({salesExpr} AS DECIMAL(18,2)) AS Sales,
  CAST({cogsExpr} AS DECIMAL(18,2)) AS COGS,
  CAST({marginExpr} AS DECIMAL(18,2)) AS GrossMargin,
  {marginPctExpr} AS MarginPct
FROM tbl_InvoiceHeader h
INNER JOIN tbl_InvoiceDetails d ON d.HeaderGuid = h.Guid
LEFT JOIN tbl_Items i ON i.Guid = d.ItemGuid
LEFT JOIN tbl_ItemsCategory c ON c.ID = i.CategoryID
LEFT JOIN tbl_JournalVoucherTypes j ON j.ID = h.InvoiceTypeID
{commonWhere}
GROUP BY d.ItemGuid, i.Barcode, i.AName, i.EName, c.AName, c.EName
HAVING {qtyExpr} <> 0 OR {salesExpr} <> 0
ORDER BY GrossMargin DESC";
            }

            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(sql, clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }
    }
}
