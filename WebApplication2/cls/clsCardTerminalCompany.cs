using Microsoft.Data.SqlClient;
using System;
using System.Collections.Generic;
using System.Data;

namespace WebApplication2.cls
{
    /// <summary>
    /// Main-database list of companies that use card terminals, so background workers
    /// only scan those company databases instead of every tenant.
    /// </summary>
    public static class clsCardTerminalCompany
    {
        static readonly object _schemaLock = new object();
        static bool _schemaReady;

        public static void EnsureSchema()
        {
            if (_schemaReady) return;
            lock (_schemaLock)
            {
                if (_schemaReady) return;
                clsSQL sql = new clsSQL();
                sql.ExecuteNonQueryStatement(@"
IF OBJECT_ID(N'dbo.tbl_CardTerminalCompany', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.tbl_CardTerminalCompany (
        [CompanyID]      INT          NOT NULL,
        [LastActivityAt] DATETIME2(3) NOT NULL CONSTRAINT [DF_tbl_CardTerminalCompany_LastActivityAt] DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_tbl_CardTerminalCompany] PRIMARY KEY CLUSTERED ([CompanyID])
    );
END", sql.MainDataBaseconString, null);
                _schemaReady = true;
            }
        }

        public static void Register(int companyId)
        {
            if (companyId <= 0) return;
            EnsureSchema();
            clsSQL sql = new clsSQL();
            sql.ExecuteNonQueryStatement(@"
UPDATE dbo.tbl_CardTerminalCompany SET LastActivityAt = SYSUTCDATETIME() WHERE CompanyID = @CompanyID;
IF @@ROWCOUNT = 0
    INSERT INTO dbo.tbl_CardTerminalCompany (CompanyID, LastActivityAt) VALUES (@CompanyID, SYSUTCDATETIME());",
                sql.MainDataBaseconString,
                new[] { new SqlParameter("@CompanyID", SqlDbType.Int) { Value = companyId } });
        }

        public static List<int> SelectAll()
        {
            EnsureSchema();
            clsSQL sql = new clsSQL();
            DataTable dt = sql.ExecuteQueryStatement(
                "SELECT CompanyID FROM dbo.tbl_CardTerminalCompany ORDER BY CompanyID", sql.MainDataBaseconString);
            var list = new List<int>();
            if (dt == null) return list;
            foreach (DataRow row in dt.Rows)
                list.Add(Simulate.Integer32(row["CompanyID"]));
            return list;
        }
    }
}
