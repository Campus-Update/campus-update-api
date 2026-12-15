using CampusUpdate.Domain.Schools;
using Microsoft.EntityFrameworkCore;

namespace CampusUpdate.Api.Contracts;

public static class SchoolStructureResponses
{
    public static SchoolStructureSettingsResponse Settings(Institution school) => new(
        school.UsesColleges, school.UsesFaculties, school.UsesDepartments, school.UsesAcademicLevels);

    public static IQueryable<Institution> WithStructure(this IQueryable<Institution> institutions) => institutions
        .Include(x => x.Colleges)
        .Include(x => x.Levels)
        .Include(x => x.Programmes).ThenInclude(x => x.Levels)
        .Include(x => x.Faculties).ThenInclude(x => x.Departments).ThenInclude(x => x.Programmes).ThenInclude(x => x.Levels)
        .Include(x => x.Departments).ThenInclude(x => x.Programmes).ThenInclude(x => x.Levels)
        .AsSplitQuery();

    public static InstitutionResponse Public(Institution school) => new(
        school.Id, school.Name, school.Slug, school.Acronym, school.LogoUrl,
        school.UsesFaculties ? Faculties(school, activeOnly: true, respectSettings: true) : [])
    {
        Levels = school.UsesAcademicLevels ? Levels(school, activeOnly: true) : [],
        Colleges = school.UsesColleges ? Colleges(school, activeOnly: true) : [],
        Departments = school.UsesDepartments ? DirectDepartments(school, activeOnly: true, respectSettings: true) : [],
        Programmes = SchoolWideProgrammes(school, activeOnly: true, hideLevels: !school.UsesAcademicLevels),
        StructureSettings = Settings(school)
    };

    public static InstitutionAdminResponse Admin(Institution school) => new(
        school.Id, school.Name, school.Slug, school.Acronym, school.LogoUrl,
        school.IsActive, Faculties(school, activeOnly: false))
    {
        Levels = Levels(school, activeOnly: false),
        Colleges = Colleges(school, activeOnly: false),
        Departments = DirectDepartments(school, activeOnly: false),
        Programmes = SchoolWideProgrammes(school, activeOnly: false),
        StructureSettings = Settings(school)
    };

    public static AcademicLevelResponse[] Levels(Institution school, bool activeOnly) => school.Levels
        .Where(level => level.ProgrammeId == null && (!activeOnly || level.IsActive))
        .OrderBy(level => level.SortOrder).ThenBy(level => level.Name)
        .Select(level => new AcademicLevelResponse(level.Id, level.Name, level.SortOrder)
        { IsActive = level.IsActive }).ToArray();

    public static ProgrammeResponse[] SchoolWideProgrammes(Institution school, bool activeOnly, bool hideLevels = false) => school.Programmes
        .Where(programme => programme.DepartmentId == null && (!activeOnly || programme.IsActive))
        .OrderBy(programme => programme.Name)
        .Select(programme => new ProgrammeResponse(programme.Id, programme.Name, programme.Code,
            programme.Levels.Where(level => !hideLevels && (!activeOnly || level.IsActive)).OrderBy(level => level.SortOrder)
                .Select(level => new AcademicLevelResponse(level.Id, level.Name, level.SortOrder)
                { IsActive = level.IsActive }).ToArray())
        { IsActive = programme.IsActive }).ToArray();

    public static CollegeResponse[] Colleges(Institution school, bool activeOnly) => school.Colleges
        .Where(x => !activeOnly || x.IsActive)
        .OrderBy(x => x.Name)
        .Select(x => new CollegeResponse(x.Id, x.Name, x.Code, x.IsActive)).ToArray();

    public static FacultyResponse[] Faculties(Institution school, bool activeOnly, bool respectSettings = false) => school.Faculties
        .Where(x => !activeOnly || (x.IsActive && (respectSettings && !school.UsesColleges ||
            x.CollegeId == null || school.Colleges.Any(c => c.Id == x.CollegeId && c.IsActive))))
        .OrderBy(x => x.Name)
        .Select(x => new FacultyResponse(x.Id, x.Name, x.Code,
            x.Departments.Where(d => (!respectSettings || school.UsesDepartments) && (!activeOnly || d.IsActive)).OrderBy(d => d.Name)
                .Select(d => Department(d, activeOnly, respectSettings && !school.UsesAcademicLevels)).ToArray())
        { IsActive = x.IsActive, CollegeId = respectSettings && !school.UsesColleges ? null : x.CollegeId }).ToArray();

    public static DepartmentResponse[] DirectDepartments(Institution school, bool activeOnly, bool respectSettings = false) => school.Departments
        .Where(x => (x.FacultyId == null || (respectSettings && !school.UsesFaculties)) && (!activeOnly || x.IsActive))
        .OrderBy(x => x.Name).Select(x => Department(x, activeOnly, respectSettings && !school.UsesAcademicLevels,
            respectSettings && !school.UsesFaculties)).ToArray();

    private static DepartmentResponse Department(Department department, bool activeOnly, bool hideLevels = false,
        bool hideFaculty = false) => new(
        department.Id, department.Name, department.Code,
        department.Programmes.Where(x => !activeOnly || x.IsActive).OrderBy(x => x.Name)
            .Select(x => new ProgrammeResponse(x.Id, x.Name, x.Code,
                x.Levels.Where(level => !hideLevels && (!activeOnly || level.IsActive)).OrderBy(level => level.SortOrder)
                    .Select(level => new AcademicLevelResponse(level.Id, level.Name, level.SortOrder)
                    { IsActive = level.IsActive }).ToArray())
            { IsActive = x.IsActive, DepartmentId = department.Id }).ToArray())
        { IsActive = department.IsActive, FacultyId = hideFaculty ? null : department.FacultyId };
}
