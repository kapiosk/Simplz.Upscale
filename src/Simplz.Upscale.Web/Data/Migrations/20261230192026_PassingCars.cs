using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Simplz.Upscale.Web.Data.Migrations;

/// <inheritdoc />
public partial class _20261230192026_PassingCars : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "Is360",
            table: "Videos",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "Cars",
            columns: table => new
            {
                VideoId = table.Column<Guid>(type: "uuid", nullable: false),
                Rows = table.Column<int>(type: "integer", nullable: false),
                Columns = table.Column<int>(type: "integer", nullable: false),
                Rate = table.Column<double>(type: "double precision", nullable: false),
                Top = table.Column<int>(type: "integer", nullable: false),
                Bottom = table.Column<int>(type: "integer", nullable: false),
                Left = table.Column<int>(type: "integer", nullable: false),
                Right = table.Column<int>(type: "integer", nullable: false),
                MinTravel = table.Column<int>(type: "integer", nullable: false),
                MaxJump = table.Column<int>(type: "integer", nullable: false),
                Version = table.Column<long>(type: "bigint", nullable: false),
                Shots = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Cars", x => x.VideoId);
                table.ForeignKey(
                    name: "FK_Cars_Videos_VideoId",
                    column: x => x.VideoId,
                    principalTable: "Videos",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Edits",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                VideoId = table.Column<Guid>(type: "uuid", nullable: false),
                Kind = table.Column<string>(type: "text", nullable: false),
                OtherId = table.Column<Guid>(type: "uuid", nullable: true),
                LensAngle = table.Column<int>(type: "integer", nullable: false),
                Together = table.Column<bool>(type: "boolean", nullable: false),
                Status = table.Column<string>(type: "text", nullable: false),
                Percent = table.Column<int>(type: "integer", nullable: false),
                Stage = table.Column<string>(type: "text", nullable: false),
                Error = table.Column<string>(type: "text", nullable: true),
                Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Seconds = table.Column<double>(type: "double precision", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Edits", x => x.Id);
                table.ForeignKey(
                    name: "FK_Edits_Videos_VideoId",
                    column: x => x.VideoId,
                    principalTable: "Videos",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Edits_OneOpen",
            table: "Edits",
            column: "VideoId",
            unique: true,
            filter: "\"Status\" IN ('Queued', 'Running')");

        migrationBuilder.CreateIndex(
            name: "IX_Edits_Status",
            table: "Edits",
            column: "Status");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Cars");

        migrationBuilder.DropTable(
            name: "Edits");

        migrationBuilder.DropColumn(
            name: "Is360",
            table: "Videos");
    }
}
