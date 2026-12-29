using System.Diagnostics;
using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Configuration;
using Api.Engine;
using Api.Types;
using Microsoft.Extensions.Options;

namespace Api.Utilities;

public interface IMasterGameAdministrationService
{
    Task<MasterGameAdministrationAccessSnapshot> GetGameAdministrationAccessAsync(string email, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GlobalGameAdminGrantSummary>> GetGlobalGameAdminGrantsAsync(string requesterEmail, CancellationToken cancellationToken = default);

    Task<GlobalGameAdminGrantSummary> AssignGlobalGameAdminAsync(string requesterEmail, string targetEmail, CancellationToken cancellationToken = default);

    Task RemoveGlobalGameAdminAsync(string requesterEmail, string targetEmail, CancellationToken cancellationToken = default);

    Task<GameNewsFeedResult> GetGameNewsFeedAsync(string? playerEmail, bool includeDrafts, string? requesterEmail, CancellationToken cancellationToken = default);

    Task MarkGameNewsReadAsync(string playerEmail, IReadOnlyCollection<Guid> entryIds, CancellationToken cancellationToken = default);
    
    Task<int> MarkAllGameNewsReadAsync(string playerEmail, CancellationToken cancellationToken = default);

    Task<GameNewsEntryResult> UpsertGameNewsEntryAsync(
        string requesterEmail,
        Guid? entryId,
        string entryType,
        string status,
        IReadOnlyList<GameNewsLocalizationInput> localizations,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TutorialBountyStatusResult>> GetTutorialBountyStatusesAsync(
        string playerEmail,
        CancellationToken cancellationToken = default);
}

public sealed record MasterGameAdministrationAccessSnapshot(
    bool HasGlobalAdminRole,
    bool IsRootAdministrator,
    bool CanAccessEveryGameDashboard);

public sealed partial class MasterGameAdministrationService(
    IHttpClientFactory httpClientFactory,
    IOptions<MasterServerRegistrationOptions> options) : IMasterGameAdministrationService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    // Master calls are made by actions that hold off the tick, so a hung master must not be waited on for long.
    private static readonly TimeSpan MasterCallLimit = TimeSpan.FromSeconds(10);
    // Any signed-in player can cause an access lookup while the gate is held, so there it waits even less.
    private static readonly TimeSpan AccessLookupLimit = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PublishLimit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan AccessReuse = TimeSpan.FromSeconds(5);
    private readonly ConcurrentDictionary<string, AccessLookup> _accessLookups = new(StringComparer.OrdinalIgnoreCase);

    private sealed record AccessLookup(Task<MasterGameAdministrationAccessSnapshot> Task)
    {
        public long? FinishedAt { get; set; }
    }

    // An admin action holds off the tick while it asks, so fields that repeat it share one answer, a failure included.
    // Only briefly: a long-lived connection must notice a revoked role and a master server that is back.
    public Task<MasterGameAdministrationAccessSnapshot> GetGameAdministrationAccessAsync(
        string email,
        CancellationToken cancellationToken = default)
    {
        if (_accessLookups.TryGetValue(email, out var known)
            && !known.Task.IsCanceled
            && (known.FinishedAt is not { } finished || Stopwatch.GetElapsedTime(finished) < AccessReuse))
        {
            return known.Task;
        }

        var lookup = new AccessLookup(LookUpAccessAsync(email, cancellationToken));
        _accessLookups[email] = lookup;
        _ = lookup.Task.ContinueWith(_ => lookup.FinishedAt = Stopwatch.GetTimestamp(), TaskContinuationOptions.ExecuteSynchronously);
        return lookup.Task;
    }

    private async Task<MasterGameAdministrationAccessSnapshot> LookUpAccessAsync(string email, CancellationToken cancellationToken)
    {
        if (!options.Value.IsConfigured())
        {
            return new MasterGameAdministrationAccessSnapshot(false, false, false);
        }

        var payload = await SendGraphQlAsync<GetGameAdministrationAccessResponse>(
            """
            query Access($input: GetGameAdministrationAccessInput!) {
              gameAdministrationAccess(input: $input) {
                hasGlobalAdminRole
                isRootAdministrator
                canAccessEveryGameDashboard
              }
            }
            """,
            new
            {
                input = BuildServiceInput(new
                {
                    email,
                })
            },
            cancellationToken,
            TickGate.IsHeldByCurrentAction ? AccessLookupLimit : MasterCallLimit);

        return new MasterGameAdministrationAccessSnapshot(
            payload.GameAdministrationAccess.HasGlobalAdminRole,
            payload.GameAdministrationAccess.IsRootAdministrator,
            payload.GameAdministrationAccess.CanAccessEveryGameDashboard);
    }

    public async Task<IReadOnlyList<GlobalGameAdminGrantSummary>> GetGlobalGameAdminGrantsAsync(
        string requesterEmail,
        CancellationToken cancellationToken = default)
    {
        if (!options.Value.IsConfigured())
        {
            return [];
        }

        var payload = await SendGraphQlAsync<GetGlobalGameAdminGrantsResponse>(
            """
            query Grants($input: GetGlobalGameAdminGrantsInput!) {
              globalGameAdminGrants(input: $input) {
                id
                email
                grantedByEmail
                grantedAtUtc
                updatedAtUtc
              }
            }
            """,
            new
            {
                input = BuildServiceInput(new
                {
                    requesterEmail,
                })
            },
            cancellationToken);

        return payload.GlobalGameAdminGrants;
    }

    public async Task<GlobalGameAdminGrantSummary> AssignGlobalGameAdminAsync(
        string requesterEmail,
        string targetEmail,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();

        var payload = await SendGraphQlAsync<AssignGlobalGameAdminResponse>(
            """
            mutation Assign($input: GlobalGameAdminGrantInput!) {
              assignGlobalGameAdmin(input: $input) {
                id
                email
                grantedByEmail
                grantedAtUtc
                updatedAtUtc
              }
            }
            """,
            new
            {
                input = BuildServiceInput(new
                {
                    requesterEmail,
                    targetEmail,
                })
            },
            cancellationToken);

        return payload.AssignGlobalGameAdmin;
    }

    public async Task RemoveGlobalGameAdminAsync(
        string requesterEmail,
        string targetEmail,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();

        await SendGraphQlAsync<RemoveGlobalGameAdminResponse>(
            """
            mutation Remove($input: GlobalGameAdminGrantInput!) {
              removeGlobalGameAdmin(input: $input)
            }
            """,
            new
            {
                input = BuildServiceInput(new
                {
                    requesterEmail,
                    targetEmail,
                })
            },
            cancellationToken);
    }

    public async Task<GameNewsFeedResult> GetGameNewsFeedAsync(
        string? playerEmail,
        bool includeDrafts,
        string? requesterEmail,
        CancellationToken cancellationToken = default)
    {
        if (!options.Value.IsConfigured())
        {
            return new GameNewsFeedResult();
        }

        var payload = await SendGraphQlAsync<GetGameNewsFeedResponse>(
            """
            query Feed($input: GetGameNewsFeedInput!) {
              gameNewsFeed(input: $input) {
                unreadCount
                items {
                  id
                  entryType
                  status
                  targetServerKey
                  createdByEmail
                  updatedByEmail
                  createdAtUtc
                  updatedAtUtc
                  publishedAtUtc
                  isRead
                  localizations {
                    locale
                    title
                    summary
                    htmlContent
                  }
                }
              }
            }
            """,
            new
            {
                input = BuildServiceInput(new
                {
                    playerEmail,
                    includeDrafts,
                    limit = 100,
                })
            },
            cancellationToken);

        return payload.GameNewsFeed;
    }

    public async Task MarkGameNewsReadAsync(
        string playerEmail,
        IReadOnlyCollection<Guid> entryIds,
        CancellationToken cancellationToken = default)
    {
        if (!options.Value.IsConfigured() || entryIds.Count == 0)
        {
            return;
        }

        await SendGraphQlAsync<MarkGameNewsReadResponse>(
            """
            mutation MarkRead($input: MarkGameNewsReadInput!) {
              markGameNewsRead(input: $input)
            }
            """,
            new
            {
                input = BuildServiceInput(new
                {
                    playerEmail,
                    entryIds,
                })
            },
            cancellationToken);
    }
    
    public async Task<int> MarkAllGameNewsReadAsync(
        string playerEmail,
        CancellationToken cancellationToken = default)
    {
        if (!options.Value.IsConfigured())
        {
            return 0;
        }

        var payload = await SendGraphQlAsync<MarkAllGameNewsReadResponse>(
            """
            mutation MarkAllRead($input: MarkAllGameNewsReadInput!) {
              markAllGameNewsRead(input: $input)
            }
            """,
            new
            {
                input = BuildServiceInput(new
                {
                    playerEmail,
                })
            },
            cancellationToken);

        return payload.MarkAllGameNewsRead;
    }

    public async Task<GameNewsEntryResult> UpsertGameNewsEntryAsync(
        string requesterEmail,
        Guid? entryId,
        string entryType,
        string status,
        IReadOnlyList<GameNewsLocalizationInput> localizations,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();

        var payload = await SendGraphQlAsync<UpsertGameNewsEntryResponse>(
            """
            mutation Upsert($input: UpsertGameNewsEntryInput!) {
              upsertGameNewsEntry(input: $input) {
                id
                entryType
                status
                targetServerKey
                createdByEmail
                updatedByEmail
                createdAtUtc
                updatedAtUtc
                publishedAtUtc
                isRead
                localizations {
                  locale
                  title
                  summary
                  htmlContent
                }
              }
            }
            """,
            new
            {
                input = BuildServiceInput(new
                {
                    entryId,
                    entryType,
                    status,
                    localizations,
                })
            },
            cancellationToken,
            // Publishing is not idempotent, so it gets time to finish; only the news of a closing shard is sent under the gate.
            string.Equals(requesterEmail, GameConstants.SystemRequesterEmail, StringComparison.OrdinalIgnoreCase) && entryType == "CHANGELOG"
                ? MasterCallLimit
                : PublishLimit);

        return payload.UpsertGameNewsEntry;
    }

    public async Task<IReadOnlyList<TutorialBountyStatusResult>> GetTutorialBountyStatusesAsync(
        string playerEmail,
        CancellationToken cancellationToken = default)
    {
        if (!options.Value.IsConfigured())
        {
            return [];
        }

        var payload = await SendGraphQlAsync<GetTutorialBountyStatusesResponse>(
            """
            query TutorialBounties($input: GetTutorialBountyStatusesInput!) {
              tutorialBountyStatuses(input: $input) {
                milestone
                bountyCode
                isAwarded
                awardedAtUtc
                rewardPoints
              }
            }
            """,
            new
            {
                input = BuildServiceInput(new
                {
                    playerEmail,
                })
            },
            cancellationToken);

        return payload.TutorialBountyStatuses;
    }

    private object BuildServiceInput(object payload)
    {
        var source = payload
            .GetType()
            .GetProperties()
            .ToDictionary(property => property.Name, property => property.GetValue(payload));

        source["registrationKey"] = options.Value.RegistrationKey;
        source["serverKey"] = options.Value.ServerKey;
        return source;
    }

    private void EnsureConfigured()
    {
        if (!options.Value.IsConfigured())
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("The master game-administration service is not configured for this shard.")
                    .SetCode("MASTER_SERVER_UNAVAILABLE")
                    .Build());
        }
    }

    private async Task<TData> SendGraphQlAsync<TData>(
        string query,
        object variables,
        CancellationToken cancellationToken,
        TimeSpan? timeLimit = null)
    {
        var client = httpClientFactory.CreateClient("master-server");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeLimit ?? MasterCallLimit);
        GraphQlResponse<TData> graphQlResponse;
        try
        {
            using var response = await client.PostAsJsonAsync(
                options.Value.ApiUrl,
                new GraphQlRequest
                {
                    Query = query,
                    Variables = variables,
                },
                limit.Token);

            response.EnsureSuccessStatusCode();

            graphQlResponse = await response.Content.ReadFromJsonAsync<GraphQlResponse<TData>>(JsonOptions, limit.Token)
                ?? throw new InvalidOperationException("Master API returned an empty response.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Callers treat this like an unreachable master.
            throw new HttpRequestException("The master server did not answer in time.");
        }

        if (graphQlResponse.Errors is { Count: > 0 })
        {
            var firstError = graphQlResponse.Errors[0];
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage(firstError.Message)
                    .SetCode(firstError.Extensions?.Code ?? "MASTER_API_ERROR")
                    .Build());
        }

        return graphQlResponse.Data
            ?? throw new InvalidOperationException("Master API returned no data.");
    }
}


public sealed class TutorialBountyStatusResult
{
    public string Milestone { get; init; } = string.Empty;

    public string BountyCode { get; init; } = string.Empty;

    public bool IsAwarded { get; init; }

    public DateTime? AwardedAtUtc { get; init; }

    public decimal RewardPoints { get; init; }
}
