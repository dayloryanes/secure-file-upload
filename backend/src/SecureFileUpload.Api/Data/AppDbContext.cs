using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SecureFileUpload.Api.Uploads;

namespace SecureFileUpload.Api.Data;

internal sealed class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext(options)
{
    public DbSet<UploadRecord> Uploads => Set<UploadRecord>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        var uploads = builder.Entity<UploadRecord>();
        uploads.Property(record => record.Status).HasConversion<string>();
        uploads.HasIndex(record => new { record.OwnerId, record.CreatedUtc });
        uploads.HasIndex(record => new { record.Status, record.NextAttemptUtc, record.CreatedUtc });
        uploads.HasOne<IdentityUser>().WithMany().HasForeignKey(record => record.OwnerId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
