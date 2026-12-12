using BenchmarkDotNet.Running;
using MongoDB.EntityFrameworkCore.Benchmarks;

try
{
    // BENCH_PROVIDERS=Mongo,Postgres,... limits the run; --verify seeds and probes only; --show <Shape> logs each provider's commands.
    if (args.Contains("--verify"))
        return Verify.Run(args);

    // Remaining args (--filter, --job, ...) go to BenchmarkDotNet. --async selects the async class.
    var type = args.Contains("--async") ? typeof(AsyncComparisonBenchmarks) : typeof(ComparisonBenchmarks);

    Databases.Seed();
    Probe.Run();
    BenchmarkSwitcher.FromTypes([type]).Run(args.Where(a => a is not "--async").ToArray());
    return 0;
}
finally
{
    Databases.Drop();
}
