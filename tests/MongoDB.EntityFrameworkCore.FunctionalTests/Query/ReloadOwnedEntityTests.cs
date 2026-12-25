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
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;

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
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Owner_with_int_key(MongoQueryProvider mode) => Reloads(1, 2, mode);

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Owner_with_ObjectId_key(MongoQueryProvider mode) => Reloads(ObjectId.GenerateNewId(), ObjectId.GenerateNewId(), mode);

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Owner_with_Guid_key(MongoQueryProvider mode) => Reloads(Guid.NewGuid(), Guid.NewGuid(), mode);

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Owner_with_enum_key_stored_as_a_string(MongoQueryProvider mode)
        => Reloads(Kind.A, Kind.B, mode, b => b.Property(o => o.Id).HasConversion<string>());

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Owner_with_string_key(MongoQueryProvider mode) => Reloads("one", "two", mode);

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Owner_with_string_key_stored_as_an_ObjectId(MongoQueryProvider mode)
        => Reloads(
            ObjectId.GenerateNewId().ToString(), ObjectId.GenerateNewId().ToString(), mode,
            b => b.Property(o => o.Id).HasBsonRepresentation(BsonType.ObjectId));

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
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
            Check("query", () => Assert.Equal([key], db.Entities.Where(o => EF.Property<TKey>(o.Origin!, "OrderId").Equals(key)).Select(o => o.Id).ToList()));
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
}
