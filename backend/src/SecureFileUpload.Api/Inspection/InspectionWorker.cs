using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SecureFileUpload.Api.Data;
using SecureFileUpload.Api.Uploads;

namespace SecureFileUpload.Api.Inspection;

internal sealed class InspectionWorker(
    IServiceScopeFactory scopes, InspectionWakeup wakeup, AppStorage storage, IOptions<InspectionOptions> options,
    IEnumerable<IPdfInspector> pdfInspectors, IEnumerable<IMalwareScanner> malwareScanners,
    UploadStatusPublisher statusPublisher, ILogger<InspectionWorker> logger) : BackgroundService
{
    private const int MaxAttempts = 3;
    private readonly InspectionOptions settings = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pdf = pdfInspectors.SingleOrDefault();
        var malware = malwareScanners.SingleOrDefault();
        if (pdf is null || malware is null)
        {
            logger.LogInformation("Inspection is waiting for both providers to be registered.");
            return;
        }

        var recover = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (recover)
                {
                    await RecoverAsync(stoppingToken);
                    recover = false;
                }

                await RetryCleanupAsync(stoppingToken);
                while (await ProcessNextAsync(pdf, malware, stoppingToken))
                {
                }
            }
            catch (Exception error) when (error is DbUpdateException or System.Data.Common.DbException)
            {
                logger.LogError(error, "Inspection database operation failed and will be retried.");
                recover = true;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            await wakeup.WaitAsync(settings.PollInterval, stoppingToken);
        }
    }

    private async Task RecoverAsync(CancellationToken stoppingToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var interrupted = await db.Uploads.Where(record => record.Status == UploadStatus.Inspecting)
            .ToListAsync(stoppingToken);
        foreach (var record in interrupted)
        {
            SetUnavailable(record, "Inspection was interrupted.");
            if (record.Status == UploadStatus.Pending)
            {
                record.NextAttemptUtc = null;
            }
        }

        await db.SaveChangesAsync(stoppingToken);
    }

    private async Task<bool> ProcessNextAsync(
        IPdfInspector pdf, IMalwareScanner malware, CancellationToken stoppingToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;
        var record = await db.Uploads
            .Where(item => item.Status == UploadStatus.Pending && (item.NextAttemptUtc == null || item.NextAttemptUtc <= now))
            .OrderBy(item => item.CreatedUtc).ThenBy(item => item.Id)
            .FirstOrDefaultAsync(stoppingToken);
        if (record is null)
        {
            return false;
        }

        record.Status = UploadStatus.Inspecting;
        record.Attempts++;
        record.NextAttemptUtc = null;
        await db.SaveChangesAsync(stoppingToken);

        var result = await InspectAsync(pdf, malware, storage.OriginalPath(record.Id), stoppingToken);
        stoppingToken.ThrowIfCancellationRequested();
        switch (result.Outcome)
        {
            case InspectionOutcome.Passed:
                record.Status = UploadStatus.Approved;
                record.InspectionNote = null;
                break;
            case InspectionOutcome.Rejected:
                record.Status = UploadStatus.Rejected;
                record.InspectionNote = result.Reason;
                record.CleanupPending = true;
                break;
            default:
                SetUnavailable(record, result.Reason ?? "Inspection could not be completed.");
                break;
        }

        await db.SaveChangesAsync(stoppingToken);
        await statusPublisher.NotifyAsync(record.OwnerId);
        if (record.CleanupPending && TryDeleteRejected(record.Id))
        {
            record.CleanupPending = false;
            await db.SaveChangesAsync(stoppingToken);
        }

        return true;
    }

    private async Task<InspectionResult> InspectAsync(
        IPdfInspector pdf, IMalwareScanner malware, string path, CancellationToken stoppingToken)
    {
        if (!File.Exists(path))
        {
            return InspectionResult.Unavailable("Original file unavailable.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(settings.AttemptTimeout);
        try
        {
            var pdfResult = await pdf.InspectAsync(path, timeout.Token);
            var result = pdfResult.Outcome == InspectionOutcome.Passed
                ? await malware.ScanAsync(path, timeout.Token)
                : pdfResult;
            return timeout.IsCancellationRequested
                ? InspectionResult.Unavailable("Inspection timed out.")
                : result;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "An inspection provider failed.");
            return InspectionResult.Unavailable("An inspection provider was unavailable.");
        }
    }

    private void SetUnavailable(UploadRecord record, string reason)
    {
        record.InspectionNote = reason;
        var exhausted = record.Attempts >= MaxAttempts;
        record.Status = exhausted ? UploadStatus.InspectionFailed : UploadStatus.Pending;
        record.NextAttemptUtc = exhausted ? null : DateTime.UtcNow + settings.RetryDelay;
    }

    private async Task RetryCleanupAsync(CancellationToken stoppingToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rejected = await db.Uploads.Where(record => record.Status == UploadStatus.Rejected && record.CleanupPending)
            .ToListAsync(stoppingToken);
        foreach (var record in rejected)
        {
            stoppingToken.ThrowIfCancellationRequested();
            if (TryDeleteRejected(record.Id))
            {
                record.CleanupPending = false;
            }
        }

        await db.SaveChangesAsync(stoppingToken);
    }

    private bool TryDeleteRejected(Guid id)
    {
        try
        {
            File.Delete(storage.OriginalPath(id));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Rejected upload {UploadId} could not be deleted and will be retried.", id);
            return false;
        }
    }
}
