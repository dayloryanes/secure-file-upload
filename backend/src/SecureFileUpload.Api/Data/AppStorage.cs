namespace SecureFileUpload.Api.Data;

internal sealed class AppStorage(IConfiguration configuration, IHostEnvironment environment) : IDisposable
{
    private FileStream? lease;

    public string Root { get; } = Path.GetFullPath(
        configuration["Storage:Root"] ?? "../../../.local", environment.ContentRootPath);

    public string Quarantine => Path.Combine(Root, "quarantine");

    public void Acquire()
    {
        Directory.CreateDirectory(Quarantine);
        lease = File.Open(Path.Combine(Root, ".instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public string StagingPath(Guid id) => Path.Combine(Quarantine, $"{id:N}.part");

    public string OriginalPath(Guid id) => Path.Combine(Quarantine, $"{id:N}.bin");

    public void Reconcile(IReadOnlySet<Guid> recordedIds)
    {
        foreach (var path in Directory.EnumerateFiles(Quarantine))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (!Guid.TryParseExact(name, "N", out var id))
            {
                continue;
            }

            var extension = Path.GetExtension(path);
            if (extension == ".part" || (extension == ".bin" && !recordedIds.Contains(id)))
            {
                File.Delete(path);
            }
        }
    }

    public void Dispose() => lease?.Dispose();
}
