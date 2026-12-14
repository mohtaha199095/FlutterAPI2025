using Microsoft.AspNetCore.Mvc;
using System;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using WebApplication2.cls;

namespace WebApplication2.Controllers
{
    public class CardPaymentActionRequest
    {
        public string TransactionGuid { get; set; }
        public string PosInvoiceNumber { get; set; }
        public string Rrn { get; set; }
        public string Note { get; set; }
        public int UserID { get; set; }
        public int CompanyID { get; set; }
    }

    /// <summary>
    /// Cashier card payments. Create returns 202 immediately; the result arrives on SignalR /hubs/payments
    /// (group per cash drawer) or by polling SelectCardPayment.
    /// </summary>
    [Route("api/ctlCardPayment")]
    public class ctlCardPayment : Controller
    {
        private readonly clsCardPaymentService _service;

        public ctlCardPayment(clsCardPaymentService service)
        {
            _service = service;
        }

        [HttpGet]
        [Route("ResolveTerminal")]
        public IActionResult ResolveTerminal(int CashDrawerID, int PaymentMethodID, int CompanyID)
        {
            CardPaymentResolveResult r = _service.ResolveTerminal(CashDrawerID, PaymentMethodID, CompanyID);
            return Ok(new
            {
                ok = true,
                requiresTerminal = r.RequiresTerminal,
                terminals = r.Terminals.Select(t => new
                {
                    guid = t.TerminalGuid,
                    code = t.TerminalCode,
                    aName = t.TerminalAName,
                    eName = t.TerminalEName,
                    connectionMode = t.ConnectionMode,
                    isOnline = t.IsOnline,
                    supportsCancel = t.SupportsCancel,
                    responseTimeoutSec = t.ResponseTimeoutSec,
                }),
                message = r.Message,
            });
        }

        /// <summary>202 new · 200 same IdempotencyKey (existing payment, never re-sent) · 409 terminal busy / drawer blocked · 400 invalid.</summary>
        [HttpPost]
        [Route("CreateCardPayment")]
        [Consumes("application/json")]
        public IActionResult CreateCardPayment([FromBody] CardPaymentCreateRequest req)
        {
            CardPaymentCreateResult r = _service.CreateSale(req);
            switch (r.Code)
            {
                case CardPaymentCreateCode.Accepted:
                    return StatusCode(202, Transaction(true, "ACCEPTED", "Payment sent to the card terminal.", r.TransactionGuid, req.CompanyID));
                case CardPaymentCreateCode.Existing:
                    return Ok(Transaction(true, "EXISTING", "This payment was already created.", r.TransactionGuid, req.CompanyID));
                case CardPaymentCreateCode.TerminalBusy:
                    return StatusCode(409, new { ok = false, code = "TERMINAL_BUSY", message = r.Message });
                case CardPaymentCreateCode.DrawerBlocked:
                    return StatusCode(409, new { ok = false, code = "DRAWER_BLOCKED", message = r.Message });
                default:
                    return BadRequest(new { ok = false, code = "INVALID", message = r.Message });
            }
        }

        [HttpGet]
        [Route("SelectCardPayment")]
        public IActionResult SelectCardPayment(string Guid, int CompanyID)
        {
            if (!System.Guid.TryParse(Guid, out Guid guid))
                return NotFound(new { ok = false, message = "Card payment not found." });
            object result = Transaction(true, null, null, guid, CompanyID);
            return result == null ? NotFound(new { ok = false, message = "Card payment not found." }) : Ok(result);
        }

        /// <summary>In progress, Unknown and Approved-not-linked payments for a drawer (must be resolved before a new card sale).</summary>
        [HttpGet]
        [Route("SelectOpenCardPayment")]
        public IActionResult SelectOpenCardPayment(int CashDrawerID, int CompanyID)
        {
            DataTable dt = new clsCardPaymentTransaction().SelectOpenCardPaymentTransaction(CashDrawerID, CompanyID);
            var rows = dt == null ? Array.Empty<object>() : dt.Rows.Cast<DataRow>().Select(r => (object)clsCardPaymentService.ToPayload(r)).ToArray();
            return Ok(new { ok = true, transactions = rows });
        }

        [HttpPost]
        [Route("CancelCardPayment")]
        [Consumes("application/json")]
        public async Task<IActionResult> CancelCardPayment([FromBody] CardPaymentActionRequest req)
        {
            if (req == null || !System.Guid.TryParse(req.TransactionGuid, out Guid guid))
                return BadRequest(new { ok = false, message = "Card payment not found." });
            var (ok, message) = await _service.CancelAsync(guid, req.CompanyID);
            return ok ? Ok(new { ok, message }) : BadRequest(new { ok, message });
        }

        [HttpPost]
        [Route("RecoverCardPayment")]
        [Consumes("application/json")]
        public async Task<IActionResult> RecoverCardPayment([FromBody] CardPaymentActionRequest req)
        {
            if (req == null || !System.Guid.TryParse(req.TransactionGuid, out Guid guid))
                return BadRequest(new { ok = false, message = "Card payment not found." });
            var (ok, message) = await _service.RecoverAsync(guid, req.CompanyID, req.PosInvoiceNumber, req.Rrn);
            object body = Transaction(ok, null, message, guid, req.CompanyID) ?? new { ok, message };
            return ok ? Ok(body) : BadRequest(body);
        }

        /// <summary>Supervisor review of Unknown / orphan / amount mismatch (client gates the permission).</summary>
        [HttpPost]
        [Route("ReviewCardPayment")]
        [Consumes("application/json")]
        public async Task<IActionResult> ReviewCardPayment([FromBody] CardPaymentActionRequest req)
        {
            if (req == null || !System.Guid.TryParse(req.TransactionGuid, out Guid guid))
                return BadRequest(new { ok = false, message = "Card payment not found." });
            if (req.UserID <= 0)
                return BadRequest(new { ok = false, message = "User is required." });
            var (ok, message) = await _service.ReviewAsync(guid, req.UserID, req.Note, req.CompanyID);
            return ok ? Ok(new { ok, message }) : BadRequest(new { ok, message });
        }

        static object Transaction(bool ok, string code, string message, Guid guid, int companyId)
        {
            DataTable dt = new clsCardPaymentTransaction().SelectCardPaymentTransaction(guid, companyId);
            if (dt == null || dt.Rows.Count == 0) return null;
            return new { ok, code, message, transactionId = guid, transaction = clsCardPaymentService.ToPayload(dt.Rows[0]) };
        }
    }
}
