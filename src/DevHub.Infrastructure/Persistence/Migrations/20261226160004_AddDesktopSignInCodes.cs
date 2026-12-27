using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevHub.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261226160004_AddDesktopSignInCodes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "DesktopSignInCodes",
            columns: table => new
            {
                CodeHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                Challenge = table.Column<string>(type: "varchar(43)", unicode: false, maxLength: 43, nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DesktopSignInCodes", x => x.CodeHash);
                table.ForeignKey(
                    name: "FK_DesktopSignInCodes_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_DesktopSignInCodes_ExpiresAtUtc",
            table: "DesktopSignInCodes",
            column: "ExpiresAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_DesktopSignInCodes_UserId",
            table: "DesktopSignInCodes",
            column: "UserId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "DesktopSignInCodes");
    }
}
