using Api.Data;
using Api.Data.Entities;
using Api.Utilities;

namespace Api.Types;

public sealed partial class Mutation
{
    private const decimal FirstCompanyGrantEur = 1_000_000m;

    /// <summary>The least, in USD, a company is founded again with.</summary>
    private const decimal MinimumRestartCapital = 50_000m;

    internal const string FirstCompanyGrantDescription = "Initial founder company funding";

    /// <summary>
    /// The EUR a company founded by createCompany starts with. A player's first ever company gets the starter grant. One
    /// who was funded before and has no company left puts in what their wallet can spend, up to the founder contribution.
    /// A company that started empty could be neither funded nor replaced, so once per account a smaller wallet is topped up
    /// to a minimum; after that the minimum has to come from the wallet.
    /// </summary>
    private static async Task<(decimal Eur, string Description)> CompanyStartingCapitalAsync(AppDbContext db, Player player, CancellationToken ct)
    {
        if (player.OnboardingCompletedAtUtc is null && player.OnboardingCompanyId is null && player.OnboardingCurrentStep is null)
        {
            return (FirstCompanyGrantEur, FirstCompanyGrantDescription);
        }

        var rate = await Query.ComputeForexRateAsync(db, "USD", "EUR");
        var wallet = await PersonalBankAccountService.EnsureTrackedAccountAsync(db, player.Id, "USD", ct);
        var own = Math.Clamp(wallet.Balance - player.PersonalTaxReserve, 0m, StarterFounderContribution);
        var relief = Math.Max(0m, MinimumRestartCapital - own);
        if (relief > 0m && player.RestartReliefUsedAtUtc is not null)
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage($"Founding a company again takes at least ${MinimumRestartCapital:N0} USD from your personal account.")
                    .SetCode("INSUFFICIENT_PERSONAL_FUNDS")
                    .Build());
        }

        if (relief > 0m)
        {
            player.RestartReliefUsedAtUtc = DateTime.UtcNow;
        }

        wallet.Balance -= own;
        db.NoteWalletMovement(wallet, WalletMovement.FounderContribution, -own);
        wallet.ConcurrencyToken = Guid.NewGuid();
        var eur = Math.Round((own + relief) * rate, 2);
        var topUp = relief > 0m ? $" and {relief:N0} USD restart top-up" : string.Empty;
        return (eur, $"Founder contribution: {own:N0} USD{topUp} → {eur:N0} EUR (FX {rate:F4})");
    }
}
