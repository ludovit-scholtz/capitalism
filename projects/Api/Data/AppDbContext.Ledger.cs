using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Api.Data;

public sealed partial class AppDbContext
{
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        var autoDetectChanges = BeginSingleChangeDetection();
        List<WalletEntry> walletRows = [];
        try
        {
            RotateBalanceTokens();
            walletRows = AddWalletEntriesAsync(CancellationToken.None).GetAwaiter().GetResult();
            StampNewBuildingUnitsAsync(CancellationToken.None).GetAwaiter().GetResult();
            if (EnsureLedgerEntryBankAccountIdsAsync(CancellationToken.None).GetAwaiter().GetResult())
            {
                ChangeTracker.DetectChanges();
            }

            var saved = base.SaveChanges(acceptAllChangesOnSuccess);
            _walletNotes.Clear();
            return saved;
        }
        catch
        {
            DiscardWalletEntries(walletRows);
            throw;
        }
        finally
        {
            ChangeTracker.AutoDetectChangesEnabled = autoDetectChanges;
        }
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        => SaveChangesAsync(true, cancellationToken);

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var autoDetectChanges = BeginSingleChangeDetection();
        List<WalletEntry> walletRows = [];
        try
        {
            RotateBalanceTokens();
            walletRows = await AddWalletEntriesAsync(cancellationToken);
            await StampNewBuildingUnitsAsync(cancellationToken);
            if (await EnsureLedgerEntryBankAccountIdsAsync(cancellationToken))
            {
                ChangeTracker.DetectChanges();
            }

            var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            _walletNotes.Clear();
            return saved;
        }
        catch
        {
            DiscardWalletEntries(walletRows);
            throw;
        }
        finally
        {
            ChangeTracker.AutoDetectChangesEnabled = autoDetectChanges;
        }
    }

    /// <summary>
    /// Every <c>ChangeTracker.Entries</c> call and the save itself would each walk all tracked entities (about 0.2 s for the ~78,000 of a
    /// large tick). On a relational provider this detects changes once, then turns automatic detection off for the rest of the save and
    /// returns the previous setting for the caller to restore (#646).
    /// </summary>
    private bool BeginSingleChangeDetection()
    {
        var autoDetectChanges = ChangeTracker.AutoDetectChangesEnabled;
        if (autoDetectChanges && Database.IsRelational())
        {
            ChangeTracker.DetectChanges();
            ChangeTracker.AutoDetectChangesEnabled = false;
        }

        return autoDetectChanges;
    }

    /// <returns>True when the hook changed a ledger row that was already tracked as unchanged or modified, so the save must detect that change.</returns>
    private async Task<bool> EnsureLedgerEntryBankAccountIdsAsync(CancellationToken cancellationToken)
    {
        if (!Database.IsRelational())
        {
            return false;
        }

        var pendingEntries = ChangeTracker
            .Entries<LedgerEntry>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified)
            .ToList();

        if (pendingEntries.Count == 0)
        {
            return false;
        }

        var modifiedExistingRows = pendingEntries.Any(entry => entry.State == EntityState.Modified);

        // First pass: fill from the building's assigned bank account when available,
        // but only if the account is owned by the same company as the ledger entry.
        var unresolved = pendingEntries
            .Where(entry => !entry.Entity.BankAccountId.HasValue)
            .ToList();

        if (unresolved.Count > 0)
        {
            var buildingIds = unresolved
                .Select(entry => entry.Entity.BuildingId)
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .Distinct()
                .ToList();

            if (buildingIds.Count > 0)
            {
                // Load buildings with their bank account info to validate ownership.
                var buildingAccountLookup = await Buildings
                    .AsNoTracking()
                    .Where(building => buildingIds.Contains(building.Id) && building.BankAccountId.HasValue)
                    .Select(building => new { building.Id, building.CompanyId, building.BankAccountId })
                    .ToListAsync(cancellationToken);

                // Load the accounts to verify they belong to the correct company.
                var accountIds = buildingAccountLookup
                    .Select(b => b.BankAccountId!.Value)
                    .Distinct()
                    .ToList();

                var accountCompanyOwnership = await BankAccounts
                    .AsNoTracking()
                    .Where(account => accountIds.Contains(account.Id))
                    .Select(account => new { account.Id, account.CompanyId })
                    .ToDictionaryAsync(item => item.Id, item => item.CompanyId, cancellationToken);

                foreach (var entry in unresolved)
                {
                    var buildingId = entry.Entity.BuildingId;
                    if (!buildingId.HasValue)
                        continue;

                    var buildingMatch = buildingAccountLookup.FirstOrDefault(b => b.Id == buildingId.Value);
                    if (buildingMatch is null)
                        continue;

                    var accountId = buildingMatch.BankAccountId!.Value;
                    // Only assign the building's account if it belongs to the building's company.
                    if (accountCompanyOwnership.TryGetValue(accountId, out var accountCompanyId)
                        && accountCompanyId == buildingMatch.CompanyId
                        && buildingMatch.CompanyId == entry.Entity.CompanyId)
                    {
                        entry.Entity.BankAccountId = accountId;
                    }
                }
            }
        }

        // Second pass: for company-level entries without building context, bind to a preferred active company account.
        unresolved = pendingEntries
            .Where(entry => !entry.Entity.BankAccountId.HasValue)
            .ToList();

        if (unresolved.Count > 0)
        {
            var companyIds = unresolved
                .Select(entry => entry.Entity.CompanyId)
                .Distinct()
                .ToList();

            var preferredAccountsByCompany = await BankAccounts
                .Where(account => account.ClosedAtUtc == null
                    && account.CompanyId.HasValue
                    && companyIds.Contains(account.CompanyId.Value))
                .OrderBy(account => account.IsBaseCapitalDeposit)
                .ThenBy(account => account.BankBuildingId != null && (account.DepositedAtTick != null || account.IsBaseCapitalDeposit))
                .ThenBy(account => account.CreatedAtUtc)
                .Select(account => new { account.Id, CompanyId = account.CompanyId!.Value })
                .ToListAsync(cancellationToken);

            var preferredLookup = preferredAccountsByCompany
                .GroupBy(account => account.CompanyId)
                .ToDictionary(group => group.Key, group => group.First().Id);

            foreach (var entry in unresolved)
            {
                if (preferredLookup.TryGetValue(entry.Entity.CompanyId, out var accountId))
                {
                    entry.Entity.BankAccountId = accountId;
                    continue;
                }

                // Absolute fallback: provision an EUR company account when no active account exists.
                var fallbackAccount = await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(
                    this,
                    entry.Entity.CompanyId,
                    "EUR",
                    cancellationToken);

                entry.Entity.BankAccountId = fallbackAccount.Id;
            }
        }

        // Validate that explicit assignment always belongs to the same company as the ledger row.
        var assignedAccountIds = pendingEntries
            .Select(entry => entry.Entity.BankAccountId)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        if (assignedAccountIds.Count == 0)
        {
            return modifiedExistingRows;
        }

        var accountCompanyLookup = await BankAccounts
            .Where(account => assignedAccountIds.Contains(account.Id))
            .Select(account => new { account.Id, account.CompanyId })
            .ToDictionaryAsync(item => item.Id, item => item.CompanyId, cancellationToken);

        var trackedBankAccounts = ChangeTracker
            .Entries<BankAccount>()
            .Select(entry => entry.Entity)
            .Where(account => assignedAccountIds.Contains(account.Id));

        foreach (var trackedAccount in trackedBankAccounts)
        {
            accountCompanyLookup[trackedAccount.Id] = trackedAccount.CompanyId;
        }

        foreach (var entry in pendingEntries)
        {
            if (!entry.Entity.BankAccountId.HasValue)
            {
                throw new InvalidOperationException($"LedgerEntry {entry.Entity.Id} is missing BankAccountId.");
            }

            if (!accountCompanyLookup.TryGetValue(entry.Entity.BankAccountId.Value, out var accountCompanyId)
                || accountCompanyId != entry.Entity.CompanyId)
            {
                throw new InvalidOperationException(
                    $"LedgerEntry {entry.Entity.Id} has BankAccountId {entry.Entity.BankAccountId} not owned by CompanyId {entry.Entity.CompanyId}.");
            }
        }

        return modifiedExistingRows;
    }
}
