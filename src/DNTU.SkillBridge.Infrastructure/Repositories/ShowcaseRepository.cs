using System.Data;
using System.Text.Json;
using DNTU.SkillBridge.Application.Notifications;
using DNTU.SkillBridge.Application.Showcase;
using DNTU.SkillBridge.Application.Showcase.Repositories;
using DNTU.SkillBridge.Application.Workspaces;
using DNTU.SkillBridge.Domain.Academics;
using DNTU.SkillBridge.Domain.Identity;
using DNTU.SkillBridge.Domain.Lecturers;
using DNTU.SkillBridge.Domain.Milestones;
using DNTU.SkillBridge.Domain.Projects;
using DNTU.SkillBridge.Domain.Showcase;
using DNTU.SkillBridge.Domain.Workspaces;
using DNTU.SkillBridge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DNTU.SkillBridge.Infrastructure.Repositories;

/// <summary>
/// 100% real-data implementation of the public "Sản phẩm sinh viên" showcase.
/// Projects live status, progress, milestones, submissions, team members, mentor,
/// evaluations, and TeamWorkspace IoT 3D/2D and Wiki demos directly from the database.
/// </summary>
public sealed class ShowcaseRepository(
    AppDbContext dbContext,
    IConfiguration configuration,
    ITeamWorkspaceForwarder teamWorkspaceForwarder,
    INotificationWriter notificationWriter,
    ILogger<ShowcaseRepository> logger) : IShowcaseRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private sealed record TwProjectDemoInfo(
        string Kind,
        string? Key,
        string? IotShareToken,
        bool Has3DModel,
        List<(string ShareId, string Title)> PublicWikiPages);

    private string TeamWorkspacePublicUrl =>
        (configuration["Integration:TeamWorkspacePublicUrl"] ?? "http://localhost:5174").TrimEnd('/');

    public async Task<ShowcaseOverviewResponse> GetOverviewAsync(CancellationToken cancellationToken)
    {
        var items = (await LoadAllPublishedAsync(cancellationToken)).ToList();
        var stats = new ShowcaseStatsResponse(
            TotalProducts: items.Count,
            CompletedProducts: items.Count(i => string.Equals(i.ProjectStatus, nameof(ProjectStatus.COMPLETED), StringComparison.OrdinalIgnoreCase)),
            InProgressProducts: items.Count(i => string.Equals(i.ProjectStatus, nameof(ProjectStatus.IN_PROGRESS), StringComparison.OrdinalIgnoreCase)),
            LiveDemoCount: items.Count(i => i.LiveDemo.HasIotLive || !string.IsNullOrWhiteSpace(i.LiveDemo.WebDemoUrl) || !string.IsNullOrWhiteSpace(i.LiveDemo.VideoUrl) || i.LiveDemo.PublicWikiPages.Count > 0),
            TotalTasksCompleted: items.Sum(i => i.Progress.DoneTasks),
            TotalTasks: items.Sum(i => i.Progress.TotalTasks),
            PartnerCompaniesCount: items.Select(i => i.ClientCompany).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            StudentsInvolvedCount: items.SelectMany(i => i.Members).Select(m => m.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var featured = items.Where(i => i.IsFeatured).ToList();
        if (featured.Count == 0 && items.Count > 0)
        {
            featured = items.Take(1).ToList();
        }

        return new ShowcaseOverviewResponse(stats, featured, items);
    }

    public async Task<IReadOnlyCollection<StudentProductResponse>> GetStudentProductsAsync(CancellationToken cancellationToken) =>
        await LoadAllPublishedAsync(cancellationToken);

    public async Task<StudentProductResponse?> GetStudentProductBySlugAsync(string slug, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(slug)) return null;
        var normalized = slug.Trim().ToLowerInvariant();
        var all = await LoadAllPublishedAsync(cancellationToken);
        return all.FirstOrDefault(item => string.Equals(item.Slug, normalized, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(item => string.Equals(item.ProjectCode, normalized, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<ShowcaseInquiryResponse?> CreateInquiryAsync(
        string slug,
        CreateShowcaseInquiryRequest request,
        Guid? requesterUserId,
        CancellationToken cancellationToken)
    {
        var product = await GetStudentProductBySlugAsync(slug, cancellationToken);
        if (product is null) return null;

        var inquiry = new StudentProductInquiry(
            product.ProjectId,
            product.Slug,
            product.Title,
            request.Intent,
            request.FullName,
            request.Company,
            request.Email,
            request.Message,
            requesterUserId);

        dbContext.StudentProductInquiries.Add(inquiry);

        var overrideRow = await dbContext.StudentProducts
            .FirstOrDefaultAsync(sp => sp.ProjectId == product.ProjectId, cancellationToken);
        overrideRow?.IncrementInterestCount();

        var recipients = new HashSet<Guid>();
        var adminUserIds = await dbContext.UserRoles.AsNoTracking()
            .Join(dbContext.Roles.AsNoTracking(), ur => ur.RoleId, r => r.Id, (ur, r) => new { ur.UserId, r.Name })
            .Where(x => x.Name == RoleNames.Admin || x.Name == RoleNames.SuperAdmin)
            .Select(x => x.UserId)
            .ToListAsync(cancellationToken);
        foreach (var id in adminUserIds) recipients.Add(id);

        var lecturerUserIds = await dbContext.LecturerAssignments.AsNoTracking()
            .Where(la => la.ProjectId == product.ProjectId && la.Status == LecturerAssignmentStatus.ACTIVE)
            .Join(dbContext.LecturerProfiles.AsNoTracking(), la => la.LecturerId, lp => lp.Id, (la, lp) => lp.UserId)
            .ToListAsync(cancellationToken);
        foreach (var id in lecturerUserIds) recipients.Add(id);

        var studentLeaderUserIds = await dbContext.ProjectMembers.AsNoTracking()
            .Where(pm => pm.ProjectId == product.ProjectId && pm.IsActive && pm.Role == ProjectMemberRole.LEADER)
            .Join(dbContext.StudentProfiles.AsNoTracking(), pm => pm.StudentId, sp => sp.Id, (pm, sp) => sp.UserId)
            .ToListAsync(cancellationToken);
        foreach (var id in studentLeaderUserIds) recipients.Add(id);

        var companyId = await dbContext.Projects.AsNoTracking()
            .Where(p => p.Id == product.ProjectId)
            .Select(p => p.CompanyId)
            .FirstOrDefaultAsync(cancellationToken);
        if (companyId != Guid.Empty)
        {
            var companyUserIds = await dbContext.CompanyMembers.AsNoTracking()
                .Where(cm => cm.CompanyId == companyId)
                .Select(cm => cm.UserId)
                .ToListAsync(cancellationToken);
            foreach (var id in companyUserIds) recipients.Add(id);
        }

        var payloadJson = JsonSerializer.Serialize(new
        {
            inquiryId = inquiry.Id,
            projectId = product.ProjectId,
            productSlug = product.Slug,
            company = inquiry.Company,
            email = inquiry.Email,
            intent = inquiry.Intent,
            url = $"/products/{product.Slug}"
        }, JsonOptions);

        foreach (var recipientId in recipients)
        {
            notificationWriter.Add(new NotificationMessage(
                recipientId,
                "STUDENT_PRODUCT_INQUIRY",
                $"Yêu cầu hợp tác / demo: {product.Title} ({inquiry.Company})",
                payloadJson));
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return new ShowcaseInquiryResponse(
            inquiry.Id,
            inquiry.ProjectId,
            inquiry.ProductSlug,
            inquiry.ProductTitle,
            inquiry.Intent,
            inquiry.FullName,
            inquiry.Company,
            inquiry.Email,
            inquiry.Message,
            inquiry.CreatedAt,
            inquiry.RequesterUserId,
            inquiry.Status);
    }

    public async Task<IReadOnlyCollection<ShowcaseInquiryResponse>> ListInquiriesAsync(CancellationToken cancellationToken)
    {
        var rows = await dbContext.StudentProductInquiries.AsNoTracking()
            .OrderByDescending(i => i.CreatedAt)
            .Take(200)
            .ToListAsync(cancellationToken);

        return rows.Select(i => new ShowcaseInquiryResponse(
            i.Id,
            i.ProjectId,
            i.ProductSlug,
            i.ProductTitle,
            i.Intent,
            i.FullName,
            i.Company,
            i.Email,
            i.Message,
            i.CreatedAt,
            i.RequesterUserId,
            i.Status)).ToList();
    }

    public async Task<ProjectShowcaseConfigResponse?> GetProjectConfigAsync(
        Guid projectId,
        bool canFeature,
        CancellationToken cancellationToken)
    {
        var project = await dbContext.Projects.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == projectId && p.IsActive, cancellationToken);
        if (project is null) return null;

        var cfg = await dbContext.StudentProducts.AsNoTracking()
            .FirstOrDefaultAsync(sp => sp.ProjectId == projectId, cancellationToken);

        var link = await dbContext.WorkspaceLinks.AsNoTracking()
            .FirstOrDefaultAsync(l => l.ProjectId == projectId && l.Status == "ACTIVE", cancellationToken);

        var twInfoMap = link is not null
            ? await LoadTeamWorkspaceDemoInfoAsync(new Dictionary<Guid, Guid> { [projectId] = link.TwProjectId }, cancellationToken)
            : new Dictionary<Guid, TwProjectDemoInfo>();
        twInfoMap.TryGetValue(projectId, out var twInfo);

        var effectiveSlug = cfg?.Slug ?? project.Slug;
        var hasIotToken = !string.IsNullOrWhiteSpace(twInfo?.IotShareToken);
        var wikiPages = twInfo?.PublicWikiPages
            .Select(w => new StudentProductWikiPageResponse(
                w.ShareId,
                w.Title,
                $"{TeamWorkspacePublicUrl}/share/pages/{Uri.EscapeDataString(w.ShareId)}?embed=1",
                $"{TeamWorkspacePublicUrl}/share/pages/{Uri.EscapeDataString(w.ShareId)}"))
            .ToList() ?? [];

        return new ProjectShowcaseConfigResponse(
            ProjectId: project.Id,
            ProjectCode: project.Code,
            ProjectTitle: project.Title,
            ProjectSlug: effectiveSlug,
            ProjectStatus: project.Status.ToString(),
            ProjectKind: twInfo?.Kind ?? InferProjectKind(project),
            IsLinkedToTeamWorkspace: link is not null,
            IsPublished: cfg?.IsPublished ?? (project.Status is ProjectStatus.IN_PROGRESS or ProjectStatus.COMPLETED),
            IsFeatured: cfg?.IsFeatured ?? false,
            CanFeature: canFeature,
            IotShareEnabled: hasIotToken,
            Has3DModel: twInfo?.Has3DModel ?? false,
            IotShareToken: twInfo?.IotShareToken,
            IotEmbedUrl: hasIotToken ? $"{TeamWorkspacePublicUrl}/iot/shared/{Uri.EscapeDataString(twInfo!.IotShareToken!)}?embed=1" : null,
            IotOpenUrl: hasIotToken ? $"{TeamWorkspacePublicUrl}/iot/shared/{Uri.EscapeDataString(twInfo!.IotShareToken!)}" : null,
            TitleOverride: cfg?.Title,
            SummaryOverride: cfg?.Summary,
            CategoryOverride: cfg?.Category,
            License: (cfg?.License ?? StudentProductLicense.REQUEST).ToString().ToLowerInvariant(),
            Price: cfg?.Price,
            PriceNote: cfg?.PriceNote,
            DemoUrl: cfg?.DemoUrl,
            DemoVideoUrl: cfg?.DemoVideoUrl,
            RepoUrl: cfg?.RepoUrl,
            CoverImage: cfg?.CoverImage,
            PublicWikiShareId: cfg?.PublicWikiShareId,
            AvailableWikiPages: wikiPages,
            GalleryImages: cfg is null ? [] : ReadList<string>(cfg.GalleryImagesJson),
            Features: cfg is null ? [] : ReadList<string>(cfg.FeaturesJson),
            Outcomes: cfg is null ? [] : ReadList<string>(cfg.OutcomesJson),
            DeliverablesList: cfg is null ? [] : ReadList<string>(cfg.DeliverablesJson),
            Specs: cfg is null ? [] : ReadSpecGroups(cfg.SpecsJson),
            PublicPageUrl: $"/products/{effectiveSlug}");
    }

    public async Task<ProjectShowcaseConfigResponse?> UpsertProjectConfigAsync(
        Guid projectId,
        UpdateProjectShowcaseConfigRequest request,
        bool canFeature,
        CancellationToken cancellationToken)
    {
        var project = await dbContext.Projects.AsNoTracking()
            .Include(p => p.Company)
            .FirstOrDefaultAsync(p => p.Id == projectId && p.IsActive, cancellationToken);
        if (project is null) return null;

        var cfg = await dbContext.StudentProducts
            .FirstOrDefaultAsync(sp => sp.ProjectId == projectId, cancellationToken);

        var industryName = project.IndustryId.HasValue
            ? await dbContext.Industries.AsNoTracking()
                .Where(i => i.Id == project.IndustryId.Value)
                .Select(i => i.Name)
                .FirstOrDefaultAsync(cancellationToken)
            : null;

        var parsedLicense = Enum.TryParse<StudentProductLicense>(request.License, true, out var lic)
            ? lic
            : StudentProductLicense.REQUEST;

        if (cfg is null)
        {
            var uniqueSlug = await EnsureUniqueSlugAsync(project.Slug, project.Id, cancellationToken);
            cfg = new StudentProduct(
                project.Id,
                uniqueSlug,
                string.IsNullOrWhiteSpace(request.TitleOverride) ? project.Title : request.TitleOverride,
                string.IsNullOrWhiteSpace(request.SummaryOverride) ? (project.Summary ?? project.Title) : request.SummaryOverride,
                string.IsNullOrWhiteSpace(request.CategoryOverride) ? (industryName ?? "Công nghệ & Ứng dụng") : request.CategoryOverride);
            dbContext.StudentProducts.Add(cfg);
        }

        var nextFeatured = canFeature && request.IsFeatured.HasValue
            ? request.IsFeatured.Value
            : cfg.IsFeatured;

        cfg.UpdateFromWorkspace(
            isPublished: request.IsPublished,
            isFeatured: nextFeatured,
            titleOverride: request.TitleOverride,
            summaryOverride: request.SummaryOverride,
            categoryOverride: request.CategoryOverride,
            license: parsedLicense,
            price: parsedLicense == StudentProductLicense.PURCHASE ? request.Price : null,
            priceNote: request.PriceNote,
            demoUrl: request.DemoUrl,
            demoVideoUrl: request.DemoVideoUrl,
            repoUrl: request.RepoUrl,
            coverImage: request.CoverImage,
            publicWikiShareId: request.PublicWikiShareId,
            galleryImagesJson: request.GalleryImages is null ? null : JsonSerializer.Serialize(request.GalleryImages.Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim()).ToList(), JsonOptions),
            featuresJson: request.Features is null ? null : JsonSerializer.Serialize(request.Features.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()).ToList(), JsonOptions),
            outcomesJson: request.Outcomes is null ? null : JsonSerializer.Serialize(request.Outcomes.Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).ToList(), JsonOptions),
            deliverablesJson: request.DeliverablesList is null ? null : JsonSerializer.Serialize(request.DeliverablesList.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim()).ToList(), JsonOptions),
            specsJson: request.Specs is null ? null : JsonSerializer.Serialize(request.Specs, JsonOptions));

        await dbContext.SaveChangesAsync(cancellationToken);

        if (request.EnableIotShare.HasValue)
        {
            var link = await teamWorkspaceForwarder.GetActiveLinkAsync(projectId, cancellationToken);
            if (link is not null)
            {
                await teamWorkspaceForwarder.ToggleIotShareAsync(projectId, request.EnableIotShare.Value, cancellationToken);
            }
        }

        return await GetProjectConfigAsync(projectId, canFeature, cancellationToken);
    }

    private async Task<IReadOnlyCollection<StudentProductResponse>> LoadAllPublishedAsync(CancellationToken cancellationToken)
    {
        var configsByProject = await dbContext.StudentProducts.AsNoTracking()
            .Where(sp => sp.ProjectId != null)
            .ToDictionaryAsync(sp => sp.ProjectId!.Value, cancellationToken);

        var explicitlyPublishedIds = configsByProject.Values
            .Where(sp => sp.IsActive && sp.IsPublished && sp.ProjectId.HasValue)
            .Select(sp => sp.ProjectId!.Value)
            .ToHashSet();

        var projects = await dbContext.Projects.AsNoTracking()
            .Include(p => p.Company)
            .Include(p => p.Skills)
            .Include(p => p.Deliverables)
            .Where(p => p.IsActive && (
                p.Status == ProjectStatus.IN_PROGRESS
                || p.Status == ProjectStatus.COMPLETED
                || explicitlyPublishedIds.Contains(p.Id)))
            .ToListAsync(cancellationToken);

        projects = projects
            .Where(p => !configsByProject.TryGetValue(p.Id, out var cfg) || (cfg.IsActive && cfg.IsPublished))
            .ToList();

        if (projects.Count == 0) return [];

        var projectIds = projects.Select(p => p.Id).ToList();

        // Batch load industries
        var industryIds = projects.Where(p => p.IndustryId.HasValue).Select(p => p.IndustryId!.Value).Distinct().ToList();
        var industries = industryIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await dbContext.Industries.AsNoTracking()
                .Where(i => industryIds.Contains(i.Id))
                .ToDictionaryAsync(i => i.Id, i => i.Name, cancellationToken);

        // Batch load skill names
        var skillIds = projects.SelectMany(p => p.Skills).Select(s => s.SkillId).Distinct().ToList();
        var skillNames = skillIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await dbContext.Skills.AsNoTracking()
                .Where(s => skillIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, s => s.Name, cancellationToken);

        // Batch load active student members + profiles + majors + users
        var membersRaw = await (
            from pm in dbContext.ProjectMembers.AsNoTracking()
            join sp in dbContext.StudentProfiles.AsNoTracking() on pm.StudentId equals sp.Id
            join u in dbContext.Users.AsNoTracking() on sp.UserId equals u.Id
            join m in dbContext.Majors.AsNoTracking() on sp.MajorId equals m.Id into mj
            from major in mj.DefaultIfEmpty()
            where projectIds.Contains(pm.ProjectId) && pm.IsActive
            select new
            {
                pm.ProjectId,
                pm.Role,
                u.DisplayName,
                sp.StudentCode,
                sp.AcademicYear,
                sp.AvatarUrl,
                MajorName = major != null ? major.Name : null
            }).ToListAsync(cancellationToken);

        var membersByProject = membersRaw
            .GroupBy(x => x.ProjectId)
            .ToDictionary(
                g => g.Key,
                g => g
                    .OrderBy(x => x.Role == ProjectMemberRole.LEADER ? 0 : 1)
                    .ThenBy(x => x.DisplayName)
                    .Select(x => new StudentProductMemberResponse(
                        x.DisplayName,
                        x.Role == ProjectMemberRole.LEADER ? "Trưởng nhóm" : "Thành viên",
                        string.Join(" · ", new[] { x.MajorName, x.AcademicYear }.Where(s => !string.IsNullOrWhiteSpace(s))),
                        x.AvatarUrl))
                    .ToList());

        // Batch load active lecturers
        var lecturersRaw = await (
            from la in dbContext.LecturerAssignments.AsNoTracking()
            join lp in dbContext.LecturerProfiles.AsNoTracking() on la.LecturerId equals lp.Id
            join u in dbContext.Users.AsNoTracking() on lp.UserId equals u.Id
            where projectIds.Contains(la.ProjectId) && la.Status == LecturerAssignmentStatus.ACTIVE
            select new
            {
                la.ProjectId,
                la.Role,
                la.CourseName,
                lp.AcademicTitle,
                u.DisplayName
            }).ToListAsync(cancellationToken);

        var lecturersByProject = lecturersRaw
            .GroupBy(x => x.ProjectId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(x => x.Role == LecturerAssignmentRole.PRIMARY ? 0 : 1).First());

        // Batch load milestones
        var milestonesRaw = await dbContext.ProjectMilestones.AsNoTracking()
            .Where(m => projectIds.Contains(m.ProjectId))
            .OrderBy(m => m.Sequence)
            .ThenBy(m => m.DueAt)
            .ToListAsync(cancellationToken);

        var milestonesByProject = milestonesRaw
            .GroupBy(m => m.ProjectId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Batch load tasks
        var tasksRaw = await dbContext.ProjectTasks.AsNoTracking()
            .Where(t => projectIds.Contains(t.ProjectId) && !t.IsDeleted)
            .Select(t => new { t.ProjectId, t.Status })
            .ToListAsync(cancellationToken);

        var tasksByProject = tasksRaw
            .GroupBy(t => t.ProjectId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Batch load submissions + latest versions + file records
        var submissionsRaw = await dbContext.ProjectSubmissions.AsNoTracking()
            .Include(s => s.Versions)
            .Where(s => projectIds.Contains(s.ProjectId))
            .OrderByDescending(s => s.CreatedAt)
            .ToListAsync(cancellationToken);

        var fileIds = submissionsRaw
            .SelectMany(s => s.Versions)
            .Where(v => v.FileId.HasValue)
            .Select(v => v.FileId!.Value)
            .Distinct()
            .ToList();

        var filesById = fileIds.Count == 0
            ? new Dictionary<Guid, (string StorageKey, string OriginalFileName, string ContentType)>()
            : await dbContext.FileRecords.AsNoTracking()
                .Where(f => fileIds.Contains(f.Id))
                .ToDictionaryAsync(f => f.Id, f => (f.StorageKey, f.OriginalFileName, f.ContentType), cancellationToken);

        var submissionsByProject = submissionsRaw
            .GroupBy(s => s.ProjectId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(s =>
                {
                    var latest = s.Versions.OrderByDescending(v => v.VersionNumber).FirstOrDefault();
                    string? fileUrl = null;
                    string? fileName = null;
                    string? fileContentType = null;
                    if (latest?.FileId is { } fid && filesById.TryGetValue(fid, out var file))
                    {
                        fileUrl = $"/api/v1/files/view?key={Uri.EscapeDataString(file.StorageKey)}";
                        fileName = file.OriginalFileName;
                        fileContentType = file.ContentType;
                    }
                    return new StudentProductSubmissionResponse(
                        s.Id,
                        latest?.VersionNumber ?? s.CurrentVersionNumber,
                        s.Status.ToString(),
                        latest?.Summary,
                        latest?.GithubUrl,
                        latest?.DemoUrl,
                        latest?.VideoUrl,
                        fileUrl,
                        fileName,
                        fileContentType,
                        latest?.CreatedAt ?? s.CreatedAt);
                }).ToList());

        // Batch load finalized academic evaluations
        var evalsRaw = await dbContext.AcademicEvaluations.AsNoTracking()
            .Where(e => projectIds.Contains(e.ProjectId) && e.Status == AcademicEvaluationStatus.FINALIZED)
            .Select(e => new { e.ProjectId, e.TotalScore, e.IsPassed })
            .ToListAsync(cancellationToken);

        var evalsByProject = evalsRaw
            .GroupBy(e => e.ProjectId)
            .ToDictionary(
                g => g.Key,
                g => new StudentProductEvaluationResponse(
                    AverageScore: Math.Round(g.Average(x => x.TotalScore), 2),
                    EvaluationsCount: g.Count(),
                    IsPassed: g.All(x => x.IsPassed)));

        // Batch load inquiry counts
        var inquiryCounts = await dbContext.StudentProductInquiries.AsNoTracking()
            .Where(i => projectIds.Contains(i.ProjectId))
            .GroupBy(i => i.ProjectId)
            .Select(g => new { ProjectId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ProjectId, x => x.Count, cancellationToken);

        // Batch load TeamWorkspace links & cross-schema live demo metadata
        var links = await dbContext.WorkspaceLinks.AsNoTracking()
            .Where(l => projectIds.Contains(l.ProjectId) && l.Status == "ACTIVE")
            .ToDictionaryAsync(l => l.ProjectId, l => l.TwProjectId, cancellationToken);

        var twInfoByProject = await LoadTeamWorkspaceDemoInfoAsync(links, cancellationToken);

        var responses = new List<StudentProductResponse>(projects.Count);
        foreach (var project in projects)
        {
            configsByProject.TryGetValue(project.Id, out var cfg);
            membersByProject.TryGetValue(project.Id, out var members);
            members ??= [];
            lecturersByProject.TryGetValue(project.Id, out var lecturer);
            milestonesByProject.TryGetValue(project.Id, out var msList);
            msList ??= [];
            tasksByProject.TryGetValue(project.Id, out var taskList);
            taskList ??= [];
            submissionsByProject.TryGetValue(project.Id, out var subList);
            subList ??= [];
            evalsByProject.TryGetValue(project.Id, out var eval);
            twInfoByProject.TryGetValue(project.Id, out var twInfo);
            inquiryCounts.TryGetValue(project.Id, out var extraInquiries);

            var doneTasks = taskList.Count(t => t.Status == ProjectTaskStatus.DONE);
            var reviewTasks = taskList.Count(t => t.Status == ProjectTaskStatus.REVIEW);
            var inProgressTasks = taskList.Count(t => t.Status == ProjectTaskStatus.IN_PROGRESS);
            var todoTasks = taskList.Count(t => t.Status is ProjectTaskStatus.TODO or ProjectTaskStatus.BACKLOG);
            var totalTasks = taskList.Count;
            var completedMilestones = msList.Count(m => m.Status == MilestoneStatus.APPROVED);
            var totalMilestones = msList.Count;

            int progressPercent = project.Status == ProjectStatus.COMPLETED
                ? 100
                : totalTasks > 0
                    ? (int)Math.Round(doneTasks * 100.0 / totalTasks)
                    : totalMilestones > 0
                        ? (int)Math.Round(completedMilestones * 100.0 / totalMilestones)
                        : 0;

            var progress = new StudentProductProgressResponse(
                ProgressPercent: Math.Clamp(progressPercent, 0, 100),
                TotalTasks: totalTasks,
                DoneTasks: doneTasks,
                InProgressTasks: inProgressTasks,
                ReviewTasks: reviewTasks,
                TodoTasks: todoTasks,
                TotalMilestones: totalMilestones,
                CompletedMilestones: completedMilestones);

            var milestonesDto = msList.Select(m => new StudentProductMilestoneResponse(
                m.Id,
                m.Title,
                m.Description,
                m.Sequence,
                m.Status.ToString(),
                m.DueAt)).ToList();

            var latestDemoSub = subList.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.DemoUrl));
            var latestVideoSub = subList.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.VideoUrl));
            var latestGitSub = subList.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.GithubUrl));

            var effectiveDemoUrl = FirstNonEmpty(cfg?.DemoUrl, latestDemoSub?.DemoUrl);
            var effectiveVideoUrl = FirstNonEmpty(cfg?.DemoVideoUrl, latestVideoSub?.VideoUrl);
            var effectiveRepoUrl = FirstNonEmpty(cfg?.RepoUrl, latestGitSub?.GithubUrl);

            var hasIotLive = !string.IsNullOrWhiteSpace(twInfo?.IotShareToken);
            var wikiPages = (twInfo?.PublicWikiPages ?? [])
                .Where(w => string.IsNullOrWhiteSpace(cfg?.PublicWikiShareId) || string.Equals(w.ShareId, cfg.PublicWikiShareId, StringComparison.OrdinalIgnoreCase))
                .Select(w => new StudentProductWikiPageResponse(
                    w.ShareId,
                    w.Title,
                    $"{TeamWorkspacePublicUrl}/share/pages/{Uri.EscapeDataString(w.ShareId)}?embed=1",
                    $"{TeamWorkspacePublicUrl}/share/pages/{Uri.EscapeDataString(w.ShareId)}"))
                .ToList();

            var liveDemo = new StudentProductLiveDemoResponse(
                HasIotLive: hasIotLive,
                Has3DModel: hasIotLive && (twInfo?.Has3DModel ?? false),
                IotShareToken: twInfo?.IotShareToken,
                IotEmbedUrl: hasIotLive ? $"{TeamWorkspacePublicUrl}/iot/shared/{Uri.EscapeDataString(twInfo!.IotShareToken!)}?embed=1" : null,
                IotOpenUrl: hasIotLive ? $"{TeamWorkspacePublicUrl}/iot/shared/{Uri.EscapeDataString(twInfo!.IotShareToken!)}" : null,
                WebDemoUrl: effectiveDemoUrl,
                VideoUrl: effectiveVideoUrl,
                VideoIsDirectFile: IsDirectVideoFile(effectiveVideoUrl),
                RepoUrl: effectiveRepoUrl,
                PublicWikiPages: wikiPages);

            var projectKind = twInfo?.Kind ?? InferProjectKind(project);
            var industryName = project.IndustryId.HasValue && industries.TryGetValue(project.IndustryId.Value, out var ind)
                ? ind
                : (projectKind.Equals("Iot", StringComparison.OrdinalIgnoreCase) ? "IoT & Nhúng" : "Công nghệ phần mềm");

            var techStack = project.Skills
                .Select(ps => skillNames.TryGetValue(ps.SkillId, out var sn) ? sn : null)
                .Where(sn => !string.IsNullOrWhiteSpace(sn))
                .Select(sn => sn!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (techStack.Count == 0 && projectKind.Equals("Iot", StringComparison.OrdinalIgnoreCase))
            {
                techStack.Add("IoT / ESP32");
            }

            var description = new List<string>();
            if (!string.IsNullOrWhiteSpace(project.ProblemStatement)) description.Add(project.ProblemStatement.Trim());
            if (!string.IsNullOrWhiteSpace(project.BusinessRequirements)) description.Add(project.BusinessRequirements.Trim());
            if (!string.IsNullOrWhiteSpace(project.TechnicalConstraints)) description.Add(project.TechnicalConstraints.Trim());
            if (description.Count == 0 && !string.IsNullOrWhiteSpace(project.Summary)) description.Add(project.Summary.Trim());

            var cfgDeliverables = cfg is null ? [] : ReadList<string>(cfg.DeliverablesJson);
            var deliverables = cfgDeliverables.Count > 0
                ? cfgDeliverables
                : project.Deliverables.OrderBy(d => d.SortOrder).Select(d => string.IsNullOrWhiteSpace(d.Description) ? d.Name : $"{d.Name}: {d.Description}").ToList();

            var projectIllustrations = project.GetIllustrationUrls().Where(u => !string.IsNullOrWhiteSpace(u)).ToList();
            var cfgGallery = cfg is null ? [] : ReadList<string>(cfg.GalleryImagesJson);
            var gallery = cfgGallery.Count > 0 ? cfgGallery : projectIllustrations;
            var coverImage = FirstNonEmpty(cfg?.CoverImage, gallery.FirstOrDefault());

            var metrics = new List<StudentProductMetricResponse>
            {
                new("Tiến độ", $"{progress.ProgressPercent}%"),
                new("Công việc", totalTasks > 0 ? $"{doneTasks}/{totalTasks}" : "0/0"),
                new("Mốc giai đoạn", totalMilestones > 0 ? $"{completedMilestones}/{totalMilestones}" : "0/0"),
                new("Thành viên", $"{members.Count} SV")
            };
            if (eval?.AverageScore is { } avgScore)
            {
                metrics[3] = new StudentProductMetricResponse("Điểm hội đồng", $"{avgScore:0.0}/10");
            }

            var mentorLabel = lecturer is null
                ? null
                : string.IsNullOrWhiteSpace(lecturer.AcademicTitle)
                    ? lecturer.DisplayName
                    : $"{lecturer.AcademicTitle} {lecturer.DisplayName}";

            var rating = eval?.AverageScore is { } sc
                ? Math.Round(Math.Clamp(sc / 2m, 0m, 5m), 1)
                : 0m;

            var statusLabel = project.Status == ProjectStatus.COMPLETED ? "available" : "showcase";
            if (cfg is not null && cfg.Status == StudentProductStatus.TRANSFERRED) statusLabel = "transferred";

            responses.Add(new StudentProductResponse(
                ProjectId: project.Id,
                ProjectCode: project.Code,
                ProjectStatus: project.Status.ToString(),
                ProjectKind: projectKind,
                IsFeatured: cfg?.IsFeatured ?? false,
                IsPublished: true,
                Slug: cfg?.Slug ?? project.Slug,
                Title: !string.IsNullOrWhiteSpace(cfg?.Title) ? cfg.Title : project.Title,
                Summary: !string.IsNullOrWhiteSpace(cfg?.Summary) ? cfg.Summary : (project.Summary ?? project.Title),
                Description: description,
                Category: !string.IsNullOrWhiteSpace(cfg?.Category) ? cfg.Category : industryName,
                TechStack: techStack,
                AuthorType: members.Count > 1 ? "team" : "individual",
                TeamName: cfg?.TeamName ?? (members.Count > 1 ? $"Nhóm {project.Code}" : members.FirstOrDefault()?.Name),
                Members: members,
                Mentor: mentorLabel,
                Course: lecturer?.CourseName ?? $"{project.DurationWeeks} tuần thực hiện",
                ClientCompany: project.Company?.Name ?? "Doanh nghiệp đối tác DNTU",
                ClientLogo: project.Company?.LogoUrl,
                DemoVideoUrl: effectiveVideoUrl,
                DemoUrl: effectiveDemoUrl,
                RepoUrl: effectiveRepoUrl,
                License: (cfg?.License ?? StudentProductLicense.REQUEST).ToString().ToLowerInvariant(),
                Price: cfg?.Price,
                PriceNote: cfg?.PriceNote,
                Rating: rating,
                ReviewsCount: eval?.EvaluationsCount ?? 0,
                InterestCount: extraInquiries,
                Status: statusLabel,
                Features: cfg is null ? [] : ReadList<string>(cfg.FeaturesJson),
                Outcomes: cfg is null ? [] : ReadList<string>(cfg.OutcomesJson),
                Metrics: metrics,
                AccentKey: projectKind.Equals("Iot", StringComparison.OrdinalIgnoreCase) ? "agri" : "warehouse",
                CoverImage: coverImage,
                GalleryImages: gallery,
                Specs: cfg is null ? [] : ReadSpecGroups(cfg.SpecsJson),
                DeliverablesList: deliverables,
                Score: eval?.AverageScore is { } finalScore ? $"{finalScore:0.0}/10" : null,
                Progress: progress,
                Milestones: milestonesDto,
                Submissions: subList,
                LiveDemo: liveDemo,
                Evaluation: eval,
                ProblemStatement: project.ProblemStatement,
                BusinessRequirements: project.BusinessRequirements,
                TechnicalConstraints: project.TechnicalConstraints,
                CreatedAt: project.CreatedAt,
                UpdatedAt: project.UpdatedAt));
        }

        return responses
            .OrderByDescending(r => r.IsFeatured)
            .ThenByDescending(r => r.LiveDemo.Has3DModel)
            .ThenByDescending(r => r.LiveDemo.HasIotLive || !string.IsNullOrWhiteSpace(r.LiveDemo.WebDemoUrl) || !string.IsNullOrWhiteSpace(r.LiveDemo.VideoUrl))
            .ThenByDescending(r => r.Progress.ProgressPercent)
            .ThenByDescending(r => r.UpdatedAt ?? r.CreatedAt)
            .ToList();
    }

    private async Task<Dictionary<Guid, TwProjectDemoInfo>> LoadTeamWorkspaceDemoInfoAsync(
        Dictionary<Guid, Guid> sbToTwProjectIds,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, TwProjectDemoInfo>();
        if (sbToTwProjectIds.Count == 0) return result;

        var twToSb = sbToTwProjectIds
            .GroupBy(kv => kv.Value)
            .ToDictionary(g => g.Key, g => g.First().Key);

        try
        {
            var conn = dbContext.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync(cancellationToken);

            try
            {
                using (var check = conn.CreateCommand())
                {
                    check.CommandText = "SELECT CASE WHEN OBJECT_ID(N'tw.Projects', N'U') IS NOT NULL THEN 1 ELSE 0 END;";
                    var exists = Convert.ToInt32(await check.ExecuteScalarAsync(cancellationToken)) == 1;
                    if (!exists) return result;
                }

                var twIds = twToSb.Keys.ToList();
                var paramNames = twIds.Select((_, idx) => $"@p{idx}").ToList();
                var inClause = string.Join(", ", paramNames);

                var kinds = new Dictionary<Guid, (string Kind, string? Key)>();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = $"SELECT [Id], [Kind], [Key] FROM [tw].[Projects] WHERE [DeletedAt] IS NULL AND [Id] IN ({inClause});";
                    for (var i = 0; i < twIds.Count; i++)
                    {
                        var p = cmd.CreateParameter(); p.ParameterName = paramNames[i]; p.Value = twIds[i];
                        cmd.Parameters.Add(p);
                    }
                    using var r = await cmd.ExecuteReaderAsync(cancellationToken);
                    while (await r.ReadAsync(cancellationToken))
                    {
                        kinds[r.GetGuid(0)] = (
                            r.IsDBNull(1) ? "Software" : r.GetString(1),
                            r.IsDBNull(2) ? null : r.GetString(2));
                    }
                }

                var iotInfo = new Dictionary<Guid, (string? Token, bool Has3D)>();
                using (var checkIot = conn.CreateCommand())
                {
                    checkIot.CommandText = "SELECT CASE WHEN OBJECT_ID(N'tw.IotProjects', N'U') IS NOT NULL THEN 1 ELSE 0 END;";
                    if (Convert.ToInt32(await checkIot.ExecuteScalarAsync(cancellationToken)) == 1)
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = $"SELECT [ProjectId], [ShareToken], [CircuitJson] FROM [tw].[IotProjects] WHERE [ProjectId] IN ({inClause});";
                        for (var i = 0; i < twIds.Count; i++)
                        {
                            var p = cmd.CreateParameter(); p.ParameterName = paramNames[i]; p.Value = twIds[i];
                            cmd.Parameters.Add(p);
                        }
                        using var r = await cmd.ExecuteReaderAsync(cancellationToken);
                        while (await r.ReadAsync(cancellationToken))
                        {
                            var pid = r.GetGuid(0);
                            var token = r.IsDBNull(1) ? null : r.GetGuid(1).ToString("N");
                            var circuitJson = r.IsDBNull(2) ? string.Empty : r.GetString(2);
                            var has3D = !string.IsNullOrWhiteSpace(circuitJson)
                                && circuitJson.Contains("\"model\"", StringComparison.OrdinalIgnoreCase)
                                && circuitJson.Contains("\"items\"", StringComparison.OrdinalIgnoreCase);
                            iotInfo[pid] = (token, has3D);
                        }
                    }
                }

                var wikiByTwProject = new Dictionary<Guid, List<(string ShareId, string Title)>>();
                using (var checkPages = conn.CreateCommand())
                {
                    checkPages.CommandText = "SELECT CASE WHEN OBJECT_ID(N'tw.Pages', N'U') IS NOT NULL THEN 1 ELSE 0 END;";
                    if (Convert.ToInt32(await checkPages.ExecuteScalarAsync(cancellationToken)) == 1)
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = $"SELECT [ProjectId], [ShareId], [Title] FROM [tw].[Pages] WHERE [DeletedAt] IS NULL AND [ShareId] IS NOT NULL AND [ProjectId] IN ({inClause}) ORDER BY [Position], [UpdatedAt] DESC;";
                        for (var i = 0; i < twIds.Count; i++)
                        {
                            var p = cmd.CreateParameter(); p.ParameterName = paramNames[i]; p.Value = twIds[i];
                            cmd.Parameters.Add(p);
                        }
                        using var r = await cmd.ExecuteReaderAsync(cancellationToken);
                        while (await r.ReadAsync(cancellationToken))
                        {
                            var pid = r.GetGuid(0);
                            var shareId = r.GetGuid(1).ToString();
                            var title = r.IsDBNull(2) ? "Tài liệu kỹ thuật" : r.GetString(2);
                            if (!wikiByTwProject.TryGetValue(pid, out var list))
                            {
                                list = [];
                                wikiByTwProject[pid] = list;
                            }
                            list.Add((shareId, title));
                        }
                    }
                }

                foreach (var (twId, sbId) in twToSb)
                {
                    kinds.TryGetValue(twId, out var k);
                    iotInfo.TryGetValue(twId, out var iot);
                    wikiByTwProject.TryGetValue(twId, out var wikis);
                    result[sbId] = new TwProjectDemoInfo(
                        Kind: string.IsNullOrWhiteSpace(k.Kind) ? "Software" : k.Kind,
                        Key: k.Key,
                        IotShareToken: iot.Token,
                        Has3DModel: iot.Has3D,
                        PublicWikiPages: wikis ?? []);
                }
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read TeamWorkspace demo metadata for showcase; continuing with SkillBridge data only.");
        }

        return result;
    }

    private async Task<string> EnsureUniqueSlugAsync(string baseSlug, Guid currentProjectId, CancellationToken cancellationToken)
    {
        var normalized = string.IsNullOrWhiteSpace(baseSlug) ? $"project-{currentProjectId:N}" : baseSlug.Trim().ToLowerInvariant();
        var exists = await dbContext.StudentProducts.AsNoTracking()
            .AnyAsync(sp => sp.Slug == normalized && sp.ProjectId != currentProjectId, cancellationToken);
        return exists ? $"{normalized}-{currentProjectId.ToString("N")[..6]}" : normalized;
    }

    private static string InferProjectKind(Project project)
    {
        var text = $"{project.Code} {project.Title} {project.TechnicalConstraints}".ToLowerInvariant();
        return text.Contains("iot") || text.Contains("esp32") || text.Contains("arduino") || text.Contains("cảm biến") || text.Contains("sensor")
            ? "Iot"
            : "Software";
    }

    private static bool IsDirectVideoFile(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        var lower = url.ToLowerInvariant();
        return lower.EndsWith(".mp4")
            || lower.EndsWith(".webm")
            || lower.EndsWith(".mov")
            || lower.Contains("/api/v1/files/")
            || lower.Contains("/uploads/");
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private static List<T> ReadList<T>(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<T>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static List<StudentProductSpecGroupResponse> ReadSpecGroups(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<StudentProductSpecGroupResponse>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
