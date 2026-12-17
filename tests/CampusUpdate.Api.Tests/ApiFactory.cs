using CampusUpdate.Api.Authentication;
using CampusUpdate.Api.Auth;
using CampusUpdate.Domain.Content;
using CampusUpdate.Domain.Schools;
using CampusUpdate.Domain.Users;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CampusUpdate.Api.Tests;

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    private readonly string _databaseName = Guid.NewGuid().ToString();
    public TestEmailSender EmailSender { get; } = new();
    public Guid SchoolId { get; } = Guid.NewGuid();
    public Guid OtherSchoolId { get; } = Guid.NewGuid();
    public Guid ForeignFacultyId { get; } = Guid.NewGuid();
    public Guid OwnCollegeId { get; } = Guid.NewGuid();
    public Guid OwnFacultyId { get; } = Guid.NewGuid();
    public Guid OwnDepartmentId { get; } = Guid.NewGuid();
    public Guid DraftId { get; } = Guid.NewGuid();
    public Guid PendingApprovalId { get; } = Guid.NewGuid();
    public Guid PendingEventId { get; } = Guid.NewGuid();
    public Guid ForeignPendingApprovalId { get; } = Guid.NewGuid();
    public Guid PublishedId { get; } = Guid.NewGuid();
    public Guid TargetedId { get; } = Guid.NewGuid();
    public Guid ForeignPublishedId { get; } = Guid.NewGuid();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = "Host=unused;Database=unused",
            ["Jwt:Key"] = "integration-test-signing-key-with-at-least-32-bytes"
        }));
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<CampusUpdateDbContext>();
            services.RemoveAll<DbContextOptions<CampusUpdateDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<CampusUpdateDbContext>>();
            services.AddDbContext<CampusUpdateDbContext>(options => options.UseInMemoryDatabase(_databaseName));
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(EmailSender);
            services.RemoveAll<CampusUpdate.Infrastructure.Media.IMediaStorage>();
            services.AddSingleton<CampusUpdate.Infrastructure.Media.IMediaStorage, TestMediaStorage>();
        });
    }

    public void Seed()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        if (db.Institutions.Any())
            return;
        var school = new Institution { Id = SchoolId, Name = "School A", Slug = "school-a" };
        var other = new Institution { Id = OtherSchoolId, Name = "School B", Slug = "school-b" };
        var faculty = new Faculty { Id = ForeignFacultyId, Name = "Foreign faculty", Code = "FOREIGN", Institution = other };
        var ownFaculty = new Faculty { Id = OwnFacultyId, Name = "Computing", Code = "COMP", Institution = school };
        var author = new AppUser
        {
            Email = "author@example.test",
            PasswordHash = "unused",
            FirstName = "Author",
            LastName = "Admin",
            Role = UserRole.LeadSchoolAdmin,
            Institution = other,
            FeedPreference = new FeedPreference()
        };
        db.AddRange(school, other, faculty, ownFaculty, author);
        db.ContentItems.AddRange(
            new ContentItem
            {
                Id = ForeignPublishedId,
                Title = "Foreign published news",
                Body = "Published",
                SourceName = "School B",
                Author = author,
                Status = ContentStatus.Published,
                Audiences = [new ContentAudience { Institution = other }]
            },
            new ContentItem
            {
                Id = DraftId,
                Title = "Private foreign draft",
                Body = "Private",
                SourceName = "School B",
                Author = author,
                Audiences = [new ContentAudience { Institution = other }]
            },
            new ContentItem
            {
                Id = PendingApprovalId,
                Title = "Pending campus news",
                Body = "Review this draft before publication.",
                Summary = "Pending summary",
                Category = "Academics",
                CoverImageUrl = "https://media.example.test/pending.png",
                SourceName = "School A",
                Author = author,
                Status = ContentStatus.PendingApproval,
                Audiences = [new ContentAudience { Institution = school, TargetAudience = TargetAudience.Students }]
            },
            new ContentItem
            {
                Id = PendingEventId,
                Title = "Pending campus event",
                Body = "Review event details.",
                SourceName = "School A",
                Author = author,
                Type = ContentType.Event,
                Status = ContentStatus.PendingApproval,
                EventStartsAt = DateTimeOffset.UtcNow.AddDays(2),
                EventLocation = "Main auditorium",
                Audiences = [new ContentAudience { Institution = school }]
            },
            new ContentItem
            {
                Id = ForeignPendingApprovalId,
                Title = "Pending School B news",
                Body = "Review this foreign item.",
                SourceName = "School B",
                Author = author,
                Status = ContentStatus.PendingApproval,
                Audiences = [new ContentAudience { Institution = other }]
            },
            new ContentItem
            {
                Id = PublishedId,
                Title = "Campus news",
                Body = "Published",
                SourceName = "School A",
                Author = author,
                Status = ContentStatus.Published,
                Audiences = [new ContentAudience { Institution = school }]
            },
            new ContentItem
            {
                Id = TargetedId,
                Title = "Faculty news",
                Body = "Published",
                SourceName = "School A",
                Author = author,
                Status = ContentStatus.Published,
                Audiences = [new ContentAudience { Institution = school, Faculty = ownFaculty }]
            });
        db.SaveChanges();
    }

    public (Guid UserId, string Token) AddUser(UserRole role, Guid? schoolId = null, bool canPublishInstitutionWide = false)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CampusUpdateDbContext>();
        if (role == UserRole.DepartmentAdmin && !db.Departments.Any(x => x.Id == OwnDepartmentId))
        {
            db.Departments.Add(new Department
            {
                Id = OwnDepartmentId,
                Name = "Computer Science",
                Code = "CS",
                InstitutionId = SchoolId,
                FacultyId = OwnFacultyId
            });
            db.SaveChanges();
        }
        var user = new AppUser
        {
            Email = $"{Guid.NewGuid()}@example.test",
            PasswordHash = "unused",
            FirstName = "Test",
            LastName = role.ToString(),
            Role = role,
            InstitutionId = schoolId ?? SchoolId,
            CollegeId = role == UserRole.CollegeAdmin ? OwnCollegeId : null,
            FacultyId = role is UserRole.FacultyAdmin or UserRole.DepartmentAdmin ? OwnFacultyId : null,
            DepartmentId = role == UserRole.DepartmentAdmin ? OwnDepartmentId : null,
            AdminPermissions = new AdminPermissions
            {
                CanPublish = role is UserRole.FacultyAdmin or UserRole.DepartmentAdmin,
                CanPublishInstitutionWide = canPublishInstitutionWide
            },
            FeedPreference = new FeedPreference()
        };
        db.Users.Add(user);
        db.SaveChanges();
        return (user.Id, scope.ServiceProvider.GetRequiredService<ITokenService>().Create(user).AccessToken);
    }
}

public sealed class TestEmailSender : IEmailSender
{
    public string? LastPasswordResetCode { get; private set; }
    public int PasswordResetSendCount { get; private set; }
    public string? LastLeadAdminSetupCode { get; private set; }
    public int LeadAdminSetupSendCount { get; private set; }
    public string? LastAdministratorInvitationCode { get; private set; }
    public int AdministratorInvitationSendCount { get; private set; }
    public Task SendVerificationAsync(string email, string code, CancellationToken ct) => Task.CompletedTask;
    public Task SendPasswordResetAsync(string email, string code, CancellationToken ct)
    {
        LastPasswordResetCode = code;
        PasswordResetSendCount++;
        return Task.CompletedTask;
    }
    public Task SendLeadAdminPasswordSetupAsync(string email, string code, CancellationToken ct)
    {
        LastLeadAdminSetupCode = code;
        LeadAdminSetupSendCount++;
        return Task.CompletedTask;
    }
    public Task SendAdministratorInvitationAsync(string email, string firstName, UserRole role, string code, CancellationToken ct)
    {
        LastAdministratorInvitationCode = code;
        AdministratorInvitationSendCount++;
        return Task.CompletedTask;
    }
}

public sealed class TestMediaStorage : CampusUpdate.Infrastructure.Media.IMediaStorage
{
    public Dictionary<string, byte[]> Files { get; } = [];
    public async Task<CampusUpdate.Infrastructure.Media.StoredMedia> UploadAsync(Stream content, string objectKey, string contentType, long sizeBytes, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, ct);
        Files[objectKey] = buffer.ToArray();
        return new(objectKey, contentType, sizeBytes);
    }
    public Task<string> CreateDownloadUrlAsync(string objectKey, TimeSpan lifetime, CancellationToken ct) => Task.FromResult($"https://media.example.test/{objectKey}?signed=test");
    public Task DeleteAsync(string objectKey, CancellationToken ct)
    {
        Files.Remove(objectKey);
        return Task.CompletedTask;
    }
}
