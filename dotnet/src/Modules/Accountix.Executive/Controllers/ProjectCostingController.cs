using System.Globalization;
using Accountix.Executive.Services;
using Accountix.Finance.Services;
using ConsistentSnapshot = Accountix.Executive.Services.ConsistentSnapshotAttribute;

namespace Accountix.Executive.Controllers;

/// <summary>A row of the cost table: a project, a ledger under it, or a ledger across the projects.</summary>
public sealed record CostRow(string Kind, int? Project, int? Ledger, string Code, string Name, IReadOnlyList<decimal> Cells, decimal Total);

public sealed record CostStage(int Id, string Name, decimal Amount, decimal Share, decimal Running);

public sealed class ProjectCostingPage
{
    public required CostFilter Filter { get; init; }
    public string FromStr { get; init; } = "";
    public string ToStr { get; init; } = "";
    /// <summary>"both" (each project with its ledgers), "projects" or "ledgers".</summary>
    public string Show { get; init; } = "both";
    public string? Problem { get; init; }
    public List<ProjectLabel> Projects { get; init; } = [];
    public List<ProjectStage> Stages { get; init; } = [];
    public List<CostLedger> Ledgers { get; init; } = [];
    public List<AccountingPeriod> Periods { get; init; } = [];
    /// <summary>The columns: the chosen stages that hold an amount, in the order of the work; "No stage" last.</summary>
    public List<CostStage> Columns { get; init; } = [];
    public List<CostRow> Rows { get; init; } = [];
    public decimal Total { get; init; }
    public int ProjectCount { get; init; }
    /// <summary>Cost moved between cost ledgers in the period, and left out of the figures (0 when it is shown).</summary>
    public decimal Moved { get; init; }
    /// <summary>In the cost ledgers under no project at all.</summary>
    public decimal Unlabelled { get; init; }
    /// <summary>Goods bought for the chosen projects and still in a stock ledger that is not in the report.</summary>
    public decimal InStock { get; init; }
    public string PeriodText { get; init; } = "";
    public string StageName(int id) => id == ProjectCosting.NoStage ? "No stage" : Stages.FirstOrDefault(s => s.Id == id)?.Name ?? "";

    /// <summary>The page's own address for these choices, or a narrower one; what is at its usual value is left out.</summary>
    public string Url(string path, IEnumerable<int>? projects = null, IEnumerable<int>? stages = null, IEnumerable<int>? ledgers = null)
    {
        var q = new List<string>();
        void Ids(string key, IEnumerable<int>? narrowed, IReadOnlyList<int> chosen, IEnumerable<int> usual)
        {
            var ids = (narrowed ?? chosen).ToList();
            if (!ids.ToHashSet().SetEquals(usual)) q.Add($"{key}={string.Join(",", ids)}");
        }
        if (FromStr.Length > 0) q.Add("from=" + FromStr);
        if (ToStr.Length > 0) q.Add("to=" + ToStr);
        Ids("projects", projects, Filter.Projects, Projects.Select(p => p.Id));
        Ids("stages", stages, Filter.Stages, Stages.Select(s => s.Id).Append(ProjectCosting.NoStage));
        Ids("ledgers", ledgers, Filter.Ledgers, Ledgers.Where(l => l.Cost).Select(l => l.Id));
        if (Filter.Transfers) q.Add("transfers=1");
        if (Show != "both") q.Add("show=" + Show);
        return path + (q.Count > 0 ? "?" + string.Join("&", q) : "");
    }
}

public sealed class CostEntriesPage
{
    public required ProjectCostingPage Report { get; init; }
    public List<CostEntry> Entries { get; init; } = [];
    public bool More { get; init; }
}

/// <summary>Project costing by stage (/executive/project-costing), and the entries behind each figure.</summary>
[Area("Executive")]
[Module(Modules.Executive)]
[Route("executive/project-costing")]
public sealed class ProjectCostingController(AccountixDbContext db, ProjectCosting costing, IReportExport export, CompanyClock clock) : Controller
{
    private const string Resource = "executive_reports";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static ReportColumn Text(string name) => new(name);
    private static ReportColumn Money(string name) => new(name, ReportColumnKind.Money);
    private string? Format => Request.Query["format"].FirstOrDefault();
    private IActionResult Send(ExportFile file) => File(file.Content, file.ContentType, file.FileName);

    private const int EntriesOnScreen = 1000;

    /// <summary>What the page was asked for. A list not given is "all" (ledgers: the cost ledgers); one given empty is none.</summary>
    private async Task<ProjectCostingPage> ChoicesAsync(CancellationToken ct)
    {
        var projects = await db.Set<ProjectLabel>().AsNoTracking().OrderBy(l => l.Name).ToListAsync(ct);
        var stages = await ProjectStages.AllAsync(db, ct);
        var ledgers = await costing.LedgersAsync(ct);
        var q = Request.Query;
        List<int> Ids(string key, IEnumerable<int> known, IEnumerable<int> usual)
        {
            if (!q.ContainsKey(key)) return usual.ToList();
            var asked = q[key].SelectMany(v => (v ?? "").Split(',')).Select(v => int.TryParse(v.Trim(), out int id) ? id : -1).ToHashSet();
            return known.Where(asked.Contains).ToList();
        }
        var from = ReportPeriod.ParseDate(q["from"].FirstOrDefault());
        var to = ReportPeriod.ParseDate(q["to"].FirstOrDefault());
        var filter = new CostFilter(from, to,
            Ids("projects", projects.Select(p => p.Id), projects.Select(p => p.Id)),
            Ids("stages", stages.Select(s => s.Id).Append(ProjectCosting.NoStage), stages.Select(s => s.Id).Append(ProjectCosting.NoStage)),
            Ids("ledgers", ledgers.Select(l => l.Id), ledgers.Where(l => l.Cost).Select(l => l.Id)),
            q["transfers"].FirstOrDefault() == "1");
        string show = q["show"].FirstOrDefault() is "projects" or "ledgers" ? q["show"].First()! : "both";
        return new ProjectCostingPage
        {
            Filter = filter, Projects = projects, Stages = stages, Ledgers = ledgers, Show = show,
            FromStr = from?.ToString("yyyy-MM-dd", Inv) ?? "", ToStr = to?.ToString("yyyy-MM-dd", Inv) ?? "",
            Periods = await PeriodFilters.AllAsync(db, ct),
            Problem = projects.Count == 0 ? "There are no projects yet. Add a project label in Settings, then choose it on your vouchers and invoices."
                : from > to ? "The From date is after the To date."
                : filter.Projects.Count == 0 ? "Choose at least one project." : filter.Stages.Count == 0 ? "Choose at least one stage."
                : filter.Ledgers.Count == 0 ? (ledgers.Count == 0 ? "Nothing has been posted to a project yet." : "Choose at least one ledger.") : null,
            PeriodText = (from, to) switch
            {
                (null, null) => $"From the start to {ReportPeriod.ColLabel(clock.Today)}",
                (null, _) => $"From the start to {ReportPeriod.ColLabel(to)}",
                (_, null) => $"From {ReportPeriod.ColLabel(from)}",
                _ => ReportPeriod.PeriodLine(from, to),
            },
        };
    }

    /// <summary>Project cost: every project's cost by stage and ledger, for the projects, stages and ledgers chosen.</summary>
    [HttpGet("")]
    [Right(Resource, Rights.View)]
    [ConsistentSnapshot]
    public async Task<IActionResult> Report(CancellationToken ct)
    {
        var page = await ChoicesAsync(ct);
        if (page.Problem is null)
            page = await FiguresAsync(page, ct);
        if (Format is "excel" or "pdf" or "csv" && page.Problem is null)
            return Send(await ExportAsync(Format!, page, ct));
        return View("Report", page);
    }

    private async Task<ProjectCostingPage> FiguresAsync(ProjectCostingPage page, CancellationToken ct)
    {
        var f = page.Filter;
        var cost = page.Ledgers.Where(l => l.Cost).Select(l => l.Id).ToList();
        var all = await costing.SumsAsync(f, cost, ct);
        var sums = all.Where(s => f.Transfers || !s.Moved).ToList();
        decimal total = sums.Sum(s => s.Amount);

        var byStage = sums.GroupBy(s => s.Stage).ToDictionary(g => g.Key, g => g.Sum(s => s.Amount));
        var order = page.Stages.Select(s => s.Id).Append(ProjectCosting.NoStage)
            .Where(id => sums.Any(s => s.Stage == id && s.Amount != 0)).ToList();
        decimal running = 0;
        var columns = order.Select(id =>
        {
            decimal amount = byStage[id];
            running += amount;
            return new CostStage(id, page.StageName(id), amount, total == 0 ? 0 : amount / total, total == 0 ? 0 : running / total);
        }).ToList();

        CostRow Row(string kind, int? project, int? ledger, string code, string name, IEnumerable<CostSum> of)
        {
            var list = of.ToList();
            return new CostRow(kind, project, ledger, code, name,
                order.Select(id => list.Where(s => s.Stage == id).Sum(s => s.Amount)).ToList(), list.Sum(s => s.Amount));
        }
        var shown = sums.Where(s => s.Amount != 0).ToList();
        var ledgers = page.Ledgers.ToDictionary(l => l.Id);
        var rows = new List<CostRow>();
        IEnumerable<CostRow> LedgerRows(IEnumerable<CostSum> of, string kind, int? project) =>
            of.GroupBy(s => s.Ledger).OrderBy(g => ledgers[g.Key].Code, StringComparer.Ordinal)
                .Select(g => Row(kind, project, g.Key, ledgers[g.Key].Code, ledgers[g.Key].Name, g)).Where(r => r.Cells.Any(c => c != 0));
        var projects = page.Projects.Where(p => shown.Any(s => s.Project == p.Id)).ToList();
        if (page.Show == "ledgers")
            rows.AddRange(LedgerRows(shown, "row", null));
        else
            foreach (var p in projects)
            {
                var of = shown.Where(s => s.Project == p.Id).ToList();
                rows.Add(Row(page.Show == "both" ? "project" : "row", p.Id, null, "", p.Name, of));
                if (page.Show == "both") rows.AddRange(LedgerRows(of, "ledger", p.Id));
            }

        var stock = page.Ledgers.Where(l => l.Stock && !f.Ledgers.Contains(l.Id)).Select(l => l.Id).ToList();
        decimal inStock = stock.Count == 0 ? 0 : (await costing.SumsAsync(f with { Ledgers = stock }, cost, ct)).Sum(s => s.Amount);
        return new ProjectCostingPage
        {
            Filter = f, FromStr = page.FromStr, ToStr = page.ToStr, Show = page.Show, Projects = page.Projects, Stages = page.Stages,
            Ledgers = page.Ledgers, Periods = page.Periods, PeriodText = page.PeriodText, Columns = columns, Rows = rows, Total = total,
            ProjectCount = projects.Count, Moved = f.Transfers ? 0 : all.Where(s => s.Moved).Sum(s => s.Gross),
            Unlabelled = await costing.UnlabelledAsync(f, cost, ct), InStock = inStock,
        };
    }

    private static List<(string, string)> Filters(ProjectCostingPage p) =>
    [
        ("Projects", p.Filter.Projects.Count == p.Projects.Count ? "All" : string.Join(", ", p.Projects.Where(x => p.Filter.Projects.Contains(x.Id)).Select(x => x.Name))),
        ("Stages", p.Filter.Stages.Count == p.Stages.Count + 1 ? "All"
            : string.Join(", ", p.Stages.Select(s => s.Id).Append(ProjectCosting.NoStage).Where(p.Filter.Stages.Contains).Select(p.StageName))),
        ("Ledgers", p.Filter.Ledgers.ToHashSet().SetEquals(p.Ledgers.Where(l => l.Cost).Select(l => l.Id)) ? "All cost ledgers"
            : p.Filter.Ledgers.Count <= 12 ? string.Join(", ", p.Ledgers.Where(l => p.Filter.Ledgers.Contains(l.Id)).Select(l => l.Name))
            : $"{p.Filter.Ledgers.Count} chosen"),
    ];

    private string? FilePeriodOf(ProjectCostingPage p) =>
        ReportPeriod.FilePeriod(p.Filter.From, p.Filter.To) ?? ReportPeriod.FilePeriod(asOf: p.Filter.To ?? clock.Today);

    private async Task<ExportFile> ExportAsync(string fmt, ProjectCostingPage p, CancellationToken ct)
    {
        bool codes = p.Show != "projects";
        var headers = new List<ReportColumn>();
        if (codes) headers.Add(Text("Code"));
        headers.Add(Text(p.Show == "ledgers" ? "Ledger" : codes ? "Project and ledger" : "Project"));
        headers.AddRange(p.Columns.Select(c => Money(c.Name)));
        headers.Add(Money("Total"));
        List<object?> Cells(string code, string name, IEnumerable<decimal> cells, decimal total) =>
            [.. codes ? new object?[] { code, name } : [name], .. cells.Select(v => (object?)v), total];
        var rows = p.Rows.Select(r => new ReportRow(Cells(r.Code, r.Name, r.Cells, r.Total), r.Kind == "project" ? "subtotal" : "account")).ToList();
        rows.Add(new ReportRow(Cells("", "Total cost", p.Columns.Select(c => c.Amount), p.Total), "grand"));
        return await export.ExportTableAsync(fmt, new ReportTable
        {
            Title = "Project Costing by Stage", Columns = headers, Rows = rows, Period = p.PeriodText, Filters = Filters(p),
            MonoColumn = codes ? 0 : null, Landscape = true, FilePeriod = FilePeriodOf(p),
        }, ct);
    }

    /// <summary>The vouchers behind a figure of the project cost report: the same choices, narrowed to it.</summary>
    [HttpGet("entries")]
    [Right(Resource, Rights.View)]
    [ConsistentSnapshot]
    public async Task<IActionResult> Entries(CancellationToken ct)
    {
        var page = await ChoicesAsync(ct);
        var cost = page.Ledgers.Where(l => l.Cost).Select(l => l.Id).ToList();
        bool exporting = Format is "excel" or "pdf" or "csv";
        var entries = page.Problem is null ? await costing.EntriesAsync(page.Filter, cost, exporting ? null : EntriesOnScreen + 1, ct) : [];
        if (exporting && page.Problem is null)
        {
            var projects = page.Projects.ToDictionary(p => p.Id, p => p.Name);
            var ledgers = page.Ledgers.ToDictionary(l => l.Id, l => l.Name);
            var rows = entries.Select(e => new ReportRow([DateOnly.FromDateTime(e.When), e.VoucherNumber, projects[e.Project], page.StageName(e.Stage),
                ledgers[e.Ledger], e.Text ?? "", e.Amount])).ToList();
            rows.Add(new ReportRow(["", "", "", "", "", "Total", entries.Sum(e => e.Amount)], "grand"));
            return Send(await export.ExportTableAsync(Format!, new ReportTable
            {
                Title = "Project Cost Entries", Period = page.PeriodText, Filters = Filters(page), Landscape = true,
                Columns = [new("Date", ReportColumnKind.Date), Text("Voucher"), Text("Project"), Text("Stage"), Text("Ledger"), Text("Description"), Money("Amount")],
                Rows = rows, FilePeriod = FilePeriodOf(page),
            }, ct));
        }
        return View("Entries", new CostEntriesPage
        {
            Report = page, Entries = entries.Take(EntriesOnScreen).ToList(), More = entries.Count > EntriesOnScreen,
        });
    }
}
