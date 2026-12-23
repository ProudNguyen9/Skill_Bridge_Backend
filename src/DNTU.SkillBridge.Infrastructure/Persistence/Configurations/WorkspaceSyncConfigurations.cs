using DNTU.SkillBridge.Domain.Projects;
using DNTU.SkillBridge.Domain.Students;
using DNTU.SkillBridge.Domain.Workspaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DNTU.SkillBridge.Infrastructure.Persistence.Configurations;

public sealed class WorkspaceLinkConfiguration : IEntityTypeConfiguration<WorkspaceLink>
{
    public void Configure(EntityTypeBuilder<WorkspaceLink> builder)
    {
        builder.ToTable("workspace_links", "dbo");
        builder.HasKey(e => e.ProjectId);
        builder.Property(e => e.TwWorkspaceSlug).HasMaxLength(100).IsRequired();
        builder.Property(e => e.Status).HasMaxLength(16).IsRequired();
        builder.HasIndex(e => e.TwProjectId).IsUnique();
        builder.HasOne<Project>()
            .WithMany()
            .HasForeignKey(e => e.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ProjectTaskAssigneeConfiguration : IEntityTypeConfiguration<ProjectTaskAssignee>
{
    public void Configure(EntityTypeBuilder<ProjectTaskAssignee> builder)
    {
        builder.ToTable("project_task_assignees", "dbo");
        builder.HasKey(e => new { e.ProjectTaskId, e.StudentId });
        builder.HasIndex(e => e.StudentId);
        builder.HasOne<ProjectTask>()
            .WithMany()
            .HasForeignKey(e => e.ProjectTaskId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<StudentProfile>()
            .WithMany()
            .HasForeignKey(e => e.StudentId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
