using Microsoft.Data.SqlClient;
using System;
using System.Collections.Generic;
using System.Data;
using WebApplication2.MainClasses;
using static WebApplication2.MainClasses.clsEnum;

namespace WebApplication2.cls
{
    public class SupportTicketAttachmentDto
    {
        public string FileName { get; set; }
        public string ContentType { get; set; }
        public string Base64 { get; set; }
    }

    public class SupportTicketSubmitRequest
    {
        public int CompanyID { get; set; }
        public string CompanyName { get; set; }
        public int UserID { get; set; }
        public string UserName { get; set; }
        public string ContactPhone { get; set; }
        public string ContactEmail { get; set; }
        public string TicketType { get; set; }
        public string Priority { get; set; }
        public string Subject { get; set; }
        public string Details { get; set; }
        public string AppPlatform { get; set; }
        public string AppVersion { get; set; }
        public List<SupportTicketAttachmentDto> Attachments { get; set; }
    }

    public class SupportTicketFile
    {
        public string FileName { get; set; }
        public string ContentType { get; set; }
        public byte[] Data { get; set; }
    }

    /// <summary>
    /// Customer support tickets (issues / feature requests). Stored in the MAIN database
    /// so all tenants' tickets are visible from the admin portal.
    /// </summary>
    public static class clsSupportTicket
    {
        public const int MaxAttachments = 5;
        public const int MaxAttachmentBytes = 8 * 1024 * 1024;
        public const int MaxTicketsPerCompanyPerHour = 20;

        public static readonly string[] Statuses = { "New", "InProgress", "Resolved", "Closed" };

        static readonly object _schemaLock = new object();
        static bool _schemaReady;

        public static void EnsureSchema()
        {
            if (_schemaReady) return;
            lock (_schemaLock)
            {
                if (_schemaReady) return;

                var db = new clsDataBaseVersion();
                db.CreateTable("tbl_SupportTicket", 0);
                db.AddColumnToTable(0, "tbl_SupportTicket", "TicketType", SQLColumnDataType.VarChar, 30);
                db.AddColumnToTable(0, "tbl_SupportTicket", "Priority", SQLColumnDataType.VarChar, 20);
                db.AddColumnToTable(0, "tbl_SupportTicket", "Subject", SQLColumnDataType.VarChar, 300);
                db.AddColumnToTable(0, "tbl_SupportTicket", "Details", SQLColumnDataType.VarChar);
                db.AddColumnToTable(0, "tbl_SupportTicket", "CompanyID", SQLColumnDataType.Integer);
                db.AddColumnToTable(0, "tbl_SupportTicket", "CompanyName", SQLColumnDataType.VarChar, 300);
                db.AddColumnToTable(0, "tbl_SupportTicket", "UserID", SQLColumnDataType.Integer);
                db.AddColumnToTable(0, "tbl_SupportTicket", "UserName", SQLColumnDataType.VarChar, 200);
                db.AddColumnToTable(0, "tbl_SupportTicket", "ContactPhone", SQLColumnDataType.VarChar, 50);
                db.AddColumnToTable(0, "tbl_SupportTicket", "ContactEmail", SQLColumnDataType.VarChar, 200);
                db.AddColumnToTable(0, "tbl_SupportTicket", "AppPlatform", SQLColumnDataType.VarChar, 50);
                db.AddColumnToTable(0, "tbl_SupportTicket", "AppVersion", SQLColumnDataType.VarChar, 50);
                db.AddColumnToTable(0, "tbl_SupportTicket", "ClientIP", SQLColumnDataType.VarChar, 64);
                db.AddColumnToTable(0, "tbl_SupportTicket", "Status", SQLColumnDataType.VarChar, 30);
                db.AddColumnToTable(0, "tbl_SupportTicket", "AdminNotes", SQLColumnDataType.VarChar);
                db.AddColumnToTable(0, "tbl_SupportTicket", "EmailSent", SQLColumnDataType.Bit);
                db.AddColumnToTable(0, "tbl_SupportTicket", "EmailError", SQLColumnDataType.VarChar, 500);
                db.AddColumnToTable(0, "tbl_SupportTicket", "UpdatedAt", SQLColumnDataType.DateTime);
                db.AddColumnToTable(0, "tbl_SupportTicket", "UpdatedBy", SQLColumnDataType.VarChar, 200);

                db.CreateTable("tbl_SupportTicketAttachment", 0);
                db.AddColumnToTable(0, "tbl_SupportTicketAttachment", "TicketID", SQLColumnDataType.Integer);
                db.AddColumnToTable(0, "tbl_SupportTicketAttachment", "FileName", SQLColumnDataType.VarChar, 260);
                db.AddColumnToTable(0, "tbl_SupportTicketAttachment", "ContentType", SQLColumnDataType.VarChar, 100);
                db.AddColumnToTable(0, "tbl_SupportTicketAttachment", "FileSize", SQLColumnDataType.Integer);
                db.AddColumnToTable(0, "tbl_SupportTicketAttachment", "FileData", SQLColumnDataType.varbinarymax);

                var sql = new clsSQL();
                sql.ExecuteNonQueryStatement(@"
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_tbl_SupportTicket_Company' AND object_id = OBJECT_ID('tbl_SupportTicket'))
    CREATE INDEX IX_tbl_SupportTicket_Company ON tbl_SupportTicket(CompanyID, ID DESC);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_tbl_SupportTicket_Status' AND object_id = OBJECT_ID('tbl_SupportTicket'))
    CREATE INDEX IX_tbl_SupportTicket_Status ON tbl_SupportTicket(Status, ID DESC);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_tbl_SupportTicketAttachment_Ticket' AND object_id = OBJECT_ID('tbl_SupportTicketAttachment'))
    CREATE INDEX IX_tbl_SupportTicketAttachment_Ticket ON tbl_SupportTicketAttachment(TicketID);
", sql.MainDataBaseconString, null);

                _schemaReady = true;
            }
        }

        public static string NormalizeStatus(string status)
        {
            foreach (var s in Statuses)
            {
                if (string.Equals(s, (status ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) return s;
            }
            return "";
        }

        static string Trunc(string value, int max)
        {
            value = (value ?? "").Trim();
            return value.Length > max ? value.Substring(0, max) : value;
        }

        public static string ResolveCompanyName(int companyId, string fallback)
        {
            if (companyId <= 0) return Trunc(fallback, 300);
            try
            {
                var sql = new clsSQL();
                SqlParameter[] prm = { new SqlParameter("@ID", SqlDbType.Int) { Value = companyId } };
                DataTable dt = sql.ExecuteQueryStatement(
                    "SELECT TOP 1 AName, EName FROM tbl_Company WHERE ID=@ID",
                    sql.MainDataBaseconString, prm);
                if (dt != null && dt.Rows.Count > 0)
                {
                    string e = Simulate.String(dt.Rows[0]["EName"]).Trim();
                    string a = Simulate.String(dt.Rows[0]["AName"]).Trim();
                    string name = e.Length > 0 && a.Length > 0 && e != a ? $"{e} / {a}" : (e.Length > 0 ? e : a);
                    if (name.Length > 0) return Trunc(name, 300);
                }
            }
            catch { }
            return Trunc(fallback, 300);
        }

        public static int CountRecentForCompany(int companyId)
        {
            var sql = new clsSQL();
            SqlParameter[] prm =
            {
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = companyId },
                new SqlParameter("@Since", SqlDbType.DateTime) { Value = DateTime.Now.AddHours(-1) },
            };
            object val = sql.ExecuteScalar(
                "SELECT COUNT(*) FROM tbl_SupportTicket WHERE CompanyID=@CompanyID AND CreationDate >= @Since",
                prm, sql.MainDataBaseconString, null);
            return Simulate.Integer32(val);
        }

        /// <summary>Returns decoded attachments, or an error message when validation fails.</summary>
        public static List<SupportTicketFile> DecodeAttachments(List<SupportTicketAttachmentDto> items, out string error)
        {
            error = "";
            var files = new List<SupportTicketFile>();
            if (items == null) return files;
            if (items.Count > MaxAttachments)
            {
                error = $"Maximum {MaxAttachments} attachments per ticket.";
                return files;
            }

            int index = 0;
            foreach (var item in items)
            {
                index++;
                string raw = (item?.Base64 ?? "").Trim().Trim('"');
                if (raw.Length == 0) continue;
                int comma = raw.IndexOf(',');
                if (raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
                    raw = raw.Substring(comma + 1);

                byte[] bytes;
                try
                {
                    bytes = Convert.FromBase64String(raw);
                }
                catch
                {
                    error = $"Attachment {index} is not a valid image.";
                    return files;
                }

                if (bytes.Length > MaxAttachmentBytes)
                {
                    error = $"Attachment {index} is larger than {MaxAttachmentBytes / (1024 * 1024)} MB.";
                    return files;
                }

                string contentType = Trunc(item.ContentType, 100);
                if (!contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    contentType = "image/png";

                string fileName = Trunc(System.IO.Path.GetFileName(item.FileName ?? ""), 260);
                if (fileName.Length == 0) fileName = $"attachment-{index}.png";

                files.Add(new SupportTicketFile { FileName = fileName, ContentType = contentType, Data = bytes });
            }
            return files;
        }

        public static int Insert(SupportTicketSubmitRequest req, string companyName, string clientIp, List<SupportTicketFile> files)
        {
            var sql = new clsSQL();
            using var con = new SqlConnection(sql.MainDataBaseconString);
            con.Open();
            using var trn = con.BeginTransaction();
            try
            {
                SqlParameter[] prm =
                {
                    new SqlParameter("@TicketType", SqlDbType.NVarChar, 30) { Value = Trunc(req.TicketType, 30) },
                    new SqlParameter("@Priority", SqlDbType.NVarChar, 20) { Value = Trunc(req.Priority, 20) },
                    new SqlParameter("@Subject", SqlDbType.NVarChar, 300) { Value = Trunc(req.Subject, 300) },
                    new SqlParameter("@Details", SqlDbType.NVarChar, -1) { Value = (req.Details ?? "").Trim() },
                    new SqlParameter("@CompanyID", SqlDbType.Int) { Value = req.CompanyID },
                    new SqlParameter("@CompanyName", SqlDbType.NVarChar, 300) { Value = companyName ?? "" },
                    new SqlParameter("@UserID", SqlDbType.Int) { Value = req.UserID },
                    new SqlParameter("@UserName", SqlDbType.NVarChar, 200) { Value = Trunc(req.UserName, 200) },
                    new SqlParameter("@ContactPhone", SqlDbType.NVarChar, 50) { Value = Trunc(req.ContactPhone, 50) },
                    new SqlParameter("@ContactEmail", SqlDbType.NVarChar, 200) { Value = Trunc(req.ContactEmail, 200) },
                    new SqlParameter("@AppPlatform", SqlDbType.NVarChar, 50) { Value = Trunc(req.AppPlatform, 50) },
                    new SqlParameter("@AppVersion", SqlDbType.NVarChar, 50) { Value = Trunc(req.AppVersion, 50) },
                    new SqlParameter("@ClientIP", SqlDbType.NVarChar, 64) { Value = Trunc(clientIp, 64) },
                };

                object idObj = sql.ExecuteScalar(@"
INSERT INTO tbl_SupportTicket
    (TicketType, Priority, Subject, Details, CompanyID, CompanyName, UserID, UserName,
     ContactPhone, ContactEmail, AppPlatform, AppVersion, ClientIP, Status, EmailSent)
OUTPUT INSERTED.ID
VALUES
    (@TicketType, @Priority, @Subject, @Details, @CompanyID, @CompanyName, @UserID, @UserName,
     @ContactPhone, @ContactEmail, @AppPlatform, @AppVersion, @ClientIP, N'New', 0);",
                    prm, sql.MainDataBaseconString, trn);
                int ticketId = Simulate.Integer32(idObj);

                foreach (var f in files)
                {
                    SqlParameter[] ap =
                    {
                        new SqlParameter("@TicketID", SqlDbType.Int) { Value = ticketId },
                        new SqlParameter("@FileName", SqlDbType.NVarChar, 260) { Value = f.FileName },
                        new SqlParameter("@ContentType", SqlDbType.NVarChar, 100) { Value = f.ContentType },
                        new SqlParameter("@FileSize", SqlDbType.Int) { Value = f.Data.Length },
                        new SqlParameter("@FileData", SqlDbType.VarBinary, -1) { Value = f.Data },
                    };
                    sql.ExecuteNonQueryStatement(@"
INSERT INTO tbl_SupportTicketAttachment (TicketID, FileName, ContentType, FileSize, FileData)
VALUES (@TicketID, @FileName, @ContentType, @FileSize, @FileData);",
                        sql.MainDataBaseconString, ap, trn);
                }

                trn.Commit();
                return ticketId;
            }
            catch
            {
                trn.Rollback();
                throw;
            }
        }

        public static void MarkEmailResult(int ticketId, bool sent, string error)
        {
            try
            {
                var sql = new clsSQL();
                SqlParameter[] prm =
                {
                    new SqlParameter("@ID", SqlDbType.Int) { Value = ticketId },
                    new SqlParameter("@EmailSent", SqlDbType.Bit) { Value = sent },
                    new SqlParameter("@EmailError", SqlDbType.NVarChar, 500) { Value = Trunc(error, 500) },
                };
                sql.ExecuteNonQueryStatement(
                    "UPDATE tbl_SupportTicket SET EmailSent=@EmailSent, EmailError=@EmailError WHERE ID=@ID",
                    sql.MainDataBaseconString, prm);
            }
            catch { }
        }

        public static DataTable Select(string status, string search, int companyId, int topN)
        {
            int take = topN <= 0 ? 100 : Math.Min(topN, 500);
            var sql = new clsSQL();
            SqlParameter[] prm =
            {
                new SqlParameter("@TopN", SqlDbType.Int) { Value = take },
                new SqlParameter("@Status", SqlDbType.NVarChar, 30) { Value = NormalizeStatus(status) },
                new SqlParameter("@Search", SqlDbType.NVarChar, 200) { Value = Trunc(search, 200) },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = companyId },
            };
            return sql.ExecuteQueryStatement(@"
SELECT TOP (@TopN)
    t.ID, t.CreationDate, t.TicketType, t.Priority, t.Subject, t.Details,
    t.CompanyID, t.CompanyName, t.UserID, t.UserName, t.ContactPhone, t.ContactEmail,
    t.AppPlatform, t.AppVersion, t.ClientIP, t.Status, t.AdminNotes,
    t.EmailSent, t.EmailError, t.UpdatedAt, t.UpdatedBy,
    (SELECT COUNT(*) FROM tbl_SupportTicketAttachment a WHERE a.TicketID = t.ID) AS AttachmentCount
FROM tbl_SupportTicket t
WHERE (@Status = N'' OR t.Status = @Status)
  AND (@CompanyID <= 0 OR t.CompanyID = @CompanyID)
  AND (@Search = N''
       OR t.Subject LIKE N'%' + @Search + N'%'
       OR t.Details LIKE N'%' + @Search + N'%'
       OR t.CompanyName LIKE N'%' + @Search + N'%'
       OR t.UserName LIKE N'%' + @Search + N'%'
       OR t.ContactPhone LIKE N'%' + @Search + N'%'
       OR CAST(t.ID AS NVARCHAR(20)) = @Search)
ORDER BY t.ID DESC;",
                sql.MainDataBaseconString, prm);
        }

        public static DataRow SelectByID(int ticketId)
        {
            var sql = new clsSQL();
            SqlParameter[] prm = { new SqlParameter("@ID", SqlDbType.Int) { Value = ticketId } };
            DataTable dt = sql.ExecuteQueryStatement(
                "SELECT * FROM tbl_SupportTicket WHERE ID=@ID",
                sql.MainDataBaseconString, prm);
            return dt != null && dt.Rows.Count > 0 ? dt.Rows[0] : null;
        }

        public static DataTable SelectAttachmentList(int ticketId)
        {
            var sql = new clsSQL();
            SqlParameter[] prm = { new SqlParameter("@TicketID", SqlDbType.Int) { Value = ticketId } };
            return sql.ExecuteQueryStatement(@"
SELECT ID, TicketID, FileName, ContentType, FileSize, CreationDate
FROM tbl_SupportTicketAttachment
WHERE TicketID = @TicketID
ORDER BY ID;",
                sql.MainDataBaseconString, prm);
        }

        public static SupportTicketFile SelectAttachment(int attachmentId)
        {
            var sql = new clsSQL();
            SqlParameter[] prm = { new SqlParameter("@ID", SqlDbType.Int) { Value = attachmentId } };
            DataTable dt = sql.ExecuteQueryStatement(
                "SELECT FileName, ContentType, FileData FROM tbl_SupportTicketAttachment WHERE ID=@ID",
                sql.MainDataBaseconString, prm);
            if (dt == null || dt.Rows.Count == 0 || dt.Rows[0]["FileData"] == DBNull.Value) return null;
            return new SupportTicketFile
            {
                FileName = Simulate.String(dt.Rows[0]["FileName"]),
                ContentType = Simulate.String(dt.Rows[0]["ContentType"]),
                Data = (byte[])dt.Rows[0]["FileData"],
            };
        }

        public static bool UpdateStatus(int ticketId, string status, string adminNotes, string adminUser)
        {
            string normalized = NormalizeStatus(status);
            if (normalized.Length == 0) return false;
            var sql = new clsSQL();
            SqlParameter[] prm =
            {
                new SqlParameter("@ID", SqlDbType.Int) { Value = ticketId },
                new SqlParameter("@Status", SqlDbType.NVarChar, 30) { Value = normalized },
                new SqlParameter("@AdminNotes", SqlDbType.NVarChar, -1) { Value = adminNotes ?? "" },
                new SqlParameter("@UpdatedBy", SqlDbType.NVarChar, 200) { Value = Trunc(adminUser, 200) },
                new SqlParameter("@UpdatedAt", SqlDbType.DateTime) { Value = DateTime.Now },
            };
            return sql.ExecuteNonQueryStatement(@"
UPDATE tbl_SupportTicket
SET Status=@Status, AdminNotes=@AdminNotes, UpdatedBy=@UpdatedBy, UpdatedAt=@UpdatedAt
WHERE ID=@ID;",
                sql.MainDataBaseconString, prm) > 0;
        }
    }
}
