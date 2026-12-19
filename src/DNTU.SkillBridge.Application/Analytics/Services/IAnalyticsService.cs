namespace DNTU.SkillBridge.Application.Analytics;

public interface IAnalyticsService
{
    Task<AnalyticsOverviewResponse> GetOverviewAsync(CancellationToken cancellationToken);

    Task<IReadOnlyCollection<SkillAnalyticsResponse>> GetSkillsAsync(CancellationToken cancellationToken);

    Task<ReportExportSummaryResponse> CreateExportAsync(Guid actorUserId, CreateReportExportRequest request, CancellationToken cancellationToken);

    Task<IReadOnlyCollection<ReportExportSummaryResponse>> ListExportsAsync(int take, CancellationToken cancellationToken);

    Task<ReportExportSummaryResponse?> GetExportAsync(Guid exportId, CancellationToken cancellationToken);

    Task<ReportExportDownloadResponse?> DownloadExportAsync(Guid exportId, CancellationToken cancellationToken);

    Task<int> ProcessQueuedExportsAsync(CancellationToken cancellationToken);
}
