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
    [MaxLength(30)] string? Code,
    Guid? ParentId = null,
    int SortOrder = 0,
    bool IsActive = true);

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
        if (request.UsesAcademicLevels == true && request.UsesDepartments != true)
            return BadRequest(new ProblemDetails { Title = "Academic levels require departments and programmes to be in use." });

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
        var name = request.Name.Trim();
        var code = request.Code?.Trim() ?? "";
        if (kind != "levels" && code.Length == 0) return BadRequest("Code is required.");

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
                var department = new Department { InstitutionId = institutionId, FacultyId = request.ParentId, Name = name, Code = code, IsActive = request.IsActive };
                db.Departments.Add(department); id = department.Id;
                break;
            case "programmes":
                if (request.ParentId is null || !await db.Departments.AnyAsync(x => x.Id == request.ParentId && x.InstitutionId == institutionId && x.IsActive, cancellationToken))
                    return BadRequest("An active parent department is required.");
                if (await db.Programmes.AnyAsync(x => x.DepartmentId == request.ParentId && x.Code == code, cancellationToken)) return Conflict("Code already exists.");
                var programme = new Programme { DepartmentId = request.ParentId.Value, Name = name, Code = code, IsActive = request.IsActive };
                db.Programmes.Add(programme); id = programme.Id;
                break;
            case "levels":
                if (request.ParentId is null || !await db.Programmes.AnyAsync(x => x.Id == request.ParentId && x.Department.InstitutionId == institutionId && x.IsActive, cancellationToken))
                    return BadRequest("An active parent programme is required.");
                if (await db.AcademicLevels.AnyAsync(x => x.ProgrammeId == request.ParentId && x.Name == name, cancellationToken)) return Conflict("Level already exists.");
                var level = new AcademicLevel { ProgrammeId = request.ParentId.Value, Name = name, SortOrder = request.SortOrder, IsActive = request.IsActive };
                db.AcademicLevels.Add(level); id = level.Id;
                break;
            default:
                return NotFound();
        }

        await db.SaveChangesAsync(cancellationToken);
        return Created($"/api/v1/admin/schools/{institutionId}/structure/{kind}/{id}", new { id, institutionId, kind, name, code, request.ParentId, request.SortOrder, request.IsActive });
    }

    [HttpPut("{kind}/{id:guid}")]
    public async Task<IActionResult> Update(Guid institutionId, string kind, Guid id,
        SchoolStructureRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name)) return BadRequest("Name is required.");
        var name = request.Name.Trim();
        var code = request.Code?.Trim() ?? "";
        if (kind != "levels" && code.Length == 0) return BadRequest("Code is required.");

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
                break;
            case "programmes":
                var programme = await db.Programmes.SingleOrDefaultAsync(x => x.Id == id && x.Department.InstitutionId == institutionId, cancellationToken);
                if (programme is null) return NotFound();
                if (request.ParentId != programme.DepartmentId) return BadRequest("Moving a programme is not supported.");
                if (await db.Programmes.AnyAsync(x => x.Id != id && x.DepartmentId == programme.DepartmentId && x.Code == code, cancellationToken)) return Conflict("Code already exists.");
                programme.Name = name; programme.Code = code; programme.IsActive = request.IsActive;
                break;
            case "levels":
                var level = await db.AcademicLevels.SingleOrDefaultAsync(x => x.Id == id && x.Programme.Department.InstitutionId == institutionId, cancellationToken);
                if (level is null) return NotFound();
                if (request.ParentId != level.ProgrammeId) return BadRequest("Moving a level is not supported.");
                if (await db.AcademicLevels.AnyAsync(x => x.Id != id && x.ProgrammeId == level.ProgrammeId && x.Name == name, cancellationToken)) return Conflict("Level already exists.");
                level.Name = name; level.SortOrder = request.SortOrder; level.IsActive = request.IsActive;
                break;
            default:
                return NotFound();
        }

        await db.SaveChangesAsync(cancellationToken);
        return Ok(new { id, institutionId, kind, name, code, request.ParentId, request.SortOrder, request.IsActive });
    }
}
