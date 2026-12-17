using CampusUpdate.Domain.Common;
using CampusUpdate.Domain.Schools;

namespace CampusUpdate.Domain.Users;

public enum UserRole
{
    Student = 0,
    Staff = 1,
    // 2 was the retired SchoolAdmin role. Keep the numeric gap to preserve
    // stable values while the migration upgrades existing account rows.
    SuperAdmin = 3,
    LeadSchoolAdmin = 4,
    // Numeric values 2, 5, 6, and 9 are retired and remain reserved.
    FacultyAdmin = 7,
    DepartmentAdmin = 8,
    CollegeAdmin = 10
}

public enum NotificationSummaryCadence
{
    Immediate,
    Daily,
    Weekly,
    Never
}

public sealed class AppUser : Entity
{
    public required string Email { get; set; }
    public required string PasswordHash { get; set; }
    public string? GoogleSubject { get; set; }
    public required string FirstName { get; set; }
    public required string LastName { get; set; }
    public UserRole Role { get; set; }
    public string? MatriculationOrStaffNumber { get; set; }
    public string? ProfileImageKey { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsDeleted { get; set; }
    public bool IsSuspended { get; set; }
    public string? SuspensionReason { get; set; }
    public DateTimeOffset? SuspendedAt { get; set; }
    public bool MustChangePassword { get; set; }
    public bool EmailVerified { get; set; }
    public string? EmailVerificationCodeHash { get; set; }
    public DateTimeOffset? EmailVerificationExpiresAt { get; set; }
    public int EmailVerificationAttempts { get; set; }
    public string? PasswordResetCodeHash { get; set; }
    public DateTimeOffset? PasswordResetExpiresAt { get; set; }
    public DateTimeOffset? PasswordResetRequestedAt { get; set; }
    public int PasswordResetAttempts { get; set; }
    public Guid InstitutionId { get; set; }
    public Institution Institution { get; set; } = null!;
    public Guid? CollegeId { get; set; }
    public College? College { get; set; }
    public Guid? FacultyId { get; set; }
    public Faculty? Faculty { get; set; }
    public Guid? DepartmentId { get; set; }
    public Department? Department { get; set; }
    public Guid? ProgrammeId { get; set; }
    public Programme? Programme { get; set; }
    public Guid? AcademicLevelId { get; set; }
    public AcademicLevel? AcademicLevel { get; set; }
    public AdminPermissions AdminPermissions { get; set; } = new();
    public FeedPreference FeedPreference { get; set; } = null!;
    public string? RefreshTokenHash { get; set; }
    public DateTimeOffset? RefreshTokenExpiresAt { get; set; }
}

public sealed class AdminPermissions
{
    public bool CanCreate { get; set; } = true;
    public bool CanEdit { get; set; } = true;
    public bool CanPublish { get; set; }
    // Retained for existing database rows; approval is no longer exposed by the API.
    public bool CanApprove { get; set; }
    public bool CanManage { get; set; }
    public bool CanPublishInstitutionWide { get; set; }
    public bool CanPublishUrgent { get; set; }
    public bool CanBroadcastEmergency { get; set; }
}

public sealed class FeedPreference : Entity
{
    public bool AllCampusFeed { get; set; }
    public Guid UserId { get; set; }
    public AppUser User { get; set; } = null!;
    public bool NewsEnabled { get; set; } = true;
    public bool AnnouncementsEnabled { get; set; } = true;
    public bool EventsEnabled { get; set; } = true;
    public bool AdvertisementsEnabled { get; set; } = true;
    public bool PushNotificationsEnabled { get; set; } = true;
    public bool EmailNotificationsEnabled { get; set; } = true;
    public NotificationSummaryCadence SummaryCadence { get; set; } = NotificationSummaryCadence.Immediate;
}
