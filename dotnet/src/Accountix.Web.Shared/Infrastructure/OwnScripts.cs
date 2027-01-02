using System.Security.Cryptography;
using System.Text;

namespace Accountix.Web.Infrastructure;

/// <summary>
/// The script rule of a page that shows a company's own template HTML. Anyone who may edit the
/// invoice templates writes that HTML, and everyone who prints an invoice opens it, so a script in
/// it would run as the reader. On these pages the browser runs only the page's own scripts (they
/// carry the nonce) and the app's inline scripts named here by their hash; any other script,
/// onclick="" or javascript: link in the template does nothing.
/// </summary>
public static class OwnScripts
{
    /// <summary>Sets the rule on this answer; the page puts the returned nonce on each of its script elements.</summary>
    public static string OnlyOwnScripts(this HttpContext http, string? ownInline = null)
    {
        string nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
        http.Response.Headers.ContentSecurityPolicy =
            $"frame-ancestors 'self'; script-src 'nonce-{nonce}'{Hash(ownInline)}; object-src 'none'; base-uri 'none'; form-action 'self'";
        return nonce;
    }

    /// <summary>The same rule for a page written into a frame: paper.js and the named inline script only.</summary>
    public static string FramePolicy(HttpRequest request, string? ownInline = null) =>
        $"script-src {request.Scheme}://{request.Host}/static/js/paper.js{Hash(ownInline)}; object-src 'none'; base-uri 'none'; form-action 'none'";

    /// <summary>" 'sha256-…'" of a script element's text, as the browser computes it (line ends read as \n).</summary>
    private static string Hash(string? scriptElement)
    {
        if (string.IsNullOrEmpty(scriptElement)) return "";
        string text = scriptElement.Replace("\r\n", "\n");
        int from = text.IndexOf('>') + 1, to = text.LastIndexOf("</script>", StringComparison.Ordinal);
        return $" 'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text[from..to])))}'";
    }
}
