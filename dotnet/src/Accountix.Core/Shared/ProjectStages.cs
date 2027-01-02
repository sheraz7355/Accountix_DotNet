using System.Text.Json;
using Accountix.Core.Data;
using Accountix.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Core.Shared;

/// <summary>
/// The stage of each project on a document. A document has one stage per project it names, so a stage is a
/// property of the (document, project) pair and every line follows its project label. Forms send
/// <c>project_stages</c>: {"&lt;label id&gt;": "&lt;stage id&gt;" | "n:&lt;new stage name&gt;"}.
/// </summary>
public static class ProjectStages
{
    public const string Field = "project_stages";
    public const int MaxName = 120;

    public static Task<List<ProjectStage>> AllAsync(AccountixDbContext db, CancellationToken ct = default) =>
        db.Set<ProjectStage>().AsNoTracking().OrderBy(s => s.SortOrder).ThenBy(s => s.Name).ToListAsync(ct);

    /// <summary>What the form chose, by label id. A new name is added to the company's list (or found in it, whatever its case).
    /// Text that is not the form's own JSON chooses nothing.</summary>
    public static async Task<Dictionary<int, int>> ResolveAsync(AccountixDbContext db, string? json, DateTime now, CancellationToken ct = default)
    {
        var chosen = new Dictionary<int, int>();
        foreach (var (label, value) in Parse(json))
            if (await ResolveOneAsync(db, value, now, ct) is int id)
                chosen[label] = id;
        return chosen;
    }

    public static async Task<int?> ResolveOneAsync(AccountixDbContext db, string? value, DateTime now, CancellationToken ct = default)
    {
        value = (value ?? "").Trim();
        if (!value.StartsWith("n:", StringComparison.Ordinal))
            return int.TryParse(value, out int id) && await db.Set<ProjectStage>().AnyAsync(s => s.Id == id, ct) ? id : null;
        string name = Clean(value[2..]);
        return name.Length == 0 ? null : (await AddAsync(db, name, now, ct)).Id;
    }

    /// <summary>The company's stage list changes one person at a time, or two vouchers naming the same new stage together
    /// would both add it and one of them fail. Call inside a transaction: the turn ends with it.</summary>
    public static Task TurnAsync(AccountixDbContext db) => db.SerializeAsync("project-stages", db.Company.CompanyId);

    /// <summary>The stage of that name, added at the end of the list when the company has none.</summary>
    public static async Task<ProjectStage> AddAsync(AccountixDbContext db, string name, DateTime now, CancellationToken ct = default)
    {
        name = Clean(name);
        string lower = name.ToLowerInvariant();
        var stage = await db.Set<ProjectStage>().FirstOrDefaultAsync(s => s.Name.ToLower() == lower, ct);
        if (stage is not { IsActive: true })      // about to be added or switched on again: wait for the turn before writing anything
        {
            await TurnAsync(db);
            stage = await db.Set<ProjectStage>().FirstOrDefaultAsync(s => s.Name.ToLower() == lower, ct);
        }
        if (stage is null)
        {
            int last = await db.Set<ProjectStage>().MaxAsync(s => (int?)s.SortOrder, ct) ?? 0;
            db.Add(stage = new ProjectStage { Name = name, SortOrder = last + 1, IsActive = true, CreatedAt = now });
        }
        else
            stage.IsActive = true;
        await db.SaveChangesAsync(ct);
        return stage;
    }

    public static string Clean(string? name)
    {
        string s = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return s.Length > MaxName ? s[..MaxName].TrimEnd() : s;
    }

    /// <summary>The stage each project has on rows already saved.</summary>
    public static Dictionary<int, int> Of(IEnumerable<IStaged> rows)
    {
        var map = new Dictionary<int, int>();
        foreach (var r in rows)
            if (r.LabelId is int label && r.StageId is int stage)
                map.TryAdd(label, stage);
        return map;
    }

    public static int? For(this IReadOnlyDictionary<int, int> stages, int? label) =>
        label is int l && stages.TryGetValue(l, out int stage) ? stage : null;

    /// <summary>The same lines, each with the stage of its project.</summary>
    public static List<JournalLineInput> WithStages(this IEnumerable<JournalLineInput> lines, IReadOnlyDictionary<int, int> stages) =>
        lines.Select(l => l with { StageId = l.StageId ?? stages.For(l.LabelId) }).ToList();

    /// <summary>The map as the form's script reads it.</summary>
    public static string Json(IReadOnlyDictionary<int, int> stages) =>
        JsonSerializer.Serialize(stages.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value.ToString()));

    /// <summary>What was posted, tidied, for a form shown again with an error (its new stages were not kept).</summary>
    public static string Echo(string? json) => JsonSerializer.Serialize(Parse(json).ToDictionary(p => p.Label.ToString(), p => p.Value));

    /// <summary>[{id, name, off}] for the form's script; an inactive stage shows only where it is already used.</summary>
    public static string ListJson(IEnumerable<ProjectStage> stages) =>
        JsonSerializer.Serialize(stages.Select(s => new { id = s.Id, name = s.Name, off = !s.IsActive }));

    private static List<(int Label, string Value)> Parse(string? json)
    {
        var found = new Dictionary<int, string>();
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                foreach (var p in doc.RootElement.EnumerateObject())
                    if (int.TryParse(p.Name, out int label))
                    {
                        string v = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText();
                        if (v.Trim().Length > 0) found[label] = v.Trim();
                    }
        }
        catch (JsonException) { }
        return found.Select(kv => (kv.Key, kv.Value)).ToList();
    }
}
