using System.Security.Claims;
using CampusUpdate.Api.Contracts;
using CampusUpdate.Domain.Users;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CampusUpdate.Api.Controllers;

[ApiController]
[Authorize(Roles = "LeadSchoolAdmin,CollegeAdmin,FacultyAdmin,DepartmentAdmin")]
[Route("api/v1/institution/users")]
public sealed class InstitutionUsersController(CampusUpdateDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<InstitutionUserPageResponse>> List(
        [FromQuery] UserRole? role,
        [FromQuery] bool? isActive,
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();

        var caller = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == userId && x.IsActive && !x.IsDeleted, cancellationToken);
        if (caller is null)
            return Unauthorized();

        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.Users.AsNoTracking()
            .Where(x => !x.IsDeleted && x.InstitutionId == caller.InstitutionId);
        if (role.HasValue)
            query = query.Where(x => x.Role == role.Value);
        if (isActive.HasValue)
            query = query.Where(x => x.IsActive == isActive.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.Email.Contains(term) ||
                x.FirstName.Contains(term) || x.LastName.Contains(term));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query.OrderBy(x => x.Email).ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new InstitutionUserListItemResponse(
                x.Id, x.Email, x.FirstName, x.LastName, x.Role, x.InstitutionId,
                x.CollegeId, x.FacultyId, x.DepartmentId, x.IsActive, x.CreatedAt))
            .ToListAsync(cancellationToken);

        return Ok(new InstitutionUserPageResponse(page, pageSize, totalCount, items));
    }
}
