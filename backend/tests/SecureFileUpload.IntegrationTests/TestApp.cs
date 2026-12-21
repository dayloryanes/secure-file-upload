using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace SecureFileUpload.IntegrationTests;

internal sealed class TestApp(string dataPath, bool seed = true, int maxUploadBytes = 64, Action<IServiceCollection>? configure = null) : WebApplicationFactory<Program>
{
    public HttpClient CreateHttpsClient() => CreateClient(new()
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
    });

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Storage:Root"] = dataPath,
                ["DemoAccounts:Enabled"] = seed.ToString(),
                ["Uploads:MaxBytes"] = maxUploadBytes.ToString(),
                ["Inspection:PollInterval"] = "00:00:00.050",
                ["Inspection:RetryDelay"] = "00:00:00",
            }));
        if (configure is not null)
        {
            builder.ConfigureTestServices(configure);
        }
    }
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
