using CampusUpdate.Domain.Common;
using CampusUpdate.Domain.Content;
using CampusUpdate.Domain.Schools;
using CampusUpdate.Domain.Users;
using CampusUpdate.Domain.Notifications;
using Microsoft.EntityFrameworkCore;

namespace CampusUpdate.Infrastructure.Persistence;

public sealed class CampusUpdateDbContext(DbContextOptions<CampusUpdateDbContext> options)
    : DbContext(options)
{
    public DbSet<Institution> Institutions => Set<Institution>();
    public DbSet<PlatformSettings> PlatformSettings => Set<PlatformSettings>();
    public DbSet<Faculty> Faculties => Set<Faculty>();
    public DbSet<College> Colleges => Set<College>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Programme> Programmes => Set<Programme>();
    public DbSet<AcademicLevel> AcademicLevels => Set<AcademicLevel>();
    public DbSet<AcademicCalendar> AcademicCalendars => Set<AcademicCalendar>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<FeedPreference> FeedPreferences => Set<FeedPreference>();
    public DbSet<ContentItem> ContentItems => Set<ContentItem>();
    public DbSet<ContentAudience> ContentAudiences => Set<ContentAudience>();
    public DbSet<ContentAttachment> ContentAttachments => Set<ContentAttachment>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<DeviceInstallation> DeviceInstallations => Set<DeviceInstallation>();
    public DbSet<UserNotification> UserNotifications => Set<UserNotification>();
    public DbSet<NotificationDelivery> NotificationDeliveries => Set<NotificationDelivery>();
    public DbSet<ContentView> ContentViews => Set<ContentView>();
    public DbSet<DailyUsageCounter> DailyUsageCounters => Set<DailyUsageCounter>();
    public DbSet<UserActivity> UserActivities => Set<UserActivity>();

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in ChangeTracker.Entries<Entity>())
        {
            if (entry.State == EntityState.Added)
                entry.Entity.CreatedAt = now;
            if (entry.State is EntityState.Added or EntityState.Modified)
                entry.Entity.UpdatedAt = now;
        }

        return base.SaveChangesAsync(cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresEnum<ContentType>();
        modelBuilder.HasPostgresEnum<ContentStatus>();
        modelBuilder.HasPostgresEnum<UrgencyLevel>();
        modelBuilder.HasPostgresEnum<SourceType>();

        ConfigureSchools(modelBuilder);
        ConfigureUsers(modelBuilder);
        ConfigureContent(modelBuilder);
        ConfigureNotifications(modelBuilder);
        modelBuilder.Entity<PlatformSettings>(entity =>
        {
            entity.Property(x => x.Key).HasMaxLength(32);
            entity.Property(x => x.PlatformName).HasMaxLength(200);
            entity.Property(x => x.SupportEmail).HasMaxLength(320);
            entity.Property(x => x.SupportPhone).HasMaxLength(50);
            entity.Property(x => x.ListingFee).HasPrecision(12, 2);
            entity.HasIndex(x => x.Key).IsUnique();
        });
        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.Property(x => x.Action).HasMaxLength(100);
            entity.Property(x => x.Details).HasMaxLength(2000);
            entity.HasIndex(x => new { x.InstitutionId, x.CreatedAt });
        });
    }

    private static void ConfigureNotifications(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DeviceInstallation>(e => { e.Property(x => x.Token).HasMaxLength(4096); e.HasIndex(x => x.Token).IsUnique(); e.HasIndex(x => new { x.UserId, x.IsActive }); });
        modelBuilder.Entity<UserNotification>(e => { e.Property(x => x.Title).HasMaxLength(250); e.Property(x => x.Body).HasMaxLength(1000); e.HasIndex(x => new { x.UserId, x.CreatedAt }); e.HasIndex(x => new { x.DeliveryStatus, x.LastAttemptAt }); e.HasIndex(x => new { x.UserId, x.ContentItemId }).IsUnique().HasFilter("\"ContentItemId\" IS NOT NULL"); });
        modelBuilder.Entity<NotificationDelivery>(e => { e.HasIndex(x => new { x.NotificationId, x.DeviceInstallationId }).IsUnique(); e.HasIndex(x => new { x.Status, x.LastAttemptAt }); });
        modelBuilder.Entity<ContentView>(e => { e.HasIndex(x => new { x.UserId, x.ContentItemId }).IsUnique(); e.HasIndex(x => new { x.InstitutionId, x.ContentItemId }); });
        modelBuilder.Entity<DailyUsageCounter>().HasIndex(x => new { x.InstitutionId, x.Day }).IsUnique();
        modelBuilder.Entity<UserActivity>(e => { e.Property(x => x.ActivityType).HasMaxLength(50); e.HasIndex(x => new { x.InstitutionId, x.OccurredAt }); });
    }

    private static void ConfigureSchools(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Institution>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.Slug).HasMaxLength(120);
            entity.Property(x => x.State).HasMaxLength(100);
            entity.Property(x => x.SchoolType).HasMaxLength(100);
            entity.Property(x => x.Location).HasMaxLength(200);
            entity.Property(x => x.ContactEmail).HasMaxLength(320);
            entity.Property(x => x.ContactPhone).HasMaxLength(50);
            entity.Property(x => x.RolloutScope).HasMaxLength(100);
            entity.Property(x => x.Notes).HasMaxLength(2000);
            entity.Property(x => x.UsesColleges).HasDefaultValue(true);
            entity.Property(x => x.UsesFaculties).HasDefaultValue(true);
            entity.Property(x => x.UsesDepartments).HasDefaultValue(true);
            entity.Property(x => x.UsesAcademicLevels).HasDefaultValue(true);
            entity.HasIndex(x => x.Slug).IsUnique();
        });

        modelBuilder.Entity<College>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.Code).HasMaxLength(200);
            entity.HasIndex(x => new { x.InstitutionId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<Faculty>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.Code).HasMaxLength(200);
            entity.HasIndex(x => new { x.InstitutionId, x.Code }).IsUnique();
            entity.HasOne(x => x.College).WithMany(x => x.Faculties).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Department>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.Code).HasMaxLength(200);
            entity.HasIndex(x => new { x.InstitutionId, x.Code }).IsUnique();
            entity.HasOne(x => x.Institution).WithMany(x => x.Departments).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Faculty).WithMany(x => x.Departments).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Programme>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.Code).HasMaxLength(200);
            entity.HasIndex(x => new { x.DepartmentId, x.Code }).IsUnique();
            entity.HasIndex(x => new { x.InstitutionId, x.Code }).IsUnique()
                .HasFilter("\"DepartmentId\" IS NULL");
            entity.HasOne(x => x.Institution).WithMany(x => x.Programmes).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Department).WithMany(x => x.Programmes).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AcademicLevel>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(50);
            entity.HasIndex(x => new { x.ProgrammeId, x.Name }).IsUnique();
            entity.HasIndex(x => new { x.InstitutionId, x.Name }).IsUnique().HasFilter("\"ProgrammeId\" IS NULL");
            entity.HasOne(x => x.Institution).WithMany(x => x.Levels).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Programme).WithMany(x => x.Levels).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AcademicCalendar>(entity =>
        {
            entity.Property(x => x.Title).HasMaxLength(250);
            entity.Property(x => x.AcademicSession).HasMaxLength(50);
            entity.Property(x => x.ImageUrl).HasMaxLength(2048);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            entity.HasIndex(x => x.SubmittedAt);
            entity.HasIndex(x => new { x.InstitutionId, x.IsOfficial, x.PublishedAt });
            entity.HasOne(x => x.Institution)
                .WithMany(x => x.AcademicCalendars)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureUsers(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AppUser>(entity =>
        {
            entity.OwnsOne(x => x.AdminPermissions);
            entity.Property(x => x.GoogleSubject).HasMaxLength(255);
            entity.HasIndex(x => x.GoogleSubject).IsUnique().HasFilter("\"GoogleSubject\" IS NOT NULL");
            entity.Property(x => x.Email).HasMaxLength(320);
            entity.Property(x => x.FirstName).HasMaxLength(100);
            entity.Property(x => x.LastName).HasMaxLength(100);
            entity.Property(x => x.ProfileImageKey).HasMaxLength(512);
            entity.Property(x => x.SuspensionReason).HasMaxLength(1000);
            entity.HasIndex(x => x.Email).IsUnique();
            entity.HasOne(x => x.Institution).WithMany().OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.College).WithMany().OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Faculty).WithMany().OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Department).WithMany().OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Programme).WithMany().OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.AcademicLevel).WithMany().OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FeedPreference>()
            .HasOne(x => x.User)
            .WithOne(x => x.FeedPreference)
            .HasForeignKey<FeedPreference>(x => x.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<FeedPreference>().Property(x => x.EmailNotificationsEnabled).HasDefaultValue(true);
        modelBuilder.Entity<FeedPreference>().Property(x => x.SummaryCadence)
            .HasConversion<string>().HasMaxLength(20).HasDefaultValue(NotificationSummaryCadence.Immediate);
    }

    private static void ConfigureContent(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ContentItem>(entity =>
        {
            entity.Property(x => x.Title).HasMaxLength(250);
            entity.Property(x => x.SourceName).HasMaxLength(200);
            entity.Property(x => x.AdvertiserEmail).HasMaxLength(320);
            entity.Property(x => x.AdvertiserPhone).HasMaxLength(50);
            entity.HasIndex(x => new { x.Status, x.PublishedAt });
            entity.HasIndex(x => new { x.Type, x.Status });
            entity.HasOne(x => x.Author).WithMany().OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ContentAudience>(entity =>
        {
            entity.HasOne(x => x.College).WithMany().OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new
            {
                x.ContentItemId,
                x.InstitutionId,
                x.FacultyId,
                x.DepartmentId,
                x.ProgrammeId,
                x.AcademicLevelId
            }).IsUnique();
            entity.HasOne(x => x.Institution).WithMany().OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Faculty).WithMany().OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Department).WithMany().OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Programme).WithMany().OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.AcademicLevel).WithMany().OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ContentAttachment>(entity =>
        {
            entity.Property(x => x.FileName).HasMaxLength(255);
            entity.Property(x => x.Url).HasMaxLength(2048);
            entity.Property(x => x.ContentType).HasMaxLength(150);
        });
    }
}
