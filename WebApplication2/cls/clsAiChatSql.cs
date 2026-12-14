using System;
using System.Text;

namespace WebApplication2.cls
{
    /// <summary>
    /// SQL query templates built from clsAiChatSchema.
    /// All AI chat financial queries should go through here.
    /// Definitions follow the home dashboard KPIs (clsDashboardWidgets): sales = InvoiceTypeID 3/10,
    /// purchases = 2/22, only ISNULL(IsCounted, 1) = 1 invoices, balances = SUM(Debit - Credit) on
    /// the active tbl_AccountSetting account. Company databases can host several companies, so every
    /// template also filters on @CompanyId.
    /// </summary>
    public static class clsAiChatSql
    {
        private static string T(string key) => clsAiChatSchema.T(key);
        private static string C(string table, string col) => clsAiChatSchema.C(table, col);
        private static string Q(string table, string col, string alias) => clsAiChatSchema.Qualify(table, col, alias);

        private static string Company(string tableKey, string alias = null) =>
            $"{Q(tableKey, "CompanyId", alias)} = @CompanyId";

        private static string Counted(string alias = null) =>
            $"ISNULL({(string.IsNullOrWhiteSpace(alias) ? "" : alias + ".")}IsCounted, 1) = 1";

        private static string SalesTypes => clsAiChatSchema.DocTypes.InClause(clsAiChatSchema.DocTypes.Sales);
        private static string PurchaseTypes => clsAiChatSchema.DocTypes.InClause(clsAiChatSchema.DocTypes.Purchases);

        /// <summary>Counted sales (or purchase) invoices of the current company.</summary>
        private static string InvoiceScope(string alias, string types) =>
            $"{Company("InvoiceHeader", alias)} AND {Q("InvoiceHeader", "TypeId", alias)} IN ({types}) AND {Counted(alias)}";

        /// <summary>Active GL account(s) mapped to an account role, newest mapping first.</summary>
        private static string RoleAccountIds(int accountRefId, bool latestOnly) =>
            $@"SELECT {(latestOnly ? "TOP 1 " : "")}{C("AccountSetting", "AccountId")}
               FROM {T("AccountSetting")}
               WHERE {C("AccountSetting", "AccountRefId")} = {accountRefId}
                 AND {C("AccountSetting", "AccountId")} > 0
                 AND {C("AccountSetting", "Active")} = 1
                 AND {Company("AccountSetting")}
               {(latestOnly ? "ORDER BY CreationDate DESC" : "")}";

        private static string DebitMinusCredit(string alias) =>
            $"ISNULL(SUM(ISNULL({alias}.{C("JvDetail", "Debit")}, 0) - ISNULL({alias}.{C("JvDetail", "Credit")}, 0)), 0)";

        // ── Master data counts ──────────────────────────────────────────────

        public static string CountInactiveCustomers(int type = 1) =>
            $"SELECT COUNT(*) AS Total FROM {T("BusinessPartner")} WHERE {Company("BusinessPartner")} AND {C("BusinessPartner", "Active")} = 0 AND {C("BusinessPartner", "Type")} = {type}";

        public static string CountBusinessPartners(bool activeOnly = true, int? type = null)
        {
            var sb = new StringBuilder($"SELECT COUNT(*) AS Total FROM {T("BusinessPartner")} WHERE {Company("BusinessPartner")}");
            if (activeOnly)
                sb.Append($" AND {C("BusinessPartner", "Active")} = 1");
            if (type.HasValue)
                sb.Append($" AND {C("BusinessPartner", "Type")} = {type.Value}");
            return sb.ToString();
        }

        public static string CountTable(string tableKey) =>
            $"SELECT COUNT(*) AS Total FROM {T(tableKey)} WHERE {Company(tableKey)}";

        public static string CountActiveItems() =>
            $"SELECT COUNT(*) AS Total FROM {T("Items")} WHERE {Company("Items")} AND ISNULL(IsActive, 1) = 1";

        // ── Invoice / sales ─────────────────────────────────────────────────

        public static string SumSalesTotal(string extraWhere = null) =>
            SumInvoiceTotalByTypes(clsAiChatSchema.DocTypes.Sales, extraWhere);

        public static string SumPurchaseTotal(string extraWhere = null) =>
            SumInvoiceTotalByTypes(clsAiChatSchema.DocTypes.Purchases, extraWhere);

        public static string SumInvoiceTotalByTypes(int[] typeIds, string extraWhere = null)
        {
            const string h = "H";
            string totalCol = Q("InvoiceHeader", "TotalInvoice", h);
            var sb = new StringBuilder(
                $"SELECT ISNULL(SUM({totalCol}), 0) AS Total FROM {T("InvoiceHeader")} {h} WHERE {InvoiceScope(h, clsAiChatSchema.DocTypes.InClause(typeIds))}");
            if (!string.IsNullOrWhiteSpace(extraWhere))
                sb.Append(" AND ").Append(QualifyInvoiceFilter(extraWhere, h));
            return sb.ToString();
        }

        /// <summary>Counted sales invoices (sales + POS), optionally filtered (e.g. FilterPendingInvoices).</summary>
        public static string CountInvoices(string extraWhere = null)
        {
            const string h = "H";
            var sb = new StringBuilder($"SELECT COUNT(*) AS Total FROM {T("InvoiceHeader")} {h} WHERE {InvoiceScope(h, SalesTypes)}");
            if (!string.IsNullOrWhiteSpace(extraWhere))
                sb.Append(" AND ").Append(QualifyInvoiceFilter(extraWhere, h));
            return sb.ToString();
        }

        private static string QualifyInvoiceFilter(string filter, string alias) =>
            filter.Replace("InvoiceDate", Q("InvoiceHeader", "Date", alias))
                  .Replace("Status", Q("InvoiceHeader", "Status", alias));

        public static string TopCustomersBySales(int top = 5) =>
            $@"SELECT TOP {top} ISNULL(BP.{C("BusinessPartner", "NameEn")}, N'-') AS Name,
                      ISNULL(SUM(I.{C("InvoiceHeader", "TotalInvoice")}), 0) AS Total
               FROM {T("InvoiceHeader")} I
               INNER JOIN {T("BusinessPartner")} BP ON BP.{C("BusinessPartner", "Pk")} = I.{C("InvoiceHeader", "PartnerId")}
               WHERE {InvoiceScope("I", SalesTypes)}
               GROUP BY BP.{C("BusinessPartner", "NameEn")}
               ORDER BY Total DESC";

        public static string TopVendorsByPurchases(int top = 5) =>
            $@"SELECT TOP {top} ISNULL(BP.{C("BusinessPartner", "NameEn")}, N'-') AS Name,
                      ISNULL(SUM(I.{C("InvoiceHeader", "TotalInvoice")}), 0) AS Total
               FROM {T("InvoiceHeader")} I
               INNER JOIN {T("BusinessPartner")} BP ON BP.{C("BusinessPartner", "Pk")} = I.{C("InvoiceHeader", "PartnerId")}
               WHERE {InvoiceScope("I", PurchaseTypes)}
               GROUP BY BP.{C("BusinessPartner", "NameEn")}
               ORDER BY Total DESC";

        public static string RecentInvoices(int top = 5) =>
            $@"SELECT TOP {top}
                      CAST(H.{C("InvoiceHeader", "Number")} AS nvarchar(50)) + ISNULL(N' — ' + NULLIF(BP.{C("BusinessPartner", "NameEn")}, N''), N'') AS Name,
                      H.{C("InvoiceHeader", "TotalInvoice")} AS Total,
                      H.{C("InvoiceHeader", "Date")} AS DateValue
               FROM {T("InvoiceHeader")} H
               LEFT JOIN {T("BusinessPartner")} BP ON BP.{C("BusinessPartner", "Pk")} = H.{C("InvoiceHeader", "PartnerId")}
               WHERE {InvoiceScope("H", SalesTypes)}
               ORDER BY H.{C("InvoiceHeader", "Date")} DESC";

        public static string MonthlySalesTrend(int months = 6) =>
            $@"SELECT TOP {months} FORMAT(H.{C("InvoiceHeader", "Date")}, 'yyyy-MM') AS Name,
                      ISNULL(SUM(H.{C("InvoiceHeader", "TotalInvoice")}), 0) AS Total
               FROM {T("InvoiceHeader")} H
               WHERE {InvoiceScope("H", SalesTypes)}
               GROUP BY FORMAT(H.{C("InvoiceHeader", "Date")}, 'yyyy-MM')
               ORDER BY Name DESC";

        public static string SalesVsPurchases() =>
            $@"SELECT
                ISNULL((SELECT SUM(H.{C("InvoiceHeader", "TotalInvoice")}) FROM {T("InvoiceHeader")} H
                        WHERE {InvoiceScope("H", SalesTypes)}), 0) AS Sales,
                ISNULL((SELECT SUM(H.{C("InvoiceHeader", "TotalInvoice")}) FROM {T("InvoiceHeader")} H
                        WHERE {InvoiceScope("H", PurchaseTypes)}), 0) AS Purchases";

        public static string TopItemsByQty(int top = 5) =>
            $@"SELECT TOP {top} ISNULL(I.{C("Items", "NameEn")}, N'-') AS Name, ISNULL(SUM(D.{C("InvoiceDetail", "Qty")}), 0) AS Total
               FROM {T("InvoiceDetail")} D
               INNER JOIN {T("InvoiceHeader")} H ON H.{C("InvoiceHeader", "Pk")} = D.{C("InvoiceDetail", "HeaderFk")}
               LEFT JOIN {T("Items")} I ON I.{C("Items", "Pk")} = D.{C("InvoiceDetail", "ItemGuid")}
               WHERE {InvoiceScope("H", SalesTypes)}
               GROUP BY I.{C("Items", "NameEn")}
               ORDER BY Total DESC";

        public static string AvgInvoiceAmount() =>
            $@"SELECT ISNULL(AVG(H.{C("InvoiceHeader", "TotalInvoice")}), 0) AS Total
               FROM {T("InvoiceHeader")} H
               WHERE {InvoiceScope("H", SalesTypes)} AND H.{C("InvoiceHeader", "TotalInvoice")} > 0";

        // ── Journal / GL balances (source of truth) ─────────────────────────

        public static string TotalDebit() =>
            $"SELECT ISNULL(SUM({C("JvDetail", "Debit")}), 0) AS Total FROM {T("JvDetail")} WHERE {Company("JvDetail")}";

        public static string TotalCredit() =>
            $"SELECT ISNULL(SUM({C("JvDetail", "Credit")}), 0) AS Total FROM {T("JvDetail")} WHERE {Company("JvDetail")}";

        public static string CountJournalVouchers() =>
            $"SELECT COUNT(*) AS Total FROM {T("JvHeader")} WHERE {Company("JvHeader")}";

        public static string GlAccountBalanceSimple() =>
            $@"SELECT {DebitMinusCredit("d")} AS Balance
               FROM {T("JvDetail")} d
               WHERE d.{C("JvDetail", "AccountId")} = @AccountId
                 AND {Company("JvDetail", "d")}";

        /// <summary>Balance of one customer/vendor/bank/cash drawer on its role account (SubAccountID).</summary>
        public static string PartnerSubLedgerBalance(int accountRefId)
        {
            const string d = "d";
            return $@"SELECT {DebitMinusCredit(d)} AS Balance
                      FROM {T("JvDetail")} {d}
                      WHERE {d}.{C("JvDetail", "AccountId")} IN ({RoleAccountIds(accountRefId, latestOnly: false)})
                        AND {d}.{C("JvDetail", "SubAccountId")} = @PartnerId
                        AND {Company("JvDetail", d)}";
        }

        /// <summary>Total balance (debit − credit) of all active accounts mapped to a role (cash, banks, AR…).</summary>
        public static string RoleAccountBalance(int accountRefId)
        {
            const string d = "d";
            return $@"SELECT {DebitMinusCredit(d)} AS Balance
                      FROM {T("JvDetail")} {d}
                      WHERE {d}.{C("JvDetail", "AccountId")} IN ({RoleAccountIds(accountRefId, latestOnly: false)})
                        AND {Company("JvDetail", d)}";
        }

        public static string CashAndBankBalance()
        {
            const string d = "d";
            return $@"SELECT {DebitMinusCredit(d)} AS Balance
                      FROM {T("JvDetail")} {d}
                      WHERE ({d}.{C("JvDetail", "AccountId")} IN ({RoleAccountIds(clsAiChatSchema.AccountRefs.Cash, latestOnly: false)})
                          OR {d}.{C("JvDetail", "AccountId")} IN ({RoleAccountIds(clsAiChatSchema.AccountRefs.Banks, latestOnly: false)}))
                        AND {Company("JvDetail", d)}";
        }

        /// <summary>Accounts payable shown as a positive amount owed (credit − debit).</summary>
        public static string PayableBalance()
        {
            const string d = "d";
            return $@"SELECT ISNULL(SUM(ISNULL({d}.{C("JvDetail", "Credit")}, 0) - ISNULL({d}.{C("JvDetail", "Debit")}, 0)), 0) AS Balance
                      FROM {T("JvDetail")} {d}
                      WHERE {d}.{C("JvDetail", "AccountId")} IN ({RoleAccountIds(clsAiChatSchema.AccountRefs.Vendor, latestOnly: true)})
                        AND {Company("JvDetail", d)}";
        }

        /// <summary>Open (unsettled) customer items due today or earlier — same rule as the "Open AR Items" KPI.</summary>
        public static string OpenReceivableBalance()
        {
            const string d = "d";
            return $@"SELECT ISNULL(SUM(CASE WHEN q.Amount > 0 THEN q.Amount ELSE 0 END), 0) AS Total
                      FROM (
                          SELECT {d}.{C("JvDetail", "Total")} - ISNULL(r.Reconciled, 0) AS Amount
                          FROM {T("JvDetail")} {d}
                          LEFT JOIN (
                              SELECT {C("Reconciliation", "JvDetailFk")} AS JvDetailGuid, SUM({C("Reconciliation", "Amount")}) AS Reconciled
                              FROM {T("Reconciliation")}
                              WHERE {Company("Reconciliation")}
                              GROUP BY {C("Reconciliation", "JvDetailFk")}
                          ) r ON r.JvDetailGuid = {d}.{C("JvDetail", "Pk")}
                          WHERE {Company("JvDetail", d)}
                            AND {d}.{C("JvDetail", "DueDate")} <= GETDATE()
                            AND {d}.{C("JvDetail", "SubAccountId")} > 0
                            AND {d}.{C("JvDetail", "AccountId")} IN ({RoleAccountIds(clsAiChatSchema.AccountRefs.Customer, latestOnly: true)})
                      ) q";
        }

        public static string TotalReconciledAmount() =>
            $"SELECT ISNULL(SUM({C("Reconciliation", "Amount")}), 0) AS Total FROM {T("Reconciliation")} WHERE {Company("Reconciliation")}";

        // ── Financing / loans ───────────────────────────────────────────────

        public static string CountFinancingDocuments() =>
            $"SELECT COUNT(*) AS Total FROM {T("FinancingHeader")} WHERE {Company("FinancingHeader")}";

        public static string SumFinancingTotal() =>
            $"SELECT ISNULL(SUM({C("FinancingHeader", "TotalAmount")}), 0) AS Total FROM {T("FinancingHeader")} WHERE {Company("FinancingHeader")}";

        public static string RecentFinancing(int top = 5) =>
            $@"SELECT TOP {top} {C("FinancingHeader", "Number")} AS Name,
                      {C("FinancingHeader", "TotalAmount")} AS Total,
                      {C("FinancingHeader", "Date")} AS DateValue
               FROM {T("FinancingHeader")}
               WHERE {Company("FinancingHeader")}
               ORDER BY {C("FinancingHeader", "Date")} DESC";

        public static string CountFinancingInstallments() =>
            $"SELECT COUNT(*) AS Total FROM {T("FinancingDetail")} WHERE {Company("FinancingDetail")}";

        // ── Cash vouchers ───────────────────────────────────────────────────

        public static string CountCashVouchers() =>
            $"SELECT COUNT(*) AS Total FROM {T("CashVoucherHeader")} WHERE {Company("CashVoucherHeader")}";

        // ── Master data search ──────────────────────────────────────────────

        public static string LoadAccountById() =>
            $@"SELECT {C("Accounts", "Pk")} AS ID, {C("Accounts", "Number")} AS AccountNumber,
                      {C("Accounts", "NameAr")} AS AName, {C("Accounts", "NameEn")} AS EName,
                      {C("Accounts", "NatureId")} AS AccountNatureID
               FROM {T("Accounts")} WHERE {C("Accounts", "Pk")} = @Id";

        public static string LoadPartnerById() =>
            $@"SELECT {C("BusinessPartner", "Pk")} AS ID, {C("BusinessPartner", "NameEn")} AS EName,
                      {C("BusinessPartner", "NameAr")} AS AName, {C("BusinessPartner", "Tel")} AS Tel,
                      {C("BusinessPartner", "Email")} AS Email, {C("BusinessPartner", "Type")} AS Type,
                      {C("BusinessPartner", "CommercialName")} AS CommercialName
               FROM {T("BusinessPartner")} WHERE {C("BusinessPartner", "Pk")} = @Id AND {C("BusinessPartner", "Active")} = 1";

        // ── Date filters (helpers) ──────────────────────────────────────────

        public const string FilterThisMonth = "YEAR(InvoiceDate) = YEAR(GETDATE()) AND MONTH(InvoiceDate) = MONTH(GETDATE())";
        public const string FilterToday = "CAST(InvoiceDate AS date) = CAST(GETDATE() AS date)";
        public const string FilterPendingInvoices = "ISNULL(Status, 0) = 0";

        public static string FilterThisMonthOn(string dateColumn) =>
            $"YEAR({dateColumn}) = YEAR(GETDATE()) AND MONTH({dateColumn}) = MONTH(GETDATE())";

        public static string FilterTodayOn(string dateColumn) =>
            $"CAST({dateColumn} AS date) = CAST(GETDATE() AS date)";
    }
}
