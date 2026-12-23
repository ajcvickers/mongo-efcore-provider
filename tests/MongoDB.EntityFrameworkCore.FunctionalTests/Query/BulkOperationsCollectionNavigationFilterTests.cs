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

#if !EF8

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A bulk operation whose filter reads a collection of another entity type. One command cannot join, so the filter would test a field
/// that no stored document has, and could match every document. It is refused before anything is written.
/// </summary>
[XUnitCollection("QueryTests")]
public class BulkOperationsCollectionNavigationFilterTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Customer
    {
        public int Id { get; set; }
        public int Rank { get; set; }
        public string Name { get; set; } = "";
        public List<Order> Orders { get; set; } = [];
    }

    public class Order
    {
        public int Id { get; set; }
        public int Quantity { get; set; }
        public int? CustomerId { get; set; }
    }

    private class CustomerDbContext(TemporaryDatabaseFixture database, string suffix, MongoQueryProvider mode)
        : DbContext(new DbContextOptionsBuilder<CustomerDbContext>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, b => b.UseQueryProvider(mode))
            .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options)
    {
        public DbSet<Customer> Customers { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder mb)
        {
            mb.Entity<Customer>(c =>
            {
                c.ToCollection("customers" + suffix);
                c.HasMany(x => x.Orders).WithOne().HasForeignKey(x => x.CustomerId);
            });
            mb.Entity<Order>().ToCollection("orders" + suffix);
        }
    }

    // Customers 1 and 2 have an order each, 3 has none.
    private (CustomerDbContext Db, IMongoCollection<BsonDocument> Customers) Seed(MongoQueryProvider mode)
    {
        var suffix = "_" + Guid.NewGuid().ToString("N")[..8];
        var customers = database.MongoDatabase.GetCollection<BsonDocument>("customers" + suffix);
        customers.InsertMany(Enumerable.Range(1, 3).Select(i => new BsonDocument { { "_id", i }, { "Rank", 0 }, { "Name", "c" + i } }));
        database.MongoDatabase.GetCollection<BsonDocument>("orders" + suffix).InsertMany(
            new[] { 1, 2 }.Select(i => new BsonDocument { { "_id", i }, { "Quantity", 5 }, { "CustomerId", i } }));
        return (new CustomerDbContext(database, suffix, mode), customers);
    }

    private static List<string> Names(IMongoCollection<BsonDocument> customers)
        => customers.Find(FilterDefinition<BsonDocument>.Empty).Sort("{ _id: 1 }").ToList().Select(d => d["Name"].AsString).ToList();

    private static readonly int None = 0;

    private static readonly Dictionary<string, Func<IQueryable<Customer>, IQueryable<Customer>>> Filters = new()
    {
        ["not Any"] = q => q.Where(c => !c.Orders.Any()),
        ["Any"] = q => q.Where(c => c.Orders.Any()),
        ["Count is constant"] = q => q.Where(c => c.Orders.Count == 0),
        ["Count is parameter"] = q => { var n = None; return q.Where(c => c.Orders.Count == n); },
        ["Count is member"] = q => q.Where(c => c.Orders.Count == c.Rank),
        ["not Any predicate"] = q => q.Where(c => !c.Orders.Any(o => o.Quantity > 1)),
        ["All"] = q => q.Where(c => c.Orders.All(o => o.Quantity > 100)),
        ["Count predicate"] = q => q.Where(c => c.Orders.Count(o => o.Quantity > 1) == 0),
        ["Sum"] = q => q.Where(c => c.Orders.Sum(o => o.Quantity) == 0),
        ["Or"] = q => q.Where(c => c.Name == "c1" || !c.Orders.Any()),
        ["second Where"] = q => q.Where(c => c.Rank == 0).OrderBy(c => c.Name).Where(c => !c.Orders.Any())
    };

    public static TheoryData<MongoQueryProvider, string> FilterCases()
    {
        var data = new TheoryData<MongoQueryProvider, string>();
        foreach (var mode in new[] { MongoQueryProvider.Native, MongoQueryProvider.NativeOnly, MongoQueryProvider.DriverLinq })
        {
            foreach (var name in Filters.Keys)
            {
                data.Add(mode, name);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(FilterCases))]
    public async Task A_filter_on_a_collection_navigation_is_refused_before_writing(MongoQueryProvider mode, string filter)
    {
        var (db, customers) = Seed(mode);
        using (db)
        {
            var source = Filters[filter](db.Customers);
            Assert.Throws<InvalidOperationException>(() => source.ExecuteDelete());
            await Assert.ThrowsAsync<InvalidOperationException>(() => source.ExecuteDeleteAsync());
            Assert.Throws<InvalidOperationException>(() => source.ExecuteUpdate(s => s.SetProperty(c => c.Name, "changed")));
            await Assert.ThrowsAsync<InvalidOperationException>(() => source.ExecuteUpdateAsync(s => s.SetProperty(c => c.Name, "changed")));
        }

        Assert.Equal(["c1", "c2", "c3"], Names(customers));
    }

    // The target ids are read by the whole source query first, so the join is part of it.
    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.NativeOnly)]
    public void A_paged_filter_on_a_collection_navigation_is_applied(MongoQueryProvider mode)
    {
        var (db, customers) = Seed(mode);
        using (db)
        {
            var n = 0;
            Assert.Equal(1, db.Customers.Where(c => c.Orders.Count == n).OrderBy(c => c.Id).Take(10)
                .ExecuteUpdate(s => s.SetProperty(c => c.Name, "changed")));
            Assert.Equal(["c1", "c2", "changed"], Names(customers));
            Assert.Equal(1, db.Customers.Where(c => !c.Orders.Any()).OrderBy(c => c.Id).Take(10).ExecuteDelete());
        }

        Assert.Equal(["c1", "c2"], Names(customers));
    }

    // Ordering changes no document's membership, so the lookup it reads can go with it.
    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.NativeOnly)]
    public void An_ordering_by_a_collection_navigation_does_not_stop_a_filter_on_the_entity(MongoQueryProvider mode)
    {
        var (db, customers) = Seed(mode);
        using (db)
        {
            Assert.Equal(1, db.Customers.Where(c => c.Name.Length == 2 && c.Id == 2).OrderBy(c => c.Orders.Count).ExecuteDelete());
        }

        Assert.Equal(["c1", "c3"], Names(customers));
    }
}

#endif
