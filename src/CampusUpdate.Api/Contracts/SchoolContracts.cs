using System.ComponentModel.DataAnnotations;

namespace CampusUpdate.Api.Contracts;

public sealed record SchoolStructureSettingsResponse(
    bool UsesColleges, bool UsesFaculties, bool UsesDepartments, bool UsesAcademicLevels);

public sealed record AcademicLevelResponse(Guid Id, string Name, int SortOrder)
{
    public bool IsActive { get; init; } = true;
}
public sealed record ProgrammeResponse(Guid Id, string Name, string Code, IReadOnlyCollection<AcademicLevelResponse> Levels)
{
    public bool IsActive { get; init; } = true;
    public Guid? DepartmentId { get; init; }
}
public sealed record DepartmentResponse(Guid Id, string Name, string Code, IReadOnlyCollection<ProgrammeResponse> Programmes)
{
    public bool IsActive { get; init; } = true;
    public Guid? FacultyId { get; init; }
}
public sealed record FacultyResponse(Guid Id, string Name, string Code, IReadOnlyCollection<DepartmentResponse> Departments)
{
    public bool IsActive { get; init; } = true;
    public Guid? CollegeId { get; init; }
}
public sealed record CollegeResponse(Guid Id, string Name, string Code, bool IsActive);
/// <summary>Returns the number of colleges configured for an institution.</summary>
public sealed record CollegeCountResponse(Guid InstitutionId, int CollegeCount);
public sealed record InstitutionResponse(Guid Id, string Name, string Slug, string? Acronym, string? LogoUrl, IReadOnlyCollection<FacultyResponse> Faculties)
{
    public IReadOnlyCollection<AcademicLevelResponse> Levels { get; init; } = [];
    public IReadOnlyCollection<CollegeResponse> Colleges { get; init; } = [];
    public IReadOnlyCollection<DepartmentResponse> Departments { get; init; } = [];
    public IReadOnlyCollection<ProgrammeResponse> Programmes { get; init; } = [];
    public SchoolStructureSettingsResponse StructureSettings { get; init; } = new(true, true, true, true);
}
public sealed record InstitutionAdminResponse(Guid Id, string Name, string Slug, string? Acronym, string? LogoUrl, bool IsActive, IReadOnlyCollection<FacultyResponse> Faculties)
{
    public IReadOnlyCollection<AcademicLevelResponse> Levels { get; init; } = [];
    public IReadOnlyCollection<CollegeResponse> Colleges { get; init; } = [];
    public IReadOnlyCollection<DepartmentResponse> Departments { get; init; } = [];
    public IReadOnlyCollection<ProgrammeResponse> Programmes { get; init; } = [];
    public SchoolStructureSettingsResponse StructureSettings { get; init; } = new(true, true, true, true);
}
public sealed record CreateAcademicCalendarRequest(
    Guid InstitutionId,
    [Required, MaxLength(250)] string Title,
    [Required, MaxLength(50)] string AcademicSession,
    [MaxLength(2048)] string? ImageUrl,
    DateTimeOffset PublishedAt,
    bool IsOfficial = true,
    string Status = "Draft");
public sealed record AcademicCalendarResponse(
    Guid Id,
    Guid InstitutionId,
    string Title,
    string AcademicSession,
    string ImageUrl,
    DateTimeOffset PublishedAt,
    string Status = "Draft",
    bool IsOfficial = true,
    DateTimeOffset? CreatedAt = null);
public sealed class CalendarUploadRequest
{
    public Guid? CalendarId { get; set; }
    public Guid InstitutionId { get; set; }
    [Required, MaxLength(250)] public string Title { get; set; } = "";
    [Required, MaxLength(50)] public string AcademicSession { get; set; } = "";
    public string Status { get; set; } = "Draft";
    public DateTimeOffset? PublishedAt { get; set; }
    public Microsoft.AspNetCore.Http.IFormFile? File { get; set; }
}
