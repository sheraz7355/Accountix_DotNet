using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Accountix.Core.Shared;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Accountix.Web.Ai;

/// <summary>The AI behind a request made inside the app by <see cref="AiServer"/>. Only the server can set it: it is never read from a request.</summary>
public sealed record AiCaller(int Id, string Name, int UserId, int CompanyId, string Level, string UserName)
{
    public static readonly object Key = new();
    public static AiCaller? Of(HttpContext http) => http.Items.TryGetValue(Key, out var v) ? v as AiCaller : null;
    public static string NewKey() => "axai_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    public static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}

/// <summary>
/// What an AI may press. It has its person's own rights, checked by the same filters as theirs; on top of that
/// this refuses what its level leaves out, and the doors that are for people only.
/// </summary>
public sealed partial class AiGate : IAsyncAuthorizationFilter, IAsyncActionFilter, IOrderedFilter
{
    public int Order => int.MinValue + 10;

    private static readonly HashSet<string> PeopleOnly = new(StringComparer.Ordinal)
        { "AuthController", "LoginController", "LegacyAuthController", "PortalController" };

    // HR has its own pages for logins, passwords and rights under /auth: a door is closed by its address, whoever owns it.
    [GeneratedRegex("^/?(auth|portal|signup|superadmin|company/switch|settings/(ai|account|users|members|invite|invitations))(/|$)|password|rights|permission", RegexOptions.IgnoreCase)]
    private static partial Regex AccessDoors();

    [GeneratedRegex("^(SaveAccount|.*Password.*|.*Rights.*|.*Member.*|.*Invit.*|ToggleActive|ToggleUser.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex AccessSettings();
    [GeneratedRegex("delete|remove|unapprove|cancel|reverse|clear|reset|void|close|purge|revoke|unpost", RegexOptions.IgnoreCase)]
    private static partial Regex Undoing();

    /// <summary>Sign-in, passwords, people's access, the console and the AI's own connection: never by an AI.</summary>
    public static bool ForPeople(ControllerActionDescriptor a)
    {
        string template = a.AttributeRouteInfo?.Template ?? "";
        return PeopleOnly.Contains(a.ControllerTypeInfo.Name) || a.ControllerTypeInfo.Assembly.GetName().Name == "Accountix.SuperAdmin"
            || AccessDoors().IsMatch(template)
            || a.ControllerTypeInfo.Name == "SettingsController" && AccessSettings().IsMatch(a.ActionName);
    }

    public static bool Writes(ControllerActionDescriptor a) =>
        a.ActionConstraints?.OfType<Microsoft.AspNetCore.Mvc.ActionConstraints.HttpMethodActionConstraint>()
            .Any(c => c.HttpMethods.Any(m => m is not ("GET" or "HEAD"))) == true;
    public static bool Undoes(ControllerActionDescriptor a) =>
        Writes(a) && Undoing().IsMatch(a.ActionName + " " + Regex.Replace(a.AttributeRouteInfo?.Template ?? "", @"\{[^}]*\}", ""));

    /// <summary>A few pages delete through their "action" field instead of an address of its own.</summary>
    private static async Task<bool> UndoesAsync(ControllerActionDescriptor a, HttpRequest r) =>
        Undoes(a) || Writes(a) && r.HasFormContentType && (await r.ReadFormAsync(r.HttpContext.RequestAborted))["action"].Any(v => v is not null && (Undoing().IsMatch(v) || v == "seed_defaults"));

    public async Task OnAuthorizationAsync(AuthorizationFilterContext ctx)
    {
        if (AiCaller.Of(ctx.HttpContext) is not { } ai) return;
        bool undoes = ctx.ActionDescriptor is ControllerActionDescriptor d && !ForPeople(d) && await UndoesAsync(d, ctx.HttpContext.Request);
        string? no = ctx.ActionDescriptor is not ControllerActionDescriptor a || ForPeople(a) ? "This is for people only: sign-in, passwords, members and their rights, and AI connections cannot be reached by an AI."
            : undoes && ai.Level != "all" ? "This connection may not delete or undo. Its owner can allow that in Settings, Connect AI."
            : undoes && !ctx.HttpContext.Items.ContainsKey(MayUndo) ? "This deletes or undoes something. Use the delete tool for it."
            : Writes(a) && ai.Level == "read" ? "This connection may only look. Its owner can allow more in Settings, Connect AI." : null;
        if (no is not null) ctx.Result = new ObjectResult(new { ok = false, error = no }) { StatusCode = 403 };
    }

    /// <summary>Set by the delete tool.</summary>
    public static readonly object MayUndo = new();

    /// <summary>The audit log names the AI before each change, beside the change itself under the person's name.</summary>
    public async Task OnActionExecutionAsync(ActionExecutingContext ctx, ActionExecutionDelegate next)
    {
        if (AiCaller.Of(ctx.HttpContext) is { } ai && ctx.ActionDescriptor is ControllerActionDescriptor a && Writes(a)
            && ctx.HttpContext.RequestServices.GetService<IAuditTrail>() is { } audit)
            await audit.RecordNowAsync(Undoes(a) ? "delete" : "update", $"AI \"{ai.Name}\" asked for {ctx.HttpContext.Request.Method} {ctx.HttpContext.Request.Path}", ct: ctx.HttpContext.RequestAborted);
        await next();
    }
}
