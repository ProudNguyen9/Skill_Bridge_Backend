using System.Runtime.CompilerServices;

namespace DNTU.SkillBridge.TestSupport;

/// <summary>
/// Chạy trước mọi test trong assembly. File .env của máy dev trỏ tới database, email và storage thật, và Program.cs
/// cho .env ghi đè cấu hình của WebApplicationFactory. Cờ này áp dụng cho cả các test tự đổi sang
/// môi trường Development hoặc Production.
/// </summary>
internal static class DisableDotEnv
{
#pragma warning disable CA2255 // Cần chạy trước khi bất kỳ factory nào khởi động API.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Initialize() => Environment.SetEnvironmentVariable("SKILLBRIDGE_DISABLE_DOTENV", "1");
}
