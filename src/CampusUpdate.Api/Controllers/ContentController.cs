using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using CampusUpdate.Api.Contracts;
using CampusUpdate.Api.Schools;
using CampusUpdate.Domain.Content;
using CampusUpdate.Domain.Users;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using CampusUpdate.Api.Notifications;
using CampusUpdate.Infrastructure.Media;

namespace CampusUpdate.Api.Controllers;

[ApiController]
[Route("api/v1/content")]
public sealed class ContentController(CampusUpdateDbContext db, NotificationDispatcher notifications, IMediaStorage mediaStorage) : ControllerBase
{
    [Authorize]
    [HttpGet]
    [HttpGet("/api/v1/feed")]
    public async Task<ActionResult<IReadOnlyCollection<ContentResponse>>> GetFeed(
        [FromQuery] ContentType? type,
        [FromQuery] UrgencyLevel? urgency,
        [FromQuery] Guid? facultyId,
        [FromQuery] Guid? departmentId,
        [FromQuery] Guid? academicLevelId,
        [FromQuery] string? search,
        [FromQuery] string? category = null,
        [FromQuery] ContentStatus? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();

        var user = await db.Users.AsNoTracking()
            .Include(x => x.FeedPreference).Include(x => x.Faculty)
            .SingleOrDefaultAsync(x => x.Id == userId, cancellationToken);
        if (user is null)
            return Unauthorized();
        if (user.Role.IsInstitutionAdministrator() || user.Role == UserRole.SuperAdmin)
        {
            if (facultyId.HasValue || departmentId.HasValue || academicLevelId.HasValue)
                return BadRequest(new ProblemDetails { Title = "Academic profile filters are only available on the personalized feed." });

            var managedQuery = db.ContentItems.AsNoTracking().AsQueryable();
            if (user.Role != UserRole.SuperAdmin)
                managedQuery = managedQuery.Where(x => x.Audiences.Any(a => a.InstitutionId == user.InstitutionId));
            if (user.Role == UserRole.CollegeAdmin)
                managedQuery = managedQuery.Where(x => user.CollegeId != null && x.Audiences.All(a => a.CollegeId == user.CollegeId));
            if (user.Role == UserRole.FacultyAdmin)
                managedQuery = managedQuery.Where(x => user.FacultyId != null && x.Audiences.All(a => a.FacultyId == user.FacultyId));
            if (user.Role == UserRole.DepartmentAdmin)
                managedQuery = managedQuery.Where(x => user.DepartmentId != null && x.Audiences.All(a => a.DepartmentId == user.DepartmentId));
            if (status.HasValue)
                managedQuery = managedQuery.Where(x => x.Status == status.Value);
            if (type.HasValue)
                managedQuery = managedQuery.Where(x => x.Type == type.Value);
            if (!string.IsNullOrWhiteSpace(category))
                managedQuery = managedQuery.Where(x => x.Category == category.Trim());
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                managedQuery = managedQuery.Where(x => x.Title.Contains(term) || x.Body.Contains(term) ||
                    (x.Summary != null && x.Summary.Contains(term)));
            }

            var managedItems = await managedQuery
                .OrderByDescending(x => x.UpdatedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(x => new ContentResponse(x.Id, x.Title, x.Body, x.Type, x.Status, x.Urgency, x.SourceType,
                    x.SourceName, x.PublishedAt, x.Category,
                    db.ContentViews.Count(v => v.ContentItemId == x.Id),
                    db.UserNotifications.Count(n => n.ContentItemId == x.Id && n.OpenedAt != null),
                    db.ContentViews.Count(v => v.ContentItemId == x.Id),
                    x.EventStartsAt, x.EventEndsAt, x.EventLocation, x.RegistrationUrl, x.SponsorName, x.TargetUrl,
                    x.CreatedAt, x.UpdatedAt, x.CoverImageUrl, x.IsEmergencyAlert,
                    x.AdvertiserEmail, x.AdvertiserPhone, x.CampaignStartsAt, x.CampaignEndsAt))
                .ToListAsync(cancellationToken);
            return Ok(await AddSignedImageUrlsAsync(managedItems, cancellationToken));
        }

        if (status.HasValue && status != ContentStatus.Published)
            return Forbid();
        if ((facultyId.HasValue && facultyId != user.FacultyId) ||
            (departmentId.HasValue && departmentId != user.DepartmentId) ||
            (academicLevelId.HasValue && academicLevelId != user.AcademicLevelId))
            return Forbid();

        var userCollegeId = user.CollegeId ?? user.Faculty?.CollegeId;
        var query = db.ContentItems.AsNoTracking().Where(x =>
            x.Status == ContentStatus.Published &&
            (x.IsEmergencyAlert ||
             (x.Type == ContentType.News && user.FeedPreference.NewsEnabled) ||
             (x.Type == ContentType.Announcement && user.FeedPreference.AnnouncementsEnabled) ||
             (x.Type == ContentType.Event && user.FeedPreference.EventsEnabled) ||
             (x.Type == ContentType.Advertisement && user.FeedPreference.AdvertisementsEnabled)) &&
            x.Audiences.Any(a =>
                a.InstitutionId == user.InstitutionId &&
                (a.TargetAudience == TargetAudience.All || (a.TargetAudience == TargetAudience.Students && user.Role == UserRole.Student) || (a.TargetAudience == TargetAudience.Staff && user.Role == UserRole.Staff)) &&
                ((a.CollegeId == null || a.CollegeId == userCollegeId) &&
                (a.FacultyId == null || a.FacultyId == user.FacultyId) &&
                (a.DepartmentId == null || a.DepartmentId == user.DepartmentId) &&
                (a.ProgrammeId == null || a.ProgrammeId == user.ProgrammeId) &&
                (a.AcademicLevelId == null || a.AcademicLevelId == user.AcademicLevelId))));
        if (!string.IsNullOrWhiteSpace(category)) query = query.Where(x => x.Category == category.Trim());
        if (type.HasValue)
            query = query.Where(x => x.Type == type.Value);
        if (urgency.HasValue)
            query = query.Where(x => x.Urgency == urgency.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.Title.Contains(term) || x.Body.Contains(term) ||
                (x.Summary != null && x.Summary.Contains(term)));
        }

        var items = await query
            .OrderByDescending(x => x.Urgency)
            .ThenByDescending(x => x.PublishedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new ContentResponse(x.Id, x.Title, x.Body, x.Type, x.Status, x.Urgency, x.SourceType,
                x.SourceName, x.PublishedAt, x.Category,
                db.ContentViews.Count(v => v.ContentItemId == x.Id),
                db.UserNotifications.Count(n => n.ContentItemId == x.Id && n.OpenedAt != null),
                db.ContentViews.Count(v => v.ContentItemId == x.Id),
                x.EventStartsAt, x.EventEndsAt, x.EventLocation, x.RegistrationUrl, x.SponsorName, x.TargetUrl,
                x.CreatedAt, x.UpdatedAt, x.CoverImageUrl, x.IsEmergencyAlert,
                x.AdvertiserEmail, x.AdvertiserPhone, x.CampaignStartsAt, x.CampaignEndsAt))
            .ToListAsync(cancellationToken);
        db.UserActivities.Add(new CampusUpdate.Domain.Notifications.UserActivity { UserId = user.Id, InstitutionId = user.InstitutionId, ActivityType = "feed_fetch", OccurredAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(cancellationToken);
        return Ok(await AddSignedImageUrlsAsync(items, cancellationToken));
    }

    [Authorize(Roles = "LeadSchoolAdmin,SuperAdmin")]
    [HttpGet("pending-approval")]
    public async Task<ActionResult<IReadOnlyCollection<ContentResponse>>> GetPendingApproval(
        [FromQuery] Guid? institutionId,
        [FromQuery] ContentType? type,
        CancellationToken cancellationToken)
    {
        var user = await CurrentUser(cancellationToken);
        if (user is null) return Unauthorized();
        if (user.Role == UserRole.LeadSchoolAdmin)
        {
            if (institutionId.HasValue && institutionId != user.InstitutionId) return Forbid();
            institutionId = user.InstitutionId;
        }

        var query = db.ContentItems.AsNoTracking()
            .Where(x => x.Status == ContentStatus.PendingApproval);
        if (institutionId.HasValue)
            query = query.Where(x => x.Audiences.Any(a => a.InstitutionId == institutionId.Value));
        if (type.HasValue)
            query = query.Where(x => x.Type == type.Value);

        var items = await query.OrderByDescending(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .Select(x => new ContentResponse(
                x.Id, x.Title, x.Body, x.Type, x.Status, x.Urgency, x.SourceType, x.SourceName,
                x.PublishedAt, x.Category,
                db.ContentViews.Count(v => v.ContentItemId == x.Id),
                db.UserNotifications.Count(n => n.ContentItemId == x.Id && n.OpenedAt != null),
                db.ContentViews.Count(v => v.ContentItemId == x.Id),
                x.EventStartsAt, x.EventEndsAt, x.EventLocation, x.RegistrationUrl, x.SponsorName,
                x.TargetUrl, x.CreatedAt, x.UpdatedAt, x.CoverImageUrl, x.IsEmergencyAlert,
                x.AdvertiserEmail, x.AdvertiserPhone, x.CampaignStartsAt, x.CampaignEndsAt))
            .ToListAsync(cancellationToken);
        return Ok(await AddSignedImageUrlsAsync(items, cancellationToken));
    }

    [Authorize(Roles = "LeadSchoolAdmin,CollegeAdmin,FacultyAdmin,DepartmentAdmin,SuperAdmin")]
    [HttpPut("{id:guid}")]
    [HttpPatch("{id:guid}")]
    public async Task<ActionResult<ContentResponse>> Update(Guid id, UpdateContentRequest request, CancellationToken cancellationToken)
    {
        var user = await CurrentUser(cancellationToken);
        if (user is null) return Unauthorized();
        var item = await db.ContentItems.Include(x => x.Audiences).SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (item is null) return NotFound();
        if (!user.Role.CanManageContent(item.Type)) return Forbid();
        if (!CanEdit(user) || item.Audiences.Any(a => !CanTarget(user, a))) return Forbid();
        if (user.Role != UserRole.SuperAdmin && item.Audiences.Any(a => a.InstitutionId != user.InstitutionId)) return Forbid();
        if (item.Type == ContentType.Announcement && request.Urgency == UrgencyLevel.Urgent &&
            !CanPublishUrgent(user))
            return Forbid();
        if (item.Status is ContentStatus.Published or ContentStatus.Archived) return Conflict(new ProblemDetails { Title = "Published content must be archived before editing." });
        var previousStatus = item.Status;
        if (request.Audiences is null || request.Audiences.Count == 0)
            return BadRequest(new ProblemDetails { Title = "At least one audience is required." });
        if (user.Role != UserRole.SuperAdmin && request.Audiences.Any(a => a.InstitutionId != user.InstitutionId)) return Forbid();
        if (request.Audiences.Any(a => !CanTarget(user, a))) return Forbid();
        foreach (var audience in request.Audiences)
            if (!await AudienceIsValid(audience, cancellationToken)) return BadRequest(new ProblemDetails { Title = "The selected audience hierarchy is invalid." });
        if (request.EventStartsAt is not null && request.StartsAt is not null && request.EventStartsAt != request.StartsAt)
            return BadRequest(new ProblemDetails { Title = "startsAt and eventStartsAt must match when both are supplied." });
        if (request.EventLocation is not null && request.Venue is not null && request.EventLocation != request.Venue)
            return BadRequest(new ProblemDetails { Title = "venue and eventLocation must match when both are supplied." });
        var eventStartsAt = request.EventStartsAt ?? request.StartsAt;
        if (request.EventEndsAt < eventStartsAt) return BadRequest(new ProblemDetails { Title = "EventEndsAt cannot be before EventStartsAt." });
        if (request.CampaignEndsAt < request.CampaignStartsAt) return BadRequest(new ProblemDetails { Title = "CampaignEndsAt cannot be before CampaignStartsAt." });
        item.Title = request.Title.Trim(); item.Body = request.Body.Trim(); item.Summary = request.Summary?.Trim(); item.Category = request.Category?.Trim();
        item.Urgency = request.Urgency; item.SourceName = request.SourceName.Trim(); item.EventStartsAt = eventStartsAt;
        item.EventEndsAt = request.EventEndsAt; item.EventLocation = (request.EventLocation ?? request.Venue)?.Trim(); item.RegistrationUrl = request.RegistrationUrl;
        item.SponsorName = request.SponsorName?.Trim(); item.TargetUrl = request.TargetUrl;
        item.AdvertiserEmail = request.AdvertiserEmail?.Trim(); item.AdvertiserPhone = request.AdvertiserPhone?.Trim();
        item.CampaignStartsAt = request.CampaignStartsAt; item.CampaignEndsAt = request.CampaignEndsAt;
        ReplaceAudiences(item, request.Audiences);
        if (item.Status == ContentStatus.Rejected)
            item.Status = ContentStatus.Draft;
        Audit("ContentUpdated", item.Id, request.Audiences.First().InstitutionId,
            new { targetType = "Content", actionTag = ContentActionTag(item.Type), item.Title, previousStatus, currentStatus = item.Status, audienceInstitutionIds = request.Audiences.Select(a => a.InstitutionId).Distinct().ToArray() });
        await db.SaveChangesAsync(cancellationToken);
        return Ok(await ToResponseAsync(item, cancellationToken));
    }

    [Authorize(Roles = "LeadSchoolAdmin,CollegeAdmin,FacultyAdmin,DepartmentAdmin,SuperAdmin")]
    [HttpPatch("{id:guid}/status")]
    public async Task<ActionResult<ContentResponse>> ChangeStatus(Guid id, ChangeContentStatusRequest request, CancellationToken cancellationToken)
    {
        var user = await CurrentUser(cancellationToken);
        if (user is null) return Unauthorized();
        var item = await db.ContentItems.Include(x => x.Audiences).SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (item is null) return NotFound();
        if (!user.Role.CanManageContent(item.Type)) return Forbid();
        if (item.Audiences.Any(a => !CanTarget(user, a))) return Forbid();
        if (user.Role != UserRole.SuperAdmin && item.Audiences.Any(a => a.InstitutionId != user.InstitutionId)) return Forbid();
        var allowed = request.Status switch
        {
            ContentStatus.Published => CanPublish(user) &&
                item.Status is ContentStatus.Draft or ContentStatus.PendingApproval,
            ContentStatus.Archived => CanManage(user) && item.Status == ContentStatus.Published,
            _ => false
        };
        if (!allowed)
            return BadRequest(new ProblemDetails
            {
                Title = "Invalid content status transition.",
                Detail = $"Cannot change {item.Status} to {request.Status}. Admins can publish Draft content directly."
            });
        if (request.Status == ContentStatus.Published && user.Role.IsInstitutionAdministrator() &&
            user.Role != UserRole.LeadSchoolAdmin && item.AuthorId != user.Id)
            return Forbid();
        if (request.Status == ContentStatus.Published && item.Urgency == UrgencyLevel.Urgent && !CanPublishUrgent(user))
            return Forbid();
        var previousStatus = item.Status;
        item.Status = request.Status; item.PublishedAt = request.Status == ContentStatus.Published ? DateTimeOffset.UtcNow : item.PublishedAt;
        Audit("ContentStatusChanged", item.Id, item.Audiences.First().InstitutionId,
            new { targetType = "Content", actionTag = ContentActionTag(item.Type), item.Title, previousStatus, currentStatus = request.Status });
        await db.SaveChangesAsync(cancellationToken);
        if (request.Status == ContentStatus.Published)
            await notifications.QueuePublishedContentAsync(item, cancellationToken);
        return Ok(await ToResponseAsync(item, cancellationToken));
    }

    [Authorize(Roles = "LeadSchoolAdmin,CollegeAdmin,FacultyAdmin,DepartmentAdmin,SuperAdmin")]
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var user = await CurrentUser(cancellationToken);
        if (user is null) return Unauthorized();
        var item = await db.ContentItems.Include(x => x.Audiences).SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (item is null) return NotFound();
        if (!user.Role.CanManageContent(item.Type)) return Forbid();
        if (!CanManage(user) || item.Audiences.Any(a => !CanTarget(user, a))) return Forbid();
        if (user.Role != UserRole.SuperAdmin && item.Audiences.Any(a => a.InstitutionId != user.InstitutionId)) return Forbid();
        var institutionId = item.Audiences.First().InstitutionId;
        item.Status = ContentStatus.Archived;
        Audit("ContentArchived", item.Id, institutionId, new { targetType = "Content", actionTag = ContentActionTag(item.Type), item.Title });
        await db.SaveChangesAsync(cancellationToken); return NoContent();
    }

    [Authorize(Roles = "LeadSchoolAdmin,CollegeAdmin,FacultyAdmin,DepartmentAdmin,SuperAdmin")]
    [HttpPost]
    [HttpPost("json")]
    [Consumes("application/json")]
    public async Task<ActionResult<ContentResponse>> Create(CreateContentRequest request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var authorId))
            return Unauthorized();
        var author = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == authorId, cancellationToken);
        if (author is null)
            return Unauthorized();
        if (!author.Role.CanManageContent(request.Type))
            return Forbid();
        if (!CanCreate(author)) return Forbid();
        if (request.Type == ContentType.Announcement && request.Urgency == UrgencyLevel.Urgent &&
            !CanPublishUrgent(author))
            return Forbid();
        if (request.Audiences is null || request.Audiences.Count == 0)
            return BadRequest(new ProblemDetails { Title = "At least one audience is required." });
        if (author.Role != UserRole.SuperAdmin && request.Audiences.Any(x => x.InstitutionId != author.InstitutionId))
            return Forbid();
        if (request.Audiences.Any(a => !CanTarget(author, a))) return Forbid();
        foreach (var audience in request.Audiences)
        {
            if (!await AudienceIsValid(audience, cancellationToken))
                return BadRequest(new ProblemDetails { Title = "The selected audience hierarchy is invalid." });
        }
        if (request.EventStartsAt is not null && request.StartsAt is not null && request.EventStartsAt != request.StartsAt)
            return BadRequest(new ProblemDetails { Title = "startsAt and eventStartsAt must match when both are supplied." });
        if (request.EventLocation is not null && request.Venue is not null && request.EventLocation != request.Venue)
            return BadRequest(new ProblemDetails { Title = "venue and eventLocation must match when both are supplied." });
        var eventStartsAt = request.EventStartsAt ?? request.StartsAt;
        if (request.Type == ContentType.Event && eventStartsAt is null)
            return BadRequest(new ProblemDetails { Title = "EventStartsAt is required for events." });
        if (request.EventEndsAt < eventStartsAt)
            return BadRequest(new ProblemDetails { Title = "EventEndsAt cannot be before EventStartsAt." });
        if (request.CampaignEndsAt < request.CampaignStartsAt)
            return BadRequest(new ProblemDetails { Title = "CampaignEndsAt cannot be before CampaignStartsAt." });
        if (request.Type == ContentType.Advertisement && string.IsNullOrWhiteSpace(request.TargetUrl))
            return BadRequest(new ProblemDetails { Title = "TargetUrl is required for advertisements." });

        var item = new ContentItem
        {
            Title = request.Title.Trim(),
            Body = request.Body.Trim(),
            Summary = request.Summary?.Trim(),
            Category = request.Category?.Trim(),
            Type = request.Type,
            Urgency = request.Urgency,
            SourceType = request.SourceType,
            SourceName = request.SourceName.Trim(),
            EventStartsAt = eventStartsAt,
            EventEndsAt = request.EventEndsAt,
            EventLocation = (request.EventLocation ?? request.Venue)?.Trim(),
            RegistrationUrl = request.RegistrationUrl,
            SponsorName = request.SponsorName?.Trim(),
            TargetUrl = request.TargetUrl,
            AdvertiserEmail = request.AdvertiserEmail?.Trim(),
            AdvertiserPhone = request.AdvertiserPhone?.Trim(),
            CampaignStartsAt = request.CampaignStartsAt,
            CampaignEndsAt = request.CampaignEndsAt,
            AuthorId = authorId,
            Audiences = request.Audiences.Select(a => new ContentAudience
            {
                TargetAudience = a.TargetAudience,
                InstitutionId = a.InstitutionId,
                CollegeId = a.CollegeId,
                FacultyId = a.FacultyId,
                DepartmentId = a.DepartmentId,
                ProgrammeId = a.ProgrammeId,
                AcademicLevelId = a.AcademicLevelId
            }).ToList()
        };
        db.ContentItems.Add(item);
        Audit("ContentCreated", item.Id, request.Audiences.First().InstitutionId,
            new { targetType = "Content", actionTag = ContentActionTag(item.Type), item.Title, audienceInstitutionIds = request.Audiences.Select(a => a.InstitutionId).Distinct().ToArray() });
        await db.SaveChangesAsync(cancellationToken);
        var response = await ToResponseAsync(item, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = item.Id }, response);
    }

    /// <summary>Creates a content item and uploads its cover image in one multipart request.</summary>
    [ApiExplorerSettings(IgnoreApi = true)]
    [Authorize(Roles = "LeadSchoolAdmin,CollegeAdmin,FacultyAdmin,DepartmentAdmin,SuperAdmin")]
    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(6 * 1024 * 1024)]
    public async Task<ActionResult<ContentResponse>> CreateWithImage(
        [FromForm] CreateContentWithImageRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Image is null || request.Image.Length is <= 0 or > 5 * 1024 * 1024)
            return BadRequest(new ProblemDetails { Title = "The image must be between 1 byte and 5 MB." });

        string detectedContentType;
        try
        {
            await using var imageStream = request.Image.OpenReadStream();
            var info = new ImageMagick.MagickImageInfo(imageStream);
            if (info.Format is not (ImageMagick.MagickFormat.Png or ImageMagick.MagickFormat.Jpeg or ImageMagick.MagickFormat.WebP) ||
                (long)info.Width * info.Height > 40_000_000)
                return BadRequest(new ProblemDetails { Title = "Upload a valid PNG, JPEG or WebP image up to 40 megapixels." });
            detectedContentType = info.Format switch
            {
                ImageMagick.MagickFormat.Png => "image/png",
                ImageMagick.MagickFormat.WebP => "image/webp",
                _ => "image/jpeg"
            };
        }
        catch (ImageMagick.MagickException)
        {
            return BadRequest(new ProblemDetails { Title = "Upload a valid PNG, JPEG or WebP image." });
        }

        IReadOnlyCollection<AudienceRequest>? audiences;
        try
        {
            audiences = JsonSerializer.Deserialize<List<AudienceRequest>>(
                request.AudiencesJson,
                new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    Converters = { new JsonStringEnumConverter() }
                });
        }
        catch (JsonException)
        {
            return BadRequest(new ProblemDetails { Title = "audiencesJson must be a JSON array of audience objects." });
        }
        if (audiences is null)
            return BadRequest(new ProblemDetails { Title = "audiencesJson must be a JSON array of audience objects." });

        var contentRequest = new CreateContentRequest(
            request.Title, request.Body, request.Summary, request.Type!.Value,
            request.Urgency!.Value, request.SourceType!.Value, request.SourceName,
            request.EventStartsAt, request.EventEndsAt, request.EventLocation,
            request.RegistrationUrl, request.SponsorName, request.TargetUrl,
            audiences, request.Category)
        {
            AdvertiserEmail = request.AdvertiserEmail,
            AdvertiserPhone = request.AdvertiserPhone,
            CampaignStartsAt = request.CampaignStartsAt,
            CampaignEndsAt = request.CampaignEndsAt
        };
        var created = await Create(contentRequest, cancellationToken);
        if (created.Result is not CreatedAtActionResult createdResult ||
            createdResult.RouteValues?.GetValueOrDefault("id") is not Guid contentId)
            return created;

        var content = await db.ContentItems.Include(x => x.Audiences)
            .SingleAsync(x => x.Id == contentId, cancellationToken);
        var safeName = Path.GetFileName(request.Image.FileName).Replace(" ", "-", StringComparison.Ordinal);
        var key = $"content/{contentId:N}/{Guid.NewGuid():N}-{safeName}";
        await using (var stream = request.Image.OpenReadStream())
            await mediaStorage.UploadAsync(stream, key, detectedContentType, request.Image.Length, cancellationToken);
        db.ContentAttachments.Add(new ContentAttachment
        {
            ContentItemId = contentId,
            FileName = safeName,
            Url = key,
            ContentType = detectedContentType,
            SizeBytes = request.Image.Length
        });
        content.CoverImageUrl = key;
        await db.SaveChangesAsync(cancellationToken);

        var response = await ToResponseAsync(content, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = contentId }, response);
    }

    [Authorize]
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ContentResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();
        var user = await db.Users.AsNoTracking().Include(x => x.FeedPreference).Include(x => x.Faculty)
            .SingleOrDefaultAsync(x => x.Id == userId, cancellationToken);
        if (user is null)
            return Unauthorized();
        var isInstitutionAdministrator = user.Role.IsInstitutionAdministrator();
        var managesAllContent = user.Role is UserRole.LeadSchoolAdmin or UserRole.SuperAdmin;
        var scopedCollegeId = user.Role == UserRole.CollegeAdmin ? user.CollegeId : null;
        var scopedFacultyId = user.Role == UserRole.FacultyAdmin ? user.FacultyId : null;
        var scopedDepartmentId = user.Role == UserRole.DepartmentAdmin ? user.DepartmentId : null;
        var userCollegeId = user.CollegeId ?? user.Faculty?.CollegeId;

        var item = await db.ContentItems.AsNoTracking()
            .Where(x => x.Id == id && (user.Role == UserRole.SuperAdmin ||
                (isInstitutionAdministrator &&
                 x.Audiences.Any() && x.Audiences.All(a => a.InstitutionId == user.InstitutionId &&
                    (managesAllContent ||
                     (scopedCollegeId != null && a.CollegeId == scopedCollegeId) ||
                     (scopedFacultyId != null && a.FacultyId == scopedFacultyId) ||
                     (scopedDepartmentId != null && a.DepartmentId == scopedDepartmentId)))) ||
                (x.Status == ContentStatus.Published && x.Audiences.Any(a =>
                    a.InstitutionId == user.InstitutionId &&
                (a.TargetAudience == TargetAudience.All || (a.TargetAudience == TargetAudience.Students && user.Role == UserRole.Student) || (a.TargetAudience == TargetAudience.Staff && user.Role == UserRole.Staff)) &&
                    ((a.CollegeId == null || a.CollegeId == userCollegeId) &&
                    (a.FacultyId == null || a.FacultyId == user.FacultyId) &&
                    (a.DepartmentId == null || a.DepartmentId == user.DepartmentId) &&
                    (a.ProgrammeId == null || a.ProgrammeId == user.ProgrammeId) &&
                    (a.AcademicLevelId == null || a.AcademicLevelId == user.AcademicLevelId))))))
            .Select(x => new ContentResponse(x.Id, x.Title, x.Body, x.Type, x.Status, x.Urgency, x.SourceType,
                x.SourceName, x.PublishedAt, x.Category,
                db.ContentViews.Count(v => v.ContentItemId == x.Id),
                db.UserNotifications.Count(n => n.ContentItemId == x.Id && n.OpenedAt != null),
                db.ContentViews.Count(v => v.ContentItemId == x.Id),
                x.EventStartsAt, x.EventEndsAt, x.EventLocation, x.RegistrationUrl, x.SponsorName, x.TargetUrl,
                x.CreatedAt, x.UpdatedAt, x.CoverImageUrl, x.IsEmergencyAlert,
                x.AdvertiserEmail, x.AdvertiserPhone, x.CampaignStartsAt, x.CampaignEndsAt))
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null) return NotFound();
        if (user.Role is UserRole.Student or UserRole.Staff)
        {
            var viewId = Guid.NewGuid();
            var viewedAt = DateTimeOffset.UtcNow;
            if (db.Database.IsNpgsql())
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO \"ContentViews\" (\"Id\", \"CreatedAt\", \"UpdatedAt\", \"UserId\", \"ContentItemId\", \"InstitutionId\", \"FirstViewedAt\") VALUES ({viewId}, {viewedAt}, {viewedAt}, {user.Id}, {item.Id}, {user.InstitutionId}, {viewedAt}) ON CONFLICT (\"UserId\", \"ContentItemId\") DO NOTHING", cancellationToken);
            }
            else if (!await db.ContentViews.AnyAsync(v => v.UserId == user.Id && v.ContentItemId == item.Id, cancellationToken))
            {
                db.ContentViews.Add(new CampusUpdate.Domain.Notifications.ContentView { UserId = user.Id, ContentItemId = item.Id, InstitutionId = user.InstitutionId, FirstViewedAt = viewedAt });
                await db.SaveChangesAsync(cancellationToken);
            }
        }
        var responses = await AddSignedImageUrlsAsync([item], cancellationToken);
        return Ok(responses.Single());
    }

    private async Task<bool> AudienceIsValid(AudienceRequest audience, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(audience.TargetAudience)) return false;
        return await AcademicHierarchyValidator.IsValidAsync(db, audience.InstitutionId, audience.FacultyId,
            audience.DepartmentId, audience.ProgrammeId, audience.AcademicLevelId, cancellationToken,
            audience.CollegeId);
    }

    private async Task<AppUser?> CurrentUser(CancellationToken cancellationToken) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.IsActive, cancellationToken) : null;

    private static bool IsLead(AppUser user) => user.Role is UserRole.LeadSchoolAdmin or UserRole.SuperAdmin;
    private static bool CanCreate(AppUser user) => IsLead(user) || user.AdminPermissions.CanCreate;
    private static bool CanEdit(AppUser user) => IsLead(user) || user.AdminPermissions.CanEdit;
    private static bool CanPublish(AppUser user) => IsLead(user) || user.AdminPermissions.CanPublish;
    private static bool CanManage(AppUser user) => IsLead(user) || user.AdminPermissions.CanManage;
    private static bool CanPublishUrgent(AppUser user) => IsLead(user) || user.AdminPermissions.CanPublishUrgent;
    private static bool CanTarget(AppUser user, ContentAudience audience) =>
        CanTarget(user, audience.InstitutionId, audience.FacultyId, audience.DepartmentId,
            audience.ProgrammeId, audience.AcademicLevelId, audience.CollegeId);
    private static bool CanTarget(AppUser user, AudienceRequest audience) =>
        CanTarget(user, audience.InstitutionId, audience.FacultyId, audience.DepartmentId,
            audience.ProgrammeId, audience.AcademicLevelId, audience.CollegeId);
    private static bool CanTarget(AppUser user, Guid institutionId, Guid? facultyId, Guid? departmentId,
        Guid? programmeId, Guid? academicLevelId, Guid? collegeId) =>
        user.Role == UserRole.SuperAdmin || (institutionId == user.InstitutionId &&
            (user.Role == UserRole.LeadSchoolAdmin ||
             (user.Role == UserRole.CollegeAdmin && collegeId == user.CollegeId && user.CollegeId != null) ||
             (user.Role == UserRole.FacultyAdmin && user.FacultyId != null && facultyId == user.FacultyId) ||
             (user.Role == UserRole.DepartmentAdmin && user.DepartmentId != null &&
              facultyId == user.FacultyId && departmentId == user.DepartmentId)));

    private static ContentAudience ToAudience(AudienceRequest a) => new() { TargetAudience = a.TargetAudience, InstitutionId = a.InstitutionId, CollegeId = a.CollegeId, FacultyId = a.FacultyId, DepartmentId = a.DepartmentId, ProgrammeId = a.ProgrammeId, AcademicLevelId = a.AcademicLevelId };
    private static AudienceRequest ToAudienceResponse(ContentAudience a) => new(
        a.InstitutionId, a.FacultyId, a.DepartmentId, a.ProgrammeId, a.AcademicLevelId, a.TargetAudience, a.CollegeId);
    private void ReplaceAudiences(ContentItem item, IReadOnlyCollection<AudienceRequest> requested)
    {
        var unmatched = item.Audiences.ToList();
        foreach (var audience in requested)
        {
            var existing = unmatched.FirstOrDefault(x =>
                x.InstitutionId == audience.InstitutionId &&
                x.CollegeId == audience.CollegeId &&
                x.FacultyId == audience.FacultyId &&
                x.DepartmentId == audience.DepartmentId &&
                x.ProgrammeId == audience.ProgrammeId &&
                x.AcademicLevelId == audience.AcademicLevelId);
            if (existing is null)
            {
                item.Audiences.Add(ToAudience(audience));
                continue;
            }

            existing.TargetAudience = audience.TargetAudience;
            unmatched.Remove(existing);
        }

        foreach (var removed in unmatched)
        {
            item.Audiences.Remove(removed);
            db.ContentAudiences.Remove(removed);
        }
    }
    private static string ContentActionTag(ContentType type) => type switch
    {
        ContentType.Advertisement => "Advertisement",
        ContentType.Event => "External event",
        _ => "Access"
    };
    private async Task<ContentResponse> ToResponseAsync(ContentItem x, CancellationToken cancellationToken)
    {
        var uniqueReach = await db.ContentViews.CountAsync(v => v.ContentItemId == x.Id, cancellationToken);
        var notificationOpens = await db.UserNotifications.CountAsync(n => n.ContentItemId == x.Id && n.OpenedAt != null, cancellationToken);
        var response = new ContentResponse(x.Id, x.Title, x.Body, x.Type, x.Status, x.Urgency, x.SourceType,
            x.SourceName, x.PublishedAt, x.Category, uniqueReach, notificationOpens, uniqueReach,
            x.EventStartsAt, x.EventEndsAt, x.EventLocation, x.RegistrationUrl, x.SponsorName, x.TargetUrl,
            x.CreatedAt, x.UpdatedAt, x.CoverImageUrl, x.IsEmergencyAlert,
            x.AdvertiserEmail, x.AdvertiserPhone, x.CampaignStartsAt, x.CampaignEndsAt);
        var audiences = await db.ContentAudiences.AsNoTracking()
            .Where(a => a.ContentItemId == x.Id)
            .ToListAsync(cancellationToken);
        return response with
        {
            ImageUrl = await SignImageUrlAsync(response.ImageUrl, cancellationToken),
            Audiences = audiences.Select(ToAudienceResponse).ToArray()
        };
    }

    private async Task<IReadOnlyCollection<ContentResponse>> AddSignedImageUrlsAsync(
        IReadOnlyCollection<ContentResponse> items,
        CancellationToken cancellationToken)
    {
        var ids = items.Select(x => x.Id).ToArray();
        var audiences = await db.ContentAudiences.AsNoTracking()
            .Where(a => ids.Contains(a.ContentItemId))
            .ToListAsync(cancellationToken);
        var byContent = audiences.GroupBy(a => a.ContentItemId)
            .ToDictionary(group => group.Key, group =>
                (IReadOnlyCollection<AudienceRequest>)group.Select(ToAudienceResponse).ToArray());
        return await Task.WhenAll(items.Select(async item => item with
        {
            ImageUrl = await SignImageUrlAsync(item.ImageUrl, cancellationToken),
            Audiences = byContent.GetValueOrDefault(item.Id) ?? []
        }));
    }

    private Task<string?> SignImageUrlAsync(string? imageUrl, CancellationToken cancellationToken) =>
        !string.IsNullOrWhiteSpace(imageUrl) && imageUrl.StartsWith("content/", StringComparison.Ordinal)
            ? SignStoredImageAsync(imageUrl, cancellationToken)
            : Task.FromResult(imageUrl);

    private async Task<string?> SignStoredImageAsync(string objectKey, CancellationToken cancellationToken) =>
        await mediaStorage.CreateDownloadUrlAsync(objectKey, TimeSpan.FromMinutes(15), cancellationToken);

    private void Audit(string action, Guid targetId, Guid institutionId, object details) => db.AuditLogs.Add(new AuditLog
    {
        ActorId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!),
        Action = action,
        TargetId = targetId,
        InstitutionId = institutionId,
        Details = JsonSerializer.Serialize(details)
    });
}
