using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CampusUpdate.Api.Contracts;
using CampusUpdate.Domain.Content;
using CampusUpdate.Domain.Schools;
using CampusUpdate.Domain.Users;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CampusUpdate.Api.Tests;

public sealed class ProductionContractTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ApiFactory _factory = new();
    private readonly HttpClient _client;

    public ProductionContractTests()
    {
        _client = _factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        _factory.Seed();
    }

    [Fact]
    public async Task JsonContentRouteAcceptsEventAliasesAndPatchEdit()
    {
        Login(UserRole.LeadSchoolAdmin);
        var startsAt = DateTimeOffset.UtcNow.AddDays(3);
        var request = new CreateContentRequest("Seminar", "Details", null, ContentType.Event,
            UrgencyLevel.Normal, SourceType.Official, "School", null, null, null,
            null, null, null, [new AudienceRequest(_factory.SchoolId, null, null, null, null)])
        { StartsAt = startsAt, Venue = "Hall A" };

        var create = await _client.PostAsJsonAsync("/api/v1/content", request);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var eventContent = await create.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.Equal(startsAt, eventContent!.EventStartsAt);
        Assert.Equal(startsAt, eventContent.StartsAt);
        Assert.Equal("Hall A", eventContent.Venue);

        var update = new UpdateContentRequest("Seminar updated", "Details", null,
            UrgencyLevel.Normal, "School", null, null, null, null, null, null,
            [new AudienceRequest(_factory.SchoolId, null, null, null, null)])
        { StartsAt = startsAt.AddDays(1), Venue = "Hall B" };
        var edited = await _client.PatchAsJsonAsync($"/api/v1/content/{eventContent.Id}", update);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var updated = await edited.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.Equal("Seminar updated", updated!.Title);
        Assert.Equal("Hall B", updated.EventLocation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScopedAudienceCanBeUpdatedWithItsDerivedCollege(bool departmentScoped)
    {
        var college = new College { Name = "Computing College", Code = "COMP-COL", InstitutionId = _factory.SchoolId };
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            db.Colleges.Add(college);
            var faculty = await db.Faculties.SingleAsync(x => x.Id == _factory.OwnFacultyId);
            faculty.CollegeId = college.Id;
            await db.SaveChangesAsync();
        }

        Login(UserRole.LeadSchoolAdmin);
        var audience = new AudienceRequest(_factory.SchoolId, _factory.OwnFacultyId,
            departmentScoped ? _factory.OwnDepartmentId : null, null, null);
        if (departmentScoped) _factory.AddUser(UserRole.DepartmentAdmin);
        var create = await _client.PostAsJsonAsync("/api/v1/content", new CreateContentRequest(
            "Scoped news", "Details", null, ContentType.News, UrgencyLevel.Normal,
            SourceType.Official, "School", null, null, null, null, null, null, [audience]));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var draft = await create.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);

        var sameAudienceUpdate = new UpdateContentRequest("Updated scoped news", "Details", null,
            UrgencyLevel.Normal, "School", null, null, null, null, null, null, [audience]);
        Assert.Equal(HttpStatusCode.OK, (await _client.PutAsJsonAsync(
            $"/api/v1/content/{draft!.Id}", sameAudienceUpdate)).StatusCode);

        Login(UserRole.SuperAdmin);
        var update = new UpdateContentRequest("Updated scoped news", "Details", null,
            UrgencyLevel.Normal, "School", null, null, null, null, null, null,
            [audience with { CollegeId = college.Id }]);
        var edited = await _client.PatchAsJsonAsync($"/api/v1/content/{draft.Id}", update);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var result = await edited.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.Equal(college.Id, Assert.Single(result!.Audiences).CollegeId);
        Assert.Equal("Updated scoped news", result.Title);
    }

    [Fact]
    public async Task PublishedContentCanBeEditedWithoutReopeningPublication()
    {
        Login(UserRole.LeadSchoolAdmin);
        var update = new UpdateContentRequest("Revised news", "Revised body", null,
            UrgencyLevel.Normal, "School", null, null, null, null, null, null,
            [new AudienceRequest(_factory.SchoolId, null, null, null, null)]);
        var edited = await _client.PatchAsJsonAsync($"/api/v1/content/{_factory.PublishedId}", update);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var result = await edited.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.Equal(ContentStatus.Published, result!.Status);
        Assert.Equal("Revised news", result.Title);
        Assert.Equal(HttpStatusCode.OK, (await _client.PatchAsJsonAsync(
            $"/api/v1/content/{result.Id}/status", new ChangeContentStatusRequest(ContentStatus.Published))).StatusCode);
    }

    [Fact]
    public async Task CollegeAdminCannotPublishOutsideAssignedCollege()
    {
        var ownCollege = new College { Name = "Own", Code = "OWN", InstitutionId = _factory.SchoolId };
        var otherCollege = new College { Name = "Other", Code = "OTHER", InstitutionId = _factory.SchoolId };
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            db.Colleges.AddRange(ownCollege, otherCollege);
            await db.SaveChangesAsync();
        }
        var (id, token) = _factory.AddUser(UserRole.CollegeAdmin);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var user = await db.Users.SingleAsync(x => x.Id == id);
            user.CollegeId = ownCollege.Id;
            user.AdminPermissions.CanPublish = true;
            await db.SaveChangesAsync();
        }
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var request = new CreateContentRequest("College news", "Details", null, ContentType.News,
            UrgencyLevel.Normal, SourceType.Official, "College", null, null, null,
            null, null, null, [new AudienceRequest(_factory.SchoolId, null, null, null, null,
                TargetAudience.Students, ownCollege.Id)]);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync("/api/v1/content", request with
        {
            Audiences = [new AudienceRequest(_factory.SchoolId, null, null, null, null,
                TargetAudience.Students, otherCollege.Id)]
        })).StatusCode);
        var create = await _client.PostAsJsonAsync("/api/v1/content", request);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var content = await create.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.Equal(ownCollege.Id, Assert.Single(content!.Audiences).CollegeId);
        Assert.Equal(HttpStatusCode.OK, (await _client.PatchAsJsonAsync(
            $"/api/v1/content/{content.Id}/status", new ChangeContentStatusRequest(ContentStatus.Published))).StatusCode);
    }

    [Fact]
    public async Task SuspensionImmediatelyRevokesExistingTokenAndIsAudited()
    {
        var (id, token) = _factory.AddUser(UserRole.Staff);
        Login(UserRole.SuperAdmin);
        var suspend = await _client.PatchAsJsonAsync($"/api/v1/admin/users/{id}/suspension",
            new SuspendAdminUserRequest(true, "Policy review"));
        Assert.Equal(HttpStatusCode.OK, suspend.StatusCode);
        var user = await suspend.Content.ReadFromJsonAsync<AdminUserResponse>(JsonOptions);
        Assert.True(user!.IsSuspended);
        Assert.Equal("Policy review", user.SuspensionReason);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/auth/profile")).StatusCode);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        Assert.Contains(await db.AuditLogs.ToListAsync(), log => log.Action == "UserSuspensionUpdated" && log.TargetId == id);
    }

    [Fact]
    public async Task UserDeletionDisablesAndHidesAccountWhilePreservingHistory()
    {
        var (id, token) = _factory.AddUser(UserRole.Student);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var user = await db.Users.SingleAsync(x => x.Id == id);
            db.ContentItems.Add(new ContentItem
            {
                Title = "Authored before deletion",
                Body = "Historical content",
                SourceName = "School A",
                Author = user,
                Status = ContentStatus.Published,
                Audiences = [new ContentAudience { InstitutionId = _factory.SchoolId }]
            });
            await db.SaveChangesAsync();
        }

        Login(UserRole.SuperAdmin);
        var delete = await _client.DeleteAsync($"/api/v1/admin/users/{id}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        var page = await _client.GetFromJsonAsync<AdminUserPageResponse>("/api/v1/admin/users", JsonOptions);
        Assert.NotNull(page);
        Assert.DoesNotContain(page.Items, user => user.Id == id);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var user = await db.Users.SingleAsync(x => x.Id == id);
            Assert.True(user.IsDeleted);
            Assert.False(user.IsActive);
            Assert.Null(user.RefreshTokenHash);
            Assert.True(await db.ContentItems.AnyAsync(x => x.AuthorId == id));
            Assert.Contains(await db.AuditLogs.ToListAsync(),
                log => log.Action == "UserDeleted" && log.TargetId == id);
        }

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/auth/profile")).StatusCode);
    }

    [Fact]
    public async Task UserDeletionCannotDeleteSelfOrAnotherSuperAdmin()
    {
        var (actorId, token) = _factory.AddUser(UserRole.SuperAdmin);
        var (otherAdminId, _) = _factory.AddUser(UserRole.SuperAdmin);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.DeleteAsync($"/api/v1/admin/users/{actorId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.DeleteAsync($"/api/v1/admin/users/{otherAdminId}")).StatusCode);
    }

    private void Login(UserRole role)
    {
        var (_, token) = _factory.AddUser(role);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }
}
