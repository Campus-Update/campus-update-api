using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CampusUpdate.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProductionContractAndScopedRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CollegeId",
                table: "Users",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsSuspended",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SuspendedAt",
                table: "Users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SuspensionReason",
                table: "Users",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AdvertiserEmail",
                table: "ContentItems",
                type: "character varying(320)",
                maxLength: 320,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AdvertiserPhone",
                table: "ContentItems",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CampaignEndsAt",
                table: "ContentItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CampaignStartsAt",
                table: "ContentItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CollegeId",
                table: "ContentAudiences",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SubmittedAt",
                table: "AcademicCalendars",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Users_CollegeId",
                table: "Users",
                column: "CollegeId");

            migrationBuilder.CreateIndex(
                name: "IX_ContentAudiences_CollegeId",
                table: "ContentAudiences",
                column: "CollegeId");

            migrationBuilder.CreateIndex(
                name: "IX_AcademicCalendars_SubmittedAt",
                table: "AcademicCalendars",
                column: "SubmittedAt");

            migrationBuilder.AddForeignKey(
                name: "FK_ContentAudiences_Colleges_CollegeId",
                table: "ContentAudiences",
                column: "CollegeId",
                principalTable: "Colleges",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Users_Colleges_CollegeId",
                table: "Users",
                column: "CollegeId",
                principalTable: "Colleges",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Retired CourseRep accounts must be reassigned to a supported scoped role.
            migrationBuilder.Sql("UPDATE \"Users\" SET \"IsActive\" = FALSE, \"RefreshTokenHash\" = NULL, \"RefreshTokenExpiresAt\" = NULL WHERE \"Role\" = 9");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ContentAudiences_Colleges_CollegeId",
                table: "ContentAudiences");

            migrationBuilder.DropForeignKey(
                name: "FK_Users_Colleges_CollegeId",
                table: "Users");

            migrationBuilder.DropIndex(
                name: "IX_Users_CollegeId",
                table: "Users");

            migrationBuilder.DropIndex(
                name: "IX_ContentAudiences_CollegeId",
                table: "ContentAudiences");

            migrationBuilder.DropIndex(
                name: "IX_AcademicCalendars_SubmittedAt",
                table: "AcademicCalendars");

            migrationBuilder.DropColumn(
                name: "CollegeId",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "IsSuspended",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "SuspendedAt",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "SuspensionReason",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "AdvertiserEmail",
                table: "ContentItems");

            migrationBuilder.DropColumn(
                name: "AdvertiserPhone",
                table: "ContentItems");

            migrationBuilder.DropColumn(
                name: "CampaignEndsAt",
                table: "ContentItems");

            migrationBuilder.DropColumn(
                name: "CampaignStartsAt",
                table: "ContentItems");

            migrationBuilder.DropColumn(
                name: "CollegeId",
                table: "ContentAudiences");

            migrationBuilder.DropColumn(
                name: "SubmittedAt",
                table: "AcademicCalendars");
        }
    }
}
