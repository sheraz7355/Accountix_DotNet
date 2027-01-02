using Accountix.Core.Data;
using Accountix.Core.Shared;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Web.Infrastructure;

/// <summary>
/// Expected refusals become answers, not crashes (app.py's error handlers):
/// a business rule (closed period, bad date, negative stock...) or a clash
/// with another user's change rolls back and is answered in words — JSON 409
/// for fetch() callers, a flash and a return to the page otherwise. No
/// company chosen goes to the portal. Anything else is a 500 page that never
/// shows the stack trace outside development.
/// </summary>
public sealed class ErrorAnswersMiddleware(RequestDelegate next, ILogger<ErrorAnswersMiddleware> log, IHostEnvironment env)
{
    public async Task InvokeAsync(HttpContext http, ITempDataDictionaryFactory tempData)
    {
        try
        {
            await next(http);
            await ExplainAsync(http);
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            // The reader went to another page before this one was ready: nobody is waiting, and nothing is wrong.
        }
        catch (UnknownExportFormatException) when (!http.Response.HasStarted)
        {
            http.Response.Clear();
            http.Response.StatusCode = 404;
            http.Response.ContentType = "text/html; charset=utf-8";
            await http.Response.WriteAsync(ErrorPage(404, "Not Found", "The page or record you're looking for doesn't exist."));
        }
        catch (NoActiveCompanyException) when (!http.Response.HasStarted)
        {
            await Answer(http, tempData, 409, "Open a company first.", "/portal/");
        }
        catch (BusinessRuleException e) when (!http.Response.HasStarted)
        {
            await Answer(http, tempData, 409, e.Message, null);
        }
        catch (Exception e) when (!http.Response.HasStarted && ConflictMessages.For(e) is string msg)
        {
            log.LogWarning(e, "Concurrent change refused");
            await Answer(http, tempData, 409, msg, null);
        }
        catch (Exception e) when (!http.Response.HasStarted && !env.IsDevelopment())
        {
            log.LogError(e, "Unhandled exception");
            http.Response.Clear();
            http.Response.StatusCode = 500;
            http.Response.ContentType = "text/html; charset=utf-8";
            await http.Response.WriteAsync(ErrorPage(500, "Server error", "Something went wrong on our side. The error has been logged."));
        }
    }

    /// <summary>A page that is refused or not there says so and offers a way on; with no body the browser shows its own error screen.</summary>
    private static Task ExplainAsync(HttpContext http)
    {
        var r = http.Response;
        if (r.HasStarted || r.StatusCode is not (403 or 404) || r.ContentLength is > 0 || r.ContentType is not null
            || !HttpMethods.IsGet(http.Request.Method) || http.Request.WantsJson()
            || !http.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.Ordinal))
            return Task.CompletedTask;
        r.ContentType = "text/html; charset=utf-8";
        return r.WriteAsync(r.StatusCode == 403
            ? ErrorPage(403, "Not allowed", "Your account cannot open this page. Ask your company's admin if you need it.")
            : ErrorPage(404, "Not found", "This page or record does not exist, or it belongs to another company."));
    }

    private static async Task Answer(HttpContext http, ITempDataDictionaryFactory tempData, int status, string message, string? to)
    {
        http.Response.Clear();
        if (http.Request.WantsJson() || !HttpMethods.IsGet(http.Request.Method) && http.Request.HasJsonContentType())
        {
            http.Response.StatusCode = status;
            await http.Response.WriteAsJsonAsync(new { ok = false, error = message });
            return;
        }
        var td = tempData.GetTempData(http);
        Flashes.Add(td, message, "error");
        td.Save();
        http.Response.Redirect(to ?? SafeUrl.Back(http.Request));
    }

    public static string ErrorPage(int code, string title, string message) => $$$"""
        <!doctype html><html><head><meta charset='utf-8'>
        <meta name='viewport' content='width=device-width,initial-scale=1'>
        <title>{{{code}}} · {{{System.Net.WebUtility.HtmlEncode(title)}}}</title>
        <style>
        body{font-family:Inter,-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,sans-serif;background:#f4f5f4;color:#161616;display:flex;align-items:center;justify-content:center;min-height:100vh;margin:0;padding:16px;box-sizing:border-box}
        .box{background:#fff;border:1px solid #e3e3e1;border-radius:10px;padding:36px 40px;max-width:420px;text-align:center}
        .code{font-size:14px;font-weight:600;color:#6b6b69;margin:0}h1{font-size:22px;margin:8px 0}p{color:#5c5c5a;font-size:14px;line-height:1.5;margin:0 0 22px}
        a{display:inline-block;background:#161616;color:#fff;text-decoration:none;padding:10px 20px;border-radius:6px;font-size:14px;font-weight:600}
        a:focus-visible{outline:2px solid #1c6b52;outline-offset:2px}
        @media (prefers-color-scheme: dark){body{background:#0e0e0e;color:#e5e5e5}.box{background:#1a1a1a;border-color:#333}p,.code{color:#a8a8a6}a{background:#f0f0ee;color:#161616}}
        </style></head><body><div class='box'>
        <p class='code'>{{{code}}}</p><h1>{{{System.Net.WebUtility.HtmlEncode(title)}}}</h1><p>{{{System.Net.WebUtility.HtmlEncode(message)}}}</p>
        <a href='/'>Go to the dashboard</a></div></body></html>
        """;
}

/// <summary>
/// Every Postgres transaction waits at most DB_LOCK_TIMEOUT_MS (15 s) for a
/// row another user holds (shared/concurrency.install_lock_timeout).
/// </summary>
public sealed class LockTimeoutInterceptor(int milliseconds) : Microsoft.EntityFrameworkCore.Diagnostics.DbTransactionInterceptor
{
    public override async ValueTask<System.Data.Common.DbTransaction> TransactionStartedAsync(
        System.Data.Common.DbConnection connection, Microsoft.EntityFrameworkCore.Diagnostics.TransactionEndEventData eventData,
        System.Data.Common.DbTransaction result, CancellationToken ct = default)
    {
        if (connection is Npgsql.NpgsqlConnection)
        {
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = result;
            cmd.CommandText = $"SET LOCAL lock_timeout = {milliseconds}";
            await cmd.ExecuteNonQueryAsync(ct);
        }
        return result;
    }

    public override System.Data.Common.DbTransaction TransactionStarted(
        System.Data.Common.DbConnection connection, Microsoft.EntityFrameworkCore.Diagnostics.TransactionEndEventData eventData,
        System.Data.Common.DbTransaction result)
    {
        if (connection is Npgsql.NpgsqlConnection)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = result;
            cmd.CommandText = $"SET LOCAL lock_timeout = {milliseconds}";
            cmd.ExecuteNonQuery();
        }
        return result;
    }
}

/// <summary>Stand-ins until the owning module registers the real service.</summary>
public static class NotYetPortedServices
{
    public static void AddStubs(IServiceCollection s)
    {
        s.AddScoped<ILedger>(_ => Proxy<ILedger>.Create("General-ledger posting (Accounting)"));
        s.AddScoped<IVoucherNumbers>(_ => Proxy<IVoucherNumbers>.Create("Voucher numbers (Accounting)"));
        s.AddScoped<IPeriods>(_ => Proxy<IPeriods>.Create("Financial periods (Accounting)"));
        s.AddScoped<IStockCosting>(_ => Proxy<IStockCosting>.Create("Stock costing (Inventory)"));
        s.AddScoped<IReportExport>(_ => Proxy<IReportExport>.Create("Report export (Finance)"));
        s.AddScoped<IDocumentExport>(_ => Proxy<IDocumentExport>.Create("Document export (Finance)"));
        s.AddScoped<IAuditTrail>(_ => Proxy<IAuditTrail>.Create("Audit trail (Platform)"));
        s.AddScoped<IPaymentTracking>(_ => Proxy<IPaymentTracking>.Create("Invoice tracking (Parties)"));
    }

    private class Proxy<T> : System.Reflection.DispatchProxy where T : class
    {
        private string _what = "";

        public static T Create(string what)
        {
            var p = Create<T, Proxy<T>>();
            ((Proxy<T>)(object)p)._what = what;
            return p;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) =>
            throw new NotYetPortedException(_what);
    }
}
