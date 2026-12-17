using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CampusUpdate.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CampusUpdateDbContext))]
[Migration("20261217120000_RetireApprovalWorkflows")]
public sealed class RetireApprovalWorkflows : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE "ContentItems" SET "Status" = 0 WHERE "Status" IN (1, 3);
            UPDATE "AcademicCalendars" SET "Status" = 'Draft' WHERE "Status" IN ('PendingApproval', 'Rejected');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Prior approval states cannot be reconstructed after normalization.
    }
}
