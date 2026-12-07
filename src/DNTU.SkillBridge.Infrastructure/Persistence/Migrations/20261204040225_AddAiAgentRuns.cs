using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DNTU.SkillBridge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAiAgentRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AgentRunTokenBudget",
                table: "ai_system_configs",
                type: "int",
                nullable: false,
                defaultValue: 120000);

            migrationBuilder.AddColumn<bool>(
                name: "EnableAgentUiControl",
                table: "ai_system_configs",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "MaxAgentSteps",
                table: "ai_system_configs",
                type: "int",
                nullable: false,
                defaultValue: 15);

            migrationBuilder.AddColumn<Guid>(
                name: "AgentRunId",
                table: "ai_pending_actions",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ToolTraceJson",
                table: "ai_chat_messages",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ai_agent_runs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModelProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    TurnsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    PendingCallsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ToolTraceJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ClientRoute = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    PageTitle = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    StepCount = table.Column<int>(type: "int", nullable: false),
                    PromptTokens = table.Column<int>(type: "int", nullable: false),
                    CompletionTokens = table.Column<int>(type: "int", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ErrorMessage = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_agent_runs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ai_pending_actions_AgentRunId",
                table: "ai_pending_actions",
                column: "AgentRunId");

            migrationBuilder.CreateIndex(
                name: "IX_ai_agent_runs_SessionId_CreatedAt",
                table: "ai_agent_runs",
                columns: new[] { "SessionId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_agent_runs_UserId_Status",
                table: "ai_agent_runs",
                columns: new[] { "UserId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_agent_runs");

            migrationBuilder.DropIndex(
                name: "IX_ai_pending_actions_AgentRunId",
                table: "ai_pending_actions");

            migrationBuilder.DropColumn(
                name: "AgentRunTokenBudget",
                table: "ai_system_configs");

            migrationBuilder.DropColumn(
                name: "EnableAgentUiControl",
                table: "ai_system_configs");

            migrationBuilder.DropColumn(
                name: "MaxAgentSteps",
                table: "ai_system_configs");

            migrationBuilder.DropColumn(
                name: "AgentRunId",
                table: "ai_pending_actions");

            migrationBuilder.DropColumn(
                name: "ToolTraceJson",
                table: "ai_chat_messages");
        }
    }
}
