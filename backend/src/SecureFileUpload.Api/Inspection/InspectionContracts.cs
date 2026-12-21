namespace SecureFileUpload.Api.Inspection;

internal interface IPdfInspector
{
    Task<InspectionResult> InspectAsync(string path, CancellationToken cancellationToken);
}

internal interface IMalwareScanner
{
    Task<InspectionResult> ScanAsync(string path, CancellationToken cancellationToken);
}

internal enum InspectionOutcome
{
    Unavailable,
    Passed,
    Rejected
}

internal sealed record InspectionResult(InspectionOutcome Outcome, string? Reason)
{
    public static InspectionResult Passed() => new(InspectionOutcome.Passed, null);
    public static InspectionResult Rejected(string reason) => new(InspectionOutcome.Rejected, reason);
    public static InspectionResult Unavailable(string reason) => new(InspectionOutcome.Unavailable, reason);
}
