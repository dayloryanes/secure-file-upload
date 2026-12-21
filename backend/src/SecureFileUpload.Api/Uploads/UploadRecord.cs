namespace SecureFileUpload.Api.Uploads;

internal sealed class UploadRecord
{
    public Guid Id { get; init; }
    public required string OwnerId { get; init; }
    public required string OriginalName { get; init; }
    public long Size { get; init; }
    public DateTime CreatedUtc { get; init; }
    public UploadStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTime? NextAttemptUtc { get; set; }
    public string? InspectionNote { get; set; }
    public bool CleanupPending { get; set; }
}

internal enum UploadStatus
{
    Pending,
    Inspecting,
    Approved,
    Rejected,
    InspectionFailed
}

internal sealed record UploadView(Guid Id, string OwnerId, string Name, long Size, DateTime CreatedUtc, string Status, bool CanDownload)
{
    public static UploadView From(UploadRecord record, string? caller) => new(
        record.Id, record.OwnerId, record.OriginalName, record.Size, record.CreatedUtc, record.Status.ToString(),
        record.OwnerId == caller && record.Status == UploadStatus.Approved);
}
