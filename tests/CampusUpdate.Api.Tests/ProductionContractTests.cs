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
