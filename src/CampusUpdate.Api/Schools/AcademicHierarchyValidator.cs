using CampusUpdate.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CampusUpdate.Api.Schools;

internal static class AcademicHierarchyValidator
{
    public static async Task<bool> IsValidAsync(
        CampusUpdateDbContext db, Guid institutionId, Guid? facultyId, Guid? departmentId,
        Guid? programmeId, Guid? academicLevelId, CancellationToken cancellationToken, Guid? collegeId = null)
    {
        var school = await db.Institutions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == institutionId && x.IsActive, cancellationToken);
        if (school is null ||
            (!school.UsesColleges && collegeId is not null) ||
            (!school.UsesFaculties && facultyId is not null) ||
            (!school.UsesDepartments && departmentId is not null) ||
            (!school.UsesAcademicLevels && academicLevelId is not null))
            return false;

        if (collegeId is not null && !await db.Colleges.AnyAsync(
                x => x.Id == collegeId && x.InstitutionId == institutionId && x.IsActive, cancellationToken))
            return false;

        if (facultyId is not null && !await db.Faculties.AnyAsync(
                x => x.Id == facultyId && x.InstitutionId == institutionId && x.IsActive &&
                    (collegeId == null || x.CollegeId == collegeId) &&
                    (!school.UsesColleges || x.College == null || x.College.IsActive), cancellationToken))
            return false;

        if (departmentId is not null)
        {
            var departments = db.Departments.Where(x => x.Id == departmentId &&
                x.InstitutionId == institutionId && x.IsActive);
            if (school.UsesFaculties)
                departments = departments.Where(x => x.FacultyId == facultyId &&
                    (collegeId == null || x.Faculty!.CollegeId == collegeId) &&
                    (x.Faculty == null || x.Faculty.IsActive));
            if (!await departments.AnyAsync(cancellationToken)) return false;
        }

        if (programmeId is not null && !await db.Programmes.AnyAsync(
                x => x.Id == programmeId && x.InstitutionId == institutionId &&
                    x.DepartmentId == departmentId && x.IsActive, cancellationToken))
            return false;
        if (academicLevelId is not null && !await db.AcademicLevels.AnyAsync(
                x => x.Id == academicLevelId && x.InstitutionId == institutionId &&
                    x.ProgrammeId == programmeId && x.IsActive, cancellationToken))
            return false;
        return true;
    }
}
