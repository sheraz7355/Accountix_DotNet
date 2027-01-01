using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace Accountix.Finance.Services;

/// <summary>What the project cost report is asked for. Null lists are "all of them" (for ledgers: the cost ledgers).</summary>
public sealed record CostFilter(DateOnly? From, DateOnly? To, IReadOnlyList<int> Projects, IReadOnlyList<int> Stages,
                                IReadOnlyList<int> Ledgers, bool Transfers);

/// <summary>A ledger that can be put in the report. Cost: one of the ledgers a project's cost is kept in.</summary>
public sealed record CostLedger(int Id, string Code, string Name, string Group, bool Cost, bool Stock);

/// <summary>Debit less credit of one project, stage (0: no stage) and ledger.</summary>
public sealed record CostSum(int Project, int Stage, int Ledger, bool Moved, decimal Amount, decimal Gross, long Lines);

public sealed record CostEntry(int EntryId, DateTime When, string? VoucherType, int VoucherId, string VoucherNumber, int Project, int Stage,
                               int Ledger, string? Text, decimal Amount);

/// <summary>
/// Project cost by stage, read from the posted journal. A project's cost is what its label gathered in the cost
/// ledgers: expenses, and property under development or held for sale. A journal that only moves cost from one
/// cost ledger to another (work in progress into plots, plots into cost of sales) adds nothing to the project,
/// so its lines stay out unless asked for: with them in, a single ledger or stage would show the cost twice or not at all.
/// </summary>
public sealed partial class ProjectCosting(AccountixDbContext db, FinanceData data)
{
    public const int NoStage = 0;

    // The standard chart's current assets that are never a project's cost: cash, receivables, stock, tax, prepayments.
    private static readonly string[] NotCost = ["1-01-01", "1-01-02", "1-01-03", "1-01-04", "1-01-05", "1-01-06"];

    [GeneratedRegex(@"\bwip\b|work[- ]in[- ]progress|under (development|construction)|held for sale", RegexOptions.IgnoreCase)]
    private static partial Regex CostName();

    /// <summary>Every ledger a labelled line was ever posted to, with every cost ledger in use, in chart order.</summary>
    public async Task<List<CostLedger>> LedgersAsync(CancellationToken ct = default)
    {
        var chart = await data.ChartAsync(ct);
        var used = await db.Set<GlDailyBalance>().AsNoTracking().Where(g => g.LabelId != 0).Select(g => g.AccountId).Distinct().ToListAsync(ct);
        return used.Where(chart.ById.ContainsKey).Select(id => Describe(chart, chart.ById[id]))
            .OrderBy(l => l.Code, StringComparer.Ordinal).ToList();
    }

    private static CostLedger Describe(Chart chart, AccountNode a)
    {
        var line = new List<AccountNode> { a };
        while (line.Count < 8 && chart.Parent(line[^1]) is { } p) line.Add(p);
        string group = line.Count > 1 ? line[1].Name : FinanceTypes.Name(a.Type);
        bool stock = a.Code.StartsWith("1-01-04", StringComparison.Ordinal);
        bool cost = a.Type == "expense"
            || a.Type == "asset" && (line.Any(x => CostName().IsMatch(x.Name))
                || a.Code.StartsWith("1-01-", StringComparison.Ordinal) && !NotCost.Any(n => a.Code.StartsWith(n, StringComparison.Ordinal)));
        return new CostLedger(a.Id, a.Code, a.Name, group, cost, stock && !cost);
    }

    private (int Company, DateOnly From, DateOnly Before) Window(CostFilter f) =>
        (db.Company.CompanyId ?? throw new NoActiveCompanyException("project costs with no active company"),
         f.From ?? new DateOnly(1900, 1, 1), (f.To ?? new DateOnly(2999, 12, 30)).AddDays(1));

    /// <summary>One grouped read: every project, stage and ledger asked for, moved cost apart from new cost.</summary>
    public async Task<List<CostSum>> SumsAsync(CostFilter f, IReadOnlyList<int> costLedgers, CancellationToken ct = default)
    {
        var (company, from, before) = Window(f);
        int[] projects = [.. f.Projects], stages = [.. f.Stages], ledgers = [.. f.Ledgers], cost = [.. costLedgers], read = [.. f.Ledgers.Union(costLedgers)];
        return await db.Database.SqlQuery<CostSum>($"""
            WITH l AS MATERIALIZED (
                SELECT j.journal_entry_id, j.label_id, coalesce(j.stage_id, 0) AS stage_id, j.account_id,
                       coalesce(j.debit, 0) - coalesce(j.credit, 0) AS amount
                  FROM journal_lines j JOIN journal_entries e ON e.id = j.journal_entry_id
                 WHERE j.company_id = {company} AND e.is_posted AND j.label_id = ANY({projects}) AND j.account_id = ANY({read})
                   AND e.entry_date >= {from} AND e.entry_date < {before}),
            moved AS (
                SELECT journal_entry_id, label_id FROM l WHERE account_id = ANY({cost})
                 GROUP BY 1, 2 HAVING sum(amount) = 0 AND count(*) > 1)
            SELECT l.label_id AS "Project", l.stage_id AS "Stage", l.account_id AS "Ledger",
                   (m.label_id IS NOT NULL AND l.account_id = ANY({cost})) AS "Moved",
                   sum(l.amount) AS "Amount", sum(greatest(l.amount, 0)) AS "Gross", count(*) AS "Lines"
              FROM l LEFT JOIN moved m ON m.journal_entry_id = l.journal_entry_id AND m.label_id = l.label_id
             WHERE l.stage_id = ANY({stages}) AND l.account_id = ANY({ledgers})
             GROUP BY 1, 2, 3, 4
            """).ToListAsync(ct);
    }

    /// <summary>The journal lines behind the figures, oldest first.</summary>
    public async Task<List<CostEntry>> EntriesAsync(CostFilter f, IReadOnlyList<int> costLedgers, int? limit, CancellationToken ct = default)
    {
        var (company, from, before) = Window(f);
        int[] projects = [.. f.Projects], stages = [.. f.Stages], ledgers = [.. f.Ledgers], cost = [.. costLedgers], read = [.. f.Ledgers.Union(costLedgers)];
        bool transfers = f.Transfers;
        int most = limit ?? int.MaxValue;
        return await db.Database.SqlQuery<CostEntry>($"""
            WITH l AS MATERIALIZED (
                SELECT j.id, j.journal_entry_id, j.label_id, coalesce(j.stage_id, 0) AS stage_id, j.account_id, j.description,
                       coalesce(j.debit, 0) - coalesce(j.credit, 0) AS amount, e.entry_date, e.voucher_type, e.voucher_id, e.voucher_number
                  FROM journal_lines j JOIN journal_entries e ON e.id = j.journal_entry_id
                 WHERE j.company_id = {company} AND e.is_posted AND j.label_id = ANY({projects}) AND j.account_id = ANY({read})
                   AND e.entry_date >= {from} AND e.entry_date < {before}),
            moved AS (
                SELECT journal_entry_id, label_id FROM l WHERE account_id = ANY({cost})
                 GROUP BY 1, 2 HAVING sum(amount) = 0 AND count(*) > 1)
            SELECT l.journal_entry_id AS "EntryId", l.entry_date AS "When", l.voucher_type AS "VoucherType", coalesce(l.voucher_id, 0) AS "VoucherId",
                   coalesce(l.voucher_number, '') AS "VoucherNumber", l.label_id AS "Project", l.stage_id AS "Stage", l.account_id AS "Ledger",
                   l.description AS "Text", l.amount AS "Amount"
              FROM l LEFT JOIN moved m ON m.journal_entry_id = l.journal_entry_id AND m.label_id = l.label_id
             WHERE l.stage_id = ANY({stages}) AND l.account_id = ANY({ledgers})
               AND ({transfers} OR m.label_id IS NULL OR NOT l.account_id = ANY({cost}))
             ORDER BY l.entry_date, l.journal_entry_id, l.id
             LIMIT {most}
            """).ToListAsync(ct);
    }

    /// <summary>What the period put in the cost ledgers under no project label at all.</summary>
    public async Task<decimal> UnlabelledAsync(CostFilter f, IReadOnlyList<int> costLedgers, CancellationToken ct = default)
    {
        var q = db.Set<GlDailyBalance>().AsNoTracking().Where(g => g.LabelId == 0 && costLedgers.Contains(g.AccountId));
        if (f.From is DateOnly a) q = q.Where(g => g.Day >= a);
        if (f.To is DateOnly b) q = q.Where(g => g.Day <= b);
        return await q.SumAsync(g => g.Debit - g.Credit, ct);
    }
}

internal static class FinanceTypes
{
    public static string Name(string type) => type switch
    {
        "asset" => "Assets", "liability" => "Liabilities", "equity" => "Equity", "revenue" => "Income", "expense" => "Expenses", _ => type,
    };
}
