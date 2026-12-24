using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevHub.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261217031916_AddPersonalCalendars : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PersonalCalendarJson",
            table: "OrganizationMembers",
            type: "nvarchar(max)",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "PersonalCalendarRevision",
            table: "OrganizationMembers",
            type: "int",
            nullable: false,
            defaultValue: 0);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PersonalCalendarJson",
            table: "OrganizationMembers");

        migrationBuilder.DropColumn(
            name: "PersonalCalendarRevision",
            table: "OrganizationMembers");
    }
}
