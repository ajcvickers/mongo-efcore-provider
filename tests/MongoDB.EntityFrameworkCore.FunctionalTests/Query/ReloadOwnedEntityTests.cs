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
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// <c>Reload</c> and <c>GetDatabaseValues</c> of owned entities, for the types and stored forms the key of the owner can have, and for where the
/// owned entity can be. <see cref="UnstoredOwnedKeyTests"/> has the queries that need the key in another way.
/// </summary>
public class ReloadOwnedEntityTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    private class Order<TKey>
    {
        public TKey Id { get; set; } = default!;
        public Place? Origin { get; set; }
        public List<Stop> Stops { get; set; } = [];
    }

    private class Place
    {
        public string City { get; set; } = null!;
        public List<Stop> Visits { get; set; } = [];
    }

    private class Stop
    {
        public string City { get; set; } = null!;
        public List<string> Tags { get; set; } = [];
    }

    private enum Kind { A, B }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void Owner_with_int_key(MongoQueryProvider mode) => Reloads(1, 2, mode);

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void Owner_with_ObjectId_key(MongoQueryProvider mode) => Reloads(ObjectId.GenerateNewId(), ObjectId.GenerateNewId(), mode);

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void Owner_with_Guid_key(MongoQueryProvider mode) => Reloads(Guid.NewGuid(), Guid.NewGuid(), mode);

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void Owner_with_enum_key_stored_as_a_string(MongoQueryProvider mode)
        => Reloads(Kind.A, Kind.B, mode, b => b.Property(o => o.Id).HasConversion<string>());

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void Owner_with_string_key(MongoQueryProvider mode) => Reloads("one", "two", mode);

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void Owner_with_string_key_stored_as_an_ObjectId(MongoQueryProvider mode)
        => Reloads(
            ObjectId.GenerateNewId().ToString(), ObjectId.GenerateNewId().ToString(), mode,
            b => b.Property(o => o.Id).HasBsonRepresentation(BsonType.ObjectId));

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void Owner_with_converted_string_key(MongoQueryProvider mode)
        => Reloads("one", "two", mode, b => b.Property(o => o.Id).HasConversion(s => "x" + s, s => s.Substring(1)));

    private void Reloads<TKey>(TKey key, TKey otherKey, MongoQueryProvider mode, Action<EntityTypeBuilder<Order<TKey>>>? configure = null)
        where TKey : notnull
    {
        var collection = database.NewCollection<Order<TKey>>("Reloads" + Guid.NewGuid().ToString("N"));
        SingleEntityDbContext<Order<TKey>> Create() => SingleEntityDbContext.Create(
            collection,
            mb => mb.Entity<Order<TKey>>(b =>
            {
                b.OwnsOne(o => o.Origin, p => p.OwnsMany(x => x.Visits));
                b.OwnsMany(o => o.Stops);
                configure?.Invoke(b);
            }),
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });

        using (var db = Create())
        {
            db.Add(new Order<TKey> { Id = otherKey, Stops = [new Stop { City = "Lima" }, new Stop { City = "Quito" }] });
            db.Add(new Order<TKey>
            {
                Id = key,
                Origin = new Place { City = "Oslo", Visits = [new Stop { City = "Paris" }, new Stop { City = "Nice" }] },
                Stops = [new Stop { City = "Rome" }, new Stop { City = "Bern", Tags = ["a", "b"] }]
            });
            db.SaveChanges();
        }

        using (var db = Create())
        {
            var order = db.Entities.AsEnumerable().Single(o => o.Id.Equals(key));
            var failures = new List<string>();
            void Check(string name, Action action)
            {
                try { action(); }
                catch (Exception e) { failures.Add($"{name}: {e.GetType().Name} {string.Join(" ", e.Message.Split('\n')).Trim()}"); }
            }

            Check("reference", () =>
            {
                order.Origin!.City = "changed";
                var entry = db.Entry(order).Reference(o => o.Origin).TargetEntry!;
                entry.Reload();
                Assert.Equal(EntityState.Unchanged, entry.State);
                Assert.Equal("Oslo", order.Origin!.City);
            });
            Check("element", () =>
            {
                order.Stops[1].City = "changed";
                order.Stops[1].Tags = ["changed"];
                var entry = db.Entry(order.Stops[1]);
                entry.Reload();
                Assert.Equal(EntityState.Unchanged, entry.State);
                Assert.Equal("Bern", order.Stops[1].City);
                Assert.Equal(["a", "b"], order.Stops[1].Tags);
            });
            Check("element below a reference", () =>
            {
                order.Origin!.Visits[1].City = "changed";
                var entry = db.Entry(order.Origin.Visits[1]);
                entry.Reload();
                Assert.Equal(EntityState.Unchanged, entry.State);
                Assert.Equal("Nice", order.Origin.Visits[1].City);
            });
            Check("database values", () =>
            {
                var values = db.Entry(order.Stops[1]).GetDatabaseValues()!;
                Assert.Equal(key, values["OrderId"]);
                Assert.Equal(2, values["Id"]);
                Assert.Equal("Bern", values["City"]);
            });
            Check("equal", () => Assert.Equal([key], db.Entities.Where(o => EF.Property<TKey>(o.Origin!, "OrderId").Equals(key)).Select(o => o.Id).ToList()));
            Check("not equal", () => Assert.Equal([otherKey], db.Entities.Where(o => !EF.Property<TKey>(o.Origin!, "OrderId").Equals(key)).Select(o => o.Id).ToList()));
            Check("key of the owner of a missing reference", () => Assert.Empty(db.Entities.Where(o => EF.Property<TKey>(o.Origin!, "OrderId").Equals(otherKey)).Select(o => o.Id).ToList()));
            Check("element below a reference that is gone", () =>
            {
                using (var other = Create())
                {
                    other.Entities.AsEnumerable().Single(o => o.Id.Equals(key)).Origin = null;
                    other.SaveChanges();
                }

                var entry = db.Entry(order.Origin!.Visits[1]);
                Assert.Null(entry.GetDatabaseValues());
                entry.Reload();
                Assert.Equal(EntityState.Detached, entry.State);
            });
            Assert.True(failures.Count == 0, string.Join("\n", failures));
        }
    }

    private abstract class Animal
    {
        public int Id { get; set; }
    }

    private class Dog : Animal
    {
        public Collar? Collar { get; set; }
        public List<Toy> Toys { get; set; } = [];
    }

    private class Collar
    {
        public string Color { get; set; } = null!;
    }

    private class Toy
    {
        public string Name { get; set; } = null!;
    }

    [Fact]
    public void Owner_of_a_derived_type()
    {
        using var db = SingleEntityDbContext.Create(
            database.NewCollection<Animal>(),
            mb =>
            {
                mb.Entity<Animal>();
                mb.Entity<Dog>(b =>
                {
                    b.OwnsOne(d => d.Collar);
                    b.OwnsMany(d => d.Toys);
                });
            });
        var dog = new Dog { Id = 1, Collar = new Collar { Color = "red" }, Toys = [new Toy { Name = "ball" }, new Toy { Name = "bone" }] };
        db.Add(dog);
        db.SaveChanges();
        dog.Collar.Color = "changed";
        dog.Toys[1].Name = "changed";

        db.Entry(dog.Collar).Reload();
        db.Entry(dog.Toys[1]).Reload();

        Assert.Equal("red", dog.Collar.Color);
        Assert.Equal("bone", dog.Toys[1].Name);
    }

    private class Trip
    {
        public string Id { get; set; } = null!;
        public string Name { get; set; } = null!;
        public Port? Start { get; set; }
        public List<Port> Ports { get; set; } = [];
    }

    private class Port
    {
        public string City { get; set; } = null!;
        public string Code { get; set; } = null!;
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void Database_values_with_converted_properties(MongoQueryProvider mode)
    {
        using var db = SeedTrips(nameof(Database_values_with_converted_properties) + mode, mode);
        var trip = db.Entities.Single(t => t.Id == "1");

        Assert.Equal("1", db.Entry(trip).GetDatabaseValues()!["Id"]);
        Assert.Equal("NO", db.Entry(trip.Start!).GetDatabaseValues()!["Code"]);
        var values = db.Entry(trip.Ports[1]).GetDatabaseValues()!;
        Assert.Equal("1", values["TripId"]);
        Assert.Equal(2, values["Id"]);
        Assert.Equal("Bern", values["City"]);
        Assert.Equal("CH", values["Code"]);

        trip.Ports[1].Code = "changed";
        db.Entry(trip.Ports[1]).Reload();
        Assert.Equal("CH", trip.Ports[1].Code);
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void Converted_key_in_a_query(MongoQueryProvider mode)
    {
        // Trip 2 has no start, so its start has no key.
        using var db = SeedTrips(nameof(Converted_key_in_a_query) + mode, mode);
        var one = "1";

        Assert.Equal(["first"], db.Entities.Where(t => EF.Property<string>(t.Start!, "TripId") == one).Select(t => t.Name).ToList());
        Assert.Equal(["first"], db.Entities.Where(t => "1" == EF.Property<string>(t.Start!, "TripId")).Select(t => t.Name).ToList());
        Assert.Equal(["second"], db.Entities.Where(t => EF.Property<string>(t.Start!, "TripId") != one).Select(t => t.Name).ToList());
        Assert.Equal(["second"], db.Entities.Where(t => EF.Property<string>(t.Start!, "TripId") == null).Select(t => t.Name).ToList());
        Assert.Equal(["first"], db.Entities.Where(t => EF.Property<string>(t.Start!, "TripId") != null).Select(t => t.Name).ToList());
        Assert.Equal(["1"], db.Entities.Where(t => t.Start != null).Select(t => EF.Property<string>(t.Start!, "TripId")).ToList());
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void Key_compared_with_a_null_parameter_is_refused(MongoQueryProvider mode)
    {
        // A second condition for null would keep the server from using the index on the key.
        using var db = SeedTrips(nameof(Key_compared_with_a_null_parameter_is_refused) + mode, mode);
        string? none = null;

        var equal = Assert.Throws<InvalidOperationException>(
            () => db.Entities.Where(t => EF.Property<string>(t.Start!, "TripId") == none).ToList());
        var notEqual = Assert.Throws<InvalidOperationException>(
            () => db.Entities.Where(t => EF.Property<string>(t.Start!, "TripId") != none).ToList());

        Assert.Contains("compare the owned entity itself with null", equal.Message);
        Assert.Contains("compare the owned entity itself with null", notEqual.Message);
    }

    [Fact]
    public void Converted_member_of_an_item_is_read_through_its_property()
    {
        using var db = SeedTrips(nameof(Converted_member_of_an_item_is_read_through_its_property), MongoQueryProvider.Native);
        var first = db.Entities.Where(t => t.Id == "1");

        Assert.Equal([["CH"]], first.Select(t => new object[] { t.Ports[1].Code }).ToList());
        Assert.Equal([["CH"]], first.Select(t => new object[] { t.Ports[1].Code }).Distinct().ToList());
        Assert.Equal(
            [["CH"], ["IT"]],
            first.Select(t => new object[] { t.Ports[1].Code }).Concat(first.Select(t => new object[] { t.Ports[0].Code })).ToList());
    }

    [Fact]
    public void Distinct_and_set_operations_over_a_converted_member_of_an_item_are_not_native()
    {
        using var db = SeedTrips(nameof(Distinct_and_set_operations_over_a_converted_member_of_an_item_are_not_native), MongoQueryProvider.NativeOnly);
        var codes = db.Entities.Select(t => new object[] { t.Ports[1].Code });

        Assert.Throws<NativeTranslationNotSupportedException>(() => codes.Distinct().ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => codes.Concat(db.Entities.Select(t => new object[] { t.Name })).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Entities.Select(t => new object[] { t.Name }).Union(codes).ToList());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Database_values_are_found_by_the_index_on_the_key(bool element)
    {
        var name = nameof(Database_values_are_found_by_the_index_on_the_key) + element;
        var logs = new List<string>();
        using var db = SeedTrips(name, MongoQueryProvider.NativeOnly, logs);
        var trip = db.Entities.Single(t => t.Id == "1");
        logs.Clear();

        var values = db.Entry(element ? trip.Ports[1] : trip.Start!).GetDatabaseValues();

        Assert.Equal(element ? "Bern" : "Oslo", values!["City"]);
        var mql = logs.Single(l => l.Contains(".aggregate("));
        var aggregate = mql.IndexOf(".aggregate(", StringComparison.Ordinal);
        var collection = mql[(mql.LastIndexOf('.', aggregate - 1) + 1)..aggregate];
        var pipeline = BsonSerializer.Deserialize<BsonArray>(mql[(aggregate + ".aggregate(".Length)..mql.LastIndexOf(')')]);
        var command = new BsonDocument
        {
            { "aggregate", collection }, { "pipeline", pipeline }, { "cursor", new BsonDocument() }
        };
        var explained = database.MongoDatabase.RunCommand<BsonDocument>(
            new BsonDocument { { "explain", command }, { "verbosity", "executionStats" } });

        // The collection has two documents, so a scan would examine both.
        var statistics = (explained.TryGetValue("stages", out var stages) ? stages[0]["$cursor"] : explained)["executionStats"];
        Assert.Equal(1, statistics["totalDocsExamined"].ToInt32());
        Assert.Equal(1, statistics["totalKeysExamined"].ToInt32());
    }

    private SingleEntityDbContext<Trip> SeedTrips(string name, MongoQueryProvider mode, List<string>? logs = null)
    {
        var collection = database.NewCollection<Trip>(TemporaryDatabaseFixtureBase.CreateCollectionName(name));
        using (var db = Create())
        {
            db.Add(new Trip
            {
                Id = "1", Name = "first", Start = new Port { City = "Oslo", Code = "NO" },
                Ports = [new Port { City = "Rome", Code = "IT" }, new Port { City = "Bern", Code = "CH" }]
            });
            db.Add(new Trip { Id = "2", Name = "second" });
            db.SaveChanges();
        }

        return Create();

        SingleEntityDbContext<Trip> Create() => SingleEntityDbContext.Create(
            collection,
            mb => mb.Entity<Trip>(b =>
            {
                b.Property(t => t.Id).HasConversion(s => "x" + s, s => s.Substring(1));
                b.OwnsOne(t => t.Start, p => p.Property(x => x.Code).HasConversion(s => "z" + s, s => s.Substring(1)));
                b.OwnsMany(t => t.Ports, p => p.Property(x => x.Code).HasConversion(s => "z" + s, s => s.Substring(1)));
            }),
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                if (logs is not null)
                    b.LogTo(logs.Add).EnableSensitiveDataLogging();
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });
    }
}
