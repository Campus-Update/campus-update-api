using System.Security.Claims;
using System.Text.Json;
using CampusUpdate.Api.Contracts;
using CampusUpdate.Api.Notifications;
using CampusUpdate.Api.Schools;
using CampusUpdate.Domain.Content;
using CampusUpdate.Domain.Notifications;
using CampusUpdate.Domain.Users;
using CampusUpdate.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CampusUpdate.Api.Controllers;

[ApiController]
[Authorize(Roles = "LeadSchoolAdmin,SuperAdmin")]
[Route("api/v1/emergency-alerts")]
public sealed class EmergencyAlertsController(
    CampusUpdateDbContext db,
    NotificationDispatcher notifications) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<ContentResponse>> Create(
        CreateEmergencyAlertRequest request,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();
        var sender = await db.Users.AsNoTracking().Include(x => x.Institution)
            .SingleOrDefaultAsync(x => x.Id == userId && x.IsActive, cancellationToken);
        if (sender is null) return Unauthorized();
        if (!sender.Institution.IsActive)
            return BadRequest(new ProblemDetails { Title = "The institution is not active." });
        if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Body))
            return BadRequest(new ProblemDetails { Title = "An alert title and message are required." });
        if (!Enum.IsDefined(request.TargetAudience))
            return BadRequest(new ProblemDetails { Title = "targetAudience must be All, Students, or Staff." });

        var collegeId = request.CollegeId;
        var facultyId = request.FacultyId;
        var departmentId = request.DepartmentId;
        var programmeId = request.ProgrammeId;
        if (request.AcademicLevelId is not null)
        {
            var level = await db.AcademicLevels.AsNoTracking().Include(x => x.Programme)
                .SingleOrDefaultAsync(x => x.Id == request.AcademicLevelId && x.InstitutionId == sender.InstitutionId && x.IsActive, cancellationToken);
            if (level is null || (programmeId is not null && programmeId != level.ProgrammeId))
                return BadRequest(new ProblemDetails { Title = "The selected academic level is outside this institution or scope." });
            programmeId = level.ProgrammeId;
        }
        if (programmeId is not null)
        {
            var programme = await db.Programmes.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == programmeId && x.Department.InstitutionId == sender.InstitutionId && x.IsActive, cancellationToken);
            if (programme is null || (departmentId is not null && departmentId != programme.DepartmentId))
                return BadRequest(new ProblemDetails { Title = "The selected programme is outside this institution or scope." });
            departmentId = programme.DepartmentId;
        }
        if (departmentId is not null)
        {
            var department = await db.Departments.AsNoTracking().Include(x => x.Faculty)
                .SingleOrDefaultAsync(x => x.Id == departmentId && x.InstitutionId == sender.InstitutionId && x.IsActive, cancellationToken);
            if (department is null || (facultyId is not null && facultyId != department.FacultyId))
                return BadRequest(new ProblemDetails { Title = "The selected department is outside this institution or scope." });
            facultyId = sender.Institution.UsesFaculties ? department.FacultyId : null;
        }
        if (facultyId is not null)
        {
            var faculty = await db.Faculties.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == facultyId && x.InstitutionId == sender.InstitutionId && x.IsActive, cancellationToken);
            if (faculty is null || (collegeId is not null && collegeId != faculty.CollegeId))
                return BadRequest(new ProblemDetails { Title = "The selected faculty is outside this institution or scope." });
            collegeId = sender.Institution.UsesColleges ? faculty.CollegeId : null;
        }
        if (!await AcademicHierarchyValidator.IsValidAsync(db, sender.InstitutionId, facultyId,
                departmentId, programmeId, request.AcademicLevelId, cancellationToken, collegeId))
            return BadRequest(new ProblemDetails { Title = "The requested audience scope is invalid or inactive." });

        var audiences = (request.TargetAudience == TargetAudience.All
            ? new[] { TargetAudience.Students, TargetAudience.Staff }
            : new[] { request.TargetAudience })
            .Select(target => new ContentAudience
            {
                InstitutionId = sender.InstitutionId,
                CollegeId = collegeId,
                FacultyId = facultyId,
                DepartmentId = departmentId,
                ProgrammeId = programmeId,
                AcademicLevelId = request.AcademicLevelId,
                TargetAudience = target
            }).ToList();

        var now = DateTimeOffset.UtcNow;
        var item = new ContentItem
        {
            Title = request.Title.Trim(),
            Body = request.Body.Trim(),
            Summary = request.Summary?.Trim(),
            Category = "Emergency Alert",
            Type = ContentType.Announcement,
            Status = ContentStatus.Published,
            Urgency = UrgencyLevel.Urgent,
            SourceType = SourceType.Official,
            SourceName = sender.Institution.Name,
            AuthorId = sender.Id,
            IsEmergencyAlert = true,
            PublishedAt = now,
            Audiences = audiences
        };
        db.ContentItems.Add(item);
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = sender.Id,
            Action = "EmergencyAlertPublished",
            TargetId = item.Id,
            InstitutionId = sender.InstitutionId,
            Details = JsonSerializer.Serialize(new
            {
                targetType = "Content",
                actionTag = "Emergency alert",
                item.Title,
                request.TargetAudience,
                collegeId,
                facultyId,
                departmentId,
                programmeId,
                request.AcademicLevelId
            })
        });
        await db.SaveChangesAsync(cancellationToken);

        await notifications.QueuePublishedContentAsync(item, cancellationToken);

        var response = new ContentResponse(
            item.Id, item.Title, item.Body, item.Type, item.Status, item.Urgency, item.SourceType,
            item.SourceName, item.PublishedAt, item.Category, CreatedAt: item.CreatedAt, UpdatedAt: item.UpdatedAt,
            IsEmergencyAlert: true)
        {
            Audiences = item.Audiences.Select(a => new AudienceRequest(
                a.InstitutionId, a.FacultyId, a.DepartmentId, a.ProgrammeId,
                a.AcademicLevelId, a.TargetAudience, a.CollegeId)).ToArray()
        };
        return Created($"/api/v1/content/{item.Id}", response);
    }
}
