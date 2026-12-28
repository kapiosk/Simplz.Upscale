using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Simplz.Upscale.Web.Data.Migrations;

/// <inheritdoc />
public partial class _20261228214713_PlansAlbumsBackups : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Taken",
            table: "Videos",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "Notified",
            table: "Jobs",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "JobsSeen",
            table: "AspNetUsers",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "NotifyEmail",
            table: "AspNetUsers",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "NotifyTopic",
            table: "AspNetUsers",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "SiteUrl",
            table: "AspNetUsers",
            type: "text",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Deleted",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                When = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Deleted", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Offers",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Kind = table.Column<string>(type: "text", nullable: false),
                Amount = table.Column<int>(type: "integer", nullable: false),
                PriceCents = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Offers", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Purchases",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<string>(type: "text", nullable: false),
                Kind = table.Column<string>(type: "text", nullable: false),
                Amount = table.Column<int>(type: "integer", nullable: false),
                PriceCents = table.Column<int>(type: "integer", nullable: false),
                Currency = table.Column<string>(type: "text", nullable: false),
                SessionId = table.Column<string>(type: "text", nullable: false),
                SubscriptionId = table.Column<string>(type: "text", nullable: true),
                Status = table.Column<string>(type: "text", nullable: false),
                Ends = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Purchases", x => x.Id);
                table.ForeignKey(
                    name: "FK_Purchases_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Tags",
            columns: table => new
            {
                VideoId = table.Column<Guid>(type: "uuid", nullable: false),
                Kind = table.Column<string>(type: "text", nullable: false),
                Name = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Tags", x => new { x.VideoId, x.Kind, x.Name });
                table.ForeignKey(
                    name: "FK_Tags_Videos_VideoId",
                    column: x => x.VideoId,
                    principalTable: "Videos",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Purchases_Status",
            table: "Purchases",
            column: "Status");

        migrationBuilder.CreateIndex(
            name: "IX_Purchases_UserId",
            table: "Purchases",
            column: "UserId");

        // Nobody wants news about jobs that ended before notifications existed.
        migrationBuilder.Sql("""UPDATE "Jobs" SET "Notified" = TRUE WHERE "Status" IN ('Done', 'Failed', 'Cancelled')""");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Deleted");

        migrationBuilder.DropTable(
            name: "Offers");

        migrationBuilder.DropTable(
            name: "Purchases");

        migrationBuilder.DropTable(
            name: "Tags");

        migrationBuilder.DropColumn(
            name: "Taken",
            table: "Videos");

        migrationBuilder.DropColumn(
            name: "Notified",
            table: "Jobs");

        migrationBuilder.DropColumn(
            name: "JobsSeen",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "NotifyEmail",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "NotifyTopic",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "SiteUrl",
            table: "AspNetUsers");
    }
}
