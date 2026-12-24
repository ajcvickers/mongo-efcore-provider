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
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A navigation followed through a reference that matched nothing (#243). The second <c>$lookup</c>'s local key is a field of the document
/// that is not there, and <c>$lookup</c> matches a missing local value to every document whose foreign key is null or missing. Foreign keys
/// are seeded both as null and as a missing field.
/// </summary>
public class LookupThroughMissingReferenceTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    public static TheoryData<MongoQueryProvider> Modes
        => new() { MongoQueryProvider.Native, MongoQueryProvider.NativeOnly, MongoQueryProvider.DriverLinq };

    [Theory, MemberData(nameof(Modes))]
    public void Select_reference_of_reference(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        Assert.Equal(["1:1", "2:-", "3:-", "4:-"],
            db.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, o.Customer!.Card }).ToList()
                .Select(x => $"{x.Id}:{Show(x.Card?.Id)}"));
    }

    [Theory, MemberData(nameof(Modes))]
    public void Select_value_of_reference_of_reference(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        Assert.Equal(["1:1", "2:-", "3:-", "4:-"],
            db.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Card = (int?)o.Customer!.Card!.Id }).ToList()
                .Select(x => $"{x.Id}:{Show(x.Card)}"));
    }

    [Theory, MemberData(nameof(Modes))]
    public void Include_reference_of_reference(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        Assert.Equal(["1:1:1", "2:-:-", "3:-:-", "4:3:-"],
            db.Orders.Include(o => o.Customer!.Card).OrderBy(o => o.Id).ToList()
                .Select(o => $"{o.Id}:{Show(o.Customer?.Id)}:{Show(o.Customer?.Card?.Id)}"));
        Assert.Equal([1], db.ChangeTracker.Entries<Card>().Select(e => e.Entity.Id));
    }

    [Theory, MemberData(nameof(Modes))]
    public void Include_reference_of_reference_no_tracking(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        Assert.Equal(["1:1:1", "2:-:-", "3:-:-", "4:3:-"],
            db.Orders.AsNoTracking().Include(o => o.Customer!.Card).OrderBy(o => o.Id).ToList()
                .Select(o => $"{o.Id}:{Show(o.Customer?.Id)}:{Show(o.Customer?.Card?.Id)}"));
    }

    [Theory, MemberData(nameof(Modes))]
    public void Include_three_levels(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        Assert.Equal(["1:1:1", "2:-:-", "3:-:-", "4:-:-"],
            db.Orders.Include(o => o.Customer!.Card!.Chip).OrderBy(o => o.Id).ToList()
                .Select(o => $"{o.Id}:{Show(o.Customer?.Card?.Id)}:{Show(o.Customer?.Card?.Chip?.Id)}"));
    }

    [Theory, MemberData(nameof(Modes))]
    public void Select_value_three_levels(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        Assert.Equal(["1:1", "2:-", "3:-", "4:-"],
            db.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Chip = (int?)o.Customer!.Card!.Chip!.Id }).ToList()
                .Select(x => $"{x.Id}:{Show(x.Chip)}"));
    }

    [Theory, MemberData(nameof(Modes))]
    public void Filter_on_reference_of_reference(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        Assert.Equal([2, 3, 4],
            db.Orders.Where(o => o.Customer!.Card!.Number == null).OrderBy(o => o.Id).Select(o => o.Id).ToList());
        Assert.Empty(db.Orders.Where(o => o.Customer!.Card!.Number == "orphan").Select(o => o.Id).ToList());
    }

    [Theory, MemberData(nameof(Modes))]
    public void Count_and_paging_after_the_join(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        Assert.Equal(3, db.Orders.Count(o => o.Customer!.Card!.Number == null));
        Assert.Equal(["2:-", "3:-"],
            db.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Card = (int?)o.Customer!.Card!.Id }).Skip(1).Take(2).ToList()
                .Select(x => $"{x.Id}:{Show(x.Card)}"));
        Assert.Equal(["2:-", "3:-"],
            db.Orders.Include(o => o.Customer!.Card).OrderBy(o => o.Id).Skip(1).Take(2).ToList()
                .Select(o => $"{o.Id}:{Show(o.Customer?.Card?.Id)}"));
    }

    [Theory, MemberData(nameof(Modes))]
    public void ThenInclude_collection_of_a_missing_reference(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        Assert.Equal(["1:1,2", "2:none", "3:none", "4:"],
            db.Orders.Include(o => o.Customer!.Notes).OrderBy(o => o.Id).ToList()
                .Select(o => $"{o.Id}:{(o.Customer == null ? "none" : string.Join(",", o.Customer.Notes.Select(n => n.Id).Order()))}"));
        Assert.Equal([1, 2], db.ChangeTracker.Entries<Note>().Select(e => e.Entity.Id).Order());
    }

    [Theory, MemberData(nameof(Modes))]
    public void ThenInclude_collection_and_reference_of_a_missing_reference(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        AssertRows(mode, ["1:1:1,2", "2:-:none", "3:-:none", "4:-:"],
            () => db.Orders.Include(o => o.Customer!.Notes).Include(o => o.Customer!.Card).OrderBy(o => o.Id).ToList()
                .Select(o => $"{o.Id}:{Show(o.Customer?.Card?.Id)}:"
                             + (o.Customer == null ? "none" : string.Join(",", o.Customer.Notes.Select(n => n.Id).Order()))),
            refusedIn: MongoQueryProvider.NativeOnly);
    }

    // These have no translation in any mode. One that is added has to return the same rows as the navigations above.
    [Theory, MemberData(nameof(Modes))]
    public void Shapes_that_are_refused(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        AssertRefused(() => db.Orders.SelectMany(o => o.Customer!.Notes, (o, n) => new { OrderId = o.Id, NoteId = n.Id }).ToList());
        AssertRefused(() => db.Orders.Select(o => new { o.Id, Notes = o.Customer!.Notes.ToList() }).ToList());
        AssertRefused(() => db.Orders.Select(o => new { o.Id, o.Customer, o.Customer!.Notes }).ToList());
        AssertRefused(() => (from o in db.Orders
                             join c in db.Customers on o.CustomerId equals c.Id into cs
                             from c in cs.DefaultIfEmpty()
                             select new { o, c, Notes = c.Notes.ToList() }).ToList());
        AssertRefused(() => db.Orders.Select(o => new { o.Id, Count = o.Customer!.Notes.Count() }).ToList());
        AssertRefused(() => db.Orders.Select(o => new { o.Id, Badge = (int?)o.Site!.Badge!.Id }).ToList());
        AssertRefused(() => db.Orders.Include(o => o.Site!.Badge).ToList());
    }

    [Theory, MemberData(nameof(Modes))]
    public void Explicit_left_joins_on_a_key(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        AssertRows(mode, ["1:1", "2:-", "3:-", "4:-"],
            () => (from o in db.Orders
                   join c in db.Customers on o.CustomerId equals c.Id into cs
                   from c in cs.DefaultIfEmpty()
                   join k in db.Cards on c.Id equals k.CustomerId into ks
                   from k in ks.DefaultIfEmpty()
                   select new { o.Id, Card = (int?)k.Id }).ToList()
                .OrderBy(x => x.Id).Select(x => $"{x.Id}:{Show(x.Card)}"));
    }

    [Theory, MemberData(nameof(Modes))]
    public void Explicit_left_joins_on_a_composite_key(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        Assert.Equal(["1:1", "2:-", "3:-", "4:-"],
            (from o in db.Orders
             join s in db.Sites on new { A = o.SiteA, B = o.SiteB } equals new { A = (int?)s.A, B = (int?)s.B } into ss
             from s in ss.DefaultIfEmpty()
             join b in db.Badges on new { A = (int?)s.A, B = (int?)s.B } equals new { A = b.SiteA, B = b.SiteB } into bs
             from b in bs.DefaultIfEmpty()
             select new { o.Id, Badge = (int?)b.Id }).ToList()
            .OrderBy(x => x.Id).Select(x => $"{x.Id}:{Show(x.Badge)}"));
    }

    // Order 4's customer has a null region and matches the cards with none, as before. Orders 2 and 3 have no customer and match nothing.
    [Theory, MemberData(nameof(Modes))]
    public void Explicit_left_joins_on_a_nullable_value_keep_matching_null_to_null(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        AssertRows(mode, ["1:1", "2:-", "3:-", "4:2", "4:3"],
            () => (from o in db.Orders
                   join c in db.Customers on o.CustomerId equals c.Id into cs
                   from c in cs.DefaultIfEmpty()
                   join k in db.Cards on c.Region equals k.Region into ks
                   from k in ks.DefaultIfEmpty()
                   select new { o.Id, Card = (int?)k.Id }).ToList()
                .OrderBy(x => x.Id).ThenBy(x => x.Card).Select(x => $"{x.Id}:{Show(x.Card)}"));
    }

    [Theory, MemberData(nameof(Modes))]
    public void Explicit_left_joins_on_nullable_values_keep_matching_null_to_null(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        AssertRows(mode, ["1:1", "2:-", "3:-", "4:2", "4:3"],
            () => (from o in db.Orders
                   join c in db.Customers on o.CustomerId equals c.Id into cs
                   from c in cs.DefaultIfEmpty()
                   join k in db.Cards on new { c.Region, c.Zone } equals new { k.Region, k.Zone } into ks
                   from k in ks.DefaultIfEmpty()
                   select new { o.Id, Card = (int?)k.Id }).ToList()
                .OrderBy(x => x.Id).ThenBy(x => x.Card).Select(x => $"{x.Id}:{Show(x.Card)}"));
    }

    [Theory, MemberData(nameof(Modes))]
    public void Join_of_the_root_on_a_nullable_value_keeps_matching_null_to_null(MongoQueryProvider mode)
    {
        using var db = Setup(mode);
        Assert.Equal(["1:1", "3:2", "3:3"],
            db.Customers.Join(db.Cards, c => c.Region, k => k.Region, (c, k) => new { c.Id, Card = k.Id }).ToList()
                .OrderBy(x => x.Id).ThenBy(x => x.Card).Select(x => $"{x.Id}:{x.Card}"));
    }

    [Fact]
    public void The_lookup_through_a_missing_reference_uses_the_foreign_key_index()
    {
        var logs = new List<string>();
        using var db = Setup(MongoQueryProvider.NativeOnly, logs.Add);
        var cards = database.OpenCollection(db.CardsCollection);
        cards.Indexes.CreateOne(new Driver.CreateIndexModel<BsonDocument>(new BsonDocument("CustomerId", 1)));

        _ = db.Orders.Select(o => new { o.Id, Card = (int?)o.Customer!.Card!.Id }).ToList();

        var mql = logs.Last(l => l.Contains(".aggregate("));
        var pipeline = MongoDB.Bson.Serialization.BsonSerializer.Deserialize<BsonArray>(
            mql[(mql.IndexOf(".aggregate(", StringComparison.Ordinal) + ".aggregate(".Length)..mql.LastIndexOf(')')]);
        var explained = database.MongoDatabase.RunCommand<BsonDocument>(new BsonDocument
        {
            {
                "explain", new BsonDocument
                {
                    { "aggregate", db.OrdersCollection }, { "pipeline", pipeline }, { "cursor", new BsonDocument() }
                }
            },
            { "verbosity", "executionStats" }
        });

        var lookup = Assert.Single(explained["stages"].AsBsonArray,
            s => s.AsBsonDocument.TryGetValue("$lookup", out var l) && l["as"] == "_lookup_Card");
        Assert.Contains("CustomerId_1", lookup["indexesUsed"].AsBsonArray.Select(i => i.AsString));
        Assert.Equal(0, lookup["collectionScans"].ToInt32());
    }

    // A mode that can't translate a shape has to say so: it can never return other rows.
    private static void AssertRows(
        MongoQueryProvider mode, string[] expected, Func<IEnumerable<string>> query, params MongoQueryProvider[] refusedIn)
    {
        if (refusedIn.Contains(mode))
        {
            AssertRefused(() => query().ToList());
        }
        else
        {
            Assert.Equal(expected, query());
        }
    }

    private static void AssertRefused(Func<object> query)
    {
        var exception = Assert.ThrowsAny<Exception>(query);
        Assert.True(
            exception is InvalidOperationException or NotSupportedException or NativeTranslationNotSupportedException,
            exception.ToString());
    }

    private static string Show(int? value)
        => value?.ToString() ?? "-";

    private MissingReferenceContext Setup(MongoQueryProvider mode, Action<string>? log = null)
    {
        var suffix = "_" + Guid.NewGuid().ToString("N")[..8];
        var db = new MissingReferenceContext(database, suffix, mode, log);

        // Order 2 has no customer, order 3's customer does not exist, and order 4's customer has nothing.
        Insert("Orders", """
            { _id: 1, CustomerId: 1, SiteA: 1, SiteB: 1 }
            { _id: 2, CustomerId: null, SiteA: null, SiteB: null }
            { _id: 3, CustomerId: 99, SiteA: 99, SiteB: 1 }
            { _id: 4, CustomerId: 3, SiteA: 2, SiteB: 2 }
            """);
        Insert("Customers", """
            { _id: 1, Region: "North", Zone: "A" }
            { _id: 3, Region: null, Zone: null }
            """);
        Insert("Cards", """
            { _id: 1, CustomerId: 1, Number: "one", Region: "North", Zone: "A" }
            { _id: 2, CustomerId: null, Number: "orphan", Region: null, Zone: null }
            { _id: 3, Number: "orphan" }
            """);
        Insert("Chips", """
            { _id: 1, CardId: 1 }
            { _id: 2, CardId: null }
            { _id: 3 }
            """);
        Insert("Notes", """
            { _id: 1, CustomerId: 1 }
            { _id: 2, CustomerId: 1 }
            { _id: 3, CustomerId: null }
            { _id: 4 }
            """);
        Insert("Sites", """
            { _id: { A: 1, B: 1 } }
            { _id: { A: 2, B: 2 } }
            """);
        Insert("Badges", """
            { _id: 1, SiteA: 1, SiteB: 1 }
            { _id: 2, SiteA: null, SiteB: null }
            { _id: 3 }
            """);

        return db;

        void Insert(string name, string documents)
            => database.OpenCollection(name + suffix).Insert(
                documents.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(BsonDocument.Parse).ToArray());
    }

    public class Order
    {
        public int Id { get; set; }
        public int? CustomerId { get; set; }
        public Customer? Customer { get; set; }
        public int? SiteA { get; set; }
        public int? SiteB { get; set; }
        public Site? Site { get; set; }
    }

    public class Customer
    {
        public int Id { get; set; }
        public string? Region { get; set; }
        public string? Zone { get; set; }
        public Card? Card { get; set; }
        public List<Note> Notes { get; set; } = [];
    }

    public class Card
    {
        public int Id { get; set; }
        public int? CustomerId { get; set; }
        public string? Number { get; set; }
        public string? Region { get; set; }
        public string? Zone { get; set; }
        public Chip? Chip { get; set; }
    }

    public class Chip
    {
        public int Id { get; set; }
        public int? CardId { get; set; }
    }

    public class Note
    {
        public int Id { get; set; }
        public int? CustomerId { get; set; }
    }

    public class Site
    {
        public int A { get; set; }
        public int B { get; set; }
        public Badge? Badge { get; set; }
    }

    public class Badge
    {
        public int Id { get; set; }
        public int? SiteA { get; set; }
        public int? SiteB { get; set; }
    }

    public class MissingReferenceContext(
        TemporaryDatabaseFixture fixture, string suffix, MongoQueryProvider mode, Action<string>? log) : DbContext
    {
        public DbSet<Order> Orders { get; set; } = null!;
        public DbSet<Customer> Customers { get; set; } = null!;
        public DbSet<Card> Cards { get; set; } = null!;
        public DbSet<Site> Sites { get; set; } = null!;
        public DbSet<Badge> Badges { get; set; } = null!;

        public string OrdersCollection => "Orders" + suffix;
        public string CardsCollection => "Cards" + suffix;

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            optionsBuilder
                .UseMongoDB(
                    fixture.Client, fixture.MongoDatabase.DatabaseNamespace.DatabaseName, o => o.UseQueryProvider(mode))
                .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));

            if (log != null)
            {
                optionsBuilder.EnableSensitiveDataLogging().LogTo(log);
            }
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Order>(b =>
            {
                b.ToCollection("Orders" + suffix);
                b.HasOne(o => o.Customer).WithMany().HasForeignKey(o => o.CustomerId);
                b.HasOne(o => o.Site).WithMany().HasForeignKey(o => new { o.SiteA, o.SiteB });
            });
            modelBuilder.Entity<Customer>(b =>
            {
                b.ToCollection("Customers" + suffix);
                b.HasOne(c => c.Card).WithOne().HasForeignKey<Card>(k => k.CustomerId);
                b.HasMany(c => c.Notes).WithOne().HasForeignKey(n => n.CustomerId);
            });
            modelBuilder.Entity<Card>(b =>
            {
                b.ToCollection("Cards" + suffix);
                b.HasOne(k => k.Chip).WithOne().HasForeignKey<Chip>(c => c.CardId);
            });
            modelBuilder.Entity<Chip>().ToCollection("Chips" + suffix);
            modelBuilder.Entity<Note>().ToCollection("Notes" + suffix);
            modelBuilder.Entity<Site>(b =>
            {
                b.ToCollection("Sites" + suffix);
                b.HasKey(s => new { s.A, s.B });
                b.HasOne(s => s.Badge).WithOne().HasForeignKey<Badge>(x => new { x.SiteA, x.SiteB });
            });
            modelBuilder.Entity<Badge>().ToCollection("Badges" + suffix);
        }

        private sealed class IgnoreCacheKeyFactory : IModelCacheKeyFactory
        {
            private static int _count;

            public object Create(DbContext context, bool designTime) => Interlocked.Increment(ref _count);
        }
    }
}
