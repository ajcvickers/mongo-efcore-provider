using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.Benchmarks;

// --verify: seeds, runs every shape once per provider (Probe) and checks that the MongoDB provider translates each one natively
// (under NativeOnly a fallback to the driver's LINQ provider throws), then prints the indexes on each side. With --show <Shape> it
// logs the command each provider receives.
internal static class Verify
{
    public static int Run(string[] args)
    {
        Databases.Seed();
        Probe.Run();

        if (Databases.Available.Any(p => p.Name == "Mongo"))
            CheckNative();

        PrintIndexes();

        if (args.Contains("--show"))
            ShowQueries(args[Array.IndexOf(args, "--show") + 1]);

        return 0;
    }

    private static void CheckNative()
    {
        var nativeOnly = ContextPool.Create(Providers.MongoOptions(Databases.Name, MongoQueryProvider.NativeOnly));
        var problems = 0;
        foreach (var shape in ShapeCatalogue.All)
        {
            try
            {
                using var ctx = nativeOnly.CreateDbContext();
                shape.Query(ctx);
            }
            catch (Exception ex)
            {
                problems++;
                Console.WriteLine($"FALLBACK {shape.Name}: {Failures.Describe(ex)}");
            }
        }

        Console.WriteLine($"{ShapeCatalogue.All.Length} shapes checked against NativeOnly: {problems} fall back to the driver's LINQ provider.");
    }

    private static void PrintIndexes()
    {
        var names = Databases.Available.Select(p => p.Name).ToHashSet();

        if (names.Contains("Mongo"))
        {
            var client = new MongoClient(Environment.GetEnvironmentVariable("MONGODB_URI") ?? "mongodb://localhost:27017");
            var database = client.GetDatabase(Databases.Name);
            foreach (var collection in database.ListCollectionNames().ToList().Order())
            {
                var keys = database.GetCollection<Bson.BsonDocument>(collection).Indexes.List().ToList().Select(i => i["key"].ToString());
                Console.WriteLine($"MONGO INDEXES {collection}: {string.Join(" ", keys)}");
            }
        }

        if (names.Contains("Postgres"))
        {
            using var postgres = Databases.Create("Postgres");
            foreach (var definition in postgres.Database
                         .SqlQueryRaw<string>("""SELECT indexdef AS "Value" FROM pg_indexes WHERE schemaname = 'public' ORDER BY tablename""")
                         .ToList())
            {
                Console.WriteLine($"POSTGRES INDEX {definition}");
            }
        }
    }

    // The commands each provider receives for one shape.
    private static void ShowQueries(string name)
    {
        var shape = ShapeCatalogue.All.Single(s => s.Name == name);

        foreach (var provider in Databases.Available)
        {
            using var pooled = Databases.Create(provider.Name);
            var builder = new DbContextOptionsBuilder();
            foreach (var extension in pooled.GetService<IDbContextOptions>().Extensions)
                ((IDbContextOptionsBuilderInfrastructure)builder).AddOrUpdateExtension(extension);
            builder.LogTo(Console.WriteLine, [DbLoggerCategory.Database.Command.Name]).EnableSensitiveDataLogging();

            Console.WriteLine($"---- {name} on {provider.Name} ({pooled.Database.ProviderName}) ----");
            try
            {
                using var logged = (BenchmarkDbContext)Activator.CreateInstance(pooled.GetType(), builder.Options)!;
                shape.Query(logged);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"FAILED: {Failures.Describe(ex)}");
            }
        }
    }
}
