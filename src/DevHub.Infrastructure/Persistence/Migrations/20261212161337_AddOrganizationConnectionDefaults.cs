using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevHub.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddOrganizationConnectionDefaults : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "SdlcTodoEnabledByDefault",
            table: "Organizations",
            type: "bit",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<bool>(
            name: "TodoCalendarEnabledByDefault",
            table: "Organizations",
            type: "bit",
            nullable: false,
            defaultValue: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "SdlcTodoEnabledByDefault",
            table: "Organizations");

        migrationBuilder.DropColumn(
            name: "TodoCalendarEnabledByDefault",
            table: "Organizations");
    }
}
