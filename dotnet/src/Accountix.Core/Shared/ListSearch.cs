namespace Accountix.Core.Shared;

/// <summary>The search box over a list of documents.</summary>
public static class ListSearch
{
    /// <summary>Give it to EF.Functions.ILike with the pattern: without it Postgres has no escape character.</summary>
    public const string Escape = "\\";

    /// <summary>What was typed as an ILIKE pattern that finds it anywhere, or null for an empty box. % and _ are ordinary characters here.</summary>
    public static string? Like(string? typed)
    {
        typed = typed?.Trim();
        return string.IsNullOrEmpty(typed) ? null : "%" + typed.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
    }
}
