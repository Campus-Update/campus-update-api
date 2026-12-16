using CampusUpdate.Domain.Content;

namespace CampusUpdate.Domain.Users;

public static class UserRolePermissions
{
    public static bool IsInstitutionAdministrator(this UserRole role) =>
        role is UserRole.LeadSchoolAdmin or UserRole.CollegeAdmin or UserRole.FacultyAdmin or UserRole.DepartmentAdmin;

    public static bool CanManageContent(this UserRole role, ContentType type) =>
        role is UserRole.SuperAdmin or UserRole.LeadSchoolAdmin or UserRole.CollegeAdmin or UserRole.FacultyAdmin or UserRole.DepartmentAdmin;

    public static bool CanManageCalendars(this UserRole role) =>
        role is UserRole.SuperAdmin or UserRole.LeadSchoolAdmin;

    public static bool CanManageCalendars(this AppUser user) =>
        user.Role.CanManageCalendars() ||
        (user.Role.IsInstitutionAdministrator() && user.AdminPermissions.CanPublish);
}
