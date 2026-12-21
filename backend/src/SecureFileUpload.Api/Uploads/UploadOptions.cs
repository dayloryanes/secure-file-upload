namespace SecureFileUpload.Api.Uploads;

internal sealed class UploadOptions
{
    public const int MultipartOverhead = 64 * 1024;

    public int MaxBytes { get; init; } = 25 * 1024 * 1024;
}
