using Api.Data;
using Api.Data.Entities;
using Api.Security;
using Api.Utilities;
using HotChocolate.Authorization;
using Microsoft.EntityFrameworkCore;

using Api.Engine;

namespace Api.Types;

public sealed partial class Query
{
    private const string EurCurrencyCode = "EUR";
    internal const int QuoteTtlSeconds = 30;

    /// <summary>
    /// Returns a forex swap quote showing the exchange rate, fee, and expected output amount.
    /// Also issues a single-use <c>quoteNonce</c> that must be passed back to <c>executeForexSwap</c>
    /// to prove the quote is fresh and unmodified. The nonce expires after 30 seconds.
    /// Does not execute the trade. Requires authentication (personal account).
    /// </summary>
    [Authorize]
    public async Task<ForexQuoteResult> GetForexQuote(
        GetForexQuoteInput input,
        [Service] IHttpContextAccessor httpContextAccessor,
        [Service] AppDbContext db,
        [Service] ObjectAuthorizationService objectAuthorization,
        [Service] FxQuoteStore quotes)
    {
        var playerId = httpContextAccessor.HttpContext!.User.GetRequiredUserId();
        var player = await db.Players.AsNoTracking().FirstOrDefaultAsync(candidate => candidate.Id == playerId)
            ?? throw new GraphQLException(ErrorBuilder.New().SetMessage("Player not found.").SetCode("PLAYER_NOT_FOUND").Build());
        ValidateForexInput(input.FromCurrencyCode, input.ToCurrencyCode, input.Amount);

        var fromCode = input.FromCurrencyCode.ToUpperInvariant();
        var toCode = input.ToCurrencyCode.ToUpperInvariant();

        var rate = await ComputeForexRateAsync(db, fromCode, toCode);

        var feeAmount = Math.Round(input.Amount * (GameConstants.ForexFeePercent / 100m), 4);
        var netFromAmount = input.Amount - feeAmount;
        var toAmount = Math.Round(netFromAmount * rate, 4);
        var isCompanyContext = player.ActiveAccountType == AccountContextType.Company && player.ActiveCompanyId.HasValue;

        if (isCompanyContext && (!input.FromBankAccountId.HasValue || !input.ToBankAccountId.HasValue))
        {
            throw new GraphQLException(ErrorBuilder.New().SetMessage("In company context, both source and destination bank accounts must be selected.").SetCode("ACCOUNT_CONTEXT_REQUIRED").Build());
        }

        // Determine available balance: prefer bank account when an ID is provided.
        decimal availableBalance;
        if (input.FromBankAccountId.HasValue)
        {
            var account = await GetOwnedBankAccountAsync(db, input.FromBankAccountId.Value, player);
            if (account is null)
                throw objectAuthorization.Deny(
                    playerId,
                    "bank_account",
                    input.FromBankAccountId.Value,
                    await BankAccountDenialClassifier.ClassifyAsync(db, input.FromBankAccountId.Value, playerId));
            if (!string.Equals(account.CurrencyCode, fromCode, StringComparison.OrdinalIgnoreCase))
                throw new GraphQLException(ErrorBuilder.New().SetMessage($"Source bank account currency ({account.CurrencyCode}) does not match the requested from-currency ({fromCode}).").SetCode("CURRENCY_MISMATCH").Build());
            if (account.ClosedAtUtc.HasValue)
                throw Mutation.ClosedAccountError();
            if (account.IsBankDeposit)
                throw Mutation.DepositSwapError();
            availableBalance = PersonalBankAccountService.GetSpendableBalance(player, account);
        }
        else
        {
            if (isCompanyContext)
            {
                throw new GraphQLException(ErrorBuilder.New().SetMessage("In company context, quotes must use selected company bank accounts.").SetCode("ACCOUNT_CONTEXT_REQUIRED").Build());
            }

            availableBalance = await GetAvailableFiatAsync(db, playerId, fromCode);
        }

        // Validate destination account currency when provided.
        if (input.ToBankAccountId.HasValue)
        {
            var toAccount = await GetOwnedBankAccountAsync(db, input.ToBankAccountId.Value, player);
            if (toAccount is null)
                throw objectAuthorization.Deny(
                    playerId,
                    "bank_account",
                    input.ToBankAccountId.Value,
                    await BankAccountDenialClassifier.ClassifyAsync(db, input.ToBankAccountId.Value, playerId));
            if (!string.Equals(toAccount.CurrencyCode, toCode, StringComparison.OrdinalIgnoreCase))
                throw new GraphQLException(ErrorBuilder.New().SetMessage($"Destination bank account currency ({toAccount.CurrencyCode}) does not match the requested to-currency ({toCode}).").SetCode("CURRENCY_MISMATCH").Build());
            if (toAccount.ClosedAtUtc.HasValue)
                throw Mutation.ClosedAccountError();
            if (toAccount.IsBankDeposit || (toAccount.CompanyId is null && toAccount.BankBuildingId is not null))
                throw Mutation.DepositSwapError();
        }

        // Issue a single-use quote nonce and hold it for execution-time validation; a query writes nothing.
        var nonce = Guid.NewGuid();
        var issuedAt = DateTime.UtcNow;
        quotes.Add(new FxQuoteNonce
        {
            Id = Guid.NewGuid(),
            PlayerId = playerId,
            Nonce = nonce,
            FromCurrencyCode = fromCode,
            ToCurrencyCode = toCode,
            Rate = Math.Round(rate, 6),
            IssuedAtUtc = issuedAt
        });

        return new ForexQuoteResult
        {
            FromCurrencyCode = fromCode,
            ToCurrencyCode = toCode,
            FromAmount = input.Amount,
            ToAmount = toAmount,
            FeeAmount = feeAmount,
            FeePercent = GameConstants.ForexFeePercent,
            Rate = Math.Round(rate, 6),
            AvailableFromBalance = availableBalance,
            QuoteNonce = nonce,
            QuotedAtUtc = issuedAt,
            QuoteExpiresInSeconds = QuoteTtlSeconds
        };
    }

    /// <summary>
    /// Returns all non-zero currency balances for the authenticated player.
    /// Player-owned bank accounts are now the canonical source of truth for every currency.
    /// </summary>
    [Authorize]
    public async Task<List<CurrencyBalanceResult>> GetPlayerCurrencyBalances(
        [Service] IHttpContextAccessor httpContextAccessor,
        [Service] AppDbContext db)
    {
        var playerId = httpContextAccessor.HttpContext!.User.GetRequiredUserId();

        var player = await db.Players
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == playerId)
            ?? throw new GraphQLException(ErrorBuilder.New().SetMessage("Player not found.").SetCode("PLAYER_NOT_FOUND").Build());

        // The settlement wallet is always listed; other wallets once they hold money. Deposits are not wallets.
        var otherWallets = await db.BankAccounts
            .AsNoTracking()
            .Where(account => account.PlayerId == playerId
                && account.CompanyId == null
                && account.BankBuildingId == null
                && account.CurrencyCode != PersonalBankAccountService.SettlementCurrencyCode
                && account.Balance > 0)
            .OrderBy(account => account.CurrencyCode)
            .ToListAsync();

        var settlementBalance = await PersonalBankAccountService.GetGrossCashAsync(db, player.Id);

        var result = new List<CurrencyBalanceResult>
        {
            new()
            {
                CurrencyCode = PersonalBankAccountService.SettlementCurrencyCode,
                Balance = settlementBalance,
                SpendableBalance = Math.Max(0m, settlementBalance - player.PersonalTaxReserve),
            },
        };

        result.AddRange(otherWallets.Select(b => new CurrencyBalanceResult
        {
            CurrencyCode = b.CurrencyCode,
            Balance = b.Balance,
            SpendableBalance = b.Balance,
        }));

        return result;
    }

    /// <summary>
    /// Returns the last 50 forex trades executed by the authenticated player, newest first.
    /// </summary>
    [Authorize]
    public async Task<List<ForexTradeHistoryEntry>> GetForexTradeHistory(
        [Service] IHttpContextAccessor httpContextAccessor,
        [Service] AppDbContext db)
    {
        var playerId = httpContextAccessor.HttpContext!.User.GetRequiredUserId();

        var trades = await db.ForexTradeRecords
            .AsNoTracking()
            .Where(t => t.PlayerId == playerId)
            .OrderByDescending(t => t.ExecutedAtTick)
            .Take(50)
            .ToListAsync();

        return trades.Select(t => new ForexTradeHistoryEntry
        {
            Id = t.Id,
            FromCurrencyCode = t.FromCurrencyCode,
            ToCurrencyCode = t.ToCurrencyCode,
            FromAmount = t.FromAmount,
            ToAmount = t.ToAmount,
            FeeAmount = t.FeeAmount,
            Rate = t.Rate,
            ExecutedAtTick = t.ExecutedAtTick,
            ExecutedAtUtc = t.ExecutedAtUtc
        }).ToList();
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Returns all current EUR-based FX rates (i.e. "units of quote currency per 1 EUR").
    /// Used by the frontend to scale monetary values into the city's local currency.
    /// Public query — no authentication required.
    /// </summary>
    public async Task<List<EurFxRate>> GetEurFxRates([Service] AppDbContext db)
    {
        var dbRates = await db.FxRates
            .AsNoTracking()
            .Where(r => r.BaseCurrencyCode == EurCurrencyCode)
            .GroupBy(r => r.QuoteCurrencyCode)
            .Select(g => new
            {
                QuoteCurrencyCode = g.Key,
                Rate = g.OrderByDescending(r => r.RateDate).Select(r => r.Rate).First()
            })
            .ToListAsync();

        var result = dbRates
            .Select(r => new EurFxRate { CurrencyCode = r.QuoteCurrencyCode, Rate = r.Rate })
            .ToList();

        // Always include EUR→EUR = 1 so the frontend can treat all currencies uniformly
        if (!result.Any(r => string.Equals(r.CurrencyCode, EurCurrencyCode, StringComparison.OrdinalIgnoreCase)))
        {
            result.Insert(0, new EurFxRate { CurrencyCode = EurCurrencyCode, Rate = 1m });
        }

        return result;
    }

    /// <summary>
    /// Returns historical FX rate snapshots for a given EUR-based currency pair.
    /// Returns up to <paramref name="ticksBack"/> most recent snapshots, ordered oldest-first.
    /// Public query — no authentication required.
    /// </summary>
    /// <param name="quoteCurrencyCode">ISO 4217 quote currency code (e.g. "CZK", "USD").</param>
    /// <param name="ticksBack">How many recent ticks to return. Defaults to 100, capped at 1000.</param>
    public async Task<List<FxRateSnapshot>> GetFxRateHistory(
        string quoteCurrencyCode,
        int? ticksBack,
        [Service] AppDbContext db)
    {
        if (string.IsNullOrWhiteSpace(quoteCurrencyCode) || quoteCurrencyCode.Length != 3)
            throw new GraphQLException(ErrorBuilder.New().SetMessage("Quote currency code must be a 3-letter ISO code.").SetCode("INVALID_CURRENCY_CODE").Build());

        var limit = Math.Clamp(ticksBack ?? 100, 1, 1_000);
        var code = quoteCurrencyCode.ToUpperInvariant();

        var snapshots = await db.FxRateHistories
            .AsNoTracking()
            .Where(h => h.BaseCurrencyCode == EurCurrencyCode && h.QuoteCurrencyCode == code)
            .OrderByDescending(h => h.GameTick)
            .Take(limit)
            .ToListAsync();

        return snapshots
            .OrderBy(h => h.GameTick)
            .Select(h => new FxRateSnapshot
            {
                BaseCurrencyCode = h.BaseCurrencyCode,
                QuoteCurrencyCode = h.QuoteCurrencyCode,
                MidRate = h.MidRate,
                BuyRate = h.BuyRate,
                SellRate = h.SellRate,
                GameTick = h.GameTick,
                CapturedAtUtc = h.CapturedAtUtc
            })
            .ToList();
    }

    internal static async Task<decimal> ComputeForexRateAsync(AppDbContext db, string fromCode, string toCode)
    {
        if (fromCode == toCode)
        {
            return 1m;
        }

        // All stored rates are EUR-based: 1 EUR = Rate units of QuoteCurrency.
        // Cross rate: FROM → TO = eurTo / eurFrom
        // Special case: if FROM is EUR, rate = eurTo
        // Special case: if TO is EUR, rate = 1 / eurFrom

        if (fromCode == EurCurrencyCode)
        {
            var eurToRate = await GetEurRateAsync(db, toCode);
            return eurToRate;
        }

        if (toCode == EurCurrencyCode)
        {
            var eurFromRate = await GetEurRateAsync(db, fromCode);
            return Math.Round(1m / eurFromRate, 6);
        }

        // Cross rate via EUR
        var rateFrom = await GetEurRateAsync(db, fromCode);
        var rateTo = await GetEurRateAsync(db, toCode);

        return Math.Round(rateTo / rateFrom, 6);
    }

    private static async Task<decimal> GetEurRateAsync(AppDbContext db, string quoteCurrencyCode)
    {
        var rate = await db.FxRates
            .AsNoTracking()
            .Where(r => r.BaseCurrencyCode == EurCurrencyCode && r.QuoteCurrencyCode == quoteCurrencyCode)
            .OrderByDescending(r => r.RateDate)
            .Select(r => r.Rate)
            .FirstOrDefaultDeterministicAsync();

        if (rate > 0)
        {
            return rate;
        }

        if (FxRateHelper.FallbackEurRates.TryGetValue(quoteCurrencyCode, out var fallbackRate) && fallbackRate > 0)
        {
            return fallbackRate;
        }

        if (rate == 0)
        {
            throw new GraphQLException(ErrorBuilder.New().SetMessage($"No exchange rate found for currency '{quoteCurrencyCode}'.").SetCode("RATE_NOT_FOUND").Build());
        }

        return rate;
    }

    internal static async Task<decimal> GetPersonalBalanceAsync(AppDbContext db, Guid playerId, string currencyCode)
        => await PersonalBankAccountService.GetTrackedBalanceAsync(db, playerId, currencyCode);

    internal static void ValidateForexInput(string fromCode, string toCode, decimal amount)
    {
        if (string.IsNullOrWhiteSpace(fromCode) || fromCode.Length != 3)
            throw new GraphQLException(ErrorBuilder.New().SetMessage("Source currency code must be a 3-letter ISO code.").SetCode("INVALID_CURRENCY_CODE").Build());

        if (string.IsNullOrWhiteSpace(toCode) || toCode.Length != 3)
            throw new GraphQLException(ErrorBuilder.New().SetMessage("Target currency code must be a 3-letter ISO code.").SetCode("INVALID_CURRENCY_CODE").Build());

        if (fromCode.Equals(toCode, StringComparison.OrdinalIgnoreCase))
            throw new GraphQLException(ErrorBuilder.New().SetMessage("Source and target currencies must be different.").SetCode("SAME_CURRENCY").Build());

        if (amount <= 0)
            throw new GraphQLException(ErrorBuilder.New().SetMessage("Amount must be greater than zero.").SetCode("INVALID_AMOUNT").Build());
    }

    /// <summary>
    /// Returns a bank account available in the player's currently selected account context.
    /// </summary>
    internal static async Task<Api.Data.Entities.BankAccount?> GetOwnedBankAccountAsync(
        AppDbContext db,
        Guid bankAccountId,
        Player player)
    {
        if (player.ActiveAccountType == AccountContextType.Company && player.ActiveCompanyId.HasValue)
        {
            return await db.BankAccounts
                .FirstOrDefaultAsync(account => account.Id == bankAccountId && account.CompanyId == player.ActiveCompanyId.Value);
        }

        return await db.BankAccounts
            .FirstOrDefaultAsync(account => account.Id == bankAccountId && account.PlayerId == player.Id && account.CompanyId == null);
    }
}
