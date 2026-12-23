using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DNTU.SkillBridge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkspaceLinksMultiAssigneesAndAiClientApp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ClientApp",
                table: "ai_agent_runs",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "skillbridge");

            migrationBuilder.EnsureSchema(name: "dbo");

            migrationBuilder.CreateTable(
                name: "project_task_assignees",
                schema: "dbo",
                columns: table => new
                {
                    ProjectTaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StudentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AssignedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    AssignedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_task_assignees", x => new { x.ProjectTaskId, x.StudentId });
                    table.ForeignKey(
                        name: "FK_project_task_assignees_project_tasks_ProjectTaskId",
                        column: x => x.ProjectTaskId,
                        principalTable: "project_tasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_project_task_assignees_student_profiles_StudentId",
                        column: x => x.StudentId,
                        principalTable: "student_profiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "workspace_links",
                schema: "dbo",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TwWorkspaceSlug = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    TwProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LinkedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_workspace_links", x => x.ProjectId);
                    table.ForeignKey(
                        name: "FK_workspace_links_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_project_task_assignees_StudentId",
                table: "project_task_assignees",
                schema: "dbo",
                column: "StudentId");

            migrationBuilder.CreateIndex(
                name: "IX_workspace_links_TwProjectId",
                table: "workspace_links",
                schema: "dbo",
                column: "TwProjectId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_task_assignees", schema: "dbo");

            migrationBuilder.DropTable(
                name: "workspace_links", schema: "dbo");

            migrationBuilder.DropColumn(
                name: "ClientApp",
                table: "ai_agent_runs");
        }
    }
}
