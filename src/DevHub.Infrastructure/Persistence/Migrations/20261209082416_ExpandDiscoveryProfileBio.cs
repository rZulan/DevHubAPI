using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevHub.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class ExpandDiscoveryProfileBio : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "DiscoveryBio",
            table: "Users",
            type: "nvarchar(max)",
            maxLength: 10000,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(600)",
            oldMaxLength: 600,
            oldNullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "DiscoveryBio",
            table: "Users",
            type: "nvarchar(600)",
            maxLength: 600,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(max)",
            oldMaxLength: 10000,
            oldNullable: true);
    }
}
