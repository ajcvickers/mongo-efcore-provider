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

using System;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A nested anonymous member sourced from a reference-Include join scope
/// (<c>new { CustomerInfo = new { Name = o.Customer!.Name } }</c>) matches an in-memory oracle, including a
/// dangling FK. The optional navigation lowers to a left-outer <c>$unwind</c>, so the unmatched row exercises the
/// null-nested-leaf path of <c>BsonBinding.CreateGetPropertyValueAtPath</c>; a required one would drop it.
/// </summary>
/// <remarks>
/// The oracle does an explicit <c>GroupJoin</c>/<c>DefaultIfEmpty</c> rather than running <c>selector</c> over
/// objects: <c>o.Customer!.Name</c> throws <see cref="NullReferenceException"/> in LINQ-to-Objects, while EF's
/// translation propagates null, which is the behavior under test.
/// </remarks>
public class NativeJoinScopeNestedProjectionTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    private class Order
    {
        public ObjectId Id { get; set; }
        public int OrderNo { get; set; }
        public ObjectId? CustomerId { get; set; }
        public Customer? Customer { get; set; }
    }

    private class Customer
    {
        public ObjectId Id { get; set; }
        public string? Name { get; set; }
        public int Rank { get; set; }
        public CustomerTier Tier { get; set; }
    }

    private enum CustomerTier
    {
        Standard = 0,
        Gold = 1
    }

    // A root scalar sibling beside a nested member sourced from the optional Include's inner side; depth-1 scope,
    // one level of nesting.
    private static readonly Expression<Func<Order, object>> Selector =
        o => new { o.OrderNo, CustomerInfo = new { o.Customer!.Name } };

    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.NativeOnly)]
    public void Nested_projection_over_reference_include_matches_oracle(MongoQueryProvider mode)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var ordersName = TemporaryDatabaseFixtureBase.CreateCollectionName(
            nameof(Nested_projection_over_reference_include_matches_oracle)) + "O" + suffix;
        var customersName = TemporaryDatabaseFixtureBase.CreateCollectionName(
            nameof(Nested_projection_over_reference_include_matches_oracle)) + "C" + suffix;

        var matchedCustomerId = ObjectId.GenerateNewId();
        var matchedOrderId = ObjectId.GenerateNewId();
        var unmatchedOrderId = ObjectId.GenerateNewId();
        // A dangling FK: never inserted, so the $lookup runs and finds no match (unlike a null CustomerId).
        var danglingCustomerId = ObjectId.GenerateNewId();

        using (var seed = new JoinScopeDbContext(database, ordersName, customersName, MongoQueryProvider.DriverLinq))
        {
            seed.Set<Customer>().Add(new Customer { Id = matchedCustomerId, Name = "Alfreds" });
            seed.Set<Order>().AddRange(
                new Order { Id = matchedOrderId, OrderNo = 1, CustomerId = matchedCustomerId },   // matched
                new Order { Id = unmatchedOrderId, OrderNo = 2, CustomerId = danglingCustomerId }); // unmatched FK
            seed.SaveChanges();
        }

        using var db = new JoinScopeDbContext(database, ordersName, customersName, mode);

        var actual = db.Set<Order>().Include(o => o.Customer)
            .OrderBy(o => o.OrderNo)
            .Select(Selector)
            .ToList();

        var orderSeeds = new[]
        {
            new { Id = matchedOrderId, OrderNo = 1, CustomerId = (ObjectId?)matchedCustomerId },
            new { Id = unmatchedOrderId, OrderNo = 2, CustomerId = (ObjectId?)danglingCustomerId }
        };
        var customerSeeds = new[] { new { Id = matchedCustomerId, Name = "Alfreds" } };

        var oracle = orderSeeds
            .GroupJoin(customerSeeds, o => o.CustomerId, c => (ObjectId?)c.Id, (o, cs) => new { o, cs })
            .SelectMany(x => x.cs.DefaultIfEmpty(), (x, c) => new { x.o.OrderNo, CustomerInfo = new { Name = c?.Name } })
            .OrderBy(x => x.OrderNo)
            .Cast<object>()
            .ToList();

        Assert.Equal(2, actual.Count);
        Assert.Equal(oracle, actual);

        dynamic matchedRow = actual[0];
        dynamic unmatchedRow = actual[1];
        Assert.Equal(1, (int)matchedRow.OrderNo);
        Assert.Equal("Alfreds", (string)matchedRow.CustomerInfo.Name);
        Assert.Equal(2, (int)unmatchedRow.OrderNo);
        Assert.Null((string?)unmatchedRow.CustomerInfo.Name);
    }

    // The server gives the nested object only if all its members are plain fields of the joined document. With any other member the shaper
    // constructs it, and each member is a read of its own. Order 2 refers to a customer that is not there, order 3 to none.
    [Theory]
    [InlineData("Converted")]
    [InlineData("Converted, not nested")]
    [InlineData("Converted, nullable")]
    [InlineData("Converted, only value")]
    [InlineData("Converted, first")]
    [InlineData("Converted, beside the entity")]
    [InlineData("Converted, in a conditional object")]
    [InlineData("Computed")]
    [InlineData("Outer")]
    [InlineData("Outer only")]
    [InlineData("Mixed")]
    [InlineData("Twice")]
    [InlineData("Two levels")]
    [InlineData("Object initializer")]
    [InlineData("Constant and parameter")]
    [InlineData("Null check")]
    [InlineData("Reference null check")]
    [InlineData("Named like the outer member")]
    public void Nested_projection_with_any_member_matches_LINQ_to_Objects(string shape)
    {
        var (ordersName, customersName) = CreateCollectionNames(nameof(Nested_projection_with_any_member_matches_LINQ_to_Objects));
        using (var seed = new JoinScopeDbContext(database, ordersName, customersName, MongoQueryProvider.NativeOnly))
        {
            var customer = new Customer { Id = ObjectId.GenerateNewId(), Name = "Alfreds", Rank = 7, Tier = CustomerTier.Gold };
            seed.AddRange(
                customer,
                new Order { Id = ObjectId.GenerateNewId(), OrderNo = 1, CustomerId = customer.Id },
                new Order { Id = ObjectId.GenerateNewId(), OrderNo = 2, CustomerId = ObjectId.GenerateNewId() },
                new Order { Id = ObjectId.GenerateNewId(), OrderNo = 3 });
            seed.SaveChanges();
        }

        using var all = new JoinScopeDbContext(database, ordersName, customersName, MongoQueryProvider.NativeOnly);
        var orders = all.Set<Order>().Include(o => o.Customer).ToList();

        using var db = new JoinScopeDbContext(database, ordersName, customersName, MongoQueryProvider.NativeOnly);
        Assert.Equal(
            NestedProjection(orders.AsQueryable(), shape, new Customer()),
            NestedProjection(db.Set<Order>(), shape, null));
    }

    // LINQ to Objects can't read the customer of an order without one, so it reads those of an empty customer there.
    private static List<object> NestedProjection(IQueryable<Order> source, string shape, Customer? none)
    {
        var number = 10;
        var orders = source.OrderBy(o => o.OrderNo);
        IQueryable<object> With<T>(Expression<Func<Order, T>> selector) where T : class
            => none is null
                ? orders.Select(selector)
                : orders.ToList().Select(o => new Order { Id = o.Id, OrderNo = o.OrderNo, CustomerId = o.CustomerId, Customer = o.Customer ?? none })
                    .AsQueryable().Select(selector);
        IQueryable<object> Rows<T>(Expression<Func<Order, T>> selector) where T : class
            => orders.Select(selector);
        IQueryable<object> Matched<T>(Expression<Func<Order, T>> selector) where T : class
            => orders.Where(o => o.Customer != null).Select(selector);

        return (shape switch
        {
            "Converted" => Matched(o => new { o.OrderNo, Info = new { o.Customer!.Name, o.Customer!.Tier } }),
            "Converted, not nested" => Matched(o => new { o.OrderNo, o.Customer!.Tier }),
            "Converted, nullable" => none is null
                ? Rows(o => new { o.OrderNo, Tier = (CustomerTier?)o.Customer!.Tier })
                : Rows(o => new { o.OrderNo, Tier = o.Customer == null ? (CustomerTier?)null : o.Customer.Tier }),
            "Converted, only value" => orders.Where(o => o.Customer != null).Select(o => o.Customer!.Tier).ToList().Cast<object>().AsQueryable(),
            "Converted, first" => new object[] { orders.Where(o => o.Customer != null).Select(o => o.Customer!.Tier).First() }.AsQueryable(),
            "Converted, beside the entity" => orders.Where(o => o.Customer != null).Select(o => new { o, o.Customer!.Tier }).ToList()
                .Select(x => (object)(x.o.OrderNo + ":" + x.Tier)).AsQueryable(),
            "Converted, in a conditional object" => Rows(o => new { o.OrderNo, Info = o.Customer == null ? null : new { o.Customer.Tier } }),
            "Computed" => Matched(o => new { o.OrderNo, Wrap = new { Combo = o.OrderNo + o.Customer!.Rank } }),
            "Outer" => With(o => new { o.Customer!.Name, Copy = new { N = o.OrderNo } }),
            "Outer only" => With(o => new { o.Customer!.Name, Copy = new { N = o.OrderNo, M = o.OrderNo * 2 } }),
            "Mixed" => With(o => new { o.OrderNo, Info = new { o.Customer!.Name, N = o.OrderNo, Text = o.OrderNo + ":" + o.Customer!.Name } }),
            "Twice" => With(o => new { A = new { N = o.OrderNo, o.Customer!.Name }, B = new { o.Customer!.Name, N = o.OrderNo } }),
            "Two levels" => With(o => new { o.OrderNo, A = new { N = o.OrderNo, B = new { o.Customer!.Name, M = o.OrderNo } } }),
            "Object initializer" => With(o => new { o.OrderNo, Info = new Info { Name = o.Customer!.Name, Number = o.OrderNo } }),
            "Constant and parameter" => With(o => new { o.OrderNo, Info = new { o.Customer!.Name, One = 1, Number = number } }),
            "Null check" => With(o => new { o.OrderNo, Info = new { Missing = o.Customer!.Name == null, N = o.OrderNo } }),
            "Reference null check" => Rows(o => new { o.OrderNo, Info = new { Missing = o.Customer == null, N = o.OrderNo } }),
            "Named like the outer member" => Matched(o => new { o.Customer!.Name, Info = new { Name = o.OrderNo, o.Customer!.Id } }),
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        }).ToList();
    }

    private sealed record Info
    {
        public string? Name { get; set; }
        public int Number { get; set; }
    }

    // Positional containers over the reference-navigation join scope (`new object[] { o, o.Customer }`, what
    // nav-expansion lowers to `ti => new object[] { ti.Outer, ti.Inner }` over a LeftJoin). Each element is one
    // `_ctorArg<N>` member: a whole-entity element is rebound to the join's entity shaper, so the unmatched row's
    // Inner element is null (not a default entity) and the matched one is the real, tracked customer.

    private (string Orders, string Customers) SeedMatchedAndDangling(string testName)
    {
        var (ordersName, customersName) = CreateCollectionNames(testName);
        var customerId = ObjectId.GenerateNewId();
        using var seed = new JoinScopeDbContext(database, ordersName, customersName, MongoQueryProvider.DriverLinq);
        seed.Set<Customer>().Add(new Customer { Id = customerId, Name = "Alfreds", Rank = 7 });
        seed.Set<Order>().AddRange(
            new Order { Id = ObjectId.GenerateNewId(), OrderNo = 1, CustomerId = customerId },
            new Order { Id = ObjectId.GenerateNewId(), OrderNo = 2, CustomerId = ObjectId.GenerateNewId() },
            new Order { Id = ObjectId.GenerateNewId(), OrderNo = 3, CustomerId = null });
        seed.SaveChanges();
        return (ordersName, customersName);
    }

    [Fact]
    public void Entity_and_reference_navigation_into_object_array_goes_native_with_parity()
    {
        var (ordersName, customersName) = SeedMatchedAndDangling(
            nameof(Entity_and_reference_navigation_into_object_array_goes_native_with_parity));

        var results = NativeModeAssert.NativeAndParity(mode =>
        {
            using var db = new JoinScopeDbContext(database, ordersName, customersName, mode);
            return db.Set<Order>().OrderBy(o => o.OrderNo).Select(o => new object?[] { o, o.Customer }).ToList()
                .Select(row => $"{row.Length}:{((Order)row[0]!).OrderNo}/{(row[1] is Customer c ? c.Name : row[1]?.GetType().Name ?? "<null>")}")
                .ToList();
        });

        Assert.Equal(["2:1/Alfreds", "2:2/<null>", "2:3/<null>"], results);
    }

    [Fact]
    public void Entity_and_reference_navigation_into_object_array_materializes_tracked_instances()
    {
        var (ordersName, customersName) = SeedMatchedAndDangling(
            nameof(Entity_and_reference_navigation_into_object_array_materializes_tracked_instances));
        using var db = new JoinScopeDbContext(database, ordersName, customersName, MongoQueryProvider.NativeOnly);

        var rows = db.Set<Order>().OrderBy(o => o.OrderNo).Select(o => new object?[] { o, o.Customer }).ToList();

        Assert.Equal(3, rows.Count);
        var customer = Assert.IsType<Customer>(rows[0][1]);
        Assert.Same(customer, db.Set<Customer>().Local.Single());
        Assert.Same(customer, ((Order)rows[0][0]!).Customer);
        Assert.Null(rows[1][1]);
        Assert.Null(rows[2][1]);
        Assert.Equal(3, db.ChangeTracker.Entries<Order>().Count());
    }

    [Fact]
    public void Scalars_over_reference_navigation_into_object_array_go_native_with_parity()
    {
        var (ordersName, customersName) = SeedMatchedAndDangling(
            nameof(Scalars_over_reference_navigation_into_object_array_go_native_with_parity));

        var results = NativeModeAssert.NativeAndParity(mode =>
        {
            using var db = new JoinScopeDbContext(database, ordersName, customersName, mode);
            return db.Set<Order>().OrderBy(o => o.OrderNo)
                .Select(o => new object?[] { o.OrderNo, o.Customer!.Name }).ToList()
                .Select(row => string.Join(",", row.Select(e => e is null ? "<null>" : $"{e.GetType().Name}:{e}")))
                .ToList();
        });

        Assert.Equal(["Int32:1,String:Alfreds", "Int32:2,<null>", "Int32:3,<null>"], results);
    }

    private static (string Orders, string Customers) CreateCollectionNames(string testName)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        return (TemporaryDatabaseFixtureBase.CreateCollectionName(testName) + "O" + suffix,
            TemporaryDatabaseFixtureBase.CreateCollectionName(testName) + "C" + suffix);
    }

    private class JoinScopeDbContext : DbContext
    {
        private readonly string _ordersCollection;
        private readonly string _customersCollection;

        public JoinScopeDbContext(
            TemporaryDatabaseFixture database, string ordersCollection, string customersCollection,
            MongoQueryProvider mode)
            : base(new DbContextOptionsBuilder<JoinScopeDbContext>()
                .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName,
                    b => b.UseQueryProvider(mode))
                .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
                .Options)
        {
            _ordersCollection = ordersCollection;
            _customersCollection = customersCollection;
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Tier is value-converted (stored as its enum name) so
            // Nested_projection_with_value_converted_member_falls_back can pin that it never reaches the nested arm.
            modelBuilder.Entity<Customer>().ToCollection(_customersCollection)
                .Property(c => c.Tier).HasConversion<string>();
            modelBuilder.Entity<Order>(b =>
            {
                b.ToCollection(_ordersCollection);
                b.HasOne(o => o.Customer).WithMany().HasForeignKey(o => o.CustomerId).IsRequired(false);
            });
        }

        private sealed class IgnoreCacheKeyFactory : IModelCacheKeyFactory
        {
            private static int _count;
            public object Create(DbContext context, bool designTime) => Interlocked.Increment(ref _count);
        }
    }
}
