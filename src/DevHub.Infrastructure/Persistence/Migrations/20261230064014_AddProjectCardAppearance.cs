using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevHub.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261230064014_AddProjectCardAppearance : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "CardCoverImage",
            table: "Projects",
            type: "nvarchar(max)",
            maxLength: 180000,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "CardIcon",
            table: "Projects",
            type: "nvarchar(24)",
            maxLength: 24,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "CardTone",
            table: "Projects",
            type: "nvarchar(24)",
            maxLength: 24,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "CardCoverImage",
            table: "Projects");

        migrationBuilder.DropColumn(
            name: "CardIcon",
            table: "Projects");

        migrationBuilder.DropColumn(
            name: "CardTone",
            table: "Projects");
    }
}
