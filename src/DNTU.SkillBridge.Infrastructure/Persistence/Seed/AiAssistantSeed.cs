using DNTU.SkillBridge.Domain.AiAssistant;
using Microsoft.EntityFrameworkCore;

namespace DNTU.SkillBridge.Infrastructure.Persistence.Seed;

public static class AiAssistantSeed
{
    public static async Task SeedAsync(AppDbContext dbContext, CancellationToken cancellationToken)
    {
        var defaultModels = new (
            AiProviderKind Provider,
            string ModelId,
            string DisplayName,
            string Description,
            string BadgeLabel,
            AiRoutingTier Tier,
            bool ToolCalling,
            bool Vision,
            int SortOrder)[]
        {
            (AiProviderKind.GEMINI, "gemini-2.5-flash", "Gemini 2.5 Flash", "Tốc độ phản hồi cực nhanh, hỗ trợ gọi tool đa bước mượt mà.", "Nhanh & Cân bằng", AiRoutingTier.FAST_INTERACTIVE, true, true, 10),
            (AiProviderKind.GEMINI, "gemini-2.5-pro", "Gemini 2.5 Pro", "Suy luận chuyên sâu cho phân tích Rubric, phỏng vấn thử và kiến trúc đề tài.", "Suy luận sâu", AiRoutingTier.DEEP_REASONING, true, true, 20),
            (AiProviderKind.GEMINI, "gemini-2.5-flash-lite", "Gemini 2.5 Flash-Lite", "Siêu nhẹ và tiết kiệm token cho chế độ Khách và gợi ý nhanh.", "Siêu nhẹ", AiRoutingTier.FAST_INTERACTIVE, true, false, 30),

            (AiProviderKind.OPENAI, "gpt-4.1-mini", "GPT-4.1 Mini", "Model OpenAI nhanh, chính xác khi gọi hàm và định dạng bảng.", "Nhanh", AiRoutingTier.FAST_INTERACTIVE, true, true, 40),
            (AiProviderKind.OPENAI, "gpt-4.1", "GPT-4.1", "Model OpenAI flagship cho tác vụ phân tích hệ thống phức tạp.", "Suy luận sâu", AiRoutingTier.DEEP_REASONING, true, true, 50),
            (AiProviderKind.OPENAI, "gpt-4o-mini", "GPT-4o Mini", "Đa năng, tiết kiệm chi phí cho hội thoại thường ngày.", "Tiết kiệm", AiRoutingTier.FAST_INTERACTIVE, true, true, 60),

            (AiProviderKind.ANTHROPIC, "claude-sonnet-4-5", "Claude Sonnet 4.5", "Viết tiếng Việt tự nhiên, tóm tắt tài liệu và viết Portfolio sắc sảo.", "Viết hay", AiRoutingTier.DEEP_REASONING, true, true, 70),
            (AiProviderKind.ANTHROPIC, "claude-haiku-4-5", "Claude Haiku 4.5", "Phản hồi tức thời với độ trễ thấp.", "Nhanh", AiRoutingTier.FAST_INTERACTIVE, true, true, 80),

            (AiProviderKind.GROQ, "llama-3.3-70b-versatile", "Llama 3.3 70B (Groq)", "Tốc độ sinh token siêu nhanh trên hạ tầng Groq LPU.", "Tốc độ cao", AiRoutingTier.FAST_INTERACTIVE, true, false, 90),
            (AiProviderKind.DEEPSEEK, "deepseek-chat", "DeepSeek V3", "Chi phí cực thấp, hiệu năng tốt cho phân tích kỹ thuật.", "Tiết kiệm", AiRoutingTier.FAST_INTERACTIVE, true, false, 100),
            (AiProviderKind.DEEPSEEK, "deepseek-reasoner", "DeepSeek R1", "Chuyên sâu chuỗi suy luận logic & đánh giá kỹ thuật.", "Suy luận sâu", AiRoutingTier.DEEP_REASONING, false, false, 110),
            (AiProviderKind.OPENROUTER, "google/gemini-2.5-flash", "Gemini 2.5 Flash (OpenRouter)", "Truy cập thống nhất qua cổng OpenRouter.", "Đa cổng", AiRoutingTier.FAST_INTERACTIVE, true, true, 120),
            (AiProviderKind.OPENROUTER, "anthropic/claude-sonnet-4", "Claude Sonnet 4 (OpenRouter)", "Truy cập Claude Sonnet 4 qua cổng OpenRouter.", "Đa cổng", AiRoutingTier.DEEP_REASONING, true, true, 130),
            (AiProviderKind.OLLAMA_CUSTOM, "gpt-6-luna", "GPT-6 Luna", "Model GPT-6 Luna chạy qua cổng OpenAI-Compatible TizoSoftware (hỗ trợ gọi tool & phân tích ảnh).", "Mặc định", AiRoutingTier.FAST_INTERACTIVE, true, true, 5),
            (AiProviderKind.OLLAMA_CUSTOM, "llama3.2", "Llama 3.2 (Ollama Local)", "Chạy model nội bộ qua Ollama / endpoint OpenAI-Compatible tùy chỉnh.", "Self-Hosted", AiRoutingTier.FAST_INTERACTIVE, true, false, 140),
        };

        var existingKeys = await dbContext.AiModelProfiles
            .Select(m => new { m.Provider, m.ModelId })
            .ToListAsync(cancellationToken);
        var existingSet = existingKeys.Select(x => (x.Provider, x.ModelId)).ToHashSet();

        foreach (var item in defaultModels)
        {
            if (existingSet.Contains((item.Provider, item.ModelId))) continue;
            dbContext.AiModelProfiles.Add(new AiModelProfile(
                item.Provider,
                item.ModelId,
                item.DisplayName,
                item.Description,
                item.BadgeLabel,
                item.Tier,
                item.ToolCalling,
                item.Vision,
                isEnabled: true,
                isUserSelectable: true,
                sortOrder: item.SortOrder));
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        var config = await dbContext.AiSystemConfigs.FirstOrDefaultAsync(cancellationToken);
        var fastModel = await dbContext.AiModelProfiles.AsNoTracking()
            .FirstOrDefaultAsync(m => m.Provider == AiProviderKind.GEMINI && m.ModelId == "gemini-2.5-flash", cancellationToken);
        var deepModel = await dbContext.AiModelProfiles.AsNoTracking()
            .FirstOrDefaultAsync(m => m.Provider == AiProviderKind.GEMINI && m.ModelId == "gemini-2.5-pro", cancellationToken);

        if (config is null)
        {
            dbContext.AiSystemConfigs.Add(AiSystemConfig.CreateDefault(fastModel?.Id, deepModel?.Id));
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        else if (config.DefaultFastModelProfileId is null || config.DefaultDeepModelProfileId is null)
        {
            config.SetDefaultModels(fastModel?.Id, deepModel?.Id);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }
}
