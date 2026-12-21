using Microsoft.AspNetCore.SignalR;
using SecureFileUpload.Api.Authentication;

namespace SecureFileUpload.Api.Uploads;

internal sealed class UploadStatusHub : Hub
{
    internal const string Path = "/api/uploads/status";
    internal const string AdminGroup = "upload-status-admins";

    public override async Task OnConnectedAsync()
    {
        if (Context.User?.IsInRole(DemoAccounts.AdminRole) == true)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, AdminGroup, Context.ConnectionAborted);
        }

        await base.OnConnectedAsync();
    }

    public static void Map(WebApplication app)
    {
        app.UseWhen(context => context.Request.Path.StartsWithSegments(Path), hub =>
        {
            hub.Use(async (context, next) =>
            {
                var origin = context.Request.Headers.Origin;
                var expected = $"{context.Request.Scheme}://{context.Request.Host}";
                if (origin.Count > 0 && (origin.Count != 1 ||
                    !string.Equals(origin[0], expected, StringComparison.OrdinalIgnoreCase)))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                await next(context);
            });
        });
        app.MapHub<UploadStatusHub>(Path, options => options.CloseOnAuthenticationExpiration = true)
            .RequireAuthorization();
    }
}

internal sealed class UploadStatusPublisher(IHubContext<UploadStatusHub> hub, ILogger<UploadStatusPublisher> logger)
{
    public async Task NotifyAsync(string ownerId)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            await Task.WhenAll(
                hub.Clients.User(ownerId).SendAsync("UploadsChanged", budget.Token),
                hub.Clients.Group(UploadStatusHub.AdminGroup).SendAsync("UploadsChanged", budget.Token));
        }
        catch (Exception error)
        {
            // The change is already durable. Clients refetch on their next connection or refresh.
            logger.LogWarning(error, "Upload status notification could not be delivered.");
        }
    }
}
