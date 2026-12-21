using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Options;

namespace SecureFileUpload.Api.Inspection;

internal sealed class ClamAvOptions
{
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 3310;
    public int MaxInputBytes { get; init; } = 32 * 1024 * 1024;
}

internal sealed class ClamAvScanner(IOptions<ClamAvOptions> options) : IMalwareScanner
{
    public async Task<InspectionResult> ScanAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var file = File.OpenRead(path);
            var settings = options.Value;
            if (file.Length <= 0 || file.Length > settings.MaxInputBytes)
            {
                return InspectionResult.Unavailable("The original is outside the scanner's input limits.");
            }

            using var client = new TcpClient();
            await client.ConnectAsync(settings.Host, settings.Port, cancellationToken);
            await using var stream = client.GetStream();
            await stream.WriteAsync("zINSTREAM\0"u8.ToArray(), cancellationToken);
            var chunk = new byte[64 * 1024];
            var length = new byte[sizeof(int)];
            long sent = 0;
            int count;
            while ((count = await file.ReadAsync(chunk, cancellationToken)) > 0)
            {
                sent += count;
                if (sent > settings.MaxInputBytes)
                {
                    return InspectionResult.Unavailable("The original exceeded the scanner's input limit.");
                }

                BinaryPrimitives.WriteInt32BigEndian(length, count);
                await stream.WriteAsync(length, cancellationToken);
                await stream.WriteAsync(chunk.AsMemory(0, count), cancellationToken);
            }

            if (sent != file.Length)
            {
                return InspectionResult.Unavailable("The original changed during the scan.");
            }

            Array.Clear(length);
            await stream.WriteAsync(length, cancellationToken);
            return await ReadVerdictAsync(stream, cancellationToken);
        }
        catch (Exception error) when (error is IOException or SocketException or UnauthorizedAccessException)
        {
            return InspectionResult.Unavailable("ClamAV could not complete the scan.");
        }
    }

    private static async Task<InspectionResult> ReadVerdictAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        var length = 0;
        while (length < buffer.Length)
        {
            var received = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
            if (received == 0)
            {
                break;
            }

            var terminator = Array.IndexOf(buffer, (byte)0, length, received);
            if (terminator >= 0)
            {
                return terminator == length + received - 1
                    ? ParseVerdict(Encoding.ASCII.GetString(buffer, 0, terminator))
                    : InspectionResult.Unavailable("ClamAV returned unexpected trailing data.");
            }

            length += received;
        }

        return InspectionResult.Unavailable("ClamAV returned an incomplete scan verdict.");
    }

    internal static InspectionResult ParseVerdict(string response)
    {
        if (response == "stream: OK")
        {
            return InspectionResult.Passed();
        }

        if (response.StartsWith("stream: ", StringComparison.Ordinal) &&
            response.EndsWith(" FOUND", StringComparison.Ordinal))
        {
            var signature = response["stream: ".Length..^" FOUND".Length];
            if (signature.Length > 0 && signature.All(character => char.IsAsciiLetterOrDigit(character) ||
                character is '.' or '_' or '-') &&
                !signature.StartsWith("Heuristics.Limits.Exceeded", StringComparison.OrdinalIgnoreCase))
            {
                return InspectionResult.Rejected("ClamAV detected a prohibited file.");
            }
        }

        return InspectionResult.Unavailable("ClamAV did not report a completed scan.");
    }
}
