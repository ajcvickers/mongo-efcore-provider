using BenchmarkDotNet.Attributes;
using Microsoft.EntityFrameworkCore;

namespace MongoDB.EntityFrameworkCore.Benchmarks;

// Every shape on every provider that ran it correctly in the probe (Probe.cs). Failures are not benchmarked: they are in
// failures.csv. There is no baseline method: ratios are computed afterwards (prepare_data.py), against any provider.
[Config(typeof(BenchmarkConfig))]
public class ComparisonBenchmarks
{
    public IEnumerable<object[]> Cases() => Probe.Passed().Select(c => new object[] { c.Provider, c.Shape });

    [GlobalSetup]
    public void Setup() => Databases.Seed();

    [Benchmark]
    [ArgumentsSource(nameof(Cases))]
    public int Query(string provider, Shape shape)
    {
        using var ctx = Databases.Create(provider);
        return shape.Query(ctx);
    }
}

// The ToListAsync versions of three headline queries: what most applications call, and the only form a provider that refuses synchronous
// I/O (Couchbase) can run. Each provider runs them once in the probe (AsyncOperations.Probe) and is timed only where that was right.
public static class AsyncOperations
{
    public static readonly Dictionary<string, Func<BenchmarkDbContext, Task<int>>> All = new()
    {
        ["WhereToList"] = async ctx => (await ctx.FlatItems.AsNoTracking().Where(f => f.Active).ToListAsync()).Count,
        ["WholeEntityToList"] = async ctx => (await ctx.FlatItems.AsNoTracking().ToListAsync()).Count,
        ["ReferenceInclude"] = async ctx => (await ctx.Reviews.AsNoTracking().Include(r => r.Product).ToListAsync()).Count
    };
}

[Config(typeof(BenchmarkConfig))]
public class AsyncComparisonBenchmarks
{
    public IEnumerable<object[]> Cases() => Probe.AsyncResults.Where(r => r.Status == "ok").Select(r => new object[] { r.Provider, r.Shape });

    [GlobalSetup]
    public void Setup() => Databases.Seed();

    [Benchmark]
    [ArgumentsSource(nameof(Cases))]
    public async Task<int> QueryAsync(string provider, string operation)
    {
        await using var ctx = Databases.Create(provider);
        return await AsyncOperations.All[operation](ctx);
    }
}
