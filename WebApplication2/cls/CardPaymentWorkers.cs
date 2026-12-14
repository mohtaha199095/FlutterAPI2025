using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace WebApplication2.cls
{
    /// <summary>Drains the card payment queue; each payment runs in its own task (per-terminal lock inside the service).</summary>
    public class CardPaymentWorker : BackgroundService
    {
        readonly clsCardPaymentService _service;

        public CardPaymentWorker(clsCardPaymentService service)
        {
            _service = service;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await foreach (CardPaymentJob job in _service.Jobs.ReadAllAsync(stoppingToken))
                    _ = Task.Run(() => _service.ProcessAsync(job, stoppingToken), CancellationToken.None);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
        }
    }

    /// <summary>
    /// Every minute: fails Created payments never sent (restart), turns stuck Sent/AwaitingCard into Unknown,
    /// and retries status enquiry for Unknown payments (up to the auto-recovery limit, then supervisor review).
    /// </summary>
    public class PaymentRecoveryWorker : BackgroundService
    {
        readonly clsCardPaymentService _service;
        readonly ILogger<PaymentRecoveryWorker> _logger;

        public PaymentRecoveryWorker(clsCardPaymentService service, ILogger<PaymentRecoveryWorker> logger)
        {
            _service = service;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
                while (!stoppingToken.IsCancellationRequested)
                {
                    foreach (int companyId in SafeCompanies(_logger))
                    {
                        try
                        {
                            await _service.RecoverStuckAsync(companyId, stoppingToken);
                        }
                        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                        {
                            _logger.LogWarning(ex, "Card payment recovery failed for company {CompanyID}.", companyId);
                        }
                    }
                    await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
        }

        internal static int[] SafeCompanies(ILogger logger)
        {
            try
            {
                return clsCardTerminalCompany.SelectAll().ToArray();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not read card terminal company registry.");
                return Array.Empty<int>();
            }
        }
    }

    /// <summary>Every minute: flags Approved payments not linked to an invoice after <see cref="clsCardPaymentService.OrphanMinutes"/> minutes.</summary>
    public class OrphanPaymentWorker : BackgroundService
    {
        readonly clsCardPaymentService _service;
        readonly ILogger<OrphanPaymentWorker> _logger;

        public OrphanPaymentWorker(clsCardPaymentService service, ILogger<OrphanPaymentWorker> logger)
        {
            _service = service;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(40), stoppingToken);
                while (!stoppingToken.IsCancellationRequested)
                {
                    foreach (int companyId in PaymentRecoveryWorker.SafeCompanies(_logger))
                    {
                        try
                        {
                            await _service.FlagOrphansAsync(companyId);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Orphan card payment check failed for company {CompanyID}.", companyId);
                        }
                    }
                    await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
        }
    }
}
