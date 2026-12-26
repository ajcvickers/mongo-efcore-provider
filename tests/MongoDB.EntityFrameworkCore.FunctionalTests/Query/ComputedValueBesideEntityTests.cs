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
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A computed value selected beside an entity, an owned object or a collection (#248). Every query is compared with LINQ over the same objects in
/// memory. The driver returns whole documents for such a projection, so a value that is computed on the server can only come from the native pipeline.
/// </summary>
[XUnitCollection("QueryTests")]
public class ComputedValueBesideEntityTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Customer
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int Rank { get; set; }
        public Place? Home { get; set; }
        public List<Order> Orders { get; set; } = [];
    }

    public class Order
    {
        public int Id { get; set; }
        public string Label { get; set; } = "";
        public int Total { get; set; }
        public Place? Ship { get; set; }
        public List<Line> Lines { get; set; } = [];
        public int? CustomerId { get; set; }
        public Customer? Customer { get; set; }
    }

    public class Place
    {
        public string City { get; set; } = "";
        public int Floor { get; set; }
    }

    public class Line
    {
        public string Code { get; set; } = "";
        public int Count { get; set; }
    }

    private sealed class Db(DbContextOptions options, string suffix) : DbContext(options)
    {
        public DbSet<Order> Orders => Set<Order>();
        public DbSet<Customer> Customers => Set<Customer>();

        protected override void OnModelCreating(ModelBuilder mb)
        {
            mb.Entity<Customer>(b =>
            {
                b.ToCollection("customers" + suffix);
                b.Property(c => c.Id).ValueGeneratedNever();
                b.OwnsOne(c => c.Home);
                b.HasMany(c => c.Orders).WithOne(o => o.Customer).HasForeignKey(o => o.CustomerId);
            });
            mb.Entity<Order>(b =>
            {
                b.ToCollection("orders" + suffix);
                b.Property(o => o.Id).ValueGeneratedNever();
                b.OwnsOne(o => o.Ship);
                b.OwnsMany(o => o.Lines);
            });
        }
    }

    // Order 3 has no customer, and order 4 one that is not there. Customer 2 has no name and no home.
    private static (Order[] Orders, Customer[] Customers) Data(bool linked)
    {
        Customer[] customers =
        [
            new() { Id = 1, Name = "ann", Rank = 1, Home = new Place { City = "Oslo", Floor = 3 } },
            new() { Id = 2, Rank = 5 }
        ];
        Order[] orders =
        [
            new()
            {
                Id = 1, Label = "one", Total = 10, CustomerId = 1, Ship = new Place { City = "Rome", Floor = 1 },
                Lines = [new Line { Code = "a", Count = 2 }, new Line { Code = "b", Count = 3 }]
            },
            new() { Id = 2, Label = "two", Total = 20, CustomerId = 2, Lines = [new Line { Code = "c", Count = 4 }] },
            new() { Id = 3, Label = "three", Total = 30, Ship = new Place { City = "Bern", Floor = 2 } },
            new() { Id = 4, Label = "four", Total = 40, CustomerId = 99 },
            new() { Id = 5, Label = "five", Total = 50, CustomerId = 1 }
        ];
        if (linked)
        {
            foreach (var order in orders)
            {
                order.Customer = customers.SingleOrDefault(c => c.Id == order.CustomerId);
                order.Customer?.Orders.Add(order);
            }
        }

        return (orders, customers);
    }

    private static string Show(Order o) => $"{o.Label}({o.Total}|{Show(o.Ship)}|{Show(o.Lines)})";
    private static string Show(Customer? c) => c is null ? "none" : $"{c.Name ?? "?"}({c.Rank}|{Show(c.Home)})";
    private static string Show(Place? p) => p is null ? "null" : $"{p.City}{p.Floor}";
    private static string Show(IEnumerable<Line>? ls) => $"[{string.Join(",", (ls ?? []).Select(l => l.Code + l.Count))}]";
    private static string Show(IEnumerable<Order>? os) => $"[{string.Join(",", (os ?? []).OrderBy(o => o.Id).Select(Show))}]";

    private sealed record Shape(Func<Db, IEnumerable<string>> Query, Func<Order[], Customer[], IEnumerable<string>> Expected);

    private static readonly Dictionary<string, Shape> Shapes = new()
    {
        ["Length_of_a_reference"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o, V = (int?)o.Customer!.Name!.Length }).AsEnumerable().Select(x => Show(x.o) + x.V),
            (os, _) => os.Select(o => Show(o) + o.Customer?.Name?.Length)),
        ["Length_of_an_included_reference"] = new(
            db => db.Orders.Include(o => o.Customer).OrderBy(o => o.Id).Select(o => new { o, V = (int?)o.Customer!.Name!.Length }).AsEnumerable()
                .Select(x => Show(x.o) + Show(x.o.Customer) + x.V),
            (os, _) => os.Select(o => Show(o) + Show(o.Customer) + o.Customer?.Name?.Length)),
        ["Comparison_with_a_reference"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o, V = o.Customer!.Rank > 1 }).AsEnumerable().Select(x => Show(x.o) + x.V),
            (os, _) => os.Select(o => Show(o) + (o.Customer?.Rank > 1))),
        ["Conjunction_of_both"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o, V = o.Customer!.Rank == 1 && o.Total > 10 }).AsEnumerable().Select(x => Show(x.o) + x.V),
            (os, _) => os.Select(o => Show(o) + (o.Customer?.Rank == 1 && o.Total > 10))),
        ["Arithmetic_with_a_reference"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o, V = (int?)(o.Customer!.Rank + 1), W = (int?)o.Customer.Rank ?? -1 }).AsEnumerable()
                .Select(x => Show(x.o) + x.V + "/" + x.W),
            (os, _) => os.Select(o => Show(o) + (o.Customer?.Rank + 1) + "/" + (o.Customer?.Rank ?? -1))),
        ["Missing_reference"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o, None = o.Customer == null }).AsEnumerable().Select(x => Show(x.o) + x.None),
            (os, _) => os.Select(o => Show(o) + (o.Customer == null))),
        ["Missing_reference_beside_its_collection"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { None = o.Customer == null, o, Orders = o.Customer!.Orders.ToList() }).AsEnumerable()
                .Select(x => Show(x.o) + x.None + Show(x.Orders)),
            (os, _) => os.Select(o => Show(o) + (o.Customer == null) + Show(o.Customer?.Orders))),
        ["Missing_reference_with_an_included_collection"] = new(
            db => db.Orders.AsTracking().Include(o => o.Customer!.Orders).OrderBy(o => o.Id).Select(o => new { o, Some = o.Customer != null }).AsEnumerable()
                .Select(x => Show(x.o) + x.Some + Show(x.o.Customer) + Show(x.o.Customer?.Orders)),
            (os, _) => os.Select(o => Show(o) + (o.Customer != null) + Show(o.Customer) + Show(o.Customer?.Orders))),
        ["Values_beside_a_collection_of_a_reference"] = new(
            db => db.Orders.OrderBy(o => o.Id)
                .Select(o => new { Orders = o.Customer!.Orders.ToList(), Rank = (int?)o.Customer.Rank * 2, Text = o.Customer != null ? o.Customer.Name : "-", N = o.Total + 1 })
                .AsEnumerable().Select(x => Show(x.Orders) + x.Rank + x.Text + x.N),
            (os, _) => os.Select(o => Show(o.Customer?.Orders) + o.Customer?.Rank * 2 + (o.Customer != null ? o.Customer.Name : "-") + (o.Total + 1))),
        ["Conditional_beside_the_reference"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Customer, Text = o.Customer != null ? o.Customer.Name + "!" : "none" }).AsEnumerable()
                .Select(x => Show(x.Customer) + x.Text),
            (os, _) => os.Select(o => Show(o.Customer) + (o.Customer != null ? o.Customer.Name + "!" : "none"))),
        ["Both_sides_of_a_join"] = new(
            db => db.Orders.Join(db.Customers, o => o.CustomerId, c => (int?)c.Id, (o, c) => new { o, c, Sum = o.Total + c.Rank }).AsEnumerable()
                .OrderBy(x => x.o.Id).Select(x => Show(x.o) + Show(x.c) + x.Sum),
            (os, cs) => os.Join(cs, o => o.CustomerId, c => (int?)c.Id, (o, c) => Show(o) + Show(c) + (o.Total + c.Rank))),
        ["Owned_object_of_a_reference"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Customer!.Home, N = o.Total * 2, o.Ship }).AsEnumerable().Select(x => Show(x.Home) + x.N + Show(x.Ship)),
            (os, _) => os.Select(o => Show(o.Customer?.Home) + o.Total * 2 + Show(o.Ship))),
        ["Constructions"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o, P = new { o.Label, Twice = o.Total * 2, Rank = (int?)o.Customer!.Rank } }).AsEnumerable()
                .Select(x => Show(x.o) + x.P.Label + x.P.Twice + x.P.Rank),
            (os, _) => os.Select(o => Show(o) + o.Label + o.Total * 2 + o.Customer?.Rank)),
        ["Root_without_a_join"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o, Twice = o.Total * 2, o.Lines, N = o.Lines.Count }).AsEnumerable()
                .Select(x => Show(x.o) + x.Twice + Show(x.Lines) + x.N),
            (os, _) => os.Select(o => Show(o) + o.Total * 2 + Show(o.Lines) + o.Lines.Count)),
        ["Owned_object_without_a_join"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Ship, Twice = o.Total * 2, Big = o.Total > 20 }).AsEnumerable()
                .Select(x => Show(x.Ship) + x.Twice + x.Big),
            (os, _) => os.Select(o => Show(o.Ship) + o.Total * 2 + (o.Total > 20))),
        ["Owned_list_without_a_join"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { N = o.Lines.Count, o.Lines, o.Label, Big = o.Lines.Count(l => l.Count > 2) })
                .AsEnumerable().Select(x => x.N + Show(x.Lines) + x.Label + x.Big),
            (os, _) => os.Select(o => o.Lines.Count + Show(o.Lines) + o.Label + o.Lines.Count(l => l.Count > 2))),
        ["Named_as_the_element_it_reads"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { Total = o.Total * 2, o.Lines, o.Ship, Label = o.Label + "!" }).AsEnumerable()
                .Select(x => x.Total + Show(x.Lines) + Show(x.Ship) + x.Label),
            (os, _) => os.Select(o => o.Total * 2 + Show(o.Lines) + Show(o.Ship) + o.Label + "!")),
        ["Named_as_the_element_it_reads_beside_a_reference"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { Total = o.Total * 2, o, Label = o.Label + o.Customer!.Name }).AsEnumerable()
                .Select(x => x.Total + Show(x.o) + x.Label),
            (os, _) => os.Select(o => o.Total * 2 + Show(o) + o.Label + o.Customer?.Name)),
        ["Collection_navigation_without_a_join"] = new(
            db => db.Customers.OrderBy(c => c.Id).Select(c => new { Orders = c.Orders.ToList(), Twice = c.Rank * 2, c.Home }).AsEnumerable()
                .Select(x => Show(x.Orders) + x.Twice + Show(x.Home)),
            (_, cs) => cs.Select(c => Show(c.Orders) + c.Rank * 2 + Show(c.Home))),
        ["Filtered_and_sorted_by_the_value"] = new(
            db => db.Orders.Select(o => new { o, V = o.Total * 2, R = (int?)o.Customer!.Rank + 1 }).Where(x => x.V > 20).OrderByDescending(x => x.V).Skip(1).Take(2)
                .AsEnumerable().Select(x => Show(x.o) + x.V + "/" + x.R),
            (os, _) => os.Where(o => o.Total * 2 > 20).OrderByDescending(o => o.Total).Skip(1).Take(2).Select(o => Show(o) + o.Total * 2 + "/" + (o.Customer?.Rank + 1))),
        ["Filtered_and_sorted_by_the_value_without_a_join"] = new(
            db => db.Orders.Select(o => new { o.Lines, V = o.Total * 2 }).Where(x => x.V > 20).OrderByDescending(x => x.V).Take(3)
                .AsEnumerable().Select(x => Show(x.Lines) + x.V),
            (os, _) => os.Where(o => o.Total * 2 > 20).OrderByDescending(o => o.Total).Take(3).Select(o => Show(o.Lines) + o.Total * 2)),
        ["First"] = new(
            db => db.Orders.OrderByDescending(o => o.Id).Select(o => new { o, V = o.Total + o.Customer!.Rank }).Take(1).ToList().Select(x => Show(x.o) + x.V)
                .Append(db.Orders.OrderBy(o => o.Id).Select(o => new { o, V = o.Total + o.Customer!.Rank }).First().V.ToString()),
            (os, _) => [Show(os[^1]) + 51, "11"]),
        ["Counted"] = new(
            db => [db.Orders.Select(o => new { o, V = o.Total * 2 }).Count(x => x.V > 40).ToString(), db.Orders.Select(o => new { o, V = o.Customer == null }).Count().ToString()],
            (_, _) => ["3", "5"])
    };

    public static TheoryData<string> ShapeNames => new(Shapes.Keys);

    [Theory]
    [MemberData(nameof(ShapeNames))]
    public void Returns_the_rows_of_LINQ_to_objects(string shape)
    {
        var (query, expected) = Shapes[shape];
        var (orders, customers) = Data(linked: true);
        var suffix = Seed();

        Assert.Multiple(
            new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native }.SelectMany(
                mode => new[] { QueryTrackingBehavior.NoTracking, QueryTrackingBehavior.NoTrackingWithIdentityResolution }.Select(tracking => (Action)(() =>
                {
                    using var db = Create(mode, suffix, tracking);
                    Assert.Equal([$"{mode} {tracking}", .. expected(orders, customers)], [$"{mode} {tracking}", .. query(db)]);
                }))).ToArray());
    }

    [Theory]
    [MemberData(nameof(ShapeNames))]
    public void DriverLinq_throws_rather_than_return_other_rows(string shape)
    {
        var (query, expected) = Shapes[shape];
        var (orders, customers) = Data(linked: true);
        using var db = Create(MongoQueryProvider.DriverLinq, Seed(), QueryTrackingBehavior.NoTracking);

        List<string> rows;
        try
        {
            rows = query(db).ToList();
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException)
        {
            return;
        }

        Assert.Equal(expected(orders, customers), rows);
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void An_operator_that_needs_the_fallback_is_refused(MongoQueryProvider mode)
    {
        using var db = Create(mode, Seed(), QueryTrackingBehavior.NoTracking);

        // The driver would return whole documents, in which the computed value is missing.
        Assert.ThrowsAny<Exception>(
            () => db.Orders.Select(o => new { o, V = o.Total * 2, None = o.Customer == null }).GroupBy(x => x.V).Select(g => g.OrderBy(x => x.o.Label).ToList()).ToList());
        Assert.ThrowsAny<Exception>(() => db.Orders.Select(o => new { o, V = o.Customer!.Rank > 1 }).Distinct().ToList());
    }

    // The filter isn't translated natively, so the driver runs the query and the shaper computes the value from the whole document, as before.
    [Fact]
    public void An_operator_ahead_of_the_Select_or_one_that_reads_its_rows_can_still_need_the_fallback()
    {
        using var db = Create(MongoQueryProvider.Native, Seed(), QueryTrackingBehavior.NoTracking);
        var orders = db.Orders.Where(o => !string.IsNullOrWhiteSpace(o.Label)).OrderBy(o => o.Id);

        Assert.Equal(["[a2,b3]2", "[c4]1", "[]0", "[]0", "[]0"], orders.Select(o => new { o.Lines, N = o.Lines.Count }).ToList().Select(x => Show(x.Lines) + x.N));
        Assert.Equal(["Rome120", "null40", "Bern260", "null80", "null100"],
            orders.Select(o => new { o.Ship, Twice = o.Total * 2 }).ToList().Select(x => Show(x.Ship) + x.Twice));
        Assert.Equal(["[]0", "[a2,b3]2", "[c4]1"],
            db.Orders.Where(o => o.Id < 4).Select(o => new { o.Lines, N = o.Lines.Count }).Distinct().ToList().Select(x => Show(x.Lines) + x.N).Order(StringComparer.Ordinal));
    }

    private Db Create(MongoQueryProvider mode, string suffix, QueryTrackingBehavior tracking = QueryTrackingBehavior.TrackAll)
    {
        var options = new DbContextOptionsBuilder<Db>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName)
            .UseQueryTrackingBehavior(tracking)
            .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
        new MongoDbContextOptionsBuilder(options).UseQueryProvider(mode);
        return new Db(options.Options, suffix);
    }

    private string Seed()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (orders, customers) = Data(linked: false);
        using var db = Create(MongoQueryProvider.NativeOnly, suffix);
        db.AddRange(customers);
        db.SaveChanges();
        // Without the change tracker: order 4 refers to a customer that is not there.
        db.ChangeTracker.Clear();
        db.AddRange(orders);
        db.SaveChanges();
        return suffix;
    }
}
