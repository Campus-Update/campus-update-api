using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json;
using CampusUpdate.Api.Contracts;
using CampusUpdate.Domain.Schools;
using CampusUpdate.Domain.Users;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CampusUpdate.Api.Controllers;

public sealed record SchoolStructureRequest(
    [Required, MaxLength(200)] string Name,
    [MaxLength(200)] string? Code,
    Guid? ParentId = null,
    int SortOrder = 0,
    bool IsActive = true,
    [Range(0, int.MaxValue)] int? ExpectedStudentCount = null);

public sealed record SchoolStructureSettingsRequest(
    [Required] bool? UsesColleges,
    [Required] bool? UsesFaculties,
    [Required] bool? UsesDepartments,
    [Required] bool? UsesAcademicLevels);

[ApiController]
[Authorize(Roles = "SuperAdmin")]
[Route("api/v1/admin/schools/{institutionId:guid}/structure")]
public sealed class SchoolStructureController(CampusUpdateDbContext db) : ControllerBase
{
    [HttpGet("colleges/count")]
    public async Task<ActionResult<CollegeCountResponse>> GetCollegeCount(
        Guid institutionId, CancellationToken cancellationToken)
    {
        if (!await db.Institutions.AnyAsync(x => x.Id == institutionId, cancellationToken))
            return NotFound();

        var count = await db.Colleges.CountAsync(
            college => college.InstitutionId == institutionId, cancellationToken);
        return Ok(new CollegeCountResponse(institutionId, count));
    }

    [HttpGet("settings")]
    public async Task<ActionResult<SchoolStructureSettingsResponse>> GetSettings(
        Guid institutionId, CancellationToken cancellationToken)
    {
        var school = await db.Institutions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == institutionId, cancellationToken);
        return school is null ? NotFound() : Ok(SchoolStructureResponses.Settings(school));
    }

    [HttpPut("settings")]
    public async Task<ActionResult<SchoolStructureSettingsResponse>> UpdateSettings(
        Guid institutionId, SchoolStructureSettingsRequest request, CancellationToken cancellationToken)
    {
        var school = await db.Institutions.SingleOrDefaultAsync(x => x.Id == institutionId, cancellationToken);
        if (school is null) return NotFound();
        if (request.UsesColleges == true && request.UsesFaculties != true)
            return BadRequest(new ProblemDetails { Title = "Colleges require faculties to be in use." });

        var previous = SchoolStructureResponses.Settings(school);
        school.UsesColleges = request.UsesColleges!.Value;
        school.UsesFaculties = request.UsesFaculties!.Value;
        school.UsesDepartments = request.UsesDepartments!.Value;
        school.UsesAcademicLevels = request.UsesAcademicLevels!.Value;
        var current = SchoolStructureResponses.Settings(school);
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!),
            Action = "SchoolStructureSettingsUpdated",
            TargetId = institutionId,
            InstitutionId = institutionId,
            Details = JsonSerializer.Serialize(new { previous, current })
        });
        await db.SaveChangesAsync(cancellationToken);
        return Ok(current);
    }

    [HttpPost("{kind}")]
    public async Task<IActionResult> Create(Guid institutionId, string kind,
        SchoolStructureRequest request, CancellationToken cancellationToken)
    {
        if (!await db.Institutions.AnyAsync(x => x.Id == institutionId, cancellationToken)) return NotFound();
        if (string.IsNullOrWhiteSpace(request.Name)) return BadRequest("Name is required.");
        if (!string.Equals(kind, "departments", StringComparison.OrdinalIgnoreCase) &&
            request.ExpectedStudentCount.HasValue)
            return BadRequest("ExpectedStudentCount is only supported for departments.");
        var name = request.Name.Trim();
        var code = string.IsNullOrWhiteSpace(request.Code) ? name : request.Code.Trim();
        if (kind != "levels" && code.Length > 200) return BadRequest("Code must be at most 200 characters.");

        Guid id;
        switch (kind.ToLowerInvariant())
        {
            case "colleges":
                if (request.ParentId is not null) return BadRequest("Colleges have no parent.");
                if (await db.Colleges.AnyAsync(x => x.InstitutionId == institutionId && x.Code == code, cancellationToken)) return Conflict("Code already exists.");
                var college = new College { InstitutionId = institutionId, Name = name, Code = code, IsActive = request.IsActive };
                db.Colleges.Add(college); id = college.Id;
                break;
            case "faculties":
                if (request.ParentId is not null && !await db.Colleges.AnyAsync(x => x.Id == request.ParentId && x.InstitutionId == institutionId && x.IsActive, cancellationToken))
                    return BadRequest("The parent college is invalid or inactive.");
                if (await db.Faculties.AnyAsync(x => x.InstitutionId == institutionId && x.Code == code, cancellationToken)) return Conflict("Code already exists.");
                var faculty = new Faculty { InstitutionId = institutionId, CollegeId = request.ParentId, Name = name, Code = code, IsActive = request.IsActive };
                db.Faculties.Add(faculty); id = faculty.Id;
                break;
            case "departments":
                if (request.ParentId is not null && !await db.Faculties.AnyAsync(x => x.Id == request.ParentId && x.InstitutionId == institutionId && x.IsActive && (x.College == null || x.College.IsActive), cancellationToken))
                    return BadRequest("The parent faculty is invalid or inactive.");
                if (await db.Departments.AnyAsync(x => x.InstitutionId == institutionId && x.Code == code, cancellationToken)) return Conflict("Code already exists.");
                var department = new Department
                {
                    InstitutionId = institutionId,
                    FacultyId = request.ParentId,
                    Name = name,
                    Code = code,
                    IsActive = request.IsActive,
                    ExpectedStudentCount = request.ExpectedStudentCount
                };
                db.Departments.Add(department); id = department.Id;
                break;
            case "programmes":
                if (request.ParentId is not null && !await db.Departments.AnyAsync(x => x.Id == request.ParentId && x.InstitutionId == institutionId && x.IsActive, cancellationToken))
                    return BadRequest("The parent department is invalid or inactive.");
                if (await db.Programmes.AnyAsync(x => x.InstitutionId == institutionId && x.DepartmentId == request.ParentId && x.Code == code, cancellationToken)) return Conflict("Code already exists.");
                var programme = new Programme { InstitutionId = institutionId, DepartmentId = request.ParentId, Name = name, Code = code, IsActive = request.IsActive };
                db.Programmes.Add(programme); id = programme.Id;
                break;
            case "levels":
                if (request.ParentId is not null && !await db.Programmes.AnyAsync(x => x.Id == request.ParentId && x.InstitutionId == institutionId && x.IsActive, cancellationToken))
                    return BadRequest("The parent programme is invalid or inactive.");
                if (await db.AcademicLevels.AnyAsync(x => x.InstitutionId == institutionId && x.ProgrammeId == request.ParentId && x.Name == name, cancellationToken)) return Conflict("Level already exists.");
                var level = new AcademicLevel { InstitutionId = institutionId, ProgrammeId = request.ParentId, Name = name, SortOrder = request.SortOrder, IsActive = request.IsActive };
                db.AcademicLevels.Add(level); id = level.Id;
                break;
            default:
                return NotFound();
        }

        await db.SaveChangesAsync(cancellationToken);
        return Created($"/api/v1/admin/schools/{institutionId}/structure/{kind}/{id}",
            new
            {
                id,
                institutionId,
                kind,
                name,
                code,
                request.ParentId,
                request.SortOrder,
                request.IsActive,
                request.ExpectedStudentCount
            });
    }

    [HttpPut("{kind}/{id:guid}")]
    public async Task<IActionResult> Update(Guid institutionId, string kind, Guid id,
        SchoolStructureRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name)) return BadRequest("Name is required.");
        if (!string.Equals(kind, "departments", StringComparison.OrdinalIgnoreCase) &&
            request.ExpectedStudentCount.HasValue)
            return BadRequest("ExpectedStudentCount is only supported for departments.");
        var name = request.Name.Trim();
        var code = string.IsNullOrWhiteSpace(request.Code) ? name : request.Code.Trim();
        if (kind != "levels" && code.Length > 200) return BadRequest("Code must be at most 200 characters.");

        switch (kind.ToLowerInvariant())
        {
            case "colleges":
                var college = await db.Colleges.SingleOrDefaultAsync(x => x.Id == id && x.InstitutionId == institutionId, cancellationToken);
                if (college is null) return NotFound();
                if (request.ParentId is not null) return BadRequest("Colleges have no parent.");
                if (await db.Colleges.AnyAsync(x => x.Id != id && x.InstitutionId == institutionId && x.Code == code, cancellationToken)) return Conflict("Code already exists.");
                college.Name = name; college.Code = code; college.IsActive = request.IsActive;
                break;
            case "faculties":
                var faculty = await db.Faculties.SingleOrDefaultAsync(x => x.Id == id && x.InstitutionId == institutionId, cancellationToken);
                if (faculty is null) return NotFound();
                if (request.ParentId != faculty.CollegeId) return BadRequest("Moving a faculty is not supported.");
                if (await db.Faculties.AnyAsync(x => x.Id != id && x.InstitutionId == institutionId && x.Code == code, cancellationToken)) return Conflict("Code already exists.");
                faculty.Name = name; faculty.Code = code; faculty.IsActive = request.IsActive;
                break;
            case "departments":
                var department = await db.Departments.SingleOrDefaultAsync(x => x.Id == id && x.InstitutionId == institutionId, cancellationToken);
                if (department is null) return NotFound();
                if (request.ParentId != department.FacultyId) return BadRequest("Moving a department is not supported.");
                if (await db.Departments.AnyAsync(x => x.Id != id && x.InstitutionId == institutionId && x.Code == code, cancellationToken)) return Conflict("Code already exists.");
                department.Name = name; department.Code = code; department.IsActive = request.IsActive;
                if (request.ExpectedStudentCount.HasValue)
                    department.ExpectedStudentCount = request.ExpectedStudentCount.Value;
                break;
            case "programmes":
                var programme = await db.Programmes.SingleOrDefaultAsync(x => x.Id == id && x.InstitutionId == institutionId, cancellationToken);
                if (programme is null) return NotFound();
                if (request.ParentId != programme.DepartmentId) return BadRequest("Moving a programme is not supported.");
                if (await db.Programmes.AnyAsync(x => x.Id != id && x.InstitutionId == institutionId && x.DepartmentId == programme.DepartmentId && x.Code == code, cancellationToken)) return Conflict("Code already exists.");
                programme.Name = name; programme.Code = code; programme.IsActive = request.IsActive;
                break;
            case "levels":
                var level = await db.AcademicLevels.SingleOrDefaultAsync(x => x.Id == id && x.InstitutionId == institutionId, cancellationToken);
                if (level is null) return NotFound();
                if (request.ParentId != level.ProgrammeId) return BadRequest("Moving a level is not supported.");
                if (await db.AcademicLevels.AnyAsync(x => x.Id != id && x.InstitutionId == institutionId && x.ProgrammeId == level.ProgrammeId && x.Name == name, cancellationToken)) return Conflict("Level already exists.");
                level.Name = name; level.SortOrder = request.SortOrder; level.IsActive = request.IsActive;
                break;
            default:
                return NotFound();
        }

        await db.SaveChangesAsync(cancellationToken);
        return Ok(new { id, institutionId, kind, name, code, request.ParentId, request.SortOrder, request.IsActive });
    }

    [HttpDelete("{kind}/{id:guid}")]
    public async Task<IActionResult> Delete(Guid institutionId, string kind, Guid id,
        CancellationToken cancellationToken)
    {
        var normalizedKind = kind.ToLowerInvariant();
        var colleges = new List<College>();
        var faculties = new List<Faculty>();
        var departments = new List<Department>();
        var programmes = new List<Programme>();
        var levels = new List<AcademicLevel>();
        string name;

        switch (normalizedKind)
        {
            case "colleges":
                var college = await db.Colleges.SingleOrDefaultAsync(
                    x => x.Id == id && x.InstitutionId == institutionId, cancellationToken);
                if (college is null) return NotFound();
                colleges.Add(college);
                name = college.Name;
                faculties = await db.Faculties
                    .Where(x => x.InstitutionId == institutionId && x.CollegeId == id)
                    .ToListAsync(cancellationToken);
                break;
            case "faculties":
                var faculty = await db.Faculties.SingleOrDefaultAsync(
                    x => x.Id == id && x.InstitutionId == institutionId, cancellationToken);
                if (faculty is null) return NotFound();
                faculties.Add(faculty);
                name = faculty.Name;
                break;
            case "departments":
                var department = await db.Departments.SingleOrDefaultAsync(
                    x => x.Id == id && x.InstitutionId == institutionId, cancellationToken);
                if (department is null) return NotFound();
                departments.Add(department);
                name = department.Name;
                break;
            case "programmes":
                var programme = await db.Programmes.SingleOrDefaultAsync(
                    x => x.Id == id && x.InstitutionId == institutionId, cancellationToken);
                if (programme is null) return NotFound();
                programmes.Add(programme);
                name = programme.Name;
                break;
            case "levels":
                var level = await db.AcademicLevels.SingleOrDefaultAsync(
                    x => x.Id == id && x.InstitutionId == institutionId, cancellationToken);
                if (level is null) return NotFound();
                levels.Add(level);
                name = level.Name;
                break;
            default:
                return NotFound();
        }

        if (normalizedKind is "colleges" or "faculties")
        {
            var facultyIds = faculties.Select(x => x.Id).ToArray();
            departments = await db.Departments
                .Where(x => x.InstitutionId == institutionId
                    && x.FacultyId.HasValue
                    && facultyIds.Contains(x.FacultyId.Value))
                .ToListAsync(cancellationToken);
        }

        if (normalizedKind is "colleges" or "faculties" or "departments")
        {
            var departmentIds = departments.Select(x => x.Id).ToArray();
            programmes = await db.Programmes
                .Where(x => x.InstitutionId == institutionId
                    && x.DepartmentId.HasValue && departmentIds.Contains(x.DepartmentId.Value))
                .ToListAsync(cancellationToken);
        }

        if (normalizedKind is "colleges" or "faculties" or "departments" or "programmes")
        {
            var programmeIds = programmes.Select(x => x.Id).ToArray();
            levels = await db.AcademicLevels
                .Where(x => x.InstitutionId == institutionId
                    && x.ProgrammeId.HasValue
                    && programmeIds.Contains(x.ProgrammeId.Value))
                .ToListAsync(cancellationToken);
        }

        var collegeIds = colleges.Select(x => x.Id).ToArray();
        var facultyIdsToDelete = faculties.Select(x => x.Id).ToArray();
        var departmentIdsToDelete = departments.Select(x => x.Id).ToArray();
        var programmeIdsToDelete = programmes.Select(x => x.Id).ToArray();
        var levelIds = levels.Select(x => x.Id).ToArray();
        var assignedUsers = await db.Users.Where(user =>
            (user.CollegeId.HasValue && collegeIds.Contains(user.CollegeId.Value))
                || (user.FacultyId.HasValue && facultyIdsToDelete.Contains(user.FacultyId.Value))
                || (user.DepartmentId.HasValue && departmentIdsToDelete.Contains(user.DepartmentId.Value))
                || (user.ProgrammeId.HasValue && programmeIdsToDelete.Contains(user.ProgrammeId.Value))
                || (user.AcademicLevelId.HasValue && levelIds.Contains(user.AcademicLevelId.Value)))
            .ToListAsync(cancellationToken);
        var hasActiveUsers = assignedUsers.Any(user => user.IsActive && !user.IsDeleted);
        if (hasActiveUsers)
        {
            return Conflict(new ProblemDetails
            {
                Title = "This item cannot be deleted while active users are assigned to it or its nested items."
            });
        }

        var hasAssignedAudiences = await db.ContentAudiences.AnyAsync(audience =>
            (audience.CollegeId.HasValue && collegeIds.Contains(audience.CollegeId.Value))
                || (audience.FacultyId.HasValue && facultyIdsToDelete.Contains(audience.FacultyId.Value))
                || (audience.DepartmentId.HasValue && departmentIdsToDelete.Contains(audience.DepartmentId.Value))
                || (audience.ProgrammeId.HasValue && programmeIdsToDelete.Contains(audience.ProgrammeId.Value))
                || (audience.AcademicLevelId.HasValue && levelIds.Contains(audience.AcademicLevelId.Value)),
            cancellationToken);
        if (hasAssignedAudiences)
        {
            return Conflict(new ProblemDetails
            {
                Title = "This item cannot be deleted while content audiences are assigned to it or its nested items."
            });
        }

        foreach (var user in assignedUsers)
        {
            if (user.CollegeId.HasValue && collegeIds.Contains(user.CollegeId.Value))
                user.CollegeId = null;
            if (user.FacultyId.HasValue && facultyIdsToDelete.Contains(user.FacultyId.Value))
                user.FacultyId = null;
            if (user.DepartmentId.HasValue && departmentIdsToDelete.Contains(user.DepartmentId.Value))
                user.DepartmentId = null;
            if (user.ProgrammeId.HasValue && programmeIdsToDelete.Contains(user.ProgrammeId.Value))
                user.ProgrammeId = null;
            if (user.AcademicLevelId.HasValue && levelIds.Contains(user.AcademicLevelId.Value))
                user.AcademicLevelId = null;
        }

        db.AcademicLevels.RemoveRange(levels);
        db.Programmes.RemoveRange(programmes);
        db.Departments.RemoveRange(departments);
        db.Faculties.RemoveRange(faculties);
        db.Colleges.RemoveRange(colleges);
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!),
            Action = "SchoolStructureItemDeleted",
            TargetId = id,
            InstitutionId = institutionId,
            Details = JsonSerializer.Serialize(new
            {
                kind = normalizedKind,
                name,
                detachedUsers = assignedUsers.Count,
                deleted = new
                {
                    colleges = colleges.Count,
                    faculties = faculties.Count,
                    departments = departments.Count,
                    programmes = programmes.Count,
                    levels = levels.Count
                }
            })
        });
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }
}
