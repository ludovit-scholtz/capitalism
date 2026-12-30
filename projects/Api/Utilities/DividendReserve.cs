using Api.Data;
using Api.Data.Entities;
using Api.Types;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>The money set aside for a dividend while shareholders vote on it.</summary>
public static class DividendReserve
{
    /// <summary>
    /// A proposal that pays nothing returns to each account what was reserved from it. The proposal's company and its
    /// bank accounts must be loaded.
    /// </summary>
    public static async Task ReleaseAsync(
        AppDbContext db,
        DividendProposal proposal,
        IReadOnlyDictionary<string, decimal> rates,
        long currentTick,
        string reason)
    {
        var reserved = await db.LedgerEntries
            .AsNoTracking()
            .Where(entry => entry.CompanyId == proposal.CompanyId
                && entry.Category == LedgerCategory.Dividend
                && entry.RecordedAtTick == proposal.ProposedAtTick
                && entry.Amount < 0m
                // Not the year-end payout, which can be filed at the same tick.
                && entry.Description.StartsWith(Mutation.DividendReserveDescription))
            .ToListAsync();
        var accounts = proposal.Company.BankAccounts.ToDictionary(account => account.Id);

        var releases = new List<(Guid? AccountId, decimal Amount)>();
        var closedUsd = 0m;
        foreach (var row in reserved)
        {
            if (row.BankAccountId is not { } accountId || !accounts.TryGetValue(accountId, out var account))
            {
                continue;
            }

            if (account.ClosedAtUtc is not null)
            {
                closedUsd += CompanyMoney.ToUsd(-row.Amount, account.CurrencyCode, rates);
                continue;
            }

            account.Balance -= row.Amount;
            account.ConcurrencyToken = Guid.NewGuid();
            releases.Add((account.Id, -row.Amount));
        }

        if (closedUsd > 0m)
        {
            // With no account left to pay into, one is opened: a reserve is always released.
            if (!proposal.Company.BankAccounts.Any(account => account.ClosedAtUtc is null && !account.IsCustomerDeposit))
            {
                await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(
                    db, proposal.CompanyId, CompanyMoney.Usd);
            }

            if (CompanyMoney.CreditUsd(proposal.Company.BankAccounts, closedUsd, rates) is { } moved)
            {
                releases.Add((moved.Account.Id, moved.Amount));
            }
        }

        // A vote opened before reserves were converted took the figure as it stood, so it comes back that way.
        if (reserved.Count == 0)
        {
            if (!CompanyBankingService.TryCredit(proposal.Company.BankAccounts, proposal.TotalPayout, null, out var releasedTo))
            {
                await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(db, proposal.CompanyId, CompanyMoney.Usd);
                CompanyBankingService.TryCredit(proposal.Company.BankAccounts, proposal.TotalPayout, null, out releasedTo);
            }

            if (releasedTo is not null)
            {
                releases.Add((releasedTo.Id, proposal.TotalPayout));
            }
        }

        foreach (var (accountId, amount) in releases)
        {
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = proposal.CompanyId,
                BankAccountId = accountId,
                Category = LedgerCategory.Dividend,
                Description = $"Released dividend reserve for {reason} ({proposal.DividendPerShare:0.####} per share).",
                Amount = amount,
                RecordedAtTick = currentTick,
                RecordedAtUtc = DateTime.UtcNow,
            });
        }
    }
}
