using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Simplz.Upscale.Web.Cars;
using Simplz.Upscale.Web.Restore;

namespace Simplz.Upscale.Web.Data;

public sealed class AppDb(DbContextOptions<AppDb> options) : IdentityUserContext<AppUser>(options), IDataProtectionKeyContext
{
    public DbSet<Video> Videos => Set<Video>();
    public DbSet<VideoPart> Parts => Set<VideoPart>();
    public DbSet<ShareLink> Links => Set<ShareLink>();
    public DbSet<VideoGrant> Grants => Set<VideoGrant>();
    public DbSet<RestoreJob> Jobs => Set<RestoreJob>();
    public DbSet<EditJob> Edits => Set<EditJob>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<CarProject> Cars => Set<CarProject>();
    public DbSet<AccessToken> Tokens => Set<AccessToken>();
    public DbSet<AccountStorage> Storages => Set<AccountStorage>();
    public DbSet<Policy> Policies => Set<Policy>();
    public DbSet<CreditEntry> Credits => Set<CreditEntry>();
    public DbSet<Offer> Offers => Set<Offer>();
    public DbSet<Purchase> Purchases => Set<Purchase>();
    public DbSet<VideoTag> Tags => Set<VideoTag>();
    public DbSet<DeletedVideo> Deleted => Set<DeletedVideo>();
    public DbSet<Invite> Invites => Set<Invite>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<AppUser>(e =>
        {
            e.Ignore(u => u.IsSuspended);
            e.HasIndex(u => u.ReferralCode).IsUnique();
            e.HasOne<AppUser>().WithMany().HasForeignKey(u => u.ReferredById).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<Policy>().Property(p => p.Id).ValueGeneratedNever();
        model.Entity<CreditEntry>(e =>
        {
            e.HasOne<AppUser>().WithMany().HasForeignKey(c => c.UserId);
            e.HasIndex(c => c.JobId).IsUnique();
            e.HasIndex(c => new { c.UserId, c.Created });
            e.Property(c => c.Minutes).HasPrecision(12, 1);
            e.Property(c => c.FromAllowance).HasPrecision(12, 1);
            e.Property(c => c.Extra).HasPrecision(12, 1);
        });
        model.Entity<Video>(e =>
        {
            e.HasOne(v => v.Owner).WithMany().HasForeignKey(v => v.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AccountStorage>().WithMany().HasForeignKey(v => v.StorageId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(v => v.Parts).WithOne().HasForeignKey(p => p.VideoId);
            e.Property(v => v.Status).HasConversion<string>();
            e.Property(v => v.Kind).HasConversion<string>().HasDefaultValue(VideoKind.Video);
            e.HasIndex(v => v.Status);
            e.HasOne(v => v.Source).WithMany().HasForeignKey(v => v.SourceId).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<VideoTag>(e =>
        {
            e.HasKey(t => new { t.VideoId, t.Kind, t.Name });
            e.Property(t => t.Kind).HasConversion<string>();
            e.HasOne<Video>().WithMany(v => v.Tags).HasForeignKey(t => t.VideoId);
        });
        model.Entity<Offer>().Property(o => o.Kind).HasConversion<string>();
        model.Entity<Purchase>(e =>
        {
            e.HasOne<AppUser>().WithMany().HasForeignKey(p => p.UserId);
            e.Property(p => p.Kind).HasConversion<string>();
            e.Property(p => p.Status).HasConversion<string>();
            e.HasIndex(p => p.Status);
        });
        model.Entity<VideoPart>().HasKey(p => new { p.VideoId, p.Number });
        model.Entity<ShareLink>().HasIndex(l => l.Token).IsUnique();
        model.Entity<VideoGrant>().HasKey(g => new { g.VideoId, g.UserId });
        model.Entity<RestoreJob>(e =>
        {
            e.HasOne(j => j.Video).WithMany().HasForeignKey(j => j.VideoId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(j => j.Result).WithMany().HasForeignKey(j => j.ResultId).OnDelete(DeleteBehavior.SetNull);
            e.Property(j => j.Status).HasConversion<string>();
            e.Property(j => j.Settings).HasConversion(
                s => JsonSerializer.Serialize(s, JsonSerializerOptions.Web),
                s => JsonSerializer.Deserialize<RestoreSettings>(s, JsonSerializerOptions.Web)!);
            e.HasIndex(j => j.Status);
        });
        model.Entity<EditJob>(e =>
        {
            e.PrimitiveCollection(j => j.Also).HasDefaultValueSql("'{}'");
            e.HasOne(j => j.Video).WithMany().HasForeignKey(j => j.VideoId);
            e.Property(j => j.Kind).HasConversion<string>();
            e.Property(j => j.Status).HasConversion<string>();
            e.HasIndex(j => j.Status);
            // At most one open edit for each video, also when a button is pressed twice.
            e.HasIndex(j => j.VideoId).IsUnique().HasFilter("\"Status\" IN ('Queued', 'Running') AND \"ProjectId\" IS NULL").HasDatabaseName("IX_Edits_OneOpen");
            e.HasIndex(j => j.ProjectId).IsUnique().HasFilter("\"Status\" IN ('Queued', 'Running') AND \"ProjectId\" IS NOT NULL").HasDatabaseName("IX_Edits_OneOpenProject");
            e.Property(j => j.Quality).HasConversion<string>().HasDefaultValue(Timelines.Quality.Standard).HasSentinel(Timelines.Quality.Standard);
            e.HasOne<Project>().WithMany().HasForeignKey(j => j.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(j => j.Result).WithMany().HasForeignKey(j => j.ResultId).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<Project>(e =>
        {
            e.HasOne<AppUser>().WithMany().HasForeignKey(p => p.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.PrimitiveCollection(p => p.Before).HasDefaultValueSql("'{}'");
        });
        model.Entity<CarProject>(e =>
        {
            e.HasKey(p => p.VideoId);
            e.HasOne<Video>().WithOne().HasForeignKey<CarProject>(p => p.VideoId);
        });
        model.Entity<AccessToken>().HasIndex(t => t.Hash).IsUnique();
        model.Entity<AccountStorage>().HasIndex(s => s.UserId).IsUnique().HasFilter("\"IsCurrent\"");
        model.Entity<Invite>().HasIndex(i => i.Code).IsUnique();
    }
}
