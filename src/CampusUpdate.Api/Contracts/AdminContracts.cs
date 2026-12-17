using System.ComponentModel.DataAnnotations;
using CampusUpdate.Domain.Users;

namespace CampusUpdate.Api.Contracts;

public sealed record CreateSchoolRequest(
    [Required, MaxLength(200)] string Name,
    [Required, MaxLength(120), RegularExpression("^[a-z0-9]+(?:-[a-z0-9]+)*$")] string Slug,
    [Required, MaxLength(100)] string State,
    bool IsActive = true)
{
    [MaxLength(30)] public string? Acronym { get; init; }
    [MaxLength(100)] public string? SchoolType { get; init; }
    [MaxLength(200)] public string? Location { get; init; }
    [EmailAddress, MaxLength(320)] public string? ContactEmail { get; init; }
    [Phone, MaxLength(50)] public string? ContactPhone { get; init; }
    [MaxLength(100)] public string? RolloutScope { get; init; }
    [MaxLength(2000)] public string? Notes { get; init; }
    public bool IsPubliclyListed { get; init; } = true;
}

public sealed record AdminSchoolResponse(Guid Id, string Name, string Slug, string? State, bool IsActive)
{
    public string? Acronym { get; init; }
    public string? SchoolType { get; init; }
    public string? Location { get; init; }
    public string? ContactEmail { get; init; }
    public string? ContactPhone { get; init; }
    public string? RolloutScope { get; init; }
    public string? Notes { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    public bool IsPubliclyListed { get; init; } = true;
}
public sealed record UpdateSchoolRequest(
    [Required, MaxLength(200)] string Name,
    [Required, MaxLength(120), RegularExpression("^[a-z0-9]+(?:-[a-z0-9]+)*$")] string Slug,
    [Required, MaxLength(100)] string State,
    [MaxLength(30)] string? Acronym,
    [MaxLength(2048)] string? LogoUrl)
{
    [MaxLength(100)] public string? SchoolType { get; init; }
    [MaxLength(200)] public string? Location { get; init; }
    [EmailAddress, MaxLength(320)] public string? ContactEmail { get; init; }
    [Phone, MaxLength(50)] public string? ContactPhone { get; init; }
    [MaxLength(100)] public string? RolloutScope { get; init; }
    [MaxLength(2000)] public string? Notes { get; init; }
}
public sealed record PatchSchoolRequest(
    [MaxLength(200)] string? Name,
    [MaxLength(120)] string? Slug,
    [MaxLength(100)] string? State,
    [MaxLength(30)] string? Acronym,
    [MaxLength(100)] string? SchoolType,
    [MaxLength(200)] string? Location,
    [EmailAddress, MaxLength(320)] string? ContactEmail,
    [Phone, MaxLength(50)] string? ContactPhone,
    [MaxLength(100)] string? RolloutScope,
    [MaxLength(2000)] string? Notes,
    bool? IsActive)
{
    public bool? IsPubliclyListed { get; init; }
}
public sealed record UpdateSchoolStatusRequest(bool IsActive);

public sealed record AdminSchoolListItemResponse(
    Guid Id,
    string Name,
    string Slug,
    string? State,
    string? Acronym,
    string? LogoUrl,
    bool IsActive,
    int StudentCount,
    int StaffCount,
    int AdminCount,
    int LiveContentCount,
    int WeeklyActiveCount = 0,
    int ViewCount = 0);

public sealed record AdminSchoolPageResponse(
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyCollection<AdminSchoolListItemResponse> Items);

public sealed record AdminSchoolDetailResponse(
    Guid Id,
    string Name,
    string Slug,
    string? State,
    string? Acronym,
    string? LogoUrl,
    bool IsActive,
    int StudentCount,
    int StaffCount,
    int AdminCount,
    int LiveContentCount,
    IReadOnlyCollection<FacultyResponse> Faculties)
{
    public IReadOnlyCollection<AcademicLevelResponse> Levels { get; init; } = [];
    public IReadOnlyCollection<CollegeResponse> Colleges { get; init; } = [];
    public IReadOnlyCollection<DepartmentResponse> Departments { get; init; } = [];
    public SchoolStructureSettingsResponse StructureSettings { get; init; } = new(true, true, true, true);
    public string? SchoolType { get; init; }
    public string? Location { get; init; }
    public string? ContactEmail { get; init; }
    public string? ContactPhone { get; init; }
    public string? RolloutScope { get; init; }
    public string? Notes { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
}

public sealed record InstitutionStatsResponse(
    int TotalInstitutions,
    int ActiveInstitutions,
    int PendingVerificationInstitutions,
    int StudentsReached);

/// <summary>Registration totals and expected student coverage for one department.</summary>
public sealed record DepartmentRegistrationStatsResponse(
    Guid InstitutionId,
    string InstitutionName,
    Guid? FacultyId,
    string? FacultyName,
    Guid DepartmentId,
    string DepartmentName,
    int StudentRegistrations,
    int StaffRegistrations,
    int TotalRegistrations,
    int? ExpectedStudentCount,
    decimal? CoveragePercentage);

public sealed record WeeklyActiveStudentsResponse(
    Guid InstitutionId,
    DateTimeOffset Since,
    int ActiveStudentCount);

public sealed record DepartmentAdminResponse(
    Guid Id,
    string Name,
    string Code,
    Guid? FacultyId,
    string? FacultyName,
    Guid InstitutionId,
    string InstitutionName,
    IReadOnlyCollection<ProgrammeResponse> Programmes);

public sealed record AdminPlatformSettingsRequest(
    [Required, MaxLength(200)] string PlatformName,
    [EmailAddress, MaxLength(320)] string? SupportEmail,
    [Phone, MaxLength(50)] string? SupportPhone,
    bool MaintenanceMode,
    [Range(typeof(decimal), "0", "9999999999")] decimal ListingFee,
    [Range(1, 365)] int InvoiceDays,
    bool HoldEventsUntilPayment);

public sealed record AdminPlatformSettingsResponse(
    string PlatformName,
    string? SupportEmail,
    string? SupportPhone,
    bool MaintenanceMode,
    decimal ListingFee,
    int InvoiceDays,
    bool HoldEventsUntilPayment,
    DateTimeOffset UpdatedAt);

public sealed record CreateInitialLeadSchoolAdminRequest(
    [Required, EmailAddress] string Email,
    [Required, MinLength(12)] string Password,
    [Required, MaxLength(100)] string FirstName,
    [Required, MaxLength(100)] string LastName,
    Guid InstitutionId);

public sealed record CreateInstitutionAdministratorRequest(
    [Required, EmailAddress] string Email,
    [MinLength(12)] string? Password,
    [MaxLength(100)] string? FirstName,
    [MaxLength(100)] string? LastName,
    Guid InstitutionId,
    UserRole Role,
    Guid? FacultyId = null,
    Guid? DepartmentId = null,
    AdminPermissionsRequest? Permissions = null,
    Guid? ProgrammeId = null,
    Guid? AcademicLevelId = null,
    Guid? CollegeId = null)
{
    [MaxLength(201)] public string? Name { get; init; }
}

public sealed record AdminPermissionsRequest(
    bool CanCreate = true,
    bool CanEdit = true,
    bool CanPublish = false,
    bool CanManage = false,
    bool CanPublishInstitutionWide = false,
    bool CanPublishUrgent = false,
    bool CanBroadcastEmergency = false);

public sealed record InstitutionAdministratorResponse(
    Guid Id,
    string Email,
    string FirstName,
    string LastName,
    UserRole Role,
    Guid InstitutionId,
    bool IsActive,
    Guid? FacultyId,
    Guid? DepartmentId,
    AdminPermissionsRequest Permissions,
    Guid? ProgrammeId = null,
    Guid? AcademicLevelId = null,
    Guid? CollegeId = null,
    DateTimeOffset? CreatedAt = null,
    DateTimeOffset? LastActiveAt = null);

public sealed record UpdateInstitutionAdministratorRequest(
    UserRole? Role = null,
    bool? IsActive = null,
    Guid? FacultyId = null,
    Guid? DepartmentId = null,
    AdminPermissionsRequest? Permissions = null,
    Guid? ProgrammeId = null,
    Guid? AcademicLevelId = null,
    Guid? CollegeId = null);

public sealed record UpdateAdminUserRequest(UserRole Role, bool IsActive);
public sealed record SuspendAdminUserRequest(bool IsSuspended, [MaxLength(1000)] string? Reason);
public sealed record ReplaceAdminUserRequest(
    [Required, EmailAddress, MaxLength(320)] string Email,
    [Required, MaxLength(100)] string FirstName,
    [Required, MaxLength(100)] string LastName,
    Guid InstitutionId,
    UserRole Role,
    bool IsActive);
public sealed record AdminUserResponse(
    Guid Id, string Email, UserRole Role, Guid InstitutionId, bool IsActive,
    string FirstName, string LastName,
    bool IsSuspended = false,
    string? SuspensionReason = null,
    DateTimeOffset? SuspendedAt = null);

public sealed record AdminUserListItemResponse(
    Guid Id,
    string Email,
    string FirstName,
    string LastName,
    UserRole Role,
    Guid InstitutionId,
    string InstitutionName,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastActiveAt,
    bool IsSuspended = false,
    string? SuspensionReason = null,
    DateTimeOffset? SuspendedAt = null);

public sealed record AdminUserPageResponse(
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyCollection<AdminUserListItemResponse> Items);

/// <summary>A user visible to an administrator in their institution.</summary>
public sealed record InstitutionUserListItemResponse(
    Guid Id,
    string Email,
    string FirstName,
    string LastName,
    UserRole Role,
    Guid InstitutionId,
    Guid? CollegeId,
    Guid? FacultyId,
    Guid? DepartmentId,
    bool IsActive,
    DateTimeOffset CreatedAt);

/// <summary>A paginated list of users in an institution.</summary>
public sealed record InstitutionUserPageResponse(
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyCollection<InstitutionUserListItemResponse> Items);

public sealed record AdminAuditLogResponse(
    Guid Id,
    Guid ActorId,
    string? ActorName,
    string? ActorEmail,
    UserRole? ActorRole,
    string Action,
    string ActionTag,
    Guid TargetId,
    string TargetType,
    Guid InstitutionId,
    string? InstitutionName,
    string Details,
    DateTimeOffset CreatedAt);

public sealed record AdminAuditLogPageResponse(
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyCollection<AdminAuditLogResponse> Items);

public sealed record AdminContentAudienceResponse(
    Guid InstitutionId,
    Guid? FacultyId,
    Guid? DepartmentId,
    Guid? ProgrammeId,
    Guid? AcademicLevelId,
    CampusUpdate.Domain.Content.TargetAudience TargetAudience);

public sealed record AdminModerationContentResponse(
    Guid Id,
    string Title,
    string Body,
    string? Summary,
    string? Category,
    string? ImageUrl,
    CampusUpdate.Domain.Content.ContentType Type,
    CampusUpdate.Domain.Content.ContentStatus Status,
    CampusUpdate.Domain.Content.UrgencyLevel Urgency,
    CampusUpdate.Domain.Content.SourceType SourceType,
    string SourceName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EventStartsAt,
    DateTimeOffset? EventEndsAt,
    string? EventLocation,
    string? RegistrationUrl,
    string? SponsorName,
    string? TargetUrl,
    Guid AuthorId,
    string AuthorEmail,
    string AuthorName,
    IReadOnlyCollection<AdminContentAudienceResponse> Audiences,
    int UniqueReachCount = 0,
    int NotificationOpenCount = 0,
    int Views = 0,
    int ReachCount = 0);

public sealed record AdminModerationContentPageResponse(
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyCollection<AdminModerationContentResponse> Items);
