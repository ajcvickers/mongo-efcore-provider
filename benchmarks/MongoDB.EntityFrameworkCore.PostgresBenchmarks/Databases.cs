using System.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace MongoDB.EntityFrameworkCore.Benchmarks;

// The databases under test, seeded once per process and shared by every benchmark case (the in-process toolchain runs them all here).
// A provider that cannot be reached or seeded is recorded and left out; it never stops the others.
internal static class Databases
{
    public const int N = 10_000;

    public static readonly string Name = "ef_bench_" + Guid.NewGuid().ToString("N");

    private static readonly Dictionary<string, Func<BenchmarkDbContext>> Contexts = new();
    private static bool _seeded;

    // Providers that seeded (at least the first stage), in registry order.
    public static IEnumerable<DbProvider> Available => Providers.Selected().Where(p => Contexts.ContainsKey(p.Name));

    public static BenchmarkDbContext Create(string provider) => Contexts[provider]();

    public static void Seed()
    {
        if (_seeded)
            return;

        foreach (var provider in Providers.Selected())
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var create = provider.Build(Name);
                SeedAll(provider, create);
                Contexts[provider.Name] = create;

                if (provider.Analyze is { } analyze)
                {
                    // Statistics are a courtesy: a database that will not refresh them is still measured.
                    try
                    {
                        using var ctx = create();
                        analyze(ctx);
                    }
                    catch (Exception ex)
                    {
                        Failures.SeedStages.Add((provider.Name, "Analyze", Failures.Describe(ex)));
                        Console.WriteLine($"[seed] {provider.Name}: statistics refresh FAILED: {Failures.Describe(ex)}");
                    }
                }

                Console.WriteLine($"[seed] {provider.Name}: done in {watch.Elapsed.TotalSeconds:F1}s");
            }
            catch (Exception ex)
            {
                // Unreachable or unable to create the database: nothing to measure. Probe records every shape as unavailable.
                Failures.Unavailable[provider.Name] = Failures.Describe(ex);
                Console.WriteLine($"[seed] {provider.Name}: UNAVAILABLE after {watch.Elapsed.TotalSeconds:F1}s: {Failures.Describe(ex)}");
                if (Environment.GetEnvironmentVariable("BENCH_TRACE") is not null)
                    Console.WriteLine(ex);
            }
        }

        _seeded = true;
    }

    private static void SeedAll(DbProvider provider, Func<BenchmarkDbContext> create)
    {
        SequentialKeyGenerator.Reset();
        var everything = !provider.OrdersOnly;

        if (provider.Prepare is { } prepare)
        {
            using var ctx = create();
            prepare(ctx);
        }

        // The first stage creates the database: if it fails the provider is unavailable. Later stages that fail are recorded and the
        // shapes over their data then fail the probe (no rows, or an error), so the report says which data is missing.
        // A provider that refuses synchronous I/O is seeded through the asynchronous copy of the seeder.
        var asyncOnly = provider.AsyncOnly;

        if (everything)
        {
            using var ctx = create();
            if (asyncOnly)
                BenchmarkSeederAsync.SeedAsync(ctx, flatCount: N, productCount: 100, reviewCount: N).GetAwaiter().GetResult();
            else
                BenchmarkSeeder.Seed(ctx, flatCount: N, productCount: 100, reviewCount: N);
        }

        Stage(provider, "SeedExtended", () =>
        {
            using var ctx = create();
            var wides = everything ? 5_000 : 0;
            var mediums = everything ? N : 0;
            if (asyncOnly)
                BenchmarkSeederAsync.SeedExtendedAsync(ctx, accountCount: 200, orderCount: N, wideCount: wides, mediumCount: mediums).GetAwaiter().GetResult();
            else
                BenchmarkSeeder.SeedExtended(ctx, accountCount: 200, orderCount: N, wideCount: wides, mediumCount: mediums);
        }, first: !everything);

        if (everything)
            Stage(provider, "SeedIncludes", () =>
            {
                using var ctx = create();
                if (asyncOnly)
                    BenchmarkSeederAsync.SeedIncludesAsync(ctx, categoryCount: 100, authorCount: 500, articleCount: N).GetAwaiter().GetResult();
                else
                    BenchmarkSeeder.SeedIncludes(ctx, categoryCount: 100, authorCount: 500, articleCount: N);
            });
    }

    private static void Stage(DbProvider provider, string stage, Action seed, bool first = false)
    {
        try
        {
            seed();
        }
        catch (Exception ex) when (!first)
        {
            Failures.SeedStages.Add((provider.Name, stage, Failures.Describe(ex)));
            Console.WriteLine($"[seed] {provider.Name}: {stage} FAILED: {Failures.Describe(ex)}");
        }
    }

    public static void Drop()
    {
        if (!_seeded)
            return;

        foreach (var provider in Providers.Selected().Where(p => p.Cleanup is not null))
        {
            try
            {
                provider.Cleanup!(Name);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[drop] {provider.Name} cleanup: {Failures.Describe(ex)}");
            }
        }

        foreach (var (name, create) in Contexts)
        {
            try
            {
                using var ctx = create();
                ctx.Database.EnsureDeleted();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[drop] {name}: {Failures.Describe(ex)}");
            }
        }

        _seeded = false;
    }
}
