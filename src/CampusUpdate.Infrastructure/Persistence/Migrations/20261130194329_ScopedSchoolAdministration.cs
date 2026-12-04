using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CampusUpdate.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ScopedSchoolAdministration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Departments_Faculties_FacultyId",
                table: "Departments");

            migrationBuilder.DropIndex(
                name: "IX_Departments_FacultyId_Code",
                table: "Departments");

            migrationBuilder.AddColumn<bool>(
                name: "AdminPermissions_CanApprove",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AdminPermissions_CanBroadcastEmergency",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AdminPermissions_CanCreate",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AdminPermissions_CanEdit",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AdminPermissions_CanManage",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AdminPermissions_CanPublish",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AdminPermissions_CanPublishInstitutionWide",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AdminPermissions_CanPublishUrgent",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "Programmes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "CollegeId",
                table: "Faculties",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "Faculties",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AlterColumn<Guid>(
                name: "FacultyId",
                table: "Departments",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "InstitutionId",
                table: "Departments",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "Departments",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "AcademicLevels",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Preserve existing live structure while introducing configurable active flags.
            migrationBuilder.Sql("UPDATE \"Faculties\" SET \"IsActive\" = TRUE");
            migrationBuilder.Sql("UPDATE \"Departments\" SET \"IsActive\" = TRUE, \"InstitutionId\" = f.\"InstitutionId\" FROM \"Faculties\" f WHERE \"Departments\".\"FacultyId\" = f.\"Id\"");
            migrationBuilder.Sql("UPDATE \"Programmes\" SET \"IsActive\" = TRUE");
            migrationBuilder.Sql("UPDATE \"AcademicLevels\" SET \"IsActive\" = TRUE");
            migrationBuilder.Sql("UPDATE \"Users\" SET \"IsActive\" = FALSE WHERE \"Role\" IN (5, 6)");
            migrationBuilder.Sql("UPDATE \"Users\" SET \"AdminPermissions_CanCreate\" = TRUE, \"AdminPermissions_CanEdit\" = TRUE WHERE \"Role\" IN (4, 7, 8, 9)");

            migrationBuilder.CreateTable(
                name: "Colleges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    InstitutionId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Colleges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Colleges_Institutions_InstitutionId",
                        column: x => x.InstitutionId,
                        principalTable: "Institutions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Faculties_CollegeId",
                table: "Faculties",
                column: "CollegeId");

            migrationBuilder.CreateIndex(
                name: "IX_Departments_FacultyId",
                table: "Departments",
                column: "FacultyId");

            migrationBuilder.CreateIndex(
                name: "IX_Departments_InstitutionId_Code",
                table: "Departments",
                columns: new[] { "InstitutionId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Colleges_InstitutionId_Code",
                table: "Colleges",
                columns: new[] { "InstitutionId", "Code" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Departments_Faculties_FacultyId",
                table: "Departments",
                column: "FacultyId",
                principalTable: "Faculties",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Departments_Institutions_InstitutionId",
                table: "Departments",
                column: "InstitutionId",
                principalTable: "Institutions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Faculties_Colleges_CollegeId",
                table: "Faculties",
                column: "CollegeId",
                principalTable: "Colleges",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Departments_Faculties_FacultyId",
                table: "Departments");

            migrationBuilder.DropForeignKey(
                name: "FK_Departments_Institutions_InstitutionId",
                table: "Departments");

            migrationBuilder.DropForeignKey(
                name: "FK_Faculties_Colleges_CollegeId",
                table: "Faculties");

            migrationBuilder.DropTable(
                name: "Colleges");

            migrationBuilder.DropIndex(
                name: "IX_Faculties_CollegeId",
                table: "Faculties");

            migrationBuilder.DropIndex(
                name: "IX_Departments_FacultyId",
                table: "Departments");

            migrationBuilder.DropIndex(
                name: "IX_Departments_InstitutionId_Code",
                table: "Departments");

            migrationBuilder.DropColumn(
                name: "AdminPermissions_CanApprove",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "AdminPermissions_CanBroadcastEmergency",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "AdminPermissions_CanCreate",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "AdminPermissions_CanEdit",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "AdminPermissions_CanManage",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "AdminPermissions_CanPublish",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "AdminPermissions_CanPublishInstitutionWide",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "AdminPermissions_CanPublishUrgent",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "Programmes");

            migrationBuilder.DropColumn(
                name: "CollegeId",
                table: "Faculties");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "Faculties");

            migrationBuilder.DropColumn(
                name: "InstitutionId",
                table: "Departments");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "Departments");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "AcademicLevels");

            migrationBuilder.AlterColumn<Guid>(
                name: "FacultyId",
                table: "Departments",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Departments_FacultyId_Code",
                table: "Departments",
                columns: new[] { "FacultyId", "Code" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Departments_Faculties_FacultyId",
                table: "Departments",
                column: "FacultyId",
                principalTable: "Faculties",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
