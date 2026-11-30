using Accountix.Fbr.Services;

namespace Accountix.Fbr;

/// <summary>
/// FBR Digital Invoicing on PRAL's DI API v1.12: sales invoices are selected into FBR's list, checked, uploaded, and
/// locked until cancelled on IRIS (see docs/modules/fbr.md).
/// </summary>
public sealed class FbrModule : IAccountixModule
{
    public string Key => Modules.Fbr;

    public void Register(IServiceCollection services, IConfiguration config)
    {
        // FBR's gateway through IHttpClientFactory; tests replace the handler.
        services.AddHttpClient(FbrClient.HttpClientName, c => c.Timeout = FbrClient.Timeout);
        services.AddScoped<FbrClient>();
        services.AddScoped<FbrConfigs>();
        services.AddScoped<FbrDocuments>();
        services.AddScoped<FbrReferenceData>();
        services.AddScoped<IInvoicePrintBlock, FbrPrint>();
    }

    public ModuleNav? Navigation => new()
    {
        Flat =
        [
            new("Dashboard", "/fbr/", "&#9679;") { Right = ("fbr_dashboard", Rights.View), Svg = "grid" },
            new("Select Invoices", "/fbr/select/", "&#9745;") { Right = ("fbr_dashboard", Rights.View), Svg = "tag" },
            new("FBR Invoices", "/fbr/invoices/", "&#9636;") { ActivePrefixes = ["/fbr/invoices"], Right = ("fbr_dashboard", Rights.View) },
            new("Credit Notes", "/fbr/credit-notes/", "&#8634;") { Right = ("fbr_dashboard", Rights.View), Svg = "return" },
            new("Buyers", "/fbr/buyers/", "&#9786;") { Right = ("fbr_dashboard", Rights.View), Svg = "user" },
            new("Items", "/fbr/items/", "&#9635;") { Right = ("fbr_dashboard", Rights.View), Svg = "package" },
            new("Reports", "/fbr/reports/", "&#9776;") { Right = ("fbr_dashboard", Rights.View), Svg = "activity" },
            new("Activity Log", "/fbr/log/", "&#9716;") { Right = ("fbr_dashboard", Rights.View), Svg = "calendar" },
            new("Settings", "/fbr/settings/", "&#9881;")
            {
                ActivePrefixes = ["/fbr/settings"],
                Gate = (a, _) => a.IsAdmin,
                Right = ("fbr_settings", Rights.View),
                Svg = "cog",
            },
        ],
    };
}
