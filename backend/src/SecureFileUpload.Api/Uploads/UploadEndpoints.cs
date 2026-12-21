using System.Buffers;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using SecureFileUpload.Api.Authentication;
using SecureFileUpload.Api.Data;
using SecureFileUpload.Api.Inspection;

namespace SecureFileUpload.Api.Uploads;

internal static class UploadEndpoints
{
    public static void MapUploadEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/uploads").RequireAuthorization();
        group.MapGet("", ListAsync);
        group.MapGet("/{id:guid}/download", DownloadAsync);
        group.MapPost("", AcceptAsync).AddEndpointFilter<RequireCsrfToken>();
    }

    private static async Task<IResult> ListAsync(
        HttpContext context, UserManager<IdentityUser> users, AppDbContext db, CancellationToken cancellationToken)
    {
        var records = await VisibleUploads(context, users, db)
            .OrderByDescending(record => record.CreatedUtc).ThenBy(record => record.Id)
            .ToListAsync(cancellationToken);
        context.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(records.Select(UploadView.From));
    }

    private static async Task<IResult> DownloadAsync(
        Guid id, HttpContext context, UserManager<IdentityUser> users, AppDbContext db,
        AppStorage storage, CancellationToken cancellationToken)
    {
        var upload = await VisibleUploads(context, users, db).SingleOrDefaultAsync(
            record => record.Id == id && record.Status == UploadStatus.Approved,
            cancellationToken);
        if (upload is null)
        {
            return TypedResults.NotFound();
        }

        try
        {
            var file = File.OpenRead(storage.OriginalPath(id));
            if (file.Length != upload.Size)
            {
                await file.DisposeAsync();
                return TypedResults.NotFound();
            }

            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(file, "application/pdf", fileDownloadName: upload.OriginalName);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return TypedResults.NotFound();
        }
    }

    private static IQueryable<UploadRecord> VisibleUploads(
        HttpContext context, UserManager<IdentityUser> users, AppDbContext db)
    {
        var records = db.Uploads.AsNoTracking();
        if (context.User.IsInRole(DemoAccounts.AdminRole))
        {
            return records;
        }

        var owner = users.GetUserId(context.User);
        return records.Where(record => record.OwnerId == owner);
    }

    private static async Task<IResult> AcceptAsync(
        HttpContext context, UserManager<IdentityUser> users, AppDbContext db, AppStorage storage,
        IOptions<UploadOptions> options, InspectionWakeup inspectionWakeup,
        UploadStatusPublisher statusPublisher, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        var owner = users.GetUserId(context.User);
        if (owner is null)
        {
            return TypedResults.Unauthorized();
        }

        var request = context.Request;
        var maxBytes = options.Value.MaxBytes;
        var maxRequestBytes = (long)maxBytes + UploadOptions.MultipartOverhead;
        var requestLimit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (requestLimit is { IsReadOnly: false })
        {
            requestLimit.MaxRequestBodySize = maxRequestBytes;
        }

        if (request.ContentLength > maxRequestBytes)
        {
            return TooLarge();
        }

        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType) ||
            !contentType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            return InvalidUpload("Send one PDF as multipart form data.");
        }

        var boundary = HeaderUtilities.RemoveQuotes(contentType.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 70)
        {
            return InvalidUpload("The multipart boundary is missing or invalid.");
        }

        var id = Guid.NewGuid();
        var stagingPath = storage.StagingPath(id);
        var createdStagingFile = false;
        try
        {
            var reader = new MultipartReader(boundary, request.Body);
            var section = await ReadMultipartAsync(() => reader.ReadNextSectionAsync(cancellationToken));
            if (section is null ||
                !ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) ||
                !disposition.IsFileDisposition() ||
                !HeaderUtilities.RemoveQuotes(disposition.Name).Equals("file", StringComparison.Ordinal))
            {
                return InvalidUpload("Send one PDF in the file field.");
            }

            var rawName = HeaderUtilities.RemoveQuotes(
                disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName).Value ?? "";
            var name = rawName[(Math.Max(rawName.LastIndexOf('/'), rawName.LastIndexOf('\\')) + 1)..];
            if (name.Length > 255 || name.Any(char.IsControl) ||
                !name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || name.Length == 4)
            {
                return InvalidUpload("The file name must end in .pdf.");
            }

            var prefix = new byte[5];
            if (await ReadMultipartAsync(() => section.Body.ReadAtLeastAsync(prefix, prefix.Length, false, cancellationToken).AsTask()) != prefix.Length ||
                !prefix.AsSpan().SequenceEqual("%PDF-"u8))
            {
                return InvalidUpload("The file must begin with a PDF signature.");
            }

            long size;
            await using (var output = new FileStream(stagingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, useAsync: true))
            {
                createdStagingFile = true;
                await output.WriteAsync(prefix, cancellationToken);
                size = await CopyWithinLimitAsync(section.Body, output, prefix.Length, maxBytes, cancellationToken);
                if (size > maxBytes)
                {
                    return TooLarge();
                }

                await output.FlushAsync(cancellationToken);
                output.Flush(flushToDisk: true);
            }

            if (await ReadMultipartAsync(() => reader.ReadNextSectionAsync(cancellationToken)) is not null)
            {
                return InvalidUpload("Send exactly one PDF per request.");
            }

            var record = new UploadRecord
            {
                Id = id,
                OwnerId = owner,
                OriginalName = name,
                Size = size,
                CreatedUtc = DateTime.UtcNow,
                Status = UploadStatus.Pending,
            };

            File.Move(stagingPath, storage.OriginalPath(id));
            createdStagingFile = false;
            db.Uploads.Add(record);
            // If the database write has an uncertain outcome, leave the private file for startup reconciliation.
            await db.SaveChangesAsync(CancellationToken.None);
            inspectionWakeup.Signal();
            await statusPublisher.NotifyAsync(record.OwnerId);
            return TypedResults.Accepted((string?)null, UploadView.From(record));
        }
        catch (BadHttpRequestException error) when (error.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return TooLarge();
        }
        catch (InvalidDataException)
        {
            return InvalidUpload("The multipart request is invalid.");
        }
        finally
        {
            if (createdStagingFile)
            {
                try
                {
                    File.Delete(stagingPath);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    loggerFactory.CreateLogger("UploadStorage").LogWarning(error, "Staging cleanup failed for {UploadId}", id);
                }
            }
        }
    }

    private static async Task<long> CopyWithinLimitAsync(
        Stream input, Stream output, long size, long maxBytes, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            int count;
            while (size <= maxBytes && (count = await ReadMultipartAsync(() => input.ReadAsync(
                buffer.AsMemory(0, (int)Math.Min(buffer.Length, maxBytes - size + 1)), cancellationToken).AsTask())) > 0)
            {
                size += count;
                if (size <= maxBytes)
                {
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                }
            }

            return size;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task<T> ReadMultipartAsync<T>(Func<Task<T>> read)
    {
        try
        {
            return await read();
        }
        catch (IOException error) when (error is not BadHttpRequestException)
        {
            throw new InvalidDataException("The multipart request ended unexpectedly.", error);
        }
    }

    private static IResult InvalidUpload(string title) =>
        Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: title);

    private static IResult TooLarge() =>
        Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "The PDF exceeds the upload size limit.");
}
