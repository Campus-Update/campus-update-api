using CampusUpdate.Domain.Schools;
using Microsoft.EntityFrameworkCore;

namespace CampusUpdate.Api.Contracts;

public static class SchoolStructureResponses
{
    public static IQueryable<Institution> WithStructure(this IQueryable<Institution> institutions) => institutions
        .Include(x => x.Colleges)
        .Include(x => x.Faculties).ThenInclude(x => x.Departments).ThenInclude(x => x.Programmes).ThenInclude(x => x.Levels)
        .Include(x => x.Departments).ThenInclude(x => x.Programmes).ThenInclude(x => x.Levels)
        .AsSplitQuery();

    public static InstitutionResponse Public(Institution school) => new(
        school.Id, school.Name, school.Slug, school.Acronym, school.LogoUrl,
        Faculties(school, activeOnly: true))
    {
        Colleges = Colleges(school, activeOnly: true),
        Departments = DirectDepartments(school, activeOnly: true)
    };

    public static InstitutionAdminResponse Admin(Institution school) => new(
        school.Id, school.Name, school.Slug, school.Acronym, school.LogoUrl,
        school.IsActive, Faculties(school, activeOnly: false))
    {
        Colleges = Colleges(school, activeOnly: false),
        Departments = DirectDepartments(school, activeOnly: false)
    };

    public static CollegeResponse[] Colleges(Institution school, bool activeOnly) => school.Colleges
        .Where(x => !activeOnly || x.IsActive)
        .OrderBy(x => x.Name)
        .Select(x => new CollegeResponse(x.Id, x.Name, x.Code, x.IsActive)).ToArray();

    public static FacultyResponse[] Faculties(Institution school, bool activeOnly) => school.Faculties
        .Where(x => !activeOnly || (x.IsActive && (x.CollegeId == null || school.Colleges.Any(c => c.Id == x.CollegeId && c.IsActive))))
        .OrderBy(x => x.Name)
        .Select(x => new FacultyResponse(x.Id, x.Name, x.Code,
            x.Departments.Where(d => !activeOnly || d.IsActive).OrderBy(d => d.Name)
                .Select(d => Department(d, activeOnly)).ToArray())
        { IsActive = x.IsActive, CollegeId = x.CollegeId }).ToArray();

    public static DepartmentResponse[] DirectDepartments(Institution school, bool activeOnly) => school.Departments
        .Where(x => x.FacultyId == null && (!activeOnly || x.IsActive))
        .OrderBy(x => x.Name).Select(x => Department(x, activeOnly)).ToArray();

    private static DepartmentResponse Department(Department department, bool activeOnly) => new(
        department.Id, department.Name, department.Code,
        department.Programmes.Where(x => !activeOnly || x.IsActive).OrderBy(x => x.Name)
            .Select(x => new ProgrammeResponse(x.Id, x.Name, x.Code,
                x.Levels.Where(level => !activeOnly || level.IsActive).OrderBy(level => level.SortOrder)
                    .Select(level => new AcademicLevelResponse(level.Id, level.Name, level.SortOrder)
                    { IsActive = level.IsActive }).ToArray())
            { IsActive = x.IsActive }).ToArray())
    { IsActive = department.IsActive, FacultyId = department.FacultyId };
}
