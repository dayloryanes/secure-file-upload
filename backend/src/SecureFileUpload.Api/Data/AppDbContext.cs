using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace SecureFileUpload.Api.Data;

internal sealed class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext(options);
