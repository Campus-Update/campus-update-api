using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using CampusUpdate.Api.Authentication;
using CampusUpdate.Api.Auth;
using CampusUpdate.Api.Contracts;
using CampusUpdate.Api.Media;
using CampusUpdate.Api.Schools;
using CampusUpdate.Domain.Users;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using CampusUpdate.Domain.Notifications;
using CampusUpdate.Infrastructure.Media;

namespace CampusUpdate.Api.Controllers;

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(
    CampusUpdateDbContext db,
    IPasswordHasher<AppUser> passwordHasher,
    ITokenService tokenService,
    Microsoft.Extensions.Options.IOptions<JwtOptions> jwtOptions,
    IEmailSender emailSender,
    ILogger<AuthController> logger,
    IMediaStorage mediaStorage) : ControllerBase
{
    [HttpPost("register")]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest request, CancellationToken cancellationToken)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        if (request.Role is not (UserRole.Student or UserRole.Staff))
            return BadRequest(new ProblemDetails { Title = "Administrative accounts cannot self-register." });
        if (await db.Users.AnyAsync(x => x.Email == email, cancellationToken))
            return Conflict(new ProblemDetails { Title = "An account with this email already exists." });
        if (!await AcademicSelectionIsValid(request, cancellationToken))
            return BadRequest(new ProblemDetails { Title = "The selected academic hierarchy is invalid." });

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
            MatriculationOrStaffNumber = request.MatriculationOrStaffNumber?.Trim(),
            FeedPreference = new FeedPreference()
        };
        user.PasswordHash = passwordHasher.HashPassword(user, request.Password);
        var pair = tokenService.Create(user);
        user.RefreshTokenHash = tokenService.HashRefreshToken(pair.RefreshToken);
        user.RefreshTokenExpiresAt = DateTimeOffset.UtcNow.AddDays(jwtOptions.Value.RefreshTokenDays);
        db.Users.Add(user);
        db.UserActivities.Add(new UserActivity { UserId = user.Id, InstitutionId = user.InstitutionId, ActivityType = "registration", OccurredAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(cancellationToken);
        return CreatedAtAction(nameof(Register), new AuthResponse(user.Id, pair.AccessToken, pair.RefreshToken, pair.ExpiresAt));
    }

    [HttpPost("login")]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        var user = await db.Users.SingleOrDefaultAsync(x => x.Email == email, cancellationToken);
        if (user is null || !user.IsActive || user.IsSuspended ||
            passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password) == PasswordVerificationResult.Failed)
            return Unauthorized(new ProblemDetails { Title = "Invalid email or password." });

        var pair = tokenService.Create(user);
        db.UserActivities.Add(new UserActivity { UserId = user.Id, InstitutionId = user.InstitutionId, ActivityType = "login", OccurredAt = DateTimeOffset.UtcNow });
        user.RefreshTokenHash = tokenService.HashRefreshToken(pair.RefreshToken);
        user.RefreshTokenExpiresAt = DateTimeOffset.UtcNow.AddDays(jwtOptions.Value.RefreshTokenDays);
        await db.SaveChangesAsync(cancellationToken);
        return Ok(new AuthResponse(user.Id, pair.AccessToken, pair.RefreshToken, pair.ExpiresAt, user.MustChangePassword));
    }

    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest request, CancellationToken cancellationToken)
    {
        const string responseMessage = "If an active account exists for that email, a password reset code has been sent.";
        var email = request.Email.Trim().ToLowerInvariant();
        var user = await db.Users.SingleOrDefaultAsync(x => x.Email == email && x.IsActive && !x.IsSuspended, cancellationToken);
        if (user is null) return Ok(new { message = responseMessage });

        var now = DateTimeOffset.UtcNow;
        if (user.PasswordResetRequestedAt > now.AddMinutes(-1))
            return Ok(new { message = responseMessage });

        var code = RandomNumberGenerator.GetInt32(10_000_000, 100_000_000).ToString();
        user.PasswordResetCodeHash = HashResetCode(code);
        user.PasswordResetExpiresAt = now.AddMinutes(15);
        user.PasswordResetRequestedAt = now;
        user.PasswordResetAttempts = 0;
        await db.SaveChangesAsync(cancellationToken);

        try
        {
            await emailSender.SendPasswordResetAsync(user.Email, code, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            logger.LogWarning(ex, "Password reset email delivery failed.");
        }
        return Ok(new { message = responseMessage });
    }

    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        var user = await db.Users.SingleOrDefaultAsync(x => x.Email == email && x.IsActive && !x.IsSuspended, cancellationToken);
        if (user is null || user.PasswordResetCodeHash is null || user.PasswordResetExpiresAt <= DateTimeOffset.UtcNow || user.PasswordResetAttempts >= 5)
            return BadRequest(new ProblemDetails { Title = "The password reset code is invalid or expired." });

        user.PasswordResetAttempts++;
        var suppliedHash = HashResetCode(request.Code);
        var validCode = CryptographicOperations.FixedTimeEquals(
            Convert.FromHexString(user.PasswordResetCodeHash), Convert.FromHexString(suppliedHash));
        if (!validCode)
        {
            await db.SaveChangesAsync(cancellationToken);
            return BadRequest(new ProblemDetails { Title = "The password reset code is invalid or expired." });
        }

        user.PasswordHash = passwordHasher.HashPassword(user, request.NewPassword);
        user.MustChangePassword = false;
        user.PasswordResetCodeHash = null;
        user.PasswordResetExpiresAt = null;
        user.PasswordResetAttempts = 0;
        user.RefreshTokenHash = null;
        user.RefreshTokenExpiresAt = null;
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpPost("refresh")]
    public async Task<ActionResult<AuthResponse>> Refresh(RefreshRequest request, CancellationToken cancellationToken)
    {
        var hash = tokenService.HashRefreshToken(request.RefreshToken);
        var user = await db.Users.SingleOrDefaultAsync(
            x => x.RefreshTokenHash == hash && x.RefreshTokenExpiresAt > DateTimeOffset.UtcNow && x.IsActive && !x.IsSuspended,
            cancellationToken);
        if (user is null)
            return Unauthorized(new ProblemDetails { Title = "The refresh token is invalid or expired." });

        var pair = tokenService.Create(user);
        user.RefreshTokenHash = tokenService.HashRefreshToken(pair.RefreshToken);
        user.RefreshTokenExpiresAt = DateTimeOffset.UtcNow.AddDays(jwtOptions.Value.RefreshTokenDays);
        db.UserActivities.Add(new UserActivity { UserId = user.Id, InstitutionId = user.InstitutionId, ActivityType = "session_refresh", OccurredAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(cancellationToken);
        return Ok(new AuthResponse(user.Id, pair.AccessToken, pair.RefreshToken, pair.ExpiresAt, user.MustChangePassword));
    }

    [Authorize]
    [HttpGet("profile")]
    public async Task<ActionResult<UserProfileResponse>> GetProfile(CancellationToken cancellationToken)
    {
        var user = await GetCurrentUser(cancellationToken);
        return user is null ? Unauthorized() : Ok(await ToProfileResponse(user, cancellationToken));
    }

    [Authorize]
    [HttpPut("profile")]
    public async Task<ActionResult<UserProfileResponse>> UpdateProfile(
        UpdateProfileRequest request,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUser(cancellationToken);
        if (user is null)
            return Unauthorized();

        user.FirstName = request.FirstName.Trim();
        user.LastName = request.LastName.Trim();
        user.MatriculationOrStaffNumber = request.MatriculationOrStaffNumber?.Trim();
        await db.SaveChangesAsync(cancellationToken);
        return Ok(await ToProfileResponse(user, cancellationToken));
    }

    [Authorize]
    [HttpPost("profile/photo")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ProfileImageStorage.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = ProfileImageStorage.MaxRequestBytes)]
    public async Task<ActionResult<UserProfileResponse>> UploadProfilePhoto(
        IFormFile? file,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUser(cancellationToken);
        if (user is null) return Unauthorized();
        if (file is null) return BadRequest(new ProblemDetails { Title = "Select a profile image to upload." });

        var result = await ProfileImageStorage.StoreAsync(file, user, mediaStorage, cancellationToken);
        if (result.Error is not null)
            return BadRequest(new ProblemDetails { Title = result.Error });

        var previousKey = user.ProfileImageKey;
        user.ProfileImageKey = result.Key;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            if (result.Key is not null)
                await TryDeleteProfileImageAsync(result.Key, cancellationToken);
            throw;
        }

        if (!string.IsNullOrWhiteSpace(previousKey))
            await TryDeleteProfileImageAsync(previousKey, cancellationToken);

        return Ok(await ToProfileResponse(user, cancellationToken));
    }

    [Authorize]
    [HttpDelete("profile/photo")]
    public async Task<IActionResult> DeleteProfilePhoto(CancellationToken cancellationToken)
    {
        var user = await GetCurrentUser(cancellationToken);
        if (user is null) return Unauthorized();
        if (string.IsNullOrWhiteSpace(user.ProfileImageKey)) return NoContent();

        var previousKey = user.ProfileImageKey;
        user.ProfileImageKey = null;
        await db.SaveChangesAsync(cancellationToken);
        await TryDeleteProfileImageAsync(previousKey, cancellationToken);
        return NoContent();
    }

    [Authorize]
    [HttpDelete("account")]
    public async Task<IActionResult> DeleteAccount(CancellationToken cancellationToken)
    {
        var user = await GetCurrentUser(cancellationToken);
        if (user is null) return Unauthorized();
        if (user.Role is not (UserRole.Student or UserRole.Staff)) return Forbid();
        if (await db.ContentItems.AnyAsync(x => x.AuthorId == user.Id, cancellationToken))
            return Conflict(new ProblemDetails { Title = "This account has authored content and cannot be deleted automatically." });

        var devices = await db.DeviceInstallations.Where(x => x.UserId == user.Id).ToListAsync(cancellationToken);
        var notifications = await db.UserNotifications.Where(x => x.UserId == user.Id).ToListAsync(cancellationToken);
        var deviceIds = devices.Select(x => x.Id).ToArray();
        var notificationIds = notifications.Select(x => x.Id).ToArray();
        db.NotificationDeliveries.RemoveRange(await db.NotificationDeliveries
            .Where(x => deviceIds.Contains(x.DeviceInstallationId) || notificationIds.Contains(x.NotificationId))
            .ToListAsync(cancellationToken));
        db.DeviceInstallations.RemoveRange(devices);
        db.UserNotifications.RemoveRange(notifications);
        db.ContentViews.RemoveRange(await db.ContentViews.Where(x => x.UserId == user.Id).ToListAsync(cancellationToken));
        db.UserActivities.RemoveRange(await db.UserActivities.Where(x => x.UserId == user.Id).ToListAsync(cancellationToken));
        db.Users.Remove(user);
        var profileImageKey = user.ProfileImageKey;
        await db.SaveChangesAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(profileImageKey))
            await TryDeleteProfileImageAsync(profileImageKey, cancellationToken);
        return NoContent();
    }

    [Authorize]
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(
        ChangePasswordRequest request,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUser(cancellationToken);
        if (user is null) return Unauthorized();
        if (passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword) == PasswordVerificationResult.Failed)
            return BadRequest(new ProblemDetails { Title = "The current password is incorrect." });
        if (request.CurrentPassword == request.NewPassword)
            return BadRequest(new ProblemDetails { Title = "The new password must be different from the current password." });

        user.PasswordHash = passwordHasher.HashPassword(user, request.NewPassword);
        user.MustChangePassword = false;
        user.RefreshTokenHash = null;
        user.RefreshTokenExpiresAt = null;
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [Authorize]
    [HttpGet("sessions")]
    public async Task<ActionResult<IReadOnlyCollection<AuthSessionResponse>>> GetSessions(CancellationToken cancellationToken)
    {
        var user = await GetCurrentUser(cancellationToken);
        if (user is null) return Unauthorized();
        if (user.RefreshTokenHash is null || user.RefreshTokenExpiresAt <= DateTimeOffset.UtcNow)
            return Ok(Array.Empty<AuthSessionResponse>());

        var latestLogin = await db.UserActivities.AsNoTracking()
            .Where(x => x.UserId == user.Id && x.ActivityType == "login")
            .OrderByDescending(x => x.OccurredAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (latestLogin is null) return Ok(Array.Empty<AuthSessionResponse>());
        var lastActiveAt = await db.UserActivities.AsNoTracking()
            .Where(x => x.UserId == user.Id)
            .Select(x => (DateTimeOffset?)x.OccurredAt)
            .MaxAsync(cancellationToken) ?? latestLogin.OccurredAt;
        return Ok(new[] { new AuthSessionResponse(latestLogin.Id, latestLogin.OccurredAt, lastActiveAt, true) });
    }

    [Authorize]
    [HttpDelete("sessions/{id:guid}")]
    public async Task<IActionResult> RevokeSession(Guid id, CancellationToken cancellationToken)
    {
        var user = await GetCurrentUser(cancellationToken);
        if (user is null) return Unauthorized();
        var latestLoginId = await db.UserActivities.AsNoTracking()
            .Where(x => x.UserId == user.Id && x.ActivityType == "login")
            .OrderByDescending(x => x.OccurredAt)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (latestLoginId != id) return NotFound();
        user.RefreshTokenHash = null;
        user.RefreshTokenExpiresAt = null;
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [Authorize]
    [HttpDelete("sessions/others")]
    public IActionResult RevokeOtherSessions()
    {
        // The current token model stores only one refresh token per user, so there are no
        // additional refreshable sessions to revoke. The route is ready for the UI and can
        // be expanded if the data model moves to multiple concurrent sessions.
        return NoContent();
    }

    [Authorize]
    [HttpPut("academic-settings")]
    public async Task<ActionResult<UserProfileResponse>> UpdateAcademicSettings(
        AcademicSettingsRequest request,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUser(cancellationToken);
        if (user is null)
            return Unauthorized();
        if ((user.Role.IsInstitutionAdministrator() || user.Role == UserRole.SuperAdmin) &&
            user.InstitutionId != request.InstitutionId)
            return Forbid();
        if (!await AcademicSelectionIsValid(
                request.InstitutionId,
                request.FacultyId,
                request.DepartmentId,
                request.ProgrammeId,
                request.AcademicLevelId,
                cancellationToken))
            return BadRequest(new ProblemDetails { Title = "The selected academic hierarchy is invalid." });

        user.InstitutionId = request.InstitutionId;
        user.FacultyId = request.FacultyId;
        user.DepartmentId = request.DepartmentId;
        user.ProgrammeId = request.ProgrammeId;
        user.AcademicLevelId = request.AcademicLevelId;
        user.FeedPreference.NewsEnabled = request.NewsEnabled;
        user.FeedPreference.AnnouncementsEnabled = request.AnnouncementsEnabled;
        user.FeedPreference.EventsEnabled = request.EventsEnabled;
        user.FeedPreference.AdvertisementsEnabled = request.AdvertisementsEnabled;
        user.FeedPreference.PushNotificationsEnabled = request.PushNotificationsEnabled;
        user.FeedPreference.AllCampusFeed = request.AllCampusFeed;
        await db.SaveChangesAsync(cancellationToken);
        return Ok(await ToProfileResponse(user, cancellationToken));
    }

    [Authorize(Roles = nameof(UserRole.LeadSchoolAdmin) + "," +
                        nameof(UserRole.CollegeAdmin) + "," + nameof(UserRole.FacultyAdmin) + "," + nameof(UserRole.DepartmentAdmin) + "," +
                        nameof(UserRole.SuperAdmin))]
    [HttpGet("notification-preferences")]
    [HttpGet("notification-preference")]
    public async Task<ActionResult<NotificationPreferencesResponse>> GetNotificationPreferences(
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUser(cancellationToken);
        if (user is null) return Unauthorized();
        return Ok(ToNotificationPreferencesResponse(user));
    }

    [Authorize(Roles = nameof(UserRole.LeadSchoolAdmin) + "," +
                        nameof(UserRole.CollegeAdmin) + "," + nameof(UserRole.FacultyAdmin) + "," + nameof(UserRole.DepartmentAdmin) + "," +
                        nameof(UserRole.SuperAdmin))]
    [HttpPut("notification-preferences")]
    [HttpPut("notification-preference")]
    public async Task<ActionResult<NotificationPreferencesResponse>> UpdateNotificationPreferences(
        NotificationPreferencesRequest request,
        CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(request.SummaryCadence))
            return BadRequest(new ProblemDetails { Title = "SummaryCadence must be Immediate, Daily, Weekly, or Never." });
        var user = await GetCurrentUser(cancellationToken);
        if (user is null) return Unauthorized();
        user.FeedPreference.EmailNotificationsEnabled = request.EmailNotificationsEnabled;
        user.FeedPreference.PushNotificationsEnabled = request.PushNotificationsEnabled;
        user.FeedPreference.SummaryCadence = request.SummaryCadence;
        await db.SaveChangesAsync(cancellationToken);
        return Ok(ToNotificationPreferencesResponse(user));
    }

    private static NotificationPreferencesResponse ToNotificationPreferencesResponse(AppUser user) => new(
        user.FeedPreference.EmailNotificationsEnabled,
        user.FeedPreference.PushNotificationsEnabled,
        user.FeedPreference.SummaryCadence);

    private async Task<AppUser?> GetCurrentUser(CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return null;
        return await db.Users.Include(x => x.FeedPreference)
            .SingleOrDefaultAsync(x => x.Id == userId && x.IsActive && !x.IsSuspended, cancellationToken);
    }

    private async Task<UserProfileResponse> ToProfileResponse(AppUser user, CancellationToken cancellationToken)
    {
        var imageUrl = string.IsNullOrWhiteSpace(user.ProfileImageKey)
            ? null
            : await mediaStorage.CreateDownloadUrlAsync(user.ProfileImageKey, TimeSpan.FromMinutes(15), cancellationToken);
        return new UserProfileResponse(
            user.Id,
            user.Email,
            user.FirstName,
            user.LastName,
            user.Role,
            user.MatriculationOrStaffNumber,
            user.InstitutionId,
            user.FacultyId,
            user.DepartmentId,
            user.ProgrammeId,
            user.AcademicLevelId,
            user.FeedPreference.NewsEnabled,
            user.FeedPreference.AnnouncementsEnabled,
            user.FeedPreference.EventsEnabled,
            user.FeedPreference.AdvertisementsEnabled,
            user.FeedPreference.PushNotificationsEnabled,
            user.FeedPreference.AllCampusFeed,
            imageUrl,
            ToAdminPermissionsResponse(user),
            user.MustChangePassword,
            user.CollegeId);
    }

    private static UserAdminPermissionsResponse ToAdminPermissionsResponse(AppUser user) => user.Role switch
    {
        UserRole.SuperAdmin => new(true, true, true, true, true, true, true),
        UserRole.LeadSchoolAdmin => new(true, true, true, true, true, true, true),
        UserRole.CollegeAdmin or UserRole.FacultyAdmin or UserRole.DepartmentAdmin => new(
            user.AdminPermissions.CanCreate,
            user.AdminPermissions.CanEdit,
            user.AdminPermissions.CanPublish,
            user.AdminPermissions.CanManage,
            user.AdminPermissions.CanPublishInstitutionWide,
            user.AdminPermissions.CanPublishUrgent,
            user.AdminPermissions.CanBroadcastEmergency),
        _ => new(false, false, false, false, false, false, false)
    };

    private async Task TryDeleteProfileImageAsync(string objectKey, CancellationToken cancellationToken)
    {
        try
        {
            await mediaStorage.DeleteAsync(objectKey, cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not delete superseded profile image object {ObjectKey}.", objectKey);
        }
    }

    private static string HashResetCode(string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));

    private async Task<bool> AcademicSelectionIsValid(RegisterRequest request, CancellationToken cancellationToken)
        => await AcademicSelectionIsValid(
            request.InstitutionId,
            request.FacultyId,
            request.DepartmentId,
            request.ProgrammeId,
            request.AcademicLevelId,
            cancellationToken);

    private async Task<bool> AcademicSelectionIsValid(
        Guid institutionId,
        Guid? facultyId,
        Guid? departmentId,
        Guid? programmeId,
        Guid? academicLevelId,
        CancellationToken cancellationToken)
        => await AcademicHierarchyValidator.IsValidAsync(db, institutionId, facultyId, departmentId,
            programmeId, academicLevelId, cancellationToken);
}
