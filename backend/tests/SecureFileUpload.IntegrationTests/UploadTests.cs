using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;

namespace SecureFileUpload.IntegrationTests;

public sealed class UploadTests
{
    [Fact]
    public async Task Upload_persists_original_bytes_and_restricts_status_to_owner_or_admin()
    {
        using var data = new TestData();
        await using var app = new TestApp(data.Path);
        using var user = app.CreateHttpsClient();
        using var admin = app.CreateHttpsClient();
        using var anonymous = app.CreateHttpsClient();
        await SignInAsync(user, admin: false);
        await SignInAsync(admin, admin: true);

        var original = "%PDF-1.7\nOriginal bytes\n%%EOF\n"u8.ToArray();
        using var accepted = await UploadAsync(user, original, "../report.PDF");
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var record = (await accepted.Content.ReadFromJsonAsync<Record>())!;
        Assert.Equal("report.PDF", record.Name);
        Assert.Equal("Pending", record.Status);
        Assert.Equal(original.Length, record.Size);
        var path = System.IO.Path.Combine(data.Path, "quarantine", $"{record.Id:N}.bin");
        Assert.Equal(original, await File.ReadAllBytesAsync(path));

        using var uploadedByAdmin = await UploadAsync(admin, original, "admin.pdf");
        Assert.Equal(HttpStatusCode.Accepted, uploadedByAdmin.StatusCode);
        var adminRecord = (await uploadedByAdmin.Content.ReadFromJsonAsync<Record>())!;
        Assert.NotEqual(record.OwnerId, adminRecord.OwnerId);

        var visibleToUser = (await user.GetFromJsonAsync<Record[]>("/api/uploads"))!;
        Assert.Equal(record, Assert.Single(visibleToUser));
        var visibleToAdmin = (await admin.GetFromJsonAsync<Record[]>("/api/uploads"))!;
        Assert.Equal(2, visibleToAdmin.Length);
        Assert.Contains(record, visibleToAdmin);
        Assert.Contains(adminRecord, visibleToAdmin);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/uploads")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await UploadAsync(anonymous, original, "anonymous.pdf", csrf: false)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync($"/api/uploads/{record.Id}/download")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/quarantine/{record.Id:N}.bin")).StatusCode);
    }

    [Fact]
    public async Task Upload_rejects_wrong_format_extra_files_oversize_missing_csrf_and_truncated_multipart()
    {
        using var data = new TestData();
        await using var app = new TestApp(data.Path);
        using var client = app.CreateHttpsClient();
        await SignInAsync(client, admin: false);
        var pdf = "%PDF-1.7\n"u8.ToArray();

        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(client, pdf, "report.exe")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(client, "not a PDF"u8.ToArray(), "report.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(client, pdf, "one.pdf", extra: true)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(client, pdf, "report.pdf", csrf: false)).StatusCode);

        using var truncated = new HttpRequestMessage(HttpMethod.Post, "/api/uploads");
        truncated.Content = new StringContent(
            "--truncated\r\nContent-Disposition: form-data; name=file; filename=report.pdf\r\n\r\n%PDF-1.7",
            Encoding.UTF8);
        truncated.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=truncated");
        truncated.Headers.Add("X-CSRF-Token", await ReadCsrfAsync(client));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(truncated)).StatusCode);

        var oversized = new byte[65];
        pdf.CopyTo(oversized, 0);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await UploadAsync(client, oversized, "large.pdf")).StatusCode);
        Assert.Empty(await client.GetFromJsonAsync<Record[]>("/api/uploads") ?? []);
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(data.Path, "quarantine")));

        Assert.Equal(HttpStatusCode.Accepted, (await UploadAsync(client, oversized[..64], "limit.pdf")).StatusCode);
    }

    [Fact]
    public async Task Restart_removes_unrecorded_and_partial_files_but_keeps_persisted_uploads()
    {
        using var data = new TestData();
        Guid retained;
        var original = "%PDF-1.7\n"u8.ToArray();
        await using (var app = new TestApp(data.Path))
        using (var client = app.CreateHttpsClient())
        {
            await SignInAsync(client, admin: false);
            using var accepted = await UploadAsync(client, original, "retained.pdf");
            accepted.EnsureSuccessStatusCode();
            retained = (await accepted.Content.ReadFromJsonAsync<Record>())!.Id;
        }

        var quarantine = System.IO.Path.Combine(data.Path, "quarantine");
        await File.WriteAllBytesAsync(System.IO.Path.Combine(quarantine, $"{Guid.NewGuid():N}.bin"), original);
        await File.WriteAllBytesAsync(System.IO.Path.Combine(quarantine, $"{Guid.NewGuid():N}.part"), original);

        await using var restarted = new TestApp(data.Path);
        using var restartedClient = restarted.CreateHttpsClient();
        await SignInAsync(restartedClient, admin: false);
        Assert.Equal(retained, Assert.Single((await restartedClient.GetFromJsonAsync<Record[]>("/api/uploads"))!).Id);
        var path = Assert.Single(Directory.GetFiles(quarantine));
        Assert.Equal($"{retained:N}.bin", System.IO.Path.GetFileName(path));
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
    }

    internal static async Task<HttpResponseMessage> UploadAsync(
        HttpClient client, byte[] bytes, string name, bool extra = false, bool csrf = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/uploads");
        using var content = new MultipartFormDataContent();
        using var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new("text/plain");
        content.Add(file, "file", name);
        if (extra)
        {
            content.Add(new ByteArrayContent(bytes), "file", "extra.pdf");
        }

        request.Content = content;
        if (csrf)
        {
            request.Headers.Add("X-CSRF-Token", await ReadCsrfAsync(client));
        }

        return await client.SendAsync(request);
    }

    internal static Task<string> SignInAsync(HttpClient client, bool admin) => SignInAsync(client,
        admin ? "admin@example.test" : "user@example.test",
        admin ? "DemoAdmin!2026" : "DemoUser!2026");

    internal static async Task<string> SignInAsync(HttpClient client, string email, string password)
    {
        using var login = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login");
        login.Headers.Add("X-CSRF-Token", await ReadCsrfAsync(client));
        login.Content = JsonContent.Create(new { email, password });
        using var response = await client.SendAsync(login);
        response.EnsureSuccessStatusCode();
        return response.Headers.GetValues("Set-Cookie")
            .Single(value => value.StartsWith("__Host-SecureFileUpload.Session=", StringComparison.Ordinal))
            .Split(';', 2)[0];
    }

    private static async Task<string> ReadCsrfAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<CsrfResponse>("/api/auth/csrf"))!.Token;

    private sealed record CsrfResponse(string Token);
    private sealed record Record(Guid Id, string OwnerId, string Name, int Size, string Status);
}
