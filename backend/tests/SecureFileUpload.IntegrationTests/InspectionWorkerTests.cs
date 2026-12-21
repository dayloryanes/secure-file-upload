using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using SecureFileUpload.Api.Data;
using SecureFileUpload.Api.Inspection;
using SecureFileUpload.Api.Uploads;

namespace SecureFileUpload.IntegrationTests;

public sealed class InspectionWorkerTests
{
    [Fact]
    public async Task Interrupted_inspection_is_recovered_once_despite_duplicate_wakeups()
    {
        using var data = new TestData();
        var interrupted = new PdfProbe(Stall);
        Guid id;

        await using (var first = new TestApp(data.Path, configure: Configure(interrupted, new MalwareProbe())))
        {
            using var client = first.CreateHttpsClient();
            id = await UploadAsync(client);
            await interrupted.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var record = await ReadRecordAsync(first, id);
            Assert.Equal(UploadStatus.Inspecting, record.Status);
            Assert.Equal(1, record.Attempts);
        }

        var continueInspection = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pdf = new PdfProbe(async (_, token) =>
        {
            await continueInspection.Task.WaitAsync(token);
            return InspectionResult.Passed();
        });

        var malware = new MalwareProbe();
        await using var restarted = new TestApp(data.Path, configure: Configure(pdf, malware));
        using var restartedClient = restarted.CreateHttpsClient();
        await pdf.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var wakeup = restarted.Services.GetRequiredService<InspectionWakeup>();
        for (var index = 0; index < 50; index++)
        {
            wakeup.Signal();
        }

        continueInspection.SetResult();
        var approved = await WaitForAsync(restarted, id, record => record.Status == UploadStatus.Approved);
        Assert.Equal(2, approved.Attempts);
        Assert.Equal(1, pdf.Calls);
        Assert.Equal(1, malware.Calls);
        Assert.True(File.Exists(OriginalPath(data, id)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await restartedClient.GetAsync($"/api/uploads/{id}/download")).StatusCode);
    }

    [Fact]
    public async Task Operational_failure_stops_after_three_attempts_and_preserves_the_original()
    {
        using var data = new TestData();
        var pdf = new PdfProbe((_, _) => Task.FromResult(InspectionResult.Passed()));
        var malware = new MalwareProbe(InspectionResult.Unavailable("Scanner unreachable."));
        await using var app = new TestApp(data.Path, configure: Configure(pdf, malware));
        using var client = app.CreateHttpsClient();
        var id = await UploadAsync(client);

        var failed = await WaitForAsync(app, id, record => record.Status == UploadStatus.InspectionFailed);
        Assert.Equal(3, failed.Attempts);
        Assert.Equal(3, pdf.Calls);
        Assert.Equal(3, malware.Calls);
        Assert.Equal("Scanner unreachable.", failed.InspectionNote);
        Assert.False(failed.CleanupPending);
        Assert.Equal("%PDF-1.7\n"u8.ToArray(), await File.ReadAllBytesAsync(OriginalPath(data, id)));
    }

    [Fact]
    public async Task Interrupted_third_attempt_remains_failed_after_restart()
    {
        using var data = new TestData();
        var beforeRestart = 0;
        var interrupted = new PdfProbe((path, cancellationToken) =>
            Interlocked.Increment(ref beforeRestart) < 3
                ? Task.FromResult(InspectionResult.Unavailable("Temporary error."))
                : Stall(path, cancellationToken));
        Guid id;
        await using (var app = new TestApp(data.Path, configure: Configure(interrupted, new MalwareProbe())))
        {
            using var client = app.CreateHttpsClient();
            id = await UploadAsync(client);
            await WaitForAsync(app, id, record => record.Status == UploadStatus.Inspecting && record.Attempts == 3);
        }

        var afterRestart = new PdfProbe((_, _) => Task.FromResult(InspectionResult.Passed()));
        await using var restarted = new TestApp(data.Path, configure: Configure(afterRestart, new MalwareProbe()));
        using var restartedClient = restarted.CreateHttpsClient();
        var failed = await WaitForAsync(restarted, id, record => record.Status == UploadStatus.InspectionFailed);
        Assert.Equal(3, failed.Attempts);
        Assert.Equal(0, afterRestart.Calls);
        Assert.True(File.Exists(OriginalPath(data, id)));
    }

    [Fact]
    public async Task Rejection_is_durable_when_cleanup_fails_and_cleanup_is_retried_on_restart()
    {
        using var data = new TestData();
        var pdf = new PdfProbe((path, _) =>
        {
            File.Move(path, path + ".held");
            Directory.CreateDirectory(path);
            return Task.FromResult(InspectionResult.Rejected("Rejected by PDF policy."));
        });
        var malware = new MalwareProbe();
        Guid id;
        await using (var first = new TestApp(data.Path, configure: Configure(pdf, malware)))
        {
            using var client = first.CreateHttpsClient();
            id = await UploadAsync(client);
            var rejected = await WaitForAsync(first, id, record => record.Status == UploadStatus.Rejected);
            Assert.True(rejected.CleanupPending);
            Assert.Equal(1, rejected.Attempts);
            Assert.Equal(0, malware.Calls);
        }

        var path = OriginalPath(data, id);
        Directory.Delete(path);
        File.Move(path + ".held", path);

        await using var restarted = new TestApp(data.Path, configure: Configure(pdf, malware));
        using var restartedClient = restarted.CreateHttpsClient();
        var cleaned = await WaitForAsync(restarted, id, record => !record.CleanupPending);
        Assert.Equal(UploadStatus.Rejected, cleaned.Status);
        Assert.Equal(1, pdf.Calls);
        Assert.False(File.Exists(path));
    }

    private static Action<IServiceCollection> Configure(PdfProbe pdf, MalwareProbe malware) => services =>
    {
        services.AddSingleton<IPdfInspector>(pdf);
        services.AddSingleton<IMalwareScanner>(malware);
    };

    private static async Task<Guid> UploadAsync(HttpClient client)
    {
        await UploadTests.SignInAsync(client, admin: false);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/uploads");
        using var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent("%PDF-1.7\n"u8.ToArray()), "file", "fixture.pdf");
        request.Content = content;
        request.Headers.Add("X-CSRF-Token", (await client.GetFromJsonAsync<CsrfToken>("/api/auth/csrf"))!.Token);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<UploadId>())!.Id;
    }

    private static string OriginalPath(TestData data, Guid id) =>
        Path.Combine(data.Path, "quarantine", $"{id:N}.bin");

    private static async Task<UploadRecord> WaitForAsync(TestApp app, Guid id, Func<UploadRecord, bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var record = await ReadRecordAsync(app, id);
            if (condition(record))
            {
                return record;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(25), timeout.Token);
        }
    }

    private static async Task<UploadRecord> ReadRecordAsync(TestApp app, Guid id)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Uploads.FindAsync(id))!;
    }

    private static async Task<InspectionResult> Stall(string path, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        throw new InvalidOperationException("The test provider should have been interrupted.");
    }

    private sealed record CsrfToken(string Token);
    private sealed record UploadId(Guid Id);

    private sealed class PdfProbe(Func<string, CancellationToken, Task<InspectionResult>> inspect) : IPdfInspector
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<InspectionResult> InspectAsync(string path, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            Entered.TrySetResult();
            return inspect(path, cancellationToken);
        }
    }

    private sealed class MalwareProbe(InspectionResult? result = null) : IMalwareScanner
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);

        public Task<InspectionResult> ScanAsync(string path, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(result ?? InspectionResult.Passed());
        }
    }
}
