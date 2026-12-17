using CampusUpdate.Domain.Common;

namespace CampusUpdate.Domain.Schools;

public sealed class Institution : Entity
{
    public required string Name { get; set; }
    public required string Slug { get; set; }
    public string? State { get; set; }
    public string? Acronym { get; set; }
    public string? LogoUrl { get; set; }
    public string? SchoolType { get; set; }
    public string? Location { get; set; }
    public string? ContactEmail { get; set; }
    public string? ContactPhone { get; set; }
    public string? RolloutScope { get; set; }
    public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsPubliclyListed { get; set; } = true;
    public bool UsesColleges { get; set; } = true;
    public bool UsesFaculties { get; set; } = true;
    public bool UsesDepartments { get; set; } = true;
    public bool UsesAcademicLevels { get; set; } = true;
    public ICollection<Faculty> Faculties { get; set; } = [];
    public ICollection<College> Colleges { get; set; } = [];
    public ICollection<Department> Departments { get; set; } = [];
    public ICollection<Programme> Programmes { get; set; } = [];
    public ICollection<AcademicLevel> Levels { get; set; } = [];
    public ICollection<AcademicCalendar> AcademicCalendars { get; set; } = [];
}

public sealed class College : Entity
{
    public required string Name { get; set; }
    public required string Code { get; set; }
    public bool IsActive { get; set; } = true;
    public Guid InstitutionId { get; set; }
    public Institution Institution { get; set; } = null!;
    public ICollection<Faculty> Faculties { get; set; } = [];
}

public sealed class AcademicCalendar : Entity
{
    public required string Title { get; set; }
    public required string AcademicSession { get; set; }
    public required string ImageUrl { get; set; }
    public bool IsOfficial { get; set; } = true;
    public AcademicCalendarStatus Status { get; set; } = AcademicCalendarStatus.Published;
    public DateTimeOffset PublishedAt { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public Guid InstitutionId { get; set; }
    public Institution Institution { get; set; } = null!;
}

public enum AcademicCalendarStatus
{
    Draft = 0,
    Published = 1,
    PendingApproval = 2,
    Rejected = 3
}

public sealed class Faculty : Entity
{
    public required string Name { get; set; }
    public required string Code { get; set; }
    public bool IsActive { get; set; } = true;
    public Guid? CollegeId { get; set; }
    public College? College { get; set; }
    public Guid InstitutionId { get; set; }
    public Institution Institution { get; set; } = null!;
    public ICollection<Department> Departments { get; set; } = [];
}

public sealed class Department : Entity
{
    public required string Name { get; set; }
    public required string Code { get; set; }
    public int? ExpectedStudentCount { get; set; }
    public bool IsActive { get; set; } = true;
    public Guid InstitutionId { get; set; }
    public Institution Institution { get; set; } = null!;
    public Guid? FacultyId { get; set; }
    public Faculty? Faculty { get; set; }
    public ICollection<Programme> Programmes { get; set; } = [];
}

public sealed class Programme : Entity
{
    public required string Name { get; set; }
    public required string Code { get; set; }
    public bool IsActive { get; set; } = true;
    public Guid InstitutionId { get; set; }
    public Institution Institution { get; set; } = null!;
    public Guid? DepartmentId { get; set; }
    public Department? Department { get; set; }
    public ICollection<AcademicLevel> Levels { get; set; } = [];
}

public sealed class AcademicLevel : Entity
{
    public required string Name { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public Guid InstitutionId { get; set; }
    public Institution Institution { get; set; } = null!;
    public Guid? ProgrammeId { get; set; }
    public Programme? Programme { get; set; }
}
