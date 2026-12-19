using System.Text;
using System.Text.Json;
using DNTU.SkillBridge.Application.Abstractions;
using DNTU.SkillBridge.Domain.Analytics;

namespace DNTU.SkillBridge.Application.Analytics;

/// <summary>Privacy-safe aggregate skill supply/demand analytics and report export generation.</summary>
public sealed class AnalyticsService(IAnalyticsRepository analyticsRepository, IUnitOfWork unitOfWork) : IAnalyticsService
{
    private static readonly HashSet<string> AllowedReportTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "OVERVIEW",
        "SKILL_GAPS",
        "ACCREDITATION"
    };

    private static readonly HashSet<string> AllowedFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "CSV",
        "JSON"
    };

    public Task<AnalyticsOverviewResponse> GetOverviewAsync(CancellationToken cancellationToken) =>
        analyticsRepository.GetOverviewAsync(cancellationToken);

    public Task<IReadOnlyCollection<SkillAnalyticsResponse>> GetSkillsAsync(CancellationToken cancellationToken) =>
        analyticsRepository.GetSkillGapRowsAsync(cancellationToken);

    public async Task<ReportExportSummaryResponse> CreateExportAsync(
        Guid actorUserId,
        CreateReportExportRequest request,
        CancellationToken cancellationToken)
    {
        var reportType = (request.ReportType ?? string.Empty).Trim().ToUpperInvariant();
        var format = string.IsNullOrWhiteSpace(request.Format) ? "CSV" : request.Format.Trim().ToUpperInvariant();

        if (!AllowedReportTypes.Contains(reportType))
        {
            throw new ArgumentException("Loại báo cáo không hợp lệ. Chỉ hỗ trợ OVERVIEW, SKILL_GAPS, ACCREDITATION.", nameof(request.ReportType));
        }

        if (!AllowedFormats.Contains(format))
        {
            throw new ArgumentException("Định dạng xuất không hợp lệ. Chỉ hỗ trợ CSV hoặc JSON.", nameof(request.Format));
        }

        var now = DateTimeOffset.UtcNow;
        var export = new ReportExport(
            actorUserId,
            reportType,
            format,
            string.IsNullOrWhiteSpace(request.FilterJson) ? "{}" : request.FilterJson.Trim(),
            now.AddDays(7));

        analyticsRepository.AddReportExport(export);

        var (fileName, contentType, content) = await BuildExportArtifactAsync(reportType, format, now, cancellationToken);
        export.Complete(fileName, contentType, content, DateTimeOffset.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return MapSummary(export);
    }

    public async Task<IReadOnlyCollection<ReportExportSummaryResponse>> ListExportsAsync(int take, CancellationToken cancellationToken)
    {
        var items = await analyticsRepository.ListReportExportsAsync(take, cancellationToken);
        return items.Select(MapSummary).ToArray();
    }

    public async Task<ReportExportSummaryResponse?> GetExportAsync(Guid exportId, CancellationToken cancellationToken)
    {
        var export = await analyticsRepository.FindReportExportAsync(exportId, cancellationToken);
        return export is null ? null : MapSummary(export);
    }

    public async Task<ReportExportDownloadResponse?> DownloadExportAsync(Guid exportId, CancellationToken cancellationToken)
    {
        var export = await analyticsRepository.FindReportExportAsync(exportId, cancellationToken);
        if (export is null || !export.IsDownloadable(DateTimeOffset.UtcNow) || export.Content is null || export.FileName is null || export.ContentType is null)
        {
            return null;
        }

        return new ReportExportDownloadResponse(export.FileName, export.ContentType, export.Content);
    }

    public async Task<int> ProcessQueuedExportsAsync(CancellationToken cancellationToken)
    {
        var queued = await analyticsRepository.ListQueuedReportExportsAsync(10, cancellationToken);
        if (queued.Count == 0)
        {
            return 0;
        }

        var processed = 0;
        foreach (var export in queued)
        {
            try
            {
                if (!AllowedReportTypes.Contains(export.ReportType) || !AllowedFormats.Contains(export.Format))
                {
                    export.Fail("Unsupported report type or format.");
                    processed++;
                    continue;
                }

                var now = DateTimeOffset.UtcNow;
                var (fileName, contentType, content) = await BuildExportArtifactAsync(export.ReportType, export.Format, now, cancellationToken);
                export.Complete(fileName, contentType, content, now);
                processed++;
            }
            catch (Exception ex)
            {
                export.Fail(ex.Message);
                processed++;
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return processed;
    }

    private async Task<(string FileName, string ContentType, string Content)> BuildExportArtifactAsync(
        string reportType,
        string format,
        DateTimeOffset generatedAt,
        CancellationToken cancellationToken)
    {
        var overview = await analyticsRepository.GetOverviewAsync(cancellationToken);
        var gaps = await analyticsRepository.GetSkillGapRowsAsync(cancellationToken);
        var counts = await analyticsRepository.GetGovernanceCountsAsync(cancellationToken);
        var dateStamp = generatedAt.ToString("yyyyMMdd-HHmmss");
        var slug = reportType.ToLowerInvariant().Replace('_', '-');

        if (format == "JSON")
        {
            var payload = JsonSerializer.Serialize(new
            {
                reportType,
                generatedAt,
                overview,
                governance = counts,
                skillGaps = reportType == "OVERVIEW" ? Array.Empty<SkillAnalyticsResponse>() : gaps
            }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true });

            return ($"skillbridge-{slug}-{dateStamp}.json", "application/json; charset=utf-8", payload);
        }

        var sb = new StringBuilder();
        sb.Append('\uFEFF');
        sb.AppendLine("Ho so kiem dinh & bao cao phan tich - DNTU SkillBridge");
        sb.AppendLine($"Loai bao cao,{EscapeCsv(reportType)}");
        sb.AppendLine($"Thoi diem xuat (UTC),{generatedAt:O}");
        sb.AppendLine();
        sb.AppendLine("Chi so,Gia tri");
        sb.AppendLine($"Du an dang hoat dong,{overview.ActiveProjects}");
        sb.AppendLine($"Sinh vien khai bao ky nang,{overview.StudentsWithDeclaredSkills}");
        sb.AppendLine($"Ky nang da xac minh,{overview.VerifiedSkills}");
        sb.AppendLine($"Du an co rui ro,{overview.ProjectsAtRisk}");
        sb.AppendLine($"Tong doanh nghiep,{counts.Companies}");
        sb.AppendLine($"Tong sinh vien,{counts.Students}");
        sb.AppendLine($"Tong giang vien,{counts.Lecturers}");
        sb.AppendLine($"Tong de tai,{counts.Projects}");

        if (reportType is "SKILL_GAPS" or "ACCREDITATION")
        {
            sb.AppendLine();
            sb.AppendLine("Ky nang,Nhu cau,Khai bao,Da xac minh,Thieu hut");
            foreach (var item in gaps)
            {
                sb.AppendLine($"{EscapeCsv(item.SkillName)},{item.Demand},{item.DeclaredSupply},{item.VerifiedSupply},{item.Gap}");
            }
        }

        return ($"skillbridge-{slug}-{dateStamp}.csv", "text/csv; charset=utf-8", sb.ToString());
    }

    private static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var needsQuotes = value.IndexOfAny([',', '"', '\n', '\r', ';']) >= 0;
        if (!needsQuotes) return value;
        return $"\"{value.Replace("\"", "\"\"")}\"";
    }

    private static ReportExportSummaryResponse MapSummary(ReportExport export) => new(
        export.Id,
        export.ReportType,
        export.Format,
        export.Status.ToString(),
        export.FileName,
        export.ContentType,
        export.CreatedAt,
        export.CompletedAt,
        export.ExpiresAt,
        export.FailureReason);
}
