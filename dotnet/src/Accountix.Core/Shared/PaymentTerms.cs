using System.Globalization;
using System.Text.RegularExpressions;

namespace Accountix.Core.Shared;

public static partial class PaymentTerms
{
    [GeneratedRegex(@"(\d+)")]
    private static partial Regex TermDays();

    /// <summary>Credit days read out of a free-text payment term ("Net 30"); null when there is none.</summary>
    public static int? Days(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var m = TermDays().Match(text);
        if (!m.Success) return null;
        if (!long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long days))
            return null;           // longer than any int: well past 3650
        return days is >= 0 and <= 3650 ? (int)days : null;
    }
}
