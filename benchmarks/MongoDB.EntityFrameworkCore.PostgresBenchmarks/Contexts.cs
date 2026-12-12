using Couchbase.EntityFrameworkCore.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.ValueGeneration;
using Microsoft.Extensions.DependencyInjection;
using MySql.EntityFrameworkCore.Extensions;
using MySql.EntityFrameworkCore.Metadata;

namespace MongoDB.EntityFrameworkCore.Benchmarks;

// The shared model plus client-assigned keys 1, 2, 3, ... so that MongoDB and Postgres are seeded with identical data. Owned types map
// by each provider's convention: embedded documents on MongoDB; on Postgres, columns on the owner (references) and child tables
// (collections).
public class ComparisonDbContext(DbContextOptions options) : BenchmarkDbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(t => !t.IsOwned()).ToList())
        {
            var id = modelBuilder.Entity(entityType.ClrType).Property("Id").ValueGeneratedOnAdd().HasValueGenerator<SequentialKeyGenerator>();

            // Keys 1, 2, 3, ... repeat across entity types, and a Cosmos container is one id space: one container per type, as relational
            // databases have one table per type. (Owned types stay embedded in their owner's document.)
            if (Database.IsCosmos())
                modelBuilder.Entity(entityType.ClrType).ToContainer(entityType.ClrType.Name);

            // An identity column refuses explicit values, and a client-assigned key is how every provider gets the same keys.
            if (Database.IsSqlServer())
                id.Metadata.SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None);
        }

        // Couchbase has no default keyspace for an entity: each one needs a collection of its own, in the context's bucket and scope.
        if (Database.ProviderName?.StartsWith("Couchbase", StringComparison.Ordinal) == true)
        {
            modelBuilder.Entity<FlatItem>().ToCouchbaseCollection(this, "FlatItem");
            modelBuilder.Entity<Review>().ToCouchbaseCollection(this, "Review");
            modelBuilder.Entity<Product>().ToCouchbaseCollection(this, "Product");
            modelBuilder.Entity<Account>().ToCouchbaseCollection(this, "Account");
            modelBuilder.Entity<Order>().ToCouchbaseCollection(this, "Order");
            modelBuilder.Entity<WideEntity>().ToCouchbaseCollection(this, "WideEntity");
            modelBuilder.Entity<MediumEntity>().ToCouchbaseCollection(this, "MediumEntity");
            modelBuilder.Entity<Category>().ToCouchbaseCollection(this, "Category");
            modelBuilder.Entity<Author>().ToCouchbaseCollection(this, "Author");
            modelBuilder.Entity<Article>().ToCouchbaseCollection(this, "Article");
        }

        // The key of an owned collection is (owner key, shadow Id). Databases that cannot generate a composite key (SQLite) leave Id
        // null, so every provider gets it from the same client-side generator: it only affects inserts.
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(t => t.IsOwned()))
        {
            if (entityType.FindProperty("Id") is { } id && id.IsShadowProperty() && id.ClrType == typeof(int))
            {
                id.SetValueGeneratorFactory((_, _) => new SequentialKeyGenerator());
                id.ValueGenerated = ValueGenerated.OnAdd;

                // The same as for the top-level keys: no identity column.
                if (Database.IsSqlServer())
                    id.SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None);

                // Oracle's MySQL provider makes a generated key AUTO_INCREMENT even inside a composite key, which MySQL rejects ("there
                // can be only one auto column and it must be defined as a key"), so the owned tables cannot be created at all. The key
                // is still assigned by the client generator; only the column's AUTO_INCREMENT is switched off.
                if (Database.ProviderName == OracleMySqlProvider)
                    id.SetValueGenerationStrategy(MySQLValueGenerationStrategy.None);
            }
        }
    }

    private const string OracleMySqlProvider = "MySql.EntityFrameworkCore";
}

// Postgres with Order's owned graph stored as jsonb columns: the closest relational equivalent of the embedded documents.
public sealed class JsonComparisonDbContext(DbContextOptions options) : ComparisonDbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Order>().OwnsOne(o => o.Shipping).ToJson();
        modelBuilder.Entity<Order>().OwnsMany(o => o.Lines).ToJson();
    }
}

public sealed class SequentialKeyGenerator : ValueGenerator<int>
{
    private static readonly Dictionary<Type, int> Last = new();

    // Call before seeding a database so that every database gets the same keys.
    public static void Reset() => Last.Clear();

    public override bool GeneratesTemporaryValues => false;

    public override int Next(EntityEntry entry)
    {
        var type = entry.Metadata.ClrType;
        return Last[type] = Last.GetValueOrDefault(type) + 1;
    }
}

internal static class ContextPool
{
    // The pool behind AddDbContextPool, as in the MongoDB benchmarks, for any of the context types here.
    public static IDbContextFactory<TContext> Create<TContext>(DbContextOptions<TContext> options)
        where TContext : DbContext
        => new ServiceCollection()
            .AddPooledDbContextFactory<TContext>(builder =>
            {
                foreach (var extension in options.Extensions)
                {
                    ((IDbContextOptionsBuilderInfrastructure)builder).AddOrUpdateExtension(extension);
                }
            })
            .BuildServiceProvider()
            .GetRequiredService<IDbContextFactory<TContext>>();
}
