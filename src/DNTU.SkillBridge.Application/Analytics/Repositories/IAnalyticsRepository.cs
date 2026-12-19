using DNTU.SkillBridge.Domain.Analytics;

namespace DNTU.SkillBridge.Application.Analytics;

/// <summary>Read-side aggregate queries and export persistence backing the admin analytics endpoints.</summary>
public interface IAnalyticsRepository
{
    Task<AnalyticsOverviewResponse> GetOverviewAsync(CancellationToken cancellationToken);

    Task<IReadOnlyCollection<SkillAnalyticsResponse>> GetSkillGapRowsAsync(CancellationToken cancellationToken);

    Task<AnalyticsGovernanceCounts> GetGovernanceCountsAsync(CancellationToken cancellationToken);

    void AddReportExport(ReportExport export);

    Task<IReadOnlyCollection<ReportExport>> ListReportExportsAsync(int take, CancellationToken cancellationToken);

    Task<ReportExport?> FindReportExportAsync(Guid exportId, CancellationToken cancellationToken);

    Task<IReadOnlyCollection<ReportExport>> ListQueuedReportExportsAsync(int take, CancellationToken cancellationToken);
}
