using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Newtonsoft.Json;
using System;
using System.Data;
using System.Threading.Tasks;
using WebApplication2.cls;

namespace WebApplication2.Controllers
{
    /// <summary>Card terminal (Visa/POS) settings: terminals, POS devices and cash drawer links.</summary>
    [Route("api/ctlPaymentTerminal")]
    public class ctlPaymentTerminal : Controller
    {
        private readonly ISecretProtector _secretProtector;
        private readonly clsCardPaymentService _cardPayments;

        public ctlPaymentTerminal(ISecretProtector secretProtector, clsCardPaymentService cardPayments)
        {
            _secretProtector = secretProtector;
            _cardPayments = cardPayments;
        }

        // ==========================================================
        // PAYMENT TERMINALS
        // ==========================================================
        [HttpGet]
        [Route("SelectPaymentTerminal")]
        public string SelectPaymentTerminal(string Guid, bool ActiveOnly, int CompanyID)
        {
            clsPaymentTerminal cls = new clsPaymentTerminal();
            DataTable dt = cls.SelectPaymentTerminal(Simulate.Guid(Guid), ActiveOnly, CompanyID);
            return dt != null ? JsonConvert.SerializeObject(dt) : "";
        }

        [HttpPost]
        [Route("SavePaymentTerminal")]
        [Consumes("application/json")]
        public IActionResult SavePaymentTerminal([FromBody] PaymentTerminalSaveRequest req)
        {
            if (req == null)
                return BadRequest(new { ok = false, message = "Invalid request." });

            clsPaymentTerminal cls = new clsPaymentTerminal();
            bool isNew = !System.Guid.TryParse(req.Guid, out Guid guid) || guid == System.Guid.Empty;

            bool hasStoredKey = false;
            if (!isNew)
            {
                DataTable existing = cls.SelectPaymentTerminal(guid, false, req.CompanyID);
                if (existing == null || existing.Rows.Count == 0)
                    return BadRequest(new { ok = false, message = "Terminal not found" });
                hasStoredKey = Simulate.Bool(existing.Rows[0]["HasSecureKey"]);

                if (!req.IsActive && Simulate.Bool(existing.Rows[0]["IsActive"]))
                {
                    string blocked = cls.CanDeactivate(guid, req.CompanyID);
                    if (blocked != "")
                        return BadRequest(new { ok = false, message = blocked });
                }
            }

            string error = cls.Validate(req, hasStoredKey);
            if (error != "")
                return BadRequest(new { ok = false, message = error });

            bool updateKey = !string.IsNullOrWhiteSpace(req.SecureKey) || req.ClearSecureKey;
            string encryptedKey = string.IsNullOrWhiteSpace(req.SecureKey) ? null : _secretProtector.Protect(req.SecureKey.Trim());

            try
            {
                if (isNew)
                {
                    guid = cls.InsertPaymentTerminal(req, encryptedKey);
                    RegisterCompany(req.CompanyID);
                    return Ok(new { ok = true, message = "Terminal added successfully", guid });
                }

                byte[] rowVersion = null;
                if (!string.IsNullOrWhiteSpace(req.RowVersion))
                {
                    try { rowVersion = Convert.FromBase64String(req.RowVersion); }
                    catch (FormatException) { return BadRequest(new { ok = false, message = "Invalid request." }); }
                }

                int rows = cls.UpdatePaymentTerminal(req, guid, encryptedKey, updateKey, rowVersion);
                if (rows == 0)
                    return BadRequest(new { ok = false, message = "This terminal was changed by another user. Please reload and try again." });
                RegisterCompany(req.CompanyID);
                return Ok(new { ok = true, message = "Terminal updated successfully", guid });
            }
            catch (SqlException ex) when (ex.Number == 2601 || ex.Number == 2627)
            {
                return BadRequest(new { ok = false, message = "Terminal code already exists" });
            }
        }

        /// <summary>Health check through the terminal's gateway; stores LastHealthStatus / LastHealthCheckAt.</summary>
        [HttpGet]
        [Route("TestPaymentTerminal")]
        public async Task<IActionResult> TestPaymentTerminal(string Guid, int CompanyID)
        {
            if (!System.Guid.TryParse(Guid, out Guid guid))
                return Ok(new { ok = false, isOnline = false, message = "Terminal not found" });

            TerminalHealthResult health = await _cardPayments.TestTerminalAsync(guid, CompanyID);
            return Ok(new { ok = health.IsOnline, isOnline = health.IsOnline, message = health.Message, latencyMs = health.LatencyMs });
        }

        static void RegisterCompany(int companyId)
        {
            try { clsCardTerminalCompany.Register(companyId); }
            catch (Exception) { /* workers pick the company up on its next card payment */ }
        }

        /// <summary>Soft delete (IsActive = 0). Blocked while linked to a cash drawer or with open card payments.</summary>
        [HttpGet]
        [Route("DeletePaymentTerminal")]
        public IActionResult DeletePaymentTerminal(string Guid, int UserID, int CompanyID)
        {
            if (!System.Guid.TryParse(Guid, out Guid guid))
                return Ok(new { ok = false, message = "Terminal not found" });

            clsPaymentTerminal cls = new clsPaymentTerminal();
            string blocked = cls.CanDeactivate(guid, CompanyID);
            if (blocked != "")
                return Ok(new { ok = false, message = blocked });

            int rows = cls.DeactivatePaymentTerminal(guid, UserID, CompanyID);
            return Ok(new { ok = rows > 0, message = rows > 0 ? "Terminal deactivated" : "Terminal not found" });
        }

        // ==========================================================
        // POS AGENTS (desktop POS devices for USB/serial terminals)
        // ==========================================================
        [HttpGet]
        [Route("SelectPosAgent")]
        public string SelectPosAgent(string Guid, int CompanyID)
        {
            clsPosAgent cls = new clsPosAgent();
            DataTable dt = cls.SelectPosAgent(Simulate.Guid(Guid), CompanyID);
            return dt != null ? JsonConvert.SerializeObject(dt) : "";
        }

        /// <summary>Registers a POS device. The API key is returned once and never stored in plain text.</summary>
        [HttpPost]
        [Route("InsertPosAgent")]
        [Consumes("application/json")]
        public IActionResult InsertPosAgent([FromBody] PosAgentInsertRequest req)
        {
            clsPosAgent cls = new clsPosAgent();
            string error = cls.Validate(req);
            if (error != "")
                return BadRequest(new { ok = false, message = error });

            try
            {
                Guid guid = cls.InsertPosAgent(req, out string apiKey);
                return Ok(new { ok = true, message = "Device registered", guid, apiKey });
            }
            catch (SqlException ex) when (ex.Number == 2601 || ex.Number == 2627)
            {
                return BadRequest(new { ok = false, message = "This device is already registered" });
            }
        }

        // ==========================================================
        // CASH DRAWER ↔ PAYMENT METHOD ↔ TERMINAL LINKS
        // ==========================================================
        [HttpGet]
        [Route("SelectCashDrawerPaymentTerminal")]
        public string SelectCashDrawerPaymentTerminal(int CashDrawerID, int CompanyID)
        {
            clsCashDrawerPaymentTerminal cls = new clsCashDrawerPaymentTerminal();
            DataTable dt = cls.SelectCashDrawerPaymentTerminal(CashDrawerID, CompanyID);
            return dt != null ? JsonConvert.SerializeObject(dt) : "";
        }

        [HttpPost]
        [Route("SaveCashDrawerPaymentTerminal")]
        [Consumes("application/json")]
        public IActionResult SaveCashDrawerPaymentTerminal([FromBody] CashDrawerPaymentTerminalSaveRequest req)
        {
            clsCashDrawerPaymentTerminal cls = new clsCashDrawerPaymentTerminal();
            try
            {
                string error = cls.SaveCashDrawerPaymentTerminal(req);
                if (error != "")
                    return BadRequest(new { ok = false, message = error });
                return Ok(new { ok = true, message = "Card terminals saved successfully" });
            }
            catch (SqlException ex) when (ex.Number == 2601 || ex.Number == 2627)
            {
                return BadRequest(new { ok = false, message = "Each payment method can be linked to only one terminal per cash drawer" });
            }
        }
    }
}
