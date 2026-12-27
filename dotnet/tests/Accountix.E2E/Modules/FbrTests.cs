using Accountix.Core.Entities;
using Accountix.E2E.Harness;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Accountix.E2E.Modules;

/// <summary>
/// FBR Digital Invoicing in the browser: invoices are selected, ticked and uploaded, an uploaded one is locked on the sales
/// invoice page, and recording its cancellation on IRIS unlocks it. FBR is <see cref="FakeFbrHandler"/>.
/// </summary>
[Collection(E2ECollection.Name)]
public sealed class FbrTests(FullApp app) : IClassFixture<FullApp>
{
    private static string? Shots => Environment.GetEnvironmentVariable("FBR_SHOTS");

    private static async Task ShotAsync(UiSession s, string name)
    {
        if (Shots is { } dir)
            await s.Page.ScreenshotAsync(new() { Path = Path.Combine(dir, $"{name}-{s.Viewport.Name}.png"), FullPage = true });
    }

    private static async Task<int[]> InvoicesAsync(string tag, params string[] descriptions)
    {
        await using var db = Db.For(E2EEnv.DefaultCompany);
        var cfg = await db.Set<FbrConfig>().FirstOrDefaultAsync();
        if (cfg is null) db.Add(cfg = new FbrConfig());
        (cfg.Environment, cfg.AccessToken, cfg.IsActive, cfg.SellerNtn, cfg.SellerBusinessName, cfg.SellerProvince, cfg.SellerAddress) =
            ("live", "e2e-token", true, "1234567", "E2E Seller", "Punjab", "12 Mall Road, Lahore");
        var customer = new InvCustomer { Name = "FBR Buyer " + tag, TaxId = "7788990", Address = "Hall Road", IsActive = true };
        var product = new InvProduct { Sku = "FBR-" + tag, Name = "FBR panel " + tag, HsCode = "8541.4000", Unit = "pcs", CurrentStock = 0, CreatedAt = DateTime.UtcNow, IsActive = true };
        db.Add(customer);
        db.Add(product);
        await db.SaveChangesAsync();
        db.Add(new FbrBuyerProfile { CustomerId = customer.Id, RegistrationType = "Registered", Province = "Sindh" });
        var ids = new List<int>();
        foreach (string d in descriptions)
        {
            var inv = new InvInvoice
            {
                InvoiceNumber = $"SI-{tag}-{ids.Count + 1}", VoucherNumber = $"SV-{tag}-{ids.Count + 1}", CustomerId = customer.Id, InvoiceDate = new DateTime(2026, 5, 12),
                VoucherStatus = "approved", PaymentStatus = "unpaid", DiscountMode = "general", ChargesMode = "general", TaxMode = "general", GlobalSalesTaxPct = 18,
                GlobalDiscountPct = 0, GlobalDiscountValue = 0, GlobalDelivery = 0, GlobalInstallation = 0, FurtherTaxPct = 0, ApplyFurtherTax = false, WithholdingTaxPct = 0,
                ApplyWithholdingTax = false, Subtotal = 3000, TotalDiscount = 0, TotalCharges = 0, TotalTax = 540, TotalFurtherTax = 0, TotalWithholdingTax = 0, TotalAmount = 3540,
                PaidAmount = 0, Notes = "", EditVersion = 0, CreatedAt = DateTime.UtcNow, CreatedBy = E2EEnv.SuperAdmin,
            };
            db.Add(inv);
            await db.SaveChangesAsync();
            db.Add(new InvInvoiceItem
            {
                InvoiceId = inv.Id, ProductId = product.Id, Description = d, Quantity = 2, Unit = "pcs", UnitPrice = 1500, DiscountPct = 0, DiscountAmount = 0, Delivery = 0, Installation = 0,
                SalesTaxPct = 0, TotalBeforeDiscount = 3000, TotalAfterDiscount = 3000, SourceOrderNumber = "", Comments = "",
            });
            ids.Add(inv.Id);
        }
        await db.SaveChangesAsync();
        return [.. ids];
    }

    [E2ETheory("Fbr", "Invoicing")]
    [InlineData("desktop")]
    [InlineData("phone")]
    public async Task Select_upload_lock_and_cancel(string size)
    {
        var vp = size == "phone" ? Viewport.All.First(v => v.Width == 375) : Viewport.Desktop;
        string tag = "E" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        int[] ids = await InvoicesAsync(tag, "Good one", "REFUSE ME", "Stays behind");
        await using var s = await app.SessionAsync(vp, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany);
        var p = s.Page;

        s.ExpectedConsoleErrors.Add("400");                                // the refused upload's answer
        // Select: two of the three.
        await s.GoAsync($"/fbr/select/?q={tag}");
        await Expect(p.Locator(".fbr-row")).ToHaveCountAsync(3);
        await Expect(p.Locator("#addToFbr")).ToBeDisabledAsync();
        await p.Locator($".fbr-row[value='{ids[0]}']").CheckAsync();
        await p.Locator($".fbr-row[value='{ids[1]}']").CheckAsync();
        await ShotAsync(s, "select");
        await p.Locator("#addToFbr").ClickAsync();
        await p.WaitForURLAsync("**/fbr/invoices/");
        await s.GoAsync($"/fbr/invoices/?q={tag}");
        await Expect(p.Locator(".fbr-row")).ToHaveCountAsync(2);

        // Upload both: one accepted, one refused with FBR's reason.
        await p.Locator(".fbr-all").CheckAsync();
        await p.Locator("#uploadTicked").ClickAsync();
        await Expect(p.Locator("#fbrAsk")).ToContainTextAsync("2 invoices");
        await ShotAsync(s, "ask");
        await p.Locator("#fbrAskYes").ClickAsync();
        await Expect(p.Locator("#fbrRun [data-done]")).ToHaveTextAsync("2 of 2, 1 accepted");
        await Expect(p.Locator("#fbrRun [data-log]")).ToContainTextAsync("[0052] Provide proper HS Code");
        await Expect(p.Locator("#fbrRun [data-stop]")).ToBeHiddenAsync();
        await ShotAsync(s, "progress");
        await p.Locator("#fbrRun [data-finish]").ClickAsync();
        await Expect(p.Locator(".fbr-row")).ToHaveCountAsync(1);           // the uploaded one cannot be ticked any more
        await s.AssertFitsAsync();
        await ShotAsync(s, "list");

        // The sales invoice is locked.
        await s.GoAsync($"/inventory/invoices/{ids[0]}");
        await Expect(p.Locator(".ap-b")).ToContainTextAsync("reported to FBR as 7000007DI");
        await Expect(p.Locator("#unapproveBtn")).ToHaveCountAsync(0);
        await Expect(p.Locator("#submitFbrBtn")).ToHaveCountAsync(0);
        await ShotAsync(s, "invoice");
        await p.Locator(".ap-b a").ClickAsync();

        // Cancelled on IRIS: recorded, unlocked.
        await Expect(p.Locator("#docStatus")).ToHaveTextAsync("Uploaded");
        Assert.Contains(", ", await p.Locator("#fbrDate").InnerTextAsync());       // date and time of the upload
        string number = (await p.Locator("#fbrNumber").InnerTextAsync()).Trim();
        await s.AssertFitsAsync();
        await ShotAsync(s, "detail");
        await s.GoAsync(new Uri(p.Url).AbsolutePath + "/print");
        await Expect(p.Locator(".fbr-print-block svg")).ToBeVisibleAsync();
        await ShotAsync(s, "print");
        if (!vp.IsPhone)
        {
            // On paper: one upright A4 page, every column inside it, without the buttons.
            await p.EmulateMediaAsync(new() { Media = Media.Print });
            await p.SetViewportSizeAsync(794, 1123);
            Assert.True(await p.EvaluateAsync<bool>("() => { const t = document.querySelector('.pp-items'), r = t.getBoundingClientRect(); return t.scrollWidth <= t.clientWidth + 1 && r.right <= document.documentElement.clientWidth; }"));
            await Expect(p.Locator(".pv-bar")).ToBeHiddenAsync();
            foreach (string fmt in new[] { "pdf", "excel" })
                Assert.True((await p.APIRequest.GetAsync(new Uri(p.Url).AbsolutePath.Replace("/print", $"/export?fmt={fmt}"))).Ok, fmt);
            await ShotAsync(s, "paper");
            await p.EmulateMediaAsync(new() { Media = Media.Screen });
            await p.SetViewportSizeAsync(vp.Width, vp.Height);
        }
        await p.GoBackAsync();
        await p.Locator("#cancelledBtn").ClickAsync();
        await p.Locator("#cancelModal [name=fbr_number]").FillAsync(number);
        await p.Locator("#cancelModal [name=reason]").FillAsync("Wrong buyer");
        await ShotAsync(s, "cancel");
        await p.Locator("#cancelledYes").ClickAsync();
        await Expect(p.Locator("#docStatus")).ToHaveTextAsync("Cancelled");
        await s.GoAsync($"/inventory/invoices/{ids[0]}");
        await Expect(p.Locator("#unapproveBtn")).ToHaveCountAsync(1);
        await s.GoAsync($"/fbr/select/?q={tag}");
        await Expect(p.Locator(".fbr-row")).ToHaveCountAsync(2);           // it can be reported anew
        Assert.Empty(s.Dialogs);
        await s.AssertCleanAsync();
    }

    [E2EFact("Fbr", "Invoicing")]
    public async Task Without_a_connection_the_rest_is_left_for_later()
    {
        string tag = "N" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await InvoicesAsync(tag, "NO CONNECTION", "NO CONNECTION");
        await using var s = await app.SessionAsync(Viewport.Phone360, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany);
        s.ExpectedConsoleErrors.Add("400");
        var p = s.Page;
        await s.GoAsync($"/fbr/select/?q={tag}");
        await p.Locator(".fbr-all").CheckAsync();
        await p.Locator("#addToFbr").ClickAsync();
        await p.WaitForURLAsync("**/fbr/invoices/");
        await s.GoAsync($"/fbr/invoices/?q={tag}");
        await p.Locator(".fbr-all").CheckAsync();
        await p.Locator("#uploadTicked").ClickAsync();
        await Expect(p.Locator("#fbrAsk")).ToContainTextAsync("today's date");
        await p.Locator("#fbrAskYes").ClickAsync();
        await Expect(p.Locator("#fbrRun [data-log]")).ToContainTextAsync("These 2 invoices were not sent", new() { Timeout = 15000 });
        await Expect(p.Locator("#fbrRun [data-log] > div")).ToHaveCountAsync(1);
        await p.Locator("#fbrRun [data-finish]").ClickAsync();
        await Expect(p.Locator(".fbr-row")).ToHaveCountAsync(2);                  // both can be uploaded again
        // Issued during the outage: both marked at once, and the mark taken off one again.
        await p.Locator(".fbr-all").CheckAsync();
        await p.Locator("#offlineTicked").ClickAsync();
        await Expect(p.Locator("#offlineModal")).ToBeVisibleAsync();
        await s.AssertFitsAsync();
        await ShotAsync(s, "offline");
        await p.Locator("#offWhy").FillAsync("Power failure");
        await p.Locator("#offlineYes").ClickAsync();
        await p.WaitForURLAsync("**/fbr/invoices/");
        await s.GoAsync($"/fbr/invoices/?status=offline&q={tag}");
        await Expect(p.Locator(".fbr-row")).ToHaveCountAsync(2);
        await s.AssertFitsAsync();
        await p.Locator("table a").First.ClickAsync();
        await Expect(p.Locator("#offlineAt")).ToContainTextAsync("Power failure");
        await s.AssertFitsAsync();
        await p.Locator("#onlineBtn").ClickAsync();
        await Expect(p.Locator("#offlineBtn")).ToBeVisibleAsync();
        await Expect(p.Locator("#offlineAt")).ToHaveCountAsync(0);
        await s.AssertFitsAsync();
        await s.AssertCleanAsync();
    }

    [E2EFact("Fbr", "Invoicing")]
    public async Task The_detail_page_takes_fbr_details_and_fits_every_width()
    {
        string tag = "D" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        int[] ids = await InvoicesAsync(tag, "A panel with quite a long description that has to wrap on a small phone screen");
        foreach (var vp in Viewport.All)
        {
            await using var s = await app.SessionAsync(vp, E2EEnv.SuperAdmin, E2EEnv.DefaultCompany);
            var p = s.Page;
            if (vp == Viewport.All[0])
            {
                await s.GoAsync($"/fbr/select/?q={tag}");
                await p.Locator(".fbr-all").CheckAsync();
                await p.Locator("#addToFbr").ClickAsync();
                await p.WaitForURLAsync("**/fbr/invoices/");
            }
            await s.GoAsync($"/fbr/invoices/for/{ids[0]}");
            await p.Locator("[name=l1_sroitem]").FillAsync("82");
            await p.Locator("#saveFbr").ClickAsync();
            await Expect(p.Locator("[name=l1_sroitem]")).ToHaveValueAsync("82");
            await Expect(p.Locator("[name=ref_no]")).ToBeHiddenAsync();
            await p.Locator("#invType").SelectOptionAsync("Debit Note");
            await Expect(p.Locator("[name=ref_no]")).ToBeVisibleAsync();
            await ShotAsync(s, "edit");
            await s.AssertFitsAsync();
            await s.AssertCleanAsync();
        }
    }

    [E2ETheory("Fbr", "Inventory")]
    [InlineData("desktop")]
    [InlineData("320")]
    public async Task An_hs_code_with_its_unit_is_set_up_and_put_on_a_product(string size)
    {
        string tag = "H" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(), code = $"{Random.Shared.Next(1000, 9999)}.{Random.Shared.Next(1000, 9999)}";
        await InvoicesAsync(tag, "x");
        await using var s = await app.SessionAsync(Viewport.Named(size), E2EEnv.SuperAdmin, E2EEnv.DefaultCompany);
        var p = s.Page;
        await s.GoAsync("/inventory/hs-codes/create");
        await p.Locator("#hsCode").FillAsync(code);
        await p.Locator("#hsDesc").FillAsync("E2E code");
        await p.Locator("#hsUom").FillAsync("Cubic Metre");
        await p.Locator(".form-actions .btn-primary").ClickAsync();
        await Expect(p.Locator("tbody")).ToContainTextAsync(code);

        int id;
        await using (var db = Db.For(E2EEnv.DefaultCompany))
            id = await db.Set<InvProduct>().Where(x => x.Sku == "FBR-" + tag).Select(x => x.Id).SingleAsync();
        await s.GoAsync($"/inventory/products/edit/{id}");
        await p.Locator("#hsCode").FillAsync(code);
        await Expect(p.Locator("#hsUnit")).ToHaveValueAsync("Cubic Metre");            // filled from the HS code
        await Expect(p.Locator("#hsFactorLabel")).ToContainTextAsync("= ? Cubic Metre");
        await p.Locator("#hsFactor").FillAsync("0.25");
        await ShotAsync(s, "product-hs");
        await s.AssertFitsAsync();
        await p.Locator(".form-actions .btn-primary").ClickAsync();
        await s.GoAsync($"/inventory/products/edit/{id}");
        await Expect(p.Locator("#hsFactor")).ToHaveValueAsync("0.25");
        await Expect(p.Locator("#hsFactor")).ToBeVisibleAsync();
        await p.Locator("#hsUnit").FillAsync("Numbers, pieces, units");
        await p.Locator("#hsUnit").BlurAsync();
        await Expect(p.Locator("#hsFactorNote")).ToContainTextAsync("(automatic)");
        await Expect(p.Locator("#hsFactor")).ToBeHiddenAsync();
        await s.GoAsync($"/fbr/items/?q={tag}");
        await Expect(p.Locator("tbody")).ToContainTextAsync("= 0.25");
        await s.AssertCleanAsync();
    }

    [E2EFact("Fbr")]
    public async Task Buyer_and_item_dialogs_save()
    {
        string tag = "M" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await InvoicesAsync(tag, "x");
        await using var s = await app.SessionAsync(Viewport.All.First(v => v.Width == 360), E2EEnv.SuperAdmin, E2EEnv.DefaultCompany);
        var p = s.Page;
        await s.GoAsync($"/fbr/buyers/?q={tag}");
        await p.Locator("[data-open=buyerModal]").ClickAsync();
        await Expect(p.Locator("#buyerModal [name=province]")).ToHaveValueAsync("Sindh");
        await p.Locator("#buyerModal [name=province]").SelectOptionAsync("Punjab");
        await ShotAsync(s, "buyer");
        await p.Locator("#buyerModal .btn-primary").ClickAsync();
        await s.GoAsync($"/fbr/buyers/?q={tag}");
        await Expect(p.Locator("tbody")).ToContainTextAsync("Punjab");
        await s.GoAsync($"/fbr/items/?q={tag}");
        await p.Locator(".fbr-row").CheckAsync();
        await p.Locator("[data-ticked]").ClickAsync();
        await p.Locator("#itemModal [name=sale_type]").SelectOptionAsync("Goods at Reduced Rate");
        await p.Locator("#itemModal .btn-primary").ClickAsync();
        await s.GoAsync($"/fbr/items/?q={tag}");
        await Expect(p.Locator("tbody")).ToContainTextAsync("Goods at Reduced Rate");
        await s.AssertCleanAsync();
    }
}
