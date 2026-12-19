using DNTU.SkillBridge.Application.Analytics;
using DNTU.SkillBridge.Domain.Analytics;
using DNTU.SkillBridge.Domain.Workspaces;
using DNTU.SkillBridge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DNTU.SkillBridge.Infrastructure.Repositories;

/// <summary>EF Core implementation of the admin analytics aggregate queries and report exports.</summary>
public sealed class AnalyticsRepository(AppDbContext dbContext) : IAnalyticsRepository
{
    public async Task<AnalyticsOverviewResponse> GetOverviewAsync(CancellationToken cancellationToken) => new(
        await dbContext.Projects.CountAsync(item => item.IsActive, cancellationToken),
        await dbContext.StudentSkills.Select(item => item.StudentId).Distinct().CountAsync(cancellationToken),
        await dbContext.VerifiedSkills.CountAsync(item => !item.IsRevoked, cancellationToken),
        await dbContext.ProjectRiskSnapshots.CountAsync(item => item.Level != ProjectRiskLevel.LOW, cancellationToken));

    public async Task<IReadOnlyCollection<SkillAnalyticsResponse>> GetSkillGapRowsAsync(CancellationToken cancellationToken)
    {
        var demand = await dbContext.ProjectSkills.AsNoTracking()
            .Join(dbContext.Projects.AsNoTracking().Where(project => project.IsActive), skill => skill.ProjectId, project => project.Id, (skill, _) => skill.SkillId)
            .GroupBy(skillId => skillId).Select(group => new { SkillId = group.Key, Count = group.Count() }).ToDictionaryAsync(item => item.SkillId, item => item.Count, cancellationToken);
        var declared = await dbContext.StudentSkills.AsNoTracking().GroupBy(item => item.SkillId).Select(group => new { SkillId = group.Key, Count = group.Count() }).ToDictionaryAsync(item => item.SkillId, item => item.Count, cancellationToken);
        var verified = await dbContext.VerifiedSkills.AsNoTracking().Where(item => !item.IsRevoked).GroupBy(item => item.SkillId).Select(group => new { SkillId = group.Key, Count = group.Count() }).ToDictionaryAsync(item => item.SkillId, item => item.Count, cancellationToken);
        var skillIds = demand.Keys.Union(declared.Keys).Union(verified.Keys).ToArray();
        var names = await dbContext.Skills.AsNoTracking().Where(item => skillIds.Contains(item.Id)).ToDictionaryAsync(item => item.Id, item => item.Name, cancellationToken);
        return skillIds.OrderBy(id => names[id]).Select(id => new SkillAnalyticsResponse(id, names[id], demand.GetValueOrDefault(id), declared.GetValueOrDefault(id), verified.GetValueOrDefault(id), demand.GetValueOrDefault(id) - verified.GetValueOrDefault(id))).ToList();
    }

    public async Task<AnalyticsGovernanceCounts> GetGovernanceCountsAsync(CancellationToken cancellationToken) => new(
        await dbContext.Companies.CountAsync(cancellationToken),
        await dbContext.StudentProfiles.CountAsync(cancellationToken),
        await dbContext.LecturerProfiles.CountAsync(cancellationToken),
        await dbContext.Projects.CountAsync(cancellationToken));

    public void AddReportExport(ReportExport export) => dbContext.ReportExports.Add(export);

    public async Task<IReadOnlyCollection<ReportExport>> ListReportExportsAsync(int take, CancellationToken cancellationToken) =>
        await dbContext.ReportExports.AsNoTracking()
            .OrderByDescending(item => item.CreatedAt)
            .Take(Math.Clamp(take, 1, 100))
            .ToListAsync(cancellationToken);

    public Task<ReportExport?> FindReportExportAsync(Guid exportId, CancellationToken cancellationToken) =>
        dbContext.ReportExports.AsNoTracking().FirstOrDefaultAsync(item => item.Id == exportId, cancellationToken);

    public async Task<IReadOnlyCollection<ReportExport>> ListQueuedReportExportsAsync(int take, CancellationToken cancellationToken) =>
        await dbContext.ReportExports
            .Where(item => item.Status == ReportExportStatus.QUEUED)
            .OrderBy(item => item.CreatedAt)
            .Take(Math.Clamp(take, 1, 20))
            .ToListAsync(cancellationToken);
}
