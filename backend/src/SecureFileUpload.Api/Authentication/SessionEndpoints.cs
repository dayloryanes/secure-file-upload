using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace SecureFileUpload.Api.Authentication;

internal static class SessionEndpoints
{
    public static void MapSessionEndpoints(this WebApplication app, bool demoAccountsEnabled)
    {
        var auth = app.MapGroup("/api/auth");

        if (demoAccountsEnabled)
        {
            auth.MapGet("/demo-accounts", (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(DemoAccounts.Credentials);
            });
        }

        auth.MapGet("/csrf", (HttpContext context, IAntiforgery antiforgery) =>
            TypedResults.Ok(new { token = antiforgery.GetAndStoreTokens(context).RequestToken }));

        auth.MapPost("/login", async (LoginRequest input, SignInManager<IdentityUser> signIn) =>
        {
            if (string.IsNullOrWhiteSpace(input.Email) || string.IsNullOrEmpty(input.Password))
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Email and password are required.");
            }

            var result = await signIn.PasswordSignInAsync(input.Email.Trim(), input.Password,
                isPersistent: false, lockoutOnFailure: true);

            return result.Succeeded
                ? Results.NoContent()
                : Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unable to sign in with these credentials.");
        }).AddEndpointFilter<RequireCsrfToken>();

        auth.MapGet("/session", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new
            {
                email = context.User.Identity!.Name,
                role = context.User.IsInRole(DemoAccounts.AdminRole) ? DemoAccounts.AdminRole : DemoAccounts.UserRole,
            });
        }).RequireAuthorization();

        auth.MapPost("/logout", async (SignInManager<IdentityUser> signIn) =>
        {
            await signIn.SignOutAsync();
            return TypedResults.NoContent();
        }).RequireAuthorization().AddEndpointFilter<RequireCsrfToken>();

        auth.MapGet("/admin", () => TypedResults.NoContent())
            .RequireAuthorization(policy => policy.RequireRole(DemoAccounts.AdminRole));
    }

    private sealed record LoginRequest(string Email, string Password);
}
