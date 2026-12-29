using Api.Data;
using Api.Data.Entities;
using Api.Utilities;

namespace Api.Types;

public sealed partial class Mutation
{
    private const decimal FirstCompanyGrantEur = 1_000_000m;

    /// <summary>
    /// The EUR a company founded by createCompany starts with. A player's first ever company gets the starter grant. One
    /// who has lost every company since is not given money again: they put in the founder contribution from their wallet.
    /// </summary>
    private static async Task<(decimal Eur, string Description)> CompanyStartingCapitalAsync(AppDbContext db, Player player, CancellationToken ct)
    {
        if (player.OnboardingCompletedAtUtc is null)
        {
            return (FirstCompanyGrantEur, "Initial founder company funding");
        }

        var wallet = await PersonalBankAccountService.EnsureTrackedAccountAsync(db, player.Id, "USD", ct);
        if (wallet.Balance - player.PersonalTaxReserve < StarterFounderContribution)
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage($"Founding a company again takes ${StarterFounderContribution:N0} USD from your personal account.")
                    .SetCode("INSUFFICIENT_PERSONAL_FUNDS")
                    .Build());
        }

        wallet.Balance -= StarterFounderContribution;
        wallet.ConcurrencyToken = Guid.NewGuid();
        var rate = await Query.ComputeForexRateAsync(db, "USD", "EUR");
        var eur = Math.Round(StarterFounderContribution * rate, 2);
        return (eur, $"Founder contribution: {StarterFounderContribution:N0} USD → {eur:N0} EUR (FX {rate:F4})");
    }
}
