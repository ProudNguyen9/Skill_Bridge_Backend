using System.Security.Cryptography;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Projects;
using DNTU.SkillBridge.Application.Social;
using DNTU.SkillBridge.Domain.Catalog;
using DNTU.SkillBridge.Domain.Common;
using DNTU.SkillBridge.Domain.Companies;
using DNTU.SkillBridge.Domain.Applications;
using DNTU.SkillBridge.Domain.Lecturers;
using DNTU.SkillBridge.Domain.Projects;
using DNTU.SkillBridge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DNTU.SkillBridge.Infrastructure.Repositories;

/// <summary>
/// Company-scoped project draft CRUD. The company/project identity is always resolved
/// server-side from the authenticated user; request bodies never carry a companyId.
/// Submit/approve/publication transitions belong to Task 13 — this service only ever
/// touches DRAFT projects.
/// </summary>
public sealed class ProjectRepository(AppDbContext dbContext, DNTU.SkillBridge.Application.Social.ISocialActivityWriter socialActivityWriter,
    DNTU.SkillBridge.Application.Notifications.INotificationWriter? notificationWriter = null) : IProjectRepository
{
    private static readonly string[] AllowedSorts = ["newest", "oldest", "deadline", "title"];

    public async Task<PagedResponse<CompanyProjectListItemResponse>> ListCompanyProjectsAsync(
        Guid companyId, PageQuery query, string? sort, CancellationToken cancellationToken)
    {
        var effectiveSort = AllowedSorts.Contains(sort?.Trim().ToLowerInvariant(), StringComparer.Ordinal)
            ? sort!.Trim().ToLowerInvariant()
            : "newest";

        var totalItems = await dbContext.Projects
            .AsNoTracking()
            .CountAsync(project => project.CompanyId == companyId && project.IsActive, cancellationToken);

        var baseQuery = dbContext.Projects
            .AsNoTracking()
            .Where(project => project.CompanyId == companyId && project.IsActive);

        var orderedQuery = effectiveSort switch
        {
            "oldest" => baseQuery.OrderBy(project => project.CreatedAt).ThenBy(project => project.Id),
            // Nulls last: non-null deadlines sort before null ones, then ascending deadline.
            "deadline" => baseQuery
                .OrderBy(project => project.ApplicationDeadline == null)
                .ThenBy(project => project.ApplicationDeadline)
                .ThenBy(project => project.Id),
            "title" => baseQuery.OrderBy(project => project.NormalizedTitle).ThenBy(project => project.Id),
            _ => baseQuery.OrderByDescending(project => project.CreatedAt).ThenByDescending(project => project.Id)
        };

        var rows = await orderedQuery
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(project => new
            {
                project.Id,
                project.Code,
                project.Title,
                project.Slug,
                project.Status,
                project.Difficulty,
                project.WorkType,
                project.DurationWeeks,
                project.ApplicationDeadline,
                project.ExpectedStudentCount,
                project.AllowanceAmount,
                project.AllowanceCurrency,
                project.CreatedAt,
                project.IllustrationUrlsJson,
                project.Kind,
                CompanyLogoUrl = project.Company.LogoUrl
            })
            .ToListAsync(cancellationToken);

        var projectIds = rows.Select(project => project.Id).ToList();
        var supervisors = await LoadProjectSupervisorsAsync(projectIds, cancellationToken);
        var workspaceLinks = projectIds.Count == 0
            ? new Dictionary<Guid, DNTU.SkillBridge.Domain.Workspaces.WorkspaceLink>()
            : (await dbContext.WorkspaceLinks.AsNoTracking()
                .Where(l => projectIds.Contains(l.ProjectId) && l.Status == "ACTIVE")
                .ToListAsync(cancellationToken))
                .ToDictionary(l => l.ProjectId);

        var items = rows
            .Select(project =>
            {
                supervisors.TryGetValue(project.Id, out var sup);
                workspaceLinks.TryGetValue(project.Id, out var link);
                return new CompanyProjectListItemResponse(
                    project.Id,
                    project.Code,
                    project.Title,
                    project.Slug,
                    project.Status.ToString(),
                    project.Difficulty,
                    project.WorkType,
                    project.DurationWeeks,
                    project.ApplicationDeadline,
                    project.ExpectedStudentCount,
                    project.AllowanceAmount,
                    project.AllowanceCurrency,
                    project.CreatedAt,
                    Project.ParseIllustrationUrls(project.IllustrationUrlsJson),
                    project.CompanyLogoUrl,
                    sup?.Name,
                    sup?.Title,
                    sup?.Status,
                    TwWorkspaceSlug: link?.TwWorkspaceSlug,
                    TwProjectId: link?.TwProjectId,
                    TwLinkStatus: link?.Status,
                    Kind: project.Kind);
            })
            .ToList();

        return new PagedResponse<CompanyProjectListItemResponse>(
            items, PageMetadata.Create(query.Page, query.PageSize, totalItems));
    }

    public async Task<(ProjectCreateOutcome Outcome, CompanyProjectDetailResponse? Project)> CreateProjectAsync(
        Guid companyId, CreateProjectRequest request, CancellationToken cancellationToken)
    {
        var companyIsActive = await dbContext.Companies
            .AsNoTracking()
            .AnyAsync(company => company.Id == companyId && company.IsActive, cancellationToken);
        if (!companyIsActive)
        {
            return (ProjectCreateOutcome.CompanyNotFound, null);
        }

        if (!IsTeamCapacityValid(request.MinTeamSize, request.MaxTeamSize, request.ExpectedStudentCount))
        {
            return (ProjectCreateOutcome.InvalidTeamSize, null);
        }

        var catalogValidation = await ValidateCatalogAsync(request.IndustryId, request.Skills, cancellationToken);
        if (catalogValidation is not null)
        {
            return (ProjectCreateOutcome.InvalidCatalog, null);
        }

        var project = new Project(
            companyId,
            GenerateProjectCode(),
            request.Title,
            request.Difficulty,
            request.WorkType,
            request.DurationWeeks,
            request.ExpectedStudentCount,
            request.MinTeamSize,
            request.MaxTeamSize,
            request.Summary,
            request.ProblemStatement,
            request.BusinessRequirements,
            request.TechnicalConstraints,
            request.IndustryId,
            request.ApplicationDeadline,
            request.AllowanceAmount,
            request.AllowanceCurrency,
            request.Kind);

        await AssignUniqueSlugAsync(project.Slug, cancellationToken, project);
        await AssignUniqueCodeAsync(project.Code, cancellationToken, project);
        ApplySkills(project, request.Skills);
        ApplyDeliverables(project, request.Deliverables);
        project.SetIllustrationUrls(request.IllustrationUrls);

        dbContext.Projects.Add(project);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Unique slug/code indexes are the final authority under concurrency.
            return (ProjectCreateOutcome.Conflict, null);
        }

        return (ProjectCreateOutcome.Created, await ProjectDetailAsync(companyId, project.Id, cancellationToken));
    }

    /// <summary>Answers null when the project does not exist or belongs to another company (tenant isolation).</summary>
    public async Task<CompanyProjectDetailResponse?> GetCompanyProjectAsync(
        Guid companyId, Guid projectId, CancellationToken cancellationToken)
    {
        var exists = await dbContext.Projects
            .AsNoTracking()
            .AnyAsync(project => project.Id == projectId && project.CompanyId == companyId && project.IsActive, cancellationToken);
        return exists ? await ProjectDetailAsync(companyId, projectId, cancellationToken) : null;
    }

    public async Task<(ProjectUpdateOutcome Outcome, CompanyProjectDetailResponse? Project)> UpdateProjectAsync(
        Guid companyId, Guid projectId, UpdateProjectRequest request, CancellationToken cancellationToken)
    {
        var project = await dbContext.Projects
            .AsTracking()
            .Include(item => item.Skills)
            .Include(item => item.Deliverables)
            .SingleOrDefaultAsync(item => item.Id == projectId && item.CompanyId == companyId && item.IsActive, cancellationToken);
        if (project is null)
        {
            return (ProjectUpdateOutcome.NotFound, null);
        }

        if (project.Status != ProjectStatus.DRAFT)
        {
            return (ProjectUpdateOutcome.NotDraft, null);
        }

        if (!IsTeamCapacityValid(request.MinTeamSize, request.MaxTeamSize, request.ExpectedStudentCount))
        {
            return (ProjectUpdateOutcome.InvalidTeamSize, null);
        }

        var catalogValidation = await ValidateCatalogAsync(request.IndustryId, request.Skills, cancellationToken);
        if (catalogValidation is not null)
        {
            return (ProjectUpdateOutcome.InvalidCatalog, null);
        }

        var oldSlug = project.Slug;

        project.UpdateDraft(
            request.Title,
            request.Summary,
            request.ProblemStatement,
            request.BusinessRequirements,
            request.TechnicalConstraints,
            request.IndustryId,
            request.Difficulty,
            request.WorkType,
            request.DurationWeeks,
            request.ApplicationDeadline,
            request.ExpectedStudentCount,
            request.MinTeamSize,
            request.MaxTeamSize,
            request.AllowanceAmount,
            request.AllowanceCurrency,
            request.Kind);

        if (!string.Equals(project.Slug, oldSlug, StringComparison.Ordinal))
        {
            await AssignUniqueSlugAsync(project.Slug, cancellationToken, project);
        }

        if (request.IllustrationUrls is not null)
        {
            project.SetIllustrationUrls(request.IllustrationUrls);
        }

        // Explicit diff through the DbSets: entities discovered via navigation changes with a preset
        // key are not attached as Added, so all adds/removes must go through the DbSet directly.
        var requestedSkills = request.Skills
            .GroupBy(skill => skill.SkillId)
            .Select(group => group.First())
            .ToList();
        foreach (var existing in project.Skills.Where(existing => requestedSkills.All(item => item.SkillId != existing.SkillId)).ToList())
        {
            project.Skills.Remove(existing);
            dbContext.ProjectSkills.Remove(existing);
        }

        foreach (var item in requestedSkills)
        {
            var existing = project.Skills.FirstOrDefault(skill => skill.SkillId == item.SkillId);
            if (existing is null)
            {
                var added = new ProjectSkill(project.Id, item.SkillId, item.RequirementLevel, item.IsRequired);
                project.Skills.Add(added);
                dbContext.ProjectSkills.Add(added);
            }
            else
            {
                existing.SetRequirement(item.RequirementLevel, item.IsRequired);
            }
        }

        foreach (var existing in project.Deliverables.ToList())
        {
            project.Deliverables.Remove(existing);
            dbContext.ProjectDeliverables.Remove(existing);
        }

        foreach (var (deliverable, index) in request.Deliverables.Select((item, index) => (item, index)))
        {
            var added = new ProjectDeliverable(project.Id, deliverable.Name, deliverable.Description, index + 1);
            project.Deliverables.Add(added);
            dbContext.ProjectDeliverables.Add(added);
        }

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            return (ProjectUpdateOutcome.Conflict, null);
        }

        return (ProjectUpdateOutcome.Updated, await ProjectDetailAsync(companyId, projectId, cancellationToken));
    }

    public async Task<ProjectDeleteOutcome> DeleteProjectAsync(
        Guid companyId, Guid projectId, CancellationToken cancellationToken)
    {
        var project = await dbContext.Projects
            .AsTracking()
            .SingleOrDefaultAsync(item => item.Id == projectId && item.CompanyId == companyId && item.IsActive, cancellationToken);
        if (project is null)
        {
            return ProjectDeleteOutcome.NotFound;
        }

        // Cho phép doanh nghiệp xóa các bài toán chưa được duyệt (Nháp, Chờ duyệt, Yêu cầu sửa, Từ chối).
        if (project.Status is not (
            ProjectStatus.DRAFT or
            ProjectStatus.PENDING_APPROVAL or
            ProjectStatus.CHANGES_REQUESTED or
            ProjectStatus.REJECTED))
        {
            return ProjectDeleteOutcome.NotDraft;
        }

        project.Deactivate();
        await dbContext.SaveChangesAsync(cancellationToken);
        return ProjectDeleteOutcome.Deleted;
    }

    /// <summary>
    /// Company submits a draft for admin review. Readiness checks (13.04): verified + active
    /// company, complete project content, at least one skill and deliverable, valid team
    /// capacity, consistent allowance fields, and a strictly future application deadline.
    /// </summary>
    public async Task<(ProjectSubmitOutcome Outcome, CompanyProjectDetailResponse? Project)> SubmitForApprovalAsync(
        Guid companyId, Guid projectId, Guid userId, CancellationToken cancellationToken)
    {
        var company = await dbContext.Companies
            .AsNoTracking()
            .SingleOrDefaultAsync(company => company.Id == companyId && company.IsActive, cancellationToken);
        if (company is null)
        {
            return (ProjectSubmitOutcome.NotFound, null);
        }

        if (!company.CanPublishProjects())
        {
            return (ProjectSubmitOutcome.CompanyNotVerified, null);
        }

        var project = await dbContext.Projects
            .AsTracking()
            .SingleOrDefaultAsync(item => item.Id == projectId && item.CompanyId == companyId && item.IsActive, cancellationToken);
        if (project is null)
        {
            return (ProjectSubmitOutcome.NotFound, null);
        }

        if (project.Status is not (ProjectStatus.DRAFT or ProjectStatus.CHANGES_REQUESTED))
        {
            return (ProjectSubmitOutcome.NotSubmittable, null);
        }

        if (string.IsNullOrWhiteSpace(project.Title) ||
            string.IsNullOrWhiteSpace(project.Summary) ||
            string.IsNullOrWhiteSpace(project.ProblemStatement) ||
            string.IsNullOrWhiteSpace(project.BusinessRequirements))
        {
            return (ProjectSubmitOutcome.Incomplete, null);
        }

        var skillCount = await dbContext.ProjectSkills.CountAsync(skill => skill.ProjectId == projectId, cancellationToken);
        var deliverableCount = await dbContext.ProjectDeliverables
            .CountAsync(deliverable => deliverable.ProjectId == projectId, cancellationToken);
        if (skillCount == 0 || deliverableCount == 0)
        {
            return (ProjectSubmitOutcome.Incomplete, null);
        }

        if (!IsTeamCapacityValid(project.MinTeamSize, project.MaxTeamSize, project.ExpectedStudentCount))
        {
            return (ProjectSubmitOutcome.Incomplete, null);
        }

        if (project.AllowanceAmount is > 0 && string.IsNullOrWhiteSpace(project.AllowanceCurrency))
        {
            return (ProjectSubmitOutcome.Incomplete, null);
        }

        if (!project.ApplicationDeadline.HasValue || project.ApplicationDeadline.Value <= DateTimeOffset.UtcNow)
        {
            return (ProjectSubmitOutcome.InvalidDeadline, null);
        }

        var now = DateTimeOffset.UtcNow;
        project.SubmitForApproval(userId, now);
        dbContext.ProjectApprovals.Add(new ProjectApproval(projectId, ProjectDecision.SUBMITTED, userId, now, null));

        if (notificationWriter is not null)
        {
            var adminUserIds = await dbContext.Users.AsNoTracking()
                .Where(u => u.IsActive && u.UserRoles.Any(ur => ur.Role.NormalizedName == "ADMIN" || ur.Role.NormalizedName == "SUPER_ADMIN"))
                .Select(u => u.Id)
                .Distinct()
                .ToListAsync(cancellationToken);
            var payload = System.Text.Json.JsonSerializer.Serialize(new
            {
                projectId = project.Id,
                projectTitle = project.Title,
                companyName = company.Name,
                url = $"/admin/approvals/projects/{project.Id}",
            });
            foreach (var adminUserId in adminUserIds)
            {
                notificationWriter.Add(new DNTU.SkillBridge.Application.Notifications.NotificationMessage(
                    adminUserId,
                    "PROJECT_SUBMITTED",
                    $"Đề tài mới cần duyệt: “{project.Title}” ({company.Name})",
                    payload));
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return (ProjectSubmitOutcome.Submitted, await ProjectDetailAsync(companyId, projectId, cancellationToken));
    }

    /// <summary>Company-side cancellation; only drafts and pending-approval projects can be cancelled by the company.</summary>
    public async Task<(ProjectCancelOutcome Outcome, CompanyProjectDetailResponse? Project)> CancelAsync(
        Guid companyId, Guid projectId, Guid userId, CancellationToken cancellationToken)
    {
        var project = await dbContext.Projects
            .AsTracking()
            .SingleOrDefaultAsync(item => item.Id == projectId && item.CompanyId == companyId && item.IsActive, cancellationToken);
        if (project is null)
        {
            return (ProjectCancelOutcome.NotFound, null);
        }

        if (project.Status is not (ProjectStatus.DRAFT or ProjectStatus.PENDING_APPROVAL))
        {
            return (ProjectCancelOutcome.InvalidTransition, null);
        }

        var now = DateTimeOffset.UtcNow;
        project.Cancel();
        var boundTeams = await dbContext.Teams
            .Where(t => t.TargetProjectId == projectId ||
                        dbContext.Applications.Any(a => a.ProjectId == projectId &&
                                                        a.Status == ApplicationStatus.ACCEPTED &&
                                                        a.TeamId == t.Id))
            .ToListAsync(cancellationToken);
        foreach (var team in boundTeams)
        {
            team.ReleaseFromCompletedProject();
        }
        dbContext.ProjectApprovals.Add(new ProjectApproval(projectId, ProjectDecision.CANCELLED, userId, now, null));
        await dbContext.SaveChangesAsync(cancellationToken);

        return (ProjectCancelOutcome.Cancelled, await ProjectDetailAsync(companyId, projectId, cancellationToken));
    }

    /// <summary>Company reopens a rejected/changes-requested/cancelled project back into an editable DRAFT.</summary>
    public async Task<(ProjectReopenOutcome Outcome, CompanyProjectDetailResponse? Project)> ReopenAsync(
        Guid companyId, Guid projectId, Guid userId, CancellationToken cancellationToken)
    {
        var project = await dbContext.Projects
            .AsTracking()
            .SingleOrDefaultAsync(item => item.Id == projectId && item.CompanyId == companyId && item.IsActive, cancellationToken);
        if (project is null)
        {
            return (ProjectReopenOutcome.NotFound, null);
        }

        if (project.Status is not (ProjectStatus.REJECTED or ProjectStatus.CHANGES_REQUESTED or ProjectStatus.CANCELLED))
        {
            return (ProjectReopenOutcome.InvalidTransition, null);
        }

        var now = DateTimeOffset.UtcNow;
        project.Reopen();
        dbContext.ProjectApprovals.Add(new ProjectApproval(projectId, ProjectDecision.REOPENED, userId, now, null));
        await dbContext.SaveChangesAsync(cancellationToken);

        return (ProjectReopenOutcome.Reopened, await ProjectDetailAsync(companyId, projectId, cancellationToken));
    }

    /// <summary>Company closes application intake early; the expired-deadline check in ApplyToProjectAsync does the gating.</summary>
    public async Task<(ProjectCloseApplicationsOutcome Outcome, CompanyProjectDetailResponse? Project)> CloseApplicationsAsync(
        Guid companyId, Guid projectId, CancellationToken cancellationToken)
    {
        var project = await dbContext.Projects
            .AsTracking()
            .SingleOrDefaultAsync(item => item.Id == projectId && item.CompanyId == companyId && item.IsActive, cancellationToken);
        if (project is null)
        {
            return (ProjectCloseApplicationsOutcome.NotFound, null);
        }

        if (project.Status is not (ProjectStatus.APPROVED or ProjectStatus.RECRUITING))
        {
            return (ProjectCloseApplicationsOutcome.InvalidTransition, null);
        }

        try
        {
            project.CloseApplications(DateTimeOffset.UtcNow);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (InvalidOperationException)
        {
            return (ProjectCloseApplicationsOutcome.InvalidTransition, null);
        }

        return (ProjectCloseApplicationsOutcome.Closed, await ProjectDetailAsync(companyId, projectId, cancellationToken));
    }

    /// <summary>Admin approval queue: every non-DRAFT active project, newest submission first, optional status and search filters.</summary>
    public async Task<PagedResponse<AdminApprovalListItemResponse>> ListApprovalsAsync(
        string? status, AdminApprovalQuery query, CancellationToken cancellationToken)
    {
        var effectiveStatus = ParseStatusFilter(status);

        var baseQuery = dbContext.Projects
            .AsNoTracking()
            .Where(project => project.IsActive && project.Status != ProjectStatus.DRAFT)
            .Join(dbContext.Companies.AsNoTracking(),
                project => project.CompanyId,
                company => company.Id,
                (project, company) => new { project, CompanyName = company.Name, CompanyLogoUrl = company.LogoUrl });

        if (effectiveStatus.HasValue)
        {
            var wanted = effectiveStatus.Value;
            baseQuery = baseQuery.Where(row => row.project.Status == wanted);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim().ToLowerInvariant();
            baseQuery = baseQuery.Where(row =>
                row.project.Title.ToLower().Contains(search) || row.CompanyName.ToLower().Contains(search));
        }

        var totalItems = await baseQuery.CountAsync(cancellationToken);

        var rows = await baseQuery
            .OrderByDescending(row => row.project.SubmittedAt)
            .ThenByDescending(row => row.project.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        var items = new List<AdminApprovalListItemResponse>(rows.Count);
        foreach (var row in rows)
        {
            var lastDecision = await dbContext.ProjectApprovals
                .AsNoTracking()
                .Where(approval => approval.ProjectId == row.project.Id)
                .OrderByDescending(approval => approval.DecidedAt)
                .ThenByDescending(approval => approval.Id)
                .Select(approval => new { approval.Decision, approval.DecidedAt })
                .FirstOrDefaultAsync(cancellationToken);

            items.Add(new AdminApprovalListItemResponse(
                row.project.Id,
                row.project.Title,
                row.CompanyName,
                row.CompanyLogoUrl,
                row.project.Status.ToString(),
                row.project.SubmittedAt,
                lastDecision?.Decision.ToString(),
                lastDecision?.DecidedAt,
                row.project.GetIllustrationUrls()));
        }

        return new PagedResponse<AdminApprovalListItemResponse>(
            items, PageMetadata.Create(query.Page, query.PageSize, totalItems));
    }

    /// <summary>Admin detail view with the full append-only decision history (oldest first).</summary>
    public async Task<AdminApprovalDetailResponse?> GetApprovalDetailAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await dbContext.Projects
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == projectId && item.IsActive, cancellationToken);
        if (project is null)
        {
            return null;
        }

        var companyInfo = await dbContext.Companies
            .AsNoTracking()
            .Where(company => company.Id == project.CompanyId)
            .Select(company => new { company.Name, company.LogoUrl })
            .SingleOrDefaultAsync(cancellationToken);

        var history = (await dbContext.ProjectApprovals
            .AsNoTracking()
            .Where(approval => approval.ProjectId == projectId)
            .OrderBy(approval => approval.DecidedAt)
            .ThenBy(approval => approval.Id)
            .ToListAsync(cancellationToken))
            .Select(approval => new ApprovalHistoryItem(
                approval.Id, approval.Decision.ToString(), approval.Note, approval.DecidedByUserId, approval.DecidedAt))
            .ToList();

        var skillCount = await dbContext.ProjectSkills.CountAsync(skill => skill.ProjectId == projectId, cancellationToken);
        var deliverableCount = await dbContext.ProjectDeliverables.CountAsync(deliverable => deliverable.ProjectId == projectId, cancellationToken);

        var skills = await (from projectSkill in dbContext.ProjectSkills.AsNoTracking()
                            join skill in dbContext.Skills.AsNoTracking() on projectSkill.SkillId equals skill.Id
                            where projectSkill.ProjectId == projectId
                            orderby skill.Name
                            select new ApprovalSkillItem(
                                skill.Id, skill.Name,
                                projectSkill.RequirementLevel.ToString(),
                                projectSkill.IsRequired))
            .ToListAsync(cancellationToken);

        var deliverables = await dbContext.ProjectDeliverables.AsNoTracking()
            .Where(deliverable => deliverable.ProjectId == projectId)
            .OrderBy(deliverable => deliverable.SortOrder)
            .ThenBy(deliverable => deliverable.Id)
            .Select(deliverable => new ApprovalDeliverableItem(
                deliverable.Id, deliverable.Name, deliverable.Description, deliverable.SortOrder))
            .ToListAsync(cancellationToken);

        return new AdminApprovalDetailResponse(
            project.Id,
            project.Title,
            project.Slug,
            companyInfo?.Name ?? "Unknown company",
            project.Status.ToString(),
            project.Code,
            project.Summary,
            project.ProblemStatement,
            project.Difficulty.ToString(),
            project.WorkType.ToString(),
            project.DurationWeeks,
            project.ApplicationDeadline,
            project.ExpectedStudentCount,
            project.MinTeamSize,
            project.MaxTeamSize,
            project.AllowanceAmount,
            project.AllowanceCurrency,
            skillCount,
            deliverableCount,
            skills,
            deliverables,
            project.SubmittedAt,
            project.ApprovedAt,
            project.PublishedAt,
            history,
            companyInfo?.LogoUrl,
            project.GetIllustrationUrls());
    }

    /// <summary>
    /// Applies an admin decision atomically: the state transition and the append-only
    /// history row are saved in a single transaction (read-modify-write, 13.05).
    /// </summary>
    public async Task<(AdminDecisionOutcome Outcome, AdminApprovalDetailResponse? Detail)> DecideAsync(
        Guid projectId, Guid adminUserId, ProjectDecision decision, string? note, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        var project = await dbContext.Projects
            .AsTracking()
            .SingleOrDefaultAsync(item => item.Id == projectId && item.IsActive, cancellationToken);
        if (project is null)
        {
            return (AdminDecisionOutcome.NotFound, null);
        }

        var now = DateTimeOffset.UtcNow;
        try
        {
            switch (decision)
            {
                case ProjectDecision.APPROVED:
                    project.Approve(adminUserId, now);
                    RecordProjectPublishedActivity(project, now);
                    break;
                case ProjectDecision.CHANGES_REQUESTED:
                    project.RequestChanges();
                    NotifyCompanyProjectDecision(project, "PROJECT_CHANGES_REQUESTED", $"Đề tài “{project.Title}” cần chỉnh sửa theo góp ý của Khoa/Admin", note);
                    break;
                case ProjectDecision.REJECTED:
                    project.Reject();
                    NotifyCompanyProjectDecision(project, "PROJECT_REJECTED", $"Đề tài “{project.Title}” chưa được phê duyệt", note);
                    break;
                case ProjectDecision.SUSPENDED:
                    project.Suspend();
                    NotifyCompanyProjectDecision(project, "PROJECT_SUSPENDED", $"Đề tài “{project.Title}” đã tạm ngưng hoạt động", note);
                    break;
                case ProjectDecision.RESUMED:
                    project.Resume();
                    NotifyCompanyProjectDecision(project, "PROJECT_RESUMED", $"Đề tài “{project.Title}” đã được mở lại", note);
                    break;
                default:
                    // SUBMITTED/CANCELLED/REOPENED are company-side records, never admin decisions.
                    return (AdminDecisionOutcome.InvalidTransition, null);
            }

            dbContext.ProjectApprovals.Add(new ProjectApproval(projectId, decision, adminUserId, now, note));
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (InvalidOperationException)
        {
            return (AdminDecisionOutcome.InvalidTransition, null);
        }

        return (AdminDecisionOutcome.Applied, await GetApprovalDetailAsync(projectId, cancellationToken));
    }

    /// <summary>Ghi hoạt động PROJECT_PUBLISHED vào Bảng tin của người theo dõi công ty.</summary>
    private void RecordProjectPublishedActivity(DNTU.SkillBridge.Domain.Projects.Project project, DateTimeOffset now)
    {
        var ownerUserId = dbContext.CompanyMembers
            .Where(member => member.CompanyId == project.CompanyId)
            .OrderBy(member => member.Role)
            .Select(member => (Guid?)member.UserId)
            .FirstOrDefault();
        if (ownerUserId is null) return;

        // Company nav khong duoc Include trong DecideAsync -> truy van rieng.
        var companyName = dbContext.Companies
            .Where(company => company.Id == project.CompanyId)
            .Select(company => company.Name)
            .FirstOrDefault();

        socialActivityWriter.Add(new SocialActivityMessage(
            ownerUserId.Value,
            DNTU.SkillBridge.Domain.Social.SocialActivityType.PROJECT_PUBLISHED,
            $"{companyName} vừa đăng đề tài mới",
            project.Title,
            $"/projects/{project.Id}",
            project.Id));

        // Thông báo cho chính chủ doanh nghiệp: đề tài đã được duyệt, sẵn sàng nhận hồ sơ.
        notificationWriter?.Add(new DNTU.SkillBridge.Application.Notifications.NotificationMessage(
            ownerUserId.Value,
            "PROJECT_APPROVED",
            $"Đề tài “{project.Title}” đã được duyệt — có thể mở nhận hồ sơ",
            System.Text.Json.JsonSerializer.Serialize(new
            {
                projectId = project.Id,
                projectTitle = project.Title,
                url = $"/company/projects/{project.Id}",
            })));
    }

    private void NotifyCompanyProjectDecision(DNTU.SkillBridge.Domain.Projects.Project project, string type, string title, string? note)
    {
        if (notificationWriter is null) return;
        var memberUserIds = dbContext.CompanyMembers
            .Where(member => member.CompanyId == project.CompanyId)
            .Select(member => member.UserId)
            .Distinct()
            .ToList();
        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            projectId = project.Id,
            projectTitle = project.Title,
            note,
            url = $"/company/projects/{project.Id}",
        });
        foreach (var memberUserId in memberUserIds)
        {
            notificationWriter.Add(new DNTU.SkillBridge.Application.Notifications.NotificationMessage(memberUserId, type, title, payload));
        }
    }

    /// <summary>Statuses that make a project publicly browsable (Project.IsPubliclyVisible).</summary>
    private static readonly ProjectStatus[] PubliclyVisibleStatuses =
    [
        ProjectStatus.APPROVED,
        ProjectStatus.RECRUITING,
        ProjectStatus.IN_PROGRESS,
        ProjectStatus.COMPLETED
    ];

    private static readonly string[] PublicAllowedSorts = ["newest", "oldest", "deadline", "title", "allowance"];

    /// <summary>True when the given sort key is on the public allow-list (14.03).</summary>
    public static bool IsPublicSortAllowed(string? sort) =>
        string.IsNullOrWhiteSpace(sort) ||
        PublicAllowedSorts.Contains(sort.Trim().ToLowerInvariant(), StringComparer.Ordinal);

    /// <summary>
    /// Public browse/search endpoint. Only active projects in publicly visible statuses
    /// (APPROVED/RECRUITING/IN_PROGRESS/COMPLETED) are returned; filters combine with AND
    /// and every sort is deterministic through an Id tiebreak.
    /// </summary>
    public async Task<PagedResponse<PublicProjectListItemResponse>> SearchPublicProjectsAsync(
        PublicProjectFilterQuery query, CancellationToken cancellationToken)
    {
        var effectiveSort = string.IsNullOrWhiteSpace(query.Sort)
            ? "newest"
            : query.Sort.Trim().ToLowerInvariant();

        var baseQuery = dbContext.Projects
            .AsNoTracking()
            .Where(project => project.IsActive && PubliclyVisibleStatuses.Contains(project.Status));

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = $"%{query.Search.Trim()}%";
            baseQuery = baseQuery.Where(project =>
                EF.Functions.Like(project.Title, pattern) ||
                (project.Summary != null && EF.Functions.Like(project.Summary, pattern)));
        }

        if (query.SkillId.HasValue)
        {
            var skillId = query.SkillId.Value;
            baseQuery = baseQuery.Where(project => dbContext.ProjectSkills.Any(skill =>
                skill.ProjectId == project.Id && skill.SkillId == skillId));
        }

        if (query.IndustryId.HasValue)
        {
            var industryId = query.IndustryId.Value;
            baseQuery = baseQuery.Where(project => project.IndustryId == industryId);
        }

        if (Enum.TryParse<ProjectDifficulty>(query.Difficulty?.Trim(), ignoreCase: true, out var difficulty))
        {
            baseQuery = baseQuery.Where(project => project.Difficulty == difficulty);
        }

        if (Enum.TryParse<ProjectWorkType>(query.WorkType?.Trim(), ignoreCase: true, out var workType))
        {
            baseQuery = baseQuery.Where(project => project.WorkType == workType);
        }

        if (Enum.TryParse<ProjectStatus>(query.ApplicationStatus?.Trim(), ignoreCase: true, out var status) &&
            PubliclyVisibleStatuses.Contains(status))
        {
            baseQuery = baseQuery.Where(project => project.Status == status);
        }

        if (query.DurationMin.HasValue)
        {
            baseQuery = baseQuery.Where(project => project.DurationWeeks >= query.DurationMin.Value);
        }

        if (query.DurationMax.HasValue)
        {
            baseQuery = baseQuery.Where(project => project.DurationWeeks <= query.DurationMax.Value);
        }

        if (query.AllowanceMin.HasValue)
        {
            baseQuery = baseQuery.Where(project => project.AllowanceAmount != null && project.AllowanceAmount >= query.AllowanceMin.Value);
        }

        if (query.AllowanceMax.HasValue)
        {
            baseQuery = baseQuery.Where(project => project.AllowanceAmount != null && project.AllowanceAmount <= query.AllowanceMax.Value);
        }

        var totalItems = await baseQuery.CountAsync(cancellationToken);

        var orderedQuery = effectiveSort switch
        {
            "oldest" => baseQuery.OrderBy(project => project.CreatedAt).ThenBy(project => project.Id),
            // Nulls last for deadline/allowance sorts, mirroring ListCompanyProjectsAsync.
            "deadline" => baseQuery
                .OrderBy(project => project.ApplicationDeadline == null)
                .ThenBy(project => project.ApplicationDeadline)
                .ThenBy(project => project.Id),
            "title" => baseQuery.OrderBy(project => project.NormalizedTitle).ThenBy(project => project.Id),
            "allowance" => baseQuery
                .OrderBy(project => project.AllowanceAmount == null)
                .ThenByDescending(project => project.AllowanceAmount)
                .ThenBy(project => project.Id),
            _ => baseQuery.OrderByDescending(project => project.CreatedAt).ThenByDescending(project => project.Id)
        };

        var rows = await orderedQuery
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Join(dbContext.Companies.AsNoTracking(),
                project => project.CompanyId,
                company => company.Id,
                (project, company) => new
                {
                    project.Id,
                    project.Code,
                    project.Title,
                    project.Slug,
                    project.Summary,
                    project.Status,
                    project.Difficulty,
                    project.WorkType,
                    project.DurationWeeks,
                    project.ApplicationDeadline,
                    project.ExpectedStudentCount,
                    project.AllowanceAmount,
                    project.AllowanceCurrency,
                    project.IllustrationUrlsJson,
                    project.Kind,
                    CompanyName = company.Name,
                    CompanySlug = company.Slug,
                    CompanyLogoUrl = company.LogoUrl
                })
            .ToListAsync(cancellationToken);

        var projectIds = rows.Select(row => row.Id).ToList();
        var skillNamesByProject = await LoadSkillNamesAsync(projectIds, cancellationToken);

        var memberStudentRows = await (
            from m in dbContext.ProjectMembers.AsNoTracking()
            where projectIds.Contains(m.ProjectId) && m.IsActive
            join s in dbContext.StudentProfiles.AsNoTracking() on m.StudentId equals s.Id
            join u in dbContext.Users.AsNoTracking() on s.UserId equals u.Id
            select new
            {
                m.ProjectId,
                StudentId = s.Id,
                u.DisplayName,
                s.AvatarUrl
            }
        ).ToListAsync(cancellationToken);

        var acceptedAppRows = await (
            from a in dbContext.Applications.AsNoTracking()
            where projectIds.Contains(a.ProjectId) && a.Status == ApplicationStatus.ACCEPTED
            join s in dbContext.StudentProfiles.AsNoTracking() on a.StudentId equals s.Id
            join u in dbContext.Users.AsNoTracking() on s.UserId equals u.Id
            select new
            {
                a.ProjectId,
                StudentId = s.Id,
                u.DisplayName,
                s.AvatarUrl
            }
        ).ToListAsync(cancellationToken);

        var allProjectMembers = memberStudentRows
            .Concat(acceptedAppRows)
            .GroupBy(x => new { x.ProjectId, x.StudentId })
            .Select(g => g.First())
            .GroupBy(x => x.ProjectId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyCollection<PublicProjectMemberSummary>)g
                    .Select(x => new PublicProjectMemberSummary(x.StudentId, x.DisplayName, x.AvatarUrl))
                    .ToList()
            );

        var currentCountsByProject = allProjectMembers.ToDictionary(g => g.Key, g => g.Value.Count);
        var supervisors = await LoadProjectSupervisorsAsync(projectIds, cancellationToken);

        var items = rows
            .Select(row =>
            {
                supervisors.TryGetValue(row.Id, out var sup);
                return new PublicProjectListItemResponse(
                    row.Id,
                    row.Code,
                    row.Title,
                    row.Slug,
                    row.Summary,
                    row.Status.ToString(),
                    row.Difficulty.ToString(),
                    row.WorkType.ToString(),
                    row.DurationWeeks,
                    row.ApplicationDeadline,
                    row.ExpectedStudentCount,
                    row.AllowanceAmount,
                    row.AllowanceCurrency,
                    row.CompanyName,
                    row.CompanySlug,
                    skillNamesByProject.GetValueOrDefault(row.Id, []),
                    currentCountsByProject.GetValueOrDefault(row.Id, 0),
                    allProjectMembers.GetValueOrDefault(row.Id, []),
                    row.CompanyLogoUrl,
                    Project.ParseIllustrationUrls(row.IllustrationUrlsJson),
                    sup?.Name,
                    sup?.Title,
                    sup?.Status,
                    row.Kind.ToString());
            })
            .ToList();

        return new PagedResponse<PublicProjectListItemResponse>(
            items, PageMetadata.Create(query.Page, query.PageSize, totalItems));
    }

    /// <summary>Public detail by slug; null when the project is missing, inactive, or not publicly visible.</summary>
    public async Task<PublicProjectDetailResponse?> GetPublicProjectBySlugAsync(
        string slug, CancellationToken cancellationToken)
    {
        var isGuid = Guid.TryParse(slug, out var projectId);
        var project = await dbContext.Projects
            .AsNoTracking()
            .Include(item => item.Deliverables)
            .SingleOrDefaultAsync(item => (item.Slug == slug || (isGuid && item.Id == projectId)) && item.IsActive && PubliclyVisibleStatuses.Contains(item.Status), cancellationToken);
        if (project is null)
        {
            return null;
        }

        var company = await dbContext.Companies
            .AsNoTracking()
            .Where(company => company.Id == project.CompanyId)
            .Select(company => new { company.Id, company.Name, company.Slug, company.LogoUrl })
            .SingleOrDefaultAsync(cancellationToken);
        if (company is null)
        {
            return null;
        }

        // Owner (user) đại diện doanh nghiệp cho nút Theo dõi / Nhắn tin ở trang chi tiết đề tài.
        var companyOwnerUserId = await dbContext.CompanyMembers
            .AsNoTracking()
            .Where(member => member.CompanyId == project.CompanyId)
            .OrderBy(member => member.Role)
            .Select(member => (Guid?)member.UserId)
            .FirstOrDefaultAsync(cancellationToken);

        string? industryName = null;
        if (project.IndustryId.HasValue)
        {
            industryName = await dbContext.Industries
                .Where(industry => industry.Id == project.IndustryId)
                .Select(industry => industry.Name)
                .SingleOrDefaultAsync(cancellationToken);
        }

        var skills = await LoadPublicSkillsAsync([project.Id], cancellationToken);

        var deliverables = project.Deliverables
            .OrderBy(deliverable => deliverable.SortOrder)
            .ThenBy(deliverable => deliverable.Id)
            .Select(deliverable => new PublicProjectDeliverableResponse(deliverable.Name, deliverable.Description, deliverable.SortOrder))
            .ToList();

        var memberStudentRows = await (
            from m in dbContext.ProjectMembers.AsNoTracking()
            where m.ProjectId == project.Id && m.IsActive
            join s in dbContext.StudentProfiles.AsNoTracking() on m.StudentId equals s.Id
            join u in dbContext.Users.AsNoTracking() on s.UserId equals u.Id
            select new PublicProjectMemberSummary(s.Id, u.DisplayName, s.AvatarUrl)
        ).ToListAsync(cancellationToken);

        var acceptedAppRows = await (
            from a in dbContext.Applications.AsNoTracking()
            where a.ProjectId == project.Id && a.Status == ApplicationStatus.ACCEPTED
            join s in dbContext.StudentProfiles.AsNoTracking() on a.StudentId equals s.Id
            join u in dbContext.Users.AsNoTracking() on s.UserId equals u.Id
            select new PublicProjectMemberSummary(s.Id, u.DisplayName, s.AvatarUrl)
        ).ToListAsync(cancellationToken);

        var distinctMembers = memberStudentRows
            .Concat(acceptedAppRows)
            .GroupBy(x => x.StudentId)
            .Select(g => g.First())
            .ToList();

        var currentStudentCount = distinctMembers.Count;
        var supervisors = await LoadProjectSupervisorsAsync([project.Id], cancellationToken);
        supervisors.TryGetValue(project.Id, out var sup);

        return new PublicProjectDetailResponse(
            project.Id,
            project.Code,
            project.Title,
            project.Slug,
            project.Summary,
            project.ProblemStatement,
            project.BusinessRequirements,
            project.TechnicalConstraints,
            project.Status.ToString(),
            project.Difficulty.ToString(),
            project.WorkType.ToString(),
            project.DurationWeeks,
            project.ApplicationDeadline,
            project.CreatedAt,
            project.MinTeamSize,
            project.MaxTeamSize,
            project.ExpectedStudentCount,
            project.AllowanceAmount,
            project.AllowanceCurrency,
            company.Id,
            company.Name,
            company.Slug,
            project.IndustryId,
            industryName,
            skills.GetValueOrDefault(project.Id, []),
            deliverables,
            currentStudentCount,
            distinctMembers,
            project.GetIllustrationUrls(),
            company.LogoUrl,
            sup?.Name,
            sup?.Title,
            sup?.Status,
            companyOwnerUserId,
            project.Kind.ToString());
    }

    /// <summary>Skill requirements of one publicly visible project; null when the project is not publicly accessible.</summary>
    public async Task<IReadOnlyCollection<PublicProjectSkillResponse>?> ListPublicProjectSkillsAsync(
        Guid projectId, CancellationToken cancellationToken)
    {
        var isVisible = await dbContext.Projects
            .AsNoTracking()
            .AnyAsync(project => project.Id == projectId && project.IsActive && PubliclyVisibleStatuses.Contains(project.Status), cancellationToken);
        if (!isVisible)
        {
            return null;
        }

        var grouped = await LoadPublicSkillsAsync([projectId], cancellationToken);
        return grouped.GetValueOrDefault(projectId, []);
    }

    /// <summary>
    /// Projects sharing at least one skill with the given project, ranked by shared-skill
    /// count then newest; the source project itself and inaccessible projects are excluded.
    /// </summary>
    public async Task<IReadOnlyCollection<PublicProjectListItemResponse>?> ListRelatedProjectsAsync(
        Guid projectId, int take, CancellationToken cancellationToken)
    {
        var source = await dbContext.Projects
            .AsNoTracking()
            .SingleOrDefaultAsync(project => project.Id == projectId && project.IsActive && PubliclyVisibleStatuses.Contains(project.Status), cancellationToken);
        if (source is null)
        {
            return null;
        }

        var sourceSkillIds = await dbContext.ProjectSkills
            .AsNoTracking()
            .Where(skill => skill.ProjectId == projectId)
            .Select(skill => skill.SkillId)
            .ToListAsync(cancellationToken);
        if (sourceSkillIds.Count == 0)
        {
            return [];
        }

        // One grouped query ranks candidates by shared-skill count; no navigation loading.
        var ranked = await dbContext.ProjectSkills
            .AsNoTracking()
            .Where(skill => skill.ProjectId != projectId &&
                            sourceSkillIds.Contains(skill.SkillId) &&
                            dbContext.Projects.Any(project =>
                                project.Id == skill.ProjectId &&
                                project.IsActive &&
                                PubliclyVisibleStatuses.Contains(project.Status)))
            .GroupBy(skill => skill.ProjectId)
            .Select(group => new { ProjectId = group.Key, SharedCount = group.Count() })
            .ToListAsync(cancellationToken);

        var relatedIds = ranked
            .OrderByDescending(item => item.SharedCount)
            .ThenByDescending(item => item.ProjectId)
            .Take(Math.Clamp(take, 1, 20))
            .Select(item => item.ProjectId)
            .ToList();
        if (relatedIds.Count == 0)
        {
            return [];
        }

        var rows = await dbContext.Projects
            .AsNoTracking()
            .Where(project => relatedIds.Contains(project.Id))
            .Select(project => new
            {
                project.Id,
                project.Code,
                project.Title,
                project.Slug,
                project.Summary,
                project.Status,
                project.Difficulty,
                project.WorkType,
                project.DurationWeeks,
                project.ApplicationDeadline,
                project.ExpectedStudentCount,
                project.AllowanceAmount,
                project.AllowanceCurrency,
                project.IllustrationUrlsJson,
                project.Kind,
                project.CreatedAt,
                project.CompanyId,
                CompanyName = project.Company.Name,
                CompanySlug = project.Company.Slug,
                CompanyLogoUrl = project.Company.LogoUrl
            })
            .ToListAsync(cancellationToken);

        // Preserve the ranking order computed above.
        var orderIndex = relatedIds
            .Select((id, index) => (id, index))
            .ToDictionary(pair => pair.id, pair => pair.index);
        var ordered = rows
            .OrderBy(row => orderIndex[row.Id])
            .ToList();

        var relProjectIds = ordered.Select(row => row.Id).ToList();
        var skillNamesByProject = await LoadSkillNamesAsync(relProjectIds, cancellationToken);

        var memberStudentRowsRel = await (
            from m in dbContext.ProjectMembers.AsNoTracking()
            where relProjectIds.Contains(m.ProjectId) && m.IsActive
            join s in dbContext.StudentProfiles.AsNoTracking() on m.StudentId equals s.Id
            join u in dbContext.Users.AsNoTracking() on s.UserId equals u.Id
            select new
            {
                m.ProjectId,
                StudentId = s.Id,
                u.DisplayName,
                s.AvatarUrl
            }
        ).ToListAsync(cancellationToken);

        var acceptedAppRowsRel = await (
            from a in dbContext.Applications.AsNoTracking()
            where relProjectIds.Contains(a.ProjectId) && a.Status == ApplicationStatus.ACCEPTED
            join s in dbContext.StudentProfiles.AsNoTracking() on a.StudentId equals s.Id
            join u in dbContext.Users.AsNoTracking() on s.UserId equals u.Id
            select new
            {
                a.ProjectId,
                StudentId = s.Id,
                u.DisplayName,
                s.AvatarUrl
            }
        ).ToListAsync(cancellationToken);

        var allRelProjectMembers = memberStudentRowsRel
            .Concat(acceptedAppRowsRel)
            .GroupBy(x => new { x.ProjectId, x.StudentId })
            .Select(g => g.First())
            .GroupBy(x => x.ProjectId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyCollection<PublicProjectMemberSummary>)g
                    .Select(x => new PublicProjectMemberSummary(x.StudentId, x.DisplayName, x.AvatarUrl))
                    .ToList()
            );

        var currentCountsByRelProject = allRelProjectMembers.ToDictionary(g => g.Key, g => g.Value.Count);
        var relSupervisors = await LoadProjectSupervisorsAsync(relProjectIds, cancellationToken);

        return ordered
            .Select(row =>
            {
                relSupervisors.TryGetValue(row.Id, out var sup);
                return new PublicProjectListItemResponse(
                    row.Id,
                    row.Code,
                    row.Title,
                    row.Slug,
                    row.Summary,
                    row.Status.ToString(),
                    row.Difficulty.ToString(),
                    row.WorkType.ToString(),
                    row.DurationWeeks,
                    row.ApplicationDeadline,
                    row.ExpectedStudentCount,
                    row.AllowanceAmount,
                    row.AllowanceCurrency,
                    row.CompanyName,
                    row.CompanySlug,
                    skillNamesByProject.GetValueOrDefault(row.Id, []),
                    currentCountsByRelProject.GetValueOrDefault(row.Id, 0),
                    allRelProjectMembers.GetValueOrDefault(row.Id, []),
                    row.CompanyLogoUrl,
                    Project.ParseIllustrationUrls(row.IllustrationUrlsJson),
                    sup?.Name,
                    sup?.Title,
                    sup?.Status,
                    row.Kind.ToString());
            })
            .ToList();
    }

    /// <summary>Lists public milestones and deliverables for an active published project.</summary>
    public async Task<IReadOnlyCollection<object>> ListPublicProjectMilestonesAsync(
        Guid projectId, CancellationToken cancellationToken)
    {
        var rawMilestones = await dbContext.ProjectMilestones
            .AsNoTracking()
            .Where(milestone => milestone.ProjectId == projectId)
            .OrderBy(milestone => milestone.Sequence)
            .ThenBy(milestone => milestone.DueAt)
            .Select(milestone => new
            {
                milestone.Id,
                milestone.ProjectId,
                milestone.Title,
                milestone.Description,
                milestone.Sequence,
                milestone.DueAt,
                Status = milestone.Status.ToString()
            })
            .ToListAsync(cancellationToken);

        if (rawMilestones.Count == 0)
        {
            return [];
        }

        var milestoneIds = rawMilestones.Select(m => m.Id).ToList();

        var deliverables = await dbContext.MilestoneDeliverables
            .AsNoTracking()
            .Where(deliverable => milestoneIds.Contains(deliverable.MilestoneId))
            .Select(deliverable => new
            {
                deliverable.Id,
                deliverable.MilestoneId,
                deliverable.Name,
                deliverable.Criteria
            })
            .ToListAsync(cancellationToken);

        var deliverablesByMilestone = deliverables
            .GroupBy(d => d.MilestoneId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyCollection<PublicProjectMilestoneDeliverableResponse>)g
                    .Select(d => new PublicProjectMilestoneDeliverableResponse(d.Id, d.Name, d.Criteria))
                    .ToList());

        return rawMilestones.Select(m => new PublicProjectMilestoneResponse(
            m.Id,
            m.ProjectId,
            m.Title,
            m.Description,
            m.Sequence,
            m.DueAt,
            m.Status,
            deliverablesByMilestone.GetValueOrDefault(m.Id, [])))
            .ToList();
    }

    /// <summary>Is the project active and publicly visible? Guards sub-resource endpoints.</summary>
    public async Task<bool> IsPubliclyAccessibleAsync(Guid projectId, CancellationToken cancellationToken) =>
        await dbContext.Projects
            .AsNoTracking()
            .AnyAsync(project => project.Id == projectId && project.IsActive && PubliclyVisibleStatuses.Contains(project.Status), cancellationToken);

    /// <summary>
    /// One batched query resolves skill names for every project on the page (no N+1).
    /// </summary>
    private async Task<Dictionary<Guid, List<string>>> LoadSkillNamesAsync(
        IEnumerable<Guid> projectIds, CancellationToken cancellationToken)
    {
        var ids = projectIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var rows = await dbContext.ProjectSkills
            .AsNoTracking()
            .Where(skill => ids.Contains(skill.ProjectId))
            .Join(dbContext.Skills,
                projectSkill => projectSkill.SkillId,
                skill => skill.Id,
                (projectSkill, skill) => new { projectSkill.ProjectId, skill.Code, skill.Name })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(row => row.ProjectId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(row => row.Code, StringComparer.Ordinal)
                    .Select(row => row.Name)
                    .ToList());
    }

    /// <summary>Batched skill-requirement projection keyed by project id (no N+1).</summary>
    private async Task<Dictionary<Guid, List<PublicProjectSkillResponse>>> LoadPublicSkillsAsync(
        IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken)
    {
        if (projectIds.Count == 0)
        {
            return [];
        }

        var rows = await dbContext.ProjectSkills
            .AsNoTracking()
            .Where(skill => projectIds.Contains(skill.ProjectId))
            .Join(dbContext.Skills,
                projectSkill => projectSkill.SkillId,
                skill => skill.Id,
                (projectSkill, skill) => new
                {
                    projectSkill.ProjectId,
                    projectSkill.SkillId,
                    skill.Code,
                    skill.Name,
                    projectSkill.RequirementLevel,
                    projectSkill.IsRequired
                })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(row => row.ProjectId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(row => row.Code, StringComparer.Ordinal)
                    .Select(row => new PublicProjectSkillResponse(
                        row.SkillId, row.Name, row.RequirementLevel.ToString(), row.IsRequired))
                    .ToList());
    }

    private static ProjectStatus? ParseStatusFilter(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return null;
        }

        return Enum.TryParse<ProjectStatus>(status.Trim(), ignoreCase: true, out var parsed) ? parsed : null;
    }

    /// <summary>Returns the active team members for a company-owned project.</summary>
    public async Task<IReadOnlyCollection<object>?> GetProjectTeamAsync(
        Guid companyId, Guid projectId, CancellationToken cancellationToken)
    {
        var exists = await dbContext.Projects
            .AsNoTracking()
            .AnyAsync(project => project.Id == projectId && project.CompanyId == companyId && project.IsActive, cancellationToken);

        if (!exists)
        {
            return null;
        }

        var teamMembers = await (
            from member in dbContext.ProjectMembers.AsNoTracking()
            where member.ProjectId == projectId && member.IsActive
            join student in dbContext.StudentProfiles.AsNoTracking() on member.StudentId equals student.Id
            join user in dbContext.Users.AsNoTracking() on student.UserId equals user.Id
            orderby member.CreatedAt
            select new ProjectTeamMemberResponse(
                member.StudentId,
                student.UserId,
                user.DisplayName,
                student.StudentCode,
                user.Email,
                member.Role.ToString(),
                member.CreatedAt)
        ).ToListAsync(cancellationToken);

        return teamMembers;
    }

    public async Task<CompanyProjectProgressResponse?> GetProjectProgressAsync(
        Guid companyId, Guid projectId, CancellationToken cancellationToken)
    {
        var project = await dbContext.Projects
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == projectId && item.CompanyId == companyId && item.IsActive, cancellationToken);
        if (project is null)
        {
            return null;
        }

        var deliverableCount = await dbContext.ProjectDeliverables
            .AsNoTracking()
            .CountAsync(deliverable => deliverable.ProjectId == projectId, cancellationToken);
        var skillCount = await dbContext.ProjectSkills
            .AsNoTracking()
            .CountAsync(skill => skill.ProjectId == projectId, cancellationToken);

        return new CompanyProjectProgressResponse(
            project.Id, project.Status.ToString(), deliverableCount, skillCount, project.Status == ProjectStatus.DRAFT);
    }

    private static bool IsTeamCapacityValid(int minTeamSize, int maxTeamSize, int expectedStudentCount) =>
        minTeamSize <= maxTeamSize && expectedStudentCount >= minTeamSize && expectedStudentCount <= maxTeamSize;

    /// <summary>Returns an error token when an industry or skill id is missing/inactive; null when all valid.</summary>
    private async Task<string?> ValidateCatalogAsync(Guid? industryId, IEnumerable<ProjectSkillItem> skills, CancellationToken cancellationToken)
    {
        if (industryId.HasValue &&
            !await dbContext.Industries.AnyAsync(industry => industry.Id == industryId && industry.IsActive, cancellationToken))
        {
            return "industryId";
        }

        var skillIds = skills.Select(skill => skill.SkillId).Distinct().ToList();
        if (skillIds.Count > 0)
        {
            var activeSkillCount = await dbContext.Skills
                .CountAsync(skill => skillIds.Contains(skill.Id) && skill.IsActive, cancellationToken);
            if (activeSkillCount != skillIds.Count)
            {
                return "skills";
            }
        }

        return null;
    }

    private static void ApplySkills(Project project, IEnumerable<ProjectSkillItem> skills) =>
        project.ReplaceSkills(skills
            .GroupBy(skill => skill.SkillId)
            .Select(group => (group.Key, group.First().RequirementLevel, group.First().IsRequired)));

    private static void ApplyDeliverables(Project project, IEnumerable<ProjectDeliverableItem> deliverables) =>
        project.SetDeliverables(deliverables
            .Select((deliverable, index) => (deliverable.Name, deliverable.Description,
                index + 1)));

    private async Task AssignUniqueSlugAsync(string baseSlug, CancellationToken cancellationToken, Project project)
    {
        var slug = baseSlug;
        var suffix = 1;
        while (await dbContext.Projects.AnyAsync(item => item.Slug == slug, cancellationToken))
        {
            slug = $"{baseSlug}-{++suffix}";
        }

        project.AssignSlug(slug);
    }

    private async Task AssignUniqueCodeAsync(string baseCode, CancellationToken cancellationToken, Project project)
    {
        var code = baseCode;
        while (await dbContext.Projects.AnyAsync(item => item.Code == code, cancellationToken))
        {
            code = GenerateProjectCode();
        }

        project.AssignCode(code);
    }

    private static string GenerateProjectCode() =>
        $"PRJ-{Convert.ToHexString(RandomNumberGenerator.GetBytes(4))}"; // 8 uppercase hex chars

    private async Task<CompanyProjectDetailResponse?> ProjectDetailAsync(
        Guid companyId, Guid projectId, CancellationToken cancellationToken)
    {
        var project = await dbContext.Projects
            .AsNoTracking()
            .Include(item => item.Deliverables)
            .SingleOrDefaultAsync(item => item.Id == projectId && item.CompanyId == companyId, cancellationToken);
        if (project is null)
        {
            return null;
        }

        string? industryName = null;
        if (project.IndustryId.HasValue)
        {
            industryName = await dbContext.Industries
                .Where(industry => industry.Id == project.IndustryId)
                .Select(industry => industry.Name)
                .SingleOrDefaultAsync(cancellationToken);
        }

        var skillRows = await dbContext.ProjectSkills
            .AsNoTracking()
            .Where(skill => skill.ProjectId == projectId)
            .Join(dbContext.Skills,
                projectSkill => projectSkill.SkillId,
                skill => skill.Id,
                (projectSkill, skill) => new { projectSkill.SkillId, skill.Code, skill.Name, projectSkill.RequirementLevel, projectSkill.IsRequired })
            .ToListAsync(cancellationToken);

        var skills = skillRows
            .OrderBy(skill => skill.Code, StringComparer.Ordinal)
            .Select(skill => new ProjectSkillResponse(
                skill.SkillId, skill.Code, skill.Name, skill.RequirementLevel.ToString(), skill.IsRequired))
            .ToList();

        var deliverables = project.Deliverables
            .OrderBy(deliverable => deliverable.SortOrder)
            .ThenBy(deliverable => deliverable.Id)
            .Select(deliverable => new ProjectDeliverableResponse(deliverable.Id, deliverable.Name, deliverable.Description, deliverable.SortOrder))
            .ToList();

        var companyLogoUrl = await dbContext.Companies
            .AsNoTracking()
            .Where(company => company.Id == project.CompanyId)
            .Select(company => company.LogoUrl)
            .SingleOrDefaultAsync(cancellationToken);

        var supervisors = await LoadProjectSupervisorsAsync([project.Id], cancellationToken);
        supervisors.TryGetValue(project.Id, out var sup);
        var link = await dbContext.WorkspaceLinks.AsNoTracking()
            .FirstOrDefaultAsync(l => l.ProjectId == project.Id && l.Status == "ACTIVE", cancellationToken);

        return new CompanyProjectDetailResponse(
            project.Id,
            project.CompanyId,
            project.Code,
            project.Title,
            project.Slug,
            project.Status.ToString(),
            project.IsActive,
            project.Summary,
            project.ProblemStatement,
            project.BusinessRequirements,
            project.TechnicalConstraints,
            project.IndustryId,
            industryName,
            project.Difficulty,
            project.WorkType,
            project.DurationWeeks,
            project.ApplicationDeadline,
            project.ExpectedStudentCount,
            project.MinTeamSize,
            project.MaxTeamSize,
            project.AllowanceAmount,
            project.AllowanceCurrency,
            skills,
            deliverables,
            project.CreatedAt,
            project.UpdatedAt,
            project.SubmittedAt,
            project.ApprovedAt,
            project.PublishedAt,
            project.GetIllustrationUrls(),
            companyLogoUrl,
            sup?.Name,
            sup?.Title,
            sup?.Status,
            link?.TwWorkspaceSlug,
            link?.TwProjectId,
            link?.Status,
            project.Kind);
    }

    private sealed record ProjectSupervisorSummary(string Name, string? Title, string Status);

    private async Task<Dictionary<Guid, ProjectSupervisorSummary>> LoadProjectSupervisorsAsync(
        IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken)
    {
        if (projectIds.Count == 0) return new Dictionary<Guid, ProjectSupervisorSummary>();

        var rows = await (from assignment in dbContext.LecturerAssignments.AsNoTracking()
                          where projectIds.Contains(assignment.ProjectId)
                                && (assignment.Status == LecturerAssignmentStatus.ACTIVE
                                    || assignment.Status == LecturerAssignmentStatus.INVITED)
                          join lecturer in dbContext.LecturerProfiles.AsNoTracking() on assignment.LecturerId equals lecturer.Id
                          join user in dbContext.Users.AsNoTracking() on lecturer.UserId equals user.Id into userGroup
                          from u in userGroup.DefaultIfEmpty()
                          select new
                          {
                              assignment.ProjectId,
                              IsActive = assignment.Status == LecturerAssignmentStatus.ACTIVE,
                              IsPrimary = assignment.Role == LecturerAssignmentRole.PRIMARY,
                              assignment.AssignedAt,
                              Status = assignment.Status.ToString(),
                              Name = u != null && !string.IsNullOrWhiteSpace(u.DisplayName) ? u.DisplayName : lecturer.LecturerCode,
                              Title = lecturer.AcademicTitle
                          })
                          .ToListAsync(cancellationToken);

        return rows
            .GroupBy(r => r.ProjectId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var best = g.OrderByDescending(x => x.IsActive)
                                .ThenByDescending(x => x.IsPrimary)
                                .ThenByDescending(x => x.AssignedAt)
                                .First();
                    return new ProjectSupervisorSummary(best.Name, best.Title, best.Status);
                });
    }
}
