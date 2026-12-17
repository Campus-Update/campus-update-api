using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Security.Claims;
using System.Text;
using CampusUpdate.Api.Authentication;
using CampusUpdate.Api.Contracts;
using CampusUpdate.Domain.Content;
using CampusUpdate.Domain.Schools;
using CampusUpdate.Domain.Users;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.Identity;

namespace CampusUpdate.Api.Tests;

public sealed class AccessControlTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
    private readonly ApiFactory _factory = new();
    private readonly HttpClient _client;

    public AccessControlTests()
    {
        _client = _factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        _factory.Seed();
    }

    [Fact]
    public async Task AnonymousAndMalformedTokensReturn401()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/feed")).StatusCode);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-token");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/feed")).StatusCode);
    }

    [Theory]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("signature")]
    [InlineData("expired")]
    public async Task InvalidSignedTokensReturn401(string failure)
    {
        var id = Login(UserRole.Student);
        var options = _factory.Services.GetRequiredService<IOptions<JwtOptions>>().Value;
        var token = new JwtSecurityToken(
            issuer: failure == "issuer" ? "wrong-issuer" : options.Issuer,
            audience: failure == "audience" ? "wrong-audience" : options.Audience,
            claims: [new Claim(ClaimTypes.NameIdentifier, id.ToString()), new Claim(ClaimTypes.Role, "Student")],
            expires: failure == "expired" ? DateTime.UtcNow.AddMinutes(-5) : DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(
                failure == "signature" ? "wrong-signing-key-with-at-least-32-bytes" : options.Key)), SecurityAlgorithms.HmacSha256));
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/auth/profile")).StatusCode);
    }

    [Fact]
    public async Task DeletedUserCannotUseExistingAccessToken()
    {
        var id = Login(UserRole.Student);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        db.Users.Remove(await db.Users.SingleAsync(x => x.Id == id));
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/auth/profile")).StatusCode);
    }

    [Theory]
    [InlineData(UserRole.Student)]
    [InlineData(UserRole.Staff)]
    public async Task StudentOrStaffCanDeleteOwnAccountAndRelatedData(UserRole role)
    {
        var userId = Login(role);
        var imageKey = $"profile-images/{userId:N}/photo.webp";
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var user = await db.Users.SingleAsync(x => x.Id == userId);
            user.ProfileImageKey = imageKey;
            db.DeviceInstallations.Add(new CampusUpdate.Domain.Notifications.DeviceInstallation
            {
                UserId = userId,
                Token = "device-token",
                LastSeenAt = DateTimeOffset.UtcNow
            });
            db.UserNotifications.Add(new CampusUpdate.Domain.Notifications.UserNotification
            {
                UserId = userId,
                Title = "Message",
                Body = "Body"
            });
            db.ContentViews.Add(new CampusUpdate.Domain.Notifications.ContentView
            {
                UserId = userId,
                ContentItemId = _factory.PublishedId,
                InstitutionId = _factory.SchoolId
            });
            db.UserActivities.Add(new CampusUpdate.Domain.Notifications.UserActivity
            {
                UserId = userId,
                InstitutionId = _factory.SchoolId,
                ActivityType = "login"
            });
            await db.SaveChangesAsync();
            var device = await db.DeviceInstallations.SingleAsync(x => x.UserId == userId);
            var notification = await db.UserNotifications.SingleAsync(x => x.UserId == userId);
            db.NotificationDeliveries.Add(new CampusUpdate.Domain.Notifications.NotificationDelivery
            {
                NotificationId = notification.Id,
                DeviceInstallationId = device.Id
            });
            await db.SaveChangesAsync();
            var storage = (TestMediaStorage)scope.ServiceProvider.GetRequiredService<CampusUpdate.Infrastructure.Media.IMediaStorage>();
            storage.Files[imageKey] = [1, 2, 3];
        }

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync("/api/v1/auth/account")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/auth/profile")).StatusCode);
        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        Assert.False(await verifyDb.Users.AnyAsync(x => x.Id == userId));
        Assert.False(await verifyDb.FeedPreferences.AnyAsync(x => x.UserId == userId));
        Assert.False(await verifyDb.DeviceInstallations.AnyAsync(x => x.UserId == userId));
        Assert.False(await verifyDb.UserNotifications.AnyAsync(x => x.UserId == userId));
        Assert.Empty(await verifyDb.NotificationDeliveries.ToListAsync());
        Assert.False(await verifyDb.ContentViews.AnyAsync(x => x.UserId == userId));
        Assert.False(await verifyDb.UserActivities.AnyAsync(x => x.UserId == userId));
        var verifyStorage = (TestMediaStorage)verifyScope.ServiceProvider.GetRequiredService<CampusUpdate.Infrastructure.Media.IMediaStorage>();
        Assert.DoesNotContain(imageKey, verifyStorage.Files.Keys);
    }

    [Fact]
    public async Task AdminCannotDeleteAccountThroughMobileRoute()
    {
        var userId = Login(UserRole.LeadSchoolAdmin);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.DeleteAsync("/api/v1/auth/account")).StatusCode);
        using var scope = _factory.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>().Users.AnyAsync(x => x.Id == userId));
    }

    [Fact]
    public async Task AnonymousCannotDeleteAccount()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.DeleteAsync("/api/v1/auth/account")).StatusCode);
    }

    [Fact]
    public async Task PlatformInstitutionCanBeHiddenWithoutDisablingSuperAdminAccess()
    {
        Login(UserRole.SuperAdmin);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var school = await db.Institutions.SingleAsync(x => x.Id == _factory.SchoolId);
            school.IsPubliclyListed = false;
            await db.SaveChangesAsync();
        }

        var schools = await _client.GetFromJsonAsync<InstitutionResponse[]>("/api/v1/schools", JsonOptions);
        Assert.DoesNotContain(schools!, x => x.Id == _factory.SchoolId);
        Assert.Equal(HttpStatusCode.OK,
            (await _client.GetAsync($"/api/v1/admin/schools/{_factory.SchoolId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await _client.PatchAsJsonAsync($"/api/v1/admin/schools/{_factory.SchoolId}/status",
                new UpdateSchoolStatusRequest(false))).StatusCode);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var school = await db.Institutions.SingleAsync(x => x.Id == _factory.SchoolId);
            school.IsActive = false;
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.OK,
            (await _client.GetAsync($"/api/v1/admin/schools/{_factory.SchoolId}")).StatusCode);
    }

    [Fact]
    public async Task StructureSettingsControlPublicHierarchyAndRegistrationWithoutDeletingRecords()
    {
        Login(UserRole.SuperAdmin);
        Guid departmentId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var department = new Department
            {
                InstitutionId = _factory.SchoolId,
                FacultyId = _factory.OwnFacultyId,
                Name = "Computer Science",
                Code = "CSC"
            };
            db.Departments.Add(department);
            await db.SaveChangesAsync();
            departmentId = department.Id;
        }

        var settingsUrl = $"/api/v1/admin/schools/{_factory.SchoolId}/structure/settings";
        var initial = await _client.GetFromJsonAsync<SchoolStructureSettingsResponse>(settingsUrl, JsonOptions);
        Assert.Equal(new SchoolStructureSettingsResponse(true, true, true, true), initial);

        var saved = await _client.PutAsJsonAsync(settingsUrl,
            new { usesColleges = false, usesFaculties = false, usesDepartments = true, usesAcademicLevels = false });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(new SchoolStructureSettingsResponse(false, false, true, false),
            await saved.Content.ReadFromJsonAsync<SchoolStructureSettingsResponse>(JsonOptions));

        var schools = await _client.GetFromJsonAsync<InstitutionResponse[]>("/api/v1/schools", JsonOptions);
        var publicSchool = Assert.Single(schools!, x => x.Id == _factory.SchoolId);
        Assert.Empty(publicSchool.Faculties);
        Assert.Contains(publicSchool.Departments, x => x.Id == departmentId);
        Assert.False(publicSchool.StructureSettings.UsesFaculties);

        var detail = await _client.GetFromJsonAsync<AdminSchoolDetailResponse>(
            $"/api/v1/admin/schools/{_factory.SchoolId}", JsonOptions);
        Assert.Contains(detail!.Faculties, x => x.Id == _factory.OwnFacultyId);
        using (var scope = _factory.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>()
                .Departments.AnyAsync(x => x.Id == departmentId));

        var invalid = new RegisterRequest("wrong-scope@example.test", "test-password-123", "Test", "Student",
            UserRole.Student, _factory.SchoolId, _factory.OwnFacultyId, departmentId, null, null, null);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.PostAsJsonAsync("/api/v1/auth/register", invalid)).StatusCode);
        var valid = invalid with { Email = "direct-department@example.test", FacultyId = null };
        Assert.Equal(HttpStatusCode.Created,
            (await _client.PostAsJsonAsync("/api/v1/auth/register", valid)).StatusCode);

        var oldFacultyAudience = Content(_factory.SchoolId) with
        {
            Audiences = [new AudienceRequest(_factory.SchoolId, _factory.OwnFacultyId, departmentId, null, null)]
        };
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.PostAsJsonAsync("/api/v1/content/json", oldFacultyAudience)).StatusCode);
        var directDepartmentAudience = oldFacultyAudience with
        {
            Audiences = [new AudienceRequest(_factory.SchoolId, null, departmentId, null, null)]
        };
        Assert.Equal(HttpStatusCode.Created,
            (await _client.PostAsJsonAsync("/api/v1/content/json", directDepartmentAudience)).StatusCode);
    }

    [Fact]
    public async Task StructureSettingsRejectMissingAndIncompatibleSwitchesAndRequireSuperAdmin()
    {
        Login(UserRole.SuperAdmin);
        var url = $"/api/v1/admin/schools/{_factory.SchoolId}/structure/settings";
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync(url,
            new { usesColleges = true, usesFaculties = false, usesDepartments = true, usesAcademicLevels = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync(url,
            new { usesColleges = false, usesFaculties = false })).StatusCode);
        Assert.Equal(new SchoolStructureSettingsResponse(true, true, true, true),
            await _client.GetFromJsonAsync<SchoolStructureSettingsResponse>(url, JsonOptions));

        Login(UserRole.LeadSchoolAdmin);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PutAsJsonAsync(url,
            new { usesColleges = false, usesFaculties = false, usesDepartments = true, usesAcademicLevels = false })).StatusCode);
    }

    [Fact]
    public async Task SchoolWideAcademicLevelCanBeCreatedWithoutProgramme()
    {
        Login(UserRole.SuperAdmin);
        var url = $"/api/v1/admin/schools/{_factory.SchoolId}/structure/levels";
        var created = await _client.PostAsJsonAsync(url, new { name = "100 level", sortOrder = 100 });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var school = await _client.GetFromJsonAsync<InstitutionAdminResponse>(
            $"/api/v1/institutions/{_factory.SchoolId}", JsonOptions);
        Assert.Contains(school!.Levels, level => level.Name == "100 level");
        Assert.Equal(HttpStatusCode.Conflict,
            (await _client.PostAsJsonAsync(url, new { name = "100 level", sortOrder = 100 })).StatusCode);
    }

    [Fact]
    public async Task InvalidOnboardingRequestsReturn400WithoutAuditRecords()
    {
        Login(UserRole.SuperAdmin);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/v1/admin/schools",
            new CreateSchoolRequest("School", "INVALID SLUG", "Osun"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/v1/admin/users",
            new CreateInitialLeadSchoolAdminRequest("admin@example.test", "short", "Test", "Admin", _factory.SchoolId))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/v1/admin/users",
            new CreateInitialLeadSchoolAdminRequest("admin@example.test", "test-password-123", "Test", "Admin", Guid.NewGuid()))).StatusCode);
        using var scope = _factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>().AuditLogs.ToListAsync());
    }

    [Fact]
    public async Task PasswordAndSessionRoutesUseTheCurrentSingleRefreshSession()
    {
        var (userId, token) = _factory.AddUser(UserRole.Student);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var user = await db.Users.SingleAsync(x => x.Id == userId);
            user.PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher<AppUser>>()
                .HashPassword(user, "OldPassword1!");
            user.RefreshTokenHash = scope.ServiceProvider.GetRequiredService<ITokenService>().HashRefreshToken("refresh-token");
            user.RefreshTokenExpiresAt = DateTimeOffset.UtcNow.AddDays(1);
            db.UserActivities.Add(new CampusUpdate.Domain.Notifications.UserActivity
            {
                UserId = userId,
                InstitutionId = _factory.SchoolId,
                ActivityType = "login",
                OccurredAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var sessions = await _client.GetFromJsonAsync<AuthSessionResponse[]>("/api/v1/auth/sessions", JsonOptions);
        var session = Assert.Single(sessions!);
        Assert.True(session.IsCurrent);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/v1/auth/change-password",
            new ChangePasswordRequest("wrong", "NewPassword1!"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.PostAsJsonAsync("/api/v1/auth/change-password",
            new ChangePasswordRequest("OldPassword1!", "NewPassword1!"))).StatusCode);

        using var verifyScope = _factory.Services.CreateScope();
        var updatedUser = await verifyScope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>().Users
            .SingleAsync(x => x.Id == userId);
        Assert.Null(updatedUser.RefreshTokenHash);
        Assert.Equal(PasswordVerificationResult.Success,
            verifyScope.ServiceProvider.GetRequiredService<IPasswordHasher<AppUser>>()
                .VerifyHashedPassword(updatedUser, updatedUser.PasswordHash, "NewPassword1!"));
    }

    [Fact]
    public async Task PasswordResetUsesGenericResponseAndConsumesCodeOnce()
    {
        var (userId, _) = _factory.AddUser(UserRole.Student);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var user = await db.Users.SingleAsync(x => x.Id == userId);
            user.PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher<AppUser>>()
                .HashPassword(user, "OldPassword1!");
            user.RefreshTokenHash = scope.ServiceProvider.GetRequiredService<ITokenService>().HashRefreshToken("old-refresh-token");
            user.RefreshTokenExpiresAt = DateTimeOffset.UtcNow.AddDays(1);
            await db.SaveChangesAsync();
        }

        var userEmail = await GetEmail(userId);
        var knownAccount = await _client.PostAsJsonAsync("/api/v1/auth/forgot-password", new ForgotPasswordRequest(userEmail));
        var unknownAccount = await _client.PostAsJsonAsync("/api/v1/auth/forgot-password", new ForgotPasswordRequest("unknown@example.test"));
        Assert.Equal(HttpStatusCode.OK, knownAccount.StatusCode);
        Assert.Equal(HttpStatusCode.OK, unknownAccount.StatusCode);
        Assert.Equal(await knownAccount.Content.ReadAsStringAsync(), await unknownAccount.Content.ReadAsStringAsync());
        var code = Assert.IsType<string>(_factory.EmailSender.LastPasswordResetCode);
        Assert.Matches("^[0-9]{8}$", code);
        Assert.Equal(1, _factory.EmailSender.PasswordResetSendCount);

        var wrongCode = code == "00000000" ? "11111111" : "00000000";
        var invalid = await _client.PostAsJsonAsync("/api/v1/auth/reset-password",
            new ResetPasswordRequest(userEmail, wrongCode, "NewPassword2!"));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var reset = await _client.PostAsJsonAsync("/api/v1/auth/reset-password",
            new ResetPasswordRequest(userEmail, code, "NewPassword2!"));
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        var reusedCode = await _client.PostAsJsonAsync("/api/v1/auth/reset-password",
            new ResetPasswordRequest(userEmail, code, "AnotherPassword3!"));
        Assert.Equal(HttpStatusCode.BadRequest, reusedCode.StatusCode);

        using var verifyScope = _factory.Services.CreateScope();
        var resetUser = await verifyScope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>().Users
            .SingleAsync(x => x.Id == userId);
        Assert.Null(resetUser.RefreshTokenHash);
        Assert.Null(resetUser.PasswordResetCodeHash);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest(userEmail, "OldPassword1!"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest(userEmail, "NewPassword2!"))).StatusCode);

        async Task<string> GetEmail(Guid id)
        {
            using var scope = _factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>().Users
                .Where(x => x.Id == id).Select(x => x.Email).SingleAsync();
        }
    }

    [Fact]
    public async Task PasswordResetCodeExpiresAndStopsAfterFiveWrongAttempts()
    {
        var (userId, _) = _factory.AddUser(UserRole.Student);
        var email = await GetEmail(userId);
        await _client.PostAsJsonAsync("/api/v1/auth/forgot-password", new ForgotPasswordRequest(email));
        var code = _factory.EmailSender.LastPasswordResetCode!;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var user = await db.Users.SingleAsync(x => x.Id == userId);
            user.PasswordResetCodeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
            user.PasswordResetExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/v1/auth/reset-password",
            new ResetPasswordRequest(email, code, "NewPassword2!"))).StatusCode);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var user = await db.Users.SingleAsync(x => x.Id == userId);
            user.PasswordResetExpiresAt = DateTimeOffset.UtcNow.AddMinutes(15);
            user.PasswordResetAttempts = 0;
            await db.SaveChangesAsync();
        }
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var wrongCode = (attempt + 1).ToString("D8");
            if (wrongCode == code)
                wrongCode = ((int.Parse(code) + 1) % 100_000_000).ToString("D8");
            Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/v1/auth/reset-password",
                new ResetPasswordRequest(email, wrongCode, "NewPassword2!"))).StatusCode);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/v1/auth/reset-password",
            new ResetPasswordRequest(email, code, "NewPassword2!"))).StatusCode);

        async Task<string> GetEmail(Guid id)
        {
            using var scope = _factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>().Users
                .Where(x => x.Id == id).Select(x => x.Email).SingleAsync();
        }
    }

    [Fact]
    public async Task SuperAdminCannotBeCreatedOrModifiedThroughRoleUpdates()
    {
        var id = Login(UserRole.SuperAdmin);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PatchAsJsonAsync($"/api/v1/admin/users/{id}",
            new UpdateAdminUserRequest(UserRole.Student, false))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PutAsJsonAsync($"/api/v1/admin/users/{id}",
            new ReplaceAdminUserRequest("admin@example.test", "Admin", "Account",
                _factory.SchoolId, UserRole.Student, false))).StatusCode);
        var (studentId, _) = _factory.AddUser(UserRole.Student);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PatchAsJsonAsync($"/api/v1/admin/users/{studentId}",
            new UpdateAdminUserRequest(UserRole.SuperAdmin, true))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync($"/api/v1/admin/users/{studentId}",
            new ReplaceAdminUserRequest("student@example.test", "Student", "Account",
                _factory.SchoolId, UserRole.SuperAdmin, true))).StatusCode);
    }

    [Fact]
    public async Task SuperAdminCanReplaceEditableUserFieldsAndInstitution()
    {
        var (userId, _) = _factory.AddUser(UserRole.Student);
        Login(UserRole.SuperAdmin);
        var request = new ReplaceAdminUserRequest(
            "  UPDATED@example.test  ", "  Ada  ", "  Okafor  ",
            _factory.OtherSchoolId, UserRole.Staff, true);

        var response = await _client.PutAsJsonAsync($"/api/v1/admin/users/{userId}", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<AdminUserResponse>(JsonOptions);
        Assert.NotNull(updated);
        Assert.Equal("updated@example.test", updated.Email);
        Assert.Equal("Ada", updated.FirstName);
        Assert.Equal("Okafor", updated.LastName);
        Assert.Equal(_factory.OtherSchoolId, updated.InstitutionId);
        Assert.Equal(UserRole.Staff, updated.Role);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        var user = await db.Users.SingleAsync(x => x.Id == userId);
        Assert.Equal("updated@example.test", user.Email);
        Assert.Equal(_factory.OtherSchoolId, user.InstitutionId);
        Assert.Contains(await db.AuditLogs.ToListAsync(), x => x.Action == "UserAccessUpdated" && x.TargetId == userId);
    }

    [Fact]
    public async Task ReplaceUserRejectsDuplicateLeadAndInvalidatesOldInstitutionToken()
    {
        var (userId, oldToken) = _factory.AddUser(UserRole.Student);
        Login(UserRole.SuperAdmin);
        var url = $"/api/v1/admin/users/{userId}";

        Assert.Equal(HttpStatusCode.Conflict, (await _client.PutAsJsonAsync(url,
            new ReplaceAdminUserRequest("author@example.test", "Student", "One",
                _factory.SchoolId, UserRole.Student, true))).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync(url,
            new ReplaceAdminUserRequest("student@example.test", "Student", "One",
                _factory.OtherSchoolId, UserRole.LeadSchoolAdmin, true))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync(url,
            new ReplaceAdminUserRequest("student@example.test", "Student", "One",
                Guid.NewGuid(), UserRole.Student, true))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.PutAsJsonAsync(url,
            new ReplaceAdminUserRequest("student@example.test", "Student", "One",
                _factory.OtherSchoolId, UserRole.Student, true))).StatusCode);

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", oldToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/auth/profile")).StatusCode);
    }

    [Fact]
    public async Task SuperAdminCanListContentWithFiltersAndPagination()
    {
        Login(UserRole.SuperAdmin);
        var (viewerId, _) = _factory.AddUser(UserRole.Student);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            db.ContentViews.Add(new CampusUpdate.Domain.Notifications.ContentView
            {
                UserId = viewerId,
                ContentItemId = _factory.PendingEventId,
                InstitutionId = _factory.SchoolId
            });
            await db.SaveChangesAsync();
        }

        var response = await _client.GetAsync("/api/v1/admin/content?status=PendingApproval&page=1&pageSize=1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var firstPage = await response.Content.ReadFromJsonAsync<AdminModerationContentPageResponse>(JsonOptions);
        Assert.NotNull(firstPage);
        Assert.Equal(1, firstPage.Page);
        Assert.Equal(1, firstPage.PageSize);
        Assert.Equal(3, firstPage.TotalCount);
        Assert.Single(firstPage.Items);
        Assert.Equal(ContentStatus.PendingApproval, firstPage.Items.Single().Status);

        var filteredResponse = await _client.GetAsync($"/api/v1/admin/content?status=PendingApproval&institutionId={_factory.SchoolId}&type=Event");
        var filtered = await filteredResponse.Content.ReadFromJsonAsync<AdminModerationContentPageResponse>(JsonOptions);
        Assert.Equal(HttpStatusCode.OK, filteredResponse.StatusCode);
        Assert.NotNull(filtered);
        var eventItem = Assert.Single(filtered.Items);
        Assert.Equal(_factory.PendingEventId, eventItem.Id);
        Assert.Equal("Main auditorium", eventItem.EventLocation);
        Assert.Equal(ContentType.Event, eventItem.Type);
        Assert.Equal(1, eventItem.UniqueReachCount);
        Assert.Equal(1, eventItem.Views);
        Assert.Equal(1, eventItem.ReachCount);

        var searchResponse = await _client.GetAsync($"/api/v1/admin/content?status=PendingApproval&institutionId={_factory.SchoolId}&search=Pending%20summary");
        var search = await searchResponse.Content.ReadFromJsonAsync<AdminModerationContentPageResponse>(JsonOptions);
        Assert.Equal(HttpStatusCode.OK, searchResponse.StatusCode);
        Assert.Equal(_factory.PendingApprovalId, Assert.Single(search!.Items).Id);
    }

    [Theory]
    [InlineData(UserRole.Student)]
    [InlineData(UserRole.Staff)]
    public async Task NonAdministratorsCannotListManagedContent(UserRole role)
    {
        Login(role);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync("/api/v1/admin/content")).StatusCode);
    }

    [Fact]
    public async Task LeadAdminMonitoringIsInstitutionScopedAndIncludesStatusFilters()
    {
        Login(UserRole.LeadSchoolAdmin);
        var response = await _client.GetAsync("/api/v1/admin/content");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<AdminModerationContentPageResponse>(JsonOptions);
        Assert.NotNull(page);
        Assert.True(page.TotalCount > 0);
        Assert.All(page.Items, item => Assert.All(item.Audiences, audience => Assert.Equal(_factory.SchoolId, audience.InstitutionId)));

        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync($"/api/v1/admin/content?institutionId={_factory.OtherSchoolId}")).StatusCode);
        var pending = await _client.GetFromJsonAsync<AdminModerationContentPageResponse>(
            "/api/v1/admin/content?status=PendingApproval", JsonOptions);
        Assert.NotNull(pending);
        Assert.All(pending.Items, item => Assert.Equal(ContentStatus.PendingApproval, item.Status));
        Assert.DoesNotContain(pending.Items, item => item.Id == _factory.ForeignPendingApprovalId);
    }

    [Fact]
    public async Task CalendarReadsStayWithinTheUsersSchool()
    {
        Login(UserRole.SuperAdmin);
        Assert.Equal(HttpStatusCode.Created, (await _client.PostAsJsonAsync("/api/v1/calendar/json",
            new CreateAcademicCalendarRequest(_factory.OtherSchoolId, "Foreign calendar", "2026/2027",
                "https://example.com/calendar.png", DateTimeOffset.UtcNow))).StatusCode);
        Login(UserRole.Student);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/v1/calendar/latest")).StatusCode);
    }

    [Fact]
    public async Task CalendarCanBeCreatedAndPublishedWithoutAnImage()
    {
        Login(UserRole.SuperAdmin);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(_factory.SchoolId.ToString()), "institutionId");
        form.Add(new StringContent("2026/2027 calendar"), "title");
        form.Add(new StringContent("2026/2027"), "academicSession");
        var createdResponse = await _client.PostAsync("/api/v1/calendar", form);
        Assert.Equal(HttpStatusCode.Created, createdResponse.StatusCode);
        var created = await createdResponse.Content.ReadFromJsonAsync<AcademicCalendarResponse>(JsonOptions);
        Assert.NotNull(created);
        Assert.Equal(string.Empty, created.ImageUrl);

        var publishedResponse = await _client.PostAsync($"/api/v1/calendar/{created.Id}/publish", null);
        Assert.Equal(HttpStatusCode.OK, publishedResponse.StatusCode);
        var published = await publishedResponse.Content.ReadFromJsonAsync<AcademicCalendarResponse>(JsonOptions);
        Assert.Equal(string.Empty, published!.ImageUrl);
    }

    [Theory]
    [InlineData(UserRole.Student)]
    [InlineData(UserRole.Staff)]
    [InlineData(UserRole.LeadSchoolAdmin)]
    public async Task NonSuperAdminsCannotOnboardSchoolsOrAdmins(UserRole role)
    {
        Login(role);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync("/api/v1/admin/schools",
            new CreateSchoolRequest("Example", "example", "Osun"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync("/api/v1/admin/users",
            new CreateInitialLeadSchoolAdminRequest("admin@example.test", "test-password-123", "Test", "Admin", _factory.SchoolId))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/v1/admin/schools")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/v1/admin/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/v1/admin/audit")).StatusCode);
    }

    [Theory]
    [InlineData(UserRole.Student)]
    [InlineData(UserRole.Staff)]
    public async Task ReadersCannotCreateContentOrReadDrafts(UserRole role)
    {
        Login(role);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync("/api/v1/content/json", Content(_factory.SchoolId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v1/content/{_factory.DraftId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"/api/v1/content/{_factory.PublishedId}")).StatusCode);
    }

    [Fact]
    public async Task LeadSchoolAdminCannotReadForeignDraftOrWriteToForeignSchool()
    {
        Login(UserRole.LeadSchoolAdmin);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v1/content/{_factory.DraftId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync("/api/v1/content/json", Content(_factory.OtherSchoolId))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync("/api/v1/calendar/json",
            new CreateAcademicCalendarRequest(_factory.OtherSchoolId, "Calendar", "2026/2027", "https://example.com/calendar.png", DateTimeOffset.UtcNow))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await _client.PostAsJsonAsync("/api/v1/content/json", Content(_factory.SchoolId))).StatusCode);
    }

    [Fact]
    public async Task LeadSchoolAdminContentListIncludesOwnUnpublishedItemsAndResponseDetails()
    {
        Login(UserRole.LeadSchoolAdmin);
        var startsAt = DateTimeOffset.UtcNow.AddDays(3);
        var endsAt = startsAt.AddHours(2);
        var eventRequest = new CreateContentRequest("Campus event", "Event details", "Event summary", ContentType.Event,
            UrgencyLevel.Normal, SourceType.Official, "Osun State University", startsAt, endsAt, "Main hall",
            "https://example.test/register", null, null,
            [new AudienceRequest(_factory.SchoolId, null, null, null, null)], "Events");
        var createdResponse = await _client.PostAsJsonAsync("/api/v1/content/json", eventRequest);
        Assert.Equal(HttpStatusCode.Created, createdResponse.StatusCode);
        var created = await createdResponse.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.NotNull(created);
        Assert.NotNull(created.CreatedAt);
        Assert.NotNull(created.UpdatedAt);
        Assert.Equal(startsAt, created.EventStartsAt);
        Assert.Equal(endsAt, created.EventEndsAt);
        Assert.Equal("Main hall", created.EventLocation);
        Assert.Equal("https://example.test/register", created.RegistrationUrl);

        var allItems = await _client.GetFromJsonAsync<ContentResponse[]>("/api/v1/content", JsonOptions);
        Assert.Contains(allItems!, x => x.Id == created.Id && x.Status == ContentStatus.Draft);
        Assert.Contains(allItems!, x => x.Id == _factory.PendingApprovalId);
        Assert.DoesNotContain(allItems!, x => x.Id == _factory.ForeignPendingApprovalId);

        var drafts = await _client.GetFromJsonAsync<ContentResponse[]>("/api/v1/content?status=Draft", JsonOptions);
        Assert.Contains(drafts!, x => x.Id == created.Id);
        Assert.DoesNotContain(drafts!, x => x.Status != ContentStatus.Draft);
    }

    [Fact]
    public async Task LeadSchoolAdminCanUpdateDraftWithoutReplacingItsExistingAudienceRow()
    {
        Login(UserRole.LeadSchoolAdmin);
        var create = await _client.PostAsJsonAsync("/api/v1/content/json", Content(_factory.SchoolId));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.NotNull(created);

        Guid originalAudienceId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            originalAudienceId = await db.ContentAudiences.Where(x => x.ContentItemId == created.Id)
                .Select(x => x.Id).SingleAsync();
        }

        var update = new UpdateContentRequest(
            "Updated news", "Updated body", "Updated summary", UrgencyLevel.Important, "School",
            null, null, null, null, null, null,
            [new AudienceRequest(_factory.SchoolId, null, null, null, null, TargetAudience.Students)], "Academics");
        var response = await _client.PutAsJsonAsync($"/api/v1/content/{created.Id}", update);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        var audience = await verifyDb.ContentAudiences.SingleAsync(x => x.ContentItemId == created.Id);
        Assert.Equal(originalAudienceId, audience.Id);
        Assert.Equal(TargetAudience.Students, audience.TargetAudience);
    }

    [Fact]
    public async Task LeadSchoolAdminCannotReassignTheirInstitution()
    {
        Login(UserRole.LeadSchoolAdmin);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PutAsJsonAsync("/api/v1/auth/academic-settings",
            Settings(_factory.OtherSchoolId))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync("/api/v1/content/json", Content(_factory.OtherSchoolId))).StatusCode);
    }

    [Fact]
    public async Task AudienceCannotReferenceAnotherSchoolsFaculty()
    {
        Login(UserRole.LeadSchoolAdmin);
        var request = Content(_factory.SchoolId) with
        {
            Audiences = [new AudienceRequest(_factory.SchoolId, _factory.ForeignFacultyId, null, null, null)]
        };
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/v1/content/json", request)).StatusCode);
    }

    [Fact]
    public async Task AllCampusPreferenceDoesNotBypassTargetedAudiences()
    {
        Login(UserRole.Student);
        var personalized = await _client.GetFromJsonAsync<ContentResponse[]>("/api/v1/feed", JsonOptions);
        Assert.DoesNotContain(personalized!, x => x.Id == _factory.TargetedId);
        Assert.Equal(HttpStatusCode.OK, (await _client.PutAsJsonAsync("/api/v1/auth/academic-settings",
            Settings(_factory.SchoolId) with { AllCampusFeed = true })).StatusCode);
        var campus = await _client.GetFromJsonAsync<ContentResponse[]>("/api/v1/feed", JsonOptions);
        Assert.DoesNotContain(campus!, x => x.Id == _factory.TargetedId);
        Assert.DoesNotContain(campus!, x => x.Id == _factory.DraftId);
        Assert.DoesNotContain(campus!, x => x.Id == _factory.ForeignPublishedId);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v1/content/{_factory.TargetedId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v1/content/{_factory.DraftId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v1/content/{_factory.ForeignPublishedId}")).StatusCode);
    }

    [Fact]
    public async Task RegistrationLoginAndRefreshRotationWorkThroughHttp()
    {
        var registration = new RegisterRequest("student-new@example.test", "test-password-123", "Test", "Student", UserRole.Student,
            _factory.SchoolId, null, null, null, null, null);
        var registered = await _client.PostAsJsonAsync("/api/v1/auth/register", registration);
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsJsonAsync("/api/v1/auth/register", registration)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest(registration.Email, "wrong-password"))).StatusCode);
        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(registration.Email, registration.Password));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var tokens = await login.Content.ReadFromJsonAsync<AuthResponse>();
        var refresh = await _client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(tokens!.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(tokens.RefreshToken))).StatusCode);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        var profile = await _client.GetFromJsonAsync<UserProfileResponse>("/api/v1/auth/profile", JsonOptions);
        Assert.Equal(registration.Email, profile!.Email);
        Assert.False(profile.AllCampusFeed);
        Assert.Null(profile.ProfileImageUrl);
    }

    [Theory]
    [InlineData(UserRole.Student)]
    [InlineData(UserRole.Staff)]
    public async Task StudentOrStaffCanUploadAndRemoveTheirProfilePhoto(UserRole role)
    {
        var userId = Login(role);
        using var image = new ImageMagick.MagickImage(ImageMagick.MagickColors.CornflowerBlue, 64, 64);
        var png = image.ToByteArray(ImageMagick.MagickFormat.Png);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(png);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "profile.png");

        var upload = await _client.PostAsync("/api/v1/auth/profile/photo", form);
        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        var profile = await upload.Content.ReadFromJsonAsync<UserProfileResponse>(JsonOptions);
        Assert.Contains("signed=test", profile!.ProfileImageUrl);

        string objectKey;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var user = await db.Users.SingleAsync(x => x.Id == userId);
            objectKey = user.ProfileImageKey!;
            Assert.StartsWith($"profile-images/{_factory.SchoolId:N}/{userId:N}/", objectKey);
            var storage = (TestMediaStorage)scope.ServiceProvider.GetRequiredService<CampusUpdate.Infrastructure.Media.IMediaStorage>();
            using var stored = new ImageMagick.MagickImage(storage.Files[objectKey]);
            Assert.Equal(ImageMagick.MagickFormat.WebP, stored.Format);
        }

        using var replacementForm = new MultipartFormDataContent();
        var replacementFile = new ByteArrayContent(png);
        replacementFile.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        replacementForm.Add(replacementFile, "file", "replacement.png");
        var replacement = await _client.PostAsync("/api/v1/auth/profile/photo", replacementForm);
        Assert.Equal(HttpStatusCode.OK, replacement.StatusCode);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            objectKey = (await db.Users.SingleAsync(x => x.Id == userId)).ProfileImageKey!;
            Assert.StartsWith($"profile-images/{_factory.SchoolId:N}/{userId:N}/", objectKey);
            var storage = (TestMediaStorage)scope.ServiceProvider.GetRequiredService<CampusUpdate.Infrastructure.Media.IMediaStorage>();
            Assert.Single(storage.Files);
            Assert.Contains(objectKey, storage.Files.Keys);
        }

        var delete = await _client.DeleteAsync("/api/v1/auth/profile/photo");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        var updatedProfile = await _client.GetFromJsonAsync<UserProfileResponse>("/api/v1/auth/profile", JsonOptions);
        Assert.Null(updatedProfile!.ProfileImageUrl);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            Assert.Null((await db.Users.SingleAsync(x => x.Id == userId)).ProfileImageKey);
            var storage = (TestMediaStorage)scope.ServiceProvider.GetRequiredService<CampusUpdate.Infrastructure.Media.IMediaStorage>();
            Assert.DoesNotContain(objectKey, storage.Files.Keys);
        }
    }

    [Fact]
    public async Task ProfilePhotoUploadRejectsNonImageContent()
    {
        Login(UserRole.Student);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent("not an image"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "profile.png");

        var response = await _client.PostAsync("/api/v1/auth/profile/photo", form);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var scope = _factory.Services.CreateScope();
        var storage = (TestMediaStorage)scope.ServiceProvider.GetRequiredService<CampusUpdate.Infrastructure.Media.IMediaStorage>();
        Assert.Empty(storage.Files);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DisabledUsersOrChangedRolesInvalidateExistingAccessTokens(bool disable)
    {
        var id = Login(UserRole.LeadSchoolAdmin);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        var user = await db.Users.SingleAsync(x => x.Id == id);
        if (disable) user.IsActive = false;
        else user.Role = UserRole.Student;
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/feed")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync("/api/v1/content/json", Content(_factory.SchoolId))).StatusCode);
    }

    [Fact]
    public async Task SuperAdminOnboardingAndAccessUpdatesAreAuditedWithoutPasswords()
    {
        var actorId = Login(UserRole.SuperAdmin);
        var schoolResponse = await _client.PostAsJsonAsync("/api/v1/admin/schools", new CreateSchoolRequest("New School", "new-school", "Osun"));
        Assert.Equal(HttpStatusCode.Created, schoolResponse.StatusCode);
        var school = await schoolResponse.Content.ReadFromJsonAsync<AdminSchoolResponse>();
        var adminResponse = await _client.PostAsJsonAsync("/api/v1/admin/users",
            new CreateInitialLeadSchoolAdminRequest("new-admin@example.test", "test-password-123", "School", "Admin", school!.Id));
        Assert.Equal(HttpStatusCode.Created, adminResponse.StatusCode);
        var admin = await adminResponse.Content.ReadFromJsonAsync<AdminUserResponse>(JsonOptions);
        Assert.Equal(UserRole.LeadSchoolAdmin, admin!.Role);
        Assert.Equal(school.Id, admin.InstitutionId);
        Assert.Equal(1, _factory.EmailSender.LeadAdminSetupSendCount);
        Assert.NotNull(_factory.EmailSender.LastLeadAdminSetupCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.PostAsJsonAsync("/api/v1/auth/reset-password",
            new ResetPasswordRequest(admin.Email, _factory.EmailSender.LastLeadAdminSetupCode!, "new-password-123"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PatchAsJsonAsync($"/api/v1/admin/users/{admin.Id}",
            new UpdateAdminUserRequest(UserRole.Staff, false))).StatusCode);
        using var scope = _factory.Services.CreateScope();
        var logs = await scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>().AuditLogs.ToListAsync();
        Assert.Equal(2, logs.Count);
        Assert.All(logs, log =>
        {
            Assert.Equal(actorId, log.ActorId);
            Assert.DoesNotContain("test-password", log.Details);
        });
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"/api/v1/content/{_factory.DraftId}")).StatusCode);
    }

    [Fact]
    public async Task SuperAdminCanReadAndUpdatePlatformSettings()
    {
        Login(UserRole.SuperAdmin);
        var defaults = await _client.GetFromJsonAsync<AdminPlatformSettingsResponse>("/api/v1/admin/platform-settings", JsonOptions);
        Assert.NotNull(defaults);
        Assert.Equal("Campus Update", defaults.PlatformName);

        var request = new AdminPlatformSettingsRequest("Campus Update", "support@campus.test", "+2348000000000",
            true, 2500m, 30, true);
        var update = await _client.PutAsJsonAsync("/api/v1/admin/platform-settings", request);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var saved = await update.Content.ReadFromJsonAsync<AdminPlatformSettingsResponse>(JsonOptions);
        Assert.NotNull(saved);
        Assert.Equal("support@campus.test", saved.SupportEmail);
        Assert.True(saved.MaintenanceMode);
        Assert.Equal(2500m, saved.ListingFee);
        Assert.Equal(30, saved.InvoiceDays);
        Assert.True(saved.HoldEventsUntilPayment);

        var persisted = await _client.GetFromJsonAsync<AdminPlatformSettingsResponse>("/api/v1/admin/platform-settings", JsonOptions);
        Assert.Equal(saved, persisted);
        Login(UserRole.Student);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/v1/admin/platform-settings")).StatusCode);
    }

    [Fact]
    public async Task SchoolAndSuperAdminsCanManageTheirOwnNotificationPreferences()
    {
        Login(UserRole.SuperAdmin);
        var initial = await _client.GetFromJsonAsync<NotificationPreferencesResponse>("/api/v1/auth/notification-preferences", JsonOptions);
        Assert.NotNull(initial);
        Assert.Equal(NotificationSummaryCadence.Immediate, initial.SummaryCadence);
        Assert.Equal(HttpStatusCode.OK,
            (await _client.GetAsync("/api/v1/auth/notification-preference")).StatusCode);

        var request = new NotificationPreferencesRequest(false, true, NotificationSummaryCadence.Weekly);
        var response = await _client.PutAsJsonAsync("/api/v1/auth/notification-preferences", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = await response.Content.ReadFromJsonAsync<NotificationPreferencesResponse>(JsonOptions);
        Assert.Equal(request.EmailNotificationsEnabled, saved!.EmailNotificationsEnabled);
        Assert.Equal(request.SummaryCadence, saved.SummaryCadence);

        Login(UserRole.LeadSchoolAdmin);
        var schoolAdminInitial = await _client.GetFromJsonAsync<NotificationPreferencesResponse>(
            "/api/v1/auth/notification-preference", JsonOptions);
        Assert.NotNull(schoolAdminInitial);
        var schoolAdminRequest = new NotificationPreferencesRequest(true, false, NotificationSummaryCadence.Daily);
        var schoolAdminUpdate = await _client.PutAsJsonAsync(
            "/api/v1/auth/notification-preference", schoolAdminRequest);
        Assert.Equal(HttpStatusCode.OK, schoolAdminUpdate.StatusCode);
        var schoolAdminSaved = await schoolAdminUpdate.Content.ReadFromJsonAsync<NotificationPreferencesResponse>(JsonOptions);
        Assert.NotNull(schoolAdminSaved);
        Assert.Equal(schoolAdminRequest.EmailNotificationsEnabled, schoolAdminSaved.EmailNotificationsEnabled);
        Assert.Equal(schoolAdminRequest.PushNotificationsEnabled, schoolAdminSaved.PushNotificationsEnabled);
        Assert.Equal(schoolAdminRequest.SummaryCadence, schoolAdminSaved.SummaryCadence);

        Login(UserRole.Student);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync("/api/v1/auth/notification-preferences")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync("/api/v1/auth/notification-preference")).StatusCode);
    }

    [Fact]
    public async Task InstitutionStatsAndDepartmentRoutesReturnScopedData()
    {
        var (studentId, _) = _factory.AddUser(UserRole.Student);
        Guid departmentId;
        Guid foreignDepartmentId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var otherInstitution = await db.Institutions.SingleAsync(x => x.Id == _factory.OtherSchoolId);
            otherInstitution.IsActive = false;
            var faculty = await db.Faculties.FirstAsync(x => x.InstitutionId == _factory.SchoolId);
            var seededDepartment = new CampusUpdate.Domain.Schools.Department
            {
                Name = "Computer Science",
                Code = "CSC",
                InstitutionId = _factory.SchoolId,
                FacultyId = faculty.Id,
                ExpectedStudentCount = 4,
                Programmes = [new CampusUpdate.Domain.Schools.Programme
                {
                    Name = "BSc Computer Science",
                    Code = "BSC-CS",
                    Levels = [new CampusUpdate.Domain.Schools.AcademicLevel { Name = "100L", SortOrder = 100 }]
                }]
            };
            db.Departments.Add(seededDepartment);
            db.Departments.Add(new CampusUpdate.Domain.Schools.Department
            {
                Name = "Electrical Engineering",
                Code = "EE",
                InstitutionId = _factory.SchoolId,
                FacultyId = faculty.Id,
                ExpectedStudentCount = 0
            });
            var registeredStudent = await db.Users.SingleAsync(x => x.Id == studentId);
            registeredStudent.DepartmentId = seededDepartment.Id;
            var registeredStaff = new AppUser
            {
                Email = "registered-staff@example.test",
                PasswordHash = "unused",
                FirstName = "Registered",
                LastName = "Staff",
                Role = UserRole.Staff,
                InstitutionId = _factory.SchoolId,
                DepartmentId = seededDepartment.Id,
                FeedPreference = new FeedPreference()
            };
            db.Users.Add(registeredStaff);
            db.Users.Add(new AppUser
            {
                Email = "deleted-student@example.test",
                PasswordHash = "unused",
                FirstName = "Deleted",
                LastName = "Student",
                Role = UserRole.Student,
                InstitutionId = _factory.SchoolId,
                DepartmentId = seededDepartment.Id,
                IsDeleted = true,
                FeedPreference = new FeedPreference()
            });
            db.UserActivities.AddRange(
                new CampusUpdate.Domain.Notifications.UserActivity
                {
                    UserId = studentId,
                    InstitutionId = _factory.SchoolId,
                    ActivityType = "feed_fetch",
                    OccurredAt = DateTimeOffset.UtcNow.AddDays(-2)
                },
                new CampusUpdate.Domain.Notifications.UserActivity
                {
                    UserId = registeredStaff.Id,
                    InstitutionId = _factory.SchoolId,
                    ActivityType = "login",
                    OccurredAt = DateTimeOffset.UtcNow.AddDays(-1)
                });
            var foreignFaculty = await db.Faculties.SingleAsync(x => x.Id == _factory.ForeignFacultyId);
            var foreignDepartment = new CampusUpdate.Domain.Schools.Department
            {
                Name = "Foreign Department",
                Code = "FD",
                InstitutionId = _factory.OtherSchoolId,
                FacultyId = foreignFaculty.Id
            };
            db.Departments.Add(foreignDepartment);
            db.ContentViews.Add(new CampusUpdate.Domain.Notifications.ContentView
            {
                UserId = studentId,
                ContentItemId = _factory.PublishedId,
                InstitutionId = _factory.SchoolId
            });
            await db.SaveChangesAsync();
            departmentId = seededDepartment.Id;
            foreignDepartmentId = foreignDepartment.Id;
        }

        Login(UserRole.SuperAdmin);
        var stats = await _client.GetFromJsonAsync<InstitutionStatsResponse>("/api/v1/institution/stats", JsonOptions);
        Assert.NotNull(stats);
        Assert.Equal(2, stats.TotalInstitutions);
        Assert.Equal(1, stats.ActiveInstitutions);
        Assert.Equal(1, stats.PendingVerificationInstitutions);
        Assert.Equal(1, stats.StudentsReached);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.GetAsync("/api/v1/institution/stats/registrations-by-department")).StatusCode);
        var departmentStats = await _client.GetFromJsonAsync<DepartmentRegistrationStatsResponse[]>(
            $"/api/v1/institution/stats/registrations-by-department?institutionId={_factory.SchoolId}", JsonOptions);
        var departmentStat = Assert.Single(departmentStats!, x => x.DepartmentId == departmentId);
        Assert.Equal(1, departmentStat.StudentRegistrations);
        Assert.Equal(1, departmentStat.StaffRegistrations);
        Assert.Equal(2, departmentStat.TotalRegistrations);
        Assert.Equal(4, departmentStat.ExpectedStudentCount);
        Assert.Equal(25m, departmentStat.CoveragePercentage);
        var zeroEstimateDepartment = Assert.Single(departmentStats!, x => x.DepartmentName == "Electrical Engineering");
        Assert.Equal(0, zeroEstimateDepartment.StudentRegistrations);
        Assert.Equal(0, zeroEstimateDepartment.ExpectedStudentCount);
        Assert.Null(zeroEstimateDepartment.CoveragePercentage);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.GetAsync("/api/v1/institution/stats/weekly-active-students")).StatusCode);
        var weeklyStats = await _client.GetFromJsonAsync<WeeklyActiveStudentsResponse>(
            $"/api/v1/institution/stats/weekly-active-students?institutionId={_factory.SchoolId}", JsonOptions);
        Assert.NotNull(weeklyStats);
        Assert.Equal(1, weeklyStats.ActiveStudentCount);
        var institutions = await _client.GetFromJsonAsync<InstitutionAdminResponse[]>(
            "/api/v1/institutions", JsonOptions);
        Assert.NotNull(institutions);
        Assert.Equal(2, institutions.Length);
        var otherInstitutionDetail = await _client.GetFromJsonAsync<InstitutionAdminResponse>(
            $"/api/v1/institutions/{_factory.OtherSchoolId}", JsonOptions);
        Assert.NotNull(otherInstitutionDetail);
        Assert.Equal(_factory.OtherSchoolId, otherInstitutionDetail.Id);

        var departments = await _client.GetFromJsonAsync<DepartmentAdminResponse[]>(
            $"/api/v1/departments?institutionId={_factory.SchoolId}", JsonOptions);
        Assert.Equal(2, departments!.Length);
        var department = Assert.Single(departments, x => x.Id == departmentId);
        Assert.Equal(departmentId, department.Id);
        Assert.Equal("Computer Science", department.Name);
        Assert.Equal("School A", department.InstitutionName);
        Assert.Equal("BSc Computer Science", Assert.Single(department.Programmes).Name);
        var detail = await _client.GetFromJsonAsync<DepartmentAdminResponse>($"/api/v1/departments/{departmentId}", JsonOptions);
        Assert.Equal(departmentId, detail!.Id);

        Login(UserRole.LeadSchoolAdmin);
        var schoolInstitutions = await _client.GetFromJsonAsync<InstitutionAdminResponse[]>(
            "/api/v1/institutions", JsonOptions);
        var schoolInstitution = Assert.Single(schoolInstitutions!);
        Assert.Equal(_factory.SchoolId, schoolInstitution.Id);
        Assert.Equal("School A", schoolInstitution.Name);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync($"/api/v1/institutions?institutionId={_factory.OtherSchoolId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _client.GetAsync($"/api/v1/institutions/{_factory.OtherSchoolId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await _client.GetAsync($"/api/v1/institutions/{_factory.SchoolId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"/api/v1/departments?institutionId={_factory.SchoolId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync($"/api/v1/departments?institutionId={_factory.OtherSchoolId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _client.GetAsync($"/api/v1/departments/{foreignDepartmentId}")).StatusCode);

        var schoolAdminStats = await _client.GetFromJsonAsync<InstitutionStatsResponse>(
            "/api/v1/institution/stats", JsonOptions);
        Assert.NotNull(schoolAdminStats);
        Assert.Equal(1, schoolAdminStats.TotalInstitutions);
        Assert.Equal(1, schoolAdminStats.ActiveInstitutions);
        Assert.Equal(0, schoolAdminStats.PendingVerificationInstitutions);
        Assert.Equal(1, schoolAdminStats.StudentsReached);
        var scopedDepartmentStats = await _client.GetFromJsonAsync<DepartmentRegistrationStatsResponse[]>(
            "/api/v1/institution/stats/registrations-by-department", JsonOptions);
        Assert.Equal(2, scopedDepartmentStats!.Length);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync($"/api/v1/institution/stats/registrations-by-department?institutionId={_factory.OtherSchoolId}")).StatusCode);
        var scopedWeeklyStats = await _client.GetFromJsonAsync<WeeklyActiveStudentsResponse>(
            "/api/v1/institution/stats/weekly-active-students", JsonOptions);
        Assert.NotNull(scopedWeeklyStats);
        Assert.Equal(1, scopedWeeklyStats.ActiveStudentCount);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync($"/api/v1/institution/stats/weekly-active-students?institutionId={_factory.OtherSchoolId}")).StatusCode);
        var spoofedInstitutionStats = await _client.GetFromJsonAsync<InstitutionStatsResponse>(
            $"/api/v1/institution/stats?institutionId={_factory.OtherSchoolId}", JsonOptions);
        Assert.NotNull(spoofedInstitutionStats);
        Assert.Equal(1, spoofedInstitutionStats.TotalInstitutions);
        Assert.Equal(1, spoofedInstitutionStats.StudentsReached);

        Login(UserRole.Student);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/v1/institutions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/v1/institution/stats")).StatusCode);
    }

    [Fact]
    public async Task AdministrativeRolesCannotSelfRegister()
    {
        var request = new RegisterRequest("attacker@example.test", "password-123", "Test", "User", UserRole.SuperAdmin,
            _factory.SchoolId, null, null, null, null, null);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/v1/auth/register", request)).StatusCode);
    }

    [Fact]
    public async Task StudentAudienceRemainsRestrictedWithAllCampusEnabled()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var audience = await db.ContentAudiences.SingleAsync(a => a.ContentItemId == _factory.PublishedId);
            audience.TargetAudience = TargetAudience.Students;
            await db.SaveChangesAsync();
        }
        Login(UserRole.Staff);
        Assert.Equal(HttpStatusCode.OK, (await _client.PutAsJsonAsync("/api/v1/auth/academic-settings", Settings(_factory.SchoolId))).StatusCode);
        var feed = await _client.GetFromJsonAsync<ContentResponse[]>("/api/v1/feed", JsonOptions);
        Assert.DoesNotContain(feed!, c => c.Id == _factory.PublishedId);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v1/content/{_factory.PublishedId}")).StatusCode);
        Login(UserRole.Student);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"/api/v1/content/{_factory.PublishedId}")).StatusCode);
    }

    [Fact]
    public async Task FeedFetchRecordsActivityAndAnalyticsReportsDau()
    {
        var id = Login(UserRole.Student);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/feed")).StatusCode);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            Assert.True(await db.UserActivities.AnyAsync(a => a.UserId == id && a.ActivityType == "feed_fetch"));
        }
        Login(UserRole.SuperAdmin);
        var response = await _client.GetAsync("/api/v1/admin/analytics");
        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(1, body.RootElement.GetProperty("totals").GetProperty("dau").GetInt32());
        Assert.True(body.RootElement.GetProperty("totals").GetProperty("totalRegisteredUsers").GetInt32() >= 3);
    }

    [Fact]
    public async Task SuperAdminSchoolAndUserListsIncludeCountsStatusAndLastActive()
    {
        var (studentId, _) = _factory.AddUser(UserRole.Student);
        _factory.AddUser(UserRole.Staff);
        var (leadId, _) = _factory.AddUser(UserRole.LeadSchoolAdmin);
        var lastActive = DateTimeOffset.UtcNow.AddMinutes(-5);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            db.UserActivities.Add(new CampusUpdate.Domain.Notifications.UserActivity
            {
                UserId = studentId,
                InstitutionId = _factory.SchoolId,
                ActivityType = "login",
                OccurredAt = lastActive
            });
            db.SaveChanges();
        }

        Login(UserRole.SuperAdmin);
        var schools = await _client.GetFromJsonAsync<AdminSchoolPageResponse>("/api/v1/admin/schools?isActive=true", JsonOptions);
        Assert.NotNull(schools);
        var school = Assert.Single(schools.Items, x => x.Id == _factory.SchoolId);
        Assert.True(school.IsActive);
        Assert.Equal(1, school.StudentCount);
        Assert.Equal(1, school.StaffCount);
        Assert.Equal(1, school.AdminCount);
        Assert.Equal(2, school.LiveContentCount);
        Assert.Equal(1, school.WeeklyActiveCount);
        Assert.Equal(0, school.ViewCount);
        var detail = await _client.GetFromJsonAsync<AdminSchoolDetailResponse>(
            $"/api/v1/admin/schools/{_factory.SchoolId}", JsonOptions);
        Assert.NotNull(detail);
        Assert.Equal(school.StudentCount, detail.StudentCount);
        Assert.Single(detail.Faculties);

        var users = await _client.GetFromJsonAsync<AdminUserPageResponse>(
            $"/api/v1/admin/users?institutionId={_factory.SchoolId}&role=Student", JsonOptions);
        var listedStudent = Assert.Single(users!.Items);
        Assert.Equal(studentId, listedStudent.Id);
        Assert.Equal("School A", listedStudent.InstitutionName);
        Assert.Equal(lastActive, listedStudent.LastActiveAt);

        var leads = await _client.GetFromJsonAsync<AdminUserPageResponse>(
            $"/api/v1/admin/lead-administrators?institutionId={_factory.SchoolId}", JsonOptions);
        Assert.NotNull(leads);
        Assert.Equal(1, leads.TotalCount);
        Assert.Equal(leadId, Assert.Single(leads.Items).Id);
    }

    [Fact]
    public async Task ContentResponsesIncludeUniqueReachAndNotificationOpens()
    {
        var (studentId, token) = _factory.AddUser(UserRole.Student);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            db.ContentViews.Add(new CampusUpdate.Domain.Notifications.ContentView
            {
                UserId = studentId,
                ContentItemId = _factory.PublishedId,
                InstitutionId = _factory.SchoolId
            });
            db.UserNotifications.Add(new CampusUpdate.Domain.Notifications.UserNotification
            {
                UserId = studentId,
                ContentItemId = _factory.PublishedId,
                Title = "News",
                Body = "News",
                OpenedAt = DateTimeOffset.UtcNow
            });
            db.SaveChanges();
        }

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await _client.GetFromJsonAsync<ContentResponse>($"/api/v1/content/{_factory.PublishedId}", JsonOptions);
        Assert.NotNull(response);
        Assert.Equal(1, response.UniqueReachCount);
        Assert.Equal(1, response.NotificationOpenCount);
        Assert.Equal(1, response.Views);
        var feed = await _client.GetFromJsonAsync<ContentResponse[]>("/api/v1/feed", JsonOptions);
        var feedItem = Assert.Single(feed!, x => x.Id == _factory.PublishedId);
        Assert.Equal(1, feedItem.UniqueReachCount);
        Assert.Equal(1, feedItem.NotificationOpenCount);
        Assert.Equal(1, feedItem.Views);
    }

    [Fact]
    public async Task ContentMutationsAreAuditedAndVisibleToSuperAdmin()
    {
        Login(UserRole.LeadSchoolAdmin);
        var created = await _client.PostAsJsonAsync("/api/v1/content/json", Content(_factory.SchoolId));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var content = await created.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.NotNull(content);
        Assert.Equal(HttpStatusCode.OK, (await _client.PatchAsJsonAsync($"/api/v1/content/{content.Id}/status",
            new ChangeContentStatusRequest(ContentStatus.Published))).StatusCode);

        Login(UserRole.SuperAdmin);
        var audit = await _client.GetFromJsonAsync<AdminAuditLogPageResponse>(
            $"/api/v1/admin/audit?targetId={content.Id}", JsonOptions);
        Assert.NotNull(audit);
        Assert.Equal(2, audit.TotalCount);
        Assert.Contains(audit.Items, x => x.Action == "ContentCreated" && x.TargetType == "Content" &&
            x.ActorEmail != null && x.ActorRole == UserRole.LeadSchoolAdmin && x.InstitutionName == "School A" &&
            x.ActionTag == "Access");
        Assert.Contains(audit.Items, x => x.Action == "ContentStatusChanged");
        var searchedAudit = await _client.GetFromJsonAsync<AdminAuditLogPageResponse>(
            $"/api/v1/admin/audit?search=School%20A&administratorId={audit.Items.First().ActorId}&actionTag=Access", JsonOptions);
        Assert.NotNull(searchedAudit);
        Assert.Equal(2, searchedAudit.TotalCount);
    }

    [Fact]
    public async Task DepartmentAdminCanPublishEventOnlyWithinDepartment()
    {
        Login(UserRole.DepartmentAdmin);
        var startsAt = DateTimeOffset.UtcNow.AddDays(3);
        var request = new CreateContentRequest(
            "Computing Faculty Seminar", "Join the faculty seminar.", "A seminar for students.",
            ContentType.Event, UrgencyLevel.Normal, SourceType.Official, "School A",
            startsAt, startsAt.AddHours(2), "Main auditorium", "https://example.test/register",
            null, null, [new AudienceRequest(_factory.SchoolId, _factory.OwnFacultyId, _factory.OwnDepartmentId, null, null, TargetAudience.Students)], "Academic");

        var institutionWide = request with { Audiences = [new AudienceRequest(_factory.SchoolId, null, null, null, null, TargetAudience.Students)] };
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync("/api/v1/content", institutionWide)).StatusCode);

        var invalidEvent = await _client.PostAsJsonAsync("/api/v1/content/json", request with { EventStartsAt = null });
        Assert.Equal(HttpStatusCode.BadRequest, invalidEvent.StatusCode);

        var create = await _client.PostAsJsonAsync("/api/v1/content/json", request);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.NotNull(created);
        Assert.Equal(ContentType.Event, created.Type);
        Assert.Equal(ContentStatus.Published, created.Status);
        Assert.NotNull(created.PublishedAt);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var saved = await db.ContentItems.Include(x => x.Audiences).SingleAsync(x => x.Id == created.Id);
            Assert.Equal(startsAt, saved.EventStartsAt);
            Assert.Equal(startsAt.AddHours(2), saved.EventEndsAt);
            Assert.Equal("Main auditorium", saved.EventLocation);
            Assert.Equal("https://example.test/register", saved.RegistrationUrl);
            Assert.Equal(TargetAudience.Students, Assert.Single(saved.Audiences).TargetAudience);
        }

        Assert.Equal(HttpStatusCode.OK, (await _client.PatchAsJsonAsync($"/api/v1/content/{created.Id}/status",
            new ChangeContentStatusRequest(ContentStatus.Published))).StatusCode);

        var (_, studentToken) = _factory.AddUser(UserRole.Student, _factory.SchoolId);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", studentToken);
        var feed = await _client.GetFromJsonAsync<ContentResponse[]>("/api/v1/feed?type=Event", JsonOptions);
        Assert.DoesNotContain(feed!, x => x.Id == created.Id);
    }

    [Fact]
    public async Task NotificationAcknowledgementsAreOwnedAndIdempotent()
    {
        var id = Login(UserRole.Student);
        var notification = new CampusUpdate.Domain.Notifications.UserNotification { UserId = id, Title = "Notice", Body = "Body" };
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            db.UserNotifications.Add(notification);
            await db.SaveChangesAsync();
        }
        var path = $"/api/v1/notifications/{notification.Id}/ack";
        Assert.Equal(HttpStatusCode.NoContent, (await _client.PostAsJsonAsync(path, new { state = "delivered" })).StatusCode);
        DateTimeOffset? first;
        using (var scope = _factory.Services.CreateScope())
            first = (await scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>().UserNotifications.FindAsync(notification.Id))!.DeliveredAt;
        Assert.Equal(HttpStatusCode.NoContent, (await _client.PostAsJsonAsync(path, new { state = "delivered" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.PostAsJsonAsync(path, new { state = "opened" })).StatusCode);
        using (var scope = _factory.Services.CreateScope())
        {
            var saved = (await scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>().UserNotifications.FindAsync(notification.Id))!;
            Assert.Equal(first, saved.DeliveredAt);
            Assert.NotNull(saved.OpenedAt);
            Assert.True(saved.IsRead);
        }
        Login(UserRole.Student);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync(path, new { state = "opened" })).StatusCode);
    }

    [Fact]
    public async Task CalendarCurrentHasDescriptiveEmptyState()
    {
        Login(UserRole.Student);
        var response = await _client.GetAsync("/api/v1/calendar/current");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("No active academic calendar", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task LeadSchoolAdminCanPublishCalendarDraftDirectly()
    {
        Login(UserRole.LeadSchoolAdmin);
        var draftRequest = new CreateAcademicCalendarRequest(_factory.SchoolId, "2026/2027 Draft", "2026/2027",
            "https://example.com/calendar.png", DateTimeOffset.UtcNow, false, "Draft");
        var create = await _client.PostAsJsonAsync("/api/v1/calendar/json", draftRequest);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var draft = await create.Content.ReadFromJsonAsync<AcademicCalendarResponse>(JsonOptions);
        Assert.NotNull(draft);
        Assert.Equal("Draft", draft.Status);
        Assert.False(draft.IsOfficial);
        Assert.NotNull(draft.CreatedAt);

        var draftsResponse = await _client.GetAsync("/api/v1/calendar/manage?status=Draft");
        Assert.Equal(HttpStatusCode.OK, draftsResponse.StatusCode);
        var drafts = await draftsResponse.Content.ReadFromJsonAsync<AcademicCalendarResponse[]>(JsonOptions);
        Assert.Contains(drafts!, item => item.Id == draft.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/v1/calendar/current")).StatusCode);

        var publishResponse = await _client.PostAsync($"/api/v1/calendar/{draft.Id}/publish", null);
        Assert.Equal(HttpStatusCode.OK, publishResponse.StatusCode);
        var published = await publishResponse.Content.ReadFromJsonAsync<AcademicCalendarResponse>(JsonOptions);
        Assert.Equal("Published", published!.Status);
        Assert.True(published.IsOfficial);

        Login(UserRole.Student);
        var current = await _client.GetFromJsonAsync<AcademicCalendarResponse>("/api/v1/calendar/current", JsonOptions);
        Assert.Equal(draft.Id, current!.Id);
        Assert.Equal("Published", current.Status);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync($"/api/v1/calendar/manage?institutionId={_factory.SchoolId}")).StatusCode);
    }

    [Fact]
    public async Task CalendarUploadCompressesImageAndRemainsDraftUntilPublished()
    {
        Login(UserRole.LeadSchoolAdmin);
        using var image = new ImageMagick.MagickImage(ImageMagick.MagickColors.White, 100, 100);
        var png = image.ToByteArray(ImageMagick.MagickFormat.Png);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(_factory.SchoolId.ToString()), "institutionId");
        form.Add(new StringContent("Academic calendar"), "title");
        form.Add(new StringContent("2026/2027"), "academicSession");
        var file = new ByteArrayContent(png);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "calendar.png");
        var response = await _client.PostAsync("/api/v1/calendar", form);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var draft = await response.Content.ReadFromJsonAsync<AcademicCalendarResponse>(JsonOptions);
        Assert.NotNull(draft);
        Assert.Equal("Draft", draft.Status);
        using (var scope = _factory.Services.CreateScope())
        {
            var storage = (TestMediaStorage)scope.ServiceProvider.GetRequiredService<CampusUpdate.Infrastructure.Media.IMediaStorage>();
            var stored = Assert.Single(storage.Files);
            Assert.EndsWith(".webp", stored.Key);
            using var compressed = new ImageMagick.MagickImage(stored.Value);
            Assert.Equal(ImageMagick.MagickFormat.WebP, compressed.Format);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/v1/calendar/current")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsync($"/api/v1/calendar/{draft.Id}/publish", null)).StatusCode);
        Login(UserRole.Student);
        var calendar = await _client.GetFromJsonAsync<AcademicCalendarResponse>("/api/v1/calendar/current");
        Assert.Equal("Academic calendar", calendar!.Title);
        Assert.Contains("signed=test", calendar.ImageUrl);
    }

    [Fact]
    public async Task LeadSchoolAdminCanUploadImageToOwnCalendarButNotAnotherInstitution()
    {
        Login(UserRole.SuperAdmin);
        var ownCalendarResponse = await _client.PostAsJsonAsync("/api/v1/calendar/json",
            new CreateAcademicCalendarRequest(_factory.SchoolId, "School A calendar", "2026/2027",
                "https://example.com/old.png", DateTimeOffset.UtcNow, false, "Draft"));
        var foreignCalendarResponse = await _client.PostAsJsonAsync("/api/v1/calendar/json",
            new CreateAcademicCalendarRequest(_factory.OtherSchoolId, "School B calendar", "2026/2027",
                "https://example.com/old.png", DateTimeOffset.UtcNow, false, "Draft"));
        var publishedCalendarResponse = await _client.PostAsJsonAsync("/api/v1/calendar/json",
            new CreateAcademicCalendarRequest(_factory.SchoolId, "Published calendar", "2026/2027",
                "https://example.com/published-calendar.webp", DateTimeOffset.UtcNow, false, "Draft"));
        Assert.Equal(HttpStatusCode.Created, ownCalendarResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Created, foreignCalendarResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Created, publishedCalendarResponse.StatusCode);
        var ownCalendar = await ownCalendarResponse.Content.ReadFromJsonAsync<AcademicCalendarResponse>(JsonOptions);
        var foreignCalendar = await foreignCalendarResponse.Content.ReadFromJsonAsync<AcademicCalendarResponse>(JsonOptions);
        var publishedCalendar = await publishedCalendarResponse.Content.ReadFromJsonAsync<AcademicCalendarResponse>(JsonOptions);

        Login(UserRole.LeadSchoolAdmin);
        Assert.Equal(HttpStatusCode.OK,
            (await _client.PostAsync($"/api/v1/calendar/{publishedCalendar!.Id}/publish", null)).StatusCode);

        Login(UserRole.LeadSchoolAdmin);
        using var image = new ImageMagick.MagickImage(ImageMagick.MagickColors.CornflowerBlue, 64, 64);
        var png = image.ToByteArray(ImageMagick.MagickFormat.Png);
        using var ownForm = new MultipartFormDataContent();
        var ownFile = new ByteArrayContent(png);
        ownFile.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        ownForm.Add(ownFile, "file", "calendar.png");
        var upload = await _client.PostAsync($"/api/v1/calendar/{ownCalendar!.Id}/media", ownForm);
        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        var updated = await upload.Content.ReadFromJsonAsync<AcademicCalendarResponse>(JsonOptions);
        Assert.Contains("signed=test", updated!.ImageUrl);
        Assert.Equal("Draft", updated.Status);

        var mediaResponse = await _client.GetFromJsonAsync<CalendarMediaResponse>(
            $"/api/v1/calendar/{ownCalendar.Id}/media", JsonOptions);
        Assert.NotNull(mediaResponse);
        Assert.Equal(ownCalendar.Id, mediaResponse.CalendarId);
        Assert.Contains("signed=test", mediaResponse.DownloadUrl);

        using var foreignForm = new MultipartFormDataContent();
        var foreignFile = new ByteArrayContent(png);
        foreignFile.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        foreignForm.Add(foreignFile, "file", "calendar.png");
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.PostAsync($"/api/v1/calendar/{foreignCalendar!.Id}/media", foreignForm)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync($"/api/v1/calendar/{foreignCalendar.Id}/media")).StatusCode);

        Login(UserRole.Student);
        var publishedMedia = await _client.GetFromJsonAsync<CalendarMediaResponse>(
            $"/api/v1/calendar/{publishedCalendar!.Id}/media", JsonOptions);
        Assert.NotNull(publishedMedia);
        Assert.Equal("https://example.com/published-calendar.webp", publishedMedia.DownloadUrl);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _client.GetAsync($"/api/v1/calendar/{ownCalendar.Id}/media")).StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        var saved = await db.AcademicCalendars.SingleAsync(x => x.Id == ownCalendar.Id);
        Assert.StartsWith($"calendar/{_factory.SchoolId:N}/", saved.ImageUrl);
        var storage = (TestMediaStorage)scope.ServiceProvider.GetRequiredService<CampusUpdate.Infrastructure.Media.IMediaStorage>();
        var stored = Assert.Single(storage.Files);
        using var compressed = new ImageMagick.MagickImage(stored.Value);
        Assert.Equal(ImageMagick.MagickFormat.WebP, compressed.Format);
    }

    [Fact]
    public async Task StudentsCanDownloadVisibleMediaButCannotUpload()
    {
        Login(UserRole.Student);
        var attachment = new ContentAttachment { ContentItemId = _factory.PublishedId, FileName = "image.png", Url = "content/image.png", ContentType = "image/png", SizeBytes = 10 };
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            db.ContentAttachments.Add(attachment);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"/api/v1/media/{attachment.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsync($"/api/v1/media/content/{_factory.PublishedId}", new MultipartFormDataContent())).StatusCode);
    }

    [Fact]
    public async Task AdminCanRemoveOwnInstitutionAttachmentAndCover()
    {
        var own = new ContentAttachment { ContentItemId = _factory.PublishedId, FileName = "own.png", Url = "content/own.png", ContentType = "image/png", SizeBytes = 3 };
        var foreign = new ContentAttachment { ContentItemId = _factory.ForeignPublishedId, FileName = "foreign.png", Url = "content/foreign.png", ContentType = "image/png", SizeBytes = 3 };
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            db.ContentAttachments.AddRange(own, foreign);
            (await db.ContentItems.SingleAsync(x => x.Id == _factory.PublishedId)).CoverImageUrl = own.Url;
            await db.SaveChangesAsync();
            var storage = (TestMediaStorage)scope.ServiceProvider.GetRequiredService<CampusUpdate.Infrastructure.Media.IMediaStorage>();
            storage.Files[own.Url] = [1, 2, 3];
            storage.Files[foreign.Url] = [4, 5, 6];
        }

        Login(UserRole.Student);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.DeleteAsync($"/api/v1/media/{own.Id}")).StatusCode);
        Login(UserRole.LeadSchoolAdmin);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.DeleteAsync($"/api/v1/media/{foreign.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/v1/media/{own.Id}")).StatusCode);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        Assert.False(await verifyDb.ContentAttachments.AnyAsync(x => x.Id == own.Id));
        Assert.Null((await verifyDb.ContentItems.SingleAsync(x => x.Id == _factory.PublishedId)).CoverImageUrl);
        var verifyStorage = (TestMediaStorage)verifyScope.ServiceProvider.GetRequiredService<CampusUpdate.Infrastructure.Media.IMediaStorage>();
        Assert.False(verifyStorage.Files.ContainsKey(own.Url));
        Assert.True(verifyStorage.Files.ContainsKey(foreign.Url));
    }

    [Fact]
    public async Task DismissingNotificationHidesOnlyOwnCopyAndPreservesDeliveryRecord()
    {
        var (ownerId, ownerToken) = _factory.AddUser(UserRole.Student);
        var notification = new CampusUpdate.Domain.Notifications.UserNotification { UserId = ownerId, Title = "Update", Body = "Body" };
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            db.UserNotifications.Add(notification);
            await db.SaveChangesAsync();
        }

        Login(UserRole.Student);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync($"/api/v1/notifications/{notification.Id}")).StatusCode);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/v1/notifications/{notification.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/v1/notifications/{notification.Id}")).StatusCode);
        var list = await _client.GetFromJsonAsync<NotificationResponse[]>("/api/v1/notifications", JsonOptions);
        Assert.DoesNotContain(list!, x => x.Id == notification.Id);
        using var verifyScope = _factory.Services.CreateScope();
        Assert.NotNull((await verifyScope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>()
            .UserNotifications.SingleAsync(x => x.Id == notification.Id)).DismissedAt);
    }

    [Fact]
    public async Task ContentImageUploadSetsCoverAndFeedReturnsSignedImageUrl()
    {
        Login(UserRole.SuperAdmin);
        using var image = new ImageMagick.MagickImage(ImageMagick.MagickColors.CornflowerBlue, 64, 64);
        var png = image.ToByteArray(ImageMagick.MagickFormat.Png);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(png);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "cover.png");

        var upload = await _client.PostAsync($"/api/v1/media/content/{_factory.PublishedId}", form);
        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var content = await db.ContentItems.SingleAsync(x => x.Id == _factory.PublishedId);
            Assert.StartsWith("content/", content.CoverImageUrl);
        }

        Login(UserRole.Student);
        var feed = await _client.GetFromJsonAsync<ContentResponse[]>("/api/v1/feed", JsonOptions);
        var item = Assert.Single(feed!, x => x.Id == _factory.PublishedId);
        Assert.Contains("signed=test", item.ImageUrl);
    }

    [Fact]
    public async Task ContentCreateDoesNotSetImageFromRequest()
    {
        Login(UserRole.SuperAdmin);
        var request = Content(_factory.SchoolId);

        var response = await _client.PostAsJsonAsync("/api/v1/content/json", request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var content = await response.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);

        Assert.Null(content!.ImageUrl);
    }

    [Fact]
    public async Task NewsCategoryFilterReturnsOnlyMatchingCategory()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var item = await db.ContentItems.SingleAsync(c => c.Id == _factory.PublishedId);
            item.Category = "Academics";
            await db.SaveChangesAsync();
        }
        Login(UserRole.Student);
        var feed = await _client.GetFromJsonAsync<ContentResponse[]>("/api/v1/feed?category=Academics", JsonOptions);
        var itemResponse = Assert.Single(feed!);
        Assert.Equal(_factory.PublishedId, itemResponse.Id);
        Assert.Equal("Academics", itemResponse.Category);
        Assert.Empty((await _client.GetFromJsonAsync<ContentResponse[]>("/api/v1/feed?category=Sports", JsonOptions))!);
    }

    private Guid Login(UserRole role, bool canPublishInstitutionWide = false)
    {
        var (id, token) = _factory.AddUser(role, canPublishInstitutionWide: canPublishInstitutionWide);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return id;
    }

    private static AcademicSettingsRequest Settings(Guid schoolId) => new(schoolId, null, null, null, null, true, true, true, true, true);
    private static CreateContentRequest Content(Guid schoolId) => new("News", "Body", null, ContentType.News, UrgencyLevel.Normal,
        SourceType.Official, "School", null, null, null, null, null, null, [new AudienceRequest(schoolId, null, null, null, null)]);

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }
}
