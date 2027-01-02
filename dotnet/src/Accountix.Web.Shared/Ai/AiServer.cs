using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Accountix.Core.Access;
using Accountix.Core.Data;
using Accountix.Core.Entities;
using Accountix.Core.Security;
using Accountix.Web.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Web.Ai;

/// <summary>
/// The MCP server (Streamable HTTP, JSON answers, no session) at /mcp. An AI holds a key made in Settings, Connect AI.
/// Its tools open and send the app's own pages inside this process, through the whole pipeline, as the person who made
/// the key: the same rights, company filter, period locks, validation and audit apply as when they click.
/// </summary>
public sealed class AiServer(RequestDelegate next, IServiceScopeFactory scopes, ILogger<AiServer> log)
{
    private const int PageChars = 40_000, FileBytes = 8 * 1024 * 1024, PerMinute = 120;
    private static readonly object KeyItem = new();
    private static readonly string[] Versions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];
    private static readonly ConcurrentDictionary<int, (long Minute, int Count)> Pace = new();

    /// <summary>/mcp/k/KEY is for AI programs that take an address only: the key leaves the path before anything logs it.</summary>
    public static Task HideKey(HttpContext http, RequestDelegate next)
    {
        if (http.Request.Path.StartsWithSegments("/mcp/k", out var rest))
        {
            http.Items[KeyItem] = rest.Value?.Trim('/');
            http.Request.Path = "/mcp";
            if (http.Features.Get<IHttpRequestFeature>() is { } f) f.RawTarget = "/mcp";
        }
        return next(http);
    }

    public async Task InvokeAsync(HttpContext http)
    {
        if (!http.Request.Path.Equals("/mcp", StringComparison.OrdinalIgnoreCase)) { await next(http); return; }
        http.Response.Headers.CacheControl = "no-store";
        string header = http.Request.Headers.Authorization.ToString();
        string? key = http.Items[KeyItem] as string ?? (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null);
        var ai = await WhoAsync(http, key);
        if (ai is null)
        {
            http.Response.StatusCode = 401;
            await http.Response.WriteAsJsonAsync(new { error = "This key does not work (wrong, paused, ended, or the person's password changed). Make a new one in Settings, Connect AI." });
            return;
        }
        if (!HttpMethods.IsPost(http.Request.Method)) { http.Response.StatusCode = 405; http.Response.Headers.Allow = "POST"; return; }
        long minute = Environment.TickCount64 / 60_000;
        if (Pace.AddOrUpdate(ai.Id, (minute, 1), (_, p) => p.Minute == minute ? (minute, p.Count + 1) : (minute, 1)).Count > PerMinute)
        {
            http.Response.StatusCode = 429; http.Response.Headers.RetryAfter = "60"; return;
        }
        JsonNode? ask;
        try { ask = await JsonNode.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted); }
        catch (JsonException) { ask = null; }
        if (ask is not JsonObject call || call["method"] is not JsonValue mv || !mv.TryGetValue(out string? method))
        {
            http.Response.StatusCode = 400;
            await http.Response.WriteAsJsonAsync(Error(null, -32600, "Send one JSON-RPC message."));
            return;
        }
        if (call["id"] is null) { http.Response.StatusCode = 202; return; }   // a notification
        JsonObject answer;
        try
        {
            answer = method switch
            {
                "initialize" => Result(call, new JsonObject
                {
                    ["protocolVersion"] = Str(call["params"]?["protocolVersion"]) is { } v && Versions.Contains(v) ? v : Versions[1],
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "accountix", ["title"] = "Accountix ERP", ["version"] = "1.0" },
                    ["instructions"] = AiGuide.Instructions,
                }),
                "ping" => Result(call, []),
                "tools/list" => Result(call, new JsonObject { ["tools"] = AiGuide.Tools(ai.Level) }),
                "tools/call" => Result(call, await ToolAsync(http, ai, Str(call["params"]?["name"]) ?? "", call["params"]?["arguments"] as JsonObject ?? [])),
                _ => Error(call["id"], -32601, $"Unknown method {method}."),
            };
        }
        catch (ArgumentException e) { answer = Result(call, Say(e.Message, bad: true)); }
        http.Response.ContentType = "application/json";     // an AI program refuses an answer without it
        await http.Response.WriteAsync(answer.ToJsonString(), http.RequestAborted);
    }

    private static string? Str(JsonNode? n) => n is JsonValue v ? v.TryGetValue(out string? s) ? s : v.ToJsonString() : null;
    private static JsonObject Result(JsonObject call, JsonObject result) => new() { ["jsonrpc"] = "2.0", ["id"] = call["id"]?.DeepClone(), ["result"] = result };
    private static JsonObject Error(JsonNode? id, int code, string text) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = text } };
    private static JsonObject Say(string text, bool bad = false) =>
        new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = bad };

    private async Task<AiCaller?> WhoAsync(HttpContext http, string? key)
    {
        if (key is not { Length: > 20 and < 200 }) return null;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AccountixDbContext>();
        string hash = AiCaller.Hash(key);
        var now = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);
        var c = await db.Set<AiConnection>().IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.KeyHash == hash, http.RequestAborted);
        if (c?.CompanyId is not int company || c.Paused || c.ExpiresAt <= now) return null;
        var u = await db.Users.AsNoTracking().Where(x => x.Id == c.UserId && x.IsActive != false).Select(x => new { x.FullName, x.Email, x.PasswordHash }).FirstOrDefaultAsync(http.RequestAborted);
        if (u is null || !SessionFingerprint.Matches(c.PasswordMark, u.PasswordHash, scope.ServiceProvider.GetRequiredService<AppSettings>().SecretKey)) return null;
        if (c.LastUsedAt is null || c.LastUsedAt < now.AddMinutes(-2))
            await db.Set<AiConnection>().IgnoreQueryFilters().Where(x => x.Id == c.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastUsedAt, now), http.RequestAborted);
        return new AiCaller(c.Id, c.Name, c.UserId, company, c.Level, string.IsNullOrWhiteSpace(u.FullName) ? u.Email : u.FullName);
    }

    // ── tools ───────────────────────────────────────────────────────────

    private async Task<JsonObject> ToolAsync(HttpContext http, AiCaller ai, string tool, JsonObject a)
    {
        string Need(string name) => Str(a[name]) is { Length: > 0 } s ? s : throw new ArgumentException($"Give \"{name}\".");
        switch (tool)
        {
            case "guide": return Say(AiGuide.Text);
            case "find": return Say(Find(http, Need("words")));
            case "open": return await OpenAsync(http, ai, Need("path"), a);
            case "report": return await ReportAsync(http, ai, Need("path"));
            case "submit" or "delete":
                if (tool == "submit" && ai.Level == "read") return Say("This connection may only look. Its owner can allow more in Settings, Connect AI.", bad: true);
                return await SendAsync(http, ai, Need("path"), a, mayUndo: tool == "delete");
            default: return Say($"Unknown tool {tool}.", bad: true);
        }
    }

    /// <summary>Everything the app can do, from its own routes, so a new page is known here the day it is made.</summary>
    public static IEnumerable<(string Method, string Path, string What, string Rights)> Catalogue(IActionDescriptorCollectionProvider actions) =>
        from d in actions.ActionDescriptors.Items.OfType<ControllerActionDescriptor>()
        where !AiGate.ForPeople(d) && d.AttributeRouteInfo?.Template is not null
        let rights = d.MethodInfo.GetCustomAttributes(true).OfType<RightAttribute>().Select(r => $"{r.Section}:{r.Action}")
        select (AiGate.Undoes(d) ? "DELETE-TOOL" : AiGate.Writes(d) ? "POST" : "GET",
                "/" + Regex.Replace(d.AttributeRouteInfo!.Template!.TrimStart('/'), @"\{\*?([a-zA-Z]+)[^}]*\}", "{$1}"),
                Words(d.ControllerName) + ": " + Words(d.ActionName), string.Join(", ", rights));

    private static string Words(string s) => Regex.Replace(s, "(?<=[a-z0-9])(?=[A-Z])", " ").ToLowerInvariant();

    private static string Find(HttpContext http, string words)
    {
        var ask = Regex.Split(words.ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length > 1).Select(w => w.Length > 3 ? w.TrimEnd('s') : w).Distinct().ToList();
        var found = Catalogue(http.RequestServices.GetRequiredService<IActionDescriptorCollectionProvider>())
            .Select(x => (x, Score: ask.Count(w => x.Path.Contains(w, StringComparison.OrdinalIgnoreCase)) * 2 + ask.Count(w => x.What.Contains(w))))
            .Where(x => x.Score > 0).OrderByDescending(x => x.Score).ThenBy(x => x.x.Path.Length).Take(40).ToList();
        return found.Count == 0 ? "Nothing matches. Try other words, such as voucher, invoice, ledger, customer, product, attendance, payroll, asset. The hub is /dashboard/."
            : "method path — what it does (rights needed)\n" + string.Join("\n", found.Select(f => $"{f.x.Method} {f.x.Path} — {f.x.What}{(f.x.Rights.Length > 0 ? $" ({f.x.Rights})" : "")}"));
    }

    private async Task<JsonObject> OpenAsync(HttpContext http, AiCaller ai, string path, JsonObject a)
    {
        var r = await AskAsync(http, ai, "GET", path, null, null, false, []);
        if (r.IsFile) return Say("This is a file. Use the report tool to read it.", bad: true);
        if (r.Status == 404 && r.Readable.Length == 0) return Say($"404 {r.Path}: there is no such page or record. Use find for the right path.", bad: true);
        string text = Str(a["scripts"]) == "true" ? PageText.Scripts(r.Text) : r.Readable;
        int from = int.TryParse(Str(a["from"]), out int f) && f > 0 ? Math.Min(f, text.Length) : 0;
        string part = text[from..Math.Min(text.Length, from + PageChars)];
        string more = from + part.Length < text.Length ? $"\n[cut: {text.Length - from - part.Length} more characters; open again with from={from + part.Length}]" : "";
        return Say($"{r.Status} {r.Path}\n\n{part}{more}", r.Status >= 400);
    }

    private async Task<JsonObject> SendAsync(HttpContext http, AiCaller ai, string path, JsonObject a, bool mayUndo)
    {
        HttpContent body;
        var files = (a["files"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        if (a["json"] is { } json)
            body = new StringContent(json is JsonValue v && v.TryGetValue(out string? raw) ? raw! : json.ToJsonString(), Encoding.UTF8, "application/json");
        else
        {
            var pairs = (a["fields"] as JsonObject ?? []).SelectMany(f => f.Value is JsonArray many ? many.Select(x => KeyValuePair.Create(f.Key, Str(x) ?? "")) : [KeyValuePair.Create(f.Key, Str(f.Value) ?? "")]).ToList();
            if (files.Count == 0) body = new FormUrlEncodedContent(pairs);
            else
            {
                var form = new MultipartFormDataContent();
                foreach (var (k, v2) in pairs) form.Add(new StringContent(v2), k);
                foreach (var f in files)
                    try { form.Add(new ByteArrayContent(Convert.FromBase64String(Str(f["base64"]) ?? "")), Str(f["field"]) ?? "file", Str(f["name"]) ?? "file"); }
                    catch (FormatException) { throw new ArgumentException("A file is not in base64."); }
                body = form;
            }
        }
        var jar = new Dictionary<string, string>();
        using (body)
        {
            var r = await AskAsync(http, ai, "POST", path, body, a["json"] is not null ? "application/json" : null, mayUndo, jar);
            int sent = r.Status;
            string hop = "";
            // What the person would see next: the page the app goes to, with its message.
            for (int i = 0; i < 3 && r.Location is { } to; i++) { hop = $" → {to}"; r = await AskAsync(http, ai, "GET", to, null, null, false, jar); }
            string text = r.IsFile ? "(a file)" : r.Readable;
            return Say($"{sent} {path}{hop}\n\n{(text.Length > 8000 ? text[..8000] + "\n[cut]" : text)}", sent >= 400 || r.Status >= 400);
        }
    }

    private async Task<JsonObject> ReportAsync(HttpContext http, AiCaller ai, string path)
    {
        var r = await AskAsync(http, ai, "GET", path, null, null, false, []);
        if (!r.IsFile) return Say($"{r.Status} {r.Path} is a page, not a file. Open it and use its PDF, Excel or CSV link.\n\n{(r.Readable.Length > 4000 ? r.Readable[..4000] : r.Readable)}", bad: true);
        string link = $"{http.Request.Scheme}://{http.Request.Host}{r.Path}";
        string text = r.Type.Contains("spreadsheetml") ? Sheets(r.Body) : r.Type.StartsWith("text/") ? r.Text : "(This kind of file is attached; for its words, take the Excel or CSV one.)";
        if (text.Length > PageChars * 2) text = text[..(PageChars * 2)] + "\n[cut: ask for a shorter period]";
        var said = Say($"{r.Name} ({r.Body.Length / 1024} KB). The person can download it here when signed in: {link}\n\n{text}");
        if (r.Body.Length <= FileBytes)
            said["content"]!.AsArray().Add(new JsonObject
            {
                ["type"] = "resource",
                ["resource"] = new JsonObject { ["uri"] = link, ["mimeType"] = r.Type, ["blob"] = Convert.ToBase64String(r.Body) },
            });
        return said;
    }

    /// <summary>A workbook as rows of text.</summary>
    private static string Sheets(byte[] file)
    {
        using var zip = new ZipArchive(new MemoryStream(file));
        XNamespace x = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XDocument? Part(string name) { if (zip.GetEntry(name) is not { } e) return null; using var s = e.Open(); return XDocument.Load(s); }
        var words = Part("xl/sharedStrings.xml")?.Root!.Elements(x + "si").Select(si => string.Concat(si.Descendants(x + "t").Select(t => t.Value))).ToList() ?? [];
        var o = new StringBuilder();
        foreach (var e in zip.Entries.Where(e => Regex.IsMatch(e.FullName, @"^xl/worksheets/sheet\d+\.xml$")).OrderBy(e => e.FullName.Length).ThenBy(e => e.FullName))
        {
            o.Append("## ").Append(e.Name).Append('\n');
            foreach (var row in Part(e.FullName)!.Descendants(x + "row"))
            {
                var cells = row.Elements(x + "c").Select(c => (string?)c.Attribute("t") == "s" && int.TryParse(c.Element(x + "v")?.Value, out int i) && i < words.Count ? words[i]
                    : c.Element(x + "v")?.Value ?? string.Concat(c.Descendants(x + "t").Select(t => t.Value))).ToList();
                if (cells.Any(c => c.Length > 0)) o.Append(string.Join(" | ", cells)).Append('\n');
                if (o.Length > PageChars * 2) return o.ToString();
            }
        }
        return o.ToString();
    }

    // ── a request inside the app ────────────────────────────────────────

    private sealed record Answer(int Status, string Path, string Type, byte[] Body, string? Location, string? Disposition)
    {
        public bool IsFile => Status < 300 && (Disposition?.Contains("attachment") == true || !(Type.Contains("html") || Type.Contains("json") || Type.Length == 0 || Type.StartsWith("text/plain")));
        public string Name => Disposition is not null && System.Net.Http.Headers.ContentDispositionHeaderValue.TryParse(Disposition, out var d) ? (d.FileNameStar ?? d.FileName ?? "file").Trim('"') : "file";
        public string Text => Encoding.UTF8.GetString(Body);
        public string Readable => Location is not null ? $"It goes to {Location}" : Type.Contains("html") ? PageText.Read(Text, Path) : Text;
    }

    private async Task<Answer> AskAsync(HttpContext outer, AiCaller ai, string method, string path, HttpContent? body, string? type, bool mayUndo, Dictionary<string, string> jar)
    {
        // Only this app's own addresses: a full address must be ours.
        if (Uri.TryCreate(path, UriKind.Absolute, out var full) && full.Scheme is "http" or "https")
            path = full.Authority == outer.Request.Host.Value ? full.PathAndQuery : throw new ArgumentException("That address is not in this app.");
        if (!path.StartsWith('/') || path.StartsWith("//") || path.Contains('\\')) throw new ArgumentException("Give a path of this app, such as /dashboard/.");
        path = path.Split('#')[0];
        int q = path.IndexOf('?');
        byte[] bytes = body is null ? [] : await body.ReadAsByteArrayAsync(outer.RequestAborted);

        // Away from the outer request's ambient state, as a request of its own.
        Task<Answer> run;
        using (ExecutionContext.SuppressFlow()) run = Task.Run(Inner);
        return await run;

        async Task<Answer> Inner()
        {
            await using var scope = scopes.CreateAsyncScope();
            var made = new Reply();
            var output = new MemoryStream();
            var features = new FeatureCollection();
            features.Set<IHttpRequestFeature>(new HttpRequestFeature
            {
                Method = method, Scheme = outer.Request.Scheme, Protocol = "HTTP/1.1", PathBase = outer.Request.PathBase.Value ?? "",
                Path = Uri.UnescapeDataString(q < 0 ? path : path[..q]), QueryString = q < 0 ? "" : path[q..], RawTarget = path, Body = new MemoryStream(bytes),
            });
            features.Set<IHttpResponseFeature>(made);
            features.Set<IHttpResponseBodyFeature>(new Out(output, made));
            features.Set<IHttpRequestLifetimeFeature>(new HttpRequestLifetimeFeature { RequestAborted = outer.RequestAborted });
            var factory = scope.ServiceProvider.GetRequiredService<IHttpContextFactory>();
            var http = factory.Create(features);
            try
            {
                http.RequestServices = scope.ServiceProvider;
                http.Items[AiCaller.Key] = ai;
                if (mayUndo) http.Items[AiGate.MayUndo] = true;
                http.Connection.RemoteIpAddress = outer.Connection.RemoteIpAddress;
                http.Request.Host = outer.Request.Host;
                if (body is not null)
                {
                    http.Request.ContentType = type ?? body.Headers.ContentType?.ToString();
                    http.Request.ContentLength = bytes.Length;
                    http.Request.Headers.Accept = type is null ? "text/html" : "application/json";
                    // A form's own token, as its page would carry it.
                    var page = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = new(SessionAuthHandler.Person(ai.UserId, ai.UserName)) };
                    var tokens = scope.ServiceProvider.GetRequiredService<IAntiforgery>().GetTokens(page);
                    jar["ax_af"] = tokens.CookieToken ?? jar.GetValueOrDefault("ax_af", "");
                    http.Request.Headers["X-CSRF-Token"] = tokens.RequestToken;
                }
                if (jar.Count > 0) http.Request.Headers.Cookie = string.Join("; ", jar.Select(c => $"{c.Key}={c.Value}"));
                await next(http);
                await made.StartAsync();
                foreach (string? set in http.Response.Headers.SetCookie)
                    if (set?.Split(';')[0].Split('=', 2) is [var k, var v]) { if (v.Length == 0) jar.Remove(k); else jar[k] = v; }
                string? to = made.StatusCode is >= 300 and < 400 ? http.Response.Headers.Location.ToString() : null;
                if (to is not null && Uri.TryCreate(to, UriKind.Absolute, out var t) && t.Scheme is "http" or "https") to = Uri.TryCreate(to, UriKind.Absolute, out t) ? t.PathAndQuery : to;
                return new(made.StatusCode, path, http.Response.ContentType ?? "", output.ToArray(), to is { Length: > 0 } ? to : null, http.Response.Headers.ContentDisposition.FirstOrDefault());
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "An AI's request failed: {Method} {Path}", method, http.Request.Path);
                return new(500, path, "text/plain", Encoding.UTF8.GetBytes("The app could not do this. Nothing more is known; open the record to see whether it changed."), null, null);
            }
            finally { await made.DoneAsync(); factory.Dispose(http); }
        }
    }

    /// <summary>A response kept in memory that still runs what waits for it to start (the message shown on the next page is saved then).</summary>
    private sealed class Reply : IHttpResponseFeature
    {
        private readonly Stack<(Func<object, Task> Run, object State)> _starting = new(), _done = new();
        public int StatusCode { get; set; } = 200;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = Stream.Null;
        public bool HasStarted { get; private set; }
        public void OnStarting(Func<object, Task> callback, object state) => _starting.Push((callback, state));
        public void OnCompleted(Func<object, Task> callback, object state) => _done.Push((callback, state));
        public async Task StartAsync()
        {
            if (HasStarted) return;
            while (_starting.TryPop(out var s)) await s.Run(s.State);
            HasStarted = true;
        }
        public async Task DoneAsync() { while (_done.TryPop(out var s)) await s.Run(s.State); }
    }

    private sealed class Out(MemoryStream stream, Reply reply) : StreamResponseBodyFeature(stream)
    {
        public override async Task StartAsync(CancellationToken cancellationToken = default) { await reply.StartAsync(); await base.StartAsync(cancellationToken); }
        public override async Task CompleteAsync() { await reply.StartAsync(); await base.CompleteAsync(); }
    }
}
