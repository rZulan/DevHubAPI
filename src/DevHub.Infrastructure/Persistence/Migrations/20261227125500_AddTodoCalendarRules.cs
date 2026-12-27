using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DevHub.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261227125500_AddTodoCalendarRules")]
public sealed class AddTodoCalendarRules : Migration
{
    private const string ExistingTypes = "'ideas', 'erd', 'ui-editor', 'sdlc', 'notes', 'wiki', 'calendar', 'state-machine', 'uml-class', 'uml-sequence', 'uml-use-case', 'uml-activity', 'uml', 'todo-queue'";

    protected override void Up(MigrationBuilder migrationBuilder) =>
        ReplaceToolTypes(migrationBuilder, $"{ExistingTypes}, 'todo-calendar-rules'");

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DELETE FROM [ProjectDocuments] WHERE [ToolType] = 'todo-calendar-rules'");
        ReplaceToolTypes(migrationBuilder, ExistingTypes);
    }

    private static void ReplaceToolTypes(MigrationBuilder migrationBuilder, string types)
    {
        migrationBuilder.DropCheckConstraint(name: "CK_ProjectDocuments_ToolType", table: "ProjectDocuments");
        migrationBuilder.AddCheckConstraint(name: "CK_ProjectDocuments_ToolType", table: "ProjectDocuments", sql: $"[ToolType] IN ({types})");
    }
}
