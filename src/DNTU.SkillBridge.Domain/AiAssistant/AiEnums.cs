namespace DNTU.SkillBridge.Domain.AiAssistant;

public enum AiProviderKind
{
    GEMINI = 1,
    OPENAI = 2,
    ANTHROPIC = 3,
    GROQ = 4,
    OPENROUTER = 5,
    DEEPSEEK = 6,
    OLLAMA_CUSTOM = 7,
}

public enum AiRoutingTier
{
    FAST_INTERACTIVE = 1,
    DEEP_REASONING = 2,
}

public enum AiPersonaStyle
{
    FRIENDLY = 1,
    PROFESSIONAL = 2,
    ACADEMIC_MENTOR = 3,
    WITTY = 4,
}

public enum AiAvatarSkin
{
    CLASSIC_OWL = 1,
    CYBER_OWL = 2,
    MINIMAL_ORB = 3,
}

public enum AiProactiveFrequency
{
    HIGH = 1,
    BALANCED = 2,
    OFF = 3,
}

public enum AiResponseLength
{
    CONCISE = 1,
    BALANCED = 2,
    DETAILED = 3,
}

public enum AiMessageRole
{
    USER = 1,
    ASSISTANT = 2,
    SYSTEM = 3,
    TOOL = 4,
}

public enum AiPendingActionStatus
{
    PENDING = 1,
    CONFIRMED = 2,
    CANCELLED = 3,
    EXPIRED = 4,
    FAILED = 5,
    EXECUTING = 6,
}

public enum AiAgentRunStatus
{
    RUNNING = 1,
    AWAITING_CLIENT = 2,
    AWAITING_CONFIRMATION = 3,
    COMPLETED = 4,
    CANCELLED = 5,
    FAILED = 6,
    EXPIRED = 7,
}
