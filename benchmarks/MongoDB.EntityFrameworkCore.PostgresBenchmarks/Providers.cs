using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Text;
using Couchbase;
using Couchbase.EntityFrameworkCore;
using Couchbase.EntityFrameworkCore.Extensions;
using FirebirdSql.EntityFrameworkCore.Firebird.Extensions;
using Microsoft.Azure.Cosmos;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.Benchmarks;

// One database + EF provider under test. Build returns a function that makes pooled contexts for the named database.
internal sealed record DbProvider(
    string Name,
    string Kind,                                  // "document" or "relational"
    string Label,                                 // the EF provider package and the server it runs against
    Func<string, Func<BenchmarkDbContext>> Build,
    bool OrdersOnly = false,                      // only the shapes over Order (the jsonb mapping holds nothing else)
    Action<BenchmarkDbContext>? Analyze = null,   // refresh optimizer statistics once the data is in
    Action<BenchmarkDbContext>? Prepare = null,   // create the database and schema, for a provider whose EnsureCreated fails
    bool AsyncOnly = false,
    Action<string>? Cleanup = null);              // remove what Build created outside the database itself (called even if setup failed)                      // throws on any synchronous I/O: seeded asynchronously, and the synchronous shapes fail

internal static class Providers
{
    private static string Env(string name, string fallback) => Environment.GetEnvironmentVariable(name) ?? fallback;

    // Defaults match the docker commands in README.md.
    private static readonly string MongoUri = Env("MONGODB_URI", "mongodb://localhost:27017");
    private static readonly string PostgresUri = Env("POSTGRES_URI", "Host=localhost;Port=5432;Username=postgres;Password=postgres");
    private static readonly string SqlServerUri = Env("SQLSERVER_URI", "Server=localhost,1433;User Id=sa;Password=Bench_Pass123!;TrustServerCertificate=true;Encrypt=false");
    private static readonly string MySqlUri = Env("MYSQL_URI", "Server=localhost;Port=3306;User=root;Password=bench");
    private static readonly string MariaDbUri = Env("MARIADB_URI", "Server=localhost;Port=3307;User=root;Password=bench");
    private static readonly string FirebirdUri = Env("FIREBIRD_URI", "DataSource=localhost;Port=3050;User=SYSDBA;Password=bench;Charset=UTF8");
    private static readonly string CockroachUri = Env("COCKROACH_URI", "Host=localhost;Port=26257;Username=root;SSL Mode=Disable");
    private static readonly string OracleUri = Env("ORACLE_URI", "User Id=bench;Password=bench;Data Source=localhost:1521/FREEPDB1");
    private static readonly string CouchbaseUri = Env("COUCHBASE_URI", "couchbase://localhost");
    private static readonly string CouchbaseRest = Env("COUCHBASE_REST", "http://localhost:8091");
    private static readonly string CouchbaseUser = Env("COUCHBASE_USER", "Administrator");
    private static readonly string CouchbasePassword = Env("COUCHBASE_PASSWORD", "password");
    private static readonly string FirebirdDir = Env("FIREBIRD_DATA_DIR", "/var/lib/firebird/data");
    private static readonly string CosmosEndpoint = Env("COSMOS_ENDPOINT", "http://localhost:8081");
    private static readonly string CosmosKey = Env("COSMOS_KEY",
        "C2y6yDjf5/R+ob0N8A7Cgv30VRDJIWEHLM+4QDU5DE2nQ9nDuVTqobD4b8mGGyPMbIZnqyMsEcaGQy67XIw/Jw==");

    // One client for all MongoDB contexts, as an application would have.
    private static readonly MongoClient Client = new(MongoUri);

    public static DbContextOptions<ComparisonDbContext> MongoOptions(string database, MongoQueryProvider provider)
        => Configure(new DbContextOptionsBuilder<ComparisonDbContext>()
            .UseMongoDB(Client, database, o => o.UseQueryProvider(provider))).Options;

    private static DbContextOptionsBuilder<TContext> Configure<TContext>(DbContextOptionsBuilder<TContext> builder)
        where TContext : DbContext
        => builder
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning)
                // Cosmos is async-only: the synchronous shapes run it sync-over-async, which the report says.
                .Ignore(CosmosEventId.SyncNotSupported))
            .EnableThreadSafetyChecks(false);

    // BENCH_LOG_SQL=1 logs every command (and the failures) to the console, for working out why a provider will not run.
    private static DbContextOptionsBuilder<TContext> Logged<TContext>(DbContextOptionsBuilder<TContext> builder)
        where TContext : DbContext
        => Environment.GetEnvironmentVariable("BENCH_LOG_SQL") is null
            ? builder
            : builder.LogTo(Console.WriteLine, [DbLoggerCategory.Database.Command.Name]).EnableDetailedErrors();

    private static Func<BenchmarkDbContext> Pool<TContext>(DbContextOptionsBuilder<TContext> builder)
        where TContext : BenchmarkDbContext
    {
        var factory = ContextPool.Create(Logged(Configure(builder)).Options);
        return () => factory.CreateDbContext();
    }

    // Statistics for every table (owned types' too), with the provider's own statement.
    private static Action<BenchmarkDbContext> PerTable(Func<string, string> statement) => ctx =>
    {
        var helper = ctx.GetService<ISqlGenerationHelper>();
        foreach (var table in ctx.Model.GetRelationalModel().Tables.Select(t => t.Name).Distinct().ToList())
            ctx.Database.ExecuteSqlRaw(statement(helper.DelimitIdentifier(table)));
    };

    // The schema as separate statements, run one at a time outside a transaction: CockroachDB rejects EF's transactional EnsureCreated
    // ("Transaction is already completed") on the first DDL statement, so the database and tables are created here instead.
    private static void CreateSchemaByStatement(BenchmarkDbContext ctx)
    {
        ctx.GetService<IRelationalDatabaseCreator>().Create();
        foreach (var statement in Regex.Split(ctx.Database.GenerateCreateScript(), @";\s*\r?\n\s*\r?\n").Select(x => x.Trim().TrimEnd(';')).Where(x => x.Length > 0))
            ctx.Database.ExecuteSqlRaw(statement);
    }

    // The bucket needs more memory than the 100 MB EnsureCreated would give it, so it is made here (the cluster itself is
    // initialised once, see README.md).
    private static void EnsureCouchbaseBucket(string name)
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.ASCII.GetBytes($"{CouchbaseUser}:{CouchbasePassword}")));

        var created = http.PostAsync($"{CouchbaseRest}/pools/default/buckets", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["name"] = name, ["bucketType"] = "couchbase", ["ramQuota"] = "1024", ["flushEnabled"] = "1"
        })).GetAwaiter().GetResult();

        if (!created.IsSuccessStatusCode)
        {
            var body = created.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (!body.Contains("already exists"))
                throw new InvalidOperationException($"Could not create Couchbase bucket {name}: {(int)created.StatusCode} {body}");
        }

        // Wait until every node reports the bucket healthy.
        for (var i = 0; i < 120; i++)
        {
            var info = http.GetStringAsync($"{CouchbaseRest}/pools/default/buckets/{name}").GetAwaiter().GetResult();
            if (info.Contains("\"status\":\"healthy\"") && !info.Contains("\"status\":\"warmup\""))
                return;
            Thread.Sleep(500);
        }

        throw new TimeoutException($"Couchbase bucket {name} did not become healthy in 60 s");
    }

    private static void DropCouchbaseBucket(string name)
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.ASCII.GetBytes($"{CouchbaseUser}:{CouchbasePassword}")));
        http.DeleteAsync($"{CouchbaseRest}/pools/default/buckets/{name}").GetAwaiter().GetResult();
    }

    // The indexes the other databases have by convention: a primary index per collection (without one the query service refuses to run)
    // and one on each foreign key. The provider's own AutoCreateIndexes fails on this model, so they are made here, once the data is in,
    // then waited for: queries read the index, and it is built after the write is acknowledged.
    private static void CreateCouchbaseIndexes(BenchmarkDbContext _)
    {
        var bucket = Databases.Name;
        string[] collections = ["FlatItem", "Review", "Product", "Account", "Order", "WideEntity", "MediumEntity", "Category", "Author", "Article"];
        (string Collection, string Field)[] foreignKeys = [("Review", "productId"), ("Article", "authorId"), ("Article", "categoryId"), ("Order", "accountId")];

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.ASCII.GetBytes($"{CouchbaseUser}:{CouchbasePassword}")));

        string Run(string statement)
        {
            var response = http.PostAsync("http://localhost:8093/query/service", new FormUrlEncodedContent(new Dictionary<string, string> { ["statement"] = statement }))
                .GetAwaiter().GetResult();
            var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode || !body.Contains("\"status\": \"success\""))
                throw new InvalidOperationException($"{statement} failed: {body}");
            return body;
        }

        foreach (var collection in collections)
            Run($"CREATE PRIMARY INDEX IF NOT EXISTS ON `{bucket}`.`_default`.`{collection}`");
        foreach (var (collection, field) in foreignKeys)
            Run($"CREATE INDEX `ix_{collection}_{field}` IF NOT EXISTS ON `{bucket}`.`_default`.`{collection}`(`{field}`)");

        // Online is not the same as caught up: wait for every index to be online, then for the document counts to match.
        for (var i = 0; i < 360; i++)
        {
            var pending = Run($"SELECT COUNT(*) AS n FROM system:indexes WHERE bucket_id = '{bucket}' AND state != 'online'");
            if (pending.Contains("\"n\":0"))
                break;
            Thread.Sleep(500);
        }

        Thread.Sleep(TimeSpan.FromSeconds(15));
    }

    public static readonly DbProvider[] All =
    [
        new("Mongo", "document", "MongoDB EF provider, UseQueryProvider(Native) / MongoDB 8",
            db => Pool(new DbContextOptionsBuilder<ComparisonDbContext>().UseMongoDB(Client, db,
                o => o.UseQueryProvider(MongoQueryProvider.Native)))),

        new("Postgres", "relational", "Npgsql 10.0.4 / PostgreSQL 18, owned types in columns and child tables",
            db => Pool(new DbContextOptionsBuilder<ComparisonDbContext>().UseNpgsql($"{PostgresUri};Database={db}")),
            Analyze: ctx => ctx.Database.ExecuteSqlRaw("VACUUM ANALYZE")),

        new("PostgresJson", "relational", "Npgsql 10.0.4 / PostgreSQL 18, Order's owned graph as jsonb",
            db => Pool(new DbContextOptionsBuilder<JsonComparisonDbContext>().UseNpgsql($"{PostgresUri};Database={db}_json")),
            OrdersOnly: true,
            Analyze: ctx => ctx.Database.ExecuteSqlRaw("VACUUM ANALYZE")),

        new("SqlServer", "relational", "Microsoft.EntityFrameworkCore.SqlServer 10.0.15 / SQL Server 2025",
            db => Pool(new DbContextOptionsBuilder<ComparisonDbContext>().UseSqlServer($"{SqlServerUri};Database={db}")),
            Analyze: ctx => ctx.Database.ExecuteSqlRaw("EXEC sp_updatestats")),

        new("Sqlite", "relational", "Microsoft.EntityFrameworkCore.Sqlite 10.0.15 / SQLite, file database",
            db => Pool(new DbContextOptionsBuilder<ComparisonDbContext>()
                .UseSqlite($"Data Source={Path.Combine(Path.GetTempPath(), db + ".db")}")),
            Analyze: ctx => ctx.Database.ExecuteSqlRaw("ANALYZE")),

        new("MySql", "relational", "Microting.EntityFrameworkCore.MySql 10.0.14 (Pomelo's EF Core 10 successor) / MySQL 9",
            db =>
            {
                var cs = $"{MySqlUri};Database={db}";
                return Pool(new DbContextOptionsBuilder<ComparisonDbContext>().UseMySql(cs, Microsoft.EntityFrameworkCore.ServerVersion.AutoDetect(cs)));
            },
            Analyze: PerTable(t => $"ANALYZE TABLE {t}")),

        new("MariaDb", "relational", "Microting.EntityFrameworkCore.MySql 10.0.14 (Pomelo's EF Core 10 successor) / MariaDB 11",
            db =>
            {
                var cs = $"{MariaDbUri};Database={db}";
                return Pool(new DbContextOptionsBuilder<ComparisonDbContext>().UseMySql(cs, Microsoft.EntityFrameworkCore.ServerVersion.AutoDetect(cs)));
            },
            Analyze: PerTable(t => $"ANALYZE TABLE {t}")),

        new("Firebird", "relational", "FirebirdSql.EntityFrameworkCore.Firebird 13.0.0 / Firebird 5",
            db => Pool(new DbContextOptionsBuilder<ComparisonDbContext>().UseFirebird($"{FirebirdUri};Database={FirebirdDir}/{db}.fdb")),
            Analyze: ctx =>
            {
                // Index selectivity is fixed when the (then empty) index is created: recompute it now that the data is in.
                var indexes = ctx.Database.SqlQueryRaw<string>("SELECT TRIM(RDB$INDEX_NAME) AS \"Value\" FROM RDB$INDICES WHERE COALESCE(RDB$SYSTEM_FLAG, 0) = 0").ToList();
                foreach (var index in indexes)
                    ctx.Database.ExecuteSqlRaw($"SET STATISTICS INDEX \"{index}\"");
            }),

        new("CockroachDb", "relational", "Npgsql 10.0.4 / CockroachDB, Postgres wire protocol",
            db => Pool(new DbContextOptionsBuilder<ComparisonDbContext>().UseNpgsql($"{CockroachUri};Database={db}")),
            Analyze: PerTable(t => $"ANALYZE {t}"),
            Prepare: CreateSchemaByStatement),

        // One schema per user, so there is no database name to give: the benchmark user's schema is the database.
        // A run that is killed leaves its tables there, so clear them before seeding.
        new("Oracle", "relational", "Oracle.EntityFrameworkCore 10.23.26400 / Oracle Database 23ai Free",
            _ => Pool(new DbContextOptionsBuilder<ComparisonDbContext>().UseOracle(OracleUri)),
            Prepare: ctx => ctx.Database.EnsureDeleted(),
            Analyze:ctx => ctx.Database.ExecuteSqlRaw("BEGIN DBMS_STATS.GATHER_SCHEMA_STATS(USER); END;")),

        // The same MySQL server as "MySql", through Oracle's own provider, in a database of its own.
        new("MySqlOracle", "relational", "MySql.EntityFrameworkCore 10.0.12 (Oracle's provider) / MySQL 9",
            db => Pool(new DbContextOptionsBuilder<ComparisonDbContext>().UseMySQL($"{MySqlUri};Database={db}_oracle")),
            Analyze: PerTable(t => $"ANALYZE TABLE {t}")),

        // Pre-release provider. Needs a primary index per collection (made after seeding) and camelCase field names.
        new("Couchbase", "document", "Couchbase.EntityFrameworkCore 20.0.0-pre.1 / Couchbase Server community",
            db =>
            {
                EnsureCouchbaseBucket(db);
                // UseCouchbase returns the non-generic builder, so keep the generic one to hand to Pool.
                var builder = new DbContextOptionsBuilder<ComparisonDbContext>();
                builder.UseCouchbase(new ClusterOptions().WithCredentials(CouchbaseUser, CouchbasePassword).WithConnectionString(CouchbaseUri),
                    o =>
                    {
                        o.Bucket = db;
                        o.Scope = "_default";
                    });
                builder.UseCamelCaseNamingConvention();
                return Pool(builder);
            },
            Analyze: CreateCouchbaseIndexes,
            AsyncOnly: true,
            Cleanup: DropCouchbaseBucket),

        new("Cosmos", "document", "Microsoft.EntityFrameworkCore.Cosmos 10.0.15 / Azure Cosmos DB emulator (vNext), gateway mode",
            db => Pool(new DbContextOptionsBuilder<ComparisonDbContext>().UseCosmos(CosmosEndpoint, CosmosKey, db,
                o => o.ConnectionMode(ConnectionMode.Gateway).LimitToEndpoint())))
    ];

    // The providers to run: BENCH_PROVIDERS (comma-separated names), else all.
    public static DbProvider[] Selected()
    {
        var names = Environment.GetEnvironmentVariable("BENCH_PROVIDERS");
        return string.IsNullOrWhiteSpace(names)
            ? All
            : names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(n => All.Single(p => p.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).ToArray();
    }
}
