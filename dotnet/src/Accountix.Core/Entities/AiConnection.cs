namespace Accountix.Core.Entities;

/// <summary>An AI program let into one company, working as the admin who let it in (migration 0024). Times are UTC.</summary>
public class AiConnection
{
    public int Id { get; set; }
    public int? CompanyId { get; set; }
    public int UserId { get; set; }
    public string Name { get; set; } = "";
    public string KeyHash { get; set; } = "";
    /// <summary>The fingerprint of the person's password when the key was made: a new password ends the key, as it ends their sign-ins.</summary>
    public string PasswordMark { get; set; } = "";
    /// <summary>"read", "write" (enter, edit, approve) or "all" (delete and undo too).</summary>
    public string Level { get; set; } = "read";
    public bool Paused { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
}
