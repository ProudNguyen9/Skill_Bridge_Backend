using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DNTU.SkillBridge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HardenAndUpgradeChatAndAiAssistant : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsStrangerRequest",
                table: "conversations",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "PinnedMessageId",
                table: "conversations",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "SenderUserId",
                table: "chat_messages",
                type: "uniqueidentifier",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier");

            migrationBuilder.AddColumn<string>(
                name: "ClientMessageId",
                table: "chat_messages",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "ai_pending_actions",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.CreateIndex(
                name: "IX_conversations_PinnedMessageId",
                table: "conversations",
                column: "PinnedMessageId");

            migrationBuilder.CreateIndex(
                name: "IX_chat_messages_ConversationId_SenderUserId_ClientMessageId",
                table: "chat_messages",
                columns: new[] { "ConversationId", "SenderUserId", "ClientMessageId" },
                unique: true,
                filter: "[ClientMessageId] IS NOT NULL AND [SenderUserId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ai_usage_logs_GuestSessionId_CreatedAt",
                table: "ai_usage_logs",
                columns: new[] { "GuestSessionId", "CreatedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_conversations_chat_messages_PinnedMessageId",
                table: "conversations",
                column: "PinnedMessageId",
                principalTable: "chat_messages",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_conversations_chat_messages_PinnedMessageId",
                table: "conversations");

            migrationBuilder.DropIndex(
                name: "IX_conversations_PinnedMessageId",
                table: "conversations");

            migrationBuilder.DropIndex(
                name: "IX_chat_messages_ConversationId_SenderUserId_ClientMessageId",
                table: "chat_messages");

            migrationBuilder.DropIndex(
                name: "IX_ai_usage_logs_GuestSessionId_CreatedAt",
                table: "ai_usage_logs");

            migrationBuilder.DropColumn(
                name: "IsStrangerRequest",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "PinnedMessageId",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "ClientMessageId",
                table: "chat_messages");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "ai_pending_actions");

            migrationBuilder.AlterColumn<Guid>(
                name: "SenderUserId",
                table: "chat_messages",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);
        }
    }
}
