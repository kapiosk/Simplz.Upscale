using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Simplz.Upscale.Web.Data.Migrations;

/// <inheritdoc />
public partial class _20261231024924_Projects : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Edits_OneOpen",
            table: "Edits");

        migrationBuilder.AddColumn<string>(
            name: "Kind",
            table: "Videos",
            type: "text",
            nullable: false,
            defaultValue: "Video");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "Ended",
            table: "Edits",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Plan",
            table: "Edits",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "ProjectId",
            table: "Edits",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Quality",
            table: "Edits",
            type: "text",
            nullable: false,
            defaultValue: "Standard");

        migrationBuilder.AddColumn<Guid>(
            name: "ResultId",
            table: "Edits",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Work",
            table: "Edits",
            type: "double precision",
            nullable: false,
            defaultValue: 0.0);

        migrationBuilder.CreateTable(
            name: "Projects",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                OwnerId = table.Column<string>(type: "text", nullable: false),
                Title = table.Column<string>(type: "text", nullable: false),
                Data = table.Column<string>(type: "text", nullable: false),
                Before = table.Column<List<string>>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                Version = table.Column<int>(type: "integer", nullable: false),
                Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Changed = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Projects", x => x.Id);
                table.ForeignKey(
                    name: "FK_Projects_AspNetUsers_OwnerId",
                    column: x => x.OwnerId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Edits_OneOpen",
            table: "Edits",
            column: "VideoId",
            unique: true,
            filter: "\"Status\" IN ('Queued', 'Running') AND \"ProjectId\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Edits_OneOpenProject",
            table: "Edits",
            column: "ProjectId",
            unique: true,
            filter: "\"Status\" IN ('Queued', 'Running') AND \"ProjectId\" IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Edits_ResultId",
            table: "Edits",
            column: "ResultId");

        migrationBuilder.CreateIndex(
            name: "IX_Projects_OwnerId",
            table: "Projects",
            column: "OwnerId");

        migrationBuilder.AddForeignKey(
            name: "FK_Edits_Projects_ProjectId",
            table: "Edits",
            column: "ProjectId",
            principalTable: "Projects",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_Edits_Videos_ResultId",
            table: "Edits",
            column: "ResultId",
            principalTable: "Videos",
            principalColumn: "Id",
            onDelete: ReferentialAction.SetNull);

        // 360 videos get a sharper copy for watching, because only a part of them is on the screen at a time.
        migrationBuilder.Sql("""UPDATE "Videos" SET "Status" = 'Queued' WHERE "Is360" AND "Status" = 'Ready';""");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Edits_Projects_ProjectId",
            table: "Edits");

        migrationBuilder.DropForeignKey(
            name: "FK_Edits_Videos_ResultId",
            table: "Edits");

        migrationBuilder.DropTable(
            name: "Projects");

        migrationBuilder.DropIndex(
            name: "IX_Edits_OneOpen",
            table: "Edits");

        migrationBuilder.DropIndex(
            name: "IX_Edits_OneOpenProject",
            table: "Edits");

        migrationBuilder.DropIndex(
            name: "IX_Edits_ResultId",
            table: "Edits");

        migrationBuilder.DropColumn(
            name: "Kind",
            table: "Videos");

        migrationBuilder.DropColumn(
            name: "Ended",
            table: "Edits");

        migrationBuilder.DropColumn(
            name: "Plan",
            table: "Edits");

        migrationBuilder.DropColumn(
            name: "ProjectId",
            table: "Edits");

        migrationBuilder.DropColumn(
            name: "Quality",
            table: "Edits");

        migrationBuilder.DropColumn(
            name: "ResultId",
            table: "Edits");

        migrationBuilder.DropColumn(
            name: "Work",
            table: "Edits");

        migrationBuilder.CreateIndex(
            name: "IX_Edits_OneOpen",
            table: "Edits",
            column: "VideoId",
            unique: true,
            filter: "\"Status\" IN ('Queued', 'Running')");
    }
}
