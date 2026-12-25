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

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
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
    public void Explore(StoredAs storage)
    {
        var report = new List<string>();
        void Check<T>(string name, Func<IQueryable<Order>, IQueryable<Customer>, IQueryable<T>> query)
        {
            var (orders, customers) = Data();
            string Text(IEnumerable<T> rows) => string.Join(" ", rows.Select(r => System.Text.Json.JsonSerializer.Serialize<object?>(r)).Order());
            string expected;
            try { expected = Text(query(orders.AsQueryable(), customers.AsQueryable())); }
            catch (Exception e) { expected = "ORACLE " + e.GetType().Name; }
            using var db = CreateDb(storage);
            string actual;
            try
            {
                actual = Text(query(db.Set<Order>(), db.Set<Customer>()).ToList());
            }
            catch (Exception e)
            {
                actual = e.GetType().Name + ": " + e.Message.Split('\n')[0];
            }

            report.Add($"{(actual == expected ? "ok  " : "DIFF")} {name}{(actual == expected ? "" : $"\n      expected {expected}\n      actual   {actual}")}");
        }

        Check("outer wrapped", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Id, x.Price, x.Customer!.Name }));
        Check("inner wrapped", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Id, x.Customer!.Score, x.Customer.Bonus }));
        Check("inner bare", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score));
        Check("inner bare nullable", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Bonus));
        Check("cast nullable", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Id, S = (int?)x.Customer!.Score }));
        Check("cast bare nullable", (o, _) => o.Where(x => x.CustomerId != null).Select(x => (int?)x.Customer!.Score));
        Check("cast long", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Id, S = (long)x.Customer!.Score, P = (long)x.Price }));
        Check("cast bare long", (o, _) => o.Where(x => x.CustomerId != null).Select(x => (long)x.Customer!.Score));
        Check("computed", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Id, S = x.Customer!.Score + 1 }));
        Check("computed both", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score * x.Price));
        Check("nested", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Id, C = new { x.Customer!.Name, x.Customer.Score } }));
        Check("conditional", (o, _) => o.Select(x => new { x.Id, S = x.Customer == null ? 0 : x.Customer.Score }));
        Check("conditional bare", (o, _) => o.Select(x => x.Customer == null ? 0 : x.Customer.Score));
        Check("conditional nullable", (o, _) => o.Select(x => new { x.Id, S = x.Customer == null ? null : (int?)x.Customer.Score }));
        Check("coalesce", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Id, B = x.Customer!.Bonus ?? -1 }));
        Check("container", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new object[] { x.Price, x.Customer!.Score }));
        Check("chain", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Price, x.Customer!.Score, x.Customer.Region!.Rate }));
        Check("chain bare", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Region!.Rate));
        Check("entity beside", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { N = x.Customer!, x.Price }).Select(x => new { x.N.Name, x.Price }));
        Check("Join", (o, c) => o.Join(c, x => x.CustomerId, y => y.Id, (x, y) => new { x.Price, y.Score, y.Name }));
        Check("Join bare", (o, c) => o.Join(c, x => x.CustomerId, y => y.Id, (x, y) => y.Score));
        Check("Join bare outer", (o, c) => o.Join(c, x => x.CustomerId, y => y.Id, (x, y) => x.Price));
        Check("GroupJoin", (o, c) => c.GroupJoin(o, y => y.Id, x => x.CustomerId, (y, xs) => new { y, xs }).SelectMany(g => g.xs.DefaultIfEmpty(), (g, x) => new { g.y.Score, P = x == null ? 0 : x.Price }));
        Check("Where after", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Price, x.Customer!.Name }).Where(x => x.Price > 9));
        Check("OrderBy after", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Price, x.Customer!.Name }).OrderByDescending(x => x.Price).Take(1));
        Check("OrderBy after bare", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score).OrderByDescending(x => x).Take(1));
        Check("Where after bare", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score).Where(x => x > 9));
        Check("Distinct after", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Customer!.Score, x.Customer.Name }).Distinct());
        Check("Distinct after bare", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score).Distinct());
        Check("Select after", (o, _) => o.Where(x => x.CustomerId != null).Select(x => new { x.Price, x.Customer!.Score }).Select(x => x.Price + x.Score));
        Check("Sum after", (o, _) => new[] { o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score).Sum() }.AsQueryable());
        Check("Max after", (o, _) => new[] { o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score).Max() }.AsQueryable());
        Check("Sum", (o, _) => new[] { o.Where(x => x.CustomerId != null).Sum(x => x.Customer!.Score) }.AsQueryable());
        Check("OrderBy", (o, _) => o.Where(x => x.CustomerId != null).OrderByDescending(x => x.Customer!.Score).ThenByDescending(x => x.Price).Select(x => new { x.Id, x.Customer!.Score }).Take(1));
        Check("Where", (o, _) => o.Where(x => x.CustomerId != null && x.Customer!.Score > 9).Select(x => new { x.Id, x.Customer!.Score }));
        Check("Concat", (o, _) => o.Where(x => x.CustomerId != null).Select(x => x.Customer!.Score).Concat(o.Where(x => x.CustomerId != null).Select(x => x.Price)));
        Check("GroupBy key", (o, _) => o.Where(x => x.CustomerId != null).GroupBy(x => x.Customer!.Score).Select(g => new { g.Key, N = g.Count(), S = g.Sum(x => x.Price) }));
        Check("GroupBy key plain", (o, _) => o.GroupBy(x => x.Price).Select(g => new { g.Key, N = g.Count() }));
        Check("GroupBy max", (o, _) => o.GroupBy(x => x.CustomerId).Select(g => new { g.Key, M = g.Max(x => x.Price) }));
        Check("GroupBy first", (o, _) => o.GroupBy(x => x.CustomerId).Select(g => new { g.Key, M = g.OrderBy(x => x.Id).Select(x => x.Price).First() }));
        Check("SelectMany", (_, c) => c.SelectMany(y => y.Orders, (y, x) => new { y.Score, x.Price }));
        Check("SelectMany bare", (_, c) => c.SelectMany(y => y.Orders).Select(x => x.Price));
        Check("SelectMany computed", (_, c) => c.SelectMany(y => y.Orders, (y, x) => new { S = y.Score + 1, P = x.Price + 1 }));
        Check("owned SelectMany", (o, _) => o.SelectMany(x => x.Lines, (x, l) => new { x.Price, l.Quantity }));
        Check("owned list", (o, _) => o.Select(x => new { x.Id, L = x.Lines.Select(l => l.Quantity).ToList() }));
        Check("owned first", (o, _) => o.Select(x => new { x.Id, L = x.Lines.Select(l => l.Quantity).FirstOrDefault() }));
        Check("owned first bare", (o, _) => o.Select(x => x.Lines.Select(l => l.Quantity).FirstOrDefault()));
        Check("owned max", (o, _) => o.Where(x => x.Lines.Any()).Select(x => new { x.Id, L = x.Lines.Max(l => l.Quantity) }));
        Check("owned sum", (o, _) => o.Select(x => new { x.Id, L = x.Lines.Sum(l => l.Quantity) }));
        Check("owned computed", (o, _) => o.Select(x => new { x.Id, L = x.Lines.Select(l => l.Quantity * 2).ToList() }));
        Check("nav list", (_, c) => c.Select(y => new { y.Id, L = y.Orders.OrderBy(x => x.Id).Select(x => x.Price).ToList() }));
        Check("nav sum", (_, c) => c.Select(y => new { y.Id, L = y.Orders.Sum(x => x.Price) }));
        Check("nav max", (_, c) => c.Where(y => y.Orders.Any()).Select(y => new { y.Id, L = y.Orders.Max(x => x.Price) }));
        Check("nav first", (_, c) => c.Select(y => new { y.Id, L = y.Orders.OrderBy(x => x.Id).Select(x => x.Price).FirstOrDefault() }));
        Check("nav count", (_, c) => c.Select(y => new { y.Id, L = y.Orders.Count(x => x.Price > 9) }));
        Check("root cast", (o, _) => o.Select(x => new { x.Id, P = (int?)x.Price, L = (long)x.Price }));
        Check("root cast bare", (o, _) => o.Select(x => (int?)x.Price));
        Check("root cast bare long", (o, _) => o.Select(x => (long)x.Price));
        Check("root cast narrowing", (o, _) => o.Select(x => new { D = (int)x.Discount! }));
        Check("root value", (o, _) => o.Where(x => x.Discount != null).Select(x => x.Discount!.Value));
        Check("root coalesce", (o, _) => o.Select(x => new { D = x.Discount ?? 0 }));
        Check("root coalesce bare", (o, _) => o.Select(x => x.Discount ?? 0));
        Check("root conditional", (o, _) => o.Select(x => new { D = x.Id > 1 ? x.Price : 0 }));
        Check("root conditional both", (o, _) => o.Select(x => x.Id > 1 ? x.Price : x.Price));
        Check("root nested", (o, _) => o.Select(x => new { D = new { x.Price } }));
        Check("root container", (o, _) => o.Select(x => new object[] { x.Price, x.Id }));
        Check("root boxed", (o, _) => o.Select(x => new { P = (object)x.Price }));

        File.WriteAllLines(Path.Combine(Environment.GetEnvironmentVariable("EXPLORE_DIR")!, $"explore-{storage}-{Environment.GetEnvironmentVariable("MONGODB_EF_QUERY_PROVIDER")}.txt"), report);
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

    private StoredNumberContext CreateDb(StoredAs storage)
    {
        var prefix = $"StoredNumberJoin_{storage}";
        var db = new StoredNumberContext(database, storage, prefix);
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

    private class StoredNumberContext(TemporaryDatabaseFixture database, StoredAs storage, string prefix)
        : DbContext(new DbContextOptionsBuilder<StoredNumberContext>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName)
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
                => (((StoredNumberContext)context).NumberStorage, designTime);
        }
    }
}
