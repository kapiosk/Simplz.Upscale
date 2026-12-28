using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Simplz.Upscale.Web.Data.Migrations;

/// <inheritdoc />
public partial class _20261228205204_Credits : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<double>(
            name: "Seconds",
            table: "Jobs",
            type: "double precision",
            nullable: false,
            defaultValue: 0.0);

        migrationBuilder.AddColumn<int>(
            name: "MonthlyMinutes",
            table: "AspNetUsers",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ReferralCode",
            table: "AspNetUsers",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "ReferralRewarded",
            table: "AspNetUsers",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "ReferredById",
            table: "AspNetUsers",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "StorageGB",
            table: "AspNetUsers",
            type: "integer",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Credits",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<string>(type: "text", nullable: false),
                JobId = table.Column<Guid>(type: "uuid", nullable: true),
                Minutes = table.Column<decimal>(type: "numeric(12,1)", precision: 12, scale: 1, nullable: false),
                FromAllowance = table.Column<decimal>(type: "numeric(12,1)", precision: 12, scale: 1, nullable: false),
                Extra = table.Column<decimal>(type: "numeric(12,1)", precision: 12, scale: 1, nullable: false),
                Note = table.Column<string>(type: "text", nullable: false),
                Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Credits", x => x.Id);
                table.ForeignKey(
                    name: "FK_Credits_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Policies",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false),
                CreditsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                MonthlyMinutes = table.Column<int>(type: "integer", nullable: false),
                StorageGB = table.Column<int>(type: "integer", nullable: true),
                ReferralsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                NewMemberMinutes = table.Column<int>(type: "integer", nullable: false),
                ReferrerMinutes = table.Column<int>(type: "integer", nullable: false),
                MaxReferrals = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Policies", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AspNetUsers_ReferralCode",
            table: "AspNetUsers",
            column: "ReferralCode",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_AspNetUsers_ReferredById",
            table: "AspNetUsers",
            column: "ReferredById");

        migrationBuilder.CreateIndex(
            name: "IX_Credits_JobId",
            table: "Credits",
            column: "JobId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Credits_UserId_Created",
            table: "Credits",
            columns: new[] { "UserId", "Created" });

        migrationBuilder.AddForeignKey(
            name: "FK_AspNetUsers_AspNetUsers_ReferredById",
            table: "AspNetUsers",
            column: "ReferredById",
            principalTable: "AspNetUsers",
            principalColumn: "Id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_AspNetUsers_AspNetUsers_ReferredById",
            table: "AspNetUsers");

        migrationBuilder.DropTable(
            name: "Credits");

        migrationBuilder.DropTable(
            name: "Policies");

        migrationBuilder.DropIndex(
            name: "IX_AspNetUsers_ReferralCode",
            table: "AspNetUsers");

        migrationBuilder.DropIndex(
            name: "IX_AspNetUsers_ReferredById",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "Seconds",
            table: "Jobs");

        migrationBuilder.DropColumn(
            name: "MonthlyMinutes",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "ReferralCode",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "ReferralRewarded",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "ReferredById",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "StorageGB",
            table: "AspNetUsers");
    }
}
