using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CampusUpdate.Api.Contracts;
using CampusUpdate.Domain.Content;
using CampusUpdate.Domain.Notifications;
using CampusUpdate.Domain.Schools;
using CampusUpdate.Domain.Users;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CampusUpdate.Api.Tests;

public sealed class AdministratorWorkflowTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ApiFactory _factory = new();
    private readonly HttpClient _client;

    public AdministratorWorkflowTests()
    {
        _client = _factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        _factory.Seed();
    }

    [Theory]
    [InlineData("/api/v1/admin/administrators")]
    [InlineData("/api/v1/admin/administrators/invite")]
    public async Task SuperAdminCanInviteCollegeAdminInAnotherInstitution(string route)
    {
        var college = new College
        {
            Name = "Other school college",
            Code = "OTHER",
            InstitutionId = _factory.OtherSchoolId
        };
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            db.Colleges.Add(college);
            await db.SaveChangesAsync();
        }

        Login(UserRole.SuperAdmin);
        var response = await _client.PostAsJsonAsync(route,
            new CreateInstitutionAdministratorRequest(
                "college-admin@example.test", null, "College", "Admin",
                _factory.OtherSchoolId, UserRole.CollegeAdmin, CollegeId: college.Id));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<InstitutionAdministratorResponse>(JsonOptions);
        Assert.Equal(UserRole.CollegeAdmin, created!.Role);
        Assert.Equal(_factory.OtherSchoolId, created.InstitutionId);
        Assert.Equal(college.Id, created.CollegeId);
        Assert.Equal(1, _factory.EmailSender.AdministratorInvitationSendCount);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.PatchAsJsonAsync($"/api/v1/admin/administrators/{created.Id}",
                new UpdateInstitutionAdministratorRequest(IsActive: false))).StatusCode);
    }

    [Fact]
    public async Task SuperAdminCanInviteUsingFullName()
    {
        var college = new College { Name = "Computing", Code = "COMP", InstitutionId = _factory.SchoolId };
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            db.Colleges.Add(college);
            await db.SaveChangesAsync();
        }

        Login(UserRole.SuperAdmin);
        var response = await _client.PostAsJsonAsync("/api/v1/admin/administrators", new
        {
            email = "full-name-admin@example.test",
            name = "Ada Okafor",
            institutionId = _factory.SchoolId,
            role = "CollegeAdmin",
            collegeId = college.Id
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<InstitutionAdministratorResponse>(JsonOptions);
        Assert.Equal("Ada", created!.FirstName);
        Assert.Equal("Okafor", created.LastName);
    }

    [Fact]
    public async Task SuperAdminCanInviteWithPortalFieldsOnly()
    {
        var college = new College { Name = "CU College", Code = "CU", InstitutionId = _factory.SchoolId };
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            db.Colleges.Add(college);
            await db.SaveChangesAsync();
        }

        Login(UserRole.SuperAdmin);
        var response = await _client.PostAsJsonAsync("/api/v1/admin/administrators/invite", new
        {
            email = "portal-admin@example.test",
            institutionId = _factory.SchoolId,
            role = "CollegeAdmin",
            collegeId = college.Id
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<InstitutionAdministratorResponse>(JsonOptions);
        Assert.Equal("College", created!.FirstName);
        Assert.Equal("Administrator", created.LastName);
        Assert.Equal(1, _factory.EmailSender.AdministratorInvitationSendCount);
    }

    [Fact]
    public async Task LeadSchoolAdminCanManageDelegatedAdministratorsInOwnInstitution()
    {
        Login(UserRole.LeadSchoolAdmin);
        var create = await _client.PostAsJsonAsync("/api/v1/admin/administrators",
            new CreateInstitutionAdministratorRequest(
                "faculty-admin@example.test", "long-test-password", "Faculty", "Editor",
                _factory.SchoolId, UserRole.FacultyAdmin, _factory.OwnFacultyId,
                Permissions: new AdminPermissionsRequest(true, false, true, true, false, false, false)));

        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<InstitutionAdministratorResponse>(JsonOptions);
        Assert.NotNull(created);
        Assert.Equal(UserRole.FacultyAdmin, created.Role);
        Assert.Equal(1, _factory.EmailSender.AdministratorInvitationSendCount);
        Assert.NotNull(_factory.EmailSender.LastAdministratorInvitationCode);

        var login = await _client.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest("faculty-admin@example.test", "long-test-password"));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var loginResponse = await login.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
        Assert.True(loginResponse!.MustChangePassword);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", loginResponse.AccessToken);
        var profileResponse = await _client.GetAsync("/api/v1/auth/profile");
        var profile = await profileResponse.Content.ReadFromJsonAsync<UserProfileResponse>(JsonOptions);
        Assert.True(profile!.MustChangePassword);
        Assert.True(profile.Permissions.CanCreate);
        Assert.False(profile.Permissions.CanEdit);
        Assert.True(profile.Permissions.CanPublish);
        Assert.True(profile.Permissions.CanManage);
        Assert.False(profile.Permissions.CanPublishInstitutionWide);
        Assert.False(profile.Permissions.CanPublishUrgent);
        Assert.False(profile.Permissions.CanBroadcastEmergency);

        Assert.Equal(HttpStatusCode.NoContent,
            (await _client.PostAsJsonAsync("/api/v1/auth/reset-password",
                new ResetPasswordRequest("faculty-admin@example.test", _factory.EmailSender.LastAdministratorInvitationCode!, "new-admin-password-123"))).StatusCode);
        var refreshedProfileResponse = await _client.GetAsync("/api/v1/auth/profile");
        var refreshedProfile = await refreshedProfileResponse.Content.ReadFromJsonAsync<UserProfileResponse>(JsonOptions);
        Assert.False(refreshedProfile!.MustChangePassword);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var invitedUser = db.Users.Single(user => user.Email == "faculty-admin@example.test");
            invitedUser.MustChangePassword = true;
            db.SaveChanges();
        }
        var temporaryPasswordLogin = await _client.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest("faculty-admin@example.test", "new-admin-password-123"));
        var temporaryPasswordAuth = await temporaryPasswordLogin.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", temporaryPasswordAuth!.AccessToken);
        Assert.True((await _client.GetFromJsonAsync<UserProfileResponse>("/api/v1/auth/profile", JsonOptions))!.MustChangePassword);
        Assert.Equal(HttpStatusCode.NoContent,
            (await _client.PostAsJsonAsync("/api/v1/auth/change-password",
                new ChangePasswordRequest("new-admin-password-123", "another-admin-password-456"))).StatusCode);
        Assert.False((await _client.GetFromJsonAsync<UserProfileResponse>("/api/v1/auth/profile", JsonOptions))!.MustChangePassword);
        Login(UserRole.LeadSchoolAdmin);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.PostAsJsonAsync("/api/v1/admin/administrators",
                new CreateInstitutionAdministratorRequest(
                    "foreign-admin@example.test", "long-test-password", "Foreign", "Editor",
                    _factory.OtherSchoolId, UserRole.DepartmentAdmin))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.PostAsJsonAsync("/api/v1/admin/administrators",
                new CreateInstitutionAdministratorRequest(
                    "lead-admin@example.test", "long-test-password", "Lead", "Admin",
                    _factory.SchoolId, UserRole.LeadSchoolAdmin))).StatusCode);

        var updated = await _client.PatchAsJsonAsync(
            $"/api/v1/admin/administrators/{created.Id}",
            new UpdateInstitutionAdministratorRequest(UserRole.FacultyAdmin, false, _factory.OwnFacultyId));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var updatedAdministrator = await updated.Content.ReadFromJsonAsync<InstitutionAdministratorResponse>(JsonOptions);
        Assert.Equal(UserRole.FacultyAdmin, updatedAdministrator!.Role);
        Assert.False(updatedAdministrator.IsActive);
    }

    [Fact]
    public async Task OpenApiDocumentIncludesNewAdministrativeEndpointsAndRoles()
    {
        var openApiResponse = await _client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, openApiResponse.StatusCode);
        var openApiDocument = await openApiResponse.Content.ReadAsStringAsync();
        Assert.Contains("/api/v1/admin/administrators", openApiDocument, StringComparison.Ordinal);
        Assert.DoesNotContain("/api/v1/content/pending-approval", openApiDocument, StringComparison.Ordinal);
        Assert.Contains("/api/v1/emergency-alerts", openApiDocument, StringComparison.Ordinal);
        Assert.Contains("/api/v1/calendar/{id}/unpublish", openApiDocument, StringComparison.Ordinal);
        Assert.Contains("/api/v1/institution/stats/registrations-by-department", openApiDocument, StringComparison.Ordinal);
        Assert.Contains("/api/v1/institution/stats/weekly-active-students", openApiDocument, StringComparison.Ordinal);
        Assert.Contains("/api/v1/auth/profile/photo", openApiDocument, StringComparison.Ordinal);
        Assert.Contains("profileImageUrl", openApiDocument, StringComparison.Ordinal);
        Assert.Contains("mustChangePassword", openApiDocument, StringComparison.Ordinal);
        Assert.Contains("canBroadcastEmergency", openApiDocument, StringComparison.Ordinal);
        Assert.Contains("LeadSchoolAdmin=4", openApiDocument, StringComparison.Ordinal);
        Assert.Contains("isEmergencyAlert", openApiDocument, StringComparison.Ordinal);

        var response = await _client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await response.Content.ReadAsStringAsync();
        Assert.Contains("/api/v1/admin/administrators", document, StringComparison.Ordinal);
        Assert.DoesNotContain("/api/v1/content/pending-approval", document, StringComparison.Ordinal);
        Assert.Contains("/api/v1/emergency-alerts", document, StringComparison.Ordinal);
        Assert.Contains("/api/v1/calendar/{id}/unpublish", document, StringComparison.Ordinal);
        Assert.Contains("/api/v1/institution/stats/registrations-by-department", document, StringComparison.Ordinal);
        Assert.Contains("/api/v1/institution/stats/weekly-active-students", document, StringComparison.Ordinal);
        Assert.Contains("/api/v1/auth/profile/photo", document, StringComparison.Ordinal);
        Assert.Contains("profileImageUrl", document, StringComparison.Ordinal);
        Assert.Contains("mustChangePassword", document, StringComparison.Ordinal);
        Assert.Contains("canBroadcastEmergency", document, StringComparison.Ordinal);
        Assert.Contains("LeadSchoolAdmin=4", document, StringComparison.Ordinal);
        Assert.Contains("LeadSchoolAdmin", document, StringComparison.Ordinal);
        Assert.Contains("FacultyAdmin", document, StringComparison.Ordinal);
        Assert.Contains("DepartmentAdmin", document, StringComparison.Ordinal);
        Assert.Contains("CollegeAdmin", document, StringComparison.Ordinal);
        Assert.DoesNotContain("CourseRep", document, StringComparison.Ordinal);
        Assert.DoesNotContain("NewsAdmin", document, StringComparison.Ordinal);
        Assert.DoesNotContain("CalendarAdmin", document, StringComparison.Ordinal);
        Assert.Contains("isEmergencyAlert", document, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdministratorCreateAcceptsStableNumericRoleValue()
    {
        Login(UserRole.LeadSchoolAdmin);
        var response = await _client.PostAsJsonAsync("/api/v1/admin/administrators", new
        {
            email = "numeric-faculty-admin@example.test",
            firstName = "Numeric",
            lastName = "Admin",
            institutionId = _factory.SchoolId,
            role = 7,
            facultyId = _factory.OwnFacultyId
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<InstitutionAdministratorResponse>(JsonOptions);
        Assert.Equal(UserRole.FacultyAdmin, created!.Role);
    }

    [Fact]
    public async Task DepartmentAdminPublishesWithinScopeAndLeadCanMonitorInstitutionContent()
    {
        Login(UserRole.DepartmentAdmin);
        var request = new CreateContentRequest(
            "Campus announcement", "Details", null, ContentType.Announcement, UrgencyLevel.Normal,
            SourceType.Official, "School", null, null, null, null, null, null,
            [new AudienceRequest(_factory.SchoolId, _factory.OwnFacultyId, _factory.OwnDepartmentId, null, null)]);
        var create = await _client.PostAsJsonAsync("/api/v1/content/json", request);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var content = await create.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.NotNull(content);
        Assert.Equal(ContentStatus.Published, content.Status);
        Assert.NotNull(content.PublishedAt);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"/api/v1/content/{content.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _client.GetAsync($"/api/v1/content/{_factory.PendingEventId}")).StatusCode);

        var submit = await _client.PatchAsJsonAsync(
            $"/api/v1/content/{content.Id}/status",
            new ChangeContentStatusRequest(ContentStatus.PendingApproval));
        Assert.Equal(HttpStatusCode.BadRequest, submit.StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await _client.PatchAsJsonAsync($"/api/v1/content/{content.Id}/status",
                new ChangeContentStatusRequest(ContentStatus.Published))).StatusCode);

        Login(UserRole.LeadSchoolAdmin);
        var monitored = await _client.GetFromJsonAsync<AdminModerationContentPageResponse>(
            "/api/v1/admin/content?status=Published", JsonOptions);
        Assert.Contains(monitored!.Items, item => item.Id == content.Id);

        Login(UserRole.LeadSchoolAdmin);
        var leadDraftResponse = await _client.PostAsJsonAsync("/api/v1/content/json", request with { Title = "Lead authored draft" });
        var leadDraft = await leadDraftResponse.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.NotNull(leadDraft);
        Login(UserRole.DepartmentAdmin, canPublishInstitutionWide: true);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PatchAsJsonAsync($"/api/v1/content/{leadDraft.Id}/status",
            new ChangeContentStatusRequest(ContentStatus.Published))).StatusCode);
    }

    [Theory]
    [InlineData(UserRole.CollegeAdmin, ContentType.News)]
    [InlineData(UserRole.CollegeAdmin, ContentType.Announcement)]
    [InlineData(UserRole.CollegeAdmin, ContentType.Event)]
    [InlineData(UserRole.CollegeAdmin, ContentType.Advertisement)]
    [InlineData(UserRole.FacultyAdmin, ContentType.News)]
    [InlineData(UserRole.FacultyAdmin, ContentType.Announcement)]
    [InlineData(UserRole.FacultyAdmin, ContentType.Event)]
    [InlineData(UserRole.FacultyAdmin, ContentType.Advertisement)]
    [InlineData(UserRole.DepartmentAdmin, ContentType.News)]
    [InlineData(UserRole.DepartmentAdmin, ContentType.Announcement)]
    [InlineData(UserRole.DepartmentAdmin, ContentType.Event)]
    [InlineData(UserRole.DepartmentAdmin, ContentType.Advertisement)]
    public async Task ScopedAdminsPublishAllCreatedContentTypesImmediately(UserRole role, ContentType type)
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            db.Colleges.Add(new College
            {
                Id = _factory.OwnCollegeId,
                Name = "College of Science",
                Code = "SCI",
                InstitutionId = _factory.SchoolId
            });
            await db.SaveChangesAsync();
            var faculty = await db.Faculties.SingleAsync(x => x.Id == _factory.OwnFacultyId);
            faculty.CollegeId = _factory.OwnCollegeId;
            await db.SaveChangesAsync();
        }

        Login(role);
        var now = DateTimeOffset.UtcNow;
        var audience = role switch
        {
            UserRole.CollegeAdmin => new AudienceRequest(_factory.SchoolId, null, null, null, null, CollegeId: _factory.OwnCollegeId),
            UserRole.FacultyAdmin => new AudienceRequest(_factory.SchoolId, _factory.OwnFacultyId, null, null, null, CollegeId: _factory.OwnCollegeId),
            _ => new AudienceRequest(_factory.SchoolId, _factory.OwnFacultyId, _factory.OwnDepartmentId, null, null, CollegeId: _factory.OwnCollegeId)
        };
        var request = new CreateContentRequest(
            $"Immediate {type} from {role}",
            "Published at creation for staging verification.",
            null,
            type,
            UrgencyLevel.Normal,
            type == ContentType.Advertisement ? SourceType.Sponsored : SourceType.Official,
            "Campus Update",
            type == ContentType.Event ? now.AddDays(1) : null,
            type == ContentType.Event ? now.AddDays(1).AddHours(1) : null,
            type == ContentType.Event ? "Main auditorium" : null,
            null,
            type == ContentType.Advertisement ? "Campus sponsor" : null,
            type == ContentType.Advertisement ? "https://example.test/campaign" : null,
            [audience]);

        var response = await _client.PostAsJsonAsync("/api/v1/content/json", request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.NotNull(created);
        Assert.Equal(type, created.Type);
        Assert.Equal(ContentStatus.Published, created.Status);
        Assert.NotNull(created.PublishedAt);
    }

    [Fact]
    public async Task LeadCanPublishOwnNewsDirectlyWithoutApproval()
    {
        Login(UserRole.LeadSchoolAdmin);
        var request = new CreateContentRequest(
            "School update", "Details", null, ContentType.News, UrgencyLevel.Normal,
            SourceType.Official, "School", null, null, null, null, null, null,
            [new AudienceRequest(_factory.SchoolId, null, null, null, null, TargetAudience.Students)]);
        var create = await _client.PostAsJsonAsync("/api/v1/content/json", request);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var draft = await create.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.NotNull(draft);
        Assert.Equal(TargetAudience.Students, Assert.Single(draft.Audiences).TargetAudience);

        var ownPublish = await _client.PatchAsJsonAsync($"/api/v1/content/{draft.Id}/status",
            new ChangeContentStatusRequest(ContentStatus.Published));
        Assert.Equal(HttpStatusCode.OK, ownPublish.StatusCode);
        var published = await ownPublish.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.Equal(ContentStatus.Published, published!.Status);
        Assert.Equal(_factory.SchoolId, Assert.Single(published.Audiences).InstitutionId);

        var fetched = await _client.GetFromJsonAsync<ContentResponse>($"/api/v1/content/{draft.Id}", JsonOptions);
        Assert.Equal(_factory.SchoolId, Assert.Single(fetched!.Audiences).InstitutionId);

        var ownPendingCreate = await _client.PostAsJsonAsync("/api/v1/content/json", request with { Title = "Second update" });
        var ownPending = await ownPendingCreate.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.NotNull(ownPending);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PatchAsJsonAsync($"/api/v1/content/{ownPending.Id}/status",
            new ChangeContentStatusRequest(ContentStatus.PendingApproval))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.PatchAsJsonAsync($"/api/v1/content/{ownPending.Id}/status",
            new ChangeContentStatusRequest(ContentStatus.Published))).StatusCode);
    }

    [Fact]
    public async Task LeadCanCreateMultipartNewsWithImageAndAudience()
    {
        Login(UserRole.LeadSchoolAdmin);
        using var image = new ImageMagick.MagickImage(ImageMagick.MagickColors.Blue, 32, 32);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("School news"), "title");
        form.Add(new StringContent("Details"), "body");
        form.Add(new StringContent("News"), "type");
        form.Add(new StringContent("Normal"), "urgency");
        form.Add(new StringContent("Official"), "sourceType");
        form.Add(new StringContent("School"), "sourceName");
        form.Add(new StringContent(JsonSerializer.Serialize(new[]
        {
            new AudienceRequest(_factory.SchoolId, null, null, null, null)
        }, JsonOptions)), "audiencesJson");
        var bytes = new ByteArrayContent(image.ToByteArray(ImageMagick.MagickFormat.Png));
        bytes.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(bytes, "image", "news.png");

        var create = await _client.PostAsync("/api/v1/content", form);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var content = await create.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.NotNull(content);
        Assert.Equal(ContentStatus.Draft, content.Status);
        Assert.Single(content.Audiences);
        Assert.NotNull(content.ImageUrl);
    }

    [Fact]
    public async Task SuperAdminCanPublishDraftDirectly()
    {
        Login(UserRole.SuperAdmin);
        var request = new CreateContentRequest(
            "Platform news", "Details", null, ContentType.News, UrgencyLevel.Normal,
            SourceType.Official, "Platform", null, null, null, null, null, null,
            [new AudienceRequest(_factory.SchoolId, null, null, null, null)]);
        var create = await _client.PostAsJsonAsync("/api/v1/content/json", request);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var draft = await create.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.NotNull(draft);

        var directPublish = await _client.PatchAsJsonAsync($"/api/v1/content/{draft.Id}/status",
            new ChangeContentStatusRequest(ContentStatus.Published));
        Assert.Equal(HttpStatusCode.OK, directPublish.StatusCode);
        var published = await directPublish.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.Equal(ContentStatus.Published, published!.Status);
    }

    [Fact]
    public async Task LeadSchoolAdminCanPublishCalendarDraftDirectly()
    {
        Login(UserRole.LeadSchoolAdmin);
        var create = await _client.PostAsJsonAsync("/api/v1/calendar/json",
            new CreateAcademicCalendarRequest(
                _factory.SchoolId, "Calendar draft", "2026/2027", "https://example.test/calendar.png",
                DateTimeOffset.UtcNow, false, "Draft"));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var calendar = await create.Content.ReadFromJsonAsync<AcademicCalendarResponse>(JsonOptions);
        Assert.NotNull(calendar);

        var publish = await _client.PostAsync($"/api/v1/calendar/{calendar.Id}/publish", null);
        Assert.Equal(HttpStatusCode.OK, publish.StatusCode);
        var published = await publish.Content.ReadFromJsonAsync<AcademicCalendarResponse>(JsonOptions);
        Assert.Equal("Published", published!.Status);
        Assert.True(published.IsOfficial);

        Assert.Equal(HttpStatusCode.Conflict,
            (await _client.DeleteAsync($"/api/v1/calendar/{calendar.Id}")).StatusCode);
        Login(UserRole.DepartmentAdmin);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.PostAsync($"/api/v1/calendar/{calendar.Id}/unpublish", null)).StatusCode);
        Login(UserRole.LeadSchoolAdmin);
        var unpublish = await _client.PostAsync($"/api/v1/calendar/{calendar.Id}/unpublish", null);
        Assert.Equal(HttpStatusCode.OK, unpublish.StatusCode);
        var unpublished = await unpublish.Content.ReadFromJsonAsync<AcademicCalendarResponse>(JsonOptions);
        Assert.Equal("Draft", unpublished!.Status);
        Assert.False(unpublished.IsOfficial);
        Assert.Equal(HttpStatusCode.NoContent,
            (await _client.DeleteAsync($"/api/v1/calendar/{calendar.Id}")).StatusCode);
    }

    [Theory]
    [InlineData(UserRole.CollegeAdmin)]
    [InlineData(UserRole.FacultyAdmin)]
    [InlineData(UserRole.DepartmentAdmin)]
    public async Task ScopedAdministratorsCannotCreateOrPublishCalendars(UserRole role)
    {
        Login(UserRole.LeadSchoolAdmin);
        var create = await _client.PostAsJsonAsync("/api/v1/calendar/json",
            new CreateAcademicCalendarRequest(_factory.SchoolId, "Calendar draft", "2026/2027",
                "https://example.test/calendar.png", DateTimeOffset.UtcNow));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var draft = await create.Content.ReadFromJsonAsync<AcademicCalendarResponse>(JsonOptions);

        Login(role);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync("/api/v1/calendar/json",
            new CreateAcademicCalendarRequest(_factory.SchoolId, "Another draft", "2026/2027",
                "https://example.test/calendar.png", DateTimeOffset.UtcNow))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.PostAsync($"/api/v1/calendar/{draft!.Id}/publish", null)).StatusCode);
    }

    [Fact]
    public async Task CalendarDraftCanBeRevisedAndPublished()
    {
        Login(UserRole.LeadSchoolAdmin);
        var create = await _client.PostAsJsonAsync("/api/v1/calendar/json",
            new CreateAcademicCalendarRequest(
                _factory.SchoolId, "Calendar draft", "2026/2027", "https://example.test/calendar.png",
                DateTimeOffset.UtcNow, false, "Draft"));
        var calendar = await create.Content.ReadFromJsonAsync<AcademicCalendarResponse>(JsonOptions);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        Assert.NotNull(calendar);

        var revised = await _client.PutAsJsonAsync($"/api/v1/calendar/{calendar.Id}",
            new CreateAcademicCalendarRequest(
                _factory.SchoolId, "Revised calendar", "2026/2027", "https://example.test/calendar-v2.png",
                DateTimeOffset.UtcNow, false, "Draft"));
        Assert.Equal(HttpStatusCode.OK, revised.StatusCode);
        var revisedCalendar = await revised.Content.ReadFromJsonAsync<AcademicCalendarResponse>(JsonOptions);
        Assert.Equal("Draft", revisedCalendar!.Status);
        Assert.Equal(HttpStatusCode.OK,
            (await _client.PostAsync($"/api/v1/calendar/{calendar.Id}/publish", null)).StatusCode);
    }

    [Fact]
    public async Task EmergencyAlertIsPublishedAndQueuedForStudentsAndStaffRegardlessOfPreferences()
    {
        var (studentId, _) = _factory.AddUser(UserRole.Student);
        var (staffId, _) = _factory.AddUser(UserRole.Staff);
        var (foreignStudentId, _) = _factory.AddUser(UserRole.Student, _factory.OtherSchoolId);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            foreach (var userId in new[] { studentId, staffId, foreignStudentId })
            {
                var preference = await db.FeedPreferences.SingleAsync(x => x.UserId == userId);
                preference.AnnouncementsEnabled = false;
                preference.PushNotificationsEnabled = false;
            }
            await db.SaveChangesAsync();
        }

        Login(UserRole.LeadSchoolAdmin);
        var response = await _client.PostAsJsonAsync("/api/v1/emergency-alerts",
            new CreateEmergencyAlertRequest("Campus closure", "Leave the campus immediately."));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var alert = await response.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.NotNull(alert);
        Assert.Equal(ContentStatus.Published, alert.Status);
        Assert.Equal(UrgencyLevel.Urgent, alert.Urgency);
        Assert.True(alert.IsEmergencyAlert);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        var savedAlert = await verifyDb.ContentItems.Include(x => x.Audiences)
            .SingleAsync(x => x.Id == alert.Id);
        Assert.True(savedAlert.IsEmergencyAlert);
        Assert.Equal(2, savedAlert.Audiences.Count);
        var notifications = await verifyDb.UserNotifications
            .Where(x => x.ContentItemId == alert.Id)
            .ToListAsync();
        Assert.Equal(2, notifications.Count);
        Assert.Contains(notifications, notification => notification.UserId == studentId);
        Assert.Contains(notifications, notification => notification.UserId == staffId);
        Assert.DoesNotContain(notifications, notification => notification.UserId == foreignStudentId);
        Assert.All(notifications, notification =>
            Assert.Contains("\"emergencyAlert\":\"true\"", notification.DataJson, StringComparison.Ordinal));

        Login(UserRole.Student);
        var feed = await _client.GetFromJsonAsync<ContentResponse[]>(
            "/api/v1/feed?type=Announcement", JsonOptions);
        Assert.Contains(feed!, item => item.Id == alert.Id);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.PostAsJsonAsync("/api/v1/emergency-alerts",
                new CreateEmergencyAlertRequest("Unauthorized", "Not permitted."))).StatusCode);
    }

    [Fact]
    public async Task EmergencyAlertTargetsOnlyRequestedRoleAndRejectsForeignScope()
    {
        var (studentId, _) = _factory.AddUser(UserRole.Student);
        var (staffId, _) = _factory.AddUser(UserRole.Staff);
        Login(UserRole.LeadSchoolAdmin);
        var created = await _client.PostAsJsonAsync("/api/v1/emergency-alerts",
            new CreateEmergencyAlertRequest("Student alert", "Students only")
            { TargetAudience = TargetAudience.Students });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var alert = await created.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        Assert.True(await db.UserNotifications.AnyAsync(x => x.ContentItemId == alert!.Id && x.UserId == studentId));
        Assert.False(await db.UserNotifications.AnyAsync(x => x.ContentItemId == alert!.Id && x.UserId == staffId));

        var rejected = await _client.PostAsJsonAsync("/api/v1/emergency-alerts",
            new CreateEmergencyAlertRequest("Foreign scope", "Not allowed")
            { FacultyId = _factory.ForeignFacultyId });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
    }

    private void Login(UserRole role, bool canPublishInstitutionWide = false)
    {
        var (_, token) = _factory.AddUser(role, canPublishInstitutionWide: canPublishInstitutionWide);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }
}
