using System.Security.Claims;
using System.Text.Json;
using CampusUpdate.Api.Contracts;
using CampusUpdate.Domain.Users;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using CampusUpdate.Api.Auth;

namespace CampusUpdate.Api.Controllers;

[ApiController]
[Authorize(Roles = "LeadSchoolAdmin,SuperAdmin")]
[Route("api/v1/admin/administrators")]
public sealed class InstitutionAdministratorsController(
    CampusUpdateDbContext db,
    IPasswordHasher<AppUser> hasher,
    IEmailSender emailSender,
    ILogger<InstitutionAdministratorsController> logger) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyCollection<InstitutionAdministratorResponse>>> List(
        [FromQuery] Guid? institutionId,
        CancellationToken cancellationToken)
    {
        var caller = await GetCurrentUser(cancellationToken);
        if (caller is null) return Unauthorized();
        if (caller.Role == UserRole.LeadSchoolAdmin)
        {
            if (institutionId.HasValue && institutionId != caller.InstitutionId) return Forbid();
            institutionId = caller.InstitutionId;
        }

        var users = db.Users.AsNoTracking()
            .Where(x => x.Role == UserRole.FacultyAdmin || x.Role == UserRole.DepartmentAdmin || x.Role == UserRole.CourseRep);
        if (institutionId.HasValue)
            users = users.Where(x => x.InstitutionId == institutionId.Value);

        var results = await users.OrderBy(x => x.Email)
            .Select(x => new InstitutionAdministratorResponse(
                x.Id, x.Email, x.FirstName, x.LastName, x.Role, x.InstitutionId, x.IsActive,
                x.FacultyId, x.DepartmentId, new AdminPermissionsRequest(
                    x.AdminPermissions.CanCreate, x.AdminPermissions.CanEdit, x.AdminPermissions.CanPublish,
                    x.AdminPermissions.CanApprove, x.AdminPermissions.CanManage,
                    x.AdminPermissions.CanPublishInstitutionWide, x.AdminPermissions.CanPublishUrgent,
                    x.AdminPermissions.CanBroadcastEmergency), x.ProgrammeId, x.AcademicLevelId))
            .ToListAsync(cancellationToken);
        return Ok(results);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<InstitutionAdministratorResponse>> Get(
        Guid id,
        CancellationToken cancellationToken)
    {
        var caller = await GetCurrentUser(cancellationToken);
        if (caller is null) return Unauthorized();
        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id &&
                (x.Role == UserRole.FacultyAdmin || x.Role == UserRole.DepartmentAdmin || x.Role == UserRole.CourseRep ||
                 x.Role == UserRole.FacultyAdmin || x.Role == UserRole.DepartmentAdmin || x.Role == UserRole.CourseRep), cancellationToken);
        if (user is null) return NotFound();
        if (caller.Role == UserRole.LeadSchoolAdmin && user.InstitutionId != caller.InstitutionId)
            return NotFound();
        return Ok(ToResponse(user));
    }

    [HttpPost]
    public async Task<ActionResult<InstitutionAdministratorResponse>> Create(
        CreateInstitutionAdministratorRequest request,
        CancellationToken cancellationToken)
    {
        var caller = await GetCurrentUser(cancellationToken);
        if (caller is null) return Unauthorized();
        if (request.Role is not (UserRole.FacultyAdmin or UserRole.DepartmentAdmin or UserRole.CourseRep))
            return BadRequest(new ProblemDetails { Title = "Only FacultyAdmin, DepartmentAdmin and CourseRep roles can be assigned here." });
        if (caller.Role == UserRole.LeadSchoolAdmin && request.InstitutionId != caller.InstitutionId)
            return Forbid();
        if (!await db.Institutions.AnyAsync(
                x => x.Id == request.InstitutionId && x.IsActive, cancellationToken))
            return BadRequest(new ProblemDetails { Title = "An active institution is required." });
        if (!await ScopeIsValid(request.Role, request.InstitutionId, request.FacultyId,
                request.DepartmentId, request.ProgrammeId, request.AcademicLevelId, cancellationToken))
            return BadRequest(new ProblemDetails { Title = "A valid faculty or department assignment is required." });
        if (request.Role == UserRole.CourseRep && HasInstitutionWideGrant(request.Permissions)) return BadRequest(
            new ProblemDetails { Title = "Course Reps cannot receive institution-wide or emergency permissions." });

        var email = request.Email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(x => x.Email == email, cancellationToken))
            return Conflict(new ProblemDetails { Title = "An account with this email already exists." });

        var user = new AppUser
        {
            Email = email,
            PasswordHash = string.Empty,
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            Role = request.Role,
            InstitutionId = request.InstitutionId,
            FacultyId = request.FacultyId,
            DepartmentId = request.DepartmentId,
            ProgrammeId = request.ProgrammeId,
            AcademicLevelId = request.AcademicLevelId,
            AdminPermissions = ToPermissions(request.Permissions),
            MustChangePassword = true,
            FeedPreference = new FeedPreference()
        };
        var initialPassword = request.Password ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        user.PasswordHash = hasher.HashPassword(user, initialPassword);
        db.Users.Add(user);
        var setupCode = RandomNumberGenerator.GetInt32(10_000_000, 100_000_000).ToString();
        user.PasswordResetCodeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(setupCode)));
        user.PasswordResetExpiresAt = DateTimeOffset.UtcNow.AddHours(24);
        user.PasswordResetRequestedAt = DateTimeOffset.UtcNow;
        user.PasswordResetAttempts = 0;
        Audit("InstitutionAdministratorCreated", user.Id, user.InstitutionId,
            new { user.Role, user.IsActive });
        await db.SaveChangesAsync(cancellationToken);

        try
        {
            await emailSender.SendAdministratorInvitationAsync(user.Email, user.FirstName, user.Role, setupCode, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            logger.LogWarning(ex, "Administrator invitation email delivery failed for user {UserId}.", user.Id);
        }

        var response = ToResponse(user);
        return CreatedAtAction(nameof(Get), new { id = user.Id }, response);
    }

    [HttpPatch("{id:guid}")]
    public async Task<ActionResult<InstitutionAdministratorResponse>> Update(
        Guid id,
        UpdateInstitutionAdministratorRequest request,
        CancellationToken cancellationToken)
    {
        var caller = await GetCurrentUser(cancellationToken);
        if (caller is null) return Unauthorized();
        if (request.Role is not (UserRole.FacultyAdmin or UserRole.DepartmentAdmin or UserRole.CourseRep))
            return BadRequest(new ProblemDetails { Title = "Only FacultyAdmin, DepartmentAdmin and CourseRep roles can be assigned here." });

        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (user is null) return NotFound();
        if (user.Role is not (UserRole.FacultyAdmin or UserRole.DepartmentAdmin or UserRole.CourseRep))
            return Forbid();
        if (caller.Role == UserRole.LeadSchoolAdmin && user.InstitutionId != caller.InstitutionId)
            return Forbid();
        if (!await ScopeIsValid(request.Role, user.InstitutionId, request.FacultyId,
                request.DepartmentId, request.ProgrammeId, request.AcademicLevelId, cancellationToken))
            return BadRequest(new ProblemDetails { Title = "A valid faculty or department assignment is required." });
        if (request.Role == UserRole.CourseRep && HasInstitutionWideGrant(request.Permissions)) return BadRequest(
            new ProblemDetails { Title = "Course Reps cannot receive institution-wide or emergency permissions." });

        var previousRole = user.Role;
        var previousActive = user.IsActive;
        user.Role = request.Role;
        user.IsActive = request.IsActive;
        user.FacultyId = request.FacultyId;
        user.DepartmentId = request.DepartmentId;
        user.ProgrammeId = request.ProgrammeId;
        user.AcademicLevelId = request.AcademicLevelId;
        user.AdminPermissions = ToPermissions(request.Permissions);
        user.RefreshTokenHash = null;
        user.RefreshTokenExpiresAt = null;
        Audit("InstitutionAdministratorUpdated", user.Id, user.InstitutionId,
            new { PreviousRole = previousRole, PreviousActive = previousActive, user.Role, user.IsActive });
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToResponse(user));
    }

    private async Task<AppUser?> GetCurrentUser(CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return null;
        return await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == userId && x.IsActive, cancellationToken);
    }

    private void Audit(string action, Guid targetId, Guid institutionId, object details) =>
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!),
            Action = action,
            TargetId = targetId,
            InstitutionId = institutionId,
            Details = JsonSerializer.Serialize(details)
        });

    private static InstitutionAdministratorResponse ToResponse(AppUser user) =>
        new(user.Id, user.Email, user.FirstName, user.LastName, user.Role, user.InstitutionId,
            user.IsActive, user.FacultyId, user.DepartmentId,
            new AdminPermissionsRequest(user.AdminPermissions.CanCreate, user.AdminPermissions.CanEdit,
                user.AdminPermissions.CanPublish, user.AdminPermissions.CanApprove,
                user.AdminPermissions.CanManage, user.AdminPermissions.CanPublishInstitutionWide,
                user.AdminPermissions.CanPublishUrgent, user.AdminPermissions.CanBroadcastEmergency),
            user.ProgrammeId, user.AcademicLevelId);

    private async Task<bool> ScopeIsValid(UserRole role, Guid institutionId, Guid? facultyId,
        Guid? departmentId, Guid? programmeId, Guid? academicLevelId, CancellationToken cancellationToken)
    {
        var school = await db.Institutions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == institutionId && x.IsActive, cancellationToken);
        if (school is null ||
            (role == UserRole.FacultyAdmin && !school.UsesFaculties) ||
            (role is UserRole.DepartmentAdmin or UserRole.CourseRep && !school.UsesDepartments) ||
            (role == UserRole.CourseRep && !school.UsesAcademicLevels) ||
            (!school.UsesFaculties && facultyId is not null))
            return false;
        if (role == UserRole.FacultyAdmin)
            return facultyId is not null && departmentId is null && programmeId is null && academicLevelId is null &&
                await db.Faculties.AnyAsync(x => x.Id == facultyId && x.InstitutionId == institutionId && x.IsActive, cancellationToken);
        if (departmentId is null || !await db.Departments.AnyAsync(x => x.Id == departmentId &&
            x.InstitutionId == institutionId && (!school.UsesFaculties || x.FacultyId == facultyId) && x.IsActive, cancellationToken)) return false;
        if (role == UserRole.DepartmentAdmin) return programmeId is null && academicLevelId is null;
        return role == UserRole.CourseRep && programmeId is not null && academicLevelId is not null &&
            await db.Programmes.AnyAsync(x => x.Id == programmeId && x.DepartmentId == departmentId && x.IsActive, cancellationToken) &&
            await db.AcademicLevels.AnyAsync(x => x.Id == academicLevelId && x.ProgrammeId == programmeId && x.IsActive, cancellationToken);
    }

    private static bool HasInstitutionWideGrant(AdminPermissionsRequest? permissions) =>
        permissions is { CanPublishInstitutionWide: true } or { CanPublishUrgent: true } or { CanBroadcastEmergency: true };

    private static AdminPermissions ToPermissions(AdminPermissionsRequest? request) => new()
    {
        CanCreate = request?.CanCreate ?? true,
        CanEdit = request?.CanEdit ?? true,
        CanPublish = request?.CanPublish ?? false,
        CanApprove = request?.CanApprove ?? false,
        CanManage = request?.CanManage ?? false,
        CanPublishInstitutionWide = request?.CanPublishInstitutionWide ?? false,
        CanPublishUrgent = request?.CanPublishUrgent ?? false,
        CanBroadcastEmergency = request?.CanBroadcastEmergency ?? false
    };
}
