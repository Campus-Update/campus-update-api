using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CampusUpdate.Api.Contracts;
using CampusUpdate.Api.Auth;
using CampusUpdate.Domain.Schools;
using CampusUpdate.Domain.Users;
using CampusUpdate.Domain.Content;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CampusUpdate.Api.Controllers;

[ApiController]
[Authorize(Roles = nameof(UserRole.SuperAdmin))]
[Route("api/v1/admin")]
public sealed class AdminController(
    CampusUpdateDbContext db,
    IPasswordHasher<AppUser> hasher,
    IEmailSender emailSender,
    ILogger<AdminController> logger) : ControllerBase
{
    [HttpGet("platform-settings")]
    public async Task<ActionResult<AdminPlatformSettingsResponse>> GetPlatformSettings(CancellationToken cancellationToken)
    {
        var settings = await db.PlatformSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Key == PlatformSettings.SingletonKey, cancellationToken)
            ?? new PlatformSettings();
        return Ok(ToPlatformSettingsResponse(settings));
    }

    [HttpPut("platform-settings")]
    public async Task<ActionResult<AdminPlatformSettingsResponse>> UpdatePlatformSettings(
        AdminPlatformSettingsRequest request,
        CancellationToken cancellationToken)
    {
        var settings = await db.PlatformSettings
            .SingleOrDefaultAsync(x => x.Key == PlatformSettings.SingletonKey, cancellationToken);
        if (settings is null)
        {
            settings = new PlatformSettings();
            db.PlatformSettings.Add(settings);
        }

        settings.PlatformName = request.PlatformName.Trim();
        settings.SupportEmail = request.SupportEmail?.Trim();
        settings.SupportPhone = request.SupportPhone?.Trim();
        settings.MaintenanceMode = request.MaintenanceMode;
        settings.ListingFee = request.ListingFee;
        settings.InvoiceDays = request.InvoiceDays;
        settings.HoldEventsUntilPayment = request.HoldEventsUntilPayment;

        var actorId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var institutionId = await db.Users.AsNoTracking().Where(x => x.Id == actorId)
            .Select(x => x.InstitutionId).SingleAsync(cancellationToken);
        Audit("PlatformSettingsUpdated", settings.Id, institutionId, new
        {
            settings.PlatformName,
            settings.SupportEmail,
            settings.SupportPhone,
            settings.MaintenanceMode,
            settings.ListingFee,
            settings.InvoiceDays,
            settings.HoldEventsUntilPayment
        });
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToPlatformSettingsResponse(settings));
    }

    [HttpGet("schools")]
    public async Task<ActionResult<AdminSchoolPageResponse>> GetSchools(
        [FromQuery] string? search,
        [FromQuery] bool? isActive,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.Institutions.AsNoTracking();
        if (isActive.HasValue) query = query.Where(x => x.IsActive == isActive.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.Name.Contains(term) || x.Slug.Contains(term) ||
                (x.State != null && x.State.Contains(term)) || (x.Acronym != null && x.Acronym.Contains(term)));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var activeSince = DateTimeOffset.UtcNow.AddDays(-7);
        var items = await query.OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new AdminSchoolListItemResponse(
                x.Id, x.Name, x.Slug, x.State, x.Acronym, x.LogoUrl, x.IsActive,
                db.Users.Count(u => !u.IsDeleted && u.InstitutionId == x.Id && u.Role == UserRole.Student),
                db.Users.Count(u => !u.IsDeleted && u.InstitutionId == x.Id && u.Role == UserRole.Staff),
                db.Users.Count(u => !u.IsDeleted && u.InstitutionId == x.Id &&
                    (u.Role == UserRole.LeadSchoolAdmin ||
                     u.Role == UserRole.CollegeAdmin || u.Role == UserRole.FacultyAdmin ||
                     u.Role == UserRole.DepartmentAdmin)),
                db.ContentItems.Count(c => c.Status == ContentStatus.Published &&
                    c.Audiences.Any(a => a.InstitutionId == x.Id)),
                db.UserActivities.Where(a => a.InstitutionId == x.Id && a.UserId != null && a.OccurredAt >= activeSince)
                    .Select(a => a.UserId).Distinct().Count(),
                db.ContentViews.Count(v => v.InstitutionId == x.Id)))
            .ToListAsync(cancellationToken);
        return Ok(new AdminSchoolPageResponse(page, pageSize, totalCount, items));
    }

    [HttpGet("schools/{id:guid}")]
    public async Task<ActionResult<AdminSchoolDetailResponse>> GetSchool(Guid id, CancellationToken cancellationToken)
    {
        var school = await db.Institutions.AsNoTracking()
            .WithStructure()
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (school is null) return NotFound();

        var studentCount = await db.Users.CountAsync(x => !x.IsDeleted && x.InstitutionId == id && x.Role == UserRole.Student, cancellationToken);
        var staffCount = await db.Users.CountAsync(x => !x.IsDeleted && x.InstitutionId == id && x.Role == UserRole.Staff, cancellationToken);
        var adminCount = await db.Users.CountAsync(x => !x.IsDeleted && x.InstitutionId == id &&
            (x.Role == UserRole.LeadSchoolAdmin ||
             x.Role == UserRole.CollegeAdmin || x.Role == UserRole.FacultyAdmin ||
             x.Role == UserRole.DepartmentAdmin), cancellationToken);
        var liveContentCount = await db.ContentItems.CountAsync(x => x.Status == ContentStatus.Published &&
            x.Audiences.Any(a => a.InstitutionId == id), cancellationToken);
        var faculties = SchoolStructureResponses.Faculties(school, activeOnly: false);

        return Ok(new AdminSchoolDetailResponse(school.Id, school.Name, school.Slug, school.State, school.Acronym,
            school.LogoUrl, school.IsActive, studentCount, staffCount, adminCount, liveContentCount, faculties)
        {
            Levels = SchoolStructureResponses.Levels(school, activeOnly: false),
            Colleges = SchoolStructureResponses.Colleges(school, activeOnly: false),
            Departments = SchoolStructureResponses.DirectDepartments(school, activeOnly: false),
            StructureSettings = SchoolStructureResponses.Settings(school),
            SchoolType = school.SchoolType,
            Location = school.Location,
            ContactEmail = school.ContactEmail,
            ContactPhone = school.ContactPhone,
            RolloutScope = school.RolloutScope,
            Notes = school.Notes,
            CreatedAt = school.CreatedAt
        });
    }

    [HttpGet("lead-administrators")]
    public Task<ActionResult<AdminUserPageResponse>> GetLeadAdministrators(
        [FromQuery] Guid? institutionId,
        [FromQuery] bool? isActive,
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default) =>
        GetUsers(institutionId, UserRole.LeadSchoolAdmin, isActive, search, page, pageSize, cancellationToken);

    [HttpGet("users")]
    public async Task<ActionResult<AdminUserPageResponse>> GetUsers(
        [FromQuery] Guid? institutionId,
        [FromQuery] UserRole? role,
        [FromQuery] bool? isActive,
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.Users.AsNoTracking().Where(x => !x.IsDeleted);
        if (institutionId.HasValue) query = query.Where(x => x.InstitutionId == institutionId.Value);
        if (role.HasValue) query = query.Where(x => x.Role == role.Value);
        if (isActive.HasValue) query = query.Where(x => x.IsActive == isActive.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.Email.Contains(term) || x.FirstName.Contains(term) || x.LastName.Contains(term));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var rows = await query.OrderBy(x => x.Email).ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new
            {
                x.Id,
                x.Email,
                x.FirstName,
                x.LastName,
                x.Role,
                x.InstitutionId,
                InstitutionName = x.Institution.Name,
                x.IsActive,
                x.IsSuspended,
                x.SuspensionReason,
                x.SuspendedAt,
                x.CreatedAt,
                LastActivityAt = db.UserActivities.Where(a => a.UserId == x.Id)
                    .Select(a => (DateTimeOffset?)a.OccurredAt).Max(),
                LastContentViewAt = db.ContentViews.Where(v => v.UserId == x.Id)
                    .Select(v => (DateTimeOffset?)v.FirstViewedAt).Max()
            }).ToListAsync(cancellationToken);
        var items = rows.Select(x => new AdminUserListItemResponse(x.Id, x.Email, x.FirstName, x.LastName,
            x.Role, x.InstitutionId, x.InstitutionName, x.IsActive, x.CreatedAt,
            Max(x.LastActivityAt, x.LastContentViewAt), x.IsSuspended, x.SuspensionReason,
            x.SuspendedAt)).ToArray();
        return Ok(new AdminUserPageResponse(page, pageSize, totalCount, items));
    }

    [HttpDelete("users/{id:guid}")]
    public async Task<IActionResult> DeleteUser(Guid id, CancellationToken cancellationToken)
    {
        var actorId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (id == actorId) return Forbid();

        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, cancellationToken);
        if (user is null) return NotFound();
        if (user.Role == UserRole.SuperAdmin) return Forbid();

        user.IsDeleted = true;
        user.IsActive = false;
        user.RefreshTokenHash = null;
        user.RefreshTokenExpiresAt = null;
        user.PasswordResetCodeHash = null;
        user.PasswordResetExpiresAt = null;
        user.PasswordResetRequestedAt = null;
        user.PasswordResetAttempts = 0;
        user.EmailVerificationCodeHash = null;
        user.EmailVerificationExpiresAt = null;
        user.EmailVerificationAttempts = 0;

        var devices = await db.DeviceInstallations
            .Where(x => x.UserId == id && x.IsActive)
            .ToListAsync(cancellationToken);
        foreach (var device in devices)
            device.IsActive = false;

        Audit("UserDeleted", user.Id, user.InstitutionId, new { user.Role });
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpGet("audit")]
    public async Task<ActionResult<AdminAuditLogPageResponse>> GetAuditLog(
        [FromQuery] Guid? institutionId,
        [FromQuery] Guid? actorId,
        [FromQuery] Guid? administratorId,
        [FromQuery] Guid? targetId,
        [FromQuery] string? action,
        [FromQuery] string? actionTag,
        [FromQuery] string? search,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.AuditLogs.AsNoTracking();
        if (institutionId.HasValue) query = query.Where(x => x.InstitutionId == institutionId.Value);
        if (administratorId.HasValue) actorId = administratorId;
        if (actorId.HasValue) query = query.Where(x => x.ActorId == actorId.Value);
        if (targetId.HasValue) query = query.Where(x => x.TargetId == targetId.Value);
        if (!string.IsNullOrWhiteSpace(action)) query = query.Where(x => x.Action.Contains(action.Trim()));
        if (!string.IsNullOrWhiteSpace(actionTag))
        {
            var tag = actionTag.Trim();
            query = tag.ToLowerInvariant() switch
            {
                "school" => query.Where(x => x.Action == "SchoolCreated"),
                "user" => query.Where(x => x.Action == "SchoolAdminCreated" || x.Action == "LeadSchoolAdminCreated"),
                "access" => query.Where(x => x.Action == "UserAccessUpdated" || x.Details.Contains("\"actionTag\":\"Access\"")),
                "advertisement" => query.Where(x => x.Details.Contains("\"actionTag\":\"Advertisement\"")),
                "external event" => query.Where(x => x.Details.Contains("\"actionTag\":\"External event\"")),
                _ => null!
            };
            if (query is null) return BadRequest(new ProblemDetails { Title = "Unknown audit action tag." });
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.Action.Contains(term) || x.Details.Contains(term) ||
                db.Users.Any(u => u.Id == x.ActorId &&
                    (u.Email.Contains(term) || u.FirstName.Contains(term) || u.LastName.Contains(term))) ||
                db.Institutions.Any(i => i.Id == x.InstitutionId && i.Name.Contains(term)));
        }
        if (from.HasValue) query = query.Where(x => x.CreatedAt >= from.Value);
        if (to.HasValue) query = query.Where(x => x.CreatedAt < to.Value);

        var totalCount = await query.CountAsync(cancellationToken);
        var rows = await (from entry in query
                          join user in db.Users.AsNoTracking() on entry.ActorId equals user.Id into actors
                          from actor in actors.DefaultIfEmpty()
                          orderby entry.CreatedAt descending, entry.Id
                          select new
                          {
                              entry.Id,
                              entry.ActorId,
                              ActorName = actor == null ? null : actor.FirstName + " " + actor.LastName,
                              ActorEmail = actor == null ? null : actor.Email,
                              ActorRole = actor == null ? (UserRole?)null : actor.Role,
                              entry.Action,
                              entry.TargetId,
                              entry.InstitutionId,
                              InstitutionName = db.Institutions.Where(i => i.Id == entry.InstitutionId).Select(i => i.Name).FirstOrDefault(),
                              entry.Details,
                              entry.CreatedAt
                          })
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var items = rows.Select(x => new AdminAuditLogResponse(x.Id, x.ActorId, x.ActorName, x.ActorEmail,
            x.ActorRole, x.Action, GetActionTag(x.Action, x.Details), x.TargetId, GetTargetType(x.Action), x.InstitutionId,
            x.InstitutionName, x.Details, x.CreatedAt)).ToArray();
        return Ok(new AdminAuditLogPageResponse(page, pageSize, totalCount, items));
    }

    [HttpPost("schools")]
    public async Task<ActionResult<AdminSchoolResponse>> CreateSchool(CreateSchoolRequest request, CancellationToken cancellationToken)
    {
        if (await db.Institutions.AnyAsync(x => x.Slug == request.Slug, cancellationToken))
            return Conflict(new ProblemDetails { Title = "A school with this slug already exists." });
        var school = new Institution
        {
            Name = request.Name.Trim(),
            Slug = request.Slug,
            State = request.State.Trim(),
            Acronym = request.Acronym?.Trim(),
            SchoolType = request.SchoolType?.Trim(),
            Location = request.Location?.Trim(),
            ContactEmail = request.ContactEmail?.Trim(),
            ContactPhone = request.ContactPhone?.Trim(),
            RolloutScope = request.RolloutScope?.Trim(),
            Notes = request.Notes?.Trim(),
            IsActive = request.IsActive,
            IsPubliclyListed = request.IsPubliclyListed
        };
        db.Institutions.Add(school);
        Audit("SchoolCreated", school.Id, school.Id, new { school.Name, school.Slug, school.State, school.IsActive });
        await db.SaveChangesAsync(cancellationToken);
        return StatusCode(StatusCodes.Status201Created, ToSchoolResponse(school));
    }

    [HttpPut("schools/{id:guid}")]
    public async Task<ActionResult<AdminSchoolResponse>> UpdateSchool(
        Guid id, UpdateSchoolRequest request, CancellationToken cancellationToken)
    {
        var school = await db.Institutions.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (school is null) return NotFound();
        if (await db.Institutions.AnyAsync(x => x.Id != id && x.Slug == request.Slug, cancellationToken))
            return Conflict(new ProblemDetails { Title = "A school with this slug already exists." });
        var previous = new { school.Name, school.Slug, school.State, school.Acronym, school.LogoUrl };
        school.Name = request.Name.Trim();
        school.Slug = request.Slug.Trim();
        school.State = request.State.Trim();
        school.Acronym = request.Acronym?.Trim();
        school.LogoUrl = request.LogoUrl?.Trim();
        school.SchoolType = request.SchoolType?.Trim();
        school.Location = request.Location?.Trim();
        school.ContactEmail = request.ContactEmail?.Trim();
        school.ContactPhone = request.ContactPhone?.Trim();
        school.RolloutScope = request.RolloutScope?.Trim();
        school.Notes = request.Notes?.Trim();
        Audit("SchoolUpdated", id, id, new { previous, current = new { school.Name, school.Slug, school.State, school.Acronym, school.LogoUrl } });
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToSchoolResponse(school));
    }

    [HttpPatch("schools/{id:guid}")]
    public async Task<ActionResult<AdminSchoolResponse>> PatchSchool(
        Guid id, PatchSchoolRequest request, CancellationToken cancellationToken)
    {
        var school = await db.Institutions.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (school is null) return NotFound();
        if (request.IsActive == false && await HasActiveSuperAdmin(id, cancellationToken))
            return Conflict(new ProblemDetails { Title = "The platform administrator institution must remain active." });
        if (request.Slug is not null && !System.Text.RegularExpressions.Regex.IsMatch(request.Slug,
                "^[a-z0-9]+(?:-[a-z0-9]+)*$"))
            return BadRequest(new ProblemDetails { Title = "Slug must contain lowercase letters, numbers, and single hyphens." });
        if (request.Slug is not null && await db.Institutions.AnyAsync(
                x => x.Id != id && x.Slug == request.Slug, cancellationToken))
            return Conflict(new ProblemDetails { Title = "A school with this slug already exists." });
        if (request.Name is not null) school.Name = request.Name.Trim();
        if (request.Slug is not null) school.Slug = request.Slug.Trim();
        if (request.State is not null) school.State = request.State.Trim();
        if (request.Acronym is not null) school.Acronym = request.Acronym.Trim();
        if (request.SchoolType is not null) school.SchoolType = request.SchoolType.Trim();
        if (request.Location is not null) school.Location = request.Location.Trim();
        if (request.ContactEmail is not null) school.ContactEmail = request.ContactEmail.Trim();
        if (request.ContactPhone is not null) school.ContactPhone = request.ContactPhone.Trim();
        if (request.RolloutScope is not null) school.RolloutScope = request.RolloutScope.Trim();
        if (request.Notes is not null) school.Notes = request.Notes.Trim();
        if (request.IsActive.HasValue) school.IsActive = request.IsActive.Value;
        if (request.IsPubliclyListed.HasValue) school.IsPubliclyListed = request.IsPubliclyListed.Value;
        Audit("SchoolUpdated", id, id, new { school.Name, school.Slug, school.Acronym, school.IsActive });
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToSchoolResponse(school));
    }

    [HttpDelete("schools/{id:guid}")]
    public async Task<IActionResult> ArchiveSchool(Guid id, CancellationToken cancellationToken)
    {
        var school = await db.Institutions.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (school is null) return NotFound();
        if (await HasActiveSuperAdmin(id, cancellationToken))
            return Conflict(new ProblemDetails { Title = "The platform administrator institution must remain active." });
        school.IsActive = false;
        Audit("SchoolArchived", id, id, new { school.Name, school.Slug });
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpPatch("schools/{id:guid}/status")]
    public async Task<ActionResult<AdminSchoolResponse>> UpdateSchoolStatus(
        Guid id, UpdateSchoolStatusRequest request, CancellationToken cancellationToken)
    {
        var school = await db.Institutions.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (school is null) return NotFound();
        if (!request.IsActive && await HasActiveSuperAdmin(id, cancellationToken))
            return Conflict(new ProblemDetails { Title = "The platform administrator institution must remain active." });
        var previousActive = school.IsActive;
        school.IsActive = request.IsActive;
        Audit("SchoolStatusUpdated", id, id, new { previousActive, school.IsActive });
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToSchoolResponse(school));
    }

    [HttpPost("users")]
    [HttpPost("lead-administrators")]
    public async Task<ActionResult<AdminUserResponse>> CreateInitialLeadSchoolAdmin(
        CreateInitialLeadSchoolAdminRequest request,
        CancellationToken cancellationToken)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(x => x.Email == email, cancellationToken))
            return Conflict(new ProblemDetails { Title = "An account with this email already exists." });
        if (!await db.Institutions.AnyAsync(x => x.Id == request.InstitutionId && x.IsActive, cancellationToken))
            return BadRequest(new ProblemDetails { Title = "An active institution is required." });
        if (await db.Users.AnyAsync(
                x => !x.IsDeleted && x.InstitutionId == request.InstitutionId && x.Role == UserRole.LeadSchoolAdmin,
                cancellationToken))
            return Conflict(new ProblemDetails { Title = "This institution already has a LeadSchoolAdmin." });

        var user = new AppUser
        {
            Email = email,
            PasswordHash = string.Empty,
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            Role = UserRole.LeadSchoolAdmin,
            InstitutionId = request.InstitutionId,
            FeedPreference = new FeedPreference()
        };
        user.PasswordHash = hasher.HashPassword(user, request.Password);
        var setupCode = RandomNumberGenerator.GetInt32(10_000_000, 100_000_000).ToString();
        user.PasswordResetCodeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(setupCode)));
        user.PasswordResetExpiresAt = DateTimeOffset.UtcNow.AddMinutes(15);
        user.PasswordResetRequestedAt = DateTimeOffset.UtcNow;
        user.PasswordResetAttempts = 0;
        db.Users.Add(user);
        Audit("LeadSchoolAdminCreated", user.Id, user.InstitutionId, new { user.Role, user.IsActive });
        await db.SaveChangesAsync(cancellationToken);
        try
        {
            await emailSender.SendLeadAdminPasswordSetupAsync(user.Email, setupCode, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            logger.LogWarning(ex, "Lead School Admin password setup email delivery failed for user {UserId}.", user.Id);
        }
        return StatusCode(StatusCodes.Status201Created, ToResponse(user));
    }

    [HttpPatch("users/{id:guid}")]
    public async Task<ActionResult<AdminUserResponse>> UpdateUser(Guid id, UpdateAdminUserRequest request, CancellationToken cancellationToken)
    {
        if (request.Role is not (UserRole.Student or UserRole.Staff))
            return BadRequest(new ProblemDetails { Title = "Only Student and Staff roles can be assigned here." });
        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, cancellationToken);
        if (user is null)
            return NotFound();
        if (user.Role is not (UserRole.Student or UserRole.Staff))
            return Forbid();
        var previousRole = user.Role;
        var previousActive = user.IsActive;
        user.Role = request.Role;
        user.IsActive = request.IsActive;
        user.RefreshTokenHash = null;
        user.RefreshTokenExpiresAt = null;
        Audit("UserAccessUpdated", user.Id, user.InstitutionId,
            new { PreviousRole = previousRole, PreviousActive = previousActive, user.Role, user.IsActive });
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToResponse(user));
    }

    [HttpPatch("users/{id:guid}/suspension")]
    public async Task<ActionResult<AdminUserResponse>> UpdateUserSuspension(
        Guid id, SuspendAdminUserRequest request, CancellationToken cancellationToken)
    {
        var actorId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (id == actorId) return Forbid();
        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, cancellationToken);
        if (user is null) return NotFound();
        if (user.Role == UserRole.SuperAdmin) return Forbid();
        if (request.IsSuspended && string.IsNullOrWhiteSpace(request.Reason))
            return BadRequest(new ProblemDetails { Title = "A suspension reason is required." });
        var previous = new { user.IsSuspended, user.SuspensionReason, user.SuspendedAt };
        user.IsSuspended = request.IsSuspended;
        user.SuspensionReason = request.IsSuspended ? request.Reason!.Trim() : null;
        user.SuspendedAt = request.IsSuspended ? DateTimeOffset.UtcNow : null;
        user.RefreshTokenHash = null;
        user.RefreshTokenExpiresAt = null;
        Audit("UserSuspensionUpdated", id, user.InstitutionId,
            new { previous, current = new { user.IsSuspended, user.SuspensionReason, user.SuspendedAt } });
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToResponse(user));
    }

    [HttpPut("users/{id:guid}")]
    public async Task<ActionResult<AdminUserResponse>> ReplaceUser(
        Guid id, ReplaceAdminUserRequest request, CancellationToken cancellationToken)
    {
        if (request.Role is not (UserRole.Student or UserRole.Staff))
            return BadRequest(new ProblemDetails { Title = "This endpoint only replaces Student or Staff users." });
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.FirstName) ||
            string.IsNullOrWhiteSpace(request.LastName))
            return BadRequest(new ProblemDetails { Title = "Email, first name and last name are required." });

        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, cancellationToken);
        if (user is null) return NotFound();
        if (user.Role is not (UserRole.Student or UserRole.Staff)) return Forbid();
        if (!await db.Institutions.AnyAsync(x => x.Id == request.InstitutionId && x.IsActive, cancellationToken))
            return BadRequest(new ProblemDetails { Title = "An active institution is required." });

        var email = request.Email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(x => x.Id != id && x.Email == email, cancellationToken))
            return Conflict(new ProblemDetails { Title = "An account with this email already exists." });
        var previous = new { user.Email, user.FirstName, user.LastName, user.InstitutionId, user.Role, user.IsActive };
        if (user.InstitutionId != request.InstitutionId)
        {
            user.FacultyId = null;
            user.DepartmentId = null;
            user.ProgrammeId = null;
            user.AcademicLevelId = null;
        }
        if (user.Email != email)
        {
            user.EmailVerified = false;
            user.EmailVerificationCodeHash = null;
            user.EmailVerificationExpiresAt = null;
            user.PasswordResetCodeHash = null;
            user.PasswordResetExpiresAt = null;
        }
        user.Email = email;
        user.FirstName = request.FirstName.Trim();
        user.LastName = request.LastName.Trim();
        user.InstitutionId = request.InstitutionId;
        user.Role = request.Role;
        user.IsActive = request.IsActive;
        user.RefreshTokenHash = null;
        user.RefreshTokenExpiresAt = null;
        Audit("UserAccessUpdated", user.Id, user.InstitutionId,
            new { previous, current = new { user.Email, user.FirstName, user.LastName, user.InstitutionId, user.Role, user.IsActive } });
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToResponse(user));
    }

    private static AdminUserResponse ToResponse(AppUser user) => new(
        user.Id, user.Email, user.Role, user.InstitutionId, user.IsActive, user.FirstName, user.LastName,
        user.IsSuspended, user.SuspensionReason, user.SuspendedAt);

    private Task<bool> HasActiveSuperAdmin(Guid institutionId, CancellationToken cancellationToken) =>
        db.Users.AnyAsync(user => user.InstitutionId == institutionId && user.Role == UserRole.SuperAdmin &&
            user.IsActive, cancellationToken);

    private static AdminSchoolResponse ToSchoolResponse(Institution school) => new(
        school.Id, school.Name, school.Slug, school.State, school.IsActive)
    {
        Acronym = school.Acronym,
        SchoolType = school.SchoolType,
        Location = school.Location,
        ContactEmail = school.ContactEmail,
        ContactPhone = school.ContactPhone,
        RolloutScope = school.RolloutScope,
        Notes = school.Notes,
        CreatedAt = school.CreatedAt,
        IsPubliclyListed = school.IsPubliclyListed
    };

    private static AdminPlatformSettingsResponse ToPlatformSettingsResponse(PlatformSettings settings) => new(
        settings.PlatformName, settings.SupportEmail, settings.SupportPhone, settings.MaintenanceMode,
        settings.ListingFee, settings.InvoiceDays, settings.HoldEventsUntilPayment, settings.UpdatedAt);

    private static DateTimeOffset? Max(DateTimeOffset? first, DateTimeOffset? second) =>
        first is null ? second : second is null ? first : first > second ? first : second;

    private static string GetTargetType(string action) => action switch
    {
        "SchoolCreated" or "SchoolUpdated" or "SchoolStatusUpdated" or "SchoolArchived" => "Institution",
        "SchoolAdminCreated" or "LeadSchoolAdminCreated" or "InstitutionAdministratorCreated" or "InstitutionAdministratorUpdated" or "UserAccessUpdated" or "UserSuspensionUpdated" => "User",
        "CalendarSubmittedForApproval" or "CalendarPublished" or "CalendarRejected" or "CalendarUnpublished" => "AcademicCalendar",
        "ContentCreated" or "ContentUpdated" or "ContentStatusChanged" or "ContentArchived" or "EmergencyAlertPublished" => "Content",
        _ => "Unknown"
    };

    private static string GetActionTag(string action, string details)
    {
        try
        {
            using var document = JsonDocument.Parse(details);
            if (document.RootElement.TryGetProperty("actionTag", out var tag)) return tag.GetString() ?? "Access";
        }
        catch (JsonException) { }
        return action switch
        {
            "SchoolCreated" => "School",
            "SchoolAdminCreated" or "InstitutionAdministratorCreated" => "User",
            "UserAccessUpdated" => "Access",
            "InstitutionAdministratorUpdated" => "Access",
            "CalendarSubmittedForApproval" or "CalendarPublished" or "CalendarRejected" or "CalendarUnpublished" => "Calendar",
            "EmergencyAlertPublished" => "Emergency alert",
            _ => "Access"
        };
    }

    private void Audit(string action, Guid targetId, Guid institutionId, object details) => db.AuditLogs.Add(new AuditLog
    {
        ActorId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!),
        Action = action,
        TargetId = targetId,
        InstitutionId = institutionId,
        Details = JsonSerializer.Serialize(details)
    });
}
