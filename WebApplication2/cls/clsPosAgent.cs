using Microsoft.Data.SqlClient;
using System;
using System.Data;
using System.Security.Cryptography;
using System.Text;

namespace WebApplication2.cls
{
    public class PosAgentInsertRequest
    {
        public string Name { get; set; }
        public string MachineName { get; set; }
        public string DeviceGuid { get; set; }
        public int CompanyID { get; set; }
        public int UserID { get; set; }
    }

    /// <summary>tbl_PosAgent — desktop POS devices that drive USB/serial card terminals.</summary>
    public class clsPosAgent
    {
        public DataTable SelectPosAgent(Guid guid, int CompanyID)
        {
            SqlParameter[] prm =
            {
                new SqlParameter("@Guid", SqlDbType.UniqueIdentifier) { Value = guid },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
            };

            clsSQL clsSQL = new clsSQL();
            return clsSQL.ExecuteQueryStatement(@"
SELECT a.Guid, a.Name, a.MachineName, a.DeviceGuid, a.LastSeenAt, a.AgentVersion, a.IsOnline, a.IsActive,
       a.CompanyID, a.CreationUserID, a.CreationDate, a.ModificationUserID, a.ModificationDate,
       (SELECT COUNT(*) FROM tbl_PaymentTerminal t WHERE t.PosAgentGuid = a.Guid AND t.IsActive = 1) AS TerminalCount
FROM tbl_PosAgent a
WHERE (a.Guid = @Guid OR @Guid = '00000000-0000-0000-0000-000000000000')
  AND (a.CompanyID = @CompanyID OR @CompanyID = 0)
ORDER BY a.Name", clsSQL.CreateDataBaseConnectionString(CompanyID), prm);
        }

        public string Validate(PosAgentInsertRequest r)
        {
            if (r == null || r.CompanyID <= 0 || r.UserID <= 0) return "Please sign in again.";
            if (string.IsNullOrWhiteSpace(r.Name)) return "Please fill device name";
            if (r.Name.Trim().Length > 100) return "Name must be 100 characters or less";
            if ((r.MachineName ?? "").Trim().Length > 200) return "Machine name must be 200 characters or less";
            if (!string.IsNullOrWhiteSpace(r.DeviceGuid) && !Guid.TryParse(r.DeviceGuid, out _)) return "Device ID is not valid";
            return "";
        }

        /// <summary>Registers a device and returns the plain API key. Only its SHA-256 hash is stored, so the key cannot be shown again.</summary>
        public Guid InsertPosAgent(PosAgentInsertRequest r, out string apiKey)
        {
            apiKey = GenerateApiKey();
            Guid guid = Guid.NewGuid();
            Guid.TryParse(r.DeviceGuid, out Guid deviceGuid);

            SqlParameter[] prm =
            {
                new SqlParameter("@Guid", SqlDbType.UniqueIdentifier) { Value = guid },
                new SqlParameter("@Name", SqlDbType.NVarChar, 100) { Value = r.Name.Trim() },
                new SqlParameter("@MachineName", SqlDbType.NVarChar, 200) { Value = string.IsNullOrWhiteSpace(r.MachineName) ? DBNull.Value : (object)r.MachineName.Trim() },
                new SqlParameter("@DeviceGuid", SqlDbType.UniqueIdentifier) { Value = deviceGuid == Guid.Empty ? DBNull.Value : (object)deviceGuid },
                new SqlParameter("@ApiKeyHash", SqlDbType.NVarChar, 200) { Value = HashApiKey(apiKey) },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = r.CompanyID },
                new SqlParameter("@UserID", SqlDbType.Int) { Value = r.UserID },
            };

            clsSQL clsSQL = new clsSQL();
            clsSQL.ExecuteNonQueryStatement(@"
INSERT INTO tbl_PosAgent (Guid, Name, MachineName, DeviceGuid, ApiKeyHash, IsActive, CompanyID, CreationUserID, CreationDate)
VALUES (@Guid, @Name, @MachineName, @DeviceGuid, @ApiKeyHash, 1, @CompanyID, @UserID, SYSUTCDATETIME())",
                clsSQL.CreateDataBaseConnectionString(r.CompanyID), prm);
            return guid;
        }

        public static string HashApiKey(string apiKey)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(apiKey ?? ""));
            return Convert.ToHexString(hash);
        }

        static string GenerateApiKey()
        {
            byte[] bytes = RandomNumberGenerator.GetBytes(32);
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }
    }
}
