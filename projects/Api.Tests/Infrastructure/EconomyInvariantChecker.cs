using Api.Data;
using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Tests.Infrastructure;

/// <summary>
/// Point-in-time view of every owner's money and of the records that already existed,
/// used to check conservation between checkpoints.
/// </summary>
internal sealed record EconomySnapshot(
    IReadOnlyDictionary<Guid, decimal> CompanyBalances,
    HashSet<Guid> KnownLedgerEntryIds,
    IReadOnlyDictionary<(Guid PlayerId, string Currency), decimal> PersonalBalances,
    HashSet<Guid> PersonalAccountIds,
    IReadOnlyDictionary<Guid, decimal> DepositAndClosedBalances,
    HashSet<Guid> KnownPersonTradeIds,
    HashSet<Guid> KnownDividendPaymentIds,
    HashSet<Guid> KnownGoldTradeIds,
    IReadOnlyDictionary<Guid, decimal> GovernmentBalances);

/// <summary>
/// Economy-wide invariants asserted by <see cref="EconomyInvariantTests"/>. Each check returns
/// human-readable violations (offending entity ids included) so a failing seed is diagnosable.
/// </summary>
internal static class EconomyInvariantChecker
{
    public static async Task<EconomySnapshot> TakeSnapshotAsync(AppDbContext db)
    {
        var balances = await CompanyBalancesAsync(db);
        var ledgerIds = await db.LedgerEntries.AsNoTracking().Select(e => e.Id).ToListAsync();
        var personTradeIds = await db.PersonTradeRecords.AsNoTracking().Select(t => t.Id).ToListAsync();
        var dividendIds = await db.DividendPayments.AsNoTracking().Select(d => d.Id).ToListAsync();
        return new EconomySnapshot(
            balances,
            ledgerIds.ToHashSet(),
            await PersonalBalancesAsync(db),
            (await PersonalAccounts(db).Select(a => a.Id).ToListAsync()).ToHashSet(),
            await DepositAndClosedBalancesAsync(db),
            personTradeIds.ToHashSet(),
            dividendIds.ToHashSet(),
            (await db.GoldAmmTradeRecords.AsNoTracking().Select(t => t.Id).ToListAsync()).ToHashSet(),
            await GovernmentBalancesAsync(db));
    }

    private static async Task<Dictionary<Guid, decimal>> CompanyBalancesAsync(AppDbContext db)
    {
        var reserved = await ReservedByAccountAsync(db);
        var accounts = await db.BankAccounts.AsNoTracking()
            .Where(a => a.CompanyId != null)
            .Select(a => new { a.Id, CompanyId = a.CompanyId!.Value, a.Balance })
            .ToListAsync();
        return accounts.GroupBy(a => a.CompanyId)
            .ToDictionary(g => g.Key, g => g.Sum(a => a.Balance + reserved.GetValueOrDefault(a.Id)));
    }

    /// <summary>
    /// Cash set aside by open stock buy orders has left its account, but still belongs to the
    /// account's owner until the order fills or is cancelled.
    /// </summary>
    private static async Task<Dictionary<Guid, decimal>> ReservedByAccountAsync(AppDbContext db)
        => (await db.LimitOrders.AsNoTracking()
                .Where(o => o.ReservedCashRemaining != 0m)
                .Select(o => new { o.SettlementBankAccountId, o.ReservedCashRemaining })
                .ToListAsync())
            .GroupBy(o => o.SettlementBankAccountId)
            .ToDictionary(g => g.Key, g => g.Sum(o => o.ReservedCashRemaining));

    private static IQueryable<BankAccount> PersonalAccounts(AppDbContext db)
        => db.BankAccounts.AsNoTracking()
            .Where(a => a.CompanyId == null && a.PlayerId != null && !a.IsGovernmentAccount);

    private static Task<Dictionary<Guid, decimal>> DepositAndClosedBalancesAsync(AppDbContext db)
        => PersonalAccounts(db)
            .Where(a => a.BankBuildingId != null || a.ClosedAtUtc != null)
            .ToDictionaryAsync(a => a.Id, a => a.Balance);

    private static async Task<Dictionary<(Guid, string), decimal>> PersonalBalancesAsync(AppDbContext db)
    {
        var accounts = await PersonalAccounts(db)
            .Where(a => a.BankBuildingId == null && a.ClosedAtUtc == null)
            .Select(a => new { a.Id, PlayerId = a.PlayerId!.Value, a.CurrencyCode, a.Balance })
            .ToListAsync();
        var reserved = await ReservedByAccountAsync(db);
        return accounts.GroupBy(a => (a.PlayerId, a.CurrencyCode))
            .ToDictionary(g => g.Key, g => g.Sum(a => a.Balance + reserved.GetValueOrDefault(a.Id)));
    }

    private static Task<Dictionary<Guid, decimal>> GovernmentBalancesAsync(AppDbContext db)
        => db.BankAccounts.AsNoTracking()
            .Where(a => a.IsGovernmentAccount && a.CompanyId == null)
            .ToDictionaryAsync(a => a.Id, a => a.Balance);

    /// <summary>Runs every invariant; <paramref name="baseline"/> enables the conservation check.</summary>
    public static async Task<List<string>> CheckAllAsync(
        AppDbContext db,
        EconomySnapshot? baseline = null,
        IReadOnlyDictionary<(Guid PlayerId, string Currency), decimal>? unrecordedPersonalChanges = null,
        IReadOnlyDictionary<Guid, decimal>? unrecordedCompanyChanges = null)
    {
        var violations = new List<string>();
        violations.AddRange(await CheckNoNegativeBalancesAsync(db));
        violations.AddRange(await CheckBuildingOwnershipAsync(db));
        violations.AddRange(await CheckLedgerMatchedAsync(db));
        violations.AddRange(await CheckEveryAccountHasAnOwnerAsync(db));
        violations.AddRange(await CheckOrderReservationsAsync(db));
        if (baseline is not null)
        {
            violations.AddRange(await CheckMoneyConservationAsync(db, baseline, unrecordedCompanyChanges));
            violations.AddRange(await CheckPersonalConservationAsync(db, baseline, unrecordedPersonalChanges));
            violations.AddRange(await CheckGovernmentAccountsUntouchedAsync(db, baseline));
        }

        return violations;
    }

    public static async Task<List<string>> CheckNoNegativeBalancesAsync(AppDbContext db)
    {
        var negative = await db.BankAccounts.AsNoTracking()
            .Where(a => (!a.IsGovernmentAccount || a.CompanyId != null) && a.Balance < 0m)
            .Select(a => new { a.Id, a.Balance, a.CurrencyCode })
            .ToListAsync();
        return negative.Select(a => $"NEGATIVE_BALANCE account={a.Id} balance={a.Balance} {a.CurrencyCode}").ToList();
    }

    /// <summary>Every building has exactly one existing owning company (no orphan / ownerless buildings).</summary>
    public static async Task<List<string>> CheckBuildingOwnershipAsync(AppDbContext db)
    {
        var companyIds = (await db.Companies.AsNoTracking().Select(c => c.Id).ToListAsync()).ToHashSet();
        var buildings = await db.Buildings.AsNoTracking().Select(b => new { b.Id, b.CompanyId }).ToListAsync();
        var violations = buildings
            .Where(b => !companyIds.Contains(b.CompanyId))
            .Select(b => $"ORPHAN_BUILDING building={b.Id} company={b.CompanyId}")
            .ToList();
        // The owning company recorded on the lot must be the building's company, and no building may sit on two lots.
        var buildingOwners = buildings.ToDictionary(b => b.Id, b => b.CompanyId);
        var lots = await db.BuildingLots.AsNoTracking()
            .Where(l => l.BuildingId != null)
            .Select(l => new { l.Id, BuildingId = l.BuildingId!.Value, l.OwnerCompanyId })
            .ToListAsync();
        violations.AddRange(lots
            .Where(l => buildingOwners.TryGetValue(l.BuildingId, out var owner) && l.OwnerCompanyId != owner)
            .Select(l => $"MULTI_OWNER_BUILDING building={l.BuildingId} lot={l.Id} lotOwner={l.OwnerCompanyId} buildingOwner={buildingOwners[l.BuildingId]}"));
        violations.AddRange(lots
            .GroupBy(l => l.BuildingId)
            .Where(g => g.Count() > 1)
            .Select(g => $"MULTI_OWNER_BUILDING building={g.Key} sits on {g.Count()} lots"));
        return violations;
    }

    /// <summary>Every ledger entry that names a bank account points at an existing account of the same company.</summary>
    public static async Task<List<string>> CheckLedgerMatchedAsync(AppDbContext db)
    {
        var accounts = await db.BankAccounts.AsNoTracking()
            .Select(a => new { a.Id, a.CompanyId })
            .ToDictionaryAsync(a => a.Id, a => a.CompanyId);
        var entries = await db.LedgerEntries.AsNoTracking()
            .Where(e => e.BankAccountId != null)
            .Select(e => new { e.Id, e.CompanyId, BankAccountId = e.BankAccountId!.Value })
            .ToListAsync();
        var violations = new List<string>();
        foreach (var entry in entries)
        {
            if (!accounts.TryGetValue(entry.BankAccountId, out var accountCompany))
            {
                violations.Add($"UNMATCHED_LEDGER entry={entry.Id} missing account={entry.BankAccountId}");
            }
            else if (accountCompany.HasValue && accountCompany.Value != entry.CompanyId)
            {
                violations.Add($"UNMATCHED_LEDGER entry={entry.Id} company={entry.CompanyId} account={entry.BankAccountId} accountCompany={accountCompany}");
            }
        }

        return violations;
    }

    /// <summary>Only an open buy order may hold cash, never a negative amount.</summary>
    public static async Task<List<string>> CheckOrderReservationsAsync(AppDbContext db)
        => (await db.LimitOrders.AsNoTracking()
                .Where(o => o.ReservedCashRemaining < 0m
                    || (o.ReservedCashRemaining > 0m
                        && (o.Side != LimitOrderSide.Buy || o.Status == LimitOrderStatus.Filled || o.Status == LimitOrderStatus.Cancelled)))
                .ToListAsync())
            .Select(o => $"ORDER_RESERVATION_STRANDED order={o.Id} side={o.Side} status={o.Status} reserved={o.ReservedCashRemaining}")
            .ToList();

    /// <summary>
    /// Money in an account with no company, player or government owner would escape every conservation check.
    /// </summary>
    public static async Task<List<string>> CheckEveryAccountHasAnOwnerAsync(AppDbContext db)
    {
        var ownerless = await db.BankAccounts.AsNoTracking()
            .Where(a => a.CompanyId == null && a.PlayerId == null && !a.IsGovernmentAccount)
            .Select(a => new { a.Id, a.Balance })
            .ToListAsync();
        return ownerless.Select(a => $"OWNERLESS_ACCOUNT account={a.Id} balance={a.Balance}").ToList();
    }

    /// <summary>
    /// For every player and currency, the change in open-wallet money since <paramref name="baseline"/> equals what the
    /// records explain: personal share sales minus purchases, plus dividends received (all in USD), and gold swaps in their own currency.
    /// Stock limit orders are explained by their trade records and reservations. Founder contributions, personal forex, gold pool liquidity, personal bank
    /// deposits and their interest, and the year-end personal tax leave no record that separates them here, so a run that
    /// performs one of them states the amount it expects in <paramref name="unrecordedChanges"/>.
    /// </summary>
    public static async Task<List<string>> CheckPersonalConservationAsync(
        AppDbContext db,
        EconomySnapshot baseline,
        IReadOnlyDictionary<(Guid PlayerId, string Currency), decimal>? unrecordedChanges = null)
    {
        var trades = (await db.PersonTradeRecords.AsNoTracking()
                .Select(t => new { t.Id, t.PlayerId, t.Direction, t.TotalValue })
                .ToListAsync())
            .Where(t => !baseline.KnownPersonTradeIds.Contains(t.Id));
        var dividends = (await db.DividendPayments.AsNoTracking()
                .Where(d => d.RecipientPlayerId != null)
                .Select(d => new { d.Id, PlayerId = d.RecipientPlayerId!.Value, d.TotalAmount })
                .ToListAsync())
            .Where(d => !baseline.KnownDividendPaymentIds.Contains(d.Id));
        var goldTrades = (await db.GoldAmmTradeRecords.AsNoTracking().ToListAsync())
            .Where(t => !baseline.KnownGoldTradeIds.Contains(t.Id));
        var explained = trades
            .Select(t => (t.PlayerId, Amount: t.Direction switch
            {
                TradeDirection.Sell => t.TotalValue,
                TradeDirection.Buy => -t.TotalValue,
                _ => throw new InvalidOperationException($"Unknown trade direction '{t.Direction}' on trade {t.Id}."),
            }))
            .Concat(dividends.Select(d => (d.PlayerId, Amount: d.TotalAmount)))
            .GroupBy(x => x.PlayerId)
            .ToDictionary(g => (g.Key, PersonalBankAccountService.SettlementCurrencyCode), g => g.Sum(x => x.Amount));
        // A gold swap moves the player's money in the pool's currency: paid in for gold, or received for it.
        foreach (var swap in goldTrades)
        {
            var key = (swap.PlayerId, swap.CurrencyCode);
            explained[key] = explained.GetValueOrDefault(key) + swap.Direction switch
            {
                "FIAT_TO_GOLD" => -swap.InputAmount,
                "GOLD_TO_FIAT" => swap.OutputAmount,
                _ => throw new InvalidOperationException($"Unknown gold swap direction '{swap.Direction}' on trade {swap.Id}."),
            };
        }

        foreach (var (key, amount) in unrecordedChanges ?? new Dictionary<(Guid, string), decimal>())
        {
            explained[key] = explained.GetValueOrDefault(key) + amount;
        }

        var current = await PersonalBalancesAsync(db);
        var violations = new List<string>();
        foreach (var key in current.Keys.Union(baseline.PersonalBalances.Keys).Union(explained.Keys))
        {
            var actual = current.GetValueOrDefault(key) - baseline.PersonalBalances.GetValueOrDefault(key);
            var expected = explained.GetValueOrDefault(key);
            if (actual != expected)
            {
                violations.Add($"PERSONAL_MONEY_NOT_CONSERVED player={key.Item1} currency={key.Item2} balanceDelta={actual} expectedDelta={expected}");
            }
        }

        // The per-currency totals above cannot see an account that was deleted while empty, or money moved between
        // two accounts of one player: no account may vanish, and a player has at most one open wallet account per currency
        // (deposit and closed accounts are held to their own rule below).
        var accounts = await PersonalAccounts(db)
            .Select(a => new { a.Id })
            .ToListAsync();
        violations.AddRange(baseline.PersonalAccountIds.Except(accounts.Select(a => a.Id))
            .Select(id => $"PERSONAL_ACCOUNT_REMOVED account={id}"));
        violations.AddRange((await PersonalAccounts(db)
                .Where(a => a.BankBuildingId == null && a.ClosedAtUtc == null)
                .Select(a => new { PlayerId = a.PlayerId!.Value, a.CurrencyCode })
                .ToListAsync())
            .GroupBy(a => (a.PlayerId, a.CurrencyCode))
            .Where(g => g.Count() > 1)
            .Select(g => $"PERSONAL_ACCOUNT_DUPLICATE player={g.Key.PlayerId} currency={g.Key.CurrencyCode}"));

        // The totals above are open wallets only. Records never move deposit or closed accounts, so each must keep its
        // balance; one that appears or disappears from this group counts from or to zero.
        var parked = await DepositAndClosedBalancesAsync(db);
        violations.AddRange(parked.Keys.Union(baseline.DepositAndClosedBalances.Keys)
            .Where(id => parked.GetValueOrDefault(id) != baseline.DepositAndClosedBalances.GetValueOrDefault(id))
            .Select(id => $"PERSONAL_DEPOSIT_OR_CLOSED_CHANGED account={id} before={baseline.DepositAndClosedBalances.GetValueOrDefault(id)} after={parked.GetValueOrDefault(id)}"));

        return violations;
    }

    /// <summary>
    /// No action in the generator pays or charges a government account, so none may change, appear or disappear.
    /// Company-owned accounts that are also flagged as government (left by an account purge) are covered by the company check.
    /// </summary>
    public static async Task<List<string>> CheckGovernmentAccountsUntouchedAsync(AppDbContext db, EconomySnapshot baseline)
    {
        var current = await GovernmentBalancesAsync(db);
        var before = baseline.GovernmentBalances;
        var violations = new List<string>();
        violations.AddRange(current.Keys.Except(before.Keys)
            .Select(id => $"GOVERNMENT_ACCOUNT_CREATED account={id} balance={current[id]}"));
        violations.AddRange(before.Keys.Except(current.Keys)
            .Select(id => $"GOVERNMENT_ACCOUNT_REMOVED account={id} balanceBefore={before[id]}"));
        violations.AddRange(current.Keys.Intersect(before.Keys)
            .Where(id => current[id] != before[id])
            .Select(id => $"GOVERNMENT_ACCOUNT_CHANGED account={id} before={before[id]} after={current[id]}"));
        return violations;
    }

    /// <summary>
    /// For every company, the change in the total of its bank balances, plus cash reserved by its open buy orders, since <paramref name="baseline"/>
    /// equals the sum of its ledger entries recorded since then: no company gains or loses money
    /// without a visible bank-statement row. Only company-owned accounts are covered: player-owned and government accounts have no ledger and are covered by the two checks above.
    /// </summary>
    /// <param name="unrecordedChanges">
    /// What a run that moves company money without a statement row expects per company: only an account purge does.
    /// </param>
    public static async Task<List<string>> CheckMoneyConservationAsync(
        AppDbContext db, EconomySnapshot baseline, IReadOnlyDictionary<Guid, decimal>? unrecordedChanges = null)
    {
        var current = await CompanyBalancesAsync(db);
        var newEntries = await db.LedgerEntries.AsNoTracking()
            // Reserved cash still counts as the company's (see CompanyBalancesAsync), so its rows move nothing here.
            .Where(e => !baseline.KnownLedgerEntryIds.Contains(e.Id) && e.Category != LedgerCategory.StockOrderReserve)
            .Select(e => new { e.CompanyId, e.Amount })
            .ToListAsync();
        var ledgerDelta = newEntries.GroupBy(e => e.CompanyId).ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));

        var violations = new List<string>();
        foreach (var companyId in current.Keys.Union(baseline.CompanyBalances.Keys).Union(unrecordedChanges?.Keys ?? []))
        {
            var before = baseline.CompanyBalances.GetValueOrDefault(companyId);
            var after = current.GetValueOrDefault(companyId);
            var expected = ledgerDelta.GetValueOrDefault(companyId) + (unrecordedChanges?.GetValueOrDefault(companyId) ?? 0m);
            if (after - before != expected)
            {
                violations.Add($"MONEY_NOT_CONSERVED company={companyId} balanceDelta={after - before} expectedDelta={expected}");
            }
        }

        return violations;
    }
}
