using Api.Data;
using Api.Data.Entities;
using Api.Utilities;

namespace Api.Types;

public sealed partial class Mutation
{
    private const decimal FirstCompanyGrantEur = 1_000_000m;

    /// <summary>
    /// The EUR a company founded by createCompany starts with. A player's first ever company gets the starter grant. One
    /// who was funded before and has no company left is not given money again: they put in what their wallet can spend, up
    /// to the founder contribution. A small wallet founds a small company, so nobody is left unable to start again.
    /// </summary>
    private static async Task<(decimal Eur, string Description)> CompanyStartingCapitalAsync(AppDbContext db, Player player, CancellationToken ct)
    {
        if (player.OnboardingCompletedAtUtc is null && player.OnboardingCompanyId is null && player.OnboardingCurrentStep is null)
        {
            return (FirstCompanyGrantEur, "Initial founder company funding");
        }

        var rate = await Query.ComputeForexRateAsync(db, "USD", "EUR");
        var wallet = await PersonalBankAccountService.EnsureTrackedAccountAsync(db, player.Id, "USD", ct);
        var contribution = Math.Clamp(wallet.Balance - player.PersonalTaxReserve, 0m, StarterFounderContribution);
        wallet.Balance -= contribution;
        wallet.ConcurrencyToken = Guid.NewGuid();
        var eur = Math.Round(contribution * rate, 2);
        return (eur, $"Founder contribution: {contribution:N0} USD → {eur:N0} EUR (FX {rate:F4})");
    }
}
