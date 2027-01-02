using Accountix.Core.Shared;

namespace Accountix.Tests;

/// <summary>Small rules about text that people type: search boxes, CSV files, payment terms.</summary>
public class TypedTextTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData(" SI-14 ", "%SI-14%")]
    [InlineData("100%_a\\b", "%100\\%\\_a\\\\b%")]
    public void A_search_finds_the_characters_typed(string? typed, string? pattern) => Assert.Equal(pattern, ListSearch.Like(typed));

    [Theory]
    [InlineData("=HYPERLINK(\"http://x\")", "'=HYPERLINK(\"http://x\")")]
    [InlineData("@cmd", "'@cmd")]
    [InlineData("-12,500.50", "-12,500.50")]
    [InlineData("+5%", "+5%")]
    [InlineData("Solar", "Solar")]
    [InlineData("-", "-")]
    public void A_formula_in_a_name_is_text_in_a_csv_and_a_figure_stays_a_figure(string typed, string cell) => Assert.Equal(cell, CsvText.Harmless(typed));

    [Theory]
    [InlineData("Net 30", 30)]
    [InlineData("Cash", null)]
    [InlineData(null, null)]
    [InlineData("99999", null)]
    public void Payment_terms_give_their_days(string? terms, int? days) => Assert.Equal(days, PaymentTerms.Days(terms));
}
