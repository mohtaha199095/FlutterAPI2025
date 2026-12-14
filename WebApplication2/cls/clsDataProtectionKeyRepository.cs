using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Data.SqlClient;
using System;
using System.Collections.Generic;
using System.Data;
using System.Xml.Linq;

namespace WebApplication2.cls
{
    /// <summary>
    /// ASP.NET Data Protection key ring stored in the MAIN database (tbl_DataProtectionKeys), so keys
    /// survive redeploys, app-pool identity changes and server moves, and are shared by all company databases.
    /// </summary>
    public class clsDataProtectionKeyRepository : IXmlRepository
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
IF OBJECT_ID(N'dbo.tbl_DataProtectionKeys', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.tbl_DataProtectionKeys (
        [ID]           INT IDENTITY(1,1) NOT NULL,
        [FriendlyName] NVARCHAR(200)     NULL,
        [Xml]          NVARCHAR(MAX)     NOT NULL,
        [CreationDate] DATETIME2(3)      NOT NULL CONSTRAINT [DF_tbl_DataProtectionKeys_CreationDate] DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_tbl_DataProtectionKeys] PRIMARY KEY CLUSTERED ([ID])
    );
END
", sql.MainDataBaseconString, null);

                _schemaReady = true;
            }
        }

        public IReadOnlyCollection<XElement> GetAllElements()
        {
            EnsureSchema();

            clsSQL sql = new clsSQL();
            DataTable dt = sql.ExecuteQueryStatement(
                "SELECT [Xml] FROM tbl_DataProtectionKeys ORDER BY ID",
                sql.MainDataBaseconString);

            var elements = new List<XElement>();
            if (dt != null)
            {
                foreach (DataRow row in dt.Rows)
                {
                    elements.Add(XElement.Parse(Simulate.String(row["Xml"])));
                }
            }
            return elements.AsReadOnly();
        }

        public void StoreElement(XElement element, string friendlyName)
        {
            EnsureSchema();

            SqlParameter[] prm =
            {
                new SqlParameter("@FriendlyName", SqlDbType.NVarChar, 200) { Value = (object)friendlyName ?? DBNull.Value },
                new SqlParameter("@Xml", SqlDbType.NVarChar, -1) { Value = element.ToString(SaveOptions.DisableFormatting) },
            };

            clsSQL sql = new clsSQL();
            sql.ExecuteNonQueryStatement(
                "INSERT INTO tbl_DataProtectionKeys (FriendlyName, [Xml]) VALUES (@FriendlyName, @Xml)",
                sql.MainDataBaseconString, prm);
        }
    }
}
