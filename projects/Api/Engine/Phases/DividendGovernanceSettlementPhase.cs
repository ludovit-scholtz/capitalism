using System.Globalization;
using Api.Data.Entities;
using Api.Types;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Engine.Phases;

public sealed class DividendGovernanceSettlementPhase : ITickPhase
{
    public string Name => "DividendGovernanceSettlement";
    public int Order => 1005;

    public async Task ProcessAsync(TickContext context)
    {
        var currentTick = context.CurrentTick;
        var proposals = await context.Db.DividendProposals
            .Include(proposal => proposal.Company)
                .ThenInclude(company => company.BankAccounts)
            .Where(proposal =>
                proposal.Status == DividendProposalStatus.Voting
                && proposal.VotingCloseTick <= currentTick)
            .OrderBy(proposal => proposal.VotingCloseTick)
            .ToListAsync();

        if (proposals.Count == 0)
        {
            return;
        }

        var proposalIds = proposals.Select(proposal => proposal.Id).ToList();
        var votes = await context.Db.DividendVotes
            .Where(vote => proposalIds.Contains(vote.ProposalId))
            .ToListAsync();
        var companyIds = proposals.Select(proposal => proposal.CompanyId).Distinct().ToList();
        var shareholdings = await context.Db.Shareholdings
            .Where(holding => companyIds.Contains(holding.CompanyId) && holding.ShareCount > 0m)
            .ToListAsync();
        var ownerCompanyIds = shareholdings
            .Where(holding => holding.OwnerCompanyId.HasValue)
            .Select(holding => holding.OwnerCompanyId!.Value)
            .Distinct()
            .ToList();
        var ownerCompaniesById = ownerCompanyIds.Count == 0
            ? new Dictionary<Guid, Company>()
            : await context.Db.Companies
                .Include(company => company.BankAccounts)
                .Where(company => ownerCompanyIds.Contains(company.Id))
                .ToDictionaryAsync(company => company.Id);
        var playersById = await context.Db.Players
            .ToDictionaryAsync(player => player.Id);

        var rates = await CompanyMoney.LoadRatesAsync(context.Db);

        foreach (var proposal in proposals)
        {
            var proposalVotes = votes.Where(vote => vote.ProposalId == proposal.Id).ToList();
            var forVotes = proposalVotes
                .Where(vote => vote.VoteChoice == DividendVoteChoice.For)
                .Sum(vote => vote.SharesVoted);
            var againstVotes = proposalVotes
                .Where(vote => vote.VoteChoice == DividendVoteChoice.Against)
                .Sum(vote => vote.SharesVoted);

            if (proposal.TotalPayout <= 0m)
            {
                await SettleDividendPolicyProposalAsync(context, proposal, forVotes, againstVotes, currentTick);
                continue;
            }

            var passed = forVotes > againstVotes;
            proposal.SettledAtTick = currentTick;
            proposal.SettledAtUtc = DateTime.UtcNow;

            if (passed)
            {
                await SettleApprovedProposalAsync(context, proposal, shareholdings, ownerCompaniesById, playersById, rates, currentTick);
            }
            else
            {
                proposal.Status = DividendProposalStatus.Rejected;
                await ReleaseReserveAsync(context, proposal, rates, currentTick);
                await NotifyShareholdersAsync(
                    context,
                    proposal.CompanyId,
                    currentTick,
                    new NotificationText(
                        "dividendRejected",
                        "Dividend proposal rejected",
                        $"{proposal.Company.Name} dividend proposal was rejected by shareholder vote.",
                        new { company = proposal.Company.Name }),
                    PlayerNotificationType.DividendProposalSettled);
            }
        }
    }

    /// <summary>A rejected proposal returns to each account what was reserved from it.</summary>
    private static async Task ReleaseReserveAsync(
        TickContext context,
        DividendProposal proposal,
        IReadOnlyDictionary<string, decimal> rates,
        long currentTick)
    {
        var reserved = await context.Db.LedgerEntries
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
                    context.Db, proposal.CompanyId, CompanyMoney.Usd);
            }

            if (CompanyMoney.CreditUsd(proposal.Company.BankAccounts, closedUsd, rates) is { } moved)
            {
                releases.Add((moved.Account.Id, moved.Amount));
            }
        }

        // A vote opened before reserves were converted took the figure as it stood, so it comes back that way.
        if (reserved.Count == 0)
        {
            CompanyBankingService.TryCredit(proposal.Company.BankAccounts, proposal.TotalPayout, null, out var releasedTo);
            releases.Add((releasedTo?.Id, proposal.TotalPayout));
        }

        foreach (var (accountId, amount) in releases)
        {
            context.Db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = proposal.CompanyId,
                BankAccountId = accountId,
                Category = LedgerCategory.Dividend,
                Description = $"Released dividend reserve for rejected vote ({proposal.DividendPerShare:0.####} per share).",
                Amount = amount,
                RecordedAtTick = currentTick,
                RecordedAtUtc = DateTime.UtcNow,
            });
        }
    }

    private static async Task SettleDividendPolicyProposalAsync(
        TickContext context,
        DividendProposal proposal,
        decimal forVotes,
        decimal againstVotes,
        long currentTick)
    {
        var threshold = proposal.Company.TotalSharesIssued / 2m;
        proposal.SettledAtTick = currentTick;
        proposal.SettledAtUtc = DateTime.UtcNow;

        if (forVotes > threshold)
        {
            proposal.Company.DividendPayoutRatio = decimal.Round(
                Math.Clamp(proposal.DividendPerShare, 0m, 1m),
                4,
                MidpointRounding.AwayFromZero);
            proposal.Status = DividendProposalStatus.Settled;
            await NotifyShareholdersAsync(
                context,
                proposal.CompanyId,
                currentTick,
                new NotificationText(
                    "dividendPolicyApproved",
                    "Dividend policy approved",
                    $"{proposal.Company.Name} dividend policy was updated to {(proposal.Company.DividendPayoutRatio * 100m):0.##}%.",
                    new { company = proposal.Company.Name, percent = decimal.Round(proposal.Company.DividendPayoutRatio * 100m, 2) }),
                PlayerNotificationType.DividendProposalSettled);
            return;
        }

        proposal.Status = againstVotes > threshold
            ? DividendProposalStatus.Rejected
            // "Cancelled" means vote window expired without majority approval or rejection.
            : DividendProposalStatus.Cancelled;
        await NotifyShareholdersAsync(
            context,
            proposal.CompanyId,
            currentTick,
            new NotificationText(
                "dividendPolicyExpired",
                "Dividend policy vote closed",
                $"{proposal.Company.Name} dividend policy proposal expired without majority approval.",
                new { company = proposal.Company.Name }),
            PlayerNotificationType.DividendProposalSettled);
    }

    private static async Task SettleApprovedProposalAsync(
        TickContext context,
        DividendProposal proposal,
        IReadOnlyCollection<Shareholding> allShareholdings,
        IReadOnlyDictionary<Guid, Company> ownerCompaniesById,
        IReadOnlyDictionary<Guid, Player> playersById,
        IReadOnlyDictionary<string, decimal> rates,
        long currentTick)
    {
        proposal.Status = DividendProposalStatus.Settled;

        var reservedInUsd = await context.Db.LedgerEntries.AnyAsync(entry => entry.CompanyId == proposal.CompanyId
            && entry.Category == LedgerCategory.Dividend
            && entry.RecordedAtTick == proposal.ProposedAtTick
            && entry.Description.StartsWith(Mutation.DividendReserveDescription));

        var holdings = allShareholdings
            .Where(holding => holding.CompanyId == proposal.CompanyId && holding.ShareCount > 0m)
            .ToList();
        foreach (var holding in holdings)
        {
            var payout = decimal.Round(holding.ShareCount * proposal.DividendPerShare, 4, MidpointRounding.ToZero);
            if (payout <= 0m)
            {
                continue;
            }

            if (holding.OwnerPlayerId is Guid playerId && playersById.TryGetValue(playerId, out var player))
            {
                await PersonalBankAccountService.CreditTrackedGrossCashAsync(context.Db, player, payout);
                context.Db.DividendPayments.Add(new DividendPayment
                {
                    Id = Guid.NewGuid(),
                    CompanyId = proposal.CompanyId,
                    RecipientPlayerId = playerId,
                    ShareCount = holding.ShareCount,
                    AmountPerShare = proposal.DividendPerShare,
                    TotalAmount = payout,
                    GameYear = GameTime.GetGameYear(currentTick),
                    RecordedAtTick = currentTick,
                    RecordedAtUtc = DateTime.UtcNow,
                    Description = $"Dividend vote payout at tick {currentTick}",
                });

                PlayerNotificationService.Add(
                    context.Db,
                    playerId,
                    PlayerNotificationType.DividendProposalSettled,
                    new NotificationText(
                        "dividendReceived",
                        "Dividend payout settled",
                        $"{proposal.Company.Name} paid {payout:0.####} {PersonalBankAccountService.SettlementCurrencyCode} to your personal account ({proposal.DividendPerShare:0.####} per share).",
                        new { company = proposal.Company.Name, currency = PersonalBankAccountService.SettlementCurrencyCode, amount = NotificationArgs.Money(payout, 4), perShare = NotificationArgs.Money(proposal.DividendPerShare, 4) }),
                    currentTick,
                    companyId: proposal.CompanyId);
            }
            else if (holding.OwnerCompanyId is Guid ownerCompanyId && ownerCompaniesById.TryGetValue(ownerCompanyId, out var ownerCompany))
            {
                // A vote opened before reserves were converted set aside the plain figure, so that is what is paid.
                var payoutCredit = reservedInUsd
                    ? CompanyMoney.CreditUsd(ownerCompany.BankAccounts, payout, rates)
                    : CompanyBankingService.TryCredit(ownerCompany.BankAccounts, payout, null, out var unconverted)
                        ? (unconverted!, payout)
                        : null;
                if (payoutCredit is not { } credited)
                {
                    continue;
                }

                context.Db.DividendPayments.Add(new DividendPayment
                {
                    Id = Guid.NewGuid(),
                    CompanyId = proposal.CompanyId,
                    RecipientCompanyId = ownerCompanyId,
                    ShareCount = holding.ShareCount,
                    AmountPerShare = proposal.DividendPerShare,
                    TotalAmount = payout,
                    GameYear = GameTime.GetGameYear(currentTick),
                    RecordedAtTick = currentTick,
                    RecordedAtUtc = DateTime.UtcNow,
                    Description = $"Dividend vote payout at tick {currentTick}",
                });

                context.Db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    CompanyId = ownerCompanyId,
                    BankAccountId = credited.Account.Id,
                    Category = LedgerCategory.Dividend,
                    Description = $"Dividend income from {proposal.Company.Name} ({proposal.DividendPerShare:0.####} per share).",
                    Amount = credited.Amount,
                    RecordedAtTick = currentTick,
                    RecordedAtUtc = DateTime.UtcNow,
                });

                PlayerNotificationService.Add(
                    context.Db,
                    ownerCompany.PlayerId,
                    PlayerNotificationType.DividendProposalSettled,
                    new NotificationText(
                        "dividendReceivedByCompany",
                        "Dividend payout settled",
                        $"{ownerCompany.Name} received {payout:0.####} {(reservedInUsd ? "USD" : credited.Item1.CurrencyCode)} from {proposal.Company.Name} dividend vote.",
                        new { currency = reservedInUsd ? "USD" : credited.Item1.CurrencyCode, owner = ownerCompany.Name, amount = NotificationArgs.Money(payout, 4), company = proposal.Company.Name }),
                    currentTick,
                    companyId: proposal.CompanyId);
            }
        }

        var latestPrice = await context.Db.SharePriceHistoryEntries
            .AsNoTracking()
            .Where(entry => entry.CompanyId == proposal.CompanyId)
            .OrderByDescending(entry => entry.RecordedAtTick)
            .ThenByDescending(entry => entry.RecordedAtUtc)
            .Select(entry => (decimal?)entry.SharePrice)
            .FirstOrDefaultAsync() ?? 0m;
        var fallbackPrice = proposal.DividendPerShare > 0m ? proposal.DividendPerShare : 1m;
        var adjustedPrice = Math.Max(
            0.0001m,
            decimal.Round((latestPrice > 0m ? latestPrice : fallbackPrice) - proposal.DividendPerShare, 4, MidpointRounding.AwayFromZero));
        context.Db.SharePriceHistoryEntries.Add(new SharePriceHistoryEntry
        {
            Id = Guid.NewGuid(),
            CompanyId = proposal.CompanyId,
            SharePrice = adjustedPrice,
            RecordedAtTick = currentTick,
            RecordedAtUtc = DateTime.UtcNow,
        });

        await NotifyShareholdersAsync(
            context,
            proposal.CompanyId,
            currentTick,
            new NotificationText(
                "dividendApproved",
                "Dividend proposal approved",
                $"{proposal.Company.Name} dividend proposal was approved and settled at tick {currentTick}.",
                new { company = proposal.Company.Name, tick = currentTick.ToString(CultureInfo.InvariantCulture) }),
            PlayerNotificationType.DividendProposalSettled);
    }

    private static async Task NotifyShareholdersAsync(
        TickContext context,
        Guid companyId,
        long currentTick,
        NotificationText text,
        string notificationType)
    {
        var shareholdings = await context.Db.Shareholdings
            .AsNoTracking()
            .Where(holding => holding.CompanyId == companyId && holding.ShareCount > 0m)
            .ToListAsync();
        var ownerCompanyIds = shareholdings
            .Where(holding => holding.OwnerCompanyId.HasValue)
            .Select(holding => holding.OwnerCompanyId!.Value)
            .Distinct()
            .ToList();
        var ownerCompanyPlayerById = ownerCompanyIds.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await context.Db.Companies
                .AsNoTracking()
                .Where(company => ownerCompanyIds.Contains(company.Id))
                .ToDictionaryAsync(company => company.Id, company => company.PlayerId);

        var playerIds = shareholdings
            .Where(holding => holding.OwnerPlayerId.HasValue)
            .Select(holding => holding.OwnerPlayerId!.Value)
            .Concat(shareholdings
                .Where(holding => holding.OwnerCompanyId.HasValue)
                .Select(holding => ownerCompanyPlayerById.GetValueOrDefault(holding.OwnerCompanyId!.Value)))
            .Where(playerId => playerId != Guid.Empty)
            .Distinct();
        foreach (var playerId in playerIds)
        {
            PlayerNotificationService.Add(
                context.Db,
                playerId,
                notificationType,
                text,
                currentTick,
                companyId: companyId);
        }
    }
}
