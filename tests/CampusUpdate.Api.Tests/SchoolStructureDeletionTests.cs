using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using CampusUpdate.Api.Contracts;
using CampusUpdate.Domain.Content;
using CampusUpdate.Domain.Schools;
using CampusUpdate.Domain.Users;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CampusUpdate.Api.Tests;

public sealed class SchoolStructureDeletionTests : IDisposable
{
    private readonly ApiFactory _factory = new();
    private readonly HttpClient _client;

    public SchoolStructureDeletionTests()
    {
        _client = _factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        _factory.Seed();
        var (_, token) = _factory.AddUser(UserRole.SuperAdmin);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    [Fact]
    public async Task CreateStructureUsesFullNameWhenCodeIsOmittedAndPreservesExplicitCode()
    {
        var basePath = $"/api/v1/admin/schools/{_factory.SchoolId}/structure";
        var firstCollege = await _client.PostAsJsonAsync($"{basePath}/colleges", new
        {
            name = "College of Science",
            code = "SCI"
        });
        Assert.Equal(HttpStatusCode.Created, firstCollege.StatusCode);
        var secondCollege = await _client.PostAsJsonAsync($"{basePath}/colleges", new
        {
            name = "College of Arts",
            code = "ART",
            isActive = false
        });
        Assert.Equal(HttpStatusCode.Created, secondCollege.StatusCode);
        var collegeCount = await _client.GetFromJsonAsync<CollegeCountResponse>(
            $"{basePath}/colleges/count");
        Assert.Equal(new CollegeCountResponse(_factory.SchoolId, 2), collegeCount);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync($"{basePath}/colleges",
            new { name = "Invalid estimate", expectedStudentCount = 100 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _client.GetAsync($"/api/v1/admin/schools/{Guid.NewGuid()}/structure/colleges/count")).StatusCode);

        var collegeResponse = await _client.PostAsJsonAsync($"{basePath}/colleges", new
        {
            name = "College of Science, Engineering and Technology"
        });
        Assert.Equal(HttpStatusCode.Created, collegeResponse.StatusCode);
        var college = await collegeResponse.Content.ReadFromJsonAsync<StructureCreated>();
        Assert.Equal("College of Science, Engineering and Technology", college!.Code);

        var facultyName = "Faculty of Computing and Information Technology";
        var facultyResponse = await _client.PostAsJsonAsync($"{basePath}/faculties", new
        {
            name = facultyName,
            parentId = college.Id
        });
        Assert.Equal(HttpStatusCode.Created, facultyResponse.StatusCode);
        var faculty = await facultyResponse.Content.ReadFromJsonAsync<StructureCreated>();
        Assert.Equal(facultyName, faculty!.Code);

        var departmentResponse = await _client.PostAsJsonAsync($"{basePath}/departments", new
        {
            name = "Computer Science",
            code = "CSC",
            parentId = faculty.Id,
            expectedStudentCount = 250
        });
        Assert.Equal(HttpStatusCode.Created, departmentResponse.StatusCode);
        var department = await departmentResponse.Content.ReadFromJsonAsync<StructureCreated>();
        Assert.Equal("CSC", department!.Code);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            Assert.Equal(250, await db.Departments.Where(x => x.Id == department.Id)
                .Select(x => x.ExpectedStudentCount).SingleAsync());
        }

        var updateDepartment = await _client.PutAsJsonAsync($"{basePath}/departments/{department.Id}",
            new { name = "Computer Science and IT", code = "CSC", parentId = faculty.Id });
        Assert.Equal(HttpStatusCode.OK, updateDepartment.StatusCode);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            Assert.Equal(250, await db.Departments.Where(x => x.Id == department.Id)
                .Select(x => x.ExpectedStudentCount).SingleAsync());
        }

        updateDepartment = await _client.PutAsJsonAsync($"{basePath}/departments/{department.Id}",
            new { name = "Computer Science", code = "CSC", parentId = faculty.Id, expectedStudentCount = 300 });
        Assert.Equal(HttpStatusCode.OK, updateDepartment.StatusCode);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            Assert.Equal(300, await db.Departments.Where(x => x.Id == department.Id)
                .Select(x => x.ExpectedStudentCount).SingleAsync());
        }

        var programmeResponse = await _client.PostAsJsonAsync($"{basePath}/programmes", new
        {
            name = "Bachelor of Science in Computer Science",
            parentId = department.Id
        });
        Assert.Equal(HttpStatusCode.Created, programmeResponse.StatusCode);
        var programme = await programmeResponse.Content.ReadFromJsonAsync<StructureCreated>();
        Assert.Equal("Bachelor of Science in Computer Science", programme!.Code);
    }

    private sealed record StructureCreated(Guid Id, string Code);

    [Fact]
    public async Task SchoolWideProgrammeCanOwnLevelsAndBeSelectedAtRegistration()
    {
        var basePath = $"/api/v1/admin/schools/{_factory.SchoolId}/structure";
        var programmeResponse = await _client.PostAsJsonAsync($"{basePath}/programmes", new
        {
            name = "Interdisciplinary Studies",
            code = "IDS"
        });
        Assert.Equal(HttpStatusCode.Created, programmeResponse.StatusCode);
        var programme = await programmeResponse.Content.ReadFromJsonAsync<StructureCreated>();

        var levelResponse = await _client.PostAsJsonAsync($"{basePath}/levels", new
        {
            name = "100 Level",
            parentId = programme!.Id
        });
        Assert.Equal(HttpStatusCode.Created, levelResponse.StatusCode);
        var level = await levelResponse.Content.ReadFromJsonAsync<StructureCreated>();

        var schools = await _client.GetFromJsonAsync<InstitutionResponse[]>("/api/v1/schools");
        var school = Assert.Single(schools!, x => x.Id == _factory.SchoolId);
        var listedProgramme = Assert.Single(school.Programmes, x => x.Id == programme.Id);
        Assert.Null(listedProgramme.DepartmentId);
        Assert.Contains(listedProgramme.Levels, x => x.Id == level!.Id);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var institution = await db.Institutions.SingleAsync(x => x.Id == _factory.SchoolId);
            institution.UsesDepartments = false;
            await db.SaveChangesAsync();
        }

        var registration = await _client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            email = "schoolwide-programme@example.test",
            password = "CampusUpdate1#",
            firstName = "Schoolwide",
            lastName = "Student",
            role = UserRole.Student,
            institutionId = _factory.SchoolId,
            programmeId = programme.Id,
            academicLevelId = level!.Id
        });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Delete("programmes", programme.Id)).StatusCode);
    }

    [Fact]
    public async Task DeleteSupportsEveryKindAndPreservesSchoolWideLevelsWhenDeletingParents()
    {
        var structure = await CreateStructure();

        Assert.Equal(HttpStatusCode.NoContent, (await Delete("levels", structure.Level.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Delete("programmes", structure.Programme.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Delete("departments", structure.Department.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Delete("faculties", structure.Faculty.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Delete("colleges", structure.College.Id)).StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        Assert.False(await db.Colleges.AnyAsync(x => x.Id == structure.College.Id));
        Assert.False(await db.Faculties.AnyAsync(x => x.Id == structure.Faculty.Id));
        Assert.False(await db.Departments.AnyAsync(x => x.Id == structure.Department.Id));
        Assert.False(await db.Programmes.AnyAsync(x => x.Id == structure.Programme.Id));
        Assert.False(await db.AcademicLevels.AnyAsync(x => x.Id == structure.Level.Id));
        Assert.True(await db.AcademicLevels.AnyAsync(x => x.Id == structure.SchoolWideLevel.Id));
        Assert.Equal(5, await db.AuditLogs.CountAsync(x => x.Action == "SchoolStructureItemDeleted"));
        Assert.Equal(HttpStatusCode.NoContent, (await Delete("levels", structure.SchoolWideLevel.Id)).StatusCode);
    }

    [Theory]
    [InlineData("colleges", true)]
    [InlineData("colleges", false)]
    [InlineData("faculties", true)]
    [InlineData("faculties", false)]
    public async Task DeleteDetachesSoftDeletedOrInactiveUsersFromRemovedSubtree(string kind, bool isDeleted)
    {
        var structure = await CreateStructure();
        var (userId, _) = _factory.AddUser(UserRole.Student);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            var user = await db.Users.SingleAsync(x => x.Id == userId);
            user.IsDeleted = isDeleted;
            user.IsActive = false;
            user.CollegeId = structure.College.Id;
            user.FacultyId = structure.Faculty.Id;
            user.DepartmentId = structure.Department.Id;
            user.ProgrammeId = structure.Programme.Id;
            user.AcademicLevelId = structure.Level.Id;
            await db.SaveChangesAsync();
        }

        var itemId = kind == "colleges" ? structure.College.Id : structure.Faculty.Id;
        Assert.Equal(HttpStatusCode.NoContent, (await Delete(kind, itemId)).StatusCode);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        var detachedUser = await verifyDb.Users.SingleAsync(x => x.Id == userId);
        Assert.Equal(_factory.SchoolId, detachedUser.InstitutionId);
        Assert.Equal(isDeleted, detachedUser.IsDeleted);
        Assert.False(detachedUser.IsActive);
        if (kind == "colleges")
            Assert.Null(detachedUser.CollegeId);
        else
            Assert.Equal(structure.College.Id, detachedUser.CollegeId);
        Assert.Null(detachedUser.FacultyId);
        Assert.Null(detachedUser.DepartmentId);
        Assert.Null(detachedUser.ProgrammeId);
        Assert.Null(detachedUser.AcademicLevelId);
        if (kind == "colleges")
            Assert.False(await verifyDb.Colleges.AnyAsync(x => x.Id == structure.College.Id));
        else
            Assert.False(await verifyDb.Faculties.AnyAsync(x => x.Id == structure.Faculty.Id));
    }

    [Theory]
    [InlineData("user")]
    [InlineData("audience")]
    public async Task DeleteRejectsItemsReferencedByUsersOrContent(string reference)
    {
        var structure = await CreateStructure();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
            if (reference == "user")
            {
                var userId = _factory.AddUser(UserRole.Student).UserId;
                var user = await db.Users.SingleAsync(x => x.Id == userId);
                user.DepartmentId = structure.Department.Id;
            }
            else
            {
                var author = await db.Users.SingleAsync(x => x.Email == "author@example.test");
                db.ContentItems.Add(new ContentItem
                {
                    Title = "Department audience",
                    Body = "Content linked to the department",
                    SourceName = "School A",
                    AuthorId = author.Id,
                    Audiences =
                    [
                        new ContentAudience
                        {
                            InstitutionId = _factory.SchoolId,
                            DepartmentId = structure.Department.Id
                        }
                    ]
                });
            }
            await db.SaveChangesAsync();
        }

        var response = await Delete("colleges", structure.College.Id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        Assert.True(await verifyDb.Colleges.AnyAsync(x => x.Id == structure.College.Id));
        Assert.True(await verifyDb.Departments.AnyAsync(x => x.Id == structure.Department.Id));
        Assert.Empty(await verifyDb.AuditLogs.Where(x => x.Action == "SchoolStructureItemDeleted").ToListAsync());
    }

    [Fact]
    public async Task DeleteReturnsNotFoundForUnknownKindOrForeignSchoolItem()
    {
        var structure = await CreateStructure();

        Assert.Equal(HttpStatusCode.NotFound, (await Delete("unknown", structure.College.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync(
            $"/api/v1/admin/schools/{_factory.OtherSchoolId}/structure/colleges/{structure.College.Id}")).StatusCode);
    }

    private Task<HttpResponseMessage> Delete(string kind, Guid id) =>
        _client.DeleteAsync($"/api/v1/admin/schools/{_factory.SchoolId}/structure/{kind}/{id}");

    private async Task<(College College, Faculty Faculty, Department Department, Programme Programme,
        AcademicLevel Level, AcademicLevel SchoolWideLevel)> CreateStructure()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        var college = new College { InstitutionId = _factory.SchoolId, Name = "College", Code = "COL" };
        var faculty = new Faculty
        {
            InstitutionId = _factory.SchoolId,
            CollegeId = college.Id,
            Name = "Faculty",
            Code = "FAC"
        };
        var department = new Department
        {
            InstitutionId = _factory.SchoolId,
            FacultyId = faculty.Id,
            Name = "Department",
            Code = "DEP"
        };
        var programme = new Programme { InstitutionId = _factory.SchoolId, DepartmentId = department.Id, Name = "Programme", Code = "PROG" };
        var level = new AcademicLevel
        {
            InstitutionId = _factory.SchoolId,
            ProgrammeId = programme.Id,
            Name = "Programme level"
        };
        var schoolWideLevel = new AcademicLevel
        {
            InstitutionId = _factory.SchoolId,
            Name = "School-wide level"
        };
        db.AddRange(college, faculty, department, programme, level, schoolWideLevel);
        await db.SaveChangesAsync();
        return (college, faculty, department, programme, level, schoolWideLevel);
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }
}
