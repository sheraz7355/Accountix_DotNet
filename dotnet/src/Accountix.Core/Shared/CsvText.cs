using System.Globalization;

namespace Accountix.Core.Shared;

/// <summary>Text that people typed, on its way into a CSV file.</summary>
public static class CsvText
{
    /// <summary>A name typed as "=HYPERLINK(…)" is text, not a formula, when the file opens in Excel: a leading ' says so. Figures written as text stay as they are.</summary>
    public static string Harmless(string s) =>
        s.Length > 1 && "=+-@\t\r".Contains(s[0]) && !IsFigure(s) ? "'" + s : s;

    private static bool IsFigure(string s) =>
        double.TryParse(s.Trim().TrimEnd('%').Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out _);
}
