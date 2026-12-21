using Microsoft.AspNetCore.Antiforgery;

namespace SecureFileUpload.Api.Authentication;

internal sealed class RequireCsrfToken(IAntiforgery antiforgery) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (!await antiforgery.IsRequestValidAsync(context.HttpContext))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "A valid CSRF token is required.");
        }

        return await next(context);
    }
}
