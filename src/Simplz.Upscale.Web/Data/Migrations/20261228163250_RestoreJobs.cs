using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Simplz.Upscale.Web.Data.Migrations;

/// <inheritdoc />
public partial class _20261228163250_RestoreJobs : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsPreview",
            table: "Videos",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<Guid>(
            name: "SourceId",
            table: "Videos",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Jobs",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                VideoId = table.Column<Guid>(type: "uuid", nullable: false),
                Settings = table.Column<string>(type: "text", nullable: false),
                PreviewAt = table.Column<double>(type: "double precision", nullable: true),
                Status = table.Column<string>(type: "text", nullable: false),
                Percent = table.Column<int>(type: "integer", nullable: false),
                Stage = table.Column<string>(type: "text", nullable: false),
                Error = table.Column<string>(type: "text", nullable: true),
                ResultId = table.Column<Guid>(type: "uuid", nullable: true),
                Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Started = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                LastSeen = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Jobs", x => x.Id);
                table.ForeignKey(
                    name: "FK_Jobs_Videos_ResultId",
                    column: x => x.ResultId,
                    principalTable: "Videos",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_Jobs_Videos_VideoId",
                    column: x => x.VideoId,
                    principalTable: "Videos",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Videos_SourceId",
            table: "Videos",
            column: "SourceId");

        migrationBuilder.CreateIndex(
            name: "IX_Jobs_ResultId",
            table: "Jobs",
            column: "ResultId");

        migrationBuilder.CreateIndex(
            name: "IX_Jobs_Status",
            table: "Jobs",
            column: "Status");

        migrationBuilder.CreateIndex(
            name: "IX_Jobs_VideoId",
            table: "Jobs",
            column: "VideoId");

        migrationBuilder.AddForeignKey(
            name: "FK_Videos_Videos_SourceId",
            table: "Videos",
            column: "SourceId",
            principalTable: "Videos",
            principalColumn: "Id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Videos_Videos_SourceId",
            table: "Videos");

        migrationBuilder.DropTable(
            name: "Jobs");

        migrationBuilder.DropIndex(
            name: "IX_Videos_SourceId",
            table: "Videos");

        migrationBuilder.DropColumn(
            name: "IsPreview",
            table: "Videos");

        migrationBuilder.DropColumn(
            name: "SourceId",
            table: "Videos");
    }
}
