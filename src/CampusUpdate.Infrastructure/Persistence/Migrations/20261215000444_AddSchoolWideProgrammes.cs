using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CampusUpdate.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSchoolWideProgrammes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Programmes_Departments_DepartmentId",
                table: "Programmes");

            migrationBuilder.AlterColumn<Guid>(
                name: "DepartmentId",
                table: "Programmes",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "InstitutionId",
                table: "Programmes",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE "Programmes" AS programme
                SET "InstitutionId" = department."InstitutionId"
                FROM "Departments" AS department
                WHERE programme."DepartmentId" = department."Id";
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "InstitutionId",
                table: "Programmes",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Programmes_InstitutionId_Code",
                table: "Programmes",
                columns: new[] { "InstitutionId", "Code" },
                unique: true,
                filter: "\"DepartmentId\" IS NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Programmes_Departments_DepartmentId",
                table: "Programmes",
                column: "DepartmentId",
                principalTable: "Departments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Programmes_Institutions_InstitutionId",
                table: "Programmes",
                column: "InstitutionId",
                principalTable: "Institutions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Programmes_Departments_DepartmentId",
                table: "Programmes");

            migrationBuilder.DropForeignKey(
                name: "FK_Programmes_Institutions_InstitutionId",
                table: "Programmes");

            migrationBuilder.DropIndex(
                name: "IX_Programmes_InstitutionId_Code",
                table: "Programmes");

            migrationBuilder.DropColumn(
                name: "InstitutionId",
                table: "Programmes");

            migrationBuilder.AlterColumn<Guid>(
                name: "DepartmentId",
                table: "Programmes",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Programmes_Departments_DepartmentId",
                table: "Programmes",
                column: "DepartmentId",
                principalTable: "Departments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
