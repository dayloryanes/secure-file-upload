using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SecureFileUpload.Api.Authentication;
using SecureFileUpload.Api.Data;
using SecureFileUpload.Api.Inspection;
using SecureFileUpload.Api.Uploads;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();

builder.Services.AddSingleton<AppStorage>();
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("SecureFileUpload");
builder.Services.AddOptions<KeyManagementOptions>().Configure<AppStorage, ILoggerFactory>((options, storage, loggerFactory) =>
    options.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(Path.Combine(storage.Root, "keys")), loggerFactory));
if (OperatingSystem.IsWindows())
{
    dataProtection.ProtectKeysWithDpapi();
}
builder.Services.AddSingleton<InspectionWakeup>();
builder.Services.AddOptions<InspectionOptions>().BindConfiguration("Inspection")
    .Validate(options => options.PollInterval > TimeSpan.Zero && options.PollInterval <= TimeSpan.FromMinutes(5)
        && options.RetryDelay >= TimeSpan.Zero && options.RetryDelay <= TimeSpan.FromHours(1)
        && options.AttemptTimeout > TimeSpan.Zero && options.AttemptTimeout <= TimeSpan.FromMinutes(10),
        "Inspection timing values are outside the supported range.")
    .ValidateOnStart();
builder.Services.AddHostedService<InspectionWorker>();
if (builder.Configuration.GetValue<bool>("Inspection:Enabled"))
{
    builder.Services.AddOptions<QpdfOptions>().BindConfiguration("Inspection:Qpdf")
        .Validate(options => !string.IsNullOrWhiteSpace(options.Executable), "Configure the qpdf executable.")
        .ValidateOnStart();
    builder.Services.AddOptions<ClamAvOptions>().BindConfiguration("Inspection:ClamAv")
        .Validate(options => !string.IsNullOrWhiteSpace(options.Host) && options.Port is > 0 and <= 65535
            && options.MaxInputBytes > 0, "Configure the ClamAV address and input limit.")
        .ValidateOnStart();
    builder.Services.AddSingleton<IPdfInspector, QpdfInspector>();
    builder.Services.AddSingleton<IMalwareScanner, ClamAvScanner>();
}
builder.Services.AddOptions<UploadOptions>().BindConfiguration("Uploads")
    .Validate(options => options.MaxBytes >= 5, "Uploads:MaxBytes must be at least five bytes.")
    .ValidateOnStart();
builder.Services.AddDbContext<AppDbContext>((services, options) =>
{
    var storage = services.GetRequiredService<AppStorage>();
    var connection = new SqliteConnectionStringBuilder
    {
        DataSource = Path.Combine(storage.Root, "secure-file-upload.db"),
    };
    options.UseSqlite(connection.ToString());
});

builder.Services.AddIdentity<IdentityUser, IdentityRole>()
    .AddEntityFrameworkStores<AppDbContext>();
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "__Host-SecureFileUpload.Session";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthorization();
builder.Services.AddSignalR();
builder.Services.AddSingleton<UploadStatusPublisher>();
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-Token";
    options.SuppressReadingTokenFromFormBody = true;
    options.Cookie.Name = "__Host-SecureFileUpload.Antiforgery";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
});

var app = builder.Build();
var demoAccountsEnabled = app.Configuration.GetValue<bool>("DemoAccounts:Enabled");

var storage = app.Services.GetRequiredService<AppStorage>();
storage.Acquire();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();
    var recordedIds = await db.Uploads.Select(record => record.Id).ToListAsync();
    storage.Reconcile(recordedIds.ToHashSet());
    if (demoAccountsEnabled)
    {
        await DemoAccounts.SeedAsync(scope.ServiceProvider);
    }
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
if (Directory.Exists(app.Environment.WebRootPath))
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}

app.MapGet("/healthz", () => TypedResults.NoContent());
app.UseAuthentication();
app.UseAuthorization();

app.MapSessionEndpoints(demoAccountsEnabled);
app.MapUploadEndpoints();
UploadStatusHub.Map(app);
app.Run();

public partial class Program;
