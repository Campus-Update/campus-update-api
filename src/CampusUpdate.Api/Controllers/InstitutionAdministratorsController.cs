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
    private const UserRole RetiredCourseRepRole = (UserRole)9;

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
            .Where(x => !x.IsDeleted && (x.Role == UserRole.CollegeAdmin || x.Role == UserRole.FacultyAdmin ||
                x.Role == UserRole.DepartmentAdmin || x.Role == RetiredCourseRepRole));
        if (institutionId.HasValue)
            users = users.Where(x => x.InstitutionId == institutionId.Value);

        var results = await users.OrderBy(x => x.Email)
            .Select(x => new InstitutionAdministratorResponse(
                x.Id, x.Email, x.FirstName, x.LastName, x.Role, x.InstitutionId, x.IsActive,
                x.FacultyId, x.DepartmentId, new AdminPermissionsRequest(
                    x.AdminPermissions.CanCreate, x.AdminPermissions.CanEdit, x.AdminPermissions.CanPublish,
                    x.AdminPermissions.CanApprove, x.AdminPermissions.CanManage,
                    x.AdminPermissions.CanPublishInstitutionWide, x.AdminPermissions.CanPublishUrgent,
                    x.AdminPermissions.CanBroadcastEmergency), x.ProgrammeId, x.AcademicLevelId, x.CollegeId,
                    x.CreatedAt,
                    db.UserActivities.Where(activity => activity.UserId == x.Id)
                        .Max(activity => (DateTimeOffset?)activity.OccurredAt)))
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
                !x.IsDeleted &&
                (x.Role == UserRole.CollegeAdmin || x.Role == UserRole.FacultyAdmin ||
                 x.Role == UserRole.DepartmentAdmin || x.Role == RetiredCourseRepRole), cancellationToken);
        if (user is null) return NotFound();
        if (caller.Role == UserRole.LeadSchoolAdmin && user.InstitutionId != caller.InstitutionId)
            return NotFound();
        return Ok(ToResponse(user));
    }

    [HttpPost]
    [HttpPost("invite")]
    public async Task<ActionResult<InstitutionAdministratorResponse>> Create(
        CreateInstitutionAdministratorRequest request,
        CancellationToken cancellationToken)
    {
        var caller = await GetCurrentUser(cancellationToken);
        if (caller is null) return Unauthorized();
        var firstName = request.FirstName?.Trim();
        var lastName = request.LastName?.Trim();
        if (string.IsNullOrWhiteSpace(firstName) && string.IsNullOrWhiteSpace(lastName) &&
            !string.IsNullOrWhiteSpace(request.Name))
        {
            var parts = request.Name.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2)
            {
                firstName = parts[0];
                lastName = parts[1];
            }
        }
        if (string.IsNullOrWhiteSpace(firstName) && string.IsNullOrWhiteSpace(lastName) &&
            string.IsNullOrWhiteSpace(request.Name))
        {
            firstName = request.Role switch
            {
                UserRole.CollegeAdmin => "College",
                UserRole.FacultyAdmin => "Faculty",
                UserRole.DepartmentAdmin => "Department",
                _ => "School"
            };
            lastName = "Administrator";
        }
        if (string.IsNullOrWhiteSpace(firstName) || string.IsNullOrWhiteSpace(lastName) ||
            firstName.Length > 100 || lastName.Length > 100)
            return BadRequest(new ProblemDetails { Title = "Provide firstName and lastName, or a name containing both." });
        if (request.Role is not (UserRole.CollegeAdmin or UserRole.FacultyAdmin or UserRole.DepartmentAdmin))
            return BadRequest(new ProblemDetails { Title = "Only scoped sub-administrator roles can be assigned here." });
        if (caller.Role == UserRole.LeadSchoolAdmin && request.InstitutionId != caller.InstitutionId)
            return Forbid();
        if (!await db.Institutions.AnyAsync(
                x => x.Id == request.InstitutionId && x.IsActive, cancellationToken))
            return BadRequest(new ProblemDetails { Title = "An active institution is required." });
        var scope = await ResolveScope(request.Role, request.InstitutionId, request.CollegeId, request.FacultyId,
            request.DepartmentId, request.ProgrammeId, request.AcademicLevelId, cancellationToken);
        if (scope is null)
            return BadRequest(new ProblemDetails { Title = "The assigned organizational scope is invalid." });
        if (HasInstitutionWideGrant(request.Permissions)) return BadRequest(
            new ProblemDetails { Title = "Scoped administrators cannot receive institution-wide or emergency permissions." });

        var email = request.Email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(x => x.Email == email, cancellationToken))
            return Conflict(new ProblemDetails { Title = "An account with this email already exists." });

        var user = new AppUser
        {
            Email = email,
            PasswordHash = string.Empty,
            FirstName = firstName,
            LastName = lastName,
            Role = request.Role,
            InstitutionId = request.InstitutionId,
            CollegeId = scope.CollegeId,
            FacultyId = scope.FacultyId,
            DepartmentId = scope.DepartmentId,
            ProgrammeId = scope.ProgrammeId,
            AcademicLevelId = scope.AcademicLevelId,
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
            new { user.Role, user.IsActive, user.CollegeId, user.FacultyId, user.DepartmentId, user.ProgrammeId, user.AcademicLevelId });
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
    [Authorize(Roles = "LeadSchoolAdmin")]
    public async Task<ActionResult<InstitutionAdministratorResponse>> Update(
        Guid id,
        UpdateInstitutionAdministratorRequest request,
        CancellationToken cancellationToken)
    {
        var caller = await GetCurrentUser(cancellationToken);
        if (caller is null) return Unauthorized();
        if (id == caller.Id) return Forbid();
        if (request.Role is not null && request.Role is not (UserRole.CollegeAdmin or UserRole.FacultyAdmin or UserRole.DepartmentAdmin))
            return BadRequest(new ProblemDetails { Title = "Only scoped sub-administrator roles can be assigned here." });

        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, cancellationToken);
        if (user is null) return NotFound();
        if (user.Role is not (UserRole.CollegeAdmin or UserRole.FacultyAdmin or UserRole.DepartmentAdmin) &&
            user.Role != RetiredCourseRepRole)
            return Forbid();
        if (caller.Role == UserRole.LeadSchoolAdmin && user.InstitutionId != caller.InstitutionId)
            return Forbid();
        var role = request.Role ?? user.Role;
        if (role == RetiredCourseRepRole)
            return BadRequest(new ProblemDetails { Title = "Reassign this retired account to CollegeAdmin, FacultyAdmin, or DepartmentAdmin." });
        var scopeChanged = request.Role.HasValue || request.CollegeId.HasValue || request.FacultyId.HasValue ||
            request.DepartmentId.HasValue || request.ProgrammeId.HasValue || request.AcademicLevelId.HasValue;
        var scope = scopeChanged
            ? await ResolveScope(role, user.InstitutionId,
                request.CollegeId ?? (request.Role.HasValue ? null : user.CollegeId),
                request.FacultyId ?? (request.Role.HasValue ? null : user.FacultyId),
                request.DepartmentId ?? (request.Role.HasValue ? null : user.DepartmentId),
                request.ProgrammeId ?? (request.Role.HasValue ? null : user.ProgrammeId),
                request.AcademicLevelId ?? (request.Role.HasValue ? null : user.AcademicLevelId), cancellationToken)
            : new ScopeAssignment(user.CollegeId, user.FacultyId, user.DepartmentId,
                user.ProgrammeId, user.AcademicLevelId);
        if (scope is null)
            return BadRequest(new ProblemDetails { Title = "The assigned organizational scope is invalid." });
        if (HasInstitutionWideGrant(request.Permissions)) return BadRequest(
            new ProblemDetails { Title = "Scoped administrators cannot receive institution-wide or emergency permissions." });

        var previousRole = user.Role;
        var previousActive = user.IsActive;
        user.Role = role;
        user.IsActive = request.IsActive ?? user.IsActive;
        user.CollegeId = scope.CollegeId;
        user.FacultyId = scope.FacultyId;
        user.DepartmentId = scope.DepartmentId;
        user.ProgrammeId = scope.ProgrammeId;
        user.AcademicLevelId = scope.AcademicLevelId;
        if (request.Permissions is not null)
            user.AdminPermissions = ToPermissions(request.Permissions);
        user.RefreshTokenHash = null;
        user.RefreshTokenExpiresAt = null;
        Audit("InstitutionAdministratorUpdated", user.Id, user.InstitutionId,
            new
            {
                PreviousRole = previousRole,
                PreviousActive = previousActive,
                user.Role,
                user.IsActive,
                user.CollegeId,
                user.FacultyId,
                user.DepartmentId,
                user.ProgrammeId,
                user.AcademicLevelId
            });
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
            user.ProgrammeId, user.AcademicLevelId, user.CollegeId, user.CreatedAt);

    private sealed record ScopeAssignment(Guid? CollegeId, Guid? FacultyId, Guid? DepartmentId,
        Guid? ProgrammeId, Guid? AcademicLevelId);

    private async Task<ScopeAssignment?> ResolveScope(UserRole role, Guid institutionId, Guid? collegeId,
        Guid? facultyId, Guid? departmentId, Guid? programmeId, Guid? academicLevelId,
        CancellationToken cancellationToken)
    {
        var school = await db.Institutions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == institutionId && x.IsActive, cancellationToken);
        if (school is null) return null;
        if (role == UserRole.CollegeAdmin)
        {
            if (!school.UsesColleges || collegeId is null || facultyId is not null || departmentId is not null ||
                programmeId is not null || academicLevelId is not null ||
                !await db.Colleges.AnyAsync(x => x.Id == collegeId && x.InstitutionId == institutionId && x.IsActive,
                    cancellationToken)) return null;
            return new ScopeAssignment(collegeId, null, null, null, null);
        }
        if (role == UserRole.FacultyAdmin)
        {
            if (!school.UsesFaculties || facultyId is null || departmentId is not null ||
                programmeId is not null || academicLevelId is not null) return null;
            var faculty = await db.Faculties.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == facultyId && x.InstitutionId == institutionId && x.IsActive &&
                    (x.College == null || x.College.IsActive), cancellationToken);
            if (faculty is null || (collegeId is not null && collegeId != faculty.CollegeId)) return null;
            return new ScopeAssignment(school.UsesColleges ? faculty.CollegeId : null, faculty.Id, null, null, null);
        }
        if (!school.UsesDepartments || departmentId is null) return null;
        var department = await db.Departments.AsNoTracking()
            .Include(x => x.Faculty)
            .SingleOrDefaultAsync(x => x.Id == departmentId && x.InstitutionId == institutionId && x.IsActive &&
                (x.Faculty == null || x.Faculty.IsActive), cancellationToken);
        if (department is null || (facultyId is not null && facultyId != department.FacultyId) ||
            (collegeId is not null && collegeId != department.Faculty?.CollegeId)) return null;
        var derivedFacultyId = school.UsesFaculties ? department.FacultyId : null;
        var derivedCollegeId = school.UsesColleges ? department.Faculty?.CollegeId : null;
        return programmeId is null && academicLevelId is null
            ? new ScopeAssignment(derivedCollegeId, derivedFacultyId, department.Id, null, null) : null;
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
