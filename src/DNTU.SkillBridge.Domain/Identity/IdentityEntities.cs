using DNTU.SkillBridge.Domain.Common;

namespace DNTU.SkillBridge.Domain.Identity;

public sealed class User : AuditableEntity
{
    public string Email { get; private set; } = string.Empty;
    public string NormalizedEmail { get; private set; } = string.Empty;
    public string DisplayName { get; private set; } = string.Empty;
    public string PasswordHash { get; private set; } = string.Empty;
    public string? GoogleSubjectId { get; private set; }
    public bool EmailVerified { get; private set; }
    public bool IsActive { get; private set; } = true;
    public ICollection<UserRole> UserRoles { get; } = [];

    private User() { }

    public User(string email, string displayName, string passwordHash)
    {
        Email = email.Trim();
        NormalizedEmail = email.Trim().ToUpperInvariant();
        DisplayName = displayName.Trim();
        PasswordHash = passwordHash;
    }

    public void AssignRole(Guid roleId) => UserRoles.Add(new UserRole(Id, roleId));

    public void SetPasswordHash(string passwordHash) => PasswordHash = passwordHash;

    public void SetDisplayName(string displayName)
    {
        if (!string.IsNullOrWhiteSpace(displayName))
        {
            DisplayName = displayName.Trim();
        }
    }

    public bool LinkGoogleIdentity(string googleSubjectId)
    {
        if (string.IsNullOrWhiteSpace(googleSubjectId)) return false;
        if (GoogleSubjectId is not null && !string.Equals(GoogleSubjectId, googleSubjectId, StringComparison.Ordinal)) return false;
        GoogleSubjectId = googleSubjectId;
        return true;
    }

    public void SetEmailVerified() => EmailVerified = true;

    public void Deactivate() => IsActive = false;

    public void Reactivate() => IsActive = true;

    /// <summary>Quản trị viên khóa quyền chat tài khoản spam. Null nghĩa là bị khóa vĩnh viễn.</summary>
    public DateTimeOffset? ChatBannedUntil { get; private set; }

    public string? ChatBanReason { get; private set; }

    public bool IsChatBanned(DateTimeOffset now) =>
        ChatBanReason is not null && (ChatBannedUntil is null || ChatBannedUntil.Value > now);

    public void BanChat(string? reason, DateTimeOffset? until)
    {
        ChatBannedUntil = until;
        ChatBanReason = string.IsNullOrWhiteSpace(reason) ? "Vi phạm quy tắc cộng đồng" : reason.Trim();
    }

    public void UnbanChat()
    {
        ChatBannedUntil = null;
        ChatBanReason = null;
    }
}

public sealed class Role : AuditableEntity
{
    public string Name { get; private set; } = string.Empty;
    public string NormalizedName { get; private set; } = string.Empty;
    public ICollection<RolePermission> RolePermissions { get; } = [];

    private Role() { }

    public Role(string name)
    {
        Name = name.Trim();
        NormalizedName = name.Trim().ToUpperInvariant();
    }
}

public sealed class Permission : AuditableEntity
{
    public string Name { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;

    private Permission() { }

    public Permission(string name, string description)
    {
        Name = name.Trim();
        Description = description.Trim();
    }
}

public sealed class UserRole
{
    public Guid UserId { get; private set; }
    public User User { get; private set; } = null!;
    public Guid RoleId { get; private set; }
    public Role Role { get; private set; } = null!;

    private UserRole() { }

    public UserRole(Guid userId, Guid roleId)
    {
        UserId = userId;
        RoleId = roleId;
    }
}

public sealed class RolePermission
{
    public Guid RoleId { get; private set; }
    public Role Role { get; private set; } = null!;
    public Guid PermissionId { get; private set; }
    public Permission Permission { get; private set; } = null!;

    private RolePermission() { }

    public RolePermission(Guid roleId, Guid permissionId)
    {
        RoleId = roleId;
        PermissionId = permissionId;
    }
}

public static class RoleNames
{
    public const string Student = "STUDENT";
    public const string Company = "COMPANY";
    public const string Lecturer = "LECTURER";
    public const string Admin = "ADMIN";
    public const string SuperAdmin = "SUPER_ADMIN";
}
