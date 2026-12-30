using Api.Data;
using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

public sealed partial class Mutation
{
    /// <summary>
    /// An open dividend vote would be deleted with the absorbed company, and the money set aside for it with the vote.
    /// The vote is cancelled instead: the reserve goes back and the shareholders are told.
    /// </summary>
    private static async Task CancelDividendVotesAsync(AppDbContext db, Company absorbed, long currentTick)
    {
        var proposals = await db.DividendProposals
            .Where(proposal => proposal.CompanyId == absorbed.Id && proposal.Status == DividendProposalStatus.Voting)
            .ToListAsync();
        if (proposals.Count == 0)
        {
            return;
        }

        var rates = await CompanyMoney.LoadRatesAsync(db);
        foreach (var proposal in proposals)
        {
            proposal.Company = absorbed;
            proposal.Status = DividendProposalStatus.Cancelled;
            proposal.SettledAtTick = currentTick;
            proposal.SettledAtUtc = DateTime.UtcNow;
            // A vote on the payout ratio set nothing aside.
            if (proposal.TotalPayout > 0m)
            {
                await DividendReserve.ReleaseAsync(db, proposal, rates, currentTick, "vote cancelled by the merger");
            }
        }

        await NotifyShareholdersAboutDividendProposalAsync(
            db,
            absorbed.Id,
            currentTick,
            new NotificationText(
                "dividendCancelledByMerger",
                "Dividend vote cancelled",
                $"{absorbed.Name} was merged into another company, so its dividend vote was cancelled.",
                new { company = absorbed.Name }),
            PlayerNotificationType.DividendProposalSettled);
    }

    /// <summary>
    /// The successor takes over the absorbed company's shares. Where it has not voted on an open proposal yet, the
    /// absorbed company's vote becomes its own and covers all the shares it now holds; where it has, both votes stand, each
    /// for its own shares. Either way a cast vote counts and no share votes twice. Call before the shares change hands.
    /// </summary>
    private static async Task PassOnAbsorbedVotesAsync(AppDbContext db, Guid absorbedCompanyId, Guid destinationCompanyId)
    {
        var votes = await db.DividendVotes
            .Include(vote => vote.Proposal)
            .Where(vote => vote.VoterAccountId == absorbedCompanyId && vote.Proposal.Status == DividendProposalStatus.Voting
                && !db.DividendVotes.Any(other => other.ProposalId == vote.ProposalId && other.VoterAccountId == destinationCompanyId))
            .ToListAsync();
        foreach (var vote in votes)
        {
            var ownShares = await db.Shareholdings
                .Where(holding => holding.CompanyId == vote.Proposal.CompanyId && holding.OwnerCompanyId == destinationCompanyId)
                .SumAsync(holding => holding.ShareCount);
            vote.VoterAccountId = destinationCompanyId;
            vote.SharesVoted += ownShares;
        }
    }

    /// <summary>What the merger has booked on each account of the absorbed company so far.</summary>
    private static Dictionary<Guid, decimal> MergerRowTotals(AppDbContext db, Guid absorbedCompanyId)
        => db.ChangeTracker.Entries<LedgerEntry>()
            .Where(entry => entry.State == EntityState.Added && entry.Entity.CompanyId == absorbedCompanyId
                && entry.Entity.BankAccountId != null)
            .GroupBy(entry => entry.Entity.BankAccountId!.Value)
            .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Entity.Amount));

    /// <summary>
    /// What the merger itself books for the absorbed company (settlement tax, withdrawals, returned reserves) moves money on
    /// accounts that pass to the successor. The rows are filed there, or they would be removed with the company.
    /// </summary>
    private static void KeepMergerRows(AppDbContext db, Guid absorbedCompanyId, Guid destinationCompanyId)
    {
        var added = db.ChangeTracker.Entries<LedgerEntry>()
            .Where(entry => entry.State == EntityState.Added && entry.Entity.CompanyId == absorbedCompanyId)
            .Select(entry => entry.Entity)
            .ToList();
        foreach (var row in added)
        {
            row.CompanyId = destinationCompanyId;
        }
    }
}
