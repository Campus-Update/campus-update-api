using System.ComponentModel.DataAnnotations;
using CampusUpdate.Domain.Users;

namespace CampusUpdate.Api.Contracts;

public sealed record RegisterRequest(
    [Required, EmailAddress] string Email,
    [Required, MinLength(8)] string Password,
    [Required, MaxLength(100)] string FirstName,
    [Required, MaxLength(100)] string LastName,
    UserRole Role,
    Guid InstitutionId,
    Guid? FacultyId,
    Guid? DepartmentId,
    Guid? ProgrammeId,
    Guid? AcademicLevelId,
    string? MatriculationOrStaffNumber);

public sealed record LoginRequest([EmailAddress] string Email, string Password);
public sealed record ForgotPasswordRequest([Required, EmailAddress] string Email);
public sealed record ResetPasswordRequest(
    [Required, EmailAddress] string Email,
    [Required, RegularExpression("^[0-9]{8}$")] string Code,
    [Required, MinLength(8)] string NewPassword);
public sealed record ChangePasswordRequest(
    [Required] string CurrentPassword,
    [Required, MinLength(8)] string NewPassword);
public sealed record AuthSessionResponse(
    Guid Id,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastActiveAt,
    bool IsCurrent);
public sealed record RefreshRequest(string RefreshToken);
public sealed record AuthResponse(Guid UserId, string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt, bool MustChangePassword = false);
public sealed record UpdateProfileRequest(
    [Required, MaxLength(100)] string FirstName,
    [Required, MaxLength(100)] string LastName,
    string? MatriculationOrStaffNumber);
public sealed record AcademicSettingsRequest(
    Guid InstitutionId,
    Guid? FacultyId,
    Guid? DepartmentId,
    Guid? ProgrammeId,
    Guid? AcademicLevelId,
    bool NewsEnabled,
    bool AnnouncementsEnabled,
    bool EventsEnabled,
    bool AdvertisementsEnabled,
    bool PushNotificationsEnabled,
    bool AllCampusFeed = false);
public sealed record NotificationPreferencesRequest(
    bool EmailNotificationsEnabled,
    bool PushNotificationsEnabled,
    NotificationSummaryCadence SummaryCadence);
public sealed record NotificationPreferencesResponse(
    bool EmailNotificationsEnabled,
    bool PushNotificationsEnabled,
    NotificationSummaryCadence SummaryCadence);
public sealed record UserAdminPermissionsResponse(
    bool CanCreate,
    bool CanEdit,
    bool CanPublish,
    bool CanManage,
    bool CanPublishInstitutionWide,
    bool CanPublishUrgent,
    bool CanBroadcastEmergency);
public sealed record UserProfileResponse(
    Guid Id,
    string Email,
    string FirstName,
    string LastName,
    UserRole Role,
    string? MatriculationOrStaffNumber,
    Guid InstitutionId,
    Guid? FacultyId,
    Guid? DepartmentId,
    Guid? ProgrammeId,
    Guid? AcademicLevelId,
    bool NewsEnabled,
    bool AnnouncementsEnabled,
    bool EventsEnabled,
    bool AdvertisementsEnabled,
    bool PushNotificationsEnabled,
    bool AllCampusFeed,
    string? ProfileImageUrl,
    UserAdminPermissionsResponse Permissions,
    bool MustChangePassword,
    Guid? CollegeId = null);
