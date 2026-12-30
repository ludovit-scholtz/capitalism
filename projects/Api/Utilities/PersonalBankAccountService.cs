using System.Security.Cryptography;
using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>
/// The player's wallets: the one personal account per currency that is not a deposit at a bank.
/// </summary>
public static class PersonalBankAccountService
{
    public const string SettlementCurrencyCode = "USD";

    private static bool UsePostgresCompatPath(AppDbContext db)
        => db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

    public static async Task<BankAccount?> GetTrackedAccountAsync(
        AppDbContext db,
        Guid playerId,
        string currencyCode,
        CancellationToken cancellationToken = default)
    {
        var normalizedCurrencyCode = currencyCode.ToUpperInvariant();

        var tracked = db.BankAccounts.Local.FirstOrDefault(
            account => account.PlayerId == playerId
                && account.BankBuildingId == null
                && string.Equals(account.CurrencyCode, normalizedCurrencyCode, StringComparison.OrdinalIgnoreCase));

        if (tracked is not null)
        {
            return tracked;
        }

        if (UsePostgresCompatPath(db))
        {
            var accountsInCurrency = await db.BankAccounts
                .AsNoTracking()
                .Where(account => account.PlayerId.HasValue
                    && account.BankBuildingId == null
                    && account.CurrencyCode != null
                    && account.CurrencyCode.ToUpper() == normalizedCurrencyCode)
                .OrderBy(account => account.CreatedAtUtc)
                .ToListAsync(cancellationToken);

            // Callers change the balance, so hand out the tracked row: a change to the copy above would not be saved.
            var found = accountsInCurrency.FirstOrDefault(account => account.PlayerId == playerId);
            return found is null
                ? null
                : await db.BankAccounts.FirstOrDefaultAsync(account => account.Id == found.Id, cancellationToken);
        }

        return await db.BankAccounts
            .FirstOrDefaultAsync(
                account => account.PlayerId == playerId
                    && account.BankBuildingId == null
                    && account.CurrencyCode == normalizedCurrencyCode,
                cancellationToken);
    }

    public static Task<BankAccount> EnsureTrackedAccountAsync(
        AppDbContext db,
        Guid playerId,
        string currencyCode,
        CancellationToken cancellationToken = default)
        => EnsureTrackedAccountAsync(db, playerId, currencyCode, 0m, cancellationToken);

    public static async Task<BankAccount> EnsureTrackedAccountAsync(
        AppDbContext db,
        Guid playerId,
        string currencyCode,
        decimal openingBalance,
        CancellationToken cancellationToken = default)
    {
        var normalizedCurrencyCode = currencyCode.ToUpperInvariant();
        var existingAccount = await GetTrackedAccountAsync(db, playerId, normalizedCurrencyCode, cancellationToken);

        if (existingAccount is not null)
        {
            return existingAccount;
        }

        var account = new BankAccount
        {
            Id = Guid.NewGuid(),
            AccountNumber = GenerateRandomAccountNumber(),
            CurrencyCode = normalizedCurrencyCode,
            Balance = openingBalance,
            PlayerId = playerId,
            IsGovernmentAccount = false,
            CreatedAtUtc = DateTime.UtcNow,
        };

        db.BankAccounts.Add(account);
        return account;
    }

    public static async Task<decimal> GetTrackedBalanceAsync(
        AppDbContext db,
        Guid playerId,
        string currencyCode,
        CancellationToken cancellationToken = default)
    {
        var normalizedCurrencyCode = currencyCode.ToUpperInvariant();

        if (UsePostgresCompatPath(db))
        {
            // A balance read must not start tracking the row; one already tracked may hold unsaved changes.
            var held = db.BankAccounts.Local.FirstOrDefault(
                account => account.PlayerId == playerId && account.BankBuildingId == null
                    && string.Equals(account.CurrencyCode, normalizedCurrencyCode, StringComparison.OrdinalIgnoreCase));
            if (held is not null)
            {
                return held.Balance;
            }

            var wallets = await db.BankAccounts
                .AsNoTracking()
                .Where(account => account.PlayerId == playerId && account.BankBuildingId == null)
                .ToListAsync(cancellationToken);
            return wallets.FirstOrDefault(
                account => string.Equals(account.CurrencyCode, normalizedCurrencyCode, StringComparison.OrdinalIgnoreCase))?.Balance ?? 0m;
        }

        return await db.BankAccounts
            .AsNoTracking()
            .Where(account => account.PlayerId == playerId && account.BankBuildingId == null
                && account.CurrencyCode == normalizedCurrencyCode)
            .Select(account => (decimal?)account.Balance)
            .FirstOrDefaultAsync(cancellationToken) ?? 0m;
    }

    public static async Task<decimal> DebitTrackedBalanceAsync(
        AppDbContext db,
        Guid playerId,
        string currencyCode,
        decimal amount,
        CancellationToken cancellationToken = default,
        WalletMovement? movement = null)
    {
        var account = await EnsureTrackedAccountAsync(db, playerId, currencyCode, cancellationToken);
        account.Balance -= amount;
        db.NoteWalletMovement(account.Id, movement ?? WalletMovement.Other, -amount);
        return account.Balance;
    }

    public static async Task<decimal> CreditTrackedBalanceAsync(
        AppDbContext db,
        Guid playerId,
        string currencyCode,
        decimal amount,
        CancellationToken cancellationToken = default,
        WalletMovement? movement = null)
    {
        var account = await EnsureTrackedAccountAsync(db, playerId, currencyCode, cancellationToken);
        account.Balance += amount;
        db.NoteWalletMovement(account.Id, movement ?? WalletMovement.Other, amount);
        return account.Balance;
    }

    public static Task<BankAccount> EnsureTrackedSettlementAccountAsync(
        AppDbContext db,
        Player player,
        CancellationToken cancellationToken = default)
        => EnsureTrackedSettlementAccountAsync(db, player, 0m, cancellationToken);

    public static Task<BankAccount> EnsureTrackedSettlementAccountAsync(
        AppDbContext db,
        Player player,
        decimal openingBalance,
        CancellationToken cancellationToken = default)
        => EnsureTrackedAccountAsync(db, player.Id, SettlementCurrencyCode, openingBalance, cancellationToken);

    public static async Task<decimal> GetGrossCashAsync(
        AppDbContext db,
        Guid playerId,
        CancellationToken cancellationToken = default)
        => await GetTrackedBalanceAsync(db, playerId, SettlementCurrencyCode, cancellationToken);

    public static async Task<decimal> GetGrossCashAsync(
        AppDbContext db,
        Player player,
        CancellationToken cancellationToken = default)
    {
        if (UsePostgresCompatPath(db))
        {
            return await GetTrackedBalanceAsync(db, player.Id, SettlementCurrencyCode, cancellationToken);
        }

        var settlementAccount = await db.BankAccounts
            .FirstOrDefaultAsync(
                account => account.PlayerId == player.Id && account.BankBuildingId == null
                    && account.CurrencyCode == SettlementCurrencyCode,
                cancellationToken);

        return settlementAccount?.Balance ?? 0m;
    }

    public static decimal GetGrossCash(Player player, IReadOnlyDictionary<Guid, decimal> settlementBalancesByPlayerId)
        => settlementBalancesByPlayerId.TryGetValue(player.Id, out var balance) ? balance : 0m;

    /// <summary>
    /// What may be spent from <paramref name="account"/>: the balance, less the player's stock-sale tax reserve when the
    /// account is their personal settlement account. The reserve is collected at year end.
    /// </summary>
    public static decimal GetSpendableBalance(Player player, BankAccount account)
        => account.PlayerId == player.Id && account.CompanyId is null && account.BankBuildingId is null
            && string.Equals(account.CurrencyCode, SettlementCurrencyCode, StringComparison.OrdinalIgnoreCase)
            ? Math.Max(0m, account.Balance - player.PersonalTaxReserve)
            : account.Balance;

    public static async Task<decimal> GetAvailableCashAsync(
        AppDbContext db,
        Player player,
        CancellationToken cancellationToken = default)
        => await GetGrossCashAsync(db, player, cancellationToken) - player.PersonalTaxReserve;

    public static async Task<decimal> DebitTrackedGrossCashAsync(
        AppDbContext db,
        Player player,
        decimal amount,
        CancellationToken cancellationToken = default,
        WalletMovement? movement = null)
    {
        var settlementAccount = await EnsureTrackedSettlementAccountAsync(db, player, cancellationToken);
        settlementAccount.Balance -= amount;
        db.NoteWalletMovement(settlementAccount.Id, movement ?? WalletMovement.Other, -amount);
        return settlementAccount.Balance;
    }

    public static async Task<decimal> CreditTrackedGrossCashAsync(
        AppDbContext db,
        Player player,
        decimal amount,
        CancellationToken cancellationToken = default,
        WalletMovement? movement = null)
    {
        var settlementAccount = await EnsureTrackedSettlementAccountAsync(db, player, cancellationToken);
        settlementAccount.Balance += amount;
        db.NoteWalletMovement(settlementAccount.Id, movement ?? WalletMovement.Other, amount);
        return settlementAccount.Balance;
    }

    public static async Task<decimal> SetTrackedGrossCashAsync(
        AppDbContext db,
        Player player,
        decimal amount,
        CancellationToken cancellationToken = default)
    {
        var settlementAccount = await EnsureTrackedSettlementAccountAsync(db, player, cancellationToken);
        settlementAccount.Balance = amount;
        return settlementAccount.Balance;
    }

    public static async Task<Dictionary<Guid, decimal>> GetSettlementBalancesByPlayerIdAsync(
        AppDbContext db,
        IEnumerable<Guid> playerIds,
        CancellationToken cancellationToken = default)
    {
        var distinctPlayerIds = playerIds.Distinct().ToList();
        if (distinctPlayerIds.Count == 0)
        {
            return [];
        }

        var balances = distinctPlayerIds.ToDictionary(playerId => playerId, _ => 0m);

        if (UsePostgresCompatPath(db))
        {
            var playerIdsByText = distinctPlayerIds
                .ToDictionary(playerId => playerId.ToString("D"), playerId => playerId, StringComparer.OrdinalIgnoreCase);

            var trackedSettlementAccounts = await db.BankAccounts
                .AsNoTracking()
                .Where(account => account.PlayerId.HasValue && account.BankBuildingId == null
                    && account.CurrencyCode == SettlementCurrencyCode)
                .Select(account => new { PlayerId = account.PlayerId!.Value, account.Balance })
                .ToListAsync(cancellationToken);

            foreach (var account in trackedSettlementAccounts)
            {
                var playerIdText = account.PlayerId.ToString("D");
                if (playerIdsByText.TryGetValue(playerIdText, out var playerId))
                {
                    balances[playerId] = account.Balance;
                }
            }

            return balances;
        }

        var settlementAccounts = await db.BankAccounts
            .AsNoTracking()
            .Where(account => account.PlayerId.HasValue
                && distinctPlayerIds.Contains(account.PlayerId.Value)
                && account.BankBuildingId == null
                && account.CurrencyCode == SettlementCurrencyCode)
            .Select(account => new { PlayerId = account.PlayerId!.Value, account.Balance })
            .ToListAsync(cancellationToken);

        foreach (var account in settlementAccounts)
        {
            balances[account.PlayerId] = account.Balance;
        }

        return balances;
    }

    private static string GenerateRandomAccountNumber()
    {
        var bytes = RandomNumberGenerator.GetBytes(8);
        var value = BitConverter.ToUInt64(bytes, 0);
        return (value % 10_000_000_000_000_000UL).ToString("D16");
    }
}