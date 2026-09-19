using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using System;
using System.Data;

namespace WebApplication2.cls
{
    /// <summary>
    /// Config-based administrator login (see AdminLogin in appsettings).
    /// After credentials match, resolves an employee row for the selected company.
    /// </summary>
    public static class clsAdminLogin
    {
        public const string SupportUserName = "mt_support";

        public static bool IsEnabled(IConfiguration configuration) =>
            configuration != null && configuration.GetValue("AdminLogin:Enabled", false);

        public static bool CredentialsMatch(
            IConfiguration configuration,
            string userName,
            string password,
            string email)
        {
            if (!IsEnabled(configuration)) return false;

            var adminEmail = (configuration["AdminLogin:Email"] ?? "").Trim();
            var adminUser = (configuration["AdminLogin:UserName"] ?? adminEmail).Trim();
            var adminPass = configuration["AdminLogin:Password"] ?? "";

            if (string.IsNullOrEmpty(adminPass)) return false;

            var u = (userName ?? "").Trim();
            var e = (email ?? "").Trim();
            var p = password ?? "";

            if (!string.Equals(p, adminPass, StringComparison.Ordinal)) return false;

            return string.Equals(u, adminUser, StringComparison.OrdinalIgnoreCase)
                || string.Equals(u, adminEmail, StringComparison.OrdinalIgnoreCase)
                || string.Equals(e, adminEmail, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Finds (or creates) an employee to attach to the admin support session for the given company.
        /// Preference: dedicated support user → admin email → admin system user → any system user → any employee → auto-create support user.
        /// </summary>
        public static DataTable ResolveEmployeeForCompany(
            clsEmployee clsEmployee,
            int companyId,
            IConfiguration configuration)
        {
            if (companyId <= 0) return new DataTable();

            var adminEmail = (configuration["AdminLogin:Email"] ?? "").Trim();

            // Dedicated support / service account
            var bySupport = clsEmployee.SelectEmployee(
                0, "", "", SupportUserName, "", "", "", companyId, -1);
            if (HasRows(bySupport)) return bySupport;

            var byService = clsEmployee.SelectEmployee(
                0, "", "", "service", "", "", "", companyId, -1);
            if (HasRows(byService)) return byService;

            if (!string.IsNullOrEmpty(adminEmail))
            {
                var byEmail = clsEmployee.SelectEmployee(
                    0, "", "", "", "", adminEmail, "", companyId, -1);
                if (HasRows(byEmail)) return byEmail;
            }

            // Prefer IsAdmin system users when present
            var adminSystem = SelectPreferredSystemUser(companyId, preferAdmin: true);
            if (HasRows(adminSystem)) return adminSystem;

            var systemUsers = clsEmployee.SelectEmployee(
                0, "", "", "", "", "", "", companyId, 1);
            if (HasRows(systemUsers)) return systemUsers;

            var anyEmployee = clsEmployee.SelectEmployee(
                0, "", "", "", "", "", "", companyId, -1);
            if (HasRows(anyEmployee)) return anyEmployee;

            // Empty tenant — create a locked support user so admins can still open the company
            return EnsureSupportUser(companyId, adminEmail);
        }

        static DataTable SelectPreferredSystemUser(int companyId, bool preferAdmin)
        {
            try
            {
                var sql = new clsSQL();
                SqlParameter[] prm =
                {
                    new SqlParameter("@CompanyId", SqlDbType.Int) { Value = companyId },
                };
                string query = preferAdmin
                    ? @"SELECT TOP 1 * FROM tbl_employee
WHERE CompanyId = @CompanyId
  AND ISNULL(IsSystemUser, 0) = 1
  AND ISNULL(IsActive, 1) = 1
  AND ISNULL(IsAdmin, 0) = 1
ORDER BY ID"
                    : @"SELECT TOP 1 * FROM tbl_employee
WHERE CompanyId = @CompanyId
  AND ISNULL(IsSystemUser, 0) = 1
  AND ISNULL(IsActive, 1) = 1
ORDER BY ID";
                return sql.ExecuteQueryStatement(
                    query,
                    sql.CreateDataBaseConnectionString(companyId),
                    prm);
            }
            catch
            {
                return new DataTable();
            }
        }

        /// <summary>
        /// Creates a dedicated support employee (random password, not for normal login).
        /// Used when a tenant has no employees yet.
        /// </summary>
        public static DataTable EnsureSupportUser(int companyId, string adminEmail)
        {
            var sql = new clsSQL();
            string con = sql.CreateDataBaseConnectionString(companyId);

            // Re-check in case of race
            SqlParameter[] findPrm =
            {
                new SqlParameter("@UserName", SqlDbType.NVarChar, -1) { Value = SupportUserName },
                new SqlParameter("@CompanyId", SqlDbType.Int) { Value = companyId },
            };
            DataTable existing = sql.ExecuteQueryStatement(
                @"SELECT * FROM tbl_employee
WHERE CompanyId = @CompanyId AND UserName = @UserName",
                con,
                findPrm);
            if (HasRows(existing)) return existing;

            string password = Guid.NewGuid().ToString("N");
            string email = string.IsNullOrWhiteSpace(adminEmail) ? "" : adminEmail.Trim();
            SqlParameter[] insertPrm =
            {
                new SqlParameter("@AName", SqlDbType.NVarChar, -1) { Value = "MT Support" },
                new SqlParameter("@EName", SqlDbType.NVarChar, -1) { Value = "MT Support" },
                new SqlParameter("@UserName", SqlDbType.NVarChar, -1) { Value = SupportUserName },
                new SqlParameter("@Password", SqlDbType.NVarChar, -1) { Value = password },
                new SqlParameter("@CompanyID", SqlDbType.Int) { Value = companyId },
                new SqlParameter("@CreationUserId", SqlDbType.Int) { Value = 0 },
                new SqlParameter("@CreationDate", SqlDbType.DateTime) { Value = DateTime.Now },
                new SqlParameter("@IsSystemUser", SqlDbType.Bit) { Value = true },
                new SqlParameter("@IsPOSOnly", SqlDbType.Bit) { Value = false },
                new SqlParameter("@IsAdmin", SqlDbType.Bit) { Value = true },
                new SqlParameter("@IsActive", SqlDbType.Bit) { Value = true },
                new SqlParameter("@ShowOnTouchLogin", SqlDbType.Bit) { Value = false },
                new SqlParameter("@AccessCardUid", SqlDbType.NVarChar, -1) { Value = "" },
                new SqlParameter("@Email", SqlDbType.NVarChar, -1) { Value = email },
                new SqlParameter("@Tel1", SqlDbType.NVarChar, -1) { Value = "" },
                new SqlParameter("@Signuture", SqlDbType.Image) { Value = DBNull.Value },
                new SqlParameter("@EmployeeCode", SqlDbType.NVarChar, -1) { Value = "SUPPORT" },
                new SqlParameter("@Tel2", SqlDbType.NVarChar, -1) { Value = "" },
                new SqlParameter("@Address", SqlDbType.NVarChar, -1) { Value = "" },
                new SqlParameter("@CountryID", SqlDbType.Int) { Value = 0 },
                new SqlParameter("@CityID", SqlDbType.Int) { Value = 0 },
                new SqlParameter("@NationalityID", SqlDbType.Int) { Value = 0 },
                new SqlParameter("@NationalNumber", SqlDbType.NVarChar, -1) { Value = "" },
                new SqlParameter("@IDNumber", SqlDbType.NVarChar, -1) { Value = "" },
                new SqlParameter("@IDIssueDate", SqlDbType.DateTime) { Value = DBNull.Value },
                new SqlParameter("@IDExpireDate", SqlDbType.DateTime) { Value = DBNull.Value },
                new SqlParameter("@PassportNumber", SqlDbType.NVarChar, -1) { Value = "" },
                new SqlParameter("@PassportIssueDate", SqlDbType.DateTime) { Value = DBNull.Value },
                new SqlParameter("@PassportExpireDate", SqlDbType.DateTime) { Value = DBNull.Value },
                new SqlParameter("@EducationalLevelID", SqlDbType.Int) { Value = 0 },
                new SqlParameter("@HireDate", SqlDbType.DateTime) { Value = DateTime.Today },
                new SqlParameter("@BankName", SqlDbType.NVarChar, -1) { Value = "" },
                new SqlParameter("@IBAN", SqlDbType.NVarChar, -1) { Value = "" },
                new SqlParameter("@SWIFTCode", SqlDbType.NVarChar, -1) { Value = "" },
                new SqlParameter("@BankAccountNumber", SqlDbType.NVarChar, -1) { Value = "" },
                new SqlParameter("@SocialSecurityNumber", SqlDbType.NVarChar, -1) { Value = "" },
                new SqlParameter("@SocialSecurityProgramID", SqlDbType.Int) { Value = 0 },
                new SqlParameter("@MedicalInsuranceNumber", SqlDbType.NVarChar, -1) { Value = "" },
                new SqlParameter("@MedicalInsuranceProgramID", SqlDbType.Int) { Value = 0 },
                new SqlParameter("@DepartmentID", SqlDbType.Int) { Value = 0 },
            };

            sql.ExecuteNonQueryStatement(@"
INSERT INTO tbl_employee(
  AName,EName,UserName,Password,CompanyID,CreationUserId,CreationDate,
  IsSystemUser,IsPOSOnly,IsAdmin,IsActive,ShowOnTouchLogin,AccessCardUid,Email,Tel1,Signuture,
  EmployeeCode,Tel2,Address,CountryID,CityID,NationalityID,NationalNumber,IDNumber,
  IDIssueDate,IDExpireDate,PassportNumber,PassportIssueDate,PassportExpireDate,
  EducationalLevelID,HireDate,BankName,IBAN,SWIFTCode,BankAccountNumber,
  SocialSecurityNumber,SocialSecurityProgramID,MedicalInsuranceNumber,MedicalInsuranceProgramID,DepartmentID)
VALUES(
  @AName,@EName,@UserName,@Password,@CompanyID,@CreationUserId,@CreationDate,
  @IsSystemUser,@IsPOSOnly,@IsAdmin,@IsActive,@ShowOnTouchLogin,@AccessCardUid,@Email,@Tel1,@Signuture,
  @EmployeeCode,@Tel2,@Address,@CountryID,@CityID,@NationalityID,@NationalNumber,@IDNumber,
  @IDIssueDate,@IDExpireDate,@PassportNumber,@PassportIssueDate,@PassportExpireDate,
  @EducationalLevelID,@HireDate,@BankName,@IBAN,@SWIFTCode,@BankAccountNumber,
  @SocialSecurityNumber,@SocialSecurityProgramID,@MedicalInsuranceNumber,@MedicalInsuranceProgramID,@DepartmentID)",
                con,
                insertPrm);

            DataTable created = sql.ExecuteQueryStatement(
                @"SELECT * FROM tbl_employee
WHERE CompanyId = @CompanyId AND UserName = @UserName",
                con,
                findPrm);
            return created ?? new DataTable();
        }

        static bool HasRows(DataTable dt) => dt != null && dt.Rows.Count > 0;
    }
}
