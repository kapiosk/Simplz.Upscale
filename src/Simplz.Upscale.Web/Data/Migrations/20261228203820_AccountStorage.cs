using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Simplz.Upscale.Web.Data.Migrations;

/// <inheritdoc />
public partial class _20261228203820_AccountStorage : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "StorageId",
            table: "Videos",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Storages",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<string>(type: "text", nullable: false),
                Endpoint = table.Column<string>(type: "text", nullable: false),
                Region = table.Column<string>(type: "text", nullable: false),
                Bucket = table.Column<string>(type: "text", nullable: false),
                AccessKey = table.Column<string>(type: "text", nullable: false),
                SecretKey = table.Column<string>(type: "text", nullable: false),
                IsCurrent = table.Column<bool>(type: "boolean", nullable: false),
                Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Storages", x => x.Id);
                table.ForeignKey(
                    name: "FK_Storages_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Videos_StorageId",
            table: "Videos",
            column: "StorageId");

        migrationBuilder.CreateIndex(
            name: "IX_Storages_UserId",
            table: "Storages",
            column: "UserId",
            unique: true,
            filter: "\"IsCurrent\"");

        migrationBuilder.AddForeignKey(
            name: "FK_Videos_Storages_StorageId",
            table: "Videos",
            column: "StorageId",
            principalTable: "Storages",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Videos_Storages_StorageId",
            table: "Videos");

        migrationBuilder.DropTable(
            name: "Storages");

        migrationBuilder.DropIndex(
            name: "IX_Videos_StorageId",
            table: "Videos");

        migrationBuilder.DropColumn(
            name: "StorageId",
            table: "Videos");
    }
}
