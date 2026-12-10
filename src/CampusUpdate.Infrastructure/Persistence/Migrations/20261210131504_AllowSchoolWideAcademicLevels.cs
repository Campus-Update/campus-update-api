using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CampusUpdate.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowSchoolWideAcademicLevels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AcademicLevels_Programmes_ProgrammeId",
                table: "AcademicLevels");

            migrationBuilder.AlterColumn<Guid>(
                name: "ProgrammeId",
                table: "AcademicLevels",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "InstitutionId",
                table: "AcademicLevels",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.Sql("UPDATE \"AcademicLevels\" AS level SET \"InstitutionId\" = department.\"InstitutionId\" FROM \"Programmes\" AS programme JOIN \"Departments\" AS department ON department.\"Id\" = programme.\"DepartmentId\" WHERE level.\"ProgrammeId\" = programme.\"Id\"");

            migrationBuilder.CreateIndex(
                name: "IX_AcademicLevels_InstitutionId_Name",
                table: "AcademicLevels",
                columns: new[] { "InstitutionId", "Name" },
                unique: true,
                filter: "\"ProgrammeId\" IS NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_AcademicLevels_Institutions_InstitutionId",
                table: "AcademicLevels",
                column: "InstitutionId",
                principalTable: "Institutions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_AcademicLevels_Programmes_ProgrammeId",
                table: "AcademicLevels",
                column: "ProgrammeId",
                principalTable: "Programmes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM \"AcademicLevels\" WHERE \"ProgrammeId\" IS NULL");

            migrationBuilder.DropForeignKey(
                name: "FK_AcademicLevels_Institutions_InstitutionId",
                table: "AcademicLevels");

            migrationBuilder.DropForeignKey(
                name: "FK_AcademicLevels_Programmes_ProgrammeId",
                table: "AcademicLevels");

            migrationBuilder.DropIndex(
                name: "IX_AcademicLevels_InstitutionId_Name",
                table: "AcademicLevels");

            migrationBuilder.DropColumn(
                name: "InstitutionId",
                table: "AcademicLevels");

            migrationBuilder.AlterColumn<Guid>(
                name: "ProgrammeId",
                table: "AcademicLevels",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_AcademicLevels_Programmes_ProgrammeId",
                table: "AcademicLevels",
                column: "ProgrammeId",
                principalTable: "Programmes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
