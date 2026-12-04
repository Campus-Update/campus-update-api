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
[Authorize(Roles = "LeadSchoolAdmin,FacultyAdmin,DepartmentAdmin,CourseRep,SuperAdmin")]
[Route("api/v1/institutions")]
public sealed class InstitutionsController(CampusUpdateDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyCollection<InstitutionAdminResponse>>> GetInstitutions(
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

        var query = InstitutionGraph();
        if (institutionId.HasValue)
            query = query.Where(institution => institution.Id == institutionId.Value);

        var institutions = await query.OrderBy(institution => institution.Name)
            .ToListAsync(cancellationToken);
        return Ok(institutions.Select(SchoolStructureResponses.Admin).ToArray());
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<InstitutionAdminResponse>> GetInstitution(
        Guid id, CancellationToken cancellationToken)
    {
        var user = await CurrentUser(cancellationToken);
        if (user is null) return Unauthorized();
        var institution = await InstitutionGraph()
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (institution is null ||
            (user.Role != UserRole.SuperAdmin && institution.Id != user.InstitutionId))
            return NotFound();
        return Ok(SchoolStructureResponses.Admin(institution));
    }

    private IQueryable<Institution> InstitutionGraph() => db.Institutions.AsNoTracking().WithStructure();

    private async Task<AppUser?> CurrentUser(CancellationToken cancellationToken) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? await db.Users.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == id && x.IsActive, cancellationToken)
            : null;

}
