using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SecureFileUpload.Api.Inspection;

namespace SecureFileUpload.IntegrationTests;

public sealed class ProviderTests
{
    [Theory]
    [InlineData("stream: OK", "Passed")]
    [InlineData("stream: Win.Test.EICAR_HDB-1 FOUND", "Rejected")]
    [InlineData("stream: Heuristics.Limits.Exceeded.MaxScanSize FOUND", "Unavailable")]
    [InlineData("INSTREAM size limit exceeded. ERROR", "Unavailable")]
    [InlineData("stream: skipped", "Unavailable")]
    [InlineData("stream: OK but incomplete", "Unavailable")]
    public void ClamAv_accepts_only_complete_supported_verdicts(string response, string expected)
    {
        Assert.Equal(expected, ClamAvScanner.ParseVerdict(response).Outcome.ToString());
    }

    [Fact]
    public void Unreadable_or_incomplete_qpdf_policy_output_is_unavailable()
    {
        using var json = JsonDocument.Parse("""{"version":2,"encrypt":{"encrypted":false}}""");
        Assert.Equal(InspectionOutcome.Unavailable, QpdfPolicy.Evaluate(json.RootElement).Outcome);
    }

    [Theory]
    [InlineData("stream: OK\0", "Passed")]
    [InlineData("stream: OK", "Unavailable")]
    public async Task ClamAv_sends_original_bytes_and_requires_a_terminated_reply(string reply, string expected)
    {
        using var data = new TestData();
        var original = PdfFixtures.Create();
        var path = Path.Combine(data.Path, "fixture.pdf");
        await File.WriteAllBytesAsync(path, original);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var scan = new ClamAvScanner(Options.Create(new ClamAvOptions { Port = port })).ScanAsync(path, timeout.Token);

        using var session = await listener.AcceptTcpClientAsync(timeout.Token);
        await using (var stream = session.GetStream())
        {
            var command = new byte[10];
            await stream.ReadExactlyAsync(command, timeout.Token);
            Assert.Equal("zINSTREAM\0"u8.ToArray(), command);
            using var copy = new MemoryStream();
            var size = new byte[4];
            while (true)
            {
                await stream.ReadExactlyAsync(size, timeout.Token);
                var count = BinaryPrimitives.ReadInt32BigEndian(size);
                if (count == 0)
                {
                    break;
                }

                Assert.InRange(count, 1, 64 * 1024);
                var contents = new byte[count];
                await stream.ReadExactlyAsync(contents, timeout.Token);
                copy.Write(contents);
            }

            Assert.Equal(original, copy.ToArray());
            await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), timeout.Token);
        }

        Assert.Equal(expected, (await scan).Outcome.ToString());
    }

    [QpdfTheory]
    [InlineData("plain", "Passed")]
    [InlineData("link", "Passed")]
    [InlineData("basic form", "Passed")]
    [InlineData("non-PDF", "Rejected")]
    [InlineData("damaged", "Rejected")]
    [InlineData("automatic action", "Rejected")]
    [InlineData("JavaScript", "Rejected")]
    [InlineData("embedded file", "Rejected")]
    [InlineData("non-web link", "Rejected")]
    public async Task Qpdf_applies_policy_to_pdf_fixtures(string fixture, string expected)
    {
        using var data = new TestData();
        var path = Path.Combine(data.Path, "fixture.pdf");
        var bytes = fixture switch
        {
            "plain" => PdfFixtures.Create(),
            "link" => LinkFixture("https://example.test/"),
            "basic form" => PdfFixtures.Create("/AcroForm << /Fields [5 0 R] /DA (/Helv 10 Tf 0 g) /DR << /Font << /Helv 6 0 R >> >> >>",
                "/Annots [5 0 R]",
                "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Name) /Rect [15 15 200 35] /P 3 0 R >>",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"),
            "non-PDF" => "not a PDF"u8.ToArray(),
            "damaged" => "%PDF-1.7\n"u8.ToArray(),
            "automatic action" => PdfFixtures.Create("/OpenAction [3 0 R /Fit]"),
            "JavaScript" => PdfFixtures.Create("/Names << /JavaScript << /Names [(fixture) 5 0 R] >> >>", "",
                "<< /S /JavaScript /JS () >>"),
            "embedded file" => PdfFixtures.Create("/Names << /EmbeddedFiles << /Names [(fixture.txt) 5 0 R] >> >>", "",
                "<< /Type /Filespec /F (fixture.txt) /EF << /F 6 0 R >> >>",
                "<< /Type /EmbeddedFile /Length 4 >>\nstream\ntest\nendstream"),
            "non-web link" => LinkFixture("file:///example.txt"),
            _ => throw new ArgumentException("Unknown fixture.", nameof(fixture)),
        };
        await File.WriteAllBytesAsync(path, bytes);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var result = await CreateQpdf().InspectAsync(path, timeout.Token);
        Assert.True(result.Outcome.ToString() == expected, $"{fixture}: {result}");
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    }

    [QpdfTheory]
    [InlineData("")]
    [InlineData("fixture-password")]
    public async Task Qpdf_rejects_encrypted_fixtures_with_or_without_a_user_password(string password)
    {
        using var data = new TestData();
        var original = Path.Combine(data.Path, "original.pdf");
        var encrypted = Path.Combine(data.Path, "encrypted.pdf");
        await File.WriteAllBytesAsync(original, PdfFixtures.Create());
        var start = new ProcessStartInfo(QpdfPath) { UseShellExecute = false };
        string[] arguments = ["--encrypt", password, "fixture-owner", "256", "--", original, encrypted];
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync(timeout.Token);
        Assert.Equal(0, process.ExitCode);
        Assert.Equal(InspectionOutcome.Rejected, (await CreateQpdf().InspectAsync(encrypted, timeout.Token)).Outcome);
    }

    [ClamAvFact]
    public async Task Real_ClamAv_clears_a_benign_pdf()
    {
        using var data = new TestData();
        var path = Path.Combine(data.Path, "fixture.pdf");
        await File.WriteAllBytesAsync(path, PdfFixtures.Create());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Assert.Equal(InspectionOutcome.Passed, (await CreateClamAv().ScanAsync(path, timeout.Token)).Outcome);
    }

    [ClamAvFact(requireEicar: true)]
    public async Task Real_ClamAv_detects_the_EICAR_test_artifact()
    {
        var artifact = Environment.GetEnvironmentVariable("SFU_TEST_EICAR_PATH")!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Assert.Equal(InspectionOutcome.Rejected, (await CreateClamAv().ScanAsync(artifact, timeout.Token)).Outcome);
    }

    private static ClamAvScanner CreateClamAv() => new(Options.Create(new ClamAvOptions
    {
        Host = Environment.GetEnvironmentVariable("SFU_TEST_CLAMAV_HOST")!,
        Port = int.Parse(Environment.GetEnvironmentVariable("SFU_TEST_CLAMAV_PORT") ?? "3310"),
    }));

    private static byte[] LinkFixture(string uri) => PdfFixtures.Create("", "/Annots [5 0 R]",
        $"<< /Type /Annot /Subtype /Link /Rect [15 15 200 35] /A << /S /URI /URI ({uri}) >> >>");

    private static QpdfInspector CreateQpdf() => new(Options.Create(new QpdfOptions { Executable = QpdfPath }));

    private static string QpdfPath => Environment.GetEnvironmentVariable("SFU_TEST_QPDF")!;

    private sealed class QpdfTheoryAttribute : TheoryAttribute
    {
        public QpdfTheoryAttribute()
        {
            if (string.IsNullOrWhiteSpace(QpdfPath))
            {
                Skip = "Set SFU_TEST_QPDF to run the qpdf fixture checks.";
            }
        }
    }

    private sealed class ClamAvFactAttribute : FactAttribute
    {
        public ClamAvFactAttribute(bool requireEicar = false)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SFU_TEST_CLAMAV_HOST")))
            {
                Skip = "Set SFU_TEST_CLAMAV_HOST to run the real scanner checks.";
            }
            else if (requireEicar && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SFU_TEST_EICAR_PATH")))
            {
                Skip = "Set SFU_TEST_EICAR_PATH on a host that permits the official test artifact.";
            }
        }
    }
}
