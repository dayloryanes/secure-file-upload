using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;

namespace SecureFileUpload.IntegrationTests;

public sealed class SessionTests
{
    [Theory]
    [InlineData("user@example.test", "DemoUser!2026", "User", HttpStatusCode.Forbidden)]
    [InlineData("admin@example.test", "DemoAdmin!2026", "Admin", HttpStatusCode.NoContent)]
    public async Task Accounts_sign_in_refresh_and_sign_out(
        string email, string password, string role, HttpStatusCode adminStatus)
    {
        using var data = new TestData();
        await using var app = new TestApp(data.Path, seed: true);
        using var client = CreateClient(app);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/session")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/admin")).StatusCode);

        using var login = await SignInAsync(client, email, password);
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        var cookie = Assert.Single(login.Headers.GetValues("Set-Cookie"),
            value => value.StartsWith("__Host-SecureFileUpload.Session=", StringComparison.Ordinal));
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);

        using var refresh = await client.GetAsync("/api/auth/session");
        var account = await refresh.Content.ReadFromJsonAsync<Account>();
        Assert.Equal(new Account(email, role), account);
        Assert.True(refresh.Headers.CacheControl?.NoStore);
        Assert.Equal(adminStatus, (await client.GetAsync("/api/auth/admin")).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/session")).StatusCode);

        using var logout = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        logout.Headers.Add("X-CSRF-Token", await ReadCsrfAsync(client));
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(logout)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/session")).StatusCode);
    }

    [Fact]
    public async Task Login_requires_a_request_token_and_correct_credentials()
    {
        using var data = new TestData();
        await using var app = new TestApp(data.Path, seed: true);
        using var client = CreateClient(app);

        using var unprotected = await client.PostAsJsonAsync(
            "/api/auth/login", new { email = "user@example.test", password = "DemoUser!2026" });
        Assert.Equal(HttpStatusCode.BadRequest, unprotected.StatusCode);
        using var invalid = await SignInAsync(client, "user@example.test", "incorrect");
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
    }

    [Fact]
    public async Task Demo_seeding_is_opt_in_and_idempotent_on_disk()
    {
        using var data = new TestData();
        await using (var app = new TestApp(data.Path, seed: false))
        using (var client = CreateClient(app))
        {
            using var response = await SignInAsync(client, "user@example.test", "DemoUser!2026");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        for (var startup = 0; startup < 2; startup++)
        {
            await using var app = new TestApp(data.Path, seed: true);
            using var client = CreateClient(app);
            using var response = await SignInAsync(client, "user@example.test", "DemoUser!2026");
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = System.IO.Path.Combine(data.Path, "secure-file-upload.db"),
            Pooling = false,
        }.ToString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM AspNetUsers";
        Assert.Equal(2L, await command.ExecuteScalarAsync());
        command.CommandText = "SELECT COUNT(*) FROM AspNetUserRoles";
        Assert.Equal(2L, await command.ExecuteScalarAsync());
    }

    private static HttpClient CreateClient(TestApp app) => app.CreateClient(new()
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
    });

    private static async Task<HttpResponseMessage> SignInAsync(HttpClient client, string email, string password)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login");
        request.Headers.Add("X-CSRF-Token", await ReadCsrfAsync(client));
        request.Content = JsonContent.Create(new { email, password });
        return await client.SendAsync(request);
    }

    private static async Task<string> ReadCsrfAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<CsrfResponse>("/api/auth/csrf"))!.Token;

    private sealed record Account(string Email, string Role);
    private sealed record CsrfResponse(string Token);

    private sealed class TestApp(string dataPath, bool seed) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Storage:Root"] = dataPath,
                    ["DemoAccounts:Enabled"] = seed.ToString(),
                }));
    }

    private sealed class TestData : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("sfu-session-").FullName;

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(Path, recursive: true);
        }
    }
}
