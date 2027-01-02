using Accountix.Core.Entities;
using Accountix.Core.Shared;

namespace Accountix.Tests;

public class VoucherTextTests
{
    private static AccountingVoucherLine L(int no, string account, decimal debit, decimal credit, string? text = null) =>
        new() { LineNo = no, Account = new ChartOfAccount { Name = account }, Debit = debit, Credit = credit, Description = text };

    [Theory]
    [InlineData("Printer paper A4 [CPV-0002, SRC-R13]", "Printer paper A4")]
    [InlineData("[Mobilization] Advance [JV-0037, ]", "[Mobilization] Advance")]
    [InlineData("Cement [50 bags]", "Cement [50 bags]")]
    [InlineData("See [CPV-0002, X] first", "See [CPV-0002, X] first")]
    [InlineData(null, "")]
    public void The_earlier_books_reference_is_not_part_of_the_narration(string? stored, string read) => Assert.Equal(read, VoucherText.Narration(stored));

    [Fact]
    public void Each_line_names_the_account_on_the_other_side()
    {
        AccountingVoucherLine milk = L(1, "Admin & Office Expenses", 100, 0, "Milk [CPV-0002, SRC-R13]"), cash = L(0, "Main Cash", 0, 100, "Milk [CPV-0002, SRC-R13]");
        Assert.Equal("Milk\n(Main Cash)", VoucherText.Line(milk, [milk, cash]));
        Assert.Equal("Milk\n(Admin & Office Expenses)", VoucherText.Line(cash, [milk, cash]));
    }

    [Fact]
    public void Many_accounts_are_shortened_and_repeats_named_once()
    {
        AccountingVoucherLine cash = L(0, "Cash", 0, 9);
        AccountingVoucherLine[] all = [cash, L(1, "Rent", 1, 0), L(2, "Rent", 1, 0), L(3, "Fuel", 1, 0), L(4, "Tea", 1, 0), L(5, "Repairs", 1, 0)];
        Assert.Equal("(Rent, Fuel and 2 more)", VoucherText.Line(cash, all));
        Assert.Equal("(Rent, Fuel, Tea)", VoucherText.Line(cash, all[..5]));
    }
}
