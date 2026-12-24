using Api.Data;
using Api.Engine;
using Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit.Abstractions;

namespace Api.Tests;

/// <summary>
/// Tick benchmark against a real PostgreSQL (EF InMemory cannot judge context load and save cost). Opt in via
/// CAPITALISM_TEST_POSTGRES; scale via TICK_BENCH_SCALE (ci | medium | full, default medium); optional budget via
/// TICK_BENCH_BUDGET_MS (fails when the median tick exceeds it). Prints the per-phase breakdown including the
/// "(context load)" and "(save changes)" entries.
/// </summary>
public sealed class TickPerformancePostgresBenchmarkTests(ITestOutputHelper output)
{
    private const int Seed = 600;
    /// <summary>Five, so the median ignores the one slow save that follows seeding.</summary>
    private const int MeasuredTicks = TickBenchmarkWorld.DueTicks - 1; // one warm-up tick

    private sealed class PostgresFactory(string connectionString) : ApiWebApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            ApplyBaseConfiguration(builder);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<DbContextOptions>();
                services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));
            });
        }
    }

    [PostgresFact]
    public async Task FullTick_OnPostgres_ReportsWhereTheTimeGoes()
    {
        var scale = Environment.GetEnvironmentVariable("TICK_BENCH_SCALE")?.ToLowerInvariant() switch
        {
            "full" => TickBenchmarkScale.Full,
            "ci" => TickBenchmarkScale.Ci,
            _ => TickBenchmarkScale.Medium,
        };
        var database = $"cap_bench_{Guid.NewGuid():N}";
        var connectionString = new NpgsqlConnectionStringBuilder(PostgresFactAttribute.ConnectionString) { Database = database, Pooling = true }.ConnectionString;

        try
        {
            await using (var creator = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options))
            {
                await creator.GetService<IRelationalDatabaseCreator>().CreateAsync(); // the host then applies the real migrations
            }

            await using var factory = new PostgresFactory(connectionString);
            using var client = factory.CreateClient(); // boots the host: migrations + seed data on PostgreSQL
            await using (var seedScope = factory.Services.CreateAsyncScope())
            {
                await TickBenchmarkWorld.SeedAsync(seedScope.ServiceProvider.GetRequiredService<AppDbContext>(), scale, Seed);
            }

            await RunTickAsync(factory, new TickTimingRecorder()); // warm-up
            var recorder = new TickTimingRecorder(capacity: MeasuredTicks, phaseBudgetMs: 100);
            var totals = new List<long>();
            for (var i = 0; i < MeasuredTicks; i++)
            {
                await RunTickAsync(factory, recorder);
                var tick = recorder.Summarize();
                totals.Add(tick.LastTotalMs);
                var slowest = string.Join(", ", tick.Phases.OrderByDescending(phase => phase.LastMs).Take(3).Select(phase => $"{phase.Name}={phase.LastMs}"));
                output.WriteLine($"Measured tick {i + 1}: {tick.LastTotalMs} ms ({slowest})");
            }

            var summary = recorder.Summarize();
            var medianMs = totals.Order().ElementAt(totals.Count / 2);
            await using (var sizeScope = factory.Services.CreateAsyncScope())
            {
                var sizeDb = sizeScope.ServiceProvider.GetRequiredService<AppDbContext>();
                output.WriteLine($"PostgreSQL scale: {scale.Players} players, {await sizeDb.Buildings.CountAsync()} buildings, {await sizeDb.BuildingUnits.CountAsync()} units");
            }
            output.WriteLine($"Measured {summary.SampledTicks} ticks: avg {summary.AverageTotalMs:F0} ms, median {medianMs} ms, max {summary.MaxTotalMs} ms");
            foreach (var phase in summary.Phases.Take(20))
            {
                output.WriteLine($"  {phase.Name,-32} avg {phase.AverageMs,8:F0} ms   max {phase.MaxMs,6} ms");
            }

            await using (var reportScope = factory.Services.CreateAsyncScope())
            {
                var reportDb = reportScope.ServiceProvider.GetRequiredService<AppDbContext>();
                var lastTick = await reportDb.GameStates.AsNoTracking().OrderBy(g => g.Id).Select(g => g.CurrentTick).FirstAsync();
                var rows = await reportDb.LedgerEntries.AsNoTracking().Where(e => e.RecordedAtTick == lastTick)
                    .GroupBy(e => e.Category).Select(g => new { Category = g.Key, Count = g.Count() }).ToListAsync();
                output.WriteLine($"Ledger rows written in tick {lastTick}: {rows.Sum(r => r.Count)} ({string.Join(", ", rows.OrderByDescending(r => r.Count).Take(8).Select(r => $"{r.Category}={r.Count}"))})");
            }

            await using (var checkScope = factory.Services.CreateAsyncScope())
            {
                await TickBenchmarkWorld.AssertContractsDidWorkAsync(checkScope.ServiceProvider.GetRequiredService<AppDbContext>());
            }

            if (long.TryParse(Environment.GetEnvironmentVariable("TICK_BENCH_BUDGET_MS"), out var budgetMs))
            {
                Assert.True(medianMs <= budgetMs, $"Median tick {medianMs} ms exceeds {budgetMs} ms on PostgreSQL.");
                // The median alone would pass a phase that is very slow only on some ticks. The first is left out: it follows seeding.
                var slowestMs = totals.Skip(1).Max();
                Assert.True(slowestMs <= 2 * budgetMs, $"Slowest tick {slowestMs} ms exceeds {2 * budgetMs} ms on PostgreSQL.");
            }
            else
            {
                Assert.True(summary.AverageTotalMs > 0);
            }
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var cleanup = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString).Options);
            await cleanup.Database.EnsureDeletedAsync();
        }
    }

    private static async Task RunTickAsync(ApiWebApplicationFactory factory, TickTimingRecorder recorder)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var phases = scope.ServiceProvider.GetRequiredService<IEnumerable<ITickPhase>>();
        await new TickProcessor(db, phases, NullLogger<TickProcessor>.Instance, recorder).ProcessTickAsync();
    }
}
