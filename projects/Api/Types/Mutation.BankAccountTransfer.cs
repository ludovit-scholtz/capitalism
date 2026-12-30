using Api.Data;
using Api.Data.Entities;
using Api.Security;
using Api.Utilities;
using HotChocolate.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

/// <summary>
/// Mutation for transferring funds between two bank accounts owned by the authenticated player.
/// Both accounts must use the same currency; cross-currency moves go through the Forex Exchange.
/// </summary>
public sealed partial class Mutation
{
    /// <summary>
    /// Transfers <paramref name="input.Amount"/> from one of the player's bank accounts to another.
    /// Records two ledger entries (BANK_ACCOUNT_TRANSFER_OUT on the source company,
    /// BANK_ACCOUNT_TRANSFER_IN on the destination company) so both bank statements show the move.
    /// Money entering or leaving a customer deposit is recorded as DEPOSIT_MADE or DEPOSIT_WITHDRAWN instead, and moves
    /// the bank's cash and deposit total with it, borrowing from the central bank if the bank is short.
    /// </summary>
    [Authorize]
    public async Task<TransferFundsResult> TransferFunds(
        TransferFundsInput input,
        [Service] AppDbContext db,
        [Service] IHttpContextAccessor httpContextAccessor,
        [Service] ObjectAuthorizationService objectAuthorization)
    {
        // A transfer can change a bank's deposit total, which the tick also writes, so wait for it before reading.
        using var orderBook = await StockLimitOrderMatchingService.LockOrderBookAsync(httpContextAccessor.HttpContext!.RequestAborted);
        var userId = httpContextAccessor.HttpContext!.User.GetRequiredUserId();
        var player = await db.Players
            .AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Id == userId)
            ?? throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Player not found.")
                    .SetCode("PLAYER_NOT_FOUND")
                    .Build());

        if (input.FromBankAccountId == input.ToBankAccountId)
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Source and destination accounts must be different.")
                    .SetCode("SAME_ACCOUNT")
                    .Build());
        }

        if (input.Amount <= 0m)
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Transfer amount must be positive.")
                    .SetCode("INVALID_AMOUNT")
                    .Build());
        }

        var fromAccount = await db.BankAccounts
            .Include(a => a.Company)
            .Include(a => a.Player)
            .FirstOrDefaultAsync(a => a.Id == input.FromBankAccountId);

        if (fromAccount is null
            || ((fromAccount.Company is null || fromAccount.Company.PlayerId != userId)
                && fromAccount.PlayerId != userId))
        {
            throw objectAuthorization.Deny(
                userId,
                "bank_account",
                input.FromBankAccountId,
                fromAccount is null ? ObjectAuthorizationService.NotFoundReason : ObjectAuthorizationService.NotOwnedReason);
        }

        // The whole balance may carry finer figures from ticks, and must be movable so that the account can be closed.
        if (input.Amount != Math.Round(input.Amount, 2) && input.Amount != fromAccount.Balance)
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Transfer amount can have at most two decimals.")
                    .SetCode("INVALID_AMOUNT")
                    .Build());
        }

        var toAccount = await db.BankAccounts
            .Include(a => a.Company)
            .Include(a => a.Player)
            .FirstOrDefaultAsync(a => a.Id == input.ToBankAccountId);

        if (toAccount is null
            || ((toAccount.Company is null || toAccount.Company.PlayerId != userId)
                && toAccount.PlayerId != userId))
        {
            throw objectAuthorization.Deny(
                userId,
                "bank_account",
                input.ToBankAccountId,
                toAccount is null ? ObjectAuthorizationService.NotFoundReason : ObjectAuthorizationService.NotOwnedReason);
        }

        var companyContext = player.ActiveAccountType == AccountContextType.Company && player.ActiveCompanyId.HasValue;
        if (companyContext)
        {
            if (fromAccount.CompanyId != player.ActiveCompanyId || toAccount.CompanyId != player.ActiveCompanyId)
            {
                throw new GraphQLException(
                    ErrorBuilder.New()
                        .SetMessage("Transfers in company context are allowed only between accounts of the active company.")
                        .SetCode("ACCOUNT_CONTEXT_MISMATCH")
                        .Build());
            }
        }
        else
        {
            if (fromAccount.PlayerId != userId || fromAccount.CompanyId is not null || toAccount.PlayerId != userId || toAccount.CompanyId is not null)
            {
                throw new GraphQLException(
                    ErrorBuilder.New()
                        .SetMessage("Transfers in personal context are allowed only between personal accounts.")
                        .SetCode("ACCOUNT_CONTEXT_MISMATCH")
                        .Build());
            }

            // Money moved into a personal deposit would skip the tax reserve, and the bank would never receive it.
            // Personal deposits can only be transferred out of.
            if (toAccount.BankBuildingId is not null)
            {
                throw new GraphQLException(
                    ErrorBuilder.New()
                        .SetMessage("Money cannot be transferred into a personal deposit account.")
                        .SetCode("DEPOSIT_TRANSFER_NOT_SUPPORTED")
                        .Build());
            }
        }

        if (!string.Equals(fromAccount.CurrencyCode, toAccount.CurrencyCode, StringComparison.OrdinalIgnoreCase))
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage(
                        $"Currency mismatch: {fromAccount.CurrencyCode} vs {toAccount.CurrencyCode}. "
                        + "Use the Forex Exchange to swap between currencies.")
                    .SetCode("CURRENCY_MISMATCH")
                    .Build());
        }

        if (fromAccount.Balance < input.Amount)
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Insufficient funds.")
                    .SetCode("INSUFFICIENT_FUNDS")
                    .Build());
        }

        if (fromAccount.ClosedAtUtc.HasValue || toAccount.ClosedAtUtc.HasValue)
        {
            throw ClosedAccountError();
        }

        // The base capital stays in the bank; only what the account holds above it can be moved.
        // A company that has sold the bank is free to take its money back.
        if (fromAccount.IsBaseCapitalDeposit)
        {
            var ownBank = await db.Buildings.AsNoTracking()
                .FirstOrDefaultAsync(b => b.Id == fromAccount.BankBuildingId && b.CompanyId == fromAccount.CompanyId);
            if (ownBank is not null
                && fromAccount.Balance - input.Amount
                    < LockedBaseCapital(ownBank, fromAccount.CurrencyCode, await OwedByRuinAsync(db, ownBank)))
            {
                throw new GraphQLException(
                    ErrorBuilder.New()
                        .SetMessage("The bank's base capital cannot be transferred out. Only money above it can be moved.")
                        .SetCode("BASE_CAPITAL_LOCKED")
                        .Build());
            }
        }

        // A company topping up its deposit at its own bank would get its cash straight back and keep the deposit too.
        if (IsCustomerDeposit(toAccount)
            && await db.Buildings.AnyAsync(b => b.Id == toAccount.BankBuildingId && b.CompanyId == toAccount.CompanyId))
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Money cannot be added to a deposit at your own company's bank.")
                    .SetCode("DEPOSIT_TRANSFER_NOT_SUPPORTED")
                    .Build());
        }

        // Capital is paid in once, when the bank opens. Money added later could be counted out of the total again after a sale.
        if (toAccount.IsBaseCapitalDeposit)
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Money cannot be added to a bank's capital account.")
                    .SetCode("DEPOSIT_TRANSFER_NOT_SUPPORTED")
                    .Build());
        }

        if (IsCustomerDeposit(toAccount)
            && !await db.Buildings.AnyAsync(b =>
                b.Id == toAccount.BankBuildingId && b.BaseCapitalDeposited && b.DestroyedAtUtc == null))
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("This bank is not open, so it cannot take more money.")
                    .SetCode("DEPOSIT_TRANSFER_NOT_SUPPORTED")
                    .Build());
        }

        var currentTick = await db.GameStates
            .AsNoTracking()
            .Select(gs => gs.CurrentTick)
            .FirstOrDefaultDeterministicAsync();

        var cancellationToken = httpContextAccessor.HttpContext.RequestAborted;
        // These names go on the bank owner's statement, so a player's display name is masked like anywhere else public.
        var fromName = fromAccount.Company?.Name ?? PublicPlayerDisplayName.Resolve(fromAccount.Player);
        var toName = toAccount.Company?.Name ?? PublicPlayerDisplayName.Resolve(toAccount.Player);
        if (IsCustomerDeposit(fromAccount))
        {
            var bank = await LoadDepositBankAsync(db, fromAccount, cancellationToken);
            await CustomerDeposits.PayFromBankAsync(db, bank, fromAccount, input.Amount, currentTick, fromName, cancellationToken);
        }

        if (fromAccount.IsBaseCapitalDeposit)
        {
            await ReleaseSoldBankCapitalAsync(db, fromAccount, input.Amount, cancellationToken);
        }

        // Move the money.
        fromAccount.Balance -= input.Amount;
        toAccount.Balance += input.Amount;
        db.NoteWalletMovement(fromAccount, WalletMovement.TransferOut(input.Description, toName), -input.Amount);
        db.NoteWalletMovement(toAccount, WalletMovement.TransferIn(input.Description, fromName), input.Amount);
        if (IsCustomerDeposit(toAccount))
        {
            await ReceiveCustomerCashAsync(db, toAccount, input.Amount, currentTick, toName, cancellationToken);
        }

        var description = string.IsNullOrWhiteSpace(input.Description)
            ? "Transfer between own accounts"
            : input.Description!.Trim();

        var nowUtc = DateTime.UtcNow;

        if (fromAccount.CompanyId.HasValue)
        {
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = fromAccount.CompanyId.Value,
                BankAccountId = fromAccount.Id,
                Category = IsCustomerDeposit(toAccount) && !IsCustomerDeposit(fromAccount) ? LedgerCategory.DepositMade : LedgerCategory.BankAccountTransferOut,
                Description = $"{description} → {(toAccount.Company?.Name ?? toAccount.Player?.DisplayName ?? "Personal")} ({toAccount.AccountNumber})",
                Amount = -input.Amount,
                RecordedAtTick = currentTick,
                RecordedAtUtc = nowUtc,
            });
        }

        if (toAccount.CompanyId.HasValue)
        {
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = toAccount.CompanyId.Value,
                BankAccountId = toAccount.Id,
                Category = IsCustomerDeposit(fromAccount) && !IsCustomerDeposit(toAccount) ? LedgerCategory.DepositWithdrawn : LedgerCategory.BankAccountTransferIn,
                Description = $"{description} ← {(fromAccount.Company?.Name ?? fromAccount.Player?.DisplayName ?? "Personal")} ({fromAccount.AccountNumber})",
                Amount = input.Amount,
                RecordedAtTick = currentTick,
                RecordedAtUtc = nowUtc,
            });
        }

        await db.SaveChangesAsync();

        return new TransferFundsResult
        {
            Amount = input.Amount,
            CurrencyCode = fromAccount.CurrencyCode,
            FromAccount = new PlayerBankAccountSummary
            {
                Id = fromAccount.Id,
                AccountNumber = fromAccount.AccountNumber,
                CurrencyCode = fromAccount.CurrencyCode,
                Balance = fromAccount.Balance,
                CompanyId = fromAccount.CompanyId,
                CompanyName = fromAccount.Company?.Name,
                OwnerType = fromAccount.CompanyId.HasValue ? "COMPANY" : "PERSON",
                OwnerDisplayName = fromAccount.Company?.Name ?? PublicPlayerDisplayName.Resolve(fromAccount.Player),
            },
            ToAccount = new PlayerBankAccountSummary
            {
                Id = toAccount.Id,
                AccountNumber = toAccount.AccountNumber,
                CurrencyCode = toAccount.CurrencyCode,
                Balance = toAccount.Balance,
                CompanyId = toAccount.CompanyId,
                CompanyName = toAccount.Company?.Name,
                OwnerType = toAccount.CompanyId.HasValue ? "COMPANY" : "PERSON",
                OwnerDisplayName = toAccount.Company?.Name ?? PublicPlayerDisplayName.Resolve(toAccount.Player),
            },
        };
    }
}
