using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevHub.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261221023205_IssueWorkflowsAndArchives : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "Archived",
            table: "BugReports",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "BugReportWorkflows",
            columns: table => new
            {
                ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                StatusesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Revision = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BugReportWorkflows", x => x.ProjectId);
                table.ForeignKey(
                    name: "FK_BugReportWorkflows_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BugReportWorkflows");

        migrationBuilder.DropColumn(
            name: "Archived",
            table: "BugReports");
    }
}
