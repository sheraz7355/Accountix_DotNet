namespace Accountix.Web.Infrastructure;

/// <summary>
/// A column chart of months (Views/Shared/_MonthColumns.cshtml): one or two series side by side on one axis,
/// a card of the month's figures on hover or focus, and the same figures as a table underneath.
/// Drawn with boxes, not SVG, so it stays sharp and its text stays readable at any width.
/// </summary>
public sealed record MonthColumns(string Title, IReadOnlyList<string> Series, IReadOnlyList<MonthColumns.Slot> Slots)
{
    /// <summary>Extra figures go in the card and the table, not in the plot ("Net profit" beside income and cost).</summary>
    public string? ExtraName { get; init; }

    public sealed record Slot(string Short, string Long, IReadOnlyList<decimal> Values, decimal? Extra = null);

    public bool Empty => Slots.All(s => s.Values.All(v => v == 0));

    /// <summary>The axis: round steps from a floor at or below zero to a top above every column.</summary>
    public (decimal Bottom, decimal Top, decimal Step) Axis()
    {
        decimal hi = Math.Max(0, Slots.SelectMany(s => s.Values).DefaultIfEmpty(0).Max());
        decimal lo = Math.Min(0, Slots.SelectMany(s => s.Values).DefaultIfEmpty(0).Min());
        if (hi == lo) return (0, 1, 1);
        double raw = (double)(hi - lo) / 4, mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        decimal step = (decimal)(new[] { 1, 2, 2.5, 5, 10 }.First(m => raw <= m * mag * 1.0000001) * mag);
        return (Math.Floor(lo / step) * step, Math.Ceiling(hi / step) * step, step);
    }

    /// <summary>A short tick: 2.5M, 400K, 900.</summary>
    public static string Tick(decimal v)
    {
        decimal a = Math.Abs(v);
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string t = a >= 1_000_000_000 ? (a / 1_000_000_000).ToString("0.##", inv) + "B"
                 : a >= 1_000_000 ? (a / 1_000_000).ToString("0.##", inv) + "M"
                 : a >= 10_000 ? (a / 1_000).ToString("0.##", inv) + "K" : a.ToString("#,0.##", inv);
        return v < 0 ? "-" + t : t;
    }
}
