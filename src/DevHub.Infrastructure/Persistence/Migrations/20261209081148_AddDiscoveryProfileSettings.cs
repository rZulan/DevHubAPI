using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevHub.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddDiscoveryProfileSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "DiscoveryAccent",
            table: "Users",
            type: "nvarchar(12)",
            maxLength: 12,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "DiscoveryBio",
            table: "Users",
            type: "nvarchar(600)",
            maxLength: 600,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "DiscoveryDisplayName",
            table: "Users",
            type: "nvarchar(60)",
            maxLength: 60,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "DiscoveryHeadline",
            table: "Users",
            type: "nvarchar(80)",
            maxLength: 80,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "DiscoveryAccent",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "DiscoveryBio",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "DiscoveryDisplayName",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "DiscoveryHeadline",
            table: "Users");
    }
}
