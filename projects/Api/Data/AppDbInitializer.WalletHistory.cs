using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public sealed partial class AppDbInitializer
{
    /// <summary>
    /// What the wallet paid for a company, read off its founder row: nothing for the first-company grant, the stated
    /// dollars where the row states them (a restart can pay less), and the full starter contribution otherwise.
    /// </summary>
    private static decimal PaidByWallet(string description)
    {
        if (description == Api.Types.Mutation.FirstCompanyGrantDescription)
        {
            return 0m;
        }

        var stated = FounderDollarsPattern().Match(description);
        return stated.Success
            ? decimal.Parse(string.Concat(stated.Groups[1].Value.Where(char.IsDigit)), System.Globalization.CultureInfo.InvariantCulture)
            : 200_000m;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^Founder contribution: ([\d.,\s]+) USD")]
    private static partial System.Text.RegularExpressions.Regex FounderDollarsPattern();

    /// <summary>
    /// Gives a wallet from before movements were recorded the history its statement used to be assembled from: the
    /// starter funding, founder contributions and dividends. Runs before anything at startup moves money, and only for a
    /// wallet without a row, so it happens once: every wallet opened since has a row from its first save.
    /// </summary>
    internal static async Task BackfillWalletHistoryAsync(AppDbContext db)
    {
        var wallets = await db.BankAccounts
            .AsNoTracking()
            .Where(account => account.PlayerId != null && account.CompanyId == null && account.BankBuildingId == null
                && account.CurrencyCode == PersonalBankAccountService.SettlementCurrencyCode
                && !db.WalletEntries.Any(entry => entry.BankAccountId == account.Id))
            .ToListAsync();
        if (wallets.Count == 0)
        {
            return;
        }

        var founders = (await db.LedgerEntries
                .AsNoTracking()
                .Where(entry => entry.Category == LedgerCategory.FounderContribution)
                .Select(entry => new { entry.Company.PlayerId, entry.Description, entry.RecordedAtTick, entry.RecordedAtUtc })
                .ToListAsync())
            .ToLookup(entry => entry.PlayerId);
        var dividends = (await db.DividendPayments
                .AsNoTracking()
                .Where(payment => payment.RecipientPlayerId != null)
                .ToListAsync())
            .ToLookup(payment => payment.RecipientPlayerId!.Value);

        foreach (var wallet in wallets)
        {
            var playerId = wallet.PlayerId!.Value;
            db.WalletEntries.Add(Row(wallet.Id, WalletMovement.StarterFunding, 200_000m, 0, wallet.CreatedAtUtc, opening: true));
            db.WalletEntries.AddRange(founders[playerId]
                .Select(founder => (Founder: founder, Paid: PaidByWallet(founder.Description)))
                .Where(entry => entry.Paid > 0m)
                .Select(entry => Row(
                    wallet.Id,
                    string.IsNullOrWhiteSpace(entry.Founder.Description)
                        ? WalletMovement.FounderContribution
                        : WalletMovement.FounderContribution with { Description = entry.Founder.Description },
                    -entry.Paid, entry.Founder.RecordedAtTick, entry.Founder.RecordedAtUtc)));
            db.WalletEntries.AddRange(dividends[playerId].Select(payment => Row(
                wallet.Id,
                new WalletMovement(LedgerCategory.Dividend, string.IsNullOrWhiteSpace(payment.Description) ? "Dividend payout" : payment.Description),
                decimal.Round(payment.TotalAmount, 2, MidpointRounding.AwayFromZero), payment.RecordedAtTick, payment.RecordedAtUtc)));
        }

        await db.SaveChangesAsync();

        static WalletEntry Row(Guid accountId, WalletMovement movement, decimal amount, long tick, DateTime atUtc, bool opening = false)
            => new()
            {
                Id = Guid.NewGuid(),
                BankAccountId = accountId,
                Category = movement.Category,
                Description = movement.Description.Length <= 300 ? movement.Description : movement.Description[..300],
                Amount = amount,
                IsOpening = opening,
                RecordedAtTick = tick,
                RecordedAtUtc = atUtc,
            };
    }
}
