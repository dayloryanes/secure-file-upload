using Microsoft.AspNetCore.Identity;

namespace SecureFileUpload.Api.Authentication;

internal static class DemoAccounts
{
    public const string UserRole = "User";
    public const string AdminRole = "Admin";

    public static async Task SeedAsync(IServiceProvider services)
    {
        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        var users = services.GetRequiredService<UserManager<IdentityUser>>();

        await SeedAccountAsync("user@example.test", "DemoUser!2026", UserRole);
        await SeedAccountAsync("admin@example.test", "DemoAdmin!2026", AdminRole);

        async Task SeedAccountAsync(string email, string password, string role)
        {
            if (!await roles.RoleExistsAsync(role))
            {
                RequireSuccess(await roles.CreateAsync(new IdentityRole(role)));
            }

            var user = await users.FindByNameAsync(email);
            if (user is null)
            {
                user = new IdentityUser { UserName = email, Email = email };
                RequireSuccess(await users.CreateAsync(user, password));
            }

            if (!await users.IsInRoleAsync(user, role))
            {
                RequireSuccess(await users.AddToRoleAsync(user, role));
            }
        }
    }

    private static void RequireSuccess(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                "Could not seed a demo account: " + string.Join(", ", result.Errors.Select(error => error.Code)));
        }
    }
}
