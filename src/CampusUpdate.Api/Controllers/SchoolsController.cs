using CampusUpdate.Api.Contracts;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CampusUpdate.Api.Controllers;

[ApiController]
[Route("api/v1/schools")]
public sealed class SchoolsController(CampusUpdateDbContext db) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyCollection<InstitutionResponse>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<InstitutionResponse>>> Get(CancellationToken cancellationToken)
    {
        var schools = await db.Institutions.AsNoTracking().Where(x => x.IsActive && x.IsPubliclyListed)
            .WithStructure().OrderBy(x => x.Name).ToListAsync(cancellationToken);
        return Ok(schools.Select(SchoolStructureResponses.Public).ToArray());
    }
}
