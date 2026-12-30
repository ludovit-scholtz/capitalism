using System.Security.Claims;
using Api.Configuration;
using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Api.Security;
using Api.Utilities;
using HotChocolate.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Api.Types;

public sealed partial class Query
{
    [Authorize]
    public async Task<GameAdminSessionInfo> GetGameAdminSession(
        [Service] AppDbContext db,
        [Service] IHttpContextAccessor httpContextAccessor,
        [Service] GameAdminAuthorizationService gameAdminAuthorizationService)
    {
        var principal = httpContextAccessor.HttpContext!.User;
        var accessContext = await gameAdminAuthorizationService.GetAccessContextAsync(db, principal, httpContextAccessor.HttpContext!.RequestAborted);
        var effectiveUserId = principal.GetRequiredUserId();

        var players = await db.Players
            .AsNoTracking()
            .Include(player => player.Companies)
            .ThenInclude(company => company.BankAccounts)
            .Where(player => player.Id == accessContext.ActorPlayer.Id || player.Id == effectiveUserId)
            .ToListAsync(httpContextAccessor.HttpContext.RequestAborted);

        var adminActor = players.First(player => player.Id == accessContext.ActorPlayer.Id);
        var effectivePlayer = players.First(player => player.Id == effectiveUserId);
        var personalCashByPlayerId = await PersonalBankAccountService.GetSettlementBalancesByPlayerIdAsync(
            db,
            players.Select(player => player.Id),
            httpContextAccessor.HttpContext.RequestAborted);
        var valuation = await CompanyValuation.LoadAsync(db);
        var effectiveAccountType = principal.GetEffectiveAccountType() ?? effectivePlayer.ActiveAccountType;
        var effectiveCompanyId = principal.GetEffectiveCompanyId() ?? effectivePlayer.ActiveCompanyId;
        var effectiveCompanyName = principal.GetEffectiveCompanyName()
            ?? effectivePlayer.Companies.FirstOrDefault(company => company.Id == effectiveCompanyId)?.Name;

        return new GameAdminSessionInfo
        {
            IsLocalAdmin = accessContext.IsLocalAdmin,
            HasGlobalAdminRole = accessContext.HasGlobalAdminRole,
            IsRootAdministrator = accessContext.IsRootAdministrator,
            CanAccessAdminDashboard = accessContext.CanAccessAdminDashboard,
            IsImpersonating = accessContext.IsImpersonating,
            AdminActor = ToGameAdminPlayerSummary(adminActor, personalCashByPlayerId, valuation),
            EffectivePlayer = ToGameAdminPlayerSummary(effectivePlayer, personalCashByPlayerId, valuation),
            EffectiveAccountType = effectiveAccountType,
            EffectiveCompanyId = effectiveCompanyId,
            EffectiveCompanyName = effectiveCompanyName,
        };
    }

    [Authorize]
    public async Task<GameAdminDashboardResult> GetGameAdminDashboard(
        [Service] AppDbContext db,
        [Service] IHttpContextAccessor httpContextAccessor,
        [Service] GameAdminAuthorizationService gameAdminAuthorizationService,
        [Service] IMasterGameAdministrationService masterGameAdministrationService,
        [Service] IOptions<MasterServerRegistrationOptions> masterServerOptions)
    {
        var principal = httpContextAccessor.HttpContext!.User;
        var accessContext = await gameAdminAuthorizationService.RequireAdminDashboardAccessAsync(db, principal, httpContextAccessor.HttpContext!.RequestAborted);

        var players = await db.Players
            .AsNoTracking()
            .Include(player => player.Companies)
            .ThenInclude(company => company.BankAccounts)
            .OrderBy(player => player.DisplayName)
            .ToListAsync(httpContextAccessor.HttpContext.RequestAborted);
        var companies = players.SelectMany(player => player.Companies).ToList();
        var companyIds = companies.Select(company => company.Id).ToList();
        var currentTick = await db.GameStates
            .AsNoTracking()
            .Select(state => state.CurrentTick)
            .FirstOrDefaultAsync(httpContextAccessor.HttpContext.RequestAborted);
        var recentLedgerEntries = await db.LedgerEntries
            .AsNoTracking()
            .Where(entry => entry.RecordedAtTick >= Math.Max(0, currentTick - 100))
            .ToListAsync(httpContextAccessor.HttpContext.RequestAborted);
        var loans = await db.Loans
            .AsNoTracking()
            .ToListAsync(httpContextAccessor.HttpContext.RequestAborted);
        var shareholdings = await db.Shareholdings
            .AsNoTracking()
            .Where(holding => holding.OwnerPlayerId.HasValue || holding.OwnerCompanyId.HasValue)
            .ToListAsync(httpContextAccessor.HttpContext.RequestAborted);
        var buildings = await db.Buildings
            .AsNoTracking()
            .Where(building => companyIds.Contains(building.CompanyId))
            .ToListAsync(httpContextAccessor.HttpContext.RequestAborted);
        var buildingIds = buildings.Select(building => building.Id).ToList();
        var ownedLots = await db.BuildingLots
            .AsNoTracking()
            .Where(lot => lot.OwnerCompanyId.HasValue && companyIds.Contains(lot.OwnerCompanyId.Value))
            .ToListAsync(httpContextAccessor.HttpContext.RequestAborted);
        var inventories = await db.Inventories
            .AsNoTracking()
            .Where(inventory => buildingIds.Contains(inventory.BuildingId))
            .Include(inventory => inventory.ResourceType)
            .Include(inventory => inventory.ProductType)
            .ToListAsync(httpContextAccessor.HttpContext.RequestAborted);
        var valuation = await CompanyValuation.LoadAsync(db);
        var companyCashUsd = companies.Sum(company => valuation.Cash(company.BankAccounts, CompanyMoney.Usd));
        var cityNamesById = await db.Cities
            .AsNoTracking()
            .ToDictionaryAsync(city => city.Id, city => city.Name, httpContextAccessor.HttpContext.RequestAborted);
        var auditLogs = await db.AdminActionAuditLogs
            .AsNoTracking()
            .OrderByDescending(log => log.RecordedAtUtc)
            .Take(25)
            .ToListAsync(httpContextAccessor.HttpContext.RequestAborted);
        var billionaireBenchmarks = await db.RealWorldBillionaires
            .AsNoTracking()
            .OrderBy(item => item.Rank)
            .ThenByDescending(item => item.WealthUsd)
            .ToListAsync(httpContextAccessor.HttpContext.RequestAborted);

        var inflowSummaries = BuildInflowSummaries(recentLedgerEntries);
        var shippingCostSummaries = BuildShippingCostSummaries(recentLedgerEntries, companies);
        var globalAdminGrants = accessContext.IsRootAdministrator
            ? (await masterGameAdministrationService.GetGlobalGameAdminGrantsAsync(accessContext.ActorPlayer.Email, httpContextAccessor.HttpContext.RequestAborted)).ToList()
            : [];
        var personalCashByPlayerId = await PersonalBankAccountService.GetSettlementBalancesByPlayerIdAsync(
            db,
            players.Select(player => player.Id),
            httpContextAccessor.HttpContext.RequestAborted);
        var baseEquityByCompany = SharePriceCalculator.ComputeBaseEquityByCompany(companies, buildings, ownedLots, inventories, valuation);
        var totalCompanyEquityByPlayerId = players.ToDictionary(
            player => player.Id,
            player => player.Companies.Sum(company => baseEquityByCompany.GetValueOrDefault(company.Id)));
        var companyIdsByPlayerId = players.ToDictionary(
            player => player.Id,
            player => player.Companies.Select(company => company.Id).ToHashSet());
        var cityNamesByPlayerId = players.ToDictionary(
            player => player.Id,
            player => buildings
                .Where(building => companyIdsByPlayerId[player.Id].Contains(building.CompanyId))
                .Select(building => cityNamesById.GetValueOrDefault(building.CityId, string.Empty))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList());

        return new GameAdminDashboardResult
        {
            ServerKey = masterServerOptions.Value.ServerKey,
            TotalPersonalCash = players.Sum(player => PersonalBankAccountService.GetGrossCash(player, personalCashByPlayerId)),
            TotalCompanyCash = companyCashUsd,
            MoneySupply = players.Sum(player => PersonalBankAccountService.GetGrossCash(player, personalCashByPlayerId)) + companyCashUsd,
            ExternalMoneyInflowLast100Ticks = recentLedgerEntries
                .Where(entry => entry.Amount > 0m)
                .Where(entry => entry.Category is LedgerCategory.Revenue or LedgerCategory.MediaHouseIncome or LedgerCategory.RentIncome)
                .Sum(entry => entry.Amount),
            TotalShippingCostsLast100Ticks = Math.Abs(recentLedgerEntries
                .Where(entry => entry.Category == LedgerCategory.ShippingCost && entry.Amount < 0m)
                .Sum(entry => entry.Amount)),
            InflowSummaries = inflowSummaries,
            ShippingCostSummaries = shippingCostSummaries,
            MultiAccountAlerts = BuildMultiAccountAlerts(players, companies, loans, shareholdings, personalCashByPlayerId, valuation),
            Players = players
                .Where(player => player.Email != GovernmentActorConstants.GovernmentEmail)
                .Select(player => ToGameAdminPlayerSummary(player, personalCashByPlayerId, valuation, totalCompanyEquityByPlayerId, cityNamesByPlayerId)).ToList(),
            InvisiblePlayers = players
                .Where(player => player.Email != GovernmentActorConstants.GovernmentEmail && player.IsInvisibleInChat)
                .Select(player => ToGameAdminPlayerSummary(player, personalCashByPlayerId, valuation, totalCompanyEquityByPlayerId, cityNamesByPlayerId)).ToList(),
            GovernmentPlayer = players
                .Where(player => player.Email == GovernmentActorConstants.GovernmentEmail)
                .Select(player => ToGameAdminPlayerSummary(player, personalCashByPlayerId, valuation, totalCompanyEquityByPlayerId, cityNamesByPlayerId))
                .FirstOrDefault(),
            GlobalGameAdminGrants = globalAdminGrants,
            RecentAuditLogs = auditLogs.Select(log => new GameAdminAuditLogRecord
            {
                Id = log.Id,
                AdminActorPlayerId = log.AdminActorPlayerId,
                AdminActorEmail = log.AdminActorEmail,
                AdminActorDisplayName = log.AdminActorDisplayName,
                EffectivePlayerId = log.EffectivePlayerId,
                EffectivePlayerEmail = log.EffectivePlayerEmail,
                EffectivePlayerDisplayName = log.EffectivePlayerDisplayName,
                EffectiveAccountType = log.EffectiveAccountType,
                EffectiveCompanyId = log.EffectiveCompanyId,
                EffectiveCompanyName = log.EffectiveCompanyName,
                GraphQlOperationName = log.GraphQlOperationName,
                MutationSummary = log.MutationSummary,
                ResponseStatusCode = log.ResponseStatusCode,
                RecordedAtUtc = log.RecordedAtUtc,
            }).ToList(),
            RealWorldBillionaires = billionaireBenchmarks
                .Select(item => new RealWorldBillionaireAdminRecord
                {
                    Id = item.Id,
                    Rank = item.Rank,
                    Name = item.Name,
                    WealthUsd = item.WealthUsd,
                    UpdatedAtUtc = item.UpdatedAtUtc,
                })
                .ToList(),
        };
    }

    private static GameAdminPlayerSummary ToGameAdminPlayerSummary(
        Player player,
        IReadOnlyDictionary<Guid, decimal> personalCashByPlayerId,
        CompanyValuation valuation,
        IReadOnlyDictionary<Guid, decimal>? totalCompanyEquityByPlayerId = null,
        IReadOnlyDictionary<Guid, List<string>>? cityNamesByPlayerId = null)
    {
        return new GameAdminPlayerSummary
        {
            Id = player.Id,
            Email = player.Email,
            DisplayName = player.DisplayName,
            Role = player.Role,
            IsInvisibleInChat = player.IsInvisibleInChat,
            CreatedAtUtc = player.CreatedAtUtc,
            LastLoginAtUtc = player.LastLoginAtUtc,
            PersonalCash = PersonalBankAccountService.GetGrossCash(player, personalCashByPlayerId),
            TotalCompanyCash = player.Companies.Sum(company => valuation.Cash(company.BankAccounts, CompanyMoney.Usd)),
            TotalCompanyEquity = totalCompanyEquityByPlayerId?.GetValueOrDefault(player.Id)
                ?? player.Companies.Sum(company => valuation.Cash(company.BankAccounts, CompanyMoney.Usd)),
            CompanyCount = player.Companies.Count,
            CityNames = cityNamesByPlayerId?.GetValueOrDefault(player.Id)?.ToList() ?? [],
            Companies = player.Companies
                .OrderBy(company => company.Name)
                .Select(company => new GameAdminCompanySummary
                {
                    Id = company.Id,
                    Name = company.Name,
                    Cash = valuation.Cash(company.BankAccounts, CompanyMoney.Usd),
                })
                .ToList(),
        };
    }

    private static List<GameAdminMoneyInflowSummary> BuildInflowSummaries(IReadOnlyCollection<LedgerEntry> recentLedgerEntries)
    {
        var descriptions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [LedgerCategory.Revenue] = "Revenue earned from selling goods into the public market.",
            [LedgerCategory.MediaHouseIncome] = "Advertising income flowing into media businesses.",
            [LedgerCategory.RentIncome] = "Lease income flowing from property tenants.",
            [LedgerCategory.LoanOrigination] = "New borrowed cash entering company treasuries.",
        };

        return recentLedgerEntries
            .Where(entry => entry.Amount > 0m && descriptions.ContainsKey(entry.Category))
            .GroupBy(entry => entry.Category)
            .Select(group => new GameAdminMoneyInflowSummary
            {
                Category = group.Key,
                Amount = group.Sum(entry => entry.Amount),
                Description = descriptions[group.Key],
            })
            .OrderByDescending(summary => summary.Amount)
            .ToList();
    }

    private static List<GameAdminShippingCostSummary> BuildShippingCostSummaries(
        IReadOnlyCollection<LedgerEntry> recentLedgerEntries,
        IReadOnlyCollection<Company> companies)
    {
        var companyNameById = companies.ToDictionary(company => company.Id, company => company.Name);

        return recentLedgerEntries
            .Where(entry => entry.Category == LedgerCategory.ShippingCost && entry.Amount < 0m)
            .GroupBy(entry => entry.CompanyId)
            .Select(group => new GameAdminShippingCostSummary
            {
                CompanyId = group.Key,
                CompanyName = companyNameById.GetValueOrDefault(group.Key, "Unknown company"),
                Amount = Math.Abs(group.Sum(entry => entry.Amount)),
                EntryCount = group.Count(),
            })
            .OrderByDescending(summary => summary.Amount)
            .ThenBy(summary => summary.CompanyName)
            .ToList();
    }

    private static List<GameAdminMultiAccountAlert> BuildMultiAccountAlerts(
        IReadOnlyCollection<Player> players,
        IReadOnlyCollection<Company> companies,
        IReadOnlyCollection<Loan> loans,
        IReadOnlyCollection<Shareholding> shareholdings,
        IReadOnlyDictionary<Guid, decimal> personalCashByPlayerId,
        CompanyValuation valuation)
    {
        var playersById = players.ToDictionary(player => player.Id);
        var companiesById = companies.ToDictionary(company => company.Id);
        var alerts = new List<GameAdminMultiAccountAlert>();

        foreach (var loan in loans.Where(loan => loan.RemainingPrincipal > 0m && loan.Status != LoanStatus.Repaid))
        {
            if (!companiesById.TryGetValue(loan.BorrowerCompanyId, out var borrowerCompany)
                || !companiesById.TryGetValue(loan.LenderCompanyId, out var lenderCompany)
                || borrowerCompany.PlayerId == lenderCompany.PlayerId
                || !playersById.TryGetValue(borrowerCompany.PlayerId, out var borrowerPlayer)
                || !playersById.TryGetValue(lenderCompany.PlayerId, out var lenderPlayer))
            {
                continue;
            }

            var confidenceScore = loan.AnnualInterestRatePercent <= 2m
                ? 0.95m
                : loan.AnnualInterestRatePercent <= 5m
                    ? 0.75m
                    : 0.5m;

            alerts.Add(new GameAdminMultiAccountAlert
            {
                Reason = "Cross-player loan exposure",
                ExposureAmount = loan.RemainingPrincipal,
                ConfidenceScore = confidenceScore,
                SupportingEntityType = "LOAN",
                SupportingEntityName = $"{lenderCompany.Name} → {borrowerCompany.Name}",
                PrimaryPlayer = ToGameAdminPlayerSummary(lenderPlayer, personalCashByPlayerId, valuation),
                RelatedPlayer = ToGameAdminPlayerSummary(borrowerPlayer, personalCashByPlayerId, valuation),
            });
        }

        foreach (var holding in shareholdings)
        {
            if (!companiesById.TryGetValue(holding.CompanyId, out var targetCompany) || targetCompany.TotalSharesIssued <= 0m)
            {
                continue;
            }

            Player? ownerPlayer = null;
            if (holding.OwnerPlayerId.HasValue)
            {
                playersById.TryGetValue(holding.OwnerPlayerId.Value, out ownerPlayer);
            }
            else if (holding.OwnerCompanyId.HasValue
                && companiesById.TryGetValue(holding.OwnerCompanyId.Value, out var ownerCompany)
                && playersById.TryGetValue(ownerCompany.PlayerId, out var ownerCompanyPlayer))
            {
                ownerPlayer = ownerCompanyPlayer;
            }

            if (ownerPlayer is null || ownerPlayer.Id == targetCompany.PlayerId || !playersById.TryGetValue(targetCompany.PlayerId, out var targetPlayer))
            {
                continue;
            }

            var ownershipRatio = holding.ShareCount / targetCompany.TotalSharesIssued;
            if (ownershipRatio < 0.2m)
            {
                continue;
            }

            alerts.Add(new GameAdminMultiAccountAlert
            {
                Reason = "Cross-player equity concentration",
                ExposureAmount = decimal.Round(ownershipRatio * 100m, 2, MidpointRounding.AwayFromZero),
                ConfidenceScore = Math.Clamp(0.55m + ownershipRatio, 0m, 0.99m),
                SupportingEntityType = "SHAREHOLDING",
                SupportingEntityName = $"{targetCompany.Name} ({decimal.Round(ownershipRatio * 100m, 1, MidpointRounding.AwayFromZero)}% stake)",
                PrimaryPlayer = ToGameAdminPlayerSummary(ownerPlayer, personalCashByPlayerId, valuation),
                RelatedPlayer = ToGameAdminPlayerSummary(targetPlayer, personalCashByPlayerId, valuation),
            });
        }

        return alerts
            .OrderByDescending(alert => alert.ConfidenceScore)
            .ThenByDescending(alert => alert.ExposureAmount)
            .Take(12)
            .ToList();
    }
}
