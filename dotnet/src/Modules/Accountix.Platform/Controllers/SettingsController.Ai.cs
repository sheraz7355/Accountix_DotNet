using Accountix.Core.Security;
using Accountix.Web.Ai;

namespace Accountix.Platform.Controllers;

/// <summary>Settings, Connect AI: an admin lets an AI program into this company, as themselves, and can stop it at any time.</summary>
public sealed partial class SettingsController
{
    public sealed record AiRow(AiConnection Link, string Person, string Status);
    /// <summary>Key and Link are filled once, on the page that answers the making of a connection.</summary>
    public sealed record AiTab(IReadOnlyList<AiRow> Rows, string Address, int MeId, bool Online, string? NewName = null, string? Key = null);

    private const int MostAi = 20;
    private static readonly string[] AiLevels = ["read", "write", "all"];
    private DateTime UtcNow => DateTime.SpecifyKind(time.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);

    private async Task<AiTab> AiTabAsync((string Name, string Key)? made, CancellationToken ct)
    {
        var rows = await db.Set<AiConnection>().AsNoTracking().OrderByDescending(a => a.Id)
            .Join(db.Users, a => a.UserId, u => u.Id, (a, u) => new { a, u.FullName, u.Email, u.PasswordHash, u.IsActive }).ToListAsync(ct);
        string secret = HttpContext.RequestServices.GetRequiredService<AppSettings>().SecretKey;
        string Status(AiConnection a, string? hash, bool? active) => a.Paused ? "Paused" : a.ExpiresAt <= UtcNow ? "Ended"
            : active == false ? "Login is off" : !SessionFingerprint.Matches(a.PasswordMark, hash, secret) ? "Password changed" : "Working";
        return new([.. rows.Select(r => new AiRow(r.a, string.IsNullOrWhiteSpace(r.FullName) ? r.Email : r.FullName, Status(r.a, r.PasswordHash, r.IsActive)))],
            $"{Request.Scheme}://{Request.Host}{Request.PathBase}/mcp", Me.User.Id, Request.IsHttps && !Request.Host.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase), made?.Name, made?.Key);
    }

    [HttpPost("ai")]
    public async Task<IActionResult> ConnectAi(string? name, string? level, int? days, CancellationToken ct)
    {
        if (Require("ai") is { } no) return no;
        name = new string([.. (name ?? "").Where(c => !char.IsControl(c)).Take(60)]).Trim();
        string? wrong = name.Length == 0 ? "Give the connection a name, such as My AI." : !AiLevels.Contains(level) ? "Choose what it may do."
            : days is not (0 or 30 or 90 or 365) ? "Choose how long it works." : null;
        string key = AiCaller.NewKey();
        if (wrong is null)
        {
            string? hash = await db.Users.AsNoTracking().Where(u => u.Id == Me.User.Id).Select(u => u.PasswordHash).FirstAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.SerializeAsync("ai_connections", Me.CompanyId);
            if (await db.Set<AiConnection>().CountAsync(ct) >= MostAi) wrong = $"A company can have {MostAi} connections. Disconnect one you no longer use.";
            else
            {
                db.Add(new AiConnection
                {
                    CompanyId = Me.CompanyId, UserId = Me.User.Id, Name = name, Level = level!, KeyHash = AiCaller.Hash(key), CreatedAt = UtcNow,
                    PasswordMark = SessionFingerprint.For(hash, HttpContext.RequestServices.GetRequiredService<AppSettings>().SecretKey),
                    ExpiresAt = days == 0 ? null : UtcNow.AddDays(days!.Value),
                });
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
        }
        if (wrong is not null)
        {
            this.Flash(wrong, "error");
            return Redirect("/settings/?tab=ai");
        }
        await AiNoteAsync("create", $"Connected the AI \"{name}\" ({level})", ct);
        // The key is shown on this answer only: it is not stored, so it can't be shown again.
        Response.Headers.CacheControl = "no-store";
        Request.QueryString = new QueryString("?tab=ai");
        return View("Index", new SettingsPage("ai", VisibleSections(Me), await AiTabAsync((name, key), ct)));
    }

    [HttpPost("ai/{id:int}/pause")]
    public Task<IActionResult> PauseAi(int id, CancellationToken ct) => ChangeAi(id, "paused", ct);

    /// <summary>Only the person it works as may switch it on again: nobody else can lend their rights to an AI.</summary>
    [HttpPost("ai/{id:int}/resume")]
    public Task<IActionResult> ResumeAi(int id, CancellationToken ct) => ChangeAi(id, "resumed", ct);

    [HttpPost("ai/{id:int}/disconnect")]
    public Task<IActionResult> DisconnectAi(int id, CancellationToken ct) => ChangeAi(id, "disconnected", ct);

    private async Task<IActionResult> ChangeAi(int id, string what, CancellationToken ct)
    {
        if (Require("ai") is { } no) return no;
        var found = db.Set<AiConnection>().Where(a => a.Id == id);
        var link = await found.AsNoTracking().FirstOrDefaultAsync(ct);
        if (link is null) this.Flash("This AI is not connected any more.", "error");
        else if (what == "resumed" && link.UserId != Me.User.Id) this.Flash("Only the person it works as can switch it on again.", "error");
        else
        {
            int n = what == "disconnected" ? await found.ExecuteDeleteAsync(ct) : await found.Where(a => a.Paused != (what == "paused")).ExecuteUpdateAsync(s => s.SetProperty(a => a.Paused, what == "paused"), ct);
            if (n > 0) await AiNoteAsync(what == "disconnected" ? "delete" : "update", $"The AI \"{link.Name}\" was {what}", ct);
            this.Flash($"{link.Name} is {(what == "resumed" ? "working again" : what)}.", "success");
        }
        return Redirect("/settings/?tab=ai");
    }

    private Task AiNoteAsync(string action, string text, CancellationToken ct) =>
        HttpContext.RequestServices.GetRequiredService<IAuditTrail>().RecordNowAsync(action, text, "admin", "AiConnection", ct: ct);
}
