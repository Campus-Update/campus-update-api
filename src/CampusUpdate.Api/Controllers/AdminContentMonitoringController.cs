using System.Security.Claims;
using CampusUpdate.Api.Contracts;
using CampusUpdate.Domain.Content;
using CampusUpdate.Domain.Users;
using CampusUpdate.Infrastructure.Media;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CampusUpdate.Api.Controllers;

[ApiController]
[Authorize(Roles = "LeadSchoolAdmin,SuperAdmin")]
[Route("api/v1/admin/content")]
public sealed class AdminContentMonitoringController(
    CampusUpdateDbContext db,
    IMediaStorage mediaStorage) : ControllerBase
{
    [HttpGet]
    [HttpGet("pending")]
    public async Task<ActionResult<AdminModerationContentPageResponse>> ListContent(
        [FromQuery] Guid? institutionId,
        [FromQuery] ContentType? type,
        [FromQuery] ContentStatus? status,
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();

        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == userId && x.IsActive, cancellationToken);
        if (user is null) return Unauthorized();
        if (user.Role == UserRole.LeadSchoolAdmin)
        {
            if (institutionId.HasValue && institutionId != user.InstitutionId) return Forbid();
            institutionId = user.InstitutionId;
        }

        var query = db.ContentItems.AsNoTracking().AsQueryable();
        if (HttpContext.Request.Path.Value?.EndsWith("/pending", StringComparison.OrdinalIgnoreCase) == true)
            query = query.Where(x => x.Status == ContentStatus.PendingApproval);
        if (institutionId.HasValue)
            query = query.Where(x => x.Audiences.Any(a => a.InstitutionId == institutionId.Value));
        if (type.HasValue)
            query = query.Where(x => x.Type == type.Value);
        if (status.HasValue)
            query = query.Where(x => x.Status == status.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.Title.Contains(term) || x.Body.Contains(term) ||
                (x.Summary != null && x.Summary.Contains(term)));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .Include(x => x.Author)
            .Include(x => x.Audiences)
            .OrderByDescending(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        var contentIds = items.Select(x => x.Id).ToArray();
        var uniqueReach = await db.ContentViews.AsNoTracking().Where(x => contentIds.Contains(x.ContentItemId))
            .GroupBy(x => x.ContentItemId).Select(x => new { ContentId = x.Key, Count = x.Count() })
            .ToDictionaryAsync(x => x.ContentId, x => x.Count, cancellationToken);
        var notificationOpens = await db.UserNotifications.AsNoTracking()
            .Where(x => x.ContentItemId.HasValue && contentIds.Contains(x.ContentItemId.Value) && x.OpenedAt != null)
            .GroupBy(x => x.ContentItemId!.Value).Select(x => new { ContentId = x.Key, Count = x.Count() })
            .ToDictionaryAsync(x => x.ContentId, x => x.Count, cancellationToken);
        var responses = items.Select(x => new AdminModerationContentResponse(
            x.Id,
            x.Title,
            x.Body,
            x.Summary,
            x.Category,
            x.CoverImageUrl,
            x.Type,
            x.Status,
            x.Urgency,
            x.SourceType,
            x.SourceName,
            x.CreatedAt,
            x.EventStartsAt,
            x.EventEndsAt,
            x.EventLocation,
            x.RegistrationUrl,
            x.SponsorName,
            x.TargetUrl,
            x.AuthorId,
            x.Author.Email,
            $"{x.Author.FirstName} {x.Author.LastName}".Trim(),
            x.Audiences.Select(a => new AdminContentAudienceResponse(
                a.InstitutionId,
                a.FacultyId,
                a.DepartmentId,
                a.ProgrammeId,
                a.AcademicLevelId,
                a.TargetAudience)).ToArray(),
            uniqueReach.GetValueOrDefault(x.Id),
            notificationOpens.GetValueOrDefault(x.Id),
            uniqueReach.GetValueOrDefault(x.Id),
            uniqueReach.GetValueOrDefault(x.Id))).ToArray();
        for (var index = 0; index < responses.Length; index++)
        {
            var imageUrl = responses[index].ImageUrl;
            if (!string.IsNullOrWhiteSpace(imageUrl) && imageUrl.StartsWith("content/", StringComparison.Ordinal))
                responses[index] = responses[index] with
                {
                    ImageUrl = await mediaStorage.CreateDownloadUrlAsync(imageUrl, TimeSpan.FromMinutes(15), cancellationToken)
                };
        }

        return Ok(new AdminModerationContentPageResponse(page, pageSize, totalCount, responses));
    }
}
