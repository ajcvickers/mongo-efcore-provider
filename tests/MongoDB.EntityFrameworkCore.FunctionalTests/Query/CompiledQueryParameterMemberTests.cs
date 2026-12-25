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

using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Linq;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A compiled query that computes something from its parameters: a member of an entity or of a filter object, a method, a date part.
/// EF Core leaves that in the query, and the provider evaluates it once per execution (#293).
/// </summary>
/// <remarks>
/// The rows are ann (Paris, zip 1, rank 1, card t-ann) and bob (no city, zip 2, no rank, no card). Each compiled query runs with every
/// argument in turn, so a value kept from an earlier execution would give a wrong answer.
/// </remarks>
[XUnitCollection("QueryTests")]
public class CompiledQueryParameterMemberTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    private static readonly DateTime Day = new(2020, 5, 6, 0, 0, 0, DateTimeKind.Utc);

    public enum Level { Low, High }

    [Flags]
    public enum Marks { None = 0, New = 1, Old = 2 }

    public class Address
    {
        public string? City { get; set; }
        public int Zip { get; set; }
        public DateTime Since { get; set; }
    }

    public class Card
    {
        public string Tag { get; set; } = null!;
    }

    public class Customer
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = null!;
        public int? Rank { get; set; }
        public Level Level { get; set; }
        public Marks Marks { get; set; }
        public Address Address { get; set; } = null!;
        public Card? Card { get; set; }
        public List<string> Tags { get; set; } = [];

        public string FirstTag() => Tags[0];
    }

    public class Filter
    {
        public string? Name;
        public string[] Names { get; set; } = [];
        public int? Rank { get; set; }
        public int Count { get; set; }
        public Address? Address { get; set; }
    }

    private sealed class ShopContext(DbContextOptions options, string collection) : DbContext(options)
    {
        public DbSet<Customer> Customers => Set<Customer>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Customer>(b =>
            {
                b.ToCollection(collection);
                b.ComplexProperty(c => c.Address);
                b.OwnsOne(c => c.Card);
                b.Property(c => c.Level).HasConversion<string>();
                b.Property<string>("Secret").HasDefaultValue("s");
            });
    }

    private ShopContext Seed([CallerMemberName] string name = "", MongoQueryProvider mode = MongoQueryProvider.NativeOnly)
    {
        var db = new ShopContext(
            new DbContextOptionsBuilder<ShopContext>()
                .UseMongoDB(
                    database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName,
                    o => o.UseQueryProvider(mode))
                .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
                .Options,
            name);

        db.AddRange(
            new Customer
            {
                Name = "ann", Rank = 1, Level = Level.Low, Marks = Marks.New | Marks.Old, Tags = ["x"], Card = new Card { Tag = "t-ann" },
                Address = new Address { City = "Paris", Zip = 1, Since = Day }
            },
            new Customer
            {
                Name = "bob", Level = Level.High, Marks = Marks.New, Tags = ["y"], Address = new Address { Zip = 2, Since = Day.AddYears(1) }
            });
        db.SaveChanges();
        db.ChangeTracker.Clear();
        return db;
    }

    private static Customer Like(string name = "ann", int? rank = 1, Address? address = null, Card? card = null)
        => new()
        {
            Name = name, Rank = rank, Level = Level.High, Tags = ["ann", "zed"], Card = card,
            Address = address ?? new Address { City = "Paris", Zip = 1, Since = Day }
        };

    private static Customer WithoutAddress()
    {
        var customer = Like();
        customer.Address = null!;
        return customer;
    }

    private static void AssertRows<TArgument>(
        ShopContext db,
        Expression<Func<ShopContext, TArgument, IQueryable<string>>> query,
        params (TArgument Argument, string Expected)[] cases)
    {
        var compiled = EF.CompileQuery(query);
        foreach (var (argument, expected) in cases)
            Assert.Equal(expected, string.Join(",", compiled(db, argument)));
    }

    [Fact]
    public void Member_of_an_entity()
    {
        using var db = Seed();
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Name == o.Name).Select(x => x.Name),
            (Like("ann"), "ann"), (Like("bob"), "bob"), (Like("eve"), ""));
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Rank == o.Rank).Select(x => x.Name),
            (Like(rank: 1), "ann"), (Like(rank: null), "bob"));
    }

    [Fact]
    public void Member_is_written_as_the_property_it_is_compared_with()
    {
        using var db = Seed();
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Level == o.Level).Select(x => x.Name), (Like(), "bob"));
    }

    [Fact]
    public void Member_of_an_owned_or_complex_object()
    {
        using var db = Seed();
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Address.City == o.Address.City).Select(x => x.Name),
            (Like(), "ann"), (Like(address: new Address()), "bob"));
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Card!.Tag == o.Card!.Tag).Select(x => x.Name),
            (Like(card: new Card { Tag = "t-ann" }), "ann"));
    }

    [Fact]
    public void Whole_owned_or_complex_object()
    {
        using var db = Seed();
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Address == o.Address).Select(x => x.Name),
            (Like(), "ann"), (Like(address: new Address { City = "Paris", Zip = 9, Since = Day }), ""));
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Card == o.Card).Select(x => x.Name),
            (Like(card: new Card { Tag = "t-ann" }), "ann"), (Like(card: new Card { Tag = "other" }), ""));
    }

    [Fact]
    public void EF_Property_of_an_entity()
    {
        using var db = Seed();
        AssertRows(
            db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Name == EF.Property<string>(o, "Name")).Select(x => x.Name),
            (Like("ann"), "ann"), (Like("bob"), "bob"));
    }

    [Fact]
    public void Shadow_property_of_an_entity_is_refused()
    {
        // Its value is in the change tracker of the context that loaded the entity, not in the object.
        using var db = Seed();
        var compiled = EF.CompileQuery(
            (ShopContext c, Customer o) => c.Customers.Where(x => EF.Property<string>(x, "Secret") == EF.Property<string>(o, "Secret")));

        Assert.NotNull(Record.Exception(() => compiled(db, Like()).ToList()));
    }

    [Fact]
    public void Member_of_a_filter_object()
    {
        using var db = Seed();
        AssertRows(db, (ShopContext c, Filter f) => c.Customers.Where(x => x.Name == f.Name).Select(x => x.Name),
            (new Filter { Name = "ann" }, "ann"), (new Filter { Name = "bob" }, "bob"), (new Filter(), ""));
        AssertRows(db, (ShopContext c, Filter f) => c.Customers.Where(x => f.Names.Contains(x.Name)).Select(x => x.Name),
            (new Filter { Names = ["bob"] }, "bob"), (new Filter(), ""));
        AssertRows(db, (ShopContext c, Filter f) => c.Customers.OrderBy(x => x.Name).Take(f.Count).Select(x => x.Name),
            (new Filter { Count = 1 }, "ann"), (new Filter { Count = 2 }, "ann,bob"));
        AssertRows(db, (ShopContext c, Filter f) => c.Customers.OrderBy(x => x.Rank == f.Rank ? 0 : 1).Select(x => x.Name),
            (new Filter { Rank = 1 }, "ann,bob"), (new Filter(), "bob,ann"));
    }

    [Fact]
    public void Member_selected_with_a_row()
    {
        using var db = Seed();
        AssertRows(db, (ShopContext c, Filter f) => c.Customers.OrderBy(x => x.Name).Select(x => x.Name + f.Name),
            (new Filter { Name = "!" }, "ann!,bob!"), (new Filter { Name = "?" }, "ann?,bob?"));

        var compiled = EF.CompileQuery(
            (ShopContext c, Filter f) => c.Customers.OrderBy(x => x.Name).Select(x => new { x.Name, f.Count, Nested = new { f.Rank } }));
        foreach (var count in new[] { 3, 4 })
        {
            var row = compiled(db, new Filter { Count = count, Rank = count * 2 }).First();
            Assert.Equal(("ann", count, count * 2), (row.Name, row.Count, row.Nested.Rank));
        }
    }

    [Fact]
    public void Member_in_a_constructed_object()
    {
        using var db = Seed();

        // The constructor argument comes from the parameter, the other member from the row.
        var initialized = EF.CompileQuery(
            (ShopContext c, Filter f) => c.Customers.OrderBy(x => x.Name).Select(x => new Labeled(f.Name!) { Name = x.Name }));
        Assert.Equal(["p:ann", "p:bob"], initialized(db, new Filter { Name = "p" }).ToList().Select(l => l.Label + ":" + l.Name));
        Assert.Equal(["q:ann", "q:bob"], initialized(db, new Filter { Name = "q" }).ToList().Select(l => l.Label + ":" + l.Name));

        AssertRows(
            db, (ShopContext c, Filter f) => c.Customers.Where(x => new[] { f.Name, "eve" }.Contains(x.Name)).Select(x => x.Name),
            (new Filter { Name = "ann" }, "ann"), (new Filter { Name = "bob" }, "bob"));
        AssertRows(
            db, (ShopContext c, Filter f) => c.Customers.Where(x => new List<string?> { f.Name, "eve" }.Contains(x.Name)).Select(x => x.Name),
            (new Filter { Name = "ann" }, "ann"), (new Filter { Name = "bob" }, "bob"));

        // A construction in one branch of the projection.
        var branch = EF.CompileQuery(
            (ShopContext c, Filter f) => c.Customers.OrderBy(x => x.Name).Select(x => x.Rank == 1 ? new Labeled(f.Name!) : null));
        Assert.Equal(["p", null], branch(db, new Filter { Name = "p" }).ToList().Select(l => l?.Label));
        Assert.Equal(["q", null], branch(db, new Filter { Name = "q" }).ToList().Select(l => l?.Label));

        AssertRows(
            db,
            (ShopContext c, Filter f) => c.Customers
                .Where(x => new { x.Name, x.Address.Zip } == new { Name = f.Name!, Zip = f.Count }).Select(x => x.Name),
            (new Filter { Name = "ann", Count = 1 }, "ann"), (new Filter { Name = "ann", Count = 2 }, ""));
    }

    public class Labeled(string label)
    {
        public string Label { get; } = label;
        public string? Name { get; set; }
    }

    [Fact]
    public void Member_in_a_grouping_key()
    {
        using var db = Seed();
        var compiled = EF.CompileQuery(
            (ShopContext c, Filter f) => c.Customers.GroupBy(x => x.Rank == f.Rank).Select(g => new { g.Key, Count = g.Count() }));

        Assert.Equal([(false, 1), (true, 1)], compiled(db, new Filter { Rank = 1 }).ToList().Select(r => (r.Key, r.Count)).Order());
        Assert.Equal([(false, 2)], compiled(db, new Filter { Rank = 7 }).ToList().Select(r => (r.Key, r.Count)));
    }

    [Fact]
    public void Computed_value()
    {
        using var db = Seed();
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Address.Zip == o.Address.Zip + 1).Select(x => x.Name),
            (Like(), "bob"), (Like(address: new Address()), "ann"));
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Name == o.Name.ToLower()).Select(x => x.Name),
            (Like("ANN"), "ann"));
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Name == o.FirstTag()).Select(x => x.Name), (Like(), "ann"));
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Name.StartsWith(o.Name)).Select(x => x.Name),
            (Like("a"), "ann"), (Like("b"), "bob"));
        AssertRows(
            db, (ShopContext c, Customer o) => c.Customers.Where(x => o.Tags.Where(t => t != "zed").Contains(x.Name)).Select(x => x.Name),
            (Like(), "ann"));

        // The lambda reads the parameter too.
        AssertRows(
            db, (ShopContext c, Filter f) => c.Customers.Where(x => f.Names.Where(n => n != f.Name).Contains(x.Name)).Select(x => x.Name),
            (new Filter { Names = ["ann", "bob"], Name = "ann" }, "bob"), (new Filter { Names = ["ann", "bob"], Name = "bob" }, "ann"));
        AssertRows(
            db,
            (ShopContext c, Filter f) => c.Customers.Where(x => f.Names.OrderBy(n => n == f.Name).Contains(x.Name)).Select(x => x.Name),
            (new Filter { Names = ["ann"], Name = "ann" }, "ann"));
    }

    [Fact]
    public void Member_of_a_scalar_or_an_array()
    {
        using var db = Seed();
        AssertRows(db, (ShopContext c, DateTime d) => c.Customers.Where(x => x.Address.Since.Year == d.Year).Select(x => x.Name),
            (Day, "ann"), (Day.AddYears(1), "bob"));
        AssertRows(db, (ShopContext c, DateTime d) => c.Customers.Where(x => x.Address.Since == new DateTime(d.Year, 5, 6, 0, 0, 0, DateTimeKind.Utc)).Select(x => x.Name),
            (Day.AddDays(3), "ann"));
        AssertRows(db, (ShopContext c, string s) => c.Customers.Where(x => x.Address.Zip == s.Length).Select(x => x.Name),
            ("a", "ann"), ("ab", "bob"));
        AssertRows(db, (ShopContext c, string[] a) => c.Customers.Where(x => x.Name == a[0] && x.Address.Zip == a.Length).Select(x => x.Name),
            (["ann"], "ann"), (["bob", "ann"], "bob"));
        AssertRows(db, (ShopContext c, int? r) => c.Customers.Where(x => !r.HasValue || x.Rank == r.Value).Select(x => x.Name),
            (1, "ann"), (null, "ann,bob"));
    }

    [Fact]
    public void Value_behind_a_null_check_is_only_read_when_it_is_needed()
    {
        using var db = Seed();
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => o.Address == null || x.Address.Zip == o.Address.Zip).Select(x => x.Name),
            (Like(), "ann"), (WithoutAddress(), "ann,bob"));
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => o.Address != null && x.Address.Zip == o.Address.Zip).Select(x => x.Name),
            (Like(), "ann"), (WithoutAddress(), ""));
        AssertRows(db, (ShopContext c, Customer? o) => c.Customers.Where(x => o == null || x.Name == o.Name).Select(x => x.Name),
            (Like("bob"), "bob"), (null, "ann,bob"));
        AssertRows(
            db, (ShopContext c, Filter f) => c.Customers.Where(x => f.Address == null ? x.Rank == null : x.Address.City == f.Address.City).Select(x => x.Name),
            (new Filter { Address = new Address { City = "Paris" } }, "ann"), (new Filter(), "bob"));
        AssertRows(
            db,
            (ShopContext c, Filter f) => c.Customers
                .Where(x => f.Address == null || (f.Address.City != null && x.Address.City!.StartsWith(f.Address.City)))
                .Select(x => x.Name),
            (new Filter { Address = new Address { City = "Pa" } }, "ann"), (new Filter { Address = new Address() }, ""), (new Filter(), "ann,bob"));
    }

    [Fact]
    public void Null_check_guards_the_rest_of_a_chain_of_conditions()
    {
        // `a && b && c` is `(a && b) && c`: the check is only part of the left side, which reads the row too.
        using var db = Seed();
        AssertRows(
            db, (ShopContext c, Customer? o) => c.Customers.Where(x => o != null && x.Rank > 0 && x.Name == o.Name).Select(x => x.Name),
            (Like("ann"), "ann"), (Like("bob"), ""), (null, ""));
        AssertRows(
            db, (ShopContext c, Customer? o) => c.Customers.Where(x => x.Rank > 0 && o != null && x.Name == o.Name).Select(x => x.Name),
            (Like("ann"), "ann"), (null, ""));
        AssertRows(
            db, (ShopContext c, Customer? o) => c.Customers.Where(x => x.Rank > 0 || o == null || x.Name == o.Name).Select(x => x.Name),
            (Like("eve"), "ann"), (Like("bob"), "ann,bob"), (null, "ann,bob"));
        AssertRows(
            db,
            (ShopContext c, Customer? o) => c.Customers
                .Where(x => o != null && x.Rank > 0 && o.Address != null && x.Address.City == o.Address.City).Select(x => x.Name),
            (Like(), "ann"), (WithoutAddress(), ""), (null, ""));
        AssertRows(
            db, (ShopContext c, Customer? o) => c.Customers.Where(x => (o != null && x.Rank > 0) ? x.Name == o.Name : x.Rank == null).Select(x => x.Name),
            (Like("ann"), "ann,bob"), (null, "bob"));
        AssertRows(
            db, (ShopContext c, Filter f) => c.Customers.Where(x => x.Name == (f.Name ?? f.Address!.City)).Select(x => x.Name),
            (new Filter { Name = "ann" }, "ann"), (new Filter { Address = new Address { City = "bob" } }, "bob"));
    }

    [Fact]
    public void Negated_null_check_guards_the_rest_of_the_condition()
    {
        // In the default mode, because the native translator refuses to negate a condition that contains a boolean parameter.
        using var db = Seed(mode: MongoQueryProvider.Native);
        AssertRows(
            db, (ShopContext c, Customer? o) => c.Customers.Where(x => !(o == null || x.Rank > 0) && x.Name == o!.Name).Select(x => x.Name),
            (Like("bob"), "bob"), (null, ""));
    }

    [Fact]
    public void Method_that_only_the_server_can_run_is_not_called()
    {
        // EF.Functions and the driver's own methods throw when they are called. These two have no native translation, and must be refused for
        // that reason.
        using var db = Seed();
        var like = EF.CompileQuery((ShopContext c, Filter f) => c.Customers.Where(x => EF.Functions.Like(f.Name!, "a%")));
        Assert.Throws<NativeTranslationNotSupportedException>(() => like(db, new Filter { Name = "ann" }).ToList());

        var truncated = EF.CompileQuery(
            (ShopContext c, DateTime d) => c.Customers.Where(x => x.Address.Since > d.Truncate(DateTimeUnit.Year)));
        Assert.Throws<NativeTranslationNotSupportedException>(() => truncated(db, Day).ToList());
    }

    [Fact]
    public void Converted_member()
    {
        using var db = Seed();
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => object.Equals(x.Rank, o.Rank)).Select(x => x.Name),
            (Like(rank: 1), "ann"), (Like(rank: null), "bob"));
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Name.Equals((object)o.Name)).Select(x => x.Name),
            (Like("bob"), "bob"));
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Marks.HasFlag(o.Marks)).Select(x => x.Name),
            (new Customer { Name = "", Marks = Marks.Old }, "ann"), (new Customer { Name = "", Marks = Marks.New }, "ann,bob"));
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Marks == o.Marks).Select(x => x.Name),
            (new Customer { Name = "", Marks = Marks.New }, "bob"));
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.Where(x => x.Rank == (int)o.Level).Select(x => x.Name),
            (new Customer { Name = "", Level = Level.High }, "ann"), (new Customer { Name = "", Level = Level.Low }, ""));
        AssertRows(db, (ShopContext c, Customer o) => c.Customers.OrderBy(x => x.Name).Take((int)o.Marks).Select(x => x.Name),
            (new Customer { Name = "", Marks = Marks.New }, "ann"), (new Customer { Name = "", Marks = Marks.New | Marks.Old }, "ann,bob"));
    }

    [Fact]
    public void Member_of_null_throws()
    {
        using var db = Seed();
        var compiled = EF.CompileQuery((ShopContext c, Customer o) => c.Customers.Where(x => x.Address.City != o.Address.City));

        Assert.Throws<NullReferenceException>(() => compiled(db, WithoutAddress()).ToList());
        Assert.Equal("bob", compiled(db, Like()).Single().Name);
    }

    [Fact]
    public void Clock_beside_a_member_is_read_for_each_execution()
    {
        using var db = Seed();
        AssertRows(
            db, (ShopContext c, Filter f) => c.Customers.Where(x => x.Address.Since < DateTime.UtcNow.AddYears(f.Count)).Select(x => x.Name),
            (new Filter { Count = 0 }, "ann,bob"), (new Filter { Count = -500 }, ""));
    }

    [Fact]
    public async Task Async_query()
    {
        await using var db = Seed();
        var compiled = EF.CompileAsyncQuery((ShopContext c, Customer o) => c.Customers.Single(x => x.Address.Zip == o.Address.Zip));

        Assert.Equal("ann", (await compiled(db, Like())).Name);
        Assert.Equal("bob", (await compiled(db, Like(address: new Address { Zip = 2 }))).Name);
    }

#if EF9
    // From EF10 on, ExecuteUpdate takes a delegate, which a compiled query can't contain.
    [Fact]
    public void Bulk_update()
    {
        using var db = Seed();
        var compiled = EF.CompileQuery(
            (ShopContext c, Filter f) => c.Customers.Where(x => x.Name == f.Name).ExecuteUpdate(s => s.SetProperty(x => x.Name, f.Name + "!")));

        Assert.Equal(1, compiled(db, new Filter { Name = "ann" }));
        Assert.Equal(1, compiled(db, new Filter { Name = "bob" }));
        Assert.Equal(["ann!", "bob!"], db.Customers.Select(x => x.Name).ToList().Order());
    }
#endif

#if !EF8
    [Fact]
    public void Bulk_delete()
    {
        using var db = Seed();
        var compiled = EF.CompileQuery((ShopContext c, Customer o) => c.Customers.Where(x => x.Address.Zip == o.Address.Zip).ExecuteDelete());

        Assert.Equal(0, compiled(db, Like(address: new Address { Zip = 9 })));
        Assert.Equal(1, compiled(db, Like()));
        Assert.Equal("bob", db.Customers.Single().Name);
    }
#endif
}
