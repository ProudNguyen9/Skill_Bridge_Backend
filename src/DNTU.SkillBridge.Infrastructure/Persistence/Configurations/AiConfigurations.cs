using DNTU.SkillBridge.Domain.AiAssistant;
using DNTU.SkillBridge.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DNTU.SkillBridge.Infrastructure.Persistence.Configurations;

public sealed class AiSystemConfigConfiguration : IEntityTypeConfiguration<AiSystemConfig>
{
    public void Configure(EntityTypeBuilder<AiSystemConfig> builder)
    {
        builder.ToTable("ai_system_configs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Temperature).HasPrecision(4, 2);
        builder.Property(x => x.CustomSystemInstructions).HasColumnType("nvarchar(max)");
        builder.Property(x => x.BlockedTopicsJson).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(x => x.RoleQuotasJson).HasColumnType("nvarchar(max)").IsRequired();
    }
}

public sealed class AiApiKeyConfiguration : IEntityTypeConfiguration<AiApiKey>
{
    public void Configure(EntityTypeBuilder<AiApiKey> builder)
    {
        builder.ToTable("ai_api_keys");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Provider).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Label).HasMaxLength(120).IsRequired();
        builder.Property(x => x.BaseUrl).HasMaxLength(300);
        builder.Property(x => x.EncryptedKey).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(x => x.KeyMask).HasMaxLength(32).IsRequired();
        builder.Property(x => x.LastErrorMessage).HasMaxLength(500);

        builder.HasIndex(x => new { x.Provider, x.IsActive, x.Priority });
    }
}

public sealed class AiModelProfileConfiguration : IEntityTypeConfiguration<AiModelProfile>
{
    public void Configure(EntityTypeBuilder<AiModelProfile> builder)
    {
        builder.ToTable("ai_model_profiles");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Provider).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.ModelId).HasMaxLength(160).IsRequired();
        builder.Property(x => x.DisplayName).HasMaxLength(120).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(300);
        builder.Property(x => x.BadgeLabel).HasMaxLength(40);
        builder.Property(x => x.RecommendedTier).HasConversion<string>().HasMaxLength(32).IsRequired();

        builder.HasIndex(x => new { x.Provider, x.ModelId }).IsUnique();
        builder.HasIndex(x => new { x.IsEnabled, x.SortOrder });
    }
}

public sealed class UserAiPreferenceConfiguration : IEntityTypeConfiguration<UserAiPreference>
{
    public void Configure(EntityTypeBuilder<UserAiPreference> builder)
    {
        builder.ToTable("user_ai_preferences");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.AssistantName).HasMaxLength(60).IsRequired();
        builder.Property(x => x.UserHonorific).HasMaxLength(40);
        builder.Property(x => x.PersonaStyle).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.AvatarSkin).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.DockSide).HasMaxLength(10).IsRequired();
        builder.Property(x => x.BubbleScale).HasMaxLength(16).IsRequired();
        builder.Property(x => x.ProactiveFrequency).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.VoiceSpeechRate).HasPrecision(4, 2);
        builder.Property(x => x.PreferredLanguage).HasMaxLength(16).IsRequired();

        builder.HasIndex(x => x.UserId).IsUnique();
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AiChatSessionConfiguration : IEntityTypeConfiguration<AiChatSession>
{
    public void Configure(EntityTypeBuilder<AiChatSession> builder)
    {
        builder.ToTable("ai_chat_sessions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.GuestSessionId).HasMaxLength(120);
        builder.Property(x => x.Title).HasMaxLength(200).IsRequired();
        builder.Property(x => x.ScopeType).HasMaxLength(40).IsRequired();
        builder.Property(x => x.LastMessagePreview).HasMaxLength(240);

        builder.HasIndex(x => new { x.UserId, x.IsArchived, x.LastMessageAt });
        builder.HasIndex(x => new { x.GuestSessionId, x.CreatedAt });

        builder.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Messages).WithOne(x => x.Session).HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AiChatMessageConfiguration : IEntityTypeConfiguration<AiChatMessage>
{
    public void Configure(EntityTypeBuilder<AiChatMessage> builder)
    {
        builder.ToTable("ai_chat_messages");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Role).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Content).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(x => x.MascotMood).HasMaxLength(40);
        builder.Property(x => x.ProviderUsed).HasMaxLength(32);
        builder.Property(x => x.ModelUsed).HasMaxLength(160);
        builder.Property(x => x.ToolCallsJson).HasColumnType("nvarchar(max)");
        builder.Property(x => x.InteractiveCardsJson).HasColumnType("nvarchar(max)");
        builder.Property(x => x.UiActionsJson).HasColumnType("nvarchar(max)");
        builder.Property(x => x.SuggestionsJson).HasColumnType("nvarchar(max)");
        builder.Property(x => x.AttachmentsJson).HasColumnType("nvarchar(max)");

        builder.HasIndex(x => new { x.SessionId, x.CreatedAt });
    }
}

public sealed class AiPendingActionConfiguration : IEntityTypeConfiguration<AiPendingAction>
{
    public void Configure(EntityTypeBuilder<AiPendingAction> builder)
    {
        builder.ToTable("ai_pending_actions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ToolName).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Title).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Summary).HasMaxLength(1000).IsRequired();
        builder.Property(x => x.ArgumentsJson).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(x => x.DiffPreviewJson).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(x => x.RiskLevel).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.ResultMessage).HasMaxLength(1000);

        builder.HasIndex(x => new { x.UserId, x.Status, x.ExpiresAt });
    }
}

public sealed class AiUsageAndActionLogConfiguration : IEntityTypeConfiguration<AiUsageAndActionLog>
{
    public void Configure(EntityTypeBuilder<AiUsageAndActionLog> builder)
    {
        builder.ToTable("ai_usage_logs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.GuestSessionId).HasMaxLength(120);
        builder.Property(x => x.ActorRole).HasMaxLength(40).IsRequired();
        builder.Property(x => x.Provider).HasMaxLength(32).IsRequired();
        builder.Property(x => x.ModelId).HasMaxLength(160).IsRequired();
        builder.Property(x => x.GuardrailReason).HasMaxLength(500);
        builder.Property(x => x.ToolsInvokedJson).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(x => x.OutcomeStatus).HasMaxLength(40).IsRequired();
        builder.Property(x => x.ClientRoute).HasMaxLength(300);

        builder.HasIndex(x => new { x.CreatedAt, x.ActorRole });
        builder.HasIndex(x => new { x.UserId, x.CreatedAt });
    }
}
