using Microsoft.Data.SqlClient;
using System;
using System.Collections.Generic;
using System.Data;
using static WebApplication2.MainClasses.clsEnum;

namespace WebApplication2.cls
{
    public class CashDrawerPaymentTerminalLink
    {
        public int PaymentMethodID { get; set; }
        public string PaymentTerminalGuid { get; set; }
        public bool IsActive { get; set; } = true;
    }

    public class CashDrawerPaymentTerminalSaveRequest
    {
        public int CashDrawerID { get; set; }
        public List<CashDrawerPaymentTerminalLink> Links { get; set; }
        public int CompanyID { get; set; }
        public int UserID { get; set; }
    }

    /// <summary>tbl_CashDrawerPaymentTerminal — one or more active terminals per cash drawer + payment method.</summary>
    public class clsCashDrawerPaymentTerminal
    {
        public DataTable SelectCashDrawerPaymentTerminal(int CashDrawerID, int CompanyID)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@CashDrawerID", SqlDbType.Int) { Value = CashDrawerID },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
            };

            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(@"
SELECT l.Guid, l.CashDrawerID, l.PaymentMethodID,
       pm.AName AS PaymentMethodAName, pm.EName AS PaymentMethodEName,
       l.PaymentTerminalGuid, t.Code AS PaymentTerminalCode, t.AName AS PaymentTerminalAName, t.EName AS PaymentTerminalEName,
       t.ConnectionMode, t.IsActive AS PaymentTerminalIsActive,
       l.IsActive, l.CompanyID, l.CreationUserID, l.CreationDate, l.ModificationUserID, l.ModificationDate
FROM tbl_CashDrawerPaymentTerminal l
INNER JOIN tbl_PaymentMethod pm ON pm.ID = l.PaymentMethodID
INNER JOIN tbl_PaymentTerminal t ON t.Guid = l.PaymentTerminalGuid
WHERE l.CashDrawerID = @CashDrawerID
  AND l.IsActive = 1
  AND (l.CompanyID = @CompanyID OR @CompanyID = 0)
ORDER BY pm.AName, t.Code", clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        /// <summary>
        /// Replaces the drawer's active links with the active items in the request, in one transaction.
        /// Returns an empty string on success, otherwise the validation message.
        /// </summary>
        public string SaveCashDrawerPaymentTerminal(CashDrawerPaymentTerminalSaveRequest r)
        {
            if (r == null || r.CompanyID <= 0 || r.UserID <= 0) return "Please sign in again.";
            if (r.CashDrawerID <= 0) return "Please select cash drawer";

            var active = new List<(int PaymentMethodID, Guid TerminalGuid)>();
            foreach (var link in r.Links ?? new List<CashDrawerPaymentTerminalLink>())
            {
                if (link == null || !link.IsActive || string.IsNullOrWhiteSpace(link.PaymentTerminalGuid)) continue;
                if (!Guid.TryParse(link.PaymentTerminalGuid, out Guid terminalGuid)) return "Please select a valid terminal";
                if (!active.Contains((link.PaymentMethodID, terminalGuid)))
                    active.Add((link.PaymentMethodID, terminalGuid));
            }

            clsSQL clsSQL = new clsSQL();
            string con = clsSQL.CreateDataBaseConnectionString(r.CompanyID);

            using (SqlConnection connection = new SqlConnection(con))
            {
                connection.Open();
                using (SqlTransaction trn = connection.BeginTransaction())
                {
                    try
                    {
                        object drawerExists = clsSQL.ExecuteScalar(
                            "SELECT COUNT(*) FROM tbl_CashDrawer WHERE ID = @CashDrawerID",
                            new[] { new SqlParameter("@CashDrawerID", SqlDbType.Int) { Value = r.CashDrawerID } },
                            con, trn);
                        if (Simulate.Integer32(drawerExists) == 0)
                        {
                            trn.Rollback();
                            return "Cash drawer not found";
                        }

                        foreach (var item in active)
                        {
                            string error = ValidateLink(clsSQL, con, trn, item.PaymentMethodID, item.TerminalGuid);
                            if (error != "")
                            {
                                trn.Rollback();
                                return error;
                            }
                        }

                        clsSQL.ExecuteNonQueryStatement(@"
UPDATE tbl_CashDrawerPaymentTerminal
SET IsActive = 0, ModificationUserID = @UserID, ModificationDate = SYSUTCDATETIME()
WHERE CashDrawerID = @CashDrawerID AND IsActive = 1",
                            con,
                            new[]
                            {
                                new SqlParameter("@CashDrawerID", SqlDbType.Int) { Value = r.CashDrawerID },
                                new SqlParameter("@UserID", SqlDbType.Int) { Value = r.UserID },
                            },
                            trn);

                        foreach (var item in active)
                        {
                            SqlParameter[] prm =
                            {
                                new SqlParameter("@CashDrawerID", SqlDbType.Int) { Value = r.CashDrawerID },
                                new SqlParameter("@PaymentMethodID", SqlDbType.Int) { Value = item.PaymentMethodID },
                                new SqlParameter("@PaymentTerminalGuid", SqlDbType.UniqueIdentifier) { Value = item.TerminalGuid },
                                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = r.CompanyID },
                                new SqlParameter("@UserID", SqlDbType.Int) { Value = r.UserID },
                            };
                            clsSQL.ExecuteNonQueryStatement(@"
UPDATE TOP (1) tbl_CashDrawerPaymentTerminal
SET IsActive = 1, ModificationUserID = @UserID, ModificationDate = SYSUTCDATETIME()
WHERE CashDrawerID = @CashDrawerID AND PaymentMethodID = @PaymentMethodID AND PaymentTerminalGuid = @PaymentTerminalGuid;

IF @@ROWCOUNT = 0
    INSERT INTO tbl_CashDrawerPaymentTerminal
        (Guid, CashDrawerID, PaymentMethodID, PaymentTerminalGuid, IsActive, CompanyID, CreationUserID, CreationDate)
    VALUES
        (NEWID(), @CashDrawerID, @PaymentMethodID, @PaymentTerminalGuid, 1, @CompanyID, @UserID, SYSUTCDATETIME());",
                                con, prm, trn);
                        }

                        trn.Commit();
                        return "";
                    }
                    catch
                    {
                        trn.Rollback();
                        throw;
                    }
                }
            }
        }

        static string ValidateLink(clsSQL clsSQL, string con, SqlTransaction trn, int paymentMethodID, Guid terminalGuid)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@PaymentMethodID", SqlDbType.Int) { Value = paymentMethodID },
                new SqlParameter("@PaymentTerminalGuid", SqlDbType.UniqueIdentifier) { Value = terminalGuid },
            };
            DataTable dt = clsSQL.ExecuteQueryStatement(@"
SELECT
    (SELECT TOP 1 ISNULL(IntegrationType, 0) FROM tbl_PaymentMethod WHERE ID = @PaymentMethodID) AS IntegrationType,
    (SELECT TOP 1 CAST(IsActive AS INT) FROM tbl_PaymentTerminal WHERE Guid = @PaymentTerminalGuid) AS TerminalActive",
                con, prm, trn);

            if (dt == null || dt.Rows.Count == 0 || dt.Rows[0]["IntegrationType"] == DBNull.Value)
                return "Payment method not found";
            if (Simulate.Integer32(dt.Rows[0]["IntegrationType"]) != (int)PaymentIntegrationType.CardTerminal)
                return "Only payment methods set to Card terminal can be linked to a terminal";
            if (dt.Rows[0]["TerminalActive"] == DBNull.Value)
                return "Terminal not found";
            if (Simulate.Integer32(dt.Rows[0]["TerminalActive"]) != 1)
                return "Terminal is not active";
            return "";
        }
    }
}
