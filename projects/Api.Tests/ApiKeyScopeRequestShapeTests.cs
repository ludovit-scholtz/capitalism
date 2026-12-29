using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Security;
using Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

/// <summary>A key's limits hold however the request is written or sent.</summary>
public sealed class ApiKeyScopeRequestShapeTests : IAsyncLifetime
{
    private readonly ApiWebApplicationFactory _factory = new();
    private readonly Guid _allowedCompany = Guid.NewGuid();
    private readonly Guid _otherCompany = Guid.NewGuid();
    private HttpClient _client = null!;
    private string _readOnlyKey = null!;
    private string _boundKey = null!;
    private string _token = null!;

    public async Task InitializeAsync()
    {
        _client = _factory.CreateClient();
        var registered = await PostAsync(
            "mutation($input: RegisterInput!) { register(input: $input) { token player { id } } }",
            new { input = new { email = $"shape-{Guid.NewGuid():N}@test.com", displayName = "Shape", password = "TestPass123!" } });
        var token = registered.Body.GetProperty("data").GetProperty("register").GetProperty("token").GetString()!;
        _token = token;
        var playerId = registered.Body.GetProperty("data").GetProperty("register").GetProperty("player").GetProperty("id").GetGuid();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Api.Data.AppDbContext>();
            db.Companies.Add(new Api.Data.Entities.Company { Id = _allowedCompany, PlayerId = playerId, Name = "Allowed", FoundedAtUtc = DateTime.UtcNow });
            db.Companies.Add(new Api.Data.Entities.Company { Id = _otherCompany, PlayerId = playerId, Name = "Other", FoundedAtUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        _readOnlyKey = await KeyAsync(token, [ApiKeyScopes.ReadOnly], []);
        _boundKey = await KeyAsync(token, [ApiKeyScopes.BotOnly, ApiKeyScopes.CompanyBound], [_allowedCompany]);
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private async Task<string> KeyAsync(string token, string[] scopes, Guid[] companyIds)
    {
        var result = await PostAsync(
            "mutation($input: GenerateApiKeyInput!) { generateApiKey(input: $input) { plaintextKey } }",
            new { input = new { name = "shape", scopes, companyIds } },
            new AuthenticationHeaderValue("Bearer", token));
        return result.Body.GetProperty("data").GetProperty("generateApiKey").GetProperty("plaintextKey").GetString()!;
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(
        string query, object? variables = null, AuthenticationHeaderValue? auth = null) =>
        await SendAsync(JsonContent.Create(new { query, variables }), auth);

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
        HttpContent content, AuthenticationHeaderValue? auth, string path = "/graphql")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        request.Headers.Authorization = auth;
        request.Headers.Add("GraphQL-Preflight", "1");
        var response = await _client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.StartsWith('{') ? JsonDocument.Parse(text).RootElement.Clone() : default);
    }

    private const string Rename = "updateCompanySettings(input: $input) { id }";

    private object Settings(Guid companyId) => new { companyId, name = "Renamed", citySalarySettings = Array.Empty<object>() };

    [Theory]
    [InlineData("mutation($input: UpdateCompanySettingsInput!) { ... on Mutation { " + Rename + " } }")]
    [InlineData("mutation($input: UpdateCompanySettingsInput!) { ...F } fragment F on Mutation { " + Rename + " }")]
    [InlineData("mutation($input: UpdateCompanySettingsInput!) { __typename ... { ... { " + Rename + " } } }")]
    public async Task Fragments_DoNotHideAMutationFromTheScopes(string query)
    {
        var (status, _) = await PostAsync(query, new { input = Settings(_allowedCompany) }, new("ApiKey", _readOnlyKey));
        Assert.Equal(HttpStatusCode.Forbidden, status);
    }

    [Fact]
    public async Task CompanyBinding_ReadsTheArgumentsThatAreActuallyUsed()
    {
        var auth = new AuthenticationHeaderValue("ApiKey", _boundKey);
        var literal = $"mutation {{ updateCompanySettings(input: {{ companyId: \"{_otherCompany}\", name: \"Taken\", citySalarySettings: [] }}) {{ id }} }}";
        var decoy = new { input = Settings(_allowedCompany), other = Settings(_otherCompany) };
        const string renamed = "mutation($other: UpdateCompanySettingsInput!) { updateCompanySettings(input: $other) { id } }";

        var refused = await PostAsync(literal, decoy, auth);
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Contains("as a variable", refused.Body.ToString());
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Api.Data.AppDbContext>();

            // The in-memory database does not enforce the column length that PostgreSQL does.
            Assert.All(db.PlayerApiKeyAuditLogs.ToList(), log => Assert.True((log.DenialReason?.Length ?? 0) <= 40));
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(renamed, decoy, auth)).Status);

        var honest = await PostAsync("mutation($input: UpdateCompanySettingsInput!) { " + Rename + " }", new { input = Settings(_allowedCompany) }, auth);
        Assert.Equal(HttpStatusCode.OK, honest.Status);
    }

    [Fact]
    public async Task CompanyBinding_DoesNotReachPersonalMoney()
    {
        Guid wallet, savings, companyAccount;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Api.Data.AppDbContext>();
            var playerId = (await db.Companies.FindAsync(_allowedCompany))!.PlayerId;
            Api.Data.Entities.BankAccount Account(Guid? player, Guid? company) => new()
            {
                Id = Guid.NewGuid(),
                AccountNumber = Random.Shared.NextInt64(1_000_000_000_000_000L, 9_999_999_999_999_999L).ToString("D16"),
                CurrencyCode = "USD",
                PlayerId = player,
                CompanyId = company,
                Balance = 100m,
                CreatedAtUtc = DateTime.UtcNow,
            };
            var accounts = new[] { Account(playerId, null), Account(playerId, null), Account(null, _allowedCompany) };
            db.BankAccounts.AddRange(accounts);
            await db.SaveChangesAsync();
            (wallet, savings, companyAccount) = (accounts[0].Id, accounts[1].Id, accounts[2].Id);
        }

        var auth = new AuthenticationHeaderValue("ApiKey", _boundKey);
        const string transfer = "mutation($input: TransferFundsInput!) { transferFunds(input: $input) { amount } }";

        // Both accounts are personal; an unused variable naming a company account must not stand in for them.
        var unused = new { input = new { fromBankAccountId = wallet, toBankAccountId = savings, amount = 1m }, bankAccountId = companyAccount };
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(transfer, unused, auth)).Status);

        var mixed = new { input = new { fromBankAccountId = wallet, toBankAccountId = companyAccount, amount = 1m } };
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(transfer, mixed, auth)).Status);

        var trading = new AuthenticationHeaderValue("ApiKey", await KeyAsync(_token, [ApiKeyScopes.TradingOnly, ApiKeyScopes.CompanyBound], [_allowedCompany]));
        var personalBuy = new { input = new { companyId = _allowedCompany, shareCount = 1m, tradeAccountType = "PERSON" } };
        var buy = await PostAsync("mutation($input: BuySharesInput!) { buyShares(input: $input) { __typename } }", personalBuy, trading);
        Assert.Equal(HttpStatusCode.Forbidden, buy.Status);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("documentId")]
    public async Task ARequestByDocumentId_IsRefused_WithAndWithoutAKey(string property)
    {
        var body = new Dictionary<string, object> { [property] = "0123456789abcdef", ["query"] = "{ me { id } }" };

        var keyed = await SendAsync(JsonContent.Create(body), new("ApiKey", _readOnlyKey));
        var anonymous = await SendAsync(JsonContent.Create(body), null);

        Assert.Equal(HttpStatusCode.Forbidden, keyed.Status);
        Assert.Contains("STORED_DOCUMENT_NOT_SUPPORTED", anonymous.Body.ToString());
    }

    [Fact]
    public async Task OrdinaryExtensionsAndNullIds_AreAccepted()
    {
        var body = new Dictionary<string, object?> { ["query"] = "{ me { id } }", ["extensions"] = new { clientLibrary = "bot" }, ["id"] = null };

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(JsonContent.Create(body), new("ApiKey", _readOnlyKey))).Status);
    }

    [Fact]
    public async Task OtherWaysOfSendingARequest_AreCheckedToo()
    {
        var auth = new AuthenticationHeaderValue("ApiKey", _readOnlyKey);
        const string query = "mutation($input: UpdateCompanySettingsInput!) { " + Rename + " }";
        var variables = new { input = Settings(_allowedCompany) };

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(JsonContent.Create(new { query, variables }), auth, "/graphql/")).Status);

        var multipart = new MultipartFormDataContent
        {
            { new StringContent(JsonSerializer.Serialize(new { query, variables })), "operations" },
            { new StringContent("{}"), "map" },
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(multipart, auth)).Status);

        var reading = await PostAsync("{ me { id } }", auth: auth);
        Assert.Equal(HttpStatusCode.OK, reading.Status);
    }
}
