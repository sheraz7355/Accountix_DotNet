namespace Accountix.Returns.Services;

/// <summary>A printed return's lines: what each one credits, so the lines add up to the total.</summary>
public static class ReturnPaper
{
    /// <param name="Tax">Sales tax less any withholding.</param>
    /// <param name="Net">What the line credits in all.</param>
    public sealed record Line(string? Sku, string? Name, string? Description, decimal Qty, string? Unit, decimal Price, decimal Discount, decimal Tax, decimal Net);

    public static (IReadOnlyList<PrintColumn> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows) Table(IReadOnlyList<Line> lines, decimal total)
    {
        decimal Gross(Line l) => Money.Round2(l.Qty * l.Price);
        decimal Charges(Line l) => l.Net - (Gross(l) - l.Discount + l.Tax);
        // Older returns kept no discount or tax per line: those print price and amount only, as they were saved.
        bool perLine = Math.Abs(lines.Sum(l => l.Net) - total) < 0.05m;
        bool charges = perLine && lines.Any(l => Math.Abs(Charges(l)) >= 0.05m), discount = perLine && lines.Any(l => l.Discount != 0),
             tax = perLine && lines.Any(l => l.Tax != 0);
        bool split = discount || tax || charges;
        List<PrintColumn> columns = [new("#", PrintKind.Index), new("Code"), new("Description", Wide: true), new("Qty", PrintKind.Quantity), new("Unit"), new("Rate", PrintKind.Money)];
        if (discount) columns.Add(new("Discount", PrintKind.Money));
        if (charges) columns.Add(new("Charges", PrintKind.Money));
        if (tax) columns.Add(new("Tax", PrintKind.Money));
        columns.Add(new(split ? "Total" : "Amount", PrintKind.Money));
        var rows = lines.Select((l, n) =>
        {
            List<object?> row = [n + 1, l.Sku ?? "", string.IsNullOrWhiteSpace(l.Description) ? l.Name ?? "" : l.Description, l.Qty, l.Unit ?? "", l.Price];
            if (discount) row.Add(-l.Discount);
            if (charges) row.Add(Money.Round2(Charges(l)));
            if (tax) row.Add(l.Tax);
            row.Add(split ? l.Net : Gross(l));
            return (IReadOnlyList<object?>)row;
        }).ToList();
        return (columns, rows);
    }
}
