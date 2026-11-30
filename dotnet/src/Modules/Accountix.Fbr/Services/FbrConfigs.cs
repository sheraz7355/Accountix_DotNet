using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;

namespace Accountix.Fbr.Services;

/// <summary>The company's FBR settings. Tokens are encrypted with the app's Data Protection keys.</summary>
public sealed class FbrConfigs(AccountixDbContext db, CompanyClock clock, IDataProtectionProvider protection)
{
    private readonly IDataProtector _protector = protection.CreateProtector("Accountix.Fbr.Token.v1");

    /// <summary>The company's first row by id, or an unsaved row with the defaults.</summary>
    public async Task<FbrConfig> GetAsync(CancellationToken ct = default) =>
        await db.Set<FbrConfig>().OrderBy(c => c.Id).FirstOrDefaultAsync(ct) ?? Defaults();

    /// <summary>For writing, inside the caller's transaction: two first requests make one row.</summary>
    public async Task<FbrConfig> GetOrCreateAsync(CancellationToken ct = default)
    {
        await db.SerializeAsync("first-use", "fbr_config", db.Company.CompanyId);
        var c = await db.Set<FbrConfig>().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        if (c is not null)
            return c;
        c = Defaults();
        db.Add(c);
        await db.SaveChangesAsync(ct);
        return c;
    }

    private FbrConfig Defaults()
    {
        var now = clock.UtcNow;
        return new FbrConfig
        {
            Environment = "sandbox", AccessToken = "", SellerNtn = "", SellerStrn = "", SellerCnic = "", SellerName = "",
            SellerBusinessName = "", SellerAddress = "", SellerPhone = "", SellerEmail = "", IsActive = false,
            CreatedAt = now, UpdatedAt = now,
        };
    }

    public static bool IsSandbox(FbrConfig c) => c.Environment != "live";

    /// <summary>Switched on, with a token for the chosen environment.</summary>
    public static bool Configured(FbrConfig c) => c.IsActive == true && HasToken(c, IsSandbox(c));

    public static bool HasToken(FbrConfig c, bool sandbox) =>
        !string.IsNullOrEmpty(sandbox ? c.SandboxToken : c.LiveToken)
        || IsSandbox(c) == sandbox && !string.IsNullOrEmpty(c.AccessToken);

    /// <summary>The token for the chosen environment; null when there is none or it can no longer be read.</summary>
    public string? Token(FbrConfig c)
    {
        string? kept = IsSandbox(c) ? c.SandboxToken : c.LiveToken;
        if (string.IsNullOrEmpty(kept))
            return string.IsNullOrEmpty(c.AccessToken) ? null : c.AccessToken;
        try
        {
            return _protector.Unprotect(kept);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public string Protect(string token) => _protector.Protect(token.Trim());

    /// <summary>The plain token of a build before 0019 becomes the encrypted one of its environment.</summary>
    public void Upgrade(FbrConfig c)
    {
        if (string.IsNullOrEmpty(c.AccessToken))
            return;
        if (IsSandbox(c)) c.SandboxToken ??= Protect(c.AccessToken);
        else c.LiveToken ??= Protect(c.AccessToken);
        c.AccessToken = "";
    }
}
