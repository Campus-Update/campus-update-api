using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CampusUpdate.Api.Contracts;
using CampusUpdate.Domain.Content;
using CampusUpdate.Domain.Users;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CampusUpdate.Api.Tests;

public sealed class ScopedAdminAccessTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ApiFactory _factory = new();
    private readonly HttpClient _client;

    public ScopedAdminAccessTests()
    {
        _client = _factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        _factory.Seed();
    }

    [Theory]
    [InlineData(UserRole.CollegeAdmin)]
    [InlineData(UserRole.FacultyAdmin)]
    [InlineData(UserRole.DepartmentAdmin)]
    public async Task ScopedAdminsCanListAllUsersInTheirInstitution(UserRole role)
    {
        var (studentId, _) = _factory.AddUser(UserRole.Student);
        var (staffId, _) = _factory.AddUser(UserRole.Staff);
        var (foreignStudentId, _) = _factory.AddUser(UserRole.Student, _factory.OtherSchoolId);
        var (callerId, token) = _factory.AddUser(role);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await _client.GetAsync("/api/v1/institution/users");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var page = await response.Content.ReadFromJsonAsync<InstitutionUserPageResponse>(JsonOptions);
        Assert.NotNull(page);
        var listedIds = page.Items.Select(x => x.Id).ToHashSet();
        Assert.Contains(studentId, listedIds);
        Assert.Contains(staffId, listedIds);
        Assert.Contains(callerId, listedIds);
        Assert.DoesNotContain(foreignStudentId, listedIds);
        Assert.All(page.Items, user => Assert.Equal(_factory.SchoolId, user.InstitutionId));
    }

    [Fact]
    public async Task NonAdministratorsCannotListInstitutionUsers()
    {
        var (_, token) = _factory.AddUser(UserRole.Student);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.GetAsync("/api/v1/institution/users")).StatusCode);
    }

    [Fact]
    public async Task ScopedAdminCanDeleteOwnContentWithoutCanManagePermission()
    {
        var (authorId, token) = _factory.AddUser(UserRole.DepartmentAdmin);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var create = await _client.PostAsJsonAsync("/api/v1/content/json", CreateDepartmentNews());
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var content = await create.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.NotNull(content);

        Assert.Equal(HttpStatusCode.NoContent,
            (await _client.DeleteAsync($"/api/v1/content/{content.Id}")).StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        var archived = await db.ContentItems.SingleAsync(x => x.Id == content.Id);
        Assert.Equal(authorId, archived.AuthorId);
        Assert.Equal(ContentStatus.Archived, archived.Status);
    }

    [Fact]
    public async Task ScopedAdminCannotDeleteAnotherAdminsContentWithoutCanManagePermission()
    {
        var (_, authorToken) = _factory.AddUser(UserRole.DepartmentAdmin);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", authorToken);
        var create = await _client.PostAsJsonAsync("/api/v1/content/json", CreateDepartmentNews());
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var content = await create.Content.ReadFromJsonAsync<ContentResponse>(JsonOptions);
        Assert.NotNull(content);

        var (_, otherAdminToken) = _factory.AddUser(UserRole.DepartmentAdmin);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherAdminToken);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.DeleteAsync($"/api/v1/content/{content.Id}")).StatusCode);
    }

    private CreateContentRequest CreateDepartmentNews() => new(
        "Department update",
        "A department news update.",
        null,
        ContentType.News,
        UrgencyLevel.Normal,
        SourceType.Official,
        "Department Admin",
        null,
        null,
        null,
        null,
        null,
        null,
        [
            new AudienceRequest(
                _factory.SchoolId,
                _factory.OwnFacultyId,
                _factory.OwnDepartmentId,
                null,
                null)
        ]);

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }
}
