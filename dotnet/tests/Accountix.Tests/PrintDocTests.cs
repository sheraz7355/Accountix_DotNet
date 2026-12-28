using Accountix.Core.Shared;

namespace Accountix.Tests;

/// <summary>The shared printed document: its text, amounts in words and what a company did not fill in.</summary>
public class PrintDocTests
{
    [Theory]
    [InlineData("0", "en", "Rupees zero only")]
    [InlineData("525100", "en", "Rupees five hundred twenty-five thousand one hundred only")]
    [InlineData("525100", "hi", "Rupees five lac twenty-five thousand one hundred only")]
    [InlineData("12500000", "hi", "Rupees one crore twenty-five lac only")]
    [InlineData("1000.50", "en", "Rupees one thousand and fifty paisa only")]
    public void Amounts_are_written_in_words(string amount, string format, string words) =>
        Assert.Equal(words, AmountWords.Of(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), "PKR", format));

    private static PrintDoc Doc(Letterhead? head = null, string notes = "") => new()
    {
        Title = "Sales invoice", Number = "SI-1", Company = head ?? new Letterhead { Name = "A & Co" }, PartyTitle = "Bill to", PartyName = "<b>Buyer</b>",
        Facts = [("Date", "01 Jan 2026"), ("Due", "")], Columns = [new("#", PrintKind.Index), new("Item", Wide: true), new("Qty", PrintKind.Quantity), new("Amount", PrintKind.Money)],
        Rows = [[1, "Panel", 4.0m, 1234.5m]], Totals = [new("Total", 1234.5m, Grand: true)], Notes = notes,
    };

    [Fact]
    public void The_page_escapes_text_and_leaves_out_what_is_empty()
    {
        string html = PaperHtml.Render(Doc());
        Assert.Contains("A &amp; Co", html);
        Assert.Contains("&lt;b&gt;Buyer&lt;/b&gt;", html);
        Assert.DoesNotContain("<b>Buyer", html);
        Assert.DoesNotContain("NTN", html);
        Assert.DoesNotContain("<dt>Due</dt>", html);
        Assert.DoesNotContain("pp-notes", html);
        Assert.Contains(">4<", html);
        Assert.Contains("1,234.50", html);
    }

    [Theory]
    [InlineData("custom", "red;}</style><script>", "paper-letterhead", "--pa:#161616")]
    [InlineData("bold", "#c2410c", "paper-bold", "--pa:#c2410c")]
    public void Only_known_designs_and_plain_colours_reach_the_page(string design, string accent, string cls, string colour)
    {
        string html = PaperHtml.Render(Doc(new Letterhead { Name = "X" }.With(design, accent)));
        Assert.Contains(cls, html);
        Assert.Contains(colour, html);
        Assert.DoesNotContain("<script>", html);
    }
}

public class PrintTextTests
{
    [Theory]
    [InlineData("SI", "SI-202612-0001", "SI-202612-0001")]
    [InlineData("CONS", "CV-0001", "CONS CV-0001")]
    [InlineData("OPENING", "", "OPENING")]
    [InlineData(null, "X-1", "X-1")]
    public void A_voucher_is_named_once(string? type, string number, string shown) => Assert.Equal(shown, PrintText.Voucher(type, number));
}
