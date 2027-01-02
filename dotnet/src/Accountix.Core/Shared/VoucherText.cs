using System.Text.RegularExpressions;
using Accountix.Core.Entities;

namespace Accountix.Core.Shared;

/// <summary>What a voucher line says when it is read or printed: its narration, and the account on the other side.</summary>
public static partial class VoucherText
{
    // "[CPV-0002, ODA-R13]" at the end: the earlier books' voucher and record number, kept in the data, noise to the reader.
    [GeneratedRegex(@"\s*\[(?:CPV|CRV|BPV|BRV|CTV|JV)-\d+(?:,[^\]]*)?\]\s*$")]
    private static partial Regex SourceReference();

    public static string Narration(string? description) => SourceReference().Replace(description ?? "", "").Trim();

    /// <summary>The accounts this line was posted against: the credits for a debit, the debits for a credit.</summary>
    public static string Against(AccountingVoucherLine line, IEnumerable<AccountingVoucherLine> all)
    {
        bool debit = (line.Debit ?? 0) != 0;
        if (!debit && (line.Credit ?? 0) == 0) return "";
        var names = all.Where(l => ((debit ? l.Credit : l.Debit) ?? 0) != 0).OrderBy(l => l.LineNo)
            .Select(l => l.Account?.Name ?? "").Where(n => n.Length > 0).Distinct().ToList();
        return names.Count <= 3 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(2))} and {names.Count - 2} more";
    }

    /// <summary>The narration, and under it the opposite ledger alone, in brackets: "(Main Cash)".</summary>
    public static string Line(AccountingVoucherLine line, IEnumerable<AccountingVoucherLine> all)
    {
        string said = Narration(line.Description), other = Against(line, all);
        return other.Length == 0 ? said : said.Length == 0 ? $"({other})" : $"{said}\n({other})";
    }
}
