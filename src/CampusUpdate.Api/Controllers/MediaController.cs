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
[Authorize]
[Route("api/v1/media")]
public sealed class MediaController(CampusUpdateDbContext db, IMediaStorage storage) : ControllerBase
{
    private static readonly HashSet<string> AllowedTypes = new(StringComparer.OrdinalIgnoreCase)
        { "image/jpeg", "image/png", "image/webp", "application/pdf" };
    private const long MaxImageBytes = 5 * 1024 * 1024;
    private const long MaxPdfBytes = 10 * 1024 * 1024;

    [Authorize]
    [HttpGet("local")]
    public IActionResult DownloadLocal([FromQuery] string key, [FromServices] LocalMediaStorage? localStorage)
    {
        if (localStorage is null || string.IsNullOrWhiteSpace(key)) return NotFound();
        var path = localStorage.ResolveForRead(key);
        if (!System.IO.File.Exists(path)) return NotFound();
        return PhysicalFile(path, ResolveContentType(path));
    }

    private static string ResolveContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".pdf" => "application/pdf",
        _ => "application/octet-stream"
    };

    [Authorize(Roles = "LeadSchoolAdmin,CollegeAdmin,FacultyAdmin,DepartmentAdmin,SuperAdmin")]
    [HttpPost("content/{contentId:guid}")]
    [RequestSizeLimit(MaxPdfBytes)]
    public async Task<ActionResult<MediaUploadResponse>> Upload(Guid contentId, IFormFile file, CancellationToken cancellationToken)
    {
        if (file.Length == 0 || !AllowedTypes.Contains(file.ContentType))
            return BadRequest(new ProblemDetails { Title = "Only JPEG, PNG, WebP, and PDF files are allowed." });
        var max = file.ContentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) ? MaxPdfBytes : MaxImageBytes;
        if (file.Length > max) return BadRequest(new ProblemDetails { Title = $"The file exceeds the {max / (1024 * 1024)} MB limit." });
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return Unauthorized();
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == userId && x.IsActive, cancellationToken);
        var content = await db.ContentItems.Include(x => x.Audiences).SingleOrDefaultAsync(x => x.Id == contentId, cancellationToken);
        if (user is null) return Unauthorized();
        if (content is null) return NotFound();
        if (!user.Role.CanManageContent(content.Type)) return Forbid();
        if (user.Role != UserRole.SuperAdmin && content.Audiences.Any(x => x.InstitutionId != user.InstitutionId)) return Forbid();
        if (user.Role is UserRole.CollegeAdmin or UserRole.FacultyAdmin or UserRole.DepartmentAdmin)
        {
            if (!user.AdminPermissions.CanEdit || content.Audiences.Any(a => !CanAccess(user, a))) return Forbid();
        }
        var safeName = Path.GetFileName(file.FileName).Replace(" ", "-", StringComparison.Ordinal);
        var key = $"content/{contentId:N}/{Guid.NewGuid():N}-{safeName}";
        await using var stream = file.OpenReadStream();
        await storage.UploadAsync(stream, key, file.ContentType, file.Length, cancellationToken);
        var attachment = new ContentAttachment { ContentItemId = contentId, FileName = safeName, Url = key, ContentType = file.ContentType, SizeBytes = file.Length };
        db.ContentAttachments.Add(attachment);
        if (file.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            content.CoverImageUrl = key;
        await db.SaveChangesAsync(cancellationToken);
        var url = await storage.CreateDownloadUrlAsync(key, TimeSpan.FromMinutes(15), cancellationToken);
        return Created($"/api/v1/media/{attachment.Id}", new MediaUploadResponse(attachment.Id, safeName, file.ContentType, file.Length, url));
    }

    [Authorize]
    [HttpGet("{attachmentId:guid}")]
    public async Task<ActionResult<MediaUploadResponse>> Download(Guid attachmentId, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return Unauthorized();
        var user = await db.Users.AsNoTracking().Include(x => x.FeedPreference).Include(x => x.Faculty)
            .SingleOrDefaultAsync(x => x.Id == userId && x.IsActive, cancellationToken);
        var attachment = await db.ContentAttachments.AsNoTracking().Include(x => x.ContentItem).ThenInclude(x => x.Audiences).SingleOrDefaultAsync(x => x.Id == attachmentId, cancellationToken);
        if (user is null) return Unauthorized();
        if (attachment is null) return NotFound();
        var userCollegeId = user.CollegeId ?? user.Faculty?.CollegeId;
        var visible = user.Role == UserRole.SuperAdmin ||
            (user.Role.IsInstitutionAdministrator() && user.Role.CanManageContent(attachment.ContentItem.Type) &&
             attachment.ContentItem.Audiences.Any() && attachment.ContentItem.Audiences.All(a => CanAccess(user, a))) ||
            (attachment.ContentItem.Status == ContentStatus.Published && attachment.ContentItem.Audiences.Any(a =>
                a.InstitutionId == user.InstitutionId &&
                (a.TargetAudience == TargetAudience.All || (a.TargetAudience == TargetAudience.Students && user.Role == UserRole.Student) || (a.TargetAudience == TargetAudience.Staff && user.Role == UserRole.Staff)) &&
                ((a.CollegeId == null || a.CollegeId == userCollegeId) &&
                  (a.FacultyId == null || a.FacultyId == user.FacultyId) &&
                  (a.DepartmentId == null || a.DepartmentId == user.DepartmentId) &&
                  (a.ProgrammeId == null || a.ProgrammeId == user.ProgrammeId) &&
                  (a.AcademicLevelId == null || a.AcademicLevelId == user.AcademicLevelId))));

        if (!visible) return NotFound();
        var url = await storage.CreateDownloadUrlAsync(attachment.Url, TimeSpan.FromMinutes(15), cancellationToken);
        return Ok(new MediaUploadResponse(attachment.Id, attachment.FileName, attachment.ContentType, attachment.SizeBytes, url));
    }

    [Authorize(Roles = "LeadSchoolAdmin,CollegeAdmin,FacultyAdmin,DepartmentAdmin,SuperAdmin")]
    [HttpDelete("{attachmentId:guid}")]
    public async Task<IActionResult> Delete(Guid attachmentId, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return Unauthorized();
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == userId && x.IsActive, cancellationToken);
        if (user is null) return Unauthorized();

        var attachment = await db.ContentAttachments.Include(x => x.ContentItem).ThenInclude(x => x.Audiences)
            .SingleOrDefaultAsync(x => x.Id == attachmentId, cancellationToken);
        if (attachment is null) return NotFound();
        var content = attachment.ContentItem;
        if (!user.Role.CanManageContent(content.Type)) return Forbid();
        if (user.Role != UserRole.SuperAdmin && content.Audiences.Any(x => x.InstitutionId != user.InstitutionId))
            return Forbid();
        if (user.Role is (UserRole.CollegeAdmin or UserRole.FacultyAdmin or UserRole.DepartmentAdmin) &&
            (!user.AdminPermissions.CanEdit || content.Audiences.Any(a => !CanAccess(user, a)))) return Forbid();

        if (attachment.Url.StartsWith("content/", StringComparison.Ordinal))
            await storage.DeleteAsync(attachment.Url, cancellationToken);
        if (content.CoverImageUrl == attachment.Url)
            content.CoverImageUrl = null;
        db.ContentAttachments.Remove(attachment);
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private static bool CanAccess(AppUser user, ContentAudience audience) =>
        audience.InstitutionId == user.InstitutionId &&
        (user.Role == UserRole.LeadSchoolAdmin ||
         (user.Role == UserRole.CollegeAdmin && user.CollegeId != null && audience.CollegeId == user.CollegeId) ||
         (user.Role == UserRole.FacultyAdmin && user.FacultyId != null && audience.FacultyId == user.FacultyId) ||
         (user.Role == UserRole.DepartmentAdmin && user.DepartmentId != null &&
          audience.FacultyId == user.FacultyId && audience.DepartmentId == user.DepartmentId));
}
