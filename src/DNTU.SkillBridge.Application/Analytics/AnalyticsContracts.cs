namespace DNTU.SkillBridge.Application.Analytics;

public sealed record SkillAnalyticsResponse(Guid SkillId, string SkillName, int Demand, int DeclaredSupply, int VerifiedSupply, int Gap);
public sealed record AnalyticsOverviewResponse(int ActiveProjects, int StudentsWithDeclaredSkills, int VerifiedSkills, int ProjectsAtRisk);

public sealed record AnalyticsGovernanceCounts(int Companies, int Students, int Lecturers, int Projects);

public sealed record CreateReportExportRequest(string ReportType, string Format = "CSV", string? FilterJson = null);

public sealed record ReportExportSummaryResponse(
    Guid Id,
    string ReportType,
    string Format,
    string Status,
    string? FileName,
    string? ContentType,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset ExpiresAt,
    string? FailureReason);

public sealed record ReportExportDownloadResponse(string FileName, string ContentType, string Content);
