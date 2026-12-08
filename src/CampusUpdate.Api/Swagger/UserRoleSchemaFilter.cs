using System.Text.Json.Nodes;
using CampusUpdate.Domain.Users;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace CampusUpdate.Api.Swagger;

public sealed class UserRoleSchemaFilter : ISchemaFilter
{
    public void Apply(IOpenApiSchema openApiSchema, SchemaFilterContext context)
    {
        if (context.Type != typeof(UserRole)) return;
        if (openApiSchema is not OpenApiSchema schema) return;

        schema.Type = JsonSchemaType.String;
        schema.Enum = Enum.GetNames<UserRole>().Select(name => (JsonNode)JsonValue.Create(name)!).ToList();
        schema.Description = "Send role names as strings; the corresponding numeric codes are also accepted for backward compatibility. Responses serialize names. Stable numeric values: Student=0, Staff=1, SuperAdmin=3, LeadSchoolAdmin=4, FacultyAdmin=7, DepartmentAdmin=8, CollegeAdmin=10. Values 2, 5, 6, and 9 are retired and reserved.";
    }
}
