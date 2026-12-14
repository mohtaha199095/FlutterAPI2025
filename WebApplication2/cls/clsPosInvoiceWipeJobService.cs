using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace WebApplication2.cls
{
    public enum PosInvoiceWipeJobStatus
    {
        Idle = 0,
        Queued = 1,
        Running = 2,
        Completed = 3,
        Failed = 4,
    }

    public class PosInvoiceWipeJobState
    {
        public string JobId { get; set; } = "";
        public string Status { get; set; } = nameof(PosInvoiceWipeJobStatus.Idle);
        public int CompanyID { get; set; }
        public int UserID { get; set; }
        public DateTime FromDate { get; set; }
        public DateTime ToDate { get; set; }
        public int Total { get; set; }
        public int Done { get; set; }
        public int FailedCount { get; set; }
        public string CurrentInvoiceGuid { get; set; } = "";
        public string Message { get; set; } = "";
        public DateTime? StartedAtUtc { get; set; }
        public DateTime? FinishedAtUtc { get; set; }
        public bool IsActive =>
            Status == nameof(PosInvoiceWipeJobStatus.Queued) ||
            Status == nameof(PosInvoiceWipeJobStatus.Running);
    }

    class PosInvoiceWipeJobRequest
    {
        public string JobId { get; set; }
        public int CompanyID { get; set; }
        public int UserID { get; set; }
        public DateTime FromDate { get; set; }
        public DateTime ToDate { get; set; }
        public string ConfirmPhrase { get; set; }
        public List<string> Guids { get; set; }
    }

    /// <summary>
    /// Server-side POS invoice wipe (Close Test Period). HTTP only starts/polls;
    /// work runs in <see cref="PosInvoiceWipeWorker"/>. One active job per company.
    /// </summary>
    public class clsPosInvoiceWipeJobService
    {
        readonly Channel<PosInvoiceWipeJobRequest> _queue =
            Channel.CreateUnbounded<PosInvoiceWipeJobRequest>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
            });

        readonly ConcurrentDictionary<int, PosInvoiceWipeJobState> _byCompany =
            new ConcurrentDictionary<int, PosInvoiceWipeJobState>();

        readonly object _startLock = new object();
        readonly ILogger<clsPosInvoiceWipeJobService> _logger;

        public clsPosInvoiceWipeJobService(ILogger<clsPosInvoiceWipeJobService> logger)
        {
            _logger = logger;
        }

        internal ChannelReader<PosInvoiceWipeJobRequest> Jobs => _queue.Reader;

        public ApiResponse<PosInvoiceWipeJobState> GetStatus(int companyId, int userId)
        {
            if (!new clsEmployee().IsEmployeeAdmin(userId, companyId))
                return ApiResponse<PosInvoiceWipeJobState>.Fail("Only admin users can view POS invoice wipe status.");

            if (_byCompany.TryGetValue(companyId, out var state))
                return ApiResponse<PosInvoiceWipeJobState>.Ok(Clone(state), "OK");

            return ApiResponse<PosInvoiceWipeJobState>.Ok(new PosInvoiceWipeJobState
            {
                Status = nameof(PosInvoiceWipeJobStatus.Idle),
                CompanyID = companyId,
                Message = "No wipe job.",
            }, "OK");
        }

        public ApiResponse<PosInvoiceWipeJobState> Start(
            int companyId, int userId, DateTime fromDate, DateTime toDate, string confirmPhrase)
        {
            var header = new clsInvoiceHeader();

            if (!new clsEmployee().IsEmployeeAdmin(userId, companyId))
                return ApiResponse<PosInvoiceWipeJobState>.Fail("Only admin users can wipe POS invoices.");

            if (!string.Equals(
                    Simulate.String(confirmPhrase).Trim(),
                    clsInvoiceHeader.PosInvoiceWipeConfirmPhrase,
                    StringComparison.Ordinal))
                return ApiResponse<PosInvoiceWipeJobState>.Fail("Confirmation phrase is incorrect.");

            var listResult = header.ListPosInvoiceWipeGuids(companyId, userId, fromDate, toDate);
            if (!listResult.Success)
                return ApiResponse<PosInvoiceWipeJobState>.Fail(listResult.Message);

            var guids = listResult.Data?.Guids ?? new List<string>();
            string jobId = Guid.NewGuid().ToString("N");

            lock (_startLock)
            {
                if (_byCompany.TryGetValue(companyId, out var existing) && existing.IsActive)
                {
                    return ApiResponse<PosInvoiceWipeJobState>.Fail(
                        "A POS invoice wipe job is already running for this company. " +
                        $"Progress: {existing.Done}/{existing.Total}.");
                }

                var state = new PosInvoiceWipeJobState
                {
                    JobId = jobId,
                    Status = guids.Count == 0
                        ? nameof(PosInvoiceWipeJobStatus.Completed)
                        : nameof(PosInvoiceWipeJobStatus.Queued),
                    CompanyID = companyId,
                    UserID = userId,
                    FromDate = Simulate.StringToDate(fromDate).Date,
                    ToDate = Simulate.StringToDate(toDate).Date,
                    Total = guids.Count,
                    Done = 0,
                    FailedCount = 0,
                    Message = guids.Count == 0
                        ? "No POS invoices in range."
                        : "Queued.",
                    StartedAtUtc = DateTime.UtcNow,
                    FinishedAtUtc = guids.Count == 0 ? DateTime.UtcNow : null,
                };
                _byCompany[companyId] = state;

                if (guids.Count == 0)
                    return ApiResponse<PosInvoiceWipeJobState>.Ok(Clone(state), state.Message);

                var request = new PosInvoiceWipeJobRequest
                {
                    JobId = jobId,
                    CompanyID = companyId,
                    UserID = userId,
                    FromDate = state.FromDate,
                    ToDate = state.ToDate,
                    ConfirmPhrase = clsInvoiceHeader.PosInvoiceWipeConfirmPhrase,
                    Guids = new List<string>(guids),
                };

                if (!_queue.Writer.TryWrite(request))
                {
                    state.Status = nameof(PosInvoiceWipeJobStatus.Failed);
                    state.Message = "Failed to queue wipe job.";
                    state.FinishedAtUtc = DateTime.UtcNow;
                    return ApiResponse<PosInvoiceWipeJobState>.Fail(state.Message);
                }

                return ApiResponse<PosInvoiceWipeJobState>.Ok(Clone(state), "Wipe job started in background.");
            }
        }

        const int WipeBatchSize = 25;
        const int WipeBatchMaxAttempts = 3;

        internal async Task ProcessAsync(PosInvoiceWipeJobRequest job, CancellationToken stoppingToken)
        {
            if (job == null) return;

            Update(job.CompanyID, job.JobId, s =>
            {
                s.Status = nameof(PosInvoiceWipeJobStatus.Running);
                s.Message = "Running.";
                s.StartedAtUtc ??= DateTime.UtcNow;
            });

            var header = new clsInvoiceHeader();
            int hardFailures = 0;
            string lastError = "";

            try
            {
                for (int offset = 0; offset < job.Guids.Count; offset += WipeBatchSize)
                {
                    if (stoppingToken.IsCancellationRequested)
                    {
                        Update(job.CompanyID, job.JobId, s =>
                        {
                            s.Status = nameof(PosInvoiceWipeJobStatus.Failed);
                            s.Message = $"Stopped by server shutdown after {s.Done}/{s.Total}.";
                            s.FinishedAtUtc = DateTime.UtcNow;
                        });
                        return;
                    }

                    int take = Math.Min(WipeBatchSize, job.Guids.Count - offset);
                    var batch = job.Guids.GetRange(offset, take);

                    Update(job.CompanyID, job.JobId, s =>
                    {
                        s.CurrentInvoiceGuid = batch[0];
                        s.Message = $"Deleting batch {offset + 1}-{offset + take} / {s.Total}…";
                    });

                    bool batchOk = false;
                    for (int attempt = 1; attempt <= WipeBatchMaxAttempts; attempt++)
                    {
                        try
                        {
                            var batchResult = header.WipePosInvoicesBatch(
                                job.CompanyID,
                                job.UserID,
                                batch,
                                job.ConfirmPhrase,
                                skipAuth: true);

                            if (batchResult.Success)
                            {
                                int deleted = batchResult.Data?.DeletedCount ?? 0;
                                // Count progress by batch size (already-removed invoices still advance progress).
                                Update(job.CompanyID, job.JobId, s =>
                                {
                                    s.Done = Math.Min(s.Total, offset + take);
                                    s.Message = $"Deleted {s.Done}/{s.Total} (last batch removed {deleted})…";
                                });
                                batchOk = true;
                                break;
                            }

                            lastError = batchResult.Message;
                            _logger.LogWarning(
                                "POS wipe job {JobId} batch @{Offset} attempt {Attempt} failed: {Message}",
                                job.JobId, offset, attempt, batchResult.Message);
                        }
                        catch (Exception ex)
                        {
                            lastError = ex.Message;
                            _logger.LogWarning(
                                ex,
                                "POS wipe job {JobId} batch @{Offset} attempt {Attempt} threw.",
                                job.JobId, offset, attempt);
                        }

                        // Brief pause before retry — connection pool / SQL may recover.
                        await Task.Delay(500 * attempt, CancellationToken.None);
                    }

                    if (!batchOk)
                    {
                        // Fall back to one-invoice deletes so one bad row does not stop 25k.
                        int oneOk = 0;
                        foreach (string guid in batch)
                        {
                            if (stoppingToken.IsCancellationRequested) break;
                            try
                            {
                                var one = header.WipePosInvoicesBatch(
                                    job.CompanyID,
                                    job.UserID,
                                    new List<string> { guid },
                                    job.ConfirmPhrase,
                                    skipAuth: true);
                                if (one.Success)
                                {
                                    oneOk++;
                                }
                                else
                                {
                                    hardFailures++;
                                    lastError = one.Message;
                                    _logger.LogWarning(
                                        "POS wipe job {JobId} single {Guid} failed: {Message}",
                                        job.JobId, guid, one.Message);
                                }
                            }
                            catch (Exception ex)
                            {
                                hardFailures++;
                                lastError = ex.Message;
                                _logger.LogWarning(ex, "POS wipe job {JobId} single {Guid} threw.", job.JobId, guid);
                            }

                            Update(job.CompanyID, job.JobId, s =>
                            {
                                s.Done = Math.Min(s.Total, s.Done + 1);
                                s.FailedCount = hardFailures;
                                s.CurrentInvoiceGuid = guid;
                                s.Message = $"Deleted {s.Done}/{s.Total} (fallback)…";
                            });
                        }

                        if (oneOk == 0 && batch.Count > 0)
                        {
                            Update(job.CompanyID, job.JobId, s =>
                            {
                                s.FailedCount = hardFailures;
                                s.Status = nameof(PosInvoiceWipeJobStatus.Failed);
                                s.Message =
                                    $"Wipe failed after {s.Done}/{s.Total}: {lastError}";
                                s.FinishedAtUtc = DateTime.UtcNow;
                            });
                            return;
                        }
                    }

                    await Task.Yield();
                }

                Update(job.CompanyID, job.JobId, s =>
                {
                    s.FailedCount = hardFailures;
                    s.CurrentInvoiceGuid = "";
                    s.FinishedAtUtc = DateTime.UtcNow;
                    if (hardFailures > 0)
                    {
                        s.Status = nameof(PosInvoiceWipeJobStatus.Completed);
                        s.Message =
                            $"Deleted {s.Done} test POS invoices with {hardFailures} invoice error(s). Last: {lastError}";
                    }
                    else
                    {
                        s.Status = nameof(PosInvoiceWipeJobStatus.Completed);
                        s.Message = $"Deleted {s.Done} test POS invoices.";
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "POS invoice wipe job {JobId} crashed.", job.JobId);
                Update(job.CompanyID, job.JobId, s =>
                {
                    s.Status = nameof(PosInvoiceWipeJobStatus.Failed);
                    s.Message = $"Wipe failed after {s.Done}/{s.Total}: {ex.Message}";
                    s.FinishedAtUtc = DateTime.UtcNow;
                });
            }
        }

        void Update(int companyId, string jobId, Action<PosInvoiceWipeJobState> mutate)
        {
            if (!_byCompany.TryGetValue(companyId, out var state)) return;
            lock (state)
            {
                if (!string.Equals(state.JobId, jobId, StringComparison.Ordinal)) return;
                mutate(state);
            }
        }

        static PosInvoiceWipeJobState Clone(PosInvoiceWipeJobState s)
        {
            lock (s)
            {
                return new PosInvoiceWipeJobState
                {
                    JobId = s.JobId,
                    Status = s.Status,
                    CompanyID = s.CompanyID,
                    UserID = s.UserID,
                    FromDate = s.FromDate,
                    ToDate = s.ToDate,
                    Total = s.Total,
                    Done = s.Done,
                    FailedCount = s.FailedCount,
                    CurrentInvoiceGuid = s.CurrentInvoiceGuid,
                    Message = s.Message,
                    StartedAtUtc = s.StartedAtUtc,
                    FinishedAtUtc = s.FinishedAtUtc,
                };
            }
        }
    }

    public class PosInvoiceWipeWorker : BackgroundService
    {
        readonly clsPosInvoiceWipeJobService _service;
        readonly ILogger<PosInvoiceWipeWorker> _logger;

        public PosInvoiceWipeWorker(
            clsPosInvoiceWipeJobService service,
            ILogger<PosInvoiceWipeWorker> logger)
        {
            _service = service;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await foreach (var job in _service.Jobs.ReadAllAsync(stoppingToken))
                {
                    try
                    {
                        // One job at a time — do not fire-and-forget parallel wipes.
                        await _service.ProcessAsync(job, stoppingToken);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "POS invoice wipe worker error for job {JobId}.", job?.JobId);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
        }
    }
}
