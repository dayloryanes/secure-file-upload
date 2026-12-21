using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace SecureFileUpload.Api.Inspection;

internal sealed class QpdfOptions
{
    public string Executable { get; init; } = "qpdf";
}

internal sealed class QpdfInspector(IOptions<QpdfOptions> options) : IPdfInspector
{
    public async Task<InspectionResult> InspectAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using (var file = File.OpenRead(path))
            {
                var header = new byte[5];
                var count = await file.ReadAtLeastAsync(header, header.Length, false, cancellationToken);
                if (count != header.Length || !header.AsSpan().SequenceEqual("%PDF-"u8))
                {
                    return InspectionResult.Rejected("The original is not a PDF.");
                }
            }

            var check = await RunAsync(path, ["--check"], 128 * 1024, cancellationToken);
            if (check.ExitCode != 0 || check.Error.Length > 0)
            {
                return EvaluateDiagnostic(check, checkedStructure: true);
            }

            var json = await RunAsync(path, ["--json=2", "--json-key=qpdf", "--json-key=encrypt",
                "--json-key=attachments", "--json-stream-data=none"], 8 * 1024 * 1024, cancellationToken);
            if (json.ExitCode != 0 || json.Error.Length > 0)
            {
                return EvaluateDiagnostic(json);
            }

            using var document = JsonDocument.Parse(json.Output, new JsonDocumentOptions { MaxDepth = 128 });
            return QpdfPolicy.Evaluate(document.RootElement);
        }
        catch (Exception error) when (error is IOException or JsonException or System.ComponentModel.Win32Exception)
        {
            return InspectionResult.Unavailable("qpdf could not complete inspection.");
        }
    }

    private static InspectionResult EvaluateDiagnostic(CommandResult result, bool checkedStructure = false)
    {
        if (result.Error.Contains("invalid password", StringComparison.OrdinalIgnoreCase))
        {
            return InspectionResult.Rejected("Password-protected PDFs are prohibited.");
        }

        if (result.Error.Contains("limit", StringComparison.OrdinalIgnoreCase) ||
            result.Error.Contains("memory", StringComparison.OrdinalIgnoreCase))
        {
            return InspectionResult.Unavailable("qpdf reported a resource limit.");
        }

        var noPages = checkedStructure && System.Text.Encoding.UTF8.GetString(result.Output)
            .Contains("ERROR: file does not contain any pages", StringComparison.Ordinal);
        return noPages || result.ExitCode == 3 ||
            result.Error.Contains("file is damaged", StringComparison.OrdinalIgnoreCase) ||
            result.Error.Contains("unable to find trailer dictionary", StringComparison.OrdinalIgnoreCase) ||
            result.Error.Contains("can't find startxref", StringComparison.OrdinalIgnoreCase)
            ? InspectionResult.Rejected("PDF structure did not pass validation.")
            : InspectionResult.Unavailable("qpdf did not return a complete inspection result.");
    }

    private async Task<CommandResult> RunAsync(
        string path, string[] arguments, int outputLimit, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(options.Value.Executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        start.ArgumentList.Add(path);

        using var process = Process.Start(start) ?? throw new IOException("qpdf did not start.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var output = ReadBoundedAsync(process.StandardOutput.BaseStream, outputLimit, stop);
        var errors = ReadBoundedAsync(process.StandardError.BaseStream, 64 * 1024, stop);
        try
        {
            await Task.WhenAll(output, errors, process.WaitForExitAsync(stop.Token));
            return new CommandResult(process.ExitCode, output.Result,
                System.Text.Encoding.UTF8.GetString(errors.Result));
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    // The process exited while cancellation was in progress.
                }
            }
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int limit, CancellationTokenSource stop)
    {
        try
        {
            using var content = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(buffer, stop.Token)) > 0)
            {
                if (content.Length + read > limit)
                {
                    throw new IOException("qpdf exceeded its output budget.");
                }

                content.Write(buffer, 0, read);
            }

            return content.ToArray();
        }
        catch
        {
            await stop.CancelAsync();
            throw;
        }
    }

    private sealed record CommandResult(int ExitCode, byte[] Output, string Error);
}
