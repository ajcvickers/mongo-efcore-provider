/* Copyright 2023-present MongoDB Inc.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 * http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;
using StoredAs = MongoDB.EntityFrameworkCore.FunctionalTests.Query.StoredValueConversionTests.Storage;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>Numbers stored as strings, read from joined documents. Every query must give what the same query over objects gives.</summary>
public class StoredValueConversionJoinTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    public class Order
    {
        public int Id { get; set; }
        public int Price { get; set; }
        public decimal? Discount { get; set; }
        public int? CustomerId { get; set; }
        public Customer? Customer { get; set; }
        public List<Line> Lines { get; set; } = [];
    }

    public class Line
    {
        public int Quantity { get; set; }
    }

    public class Customer
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int Score { get; set; }
        public long? Bonus { get; set; }
        public int? RegionId { get; set; }
        public Region? Region { get; set; }
        public List<Order> Orders { get; set; } = [];
    }

    public class Region
    {
        public int Id { get; set; }
        public double Rate { get; set; }
    }

    public static TheoryData<StoredAs> Storages => new() { StoredAs.Representation, StoredAs.Converter };

    [Theory, MemberData(nameof(Storages))]
    public void Projected_from_a_joined_document(StoredAs storage)
    {
        using var db = CreateDb(storage);
        var failures = new List<string>();

        Check(db, failures, "outer wrapped", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Id, x.Price, x.Customer!.Name }));
        Check(db, failures, "inner wrapped", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Id, x.Customer!.Score, x.Customer.Bonus }));
        Check(db, failures, "inner bare", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score));
        Check(db, failures, "inner bare nullable", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Bonus));
        Check(db, failures, "cast nullable", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Id, S = (int?)x.Customer!.Score }));
        Check(db, failures, "cast bare nullable", (o, _) => o.Where(x => x.CustomerId != null).Select(x => (int?)x.Customer!.Score));
        Check(db, failures, "cast long", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Id, S = (long)x.Customer!.Score, P = (long)x.Price }));
        Check(db, failures, "cast bare long", (o, _) => o.Where(x => x.CustomerId != null).Select(x => (long)x.Customer!.Score));
        Check(db, failures, "computed", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Id, S = x.Customer!.Score + 1 }));
        Check(db, failures, "computed both", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score * x.Price));
        Check(db, failures, "conditional", (o, _) => o.Select(x => new { x.Id, S = x.Customer == null ? 0 : x.Customer.Score }));
        Check(db, failures, "conditional bare", (o, _) => o.Select(x => x.Customer == null ? 0 : x.Customer.Score));
        Check(db, failures, "conditional nullable", (o, _) => o.Select(x => new { x.Id, S = x.Customer == null ? null : (int?)x.Customer.Score }));
        Check(db, failures, "coalesce", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Id, B = x.Customer!.Bonus ?? -1 }));
        Check(db, failures, "container", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new object[] { x.Price, x.Customer!.Score }));
        Check(db, failures, "chain", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Price, x.Customer!.Score, x.Customer.Region!.Rate }));
        Check(db, failures, "chain bare", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Region!.Rate));
        Check(db, failures, "entity beside", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { N = x.Customer!, x.Price }).Select(x => new { x.N.Name, x.Price }));
        Check(db, failures, "Join", (o, c) => o.Join(c, x => x.CustomerId, y => y.Id, (x, y) => new { x.Price, y.Score, y.Name }));
        Check(db, failures, "Join bare", (o, c) => o.Join(c, x => x.CustomerId, y => y.Id, (x, y) => y.Score));
        Check(db, failures, "Join bare outer", (o, c) => o.Join(c, x => x.CustomerId, y => y.Id, (x, y) => x.Price));

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Theory, MemberData(nameof(Storages))]
    public void Operators_over_a_joined_number(StoredAs storage)
    {
        using var db = CreateDb(storage);
        var failures = new List<string>();

        Check(db, failures, "Where after", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Price, x.Customer!.Name }).Where(x => x.Price > 9));
        Check(db, failures, "OrderBy after", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Price, x.Customer!.Name }).OrderByDescending(x => x.Price).Take(1));
        Check(db, failures, "OrderBy after bare", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score).OrderByDescending(x => x).Take(1));
        Check(db, failures, "Where after bare", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score).Where(x => x > 9));
        Check(db, failures, "Distinct after", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Customer!.Score, x.Customer.Name }).Distinct());
        Check(db, failures, "Distinct after bare", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score).Distinct());
        Check(db, failures, "Select after", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Price, x.Customer!.Score }).Select(x => x.Price + x.Score));
        Check(db, failures, "Sum after", (o, _) => new[] { o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score).Sum() }.AsQueryable());
        Check(db, failures, "Max after", (o, _) => new[] { o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score).Max() }.AsQueryable());
        Check(db, failures, "Sum", (o, _) => new[] { o.Where(x => x.CustomerId != null).Sum(x => x.Customer!.Score) }.AsQueryable());
        Check(db, failures, "OrderBy", (o, _) => o.Where(x => x.CustomerId != null).OrderByDescending(x => x.Customer!.Score).ThenByDescending(x => x.Price).Select(x => new { x.Id, x.Customer!.Score }).Take(1));
        Check(db, failures, "Where", (o, _) => o.Where(x => x.CustomerId != null && x.Customer!.Score > 9).Select(x => new { x.Id, x.Customer!.Score }));

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Theory, MemberData(nameof(Storages))]
    public void Grouped_and_collection_numbers(StoredAs storage)
    {
        using var db = CreateDb(storage);
        var failures = new List<string>();

        Check(db, failures, "GroupJoin", (o, c) => c.GroupJoin(o, y => y.Id, x => x.CustomerId, (y, xs) => new { y, xs }).SelectMany(g => g.xs.DefaultIfEmpty(), (g, x) => new { g.y.Score, P = x == null ? 0 : x.Price }));
        Check(db, failures, "GroupBy key plain", (o, _) => o.GroupBy(x => x.Price).Select(g => new { g.Key, N = g.Count() }));
        Check(db, failures, "GroupBy max", (o, _) => o.GroupBy(x => x.CustomerId).Select(g => new { g.Key, M = g.Max(x => x.Price) }));
        Check(db, failures, "SelectMany", (_, c) => c.SelectMany(y => y.Orders, (y, x) => new { y.Score, x.Price }));
        Check(db, failures, "SelectMany bare", (_, c) => c.SelectMany(y => y.Orders).Select(x => x.Price));
        Check(db, failures, "SelectMany Where", (_, c) => c.SelectMany(y => y.Orders, (y, x) => new { y.Score, x.Price }).Where(r => r.Price > 9 && r.Score < 50));
        Check(db, failures, "SelectMany Where ==", (_, c) => c.SelectMany(y => y.Orders, (y, x) => new { y.Score, x.Price }).Where(r => r.Price == 10));
        Check(db, failures, "SelectMany Sum", (_, c) => new[] { c.SelectMany(y => y.Orders, (y, x) => new { y.Score, x.Price }).Sum(r => r.Price) }.AsQueryable());
        Check(db, failures, "SelectMany Max", (_, c) => new[] { c.SelectMany(y => y.Orders).Max(x => x.Price) }.AsQueryable());
        Check(db, failures, "SelectMany Distinct", (_, c) => c.SelectMany(y => y.Orders, (y, x) => new { y.Score }).Distinct());
        Check(db, failures, "owned SelectMany Where", (o, _) => o.SelectMany(x => x.Lines, (x, l) => new { x.Price, l.Quantity }).Where(r => r.Quantity > 9));
        Check(db, failures, "SelectMany computed", (_, c) => c.SelectMany(y => y.Orders, (y, x) => new { S = y.Score + 1, P = x.Price + 1 }));
        Check(db, failures, "owned SelectMany", (o, _) => o.SelectMany(x => x.Lines, (x, l) => new { x.Price, l.Quantity }));
        Check(db, failures, "owned list", (o, _) => o.Select(x => new { x.Id, L = x.Lines.Select(l => l.Quantity).ToList() }));
        Check(db, failures, "owned first", (o, _) => o.Select(x => new { x.Id, L = x.Lines.Select(l => l.Quantity).FirstOrDefault() }));
        Check(db, failures, "owned first bare", (o, _) => o.Select(x => x.Lines.Select(l => l.Quantity).FirstOrDefault()));
        Check(db, failures, "owned computed", (o, _) => o.Select(x => new { x.Id, L = x.Lines.Select(l => l.Quantity * 2).ToList() }));
        Check(db, failures, "nav list", (_, c) => c.Select(y => new { y.Id, L = y.Orders.OrderBy(x => x.Id).Select(x => x.Price).ToList() }));
        Check(db, failures, "nav first", (_, c) => c.Select(y => new { y.Id, L = y.Orders.OrderBy(x => x.Id).Select(x => x.Price).FirstOrDefault() }));
        Check(db, failures, "nav count", (_, c) => c.Select(y => new { y.Id, L = y.Orders.Count(x => x.Price > 9) }));

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Theory, MemberData(nameof(Storages))]
    public void Projected_from_the_root(StoredAs storage)
    {
        using var db = CreateDb(storage);
        var failures = new List<string>();

        Check(db, failures, "root cast", (o, _) => o.Select(x => new { x.Id, P = (int?)x.Price, L = (long)x.Price }));
        Check(db, failures, "root cast bare", (o, _) => o.Select(x => (int?)x.Price));
        Check(db, failures, "root cast bare long", (o, _) => o.Select(x => (long)x.Price));
        Check(db, failures, "root cast narrowing", (o, _) => o.Select(x => new { D = (int)x.Discount! }));
        Check(db, failures, "root value", (o, _) => o.Where(x => x.Discount != null).Select(x => x.Discount!.Value));
        Check(db, failures, "root coalesce", (o, _) => o.Select(x => new { D = x.Discount ?? 0 }));
        Check(db, failures, "root coalesce bare", (o, _) => o.Select(x => x.Discount ?? 0));
        Check(db, failures, "root conditional", (o, _) => o.Select(x => new { D = x.Id > 1 ? x.Price : 0 }));
        Check(db, failures, "root conditional both", (o, _) => o.Select(x => x.Id > 1 ? x.Price : x.Price));
        Check(db, failures, "root nested", (o, _) => o.Select(x => new { D = new { x.Price } }));
        Check(db, failures, "root container", (o, _) => o.Select(x => new object[] { x.Price, x.Id }));
        Check(db, failures, "root boxed", (o, _) => o.Select(x => new { P = (object)x.Price }));

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    // Not specific to numbers stored as strings, or left to other issues; none may return a wrong result instead.
    [Theory, MemberData(nameof(Storages))]
    public void Not_translated_natively(StoredAs storage)
    {
        using var db = CreateDb(storage, MongoQueryProvider.NativeOnly);
        var failures = new List<string>();

        CheckRefused(db, failures, "nested", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Id, C = new { x.Customer!.Name, x.Customer.Score } }));
        CheckRefused(db, failures, "Concat", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score).Concat(o.Where(x => x.CustomerId != null).Select(x => x.Price)));
        CheckRefused(db, failures, "GroupBy key", (o, _) => o.Where(x => x.CustomerId != null).GroupBy(x => x.Customer!.Score).Select(g => new { g.Key, N = g.Count(), S = g.Sum(x => x.Price) }));
        CheckRefused(db, failures, "GroupBy first", (o, _) => o.GroupBy(x => x.CustomerId).Select(g => new { g.Key, M = g.OrderBy(x => x.Id).Select(x => x.Price).First() }));
        CheckRefused(db, failures, "SelectMany OrderBy", (_, c) => c.SelectMany(y => y.Orders, (y, x) => new { y.Score, x.Price }).OrderByDescending(r => r.Price).Take(1));
        CheckRefused(db, failures, "owned SelectMany OrderBy", (o, _) => o.SelectMany(x => x.Lines).OrderByDescending(l => l.Quantity).Take(1).Select(l => l.Quantity));
        CheckRefused(db, failures, "owned max", (o, _) => o.Where(x => x.Lines.Any()).Select(x => new { x.Id, L = x.Lines.Max(l => l.Quantity) }));
        CheckRefused(db, failures, "owned sum", (o, _) => o.Select(x => new { x.Id, L = x.Lines.Sum(l => l.Quantity) }));
        CheckRefused(db, failures, "nav sum", (_, c) => c.Select(y => new { y.Id, L = y.Orders.Sum(x => x.Price) }));
        CheckRefused(db, failures, "nav max", (_, c) => c.Where(y => y.Orders.Any()).Select(y => new { y.Id, L = y.Orders.Max(x => x.Price) }));

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Theory, MemberData(nameof(Storages))]
    public void Numbers_are_stored_as_strings(StoredAs storage)
    {
        using var db = CreateDb(storage);

        var customers = database.MongoDatabase.GetCollection<BsonDocument>(db.Model.FindEntityType(typeof(Customer))!.GetCollectionName());

        Assert.Equal(["100", "7", "9"], customers.AsQueryable().ToList().Select(c => c["Score"].AsString).Order(StringComparer.Ordinal));
    }

    private static void Check<T>(
        DbContext db, List<string> failures, string name, Func<IQueryable<Order>, IQueryable<Customer>, IQueryable<T>> query)
    {
        var (orders, customers) = Data();
        var expected = Text(query(orders.AsQueryable(), customers.AsQueryable()));
        string actual;
        try
        {
            actual = Text(query(db.Set<Order>(), db.Set<Customer>()));
        }
        catch (Exception e)
        {
            actual = $"{e.GetType().Name}: {e.Message}";
        }

        if (actual != expected)
            failures.Add($"{name}\n  expected {expected}\n  actual   {actual}");

        static string Text(IEnumerable<T> rows)
            => string.Join(" ", rows.ToList().Select(r => JsonSerializer.Serialize<object?>(r)).Order(StringComparer.Ordinal));
    }

    private static void CheckRefused<T>(
        DbContext db, List<string> failures, string name, Func<IQueryable<Order>, IQueryable<Customer>, IQueryable<T>> query)
    {
        var exception = Record.Exception(() => query(db.Set<Order>(), db.Set<Customer>()).ToList());
        if (exception is not (NativeTranslationNotSupportedException or InvalidOperationException))
            failures.Add($"{name}: {exception?.ToString() ?? "not refused"}");
    }

    private static (List<Order>, List<Customer>) Data()
    {
        Region[] regions = [new() { Id = 1, Rate = 2.5 }, new() { Id = 2, Rate = 10 }];
        Customer[] customers =
        [
            new() { Id = 1, Name = "a", Score = 9, Bonus = 5, RegionId = 1, Region = regions[0] },
            new() { Id = 2, Name = "b", Score = 100, RegionId = 2, Region = regions[1] },
            new() { Id = 3, Name = "c", Score = 7, RegionId = 2, Region = regions[1] }
        ];
        Order[] orders =
        [
            new() { Id = 1, Price = 9, Discount = 1, CustomerId = 1, Customer = customers[0], Lines = [new Line { Quantity = 9 }, new Line { Quantity = 10 }] },
            new() { Id = 2, Price = 10, Discount = 2, CustomerId = 1, Customer = customers[0], Lines = [new Line { Quantity = 3 }] },
            new() { Id = 3, Price = 100, Discount = 3, CustomerId = 2, Customer = customers[1] },
            new() { Id = 4, Price = 8, Discount = 4 }
        ];
        foreach (var customer in customers)
            customer.Orders = orders.Where(o => o.Customer == customer).ToList();
        return (orders.ToList(), customers.ToList());
    }

    private StoredNumberContext CreateDb(StoredAs storage, MongoQueryProvider? mode = null)
    {
        var prefix = $"StoredNumberJoin_{storage}";
        var db = new StoredNumberContext(database, storage, prefix, mode);
        if (!db.Set<Order>().Any())
        {
            var (orders, customers) = Data();
            db.AddRange(orders);
            db.AddRange(customers);
            db.SaveChanges();
            db.ChangeTracker.Clear();
        }

        return db;
    }

    private class StoredNumberContext(TemporaryDatabaseFixture database, StoredAs storage, string prefix, MongoQueryProvider? mode)
        : DbContext(new DbContextOptionsBuilder<StoredNumberContext>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, b =>
            {
                if (mode is { } provider)
                    b.UseQueryProvider(provider);
            })
            .ReplaceService<IModelCacheKeyFactory, StorageCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options)
    {
        private StoredAs NumberStorage { get; } = storage;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Order>().ToCollection(prefix + "O");
            modelBuilder.Entity<Region>(b =>
            {
                b.ToCollection(prefix + "R");
                b.Property(r => r.Id).ValueGeneratedNever();
            });
            modelBuilder.Entity<Customer>(b =>
            {
                b.ToCollection(prefix + "C");
                b.Property(c => c.Id).ValueGeneratedNever();
                b.HasMany(c => c.Orders).WithOne(o => o.Customer).HasForeignKey(o => o.CustomerId).IsRequired(false);
                b.HasOne(c => c.Region).WithMany().HasForeignKey(c => c.RegionId).IsRequired(false);
            });
            modelBuilder.Entity<Order>(b =>
            {
                b.ToCollection(prefix + "O");
                b.Property(o => o.Id).ValueGeneratedNever();
                b.OwnsMany(o => o.Lines);
            });

            string[] numbers = ["Price", "Discount", "Quantity", "Score", "Bonus", "Rate"];
            foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(t => t.GetDeclaredProperties()).Where(p => numbers.Contains(p.Name)))
            {
                if (NumberStorage == StoredAs.Representation)
                    property.SetBsonRepresentation(BsonType.String, null, null);
                else
                    property.SetProviderClrType(typeof(string));
            }
        }

        private sealed class StorageCacheKeyFactory : IModelCacheKeyFactory
        {
            public object Create(DbContext context, bool designTime)
                => (typeof(StoredNumberContext), ((StoredNumberContext)context).NumberStorage, designTime);
        }
    }
}
