using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Platform.Controllers;

/// <summary>The active company's logo, for its documents and Settings. Its address changes with the picture, so a browser may keep it.</summary>
[SignedIn]
public sealed class LogoController(AccountixDbContext db) : Controller
{
    [HttpGet(CompanyLogo.Address)]
    [AnyMember]
    public async Task<IActionResult> Logo(CancellationToken ct)
    {
        var logo = await db.Set<CompanyLogo>().AsNoTracking().FirstOrDefaultAsync(ct);
        if (logo is null) return NotFound();
        Response.Headers.CacheControl = "private, max-age=86400";
        return File(logo.Content, logo.ContentType);
    }
}
