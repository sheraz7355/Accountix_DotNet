extern alias load;
using System.Net;
using System.Text.Json;
using Accountix.Core.Access;
using Accountix.Core.Data;
using Accountix.Core.Entities;
using Accountix.Platform.Provisioning;
using Accountix.Platform.Services;
using Accountix.TestSupport;
using load::Accountix.Load;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Tests;

/// <summary>
/// One company's whole office at the same instant: invoices, orders, returns, vouchers, consumption and
/// scrap on the same products, customer, accounts and orders, with every module loaded as in production.
/// The modules' own race tests each press one button six times; here the linked modules meet. Nobody gets
/// a server error, what may happen once happens once, no number repeats, and afterwards the stock, the
/// ledgers and every Books Integrity check agree.
/// </summary>
public class EveryModuleAtOnceTests
{
    private const string Day = "2026-05-12";
    private const string Si = "/inventory/invoices/save", Pi = "/inventory/purchase-invoice/save", Sr = "/invoicing/sales-return/save",
        Pr = "/inventory/purchase-return/save", So = "/inventory/sales/save", Po = "/inventory/purchases/save",
        Voucher = "/accounting/vouchers", Issue = "/inventory/vouchers/consumption", Scrap = "/inventory/vouchers/scrap";

    internal sealed record Office(int Company, int Admin, int Customer, int Supplier, int A, int B, int Cash, int Expense, int Label);

    private static AccountixDbContext Db(int? company)
    {
        var c = new CompanyContext();
        c.Set(company);
        return Reference.NewDb(c);
    }

    internal static async Task<Office> OfficeAsync()
    {
        string tag = Guid.NewGuid().ToString("N")[..8];
        var now = DateTime.UtcNow;
        int admin = Reference.UserId(Reference.Email("owner_b")), id;
        await using (var db = Db(null))
        {
            var company = new Company
            {
                Name = $"Busy Office {tag}", Slug = $"busy-office-{tag}", IsActive = true, PlanName = "free", CreatedBy = admin,
                ModHrEnabled = true, ModInventoryEnabled = true, ModInvoicingEnabled = true, ModFinanceEnabled = true,
                ModAccountingEnabled = true, ModFbrEnabled = true, ModFixedAssetsEnabled = true, ModExecutiveEnabled = true,
                Country = "Pakistan", Timezone = "Asia/Karachi", CreatedAt = now, UpdatedAt = now,
            };
            db.Companies.Add(company);
            await db.SaveChangesAsync();
            id = company.Id;
            var m = new CompanyMembership
            {
                CompanyId = id, UserId = admin, RoleId = await db.Roles.Where(r => r.Name == Role.Admin).Select(r => r.Id).SingleAsync(),
                Status = CompanyMembership.StatusActive, JoinedAt = now,
            };
            m.SetModuleFlags(Modules.All.ToDictionary(x => x.Key, _ => true));
            db.Memberships.Add(m);
            await db.SaveChangesAsync();
            await new CompanySetup(db, new FirstUse(db, TimeProvider.System), TimeProvider.System).ProvisionAsync(id);
        }
        await using (var db = Db(id))
        {
            var customer = new InvCustomer { Name = "Green Homes", IsActive = true, CreditLimit = 0, CreatedAt = now };
            var supplier = new InvSupplier { Name = "Sun Power", IsActive = true, CreatedAt = now };
            InvProduct P(string sku) => new()
            {
                Sku = sku, Name = "Product " + sku, UnitPrice = 150, CostPrice = 100, CurrentStock = 0, ReorderLevel = 0, Unit = "pcs",
                HsCode = "", Weight = 1, IsActive = true, CreatedAt = now, UpdatedAt = now,
            };
            InvProduct a = P("A"), b = P("B");
            var label = new ProjectLabel { Name = "Site 1", IsActive = true, CreatedAt = now };
            db.AddRange(customer, supplier, a, b, label);
            await db.SaveChangesAsync();
            int Account(string code) => db.Set<ChartOfAccount>().Single(x => x.Code == code).Id;
            return new Office(id, admin, customer.Id, supplier.Id, a.Id, b.Id, Account("1-01-01-01-0001"), Account("5-04-01-01-0001"), label.Id);
        }
    }

    // ── What each form sends ────────────────────────────────────────────

    private static Dictionary<string, object?> Line(int product, double qty, double price, (int Order, int Item)? from = null)
    {
        var d = new Dictionary<string, object?>
        {
            ["product_id"] = product, ["description"] = "Part", ["unit"] = "pcs", ["quantity"] = qty, ["unit_price"] = price,
            ["discount_pct"] = 0, ["discount_amount"] = 0, ["sales_tax_pct"] = 0, ["total_before_discount"] = qty * price,
            ["total_after_discount"] = qty * price, ["total_price"] = qty * price,
        };
        if (from is var (order, item))
            (d["source_order_id"], d["source_order_item_id"], d["source_order_number"]) = (order, item, "SO");
        return d;
    }

    private static Dictionary<string, object?> Document(string partyKey, int party, string dateKey, string action, params Dictionary<string, object?>[] lines)
    {
        double total = lines.Sum(l => (double)l["total_before_discount"]!);
        return new()
        {
            [partyKey] = party, [dateKey] = Day, ["action"] = action, ["discount_mode"] = "general", ["charges_mode"] = "general",
            ["expenses_mode"] = "general", ["tax_mode"] = "general", ["global_discount_pct"] = 0, ["global_sales_tax_pct"] = 0,
            ["global_withholding_tax_pct"] = 0, ["apply_withholding_tax"] = false, ["apply_further_tax"] = false,
            ["subtotal"] = total, ["total_discount"] = 0, ["total_amount"] = total, ["notes"] = "Busy office",
            ["items"] = lines, ["charges"] = Array.Empty<object>(),
        };
    }

    private static Dictionary<string, object?> Return(string partyKey, int party, int invoice, int product, double qty, double of, double price) => new()
    {
        ["original_invoice_id"] = invoice, [partyKey] = party, ["date"] = Day, ["notes"] = "Damaged", ["action"] = "approve",
        ["reverse_charges"] = true, ["reverse_expenses"] = true, ["gross_return_value"] = qty * price, ["total_discount"] = 0, ["total_charges"] = 0,
        ["total_expenses"] = 0, ["total_tax"] = 0, ["net_return_amount"] = qty * price,
        ["items"] = new[]
        {
            new Dictionary<string, object?>
            {
                ["product_id"] = product, ["description"] = "Part", ["original_quantity"] = of, ["previously_returned"] = 0,
                ["max_returnable_qty"] = of, ["current_return_qty"] = qty, ["unit"] = "pcs", ["unit_price"] = price,
                ["total_before_discount"] = of * price, ["total_after_discount"] = of * price, ["net_return_value"] = qty * price,
            },
        },
    };

    private static List<KeyValuePair<string, string>> Cash(Office o, string type, decimal amount, string stage) =>
    [
        new("action", "approve"), new("voucher_type", type), new("voucher_date", Day + "T09:30"), new("cash_bank_account_id", o.Cash.ToString()),
        new("label_id", o.Label.ToString()), new("notes", "Busy office"), new("account_id[]", o.Expense.ToString()), new("description[]", "Busy office"),
        new("debit[]", type == "CPV" ? amount.ToString() : ""), new("credit[]", type == "CPV" ? "" : amount.ToString()),
        new("project_stages", $$"""{"{{o.Label}}":"n:{{stage}}"}"""),
    ];

    private static List<KeyValuePair<string, string>> StockOut(Office o, int product, int qty, string stage) =>
    [
        new("department", "Workshop"), new("reason", "Busy office"), new("date", Day), new("charge_account_id", ""), new("label_id", o.Label.ToString()),
        new("status", "approved"), new("product_id[]", product.ToString()), new("qty[]", qty.ToString()),
        new("project_stages", $$"""{"{{o.Label}}":"n:{{stage}}"}"""),
    ];

    private static async Task<int> SavedAsync(PageClient c, string url, object payload, string token)
    {
        var r = await c.PostJsonWithTokenAsync(url, payload, token);
        string body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.OK, $"{url}: {(int)r.StatusCode} {body[..Math.Min(600, body.Length)]}");
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetInt32();
    }

    [ReferenceFact]
    public async Task The_whole_office_posts_at_once_and_the_books_still_agree()
    {
        var o = await OfficeAsync();
        await using var host = await ModuleHost.StartAsync(BigCompanySweepTests.AllModules);
        const int Rounds = 3, People = 20;
        var people = host.ClientsFor(o.Admin, o.Company, People);
        var tokens = await Task.WhenAll(people.Select(c => c.TokenFromAsync("/inventory/invoices/")));
        PageClient first = people[0];
        string token = tokens[0];

        int bought = await SavedAsync(first, Pi, Document("supplier_id", o.Supplier, "invoice_date", "approve", Line(o.A, 1000, 100), Line(o.B, 1000, 100)), token);
        decimal a = 1000, b = 1000;     // what must be left of each product at the end
        for (int round = 0; round < Rounds; round++)
        {
            string stage = $"Stage {round + 1}";
            int sold = await SavedAsync(first, Si, Document("customer_id", o.Customer, "invoice_date", "approve", Line(o.A, 10, 150)), token);
            int draft = await SavedAsync(first, Si, Document("customer_id", o.Customer, "invoice_date", "save", Line(o.A, 5, 150)), token);
            int order = await SavedAsync(first, So, Document("customer_id", o.Customer, "order_date", "approve", Line(o.A, 20, 150)), token);
            int item;
            await using (var db = Db(o.Company))
                item = (await db.Set<InvSalesOrderItem>().SingleAsync(i => i.SoId == order)).Id;
            a -= 10;

            Dictionary<string, object?> Bill() => Document("customer_id", o.Customer, "invoice_date", "approve", Line(o.A, 12, 150, (order, item)));
            var approveDraft = Document("customer_id", o.Customer, "invoice_date", "approve", Line(o.A, 5, 150));
            approveDraft["id"] = draft;
            Dictionary<string, object?> New(double x, double y) => Document("customer_id", o.Customer, "invoice_date", "approve", Line(o.A, x, 150), Line(o.B, y, 150));
            Dictionary<string, object?> NewTurned(double x, double y) => Document("customer_id", o.Customer, "invoice_date", "approve", Line(o.B, y, 150), Line(o.A, x, 150));
            Dictionary<string, object?> Buy(double x) => Document("supplier_id", o.Supplier, "invoice_date", "approve", Line(o.B, x, 90), Line(o.A, x, 110));

            var acts = new (string Name, Func<PageClient, string, Task<HttpResponseMessage>> Do)[]
            {
                ("new sale", (c, t) => c.PostJsonWithTokenAsync(Si, New(2, 3), t)),
                ("new sale", (c, t) => c.PostJsonWithTokenAsync(Si, NewTurned(2, 3), t)),
                ("new sale", (c, t) => c.PostJsonWithTokenAsync(Si, New(2, 3), t)),
                ("new purchase", (c, t) => c.PostJsonWithTokenAsync(Pi, Buy(4), t)),
                ("new purchase", (c, t) => c.PostJsonWithTokenAsync(Pi, Buy(4), t)),
                ("bill order", (c, t) => c.PostJsonWithTokenAsync(Si, Bill(), t)),
                ("bill order", (c, t) => c.PostJsonWithTokenAsync(Si, Bill(), t)),
                ("approve draft", (c, t) => c.PostJsonWithTokenAsync(Si, approveDraft, t)),
                ("approve draft", (c, t) => c.PostJsonWithTokenAsync(Si, approveDraft, t)),
                ("sales return", (c, t) => c.PostJsonWithTokenAsync(Sr, Return("customer_id", o.Customer, sold, o.A, 6, 10, 150), t)),
                ("sales return", (c, t) => c.PostJsonWithTokenAsync(Sr, Return("customer_id", o.Customer, sold, o.A, 6, 10, 150), t)),
                ("purchase return", (c, t) => c.PostJsonWithTokenAsync(Pr, Return("supplier_id", o.Supplier, bought, o.B, 1, 1000, 100), t)),
                ("payment", (c, t) => c.PostFormWithTokenAsync(Voucher, Cash(o, "CPV", 300, stage), t)),
                ("payment", (c, t) => c.PostFormWithTokenAsync(Voucher, Cash(o, "CPV", 301, stage.ToUpperInvariant()), t)),
                ("receipt", (c, t) => c.PostFormWithTokenAsync(Voucher, Cash(o, "CRV", 302, stage), t)),
                ("receipt", (c, t) => c.PostFormWithTokenAsync(Voucher, Cash(o, "CRV", 303, stage), t)),
                ("consumption", (c, t) => c.PostFormWithTokenAsync(Issue, StockOut(o, o.A, 1, stage), t)),
                ("scrap", (c, t) => c.PostFormWithTokenAsync(Scrap, StockOut(o, o.B, 1, stage), t)),
                ("new order", (c, t) => c.PostJsonWithTokenAsync(So, Document("customer_id", o.Customer, "order_date", "approve", Line(o.B, 1, 150)), t)),
                ("new order", (c, t) => c.PostJsonWithTokenAsync(Po, Document("supplier_id", o.Supplier, "order_date", "approve", Line(o.B, 1, 100)), t)),
            };
            Assert.Equal(People, acts.Length);
            int turn = round;
            var answers = await Race.RunAsync(People, i => acts[(i + turn * 7) % People].Do(people[i], tokens[i]));
            Race.NoServerErrors(answers);
            var said = new List<string>();
            for (int i = 0; i < People; i++)
                said.Add($"{acts[(i + turn * 7) % People].Name}: {(int)answers[i].StatusCode} {(answers[i].StatusCode == HttpStatusCode.OK ? "" : (await answers[i].Content.ReadAsStringAsync()) + answers[i].Headers.Location)}");
            string log = string.Join("\n", said);
            int Done(string name) => Enumerable.Range(0, People).Count(i => acts[(i + turn * 7) % People].Name == name
                && (answers[i].StatusCode == HttpStatusCode.OK || answers[i].StatusCode == HttpStatusCode.Redirect));
            foreach (var (name, times) in new[] { ("new sale", 3), ("new purchase", 2), ("purchase return", 1), ("payment", 2), ("receipt", 2), ("consumption", 1), ("scrap", 1), ("new order", 2),
                                                  ("bill order", 1), ("approve draft", 1), ("sales return", 1) })
                Assert.True(Done(name) == times, $"Round {round + 1}, {name}: {Done(name)} went through, not {times}.\n{log}");
            a += -3 * 2 + 2 * 4 - 12 - 5 + 6 - 1;
            b += -3 * 3 + 2 * 4 - 1 - 1;
        }

        await using (var db = Db(o.Company))
        {
            var stock = await db.Set<InvProduct>().ToDictionaryAsync(p => p.Id, p => p.CurrentStock);
            Assert.Equal((a, b), (stock[o.A], stock[o.B]));
            Assert.Equal(Rounds, await db.Set<ProjectStage>().CountAsync());       // one of each name, whoever typed it first
            Assert.Equal(Rounds * 4, await db.Set<AccountingVoucher>().CountAsync(v => v.Status == "approved"));
            var postings = await db.Set<JournalEntry>().Where(e => e.IsPosted == true)
                .GroupBy(e => new { e.VoucherType, e.VoucherId }).Where(g => g.Count() > 1).Select(g => g.Key).ToListAsync();
            Assert.Empty(postings);
        }
        // Another company's owner asks for this office's documents by their numbers: nothing of them is shown.
        var outsider = host.ClientFor(Reference.UserId(Reference.Email("owner_a")), Reference.Company("a"));
        int si, so, sr, cv;
        await using (var db = Db(o.Company))
        {
            si = await db.Set<InvInvoice>().MaxAsync(x => x.Id);
            so = await db.Set<InvSalesOrder>().MaxAsync(x => x.Id);
            sr = await db.Set<InvSalesReturn>().MaxAsync(x => x.Id);
            cv = await db.Set<AccountingVoucher>().MaxAsync(x => x.Id);
        }
        foreach (string url in new[]
                 {
                     $"/inventory/invoices/{si}", $"/inventory/invoices/{si}/print", $"/inventory/invoices/{si}/export?fmt=excel", $"/inventory/purchase-invoice/{bought}",
                     $"/inventory/purchase-invoice/{bought}/print", $"/inventory/sales/{so}", $"/inventory/sales/{so}/print", $"/invoicing/sales-return/{sr}",
                     $"/invoicing/sales-return/{sr}/print", $"/accounting/vouchers/{cv}", $"/accounting/vouchers/{cv}/preview",
                 })
        {
            string own = await (await first.GetAsync(url)).Content.ReadAsStringAsync(), theirs = await (await outsider.GetAsync(url)).Content.ReadAsStringAsync();
            Assert.True(url.Contains("export") || own.Contains("Busy office") || own.Contains("Green Homes") || own.Contains("Sun Power"), $"{url} does not show its document to its own company");
            Assert.False(theirs.Contains("Busy office") || theirs.Contains("Green Homes") || theirs.Contains("Sun Power") || theirs.StartsWith("PK"), $"{url} shows another company's document");
        }

        var wrong = (await DataChecks.RunAsync(Reference.ConnectionString, o.Company, booksIntegrity: true)).Where(c => !c.Ok).ToList();
        Assert.True(wrong.Count == 0, string.Join("\n", wrong.Select(c => $"{c.Name}: {c.Detail}")));
    }
}
