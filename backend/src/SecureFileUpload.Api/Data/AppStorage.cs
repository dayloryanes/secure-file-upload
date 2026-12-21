namespace SecureFileUpload.Api.Data;

internal sealed class AppStorage(IConfiguration configuration, IWebHostEnvironment environment) : IDisposable
{
    private FileStream? lease;

    public string Root { get; } = Path.GetFullPath(
        configuration["Storage:Root"] ?? "../../../.local", environment.ContentRootPath);

    public string Quarantine => Path.Combine(Root, "quarantine");

    public void Acquire()
    {
        var webRoot = environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot");
        var relativeToWebRoot = Path.GetRelativePath(webRoot, Root);
        if (!Path.IsPathRooted(relativeToWebRoot) && relativeToWebRoot != ".." &&
            !relativeToWebRoot.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Private storage must be outside the public web root.");
        }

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
