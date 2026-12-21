using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using SecureFileUpload.Api.Data;
using SecureFileUpload.Api.Uploads;

namespace SecureFileUpload.IntegrationTests;

public sealed class DownloadAndStatusTests
{
    [Fact]
    public async Task Only_the_owner_and_admin_can_download_an_approved_original()
    {
        using var data = new TestData();
        await using var app = new TestApp(data.Path);
        using var owner = app.CreateHttpsClient();
        using var admin = app.CreateHttpsClient();
        using var anonymous = app.CreateHttpsClient();
        using var other = app.CreateHttpsClient();
        await UploadTests.SignInAsync(owner, admin: false);
        await UploadTests.SignInAsync(admin, admin: true);
        await SignInAsAnotherUserAsync(app, other);

        var bytes = "%PDF-1.7\nThe original PDF bytes\r\n%%EOF\n"u8.ToArray();
        using var accepted = await UploadTests.UploadAsync(owner, bytes, "report.pdf");
        accepted.EnsureSuccessStatusCode();
        var id = (await accepted.Content.ReadFromJsonAsync<Record>())!.Id;
        var path = $"/api/uploads/{id}/download";

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        foreach (var status in new[] { UploadStatus.Pending, UploadStatus.Inspecting, UploadStatus.Rejected, UploadStatus.InspectionFailed })
        {
            await SetStatusAsync(app, id, status);
            Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(path)).StatusCode);
            Assert.False(Assert.Single((await admin.GetFromJsonAsync<Record[]>("/api/uploads"))!).CanDownload);
        }

        await SetStatusAsync(app, id, UploadStatus.Approved);

        using var download = await owner.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/pdf", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("report.pdf", download.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.True(download.Headers.CacheControl?.NoStore);
        Assert.Equal(bytes, await download.Content.ReadAsByteArrayAsync());
        using var adminDownload = await admin.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, adminDownload.StatusCode);
        Assert.Equal(bytes, await adminDownload.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path)).StatusCode);
        Assert.Empty((await other.GetFromJsonAsync<Record[]>("/api/uploads"))!);
        Assert.True(Assert.Single((await owner.GetFromJsonAsync<Record[]>("/api/uploads"))!).CanDownload);
        Assert.True(Assert.Single((await admin.GetFromJsonAsync<Record[]>("/api/uploads"))!).CanDownload);
    }

    [Fact]
    public async Task Status_subscriptions_notify_the_owner_and_admin_and_require_authentication_and_same_origin()
    {
        using var data = new TestData();
        await using var app = new TestApp(data.Path);
        using var owner = app.CreateHttpsClient();
        using var admin = app.CreateHttpsClient();
        using var other = app.CreateHttpsClient();
        using var anonymous = app.CreateHttpsClient();
        var ownerCookie = await UploadTests.SignInAsync(owner, admin: false);
        var adminCookie = await UploadTests.SignInAsync(admin, admin: true);

        var otherCookie = await SignInAsAnotherUserAsync(app, other);

        var negotiate = UploadStatusHub.Path + "/negotiate?negotiateVersion=1";
        using var crossOrigin = new HttpRequestMessage(HttpMethod.Post, negotiate);
        crossOrigin.Headers.Add("Origin", "https://other.example.test");
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.SendAsync(crossOrigin)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(negotiate, null)).StatusCode);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var ownerHub = Connect(app, ownerCookie);
        await using var adminHub = Connect(app, adminCookie);
        await using var otherHub = Connect(app, otherCookie);
        var ownerChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var adminChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var otherChanges = 0;
        using var ownerUpdate = ownerHub.On("UploadsChanged", () => ownerChanged.TrySetResult());
        using var adminUpdate = adminHub.On("UploadsChanged", () => adminChanged.TrySetResult());
        using var otherUpdate = otherHub.On("UploadsChanged", () => Interlocked.Increment(ref otherChanges));
        await Task.WhenAll(ownerHub.StartAsync(timeout.Token), adminHub.StartAsync(timeout.Token),
            otherHub.StartAsync(timeout.Token));

        using var accepted = await UploadTests.UploadAsync(owner, "%PDF-1.7\n"u8.ToArray(), "owner.pdf");
        accepted.EnsureSuccessStatusCode();
        await Task.WhenAll(ownerChanged.Task, adminChanged.Task).WaitAsync(timeout.Token);
        Assert.Equal(0, Volatile.Read(ref otherChanges));

        await otherHub.StopAsync(timeout.Token);
        using var disconnected = await UploadTests.UploadAsync(other, "%PDF-1.7\n"u8.ToArray(), "while-offline.pdf");
        disconnected.EnsureSuccessStatusCode();
        await otherHub.StartAsync(timeout.Token);
        var authoritative = Assert.Single((await other.GetFromJsonAsync<Record[]>("/api/uploads"))!);
        Assert.Equal("while-offline.pdf", authoritative.Name);
    }

    private static async Task<string> SignInAsAnotherUserAsync(TestApp app, HttpClient client)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var another = new IdentityUser { UserName = "another@example.test", Email = "another@example.test" };
        Assert.True((await users.CreateAsync(another, "AnotherUser!2026")).Succeeded);
        Assert.True((await users.AddToRoleAsync(another, "User")).Succeeded);
        return await UploadTests.SignInAsync(client, "another@example.test", "AnotherUser!2026");
    }

    private static HubConnection Connect(TestApp app, string cookie) => new HubConnectionBuilder()
        .WithUrl(new Uri("https://localhost" + UploadStatusHub.Path), options =>
        {
            options.Transports = HttpTransportType.LongPolling;
            options.HttpMessageHandlerFactory = _ => new CookieHandler(app.Server.CreateHandler(), cookie);
        })
        .Build();

    private static async Task SetStatusAsync(TestApp app, Guid id, UploadStatus status)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var record = (await db.Uploads.FindAsync(id))!;
        record.Status = status;
        await db.SaveChangesAsync();
    }

    private sealed record Record(Guid Id, string Name, bool CanDownload);

    private sealed class CookieHandler(HttpMessageHandler inner, string cookie) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
            return base.SendAsync(request, cancellationToken);
        }
    }
}
