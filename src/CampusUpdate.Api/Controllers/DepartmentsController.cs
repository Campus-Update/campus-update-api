using System.Security.Claims;
using CampusUpdate.Api.Contracts;
using CampusUpdate.Domain.Schools;
using CampusUpdate.Domain.Users;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CampusUpdate.Api.Controllers;

[ApiController]
[Authorize(Roles = "LeadSchoolAdmin,CollegeAdmin,FacultyAdmin,DepartmentAdmin,SuperAdmin")]
[Route("api/v1/departments")]
public sealed class DepartmentsController(CampusUpdateDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyCollection<DepartmentAdminResponse>>> GetDepartments(
        [FromQuery] Guid? institutionId,
        CancellationToken cancellationToken)
    {
        var user = await CurrentUser(cancellationToken);
        if (user is null) return Unauthorized();
        if (user.Role != UserRole.SuperAdmin)
        {
            if (institutionId.HasValue && institutionId.Value != user.InstitutionId) return Forbid();
            institutionId = user.InstitutionId;
        }

        var query = db.Departments.AsNoTracking()
            .Include(x => x.Institution).Include(x => x.Faculty)
            .Include(x => x.Programmes).ThenInclude(x => x.Levels)
            .AsQueryable();
        if (institutionId.HasValue)
            query = query.Where(x => x.InstitutionId == institutionId.Value);
        if (user.Role == UserRole.CollegeAdmin)
            query = query.Where(x => x.Faculty != null && x.Faculty.CollegeId == user.CollegeId);
        if (user.Role == UserRole.FacultyAdmin)
            query = query.Where(x => x.FacultyId == user.FacultyId);
        if (user.Role == UserRole.DepartmentAdmin)
            query = query.Where(x => x.Id == user.DepartmentId);

        var departments = await query.OrderBy(x => x.Institution.Name)
            .ThenBy(x => x.Faculty != null ? x.Faculty.Name : "").ThenBy(x => x.Name)
            .ToListAsync(cancellationToken);
        return Ok(departments.Select(ToResponse).ToArray());
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<DepartmentAdminResponse>> GetDepartment(Guid id, CancellationToken cancellationToken)
    {
        var user = await CurrentUser(cancellationToken);
        if (user is null) return Unauthorized();
        var department = await db.Departments.AsNoTracking()
            .Include(x => x.Institution).Include(x => x.Faculty)
            .Include(x => x.Programmes).ThenInclude(x => x.Levels)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (department is null ||
            (user.Role != UserRole.SuperAdmin && department.InstitutionId != user.InstitutionId) ||
            (user.Role == UserRole.CollegeAdmin && department.Faculty?.CollegeId != user.CollegeId) ||
            (user.Role == UserRole.FacultyAdmin && department.FacultyId != user.FacultyId) ||
            (user.Role == UserRole.DepartmentAdmin && department.Id != user.DepartmentId))
            return NotFound();
        return Ok(ToResponse(department));
    }

    private async Task<AppUser?> CurrentUser(CancellationToken cancellationToken) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.IsActive, cancellationToken)
            : null;

    private static DepartmentAdminResponse ToResponse(Department department) => new(
        department.Id,
        department.Name,
        department.Code,
        department.FacultyId,
        department.Faculty?.Name,
        department.InstitutionId,
        department.Institution.Name,
        department.Programmes.OrderBy(x => x.Name).Select(programme => new ProgrammeResponse(
            programme.Id,
            programme.Name,
            programme.Code,
            programme.Levels.OrderBy(x => x.SortOrder)
                .Select(level => new AcademicLevelResponse(level.Id, level.Name, level.SortOrder)).ToArray()
        )
        { DepartmentId = department.Id }).ToArray());
}
