using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;

namespace SecureFileUpload.IntegrationTests;

internal sealed class TestApp(string dataPath, bool seed = true, int maxUploadBytes = 64) : WebApplicationFactory<Program>
{
    public HttpClient CreateHttpsClient() => CreateClient(new()
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
    });

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Storage:Root"] = dataPath,
                ["DemoAccounts:Enabled"] = seed.ToString(),
                ["Uploads:MaxBytes"] = maxUploadBytes.ToString(),
            }));
}

internal sealed class TestData : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("sfu-test-").FullName;

    public void Dispose()
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = System.IO.Path.Combine(Path, "secure-file-upload.db"),
        }.ToString());
        SqliteConnection.ClearPool(connection);
        Directory.Delete(Path, recursive: true);
    }
}
