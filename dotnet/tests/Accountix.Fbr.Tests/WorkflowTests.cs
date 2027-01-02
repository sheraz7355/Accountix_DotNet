using System.Net;
using System.Text.Json;
using Accountix.Core.Data;
using Accountix.Core.Entities;
using Accountix.Core.Shared;
using Accountix.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Accountix.Fbr.Tests;

/// <summary>Select → check → upload → locked → cancelled on IRIS, through the app, with FBR played by <see cref="FakeFbr"/>.</summary>
public class WorkflowTests
{
    private static Task<ModuleHost> HostAsync() => ModuleHost.StartAsync(typeof(FbrModule).Assembly, typeof(FakeFbrModule).Assembly);
    private static PageClient Client(ModuleHost host) => host.ClientFor(FbrData.OwnerB, FbrData.CompanyB);

    private static async Task<(HttpStatusCode, JsonElement)> CallAsync(PageClient c, string url)
    {
        var r = await c.PostFormAsync(url, [], "/fbr/");
        return (r.StatusCode, JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement);
    }

    private static Task<HttpResponseMessage> PostAsync(PageClient c, string url, params (string, string)[] form) =>
        c.PostFormAsync(url, form.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)).ToArray(), "/fbr/");

    private static async Task<string?> LockAsync(int invoice)
    {
        await using var db = FbrData.Db();
        return await FbrLock.ReasonAsync(db, invoice);
    }

    private static async Task<FbrDocument> SelectedAsync(PageClient c, int invoice)
    {
        await PostAsync(c, "/fbr/select/", ("ids", invoice.ToString()));
        return (await FbrData.DocAsync(invoice))!;
    }

    [ReferenceFact]
    public async Task Only_approved_invoices_can_be_selected_and_selected_ones_move_to_the_fbr_list()
    {
        await FbrData.ConfigureAsync();
        string tag = "pick" + Guid.NewGuid().ToString("N")[..6];
        int a = await FbrData.SimpleInvoiceAsync(tag), b = await FbrData.SimpleInvoiceAsync(tag), draft = await FbrData.SimpleInvoiceAsync(tag);
        await FbrData.SetAsync(draft, i => i.VoucherStatus = "unapproved");
        await using var host = await HostAsync();
        var c = Client(host);
        string page = await (await c.GetAsync($"/fbr/select/?q={tag}")).Content.ReadAsStringAsync();
        Assert.Contains($"value=\"{a}\"", page);
        Assert.Contains($"value=\"{b}\"", page);
        Assert.DoesNotContain($"value=\"{draft}\"", page);

        var r = await PostAsync(c, "/fbr/select/", ("ids", a.ToString()), ("ids", draft.ToString()));
        Assert.Equal("/fbr/invoices/", r.Headers.Location!.OriginalString);
        Assert.Equal(FbrStatus.Ready, (await FbrData.DocAsync(a))!.Status);
        Assert.Null(await FbrData.DocAsync(b));
        Assert.Null(await FbrData.DocAsync(draft));
        page = await (await c.GetAsync($"/fbr/select/?q={tag}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain($"value=\"{a}\"", page);
        // % and _ in a search are only characters: they used to find nothing at all, or everything.
        Assert.DoesNotContain($"/fbr/invoices/{(await FbrData.DocAsync(a))!.Id}\"", await (await c.GetAsync("/fbr/invoices/?q=%25_%25")).Content.ReadAsStringAsync());
        Assert.Contains($"/fbr/invoices/{(await FbrData.DocAsync(a))!.Id}\"", await (await c.GetAsync($"/fbr/invoices/?q={tag}")).Content.ReadAsStringAsync());
        Assert.Null(await LockAsync(a));                                             // selected only: still free to change

        await PostAsync(c, "/fbr/invoices/remove", ("ids", (await FbrData.DocAsync(a))!.Id.ToString()));
        Assert.Null(await FbrData.DocAsync(a));
    }

    [ReferenceFact]
    public async Task Upload_sends_once_locks_the_invoice_and_only_a_recorded_cancellation_unlocks_it()
    {
        await FbrData.ConfigureAsync(token: "tok-abc", environment: "live");
        int id = await FbrData.SimpleInvoiceAsync("flow");
        await using var host = await HostAsync();
        var c = Client(host);
        var doc = await SelectedAsync(c, id);
        FakeFbr.Reset(FakeFbr.Valid());
        var (st, v) = await CallAsync(c, $"/fbr/invoices/{doc.Id}/validate");
        Assert.Equal((HttpStatusCode.OK, "valid"), (st, v.GetProperty("state").GetString()));
        Assert.Equal("https://gw.fbr.gov.pk/di_data/v1/di/validateinvoicedata", Assert.Single(FakeFbr.Calls).Url);

        FakeFbr.Reset(FakeFbr.Accepted("7000007DI1700000000001"));
        var (st2, up) = await CallAsync(c, $"/fbr/invoices/{doc.Id}/upload");
        Assert.Equal((HttpStatusCode.OK, "7000007DI1700000000001"), (st2, up.GetProperty("fbr_invoice_number").GetString()));
        var call = Assert.Single(FakeFbr.Calls);
        Assert.Equal(("https://gw.fbr.gov.pk/di_data/v1/di/postinvoicedata", "Bearer tok-abc"), (call.Url, call.Authorization));
        Assert.DoesNotContain("scenarioId", call.Body);
        Assert.Contains("reported to FBR as 7000007DI1700000000001", await LockAsync(id));

        // Nothing more can be done to it here.
        FakeFbr.Reset(FakeFbr.Accepted());
        Assert.Equal(HttpStatusCode.Conflict, (await CallAsync(c, $"/fbr/invoices/{doc.Id}/upload")).Item1);
        Assert.Equal(HttpStatusCode.Conflict, (await CallAsync(c, $"/fbr/submit/{id}")).Item1);
        Assert.Equal(HttpStatusCode.BadRequest, (await CallAsync(c, $"/fbr/invoices/{doc.Id}/validate")).Item1);
        await PostAsync(c, "/fbr/invoices/remove", ("ids", doc.Id.ToString()));
        await PostAsync(c, $"/fbr/invoices/{doc.Id}/edit", ("invoice_type", "Debit Note"));
        await PostAsync(c, $"/fbr/invoices/{doc.Id}/reset");                         // live: no reset
        await PostAsync(c, $"/fbr/invoices/{doc.Id}/settle", ("found", "no"));
        await PostAsync(c, $"/fbr/invoices/{doc.Id}/cancelled", ("fbr_number", "WRONG"), ("reason", "x"));
        await PostAsync(c, $"/fbr/invoices/{doc.Id}/cancelled", ("fbr_number", "7000007DI1700000000001"), ("reason", ""));
        Assert.Empty(FakeFbr.Calls);
        var still = (await FbrData.DocAsync(id))!;
        Assert.Equal((FbrStatus.Uploaded, "Sale Invoice", 3323.33m, 598.20m), (still.Status, still.InvoiceType, still.ValueExclTax, still.SalesTax));

        // After 72 hours the Commissioner's approval is needed.
        await FbrData.ChangeDocAsync(doc.Id, d => d.UploadedAt = DateTime.UtcNow.AddHours(-73));
        await PostAsync(c, $"/fbr/invoices/{doc.Id}/cancelled", ("fbr_number", "7000007DI1700000000001"), ("reason", "Wrong buyer"));
        Assert.NotNull(await LockAsync(id));
        await PostAsync(c, $"/fbr/invoices/{doc.Id}/cancelled", ("fbr_number", "7000007di1700000000001"), ("reason", "Wrong buyer"), ("approval_ref", "CIR/12"));
        Assert.Equal(FbrStatus.Cancelled, (await FbrData.DocAsync(id))!.Status);
        Assert.Null(await LockAsync(id));

        // Reported anew: a second document; the cancelled one stays.
        var again = await SelectedAsync(c, id);
        Assert.NotEqual(doc.Id, again.Id);
        string detail = await (await c.GetAsync($"/fbr/invoices/{doc.Id}")).Content.ReadAsStringAsync();
        Assert.Contains("Wrong buyer", detail);
        Assert.Contains("CIR/12", detail);
        await FbrData.ConfigureAsync();
    }

    [ReferenceFact]
    public async Task A_refusal_by_fbr_leaves_the_invoice_free_with_fbrs_reason()
    {
        await FbrData.ConfigureAsync();
        int id = await FbrData.SimpleInvoiceAsync("refused");
        await using var host = await HostAsync();
        var c = Client(host);
        var doc = await SelectedAsync(c, id);
        FakeFbr.Reset(FakeFbr.BadItem());
        var (st, r) = await CallAsync(c, $"/fbr/invoices/{doc.Id}/upload");
        Assert.Equal((HttpStatusCode.BadRequest, "Item 1: [0046] Provide rate."), (st, r.GetProperty("error").GetString()));
        doc = (await FbrData.DocAsync(id))!;
        Assert.Equal((FbrStatus.Invalid, "Item 1: [0046] Provide rate."), (doc.Status, doc.LastError));
        Assert.Null(await LockAsync(id));
        Assert.EndsWith("_sb", FakeFbr.Calls[0].Url);
        FakeFbr.Reset(FakeFbr.Accepted());
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(c, $"/fbr/invoices/{doc.Id}/upload")).Item1);
        Assert.Equal(["failed", "success"], (await FbrData.RecordsAsync(id)).Select(x => x.Status));

        // A sandbox upload can be reset and sent again.
        await PostAsync(c, $"/fbr/invoices/{doc.Id}/reset");
        Assert.Equal((FbrStatus.Ready, null), ((await FbrData.DocAsync(id))!.Status, (await FbrData.DocAsync(id))!.FbrInvoiceNumber));
        Assert.Null(await LockAsync(id));
    }

    [ReferenceFact]
    public async Task No_answer_keeps_the_invoice_locked_until_it_is_settled_and_is_never_sent_twice()
    {
        await FbrData.ConfigureAsync();
        await using var host = await HostAsync();
        var c = Client(host);
        foreach (var reply in new[] { new FakeFbr.Reply(0, ""), FakeFbr.Json(500, "{}"), FakeFbr.Json(200, "<html>"), new FakeFbr.Reply(0, "", Fail: true, Error: HttpRequestError.ResponseEnded) })
        {
            int id = await FbrData.SimpleInvoiceAsync("lost");
            var doc = await SelectedAsync(c, id);
            FakeFbr.Reset(reply);
            Assert.Equal(HttpStatusCode.BadRequest, (await CallAsync(c, $"/fbr/invoices/{doc.Id}/upload")).Item1);
            Assert.Equal(FbrStatus.Unconfirmed, (await FbrData.DocAsync(id))!.Status);
            Assert.Contains("not confirmed", await LockAsync(id));
            Assert.Equal(HttpStatusCode.Conflict, (await CallAsync(c, $"/fbr/invoices/{doc.Id}/upload")).Item1);
            Assert.Equal(1, FakeFbr.Sends);

            await PostAsync(c, $"/fbr/invoices/{doc.Id}/settle", ("found", "yes"), ("fbr_number", "short"));
            Assert.Equal(FbrStatus.Unconfirmed, (await FbrData.DocAsync(id))!.Status);
            string number = "7000007DI" + Random.Shared.NextInt64(1_000_000_000_000, 9_999_999_999_999);
            bool found = reply.Status == 200;
            await PostAsync(c, $"/fbr/invoices/{doc.Id}/settle", ("found", found ? "yes" : "no"), ("fbr_number", number));
            doc = (await FbrData.DocAsync(id))!;
            Assert.Equal(found ? (FbrStatus.Uploaded, number) : (FbrStatus.Ready, null), (doc.Status, doc.FbrInvoiceNumber));
        }
    }

    [ReferenceFact]
    public async Task An_unreachable_fbr_leaves_the_invoice_ready_to_send_again()
    {
        await FbrData.ConfigureAsync();
        int id = await FbrData.SimpleInvoiceAsync("down");
        await using var host = await HostAsync();
        var c = Client(host);
        var doc = await SelectedAsync(c, id);
        FakeFbr.Reset(new FakeFbr.Reply(0, "", Fail: true));
        var (st, r) = await CallAsync(c, $"/fbr/invoices/{doc.Id}/upload");
        Assert.Equal(HttpStatusCode.BadRequest, st);
        Assert.Contains("could not be reached", r.GetProperty("error").GetString());
        Assert.Equal(FbrStatus.Ready, (await FbrData.DocAsync(id))!.Status);
        Assert.Equal("ready", r.GetProperty("state").GetString());                  // the page tries once more
        Assert.Null((await FbrData.DocAsync(id))!.FbrDate);

        // The connection is back: sent with the day of the upload, reported in its month; the books' date stays.
        FakeFbr.Reset(FakeFbr.Accepted());
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(c, $"/fbr/invoices/{doc.Id}/upload")).Item1);
        var sent = (await FbrData.DocAsync(id))!;
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Asia/Karachi"));
        Assert.InRange(sent.FbrDate!.Value, local.AddMinutes(-5), local.AddMinutes(5));
        Assert.Contains($"\"invoiceDate\":\"{sent.FbrDate:yyyy-MM-dd}\"", FakeFbr.Calls.Last().Body);
        Assert.Equal(new DateTime(2026, 5, 12), sent.InvoiceDate!.Value.Date);
        string day = $"{sent.FbrDate:yyyy-MM-dd}";
        Assert.Contains(sent.FbrInvoiceNumber!, await (await c.GetAsync($"/fbr/reports/invoices.csv?from={day}&to={day}&environment={sent.Environment}")).Content.ReadAsStringAsync());
        Assert.DoesNotContain(sent.FbrInvoiceNumber!, await (await c.GetAsync($"/fbr/reports/invoices.csv?from=2026-05-12&to=2026-05-12&environment={sent.Environment}")).Content.ReadAsStringAsync());
    }

    [ReferenceFact]
    public async Task A_process_that_died_while_uploading_can_be_settled_after_two_minutes()
    {
        await FbrData.ConfigureAsync();
        int id = await FbrData.SimpleInvoiceAsync("died");
        await using var host = await HostAsync();
        var c = Client(host);
        var doc = await SelectedAsync(c, id);
        await FbrData.ChangeDocAsync(doc.Id, d => (d.Status, d.UploadStartedAt, d.Environment) = (FbrStatus.Uploading, DateTime.UtcNow, "sandbox"));
        await PostAsync(c, $"/fbr/invoices/{doc.Id}/settle", ("found", "no"));
        Assert.Equal(FbrStatus.Uploading, (await FbrData.DocAsync(id))!.Status);     // may still be running
        await FbrData.ChangeDocAsync(doc.Id, d => d.UploadStartedAt = DateTime.UtcNow.AddMinutes(-3));
        Assert.Contains("Settle after checking IRIS", await (await c.GetAsync($"/fbr/invoices/{doc.Id}")).Content.ReadAsStringAsync());
        await PostAsync(c, $"/fbr/invoices/{doc.Id}/settle", ("found", "no"));
        Assert.Equal(FbrStatus.Ready, (await FbrData.DocAsync(id))!.Status);
    }

    [ReferenceFact]
    public async Task What_is_missing_is_said_without_calling_fbr_and_can_be_filled_in()
    {
        await FbrData.ConfigureAsync();
        int id = await FbrData.InvoiceAsync("SI-FBR-miss-" + Guid.NewGuid().ToString("N")[..5], [new(1m, 100m, Unit: "crate", HsCode: null)], totalTax: 18m, taxId: null, buyerReady: false);
        await using var host = await HostAsync();
        var c = Client(host);
        var doc = await SelectedAsync(c, id);
        FakeFbr.Reset(FakeFbr.Accepted());
        var (st, r) = await CallAsync(c, $"/fbr/invoices/{doc.Id}/upload");
        Assert.Equal(HttpStatusCode.BadRequest, st);
        Assert.Contains("HS code is missing", r.GetProperty("error").GetString());
        Assert.Empty(FakeFbr.Calls);
        Assert.Equal(FbrStatus.Invalid, (await FbrData.DocAsync(id))!.Status);
        Assert.Null(await LockAsync(id));

        int customer, product;
        await using (var db = FbrData.Db())
        {
            customer = await db.Set<InvInvoice>().Where(i => i.Id == id).Select(i => i.CustomerId).SingleAsync();
            product = (await db.Set<InvInvoiceItem>().Where(i => i.InvoiceId == id).Select(i => i.ProductId).SingleAsync())!.Value;
        }
        await PostAsync(c, $"/fbr/buyers/{customer}", ("reg_type", "Unregistered"), ("province", "Punjab"));
        await PostAsync(c, "/fbr/items/", ("ids", product.ToString()), ("hs", "8541.4000"));
        await PostAsync(c, $"/fbr/invoices/{doc.Id}/edit", ("invoice_type", "Sale Invoice"), ("l1", "1"), ("l1_uom", "Packs"));
        (st, r) = await CallAsync(c, $"/fbr/invoices/{doc.Id}/upload");
        Assert.Equal(HttpStatusCode.BadRequest, st);
        Assert.Contains("how many Packs one crate is", r.GetProperty("error").GetString());
        Assert.Empty(FakeFbr.Calls);
        await PostAsync(c, "/fbr/items/", ("ids", product.ToString()), ("hs", "8541.4000"), ("uom", "Packs"), ("factor", "24"));
        Assert.Contains("\"quantity\": 24", await (await c.GetAsync($"/fbr/invoices/{doc.Id}/payload.json")).Content.ReadAsStringAsync());
        Assert.Contains("\"uoM\": \"Packs\"", await (await c.GetAsync($"/fbr/invoices/{doc.Id}/payload.json")).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(c, $"/fbr/invoices/{doc.Id}/upload")).Item1);
    }

    [ReferenceFact]
    public async Task An_original_with_a_debit_note_at_fbr_is_not_unlocked_first()
    {
        await FbrData.ConfigureAsync();
        int a = await FbrData.SimpleInvoiceAsync("orig"), b = await FbrData.SimpleInvoiceAsync("debit");
        await using var host = await HostAsync();
        var c = Client(host);
        var orig = await SelectedAsync(c, a);
        var note = await SelectedAsync(c, b);
        string n1 = "7000007DI" + Random.Shared.NextInt64(1_000_000_000_000, 9_999_999_999_999), n2 = "7000007DI" + Random.Shared.NextInt64(1_000_000_000_000, 9_999_999_999_999);
        FakeFbr.Reset(FakeFbr.Accepted(n1));
        await CallAsync(c, $"/fbr/invoices/{orig.Id}/upload");
        await PostAsync(c, $"/fbr/invoices/{note.Id}/edit", ("invoice_type", "Debit Note"), ("ref_no", n1), ("reason", "Change in value of supply"));
        FakeFbr.Reset(FakeFbr.Accepted(n2));
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(c, $"/fbr/invoices/{note.Id}/upload")).Item1);
        Assert.Contains($"\"invoiceType\":\"Debit Note\"", FakeFbr.Calls[0].Body);
        await PostAsync(c, $"/fbr/invoices/{orig.Id}/cancelled", ("fbr_number", n1), ("reason", "x"));
        Assert.Equal(FbrStatus.Uploaded, (await FbrData.DocAsync(a))!.Status);
        await PostAsync(c, $"/fbr/invoices/{note.Id}/cancelled", ("fbr_number", n2), ("reason", "x"));
        await PostAsync(c, $"/fbr/invoices/{orig.Id}/cancelled", ("fbr_number", n1), ("reason", "x"));
        Assert.Equal(FbrStatus.Cancelled, (await FbrData.DocAsync(a))!.Status);
    }

    [ReferenceFact]
    public async Task An_invoice_issued_offline_is_marked_printed_so_and_sent_with_its_offline_time()
    {
        await FbrData.ConfigureAsync();
        int id = await FbrData.SimpleInvoiceAsync("offline");
        await using var host = await HostAsync();
        var c = Client(host);
        var doc = await SelectedAsync(c, id);
        Task Mark(string at, string reason) => PostAsync(c, "/fbr/invoices/offline", ("ids", doc.Id.ToString()), ("on", "yes"), ("at", at), ("reason", reason));
        foreach (var (at, why) in new[] { ("2099-01-01T10:00", "x"), ("2026-05-11T10:00", "before the invoice"), ("nonsense", "x"), ("2026-05-13T10:00", " ") })
        {
            await Mark(at, why);
            Assert.Null((await FbrData.DocAsync(id))!.OfflineAt);
        }
        await FbrData.ChangeDocAsync(doc.Id, d => d.Status = FbrStatus.Valid);
        await Mark("2026-05-13T22:15", "PTCL down");
        var marked = (await FbrData.DocAsync(id))!;
        Assert.Equal((new DateTime(2026, 5, 13, 22, 15, 0), "PTCL down", FbrStatus.Ready), (marked.OfflineAt!.Value, marked.OfflineReason, marked.Status));
        Assert.Contains("Issued offline: upload within 24 hours", await (await c.GetAsync("/fbr/")).Content.ReadAsStringAsync());
        Assert.Contains(doc.InvoiceNumber, await (await c.GetAsync($"/fbr/invoices/?status=offline&q={doc.InvoiceNumber}")).Content.ReadAsStringAsync());
        using (var scope = host.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<AccountixDbContext>().Company.Set(FbrData.CompanyB);
            string before = await scope.ServiceProvider.GetRequiredService<IInvoicePrintBlock>().HtmlAsync(id);
            Assert.Contains("ISSUED IN OFFLINE MODE, 13 May 2026, 22:15", before);   // the software invoice, before FBR has it
            Assert.DoesNotContain("<svg", before);
        }

        // Taken off and put back, then sent.
        await PostAsync(c, "/fbr/invoices/offline", ("ids", doc.Id.ToString()), ("on", "no"));
        Assert.Null((await FbrData.DocAsync(id))!.OfflineAt);
        await Mark("2026-05-13T22:15", "PTCL down");
        FakeFbr.Reset(FakeFbr.Accepted("7000007DI1700000008888"));
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(c, $"/fbr/invoices/{doc.Id}/upload")).Item1);
        Assert.Contains("\"invoiceDate\":\"2026-05-13\"", FakeFbr.Calls.Last().Body);
        var sent = (await FbrData.DocAsync(id))!;
        Assert.Equal(marked.OfflineAt, sent.FbrDate);
        Assert.Contains("ISSUED IN OFFLINE MODE", await (await c.GetAsync($"/fbr/invoices/{doc.Id}/print")).Content.ReadAsStringAsync());
        Assert.Contains("2026-05-13 22:15,\"PTCL down\"", await (await c.GetAsync($"/fbr/reports/invoices.csv?from=2026-05-13&to=2026-05-13&environment={sent.Environment}")).Content.ReadAsStringAsync());
        await PostAsync(c, "/fbr/invoices/offline", ("ids", doc.Id.ToString()), ("on", "no"));
        Assert.NotNull((await FbrData.DocAsync(id))!.OfflineAt);                       // fixed once FBR has it
    }

    [ReferenceFact]
    public async Task Another_companys_documents_are_not_found()
    {
        await FbrData.ConfigureAsync();
        int id = await FbrData.SimpleInvoiceAsync("tenant");
        await using var host = await HostAsync();
        var doc = await SelectedAsync(Client(host), id);
        await using var db = FbrData.Db();
        int otherCompany = Reference.Company("a");
        db.Company.Set(otherCompany);
        Assert.Null(await db.Set<FbrDocument>().FirstOrDefaultAsync(d => d.Id == doc.Id));
        Assert.Null(await FbrLock.ReasonAsync(db, id));
    }

    [ReferenceFact]
    public async Task The_printed_fbr_invoice_carries_the_logo_the_qr_code_and_the_number()
    {
        await FbrData.ConfigureAsync();
        int id = await FbrData.SimpleInvoiceAsync("print");
        await using var host = await HostAsync();
        var c = Client(host);
        var doc = await SelectedAsync(c, id);
        Assert.Equal(HttpStatusCode.Redirect, (await c.GetAsync($"/fbr/invoices/{doc.Id}/print")).StatusCode);
        FakeFbr.Reset(FakeFbr.Accepted("7000007DI1700000009999"));
        await CallAsync(c, $"/fbr/invoices/{doc.Id}/upload");
        string html = await (await c.GetAsync($"/fbr/invoices/{doc.Id}/print")).Content.ReadAsStringAsync();
        foreach (string s in new[] { "data:image/jpeg;base64,", "<svg", "7000007DI1700000009999", "SANDBOX TEST", "8541.4000", $"<dt>Tax period</dt><dd>{TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Asia/Karachi")):MMMM yyyy}" })
            Assert.Contains(s, html);
    }
}
