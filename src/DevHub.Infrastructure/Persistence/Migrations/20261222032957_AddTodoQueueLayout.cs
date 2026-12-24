using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevHub.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261222032957_AddTodoQueueLayout : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_ProjectDocuments_ToolType",
            table: "ProjectDocuments");

        migrationBuilder.AddCheckConstraint(
            name: "CK_ProjectDocuments_ToolType",
            table: "ProjectDocuments",
            sql: "[ToolType] IN ('ideas', 'erd', 'ui-editor', 'sdlc', 'notes', 'wiki', 'calendar', 'state-machine', 'uml-class', 'uml-sequence', 'uml-use-case', 'uml-activity', 'uml', 'todo-queue')");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DELETE FROM [ProjectDocuments] WHERE [ToolType] = 'todo-queue'");

        migrationBuilder.DropCheckConstraint(
            name: "CK_ProjectDocuments_ToolType",
            table: "ProjectDocuments");

        migrationBuilder.AddCheckConstraint(
            name: "CK_ProjectDocuments_ToolType",
            table: "ProjectDocuments",
            sql: "[ToolType] IN ('ideas', 'erd', 'ui-editor', 'sdlc', 'notes', 'wiki', 'calendar', 'state-machine', 'uml-class', 'uml-sequence', 'uml-use-case', 'uml-activity', 'uml')");
    }
}
