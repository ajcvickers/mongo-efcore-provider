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
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// EF Core reloads an owned entity with a query that filters by its key, which is not stored in the document. For an owned reference it is the
/// key of the owner, and for an element of an owned collection that and its position. A query that needs the key in another way is refused.
/// </summary>
public class UnstoredOwnedKeyTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    private class Order
    {
        public int Id { get; set; }
        public int Next { get; set; }
        public Place? Origin { get; set; }
        public List<Place> Stops { get; set; } = [];
    }

    private class Place
    {
        public string City { get; set; } = null!;
        public Country? Country { get; set; }
    }

    private class Country
    {
        public string Code { get; set; } = null!;
    }

    private TestCollection<Order>? _collection;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reload_reads_an_owned_reference_again(bool async)
    {
        using var db = Seed(nameof(Reload_reads_an_owned_reference_again) + async, MongoQueryProvider.NativeOnly);
        var order = db.Entities.Single(o => o.Id == 1);
        var entry = db.Entry(order).Reference(o => o.Origin).TargetEntry!;
        order.Origin!.City = "changed";

        if (async)
            await entry.ReloadAsync();
        else
            entry.Reload();

        Assert.Equal("Oslo", order.Origin.City);
        Assert.Equal(EntityState.Unchanged, entry.State);
        Assert.Equal(["Rome", "Bern"], order.Stops.Select(s => s.City));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Database_values_of_an_owned_reference(bool async)
    {
        using var db = Seed(nameof(Database_values_of_an_owned_reference) + async, MongoQueryProvider.NativeOnly);
        var order = db.Entities.Single(o => o.Id == 1);
        var entry = db.Entry(order).Reference(o => o.Origin).TargetEntry!;
        order.Origin!.City = "changed";

        var values = async ? await entry.GetDatabaseValuesAsync() : entry.GetDatabaseValues();

        Assert.Equal("Oslo", values!["City"]);
        Assert.Equal(1, values["OrderId"]);
        Assert.Equal("changed", order.Origin.City);
    }

    [Fact]
    public void Database_values_of_a_nested_owned_reference()
    {
        using var db = Seed(nameof(Database_values_of_a_nested_owned_reference), MongoQueryProvider.NativeOnly);
        var order = db.Entities.Single(o => o.Id == 1);

        var values = db.Entry(order.Origin!).Reference(p => p.Country).TargetEntry!.GetDatabaseValues();

        Assert.Equal("NO", values!["Code"]);
        Assert.Equal(1, values["PlaceOrderId"]);
    }

    [Fact]
    public void An_owned_reference_that_is_gone_has_no_database_values()
    {
        // Its owner is still there, and has the same key.
        using var db = Seed(nameof(An_owned_reference_that_is_gone_has_no_database_values), MongoQueryProvider.NativeOnly);
        var order = db.Entities.Single(o => o.Id == 1);
        var entry = db.Entry(order).Reference(o => o.Origin).TargetEntry!;
        using (var other = Create(_collection!, MongoQueryProvider.NativeOnly))
        {
            other.Entities.Single(o => o.Id == 1).Origin = null;
            other.SaveChanges();
        }

        Assert.Null(entry.GetDatabaseValues());
        entry.Reload();
        Assert.Equal(EntityState.Detached, entry.State);
    }

    [Fact]
    public void Key_of_an_owned_reference_in_a_query()
    {
        // Order 2 has no origin, so its origin has no key.
        using var db = Seed(nameof(Key_of_an_owned_reference_in_a_query), MongoQueryProvider.NativeOnly);

        Assert.Equal([1], db.Entities.Where(o => EF.Property<int>(o.Origin!, "OrderId") == 1).Select(o => o.Id).ToList());
        Assert.Empty(db.Entities.Where(o => EF.Property<int>(o.Origin!, "OrderId") == 2).Select(o => o.Id).ToList());
        Assert.Equal([2], db.Entities.Where(o => !(EF.Property<int>(o.Origin!, "OrderId") == 1)).Select(o => o.Id).ToList());
        Assert.Equal([2], db.Entities.Where(o => EF.Property<int>(o.Origin!, "OrderId") != 1).Select(o => o.Id).ToList());
        Assert.Equal([1], db.Entities.Where(o => o.Id == 1).Select(o => EF.Property<int>(o.Origin!, "OrderId")).ToList());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reload_reads_an_element_of_an_owned_collection_again(bool async)
    {
        using var db = Seed(nameof(Reload_reads_an_element_of_an_owned_collection_again) + async, MongoQueryProvider.NativeOnly);
        var order = db.Entities.Single(o => o.Id == 1);
        order.Stops[0].City = "first";
        order.Stops[1].City = "second";
        var entry = db.Entry(order.Stops[1]);

        if (async)
            await entry.ReloadAsync();
        else
            entry.Reload();

        Assert.Equal(EntityState.Unchanged, entry.State);
        Assert.Equal(["first", "Bern"], order.Stops.Select(s => s.City));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Database_values_of_an_element_of_an_owned_collection(bool async)
    {
        using var db = Seed(nameof(Database_values_of_an_element_of_an_owned_collection) + async, MongoQueryProvider.NativeOnly);
        var entry = db.Entry(db.Entities.Single(o => o.Id == 1).Stops[1]);

        var values = async ? await entry.GetDatabaseValuesAsync() : entry.GetDatabaseValues();

        Assert.Equal("Bern", values!["City"]);
        Assert.Equal(1, values["OrderId"]);
        Assert.Equal(2, values["Id"]);
    }

    [Fact]
    public void Element_is_found_after_an_earlier_one_was_removed()
    {
        using var db = Seed(nameof(Element_is_found_after_an_earlier_one_was_removed), MongoQueryProvider.NativeOnly);
        var order = db.Entities.Single(o => o.Id == 1);
        order.Stops.RemoveAt(0);
        db.SaveChanges();

        var values = db.Entry(order.Stops[0]).GetDatabaseValues();

        Assert.Equal("Bern", values!["City"]);
        Assert.Equal(1, values["Id"]);
    }

    [Fact]
    public void Element_that_is_not_stored_has_no_database_values()
    {
        using var db = Seed(nameof(Element_that_is_not_stored_has_no_database_values), MongoQueryProvider.NativeOnly);
        var order = db.Entities.Single(o => o.Id == 1);
        var last = db.Entry(order.Stops[1]);
        order.Stops.Add(new Place { City = "new" });
        db.ChangeTracker.DetectChanges();

        Assert.Null(db.Entry(order.Stops[2]).GetDatabaseValues());

        using (var other = Create(_collection!, MongoQueryProvider.NativeOnly))
        {
            other.Entities.Single(o => o.Id == 1).Stops.RemoveAt(1);
            other.SaveChanges();
        }

        Assert.Null(last.GetDatabaseValues());
        last.Reload();
        Assert.Equal(EntityState.Detached, last.State);
    }

    [Fact]
    public void Filter_by_only_a_part_of_the_key_of_an_element_is_refused()
    {
        using var db = Seed(nameof(Filter_by_only_a_part_of_the_key_of_an_element_is_refused));

        var exception = Assert.Throws<InvalidOperationException>(
            () => db.Entities.SelectMany(o => o.Stops).Where(s => EF.Property<int>(s, "OrderId") == 1).Select(s => s.City).ToList());

        Assert.Contains("the key property 'OrderId' of the owned type 'Place'", exception.Message);
    }

    [Fact]
    public void Filter_by_two_positions_is_refused()
    {
        // No element is at both, so reading either of them would be wrong.
        using var db = Seed(nameof(Filter_by_two_positions_is_refused));

        var exception = Assert.Throws<InvalidOperationException>(
            () => db.Entities.SelectMany(o => o.Stops)
                .Where(s => EF.Property<int>(s, "OrderId") == 1 && EF.Property<int>(s, "Id") == 1 && EF.Property<int>(s, "Id") == 2)
                .Select(s => s.City).ToList());

        Assert.Contains("of the owned type 'Place'", exception.Message);
    }

    [Fact]
    public void Key_of_an_owned_reference_beside_an_element()
    {
        using var db = Seed(nameof(Key_of_an_owned_reference_beside_an_element), MongoQueryProvider.NativeOnly);

        Assert.Equal([1], db.Entities.SelectMany(o => o.Stops, (o, s) => new { o, s })
            .Where(x => EF.Property<int>(x.s, "OrderId") == 1 && EF.Property<int>(x.s, "Id") == 2)
            .Select(x => EF.Property<int>(x.o.Origin!, "OrderId")).ToList());
        Assert.Equal(["Bern"], db.Entities.SelectMany(o => o.Stops, (o, s) => new { o, s })
            .Where(x => EF.Property<int>(x.s, "Id") == 2 && EF.Property<int>(x.o.Origin!, "OrderId") == 1)
            .Select(x => x.s.City).ToList());
    }

    [Fact]
    public void Filter_of_one_source_of_a_join_says_nothing_about_the_other()
    {
        // Order 2 has no origin, so its origin has no key that could match.
        using var db = Seed(nameof(Filter_of_one_source_of_a_join_says_nothing_about_the_other), MongoQueryProvider.NativeOnly);
        var withOrigin = db.Entities.Where(o => o.Origin != null);

        Assert.Equal([1], db.Entities
            .Join(withOrigin, o => o.Id, i => EF.Property<int>(i.Origin!, "OrderId"), (o, i) => i.Id).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => withOrigin
            .Join(db.Entities, o => o.Next, i => EF.Property<int>(i.Origin!, "OrderId"), (o, i) => i.Id).ToList());
    }

    private SingleEntityDbContext<Order> Seed(string name, MongoQueryProvider mode = MongoQueryProvider.Native)
    {
        var collection = _collection = database.NewCollection<Order>(TemporaryDatabaseFixtureBase.CreateCollectionName(name));
        using (var db = Create(collection, mode))
        {
            db.Add(new Order { Id = 2 });
            db.Add(new Order { Id = 1, Next = 2, Origin = new Place { City = "Oslo", Country = new Country { Code = "NO" } }, Stops = [new Place { City = "Rome" }, new Place { City = "Bern" }] });
            db.SaveChanges();
        }

        return Create(collection, mode);
    }

    private static SingleEntityDbContext<Order> Create(TestCollection<Order> collection, MongoQueryProvider mode)
        => SingleEntityDbContext.Create(
            collection,
            mb => mb.Entity<Order>(b =>
            {
                b.OwnsOne(o => o.Origin, p => p.OwnsOne(x => x.Country));
                b.OwnsMany(o => o.Stops, p => p.Ignore(x => x.Country));
            }),
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });
}
