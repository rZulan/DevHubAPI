using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevHub.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261229010713_TodoTaskAttachmentsAndBoardDefaults : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "ColumnsJson",
            table: "Todos",
            type: "nvarchar(max)",
            nullable: false,
            defaultValue: "[{\"Id\":\"pending\",\"Name\":\"Pending\"},{\"Id\":\"progress\",\"Name\":\"In-Progress\"},{\"Id\":\"review\",\"Name\":\"In-Review\"},{\"Id\":\"done\",\"Name\":\"Completed\"}]",
            oldClrType: typeof(string),
            oldType: "nvarchar(max)",
            oldDefaultValue: "[{\"Id\":\"pending\",\"Name\":\"Pending\"},{\"Id\":\"progress\",\"Name\":\"In progress\"},{\"Id\":\"done\",\"Name\":\"Done\"}]");

        migrationBuilder.CreateTable(
            name: "TodoTaskAttachments",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                TaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                FileName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                ContentType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Content = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                Size = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TodoTaskAttachments", x => x.Id);
                table.ForeignKey(
                    name: "FK_TodoTaskAttachments_TodoTasks_TaskId",
                    column: x => x.TaskId,
                    principalTable: "TodoTasks",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_TodoTaskAttachments_TaskId",
            table: "TodoTaskAttachments",
            column: "TaskId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "TodoTaskAttachments");

        migrationBuilder.AlterColumn<string>(
            name: "ColumnsJson",
            table: "Todos",
            type: "nvarchar(max)",
            nullable: false,
            defaultValue: "[{\"Id\":\"pending\",\"Name\":\"Pending\"},{\"Id\":\"progress\",\"Name\":\"In progress\"},{\"Id\":\"done\",\"Name\":\"Done\"}]",
            oldClrType: typeof(string),
            oldType: "nvarchar(max)",
            oldDefaultValue: "[{\"Id\":\"pending\",\"Name\":\"Pending\"},{\"Id\":\"progress\",\"Name\":\"In-Progress\"},{\"Id\":\"review\",\"Name\":\"In-Review\"},{\"Id\":\"done\",\"Name\":\"Completed\"}]");
    }
}
