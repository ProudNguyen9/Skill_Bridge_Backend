namespace DNTU.SkillBridge.Domain.Workspaces;

/// <summary>
/// Tracks which SkillBridge projects are linked to a TeamWorkspace project.
/// Created by SkillBridge migrations; written by TeamWorkspace upon first reconciliation.
/// </summary>
public sealed class WorkspaceLink
{
    public Guid ProjectId { get; private set; }
    public string TwWorkspaceSlug { get; private set; } = string.Empty;
    public Guid TwProjectId { get; private set; }
    public DateTimeOffset LinkedAt { get; private set; }
    public string Status { get; private set; } = "ACTIVE"; // ACTIVE | ARCHIVED

    private WorkspaceLink() { }

    public WorkspaceLink(Guid projectId, string twWorkspaceSlug, Guid twProjectId, DateTimeOffset linkedAt, string status = "ACTIVE")
    {
        ProjectId = projectId;
        TwWorkspaceSlug = twWorkspaceSlug;
        TwProjectId = twProjectId;
        LinkedAt = linkedAt;
        Status = status;
    }

    public bool IsActive => string.Equals(Status, "ACTIVE", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Multi-assignee join table for ProjectTask (in addition to legacy ProjectTask.AssigneeStudentId pointing to primary assignee).
/// </summary>
public sealed class ProjectTaskAssignee
{
    public Guid ProjectTaskId { get; private set; }
    public Guid StudentId { get; private set; }
    public DateTimeOffset AssignedAt { get; private set; }
    public Guid? AssignedByUserId { get; private set; }

    private ProjectTaskAssignee() { }

    public ProjectTaskAssignee(Guid projectTaskId, Guid studentId, DateTimeOffset assignedAt, Guid? assignedByUserId = null)
    {
        ProjectTaskId = projectTaskId;
        StudentId = studentId;
        AssignedAt = assignedAt;
        AssignedByUserId = assignedByUserId;
    }
}
