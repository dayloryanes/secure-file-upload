using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SecureFileUpload.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class DurableInspection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Attempts",
                table: "Uploads",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "CleanupPending",
                table: "Uploads",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "InspectionNote",
                table: "Uploads",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextAttemptUtc",
                table: "Uploads",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Uploads_Status_NextAttemptUtc_CreatedUtc",
                table: "Uploads",
                columns: new[] { "Status", "NextAttemptUtc", "CreatedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Uploads_Status_NextAttemptUtc_CreatedUtc",
                table: "Uploads");

            migrationBuilder.DropColumn(
                name: "Attempts",
                table: "Uploads");

            migrationBuilder.DropColumn(
                name: "CleanupPending",
                table: "Uploads");

            migrationBuilder.DropColumn(
                name: "InspectionNote",
                table: "Uploads");

            migrationBuilder.DropColumn(
                name: "NextAttemptUtc",
                table: "Uploads");
        }
    }
}
