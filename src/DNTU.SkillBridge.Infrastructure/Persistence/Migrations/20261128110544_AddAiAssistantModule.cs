using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DNTU.SkillBridge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAiAssistantModule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_api_keys",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Provider = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Label = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    BaseUrl = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    EncryptedKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    KeyMask = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Priority = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CooldownUntil = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastFailedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastLatencyMs = table.Column<int>(type: "int", nullable: true),
                    LastErrorMessage = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    TotalTokensUsed = table.Column<long>(type: "bigint", nullable: false),
                    TotalRequests = table.Column<long>(type: "bigint", nullable: false),
                    FailedRequests = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_api_keys", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ai_chat_sessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    GuestSessionId = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ScopeType = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    ScopeEntityId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ModelProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LastMessagePreview = table.Column<string>(type: "nvarchar(240)", maxLength: 240, nullable: true),
                    LastMessageAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    IsPinned = table.Column<bool>(type: "bit", nullable: false),
                    IsArchived = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_chat_sessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ai_chat_sessions_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ai_model_profiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Provider = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ModelId = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    DisplayName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    BadgeLabel = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    RecommendedTier = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    SupportsToolCalling = table.Column<bool>(type: "bit", nullable: false),
                    SupportsVision = table.Column<bool>(type: "bit", nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    IsUserSelectable = table.Column<bool>(type: "bit", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_model_profiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ai_pending_actions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ToolName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Summary = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    ArgumentsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    DiffPreviewJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    RiskLevel = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ResultMessage = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_pending_actions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ai_system_configs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    AllowGuestAccess = table.Column<bool>(type: "bit", nullable: false),
                    AllowUserModelSwitch = table.Column<bool>(type: "bit", nullable: false),
                    EnableUiActionExecution = table.Column<bool>(type: "bit", nullable: false),
                    DefaultFastModelProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DefaultDeepModelProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Temperature = table.Column<decimal>(type: "decimal(4,2)", precision: 4, scale: 2, nullable: false),
                    MaxOutputTokens = table.Column<int>(type: "int", nullable: false),
                    CustomSystemInstructions = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    BlockedTopicsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ProactiveNudgesEnabled = table.Column<bool>(type: "bit", nullable: false),
                    NudgeCooldownMinutes = table.Column<int>(type: "int", nullable: false),
                    GuestHourlyMessageLimit = table.Column<int>(type: "int", nullable: false),
                    RoleQuotasJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_system_configs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ai_usage_logs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    GuestSessionId = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    ActorRole = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    SessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ApiKeyId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Provider = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ModelId = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    PromptTokens = table.Column<int>(type: "int", nullable: false),
                    CompletionTokens = table.Column<int>(type: "int", nullable: false),
                    LatencyMs = table.Column<int>(type: "int", nullable: false),
                    WasGuardrailBlocked = table.Column<bool>(type: "bit", nullable: false),
                    GuardrailReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ToolsInvokedJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    MutatingActionExecuted = table.Column<bool>(type: "bit", nullable: false),
                    OutcomeStatus = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    ClientRoute = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_usage_logs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "user_ai_preferences",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AssistantName = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    UserHonorific = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    PersonaStyle = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    AvatarSkin = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    PreferredModelProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DockSide = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    BubbleScale = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ProactiveFrequency = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    EnableActionCursorAnimation = table.Column<bool>(type: "bit", nullable: false),
                    EnableSelectionPopover = table.Column<bool>(type: "bit", nullable: false),
                    EnableVoiceAutoSpeak = table.Column<bool>(type: "bit", nullable: false),
                    VoiceSpeechRate = table.Column<decimal>(type: "decimal(4,2)", precision: 4, scale: 2, nullable: false),
                    PreferredLanguage = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_ai_preferences", x => x.Id);
                    table.ForeignKey(
                        name: "FK_user_ai_preferences_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ai_chat_messages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Role = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Content = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    MascotMood = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    ProviderUsed = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    ModelUsed = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    PromptTokens = table.Column<int>(type: "int", nullable: false),
                    CompletionTokens = table.Column<int>(type: "int", nullable: false),
                    LatencyMs = table.Column<int>(type: "int", nullable: false),
                    ToolCallsJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    InteractiveCardsJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    UiActionsJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    SuggestionsJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    FeedbackRating = table.Column<int>(type: "int", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_chat_messages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ai_chat_messages_ai_chat_sessions_SessionId",
                        column: x => x.SessionId,
                        principalTable: "ai_chat_sessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ai_api_keys_Provider_IsActive_Priority",
                table: "ai_api_keys",
                columns: new[] { "Provider", "IsActive", "Priority" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_chat_messages_SessionId_CreatedAt",
                table: "ai_chat_messages",
                columns: new[] { "SessionId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_chat_sessions_GuestSessionId_CreatedAt",
                table: "ai_chat_sessions",
                columns: new[] { "GuestSessionId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_chat_sessions_UserId_IsArchived_LastMessageAt",
                table: "ai_chat_sessions",
                columns: new[] { "UserId", "IsArchived", "LastMessageAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_model_profiles_IsEnabled_SortOrder",
                table: "ai_model_profiles",
                columns: new[] { "IsEnabled", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_model_profiles_Provider_ModelId",
                table: "ai_model_profiles",
                columns: new[] { "Provider", "ModelId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ai_pending_actions_UserId_Status_ExpiresAt",
                table: "ai_pending_actions",
                columns: new[] { "UserId", "Status", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_usage_logs_CreatedAt_ActorRole",
                table: "ai_usage_logs",
                columns: new[] { "CreatedAt", "ActorRole" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_usage_logs_UserId_CreatedAt",
                table: "ai_usage_logs",
                columns: new[] { "UserId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_user_ai_preferences_UserId",
                table: "user_ai_preferences",
                column: "UserId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_api_keys");

            migrationBuilder.DropTable(
                name: "ai_chat_messages");

            migrationBuilder.DropTable(
                name: "ai_model_profiles");

            migrationBuilder.DropTable(
                name: "ai_pending_actions");

            migrationBuilder.DropTable(
                name: "ai_system_configs");

            migrationBuilder.DropTable(
                name: "ai_usage_logs");

            migrationBuilder.DropTable(
                name: "user_ai_preferences");

            migrationBuilder.DropTable(
                name: "ai_chat_sessions");
        }
    }
}
