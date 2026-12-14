using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using WebApplication2.cls;

namespace WebApplication2.Controllers
{
    public class SupportTicketStatusRequest
    {
        public int TicketID { get; set; }
        public string Status { get; set; }
        public string AdminNotes { get; set; }
    }

    [Route("api/ctlSupportTicket")]
    public class ctlSupportTicket : Controller
    {
        private IConfiguration Configuration => HttpContext.RequestServices.GetService<IConfiguration>();
        private ILogger Logger => HttpContext.RequestServices.GetService<ILogger<ctlSupportTicket>>();

        private bool TryAuthorizeAdmin(out IActionResult errorResult, out string adminUser)
        {
            return clsAdminAuthHelper.TryAuthorizeAdmin(Configuration, Request, out errorResult, out adminUser, out _);
        }

        private static void SendEmailInBackground(
            IConfiguration configuration,
            ILogger logger,
            int ticketId,
            SupportTicketSubmitRequest req,
            string companyName,
            List<SupportTicketFile> files)
        {
            Task.Run(() =>
            {
                try
                {
                    bool sent = clsSupportTicketEmailSender.TrySendTicketNotification(
                        configuration, logger, ticketId, req, companyName, files, out string error);
                    clsSupportTicket.MarkEmailResult(ticketId, sent, error);
                }
                catch (Exception ex)
                {
                    logger?.LogError(ex, "[SupportTicket] #{Id} email task failed", ticketId);
                    clsSupportTicket.MarkEmailResult(ticketId, false, ex.Message);
                }
            });
        }

        /// <summary>Tenant user submits an issue / feature request. Saved in the main database and emailed to support.</summary>
        [HttpPost]
        [Route("Submit")]
        [Consumes("application/json")]
        public IActionResult Submit([FromBody] SupportTicketSubmitRequest req)
        {
            try
            {
                if (req == null)
                    return BadRequest(new { ok = false, message = "Invalid request." });
                if (req.CompanyID <= 0 || req.UserID <= 0)
                    return BadRequest(new { ok = false, message = "Please sign in before opening a ticket." });
                if (string.IsNullOrWhiteSpace(req.Subject))
                    return BadRequest(new { ok = false, message = "Subject is required." });
                if (string.IsNullOrWhiteSpace(req.Details))
                    return BadRequest(new { ok = false, message = "Details are required." });
                if (string.IsNullOrWhiteSpace(req.ContactPhone))
                    return BadRequest(new { ok = false, message = "Phone number is required." });

                clsSupportTicket.EnsureSchema();

                if (clsSupportTicket.CountRecentForCompany(req.CompanyID) >= clsSupportTicket.MaxTicketsPerCompanyPerHour)
                    return BadRequest(new { ok = false, message = "Too many tickets in the last hour. Please try again later." });

                var files = clsSupportTicket.DecodeAttachments(req.Attachments, out string attachError);
                if (attachError.Length > 0)
                    return BadRequest(new { ok = false, message = attachError });

                req.TicketType = string.IsNullOrWhiteSpace(req.TicketType) ? "Issue" : req.TicketType.Trim();
                req.Priority = string.IsNullOrWhiteSpace(req.Priority) ? "Normal" : req.Priority.Trim();
                req.Attachments = null;

                string companyName = clsSupportTicket.ResolveCompanyName(req.CompanyID, req.CompanyName);
                int ticketId = clsSupportTicket.Insert(req, companyName, clsAdminAuthHelper.ReadClientIp(Request), files);
                if (ticketId <= 0)
                    return StatusCode(500, new { ok = false, message = "Could not save the ticket." });

                SendEmailInBackground(Configuration, Logger, ticketId, req, companyName, files);

                return Ok(new { ok = true, ticketId, message = $"Ticket #{ticketId} submitted." });
            }
            catch (Exception ex)
            {
                Logger?.LogError(ex, "[SupportTicket] Submit failed");
                return StatusCode(500, new { ok = false, message = ex.Message });
            }
        }

        [HttpGet]
        [Route("SelectTickets")]
        public IActionResult SelectTickets(string Status = "", string Search = "", int CompanyID = 0, int TopN = 200)
        {
            if (!TryAuthorizeAdmin(out IActionResult errorResult, out _)) return errorResult;

            clsSupportTicket.EnsureSchema();
            DataTable dt = clsSupportTicket.Select(Status, Search, CompanyID, TopN);
            return Content(dt != null && dt.Rows.Count > 0 ? JsonConvert.SerializeObject(dt) : "[]", "application/json");
        }

        [HttpGet]
        [Route("SelectAttachments")]
        public IActionResult SelectAttachments(int TicketID)
        {
            if (!TryAuthorizeAdmin(out IActionResult errorResult, out _)) return errorResult;

            clsSupportTicket.EnsureSchema();
            DataTable dt = clsSupportTicket.SelectAttachmentList(TicketID);
            return Content(dt != null && dt.Rows.Count > 0 ? JsonConvert.SerializeObject(dt) : "[]", "application/json");
        }

        [HttpGet]
        [Route("Attachment")]
        public IActionResult Attachment(int ID)
        {
            if (!TryAuthorizeAdmin(out IActionResult errorResult, out _)) return errorResult;

            clsSupportTicket.EnsureSchema();
            var file = clsSupportTicket.SelectAttachment(ID);
            if (file == null) return NotFound(new { ok = false, message = "Attachment not found." });
            string contentType = string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType;
            return File(file.Data, contentType, file.FileName);
        }

        [HttpPost]
        [Route("UpdateStatus")]
        [Consumes("application/json")]
        public IActionResult UpdateStatus([FromBody] SupportTicketStatusRequest req)
        {
            if (!TryAuthorizeAdmin(out IActionResult errorResult, out string adminUser)) return errorResult;
            if (req == null || req.TicketID <= 0)
                return BadRequest(new { ok = false, message = "TicketID is required." });
            if (clsSupportTicket.NormalizeStatus(req.Status).Length == 0)
                return BadRequest(new { ok = false, message = "Invalid status." });

            clsSupportTicket.EnsureSchema();
            bool ok = clsSupportTicket.UpdateStatus(req.TicketID, req.Status, req.AdminNotes, adminUser);
            clsAdminAuditLog.Write(
                "SupportTicketStatus",
                adminUser,
                $"Ticket #{req.TicketID} -> {clsSupportTicket.NormalizeStatus(req.Status)}",
                clsAdminAuthHelper.ReadClientIp(Request),
                ok);
            return Ok(new { ok, message = ok ? "Ticket updated." : "Ticket not found." });
        }

        [HttpPost]
        [Route("ResendEmail")]
        public IActionResult ResendEmail(int TicketID)
        {
            if (!TryAuthorizeAdmin(out IActionResult errorResult, out _)) return errorResult;

            clsSupportTicket.EnsureSchema();
            DataRow r = clsSupportTicket.SelectByID(TicketID);
            if (r == null)
                return NotFound(new { ok = false, message = "Ticket not found." });

            var req = new SupportTicketSubmitRequest
            {
                CompanyID = Simulate.Integer32(r["CompanyID"]),
                UserID = Simulate.Integer32(r["UserID"]),
                UserName = Simulate.String(r["UserName"]),
                ContactPhone = Simulate.String(r["ContactPhone"]),
                ContactEmail = Simulate.String(r["ContactEmail"]),
                TicketType = Simulate.String(r["TicketType"]),
                Priority = Simulate.String(r["Priority"]),
                Subject = Simulate.String(r["Subject"]),
                Details = Simulate.String(r["Details"]),
                AppPlatform = Simulate.String(r["AppPlatform"]),
                AppVersion = Simulate.String(r["AppVersion"]),
            };

            var files = new List<SupportTicketFile>();
            DataTable att = clsSupportTicket.SelectAttachmentList(TicketID);
            if (att != null)
            {
                foreach (DataRow a in att.Rows)
                {
                    var f = clsSupportTicket.SelectAttachment(Simulate.Integer32(a["ID"]));
                    if (f != null) files.Add(f);
                }
            }

            bool sent = clsSupportTicketEmailSender.TrySendTicketNotification(
                Configuration, Logger, TicketID, req, Simulate.String(r["CompanyName"]), files, out string error);
            clsSupportTicket.MarkEmailResult(TicketID, sent, error);
            return Ok(new { ok = sent, message = sent ? "Email sent." : $"Email failed: {error}" });
        }
    }
}
