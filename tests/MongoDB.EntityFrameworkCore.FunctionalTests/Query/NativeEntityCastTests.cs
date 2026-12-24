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

using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A whole entity cast to another type by the query (#222). EF adds the cast itself for <c>FindAsync(Type, ...)</c>.
/// </summary>
[XUnitCollection("QueryTests")]
public class NativeEntityCastTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public async Task FindAsync_by_type(MongoQueryProvider mode)
    {
        await using var db = CreateContext(mode);

        var found = await db.FindAsync(typeof(Customer), 1);

        Assert.Equal("Vip a 7 Oslo 2", Show(found));
        Assert.Same(found, await db.FindAsync(typeof(Customer), 1));
        Assert.Equal(EntityState.Unchanged, db.Entry(found!).State);
        Assert.Null(await db.FindAsync(typeof(Vip), 2));
        Assert.Null(await db.FindAsync(typeof(Customer), 9));
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Upcast_loads_the_whole_entity(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode);
        var customers = db.Set<Customer>().OrderBy(c => c.Id);

        Assert.Equal(["Vip a 7 Oslo 2", "Customer b   0"], customers.Select(c => (object)c).ToList().Select(Show));
        Assert.Equal(5, db.ChangeTracker.Entries().Count(e => !e.Metadata.IsOwned()));
        Assert.Equal(["Vip a 7 Oslo 2", "Customer b   0"], customers.AsNoTracking().Select(c => c as object).ToList().Select(Show));
        Assert.Equal("Customer b   0", Show(customers.Select(c => (object)c).Skip(1).First()));
        Assert.Equal(["Vip a 7 Oslo 2"], db.Set<Vip>().Select(v => (Customer)v).ToList().Select(Show));
        Assert.Equal(["Oslo", null], customers.Select(c => (object?)c.City).ToList().Select(c => ((City?)c)?.Name));
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Downcast_is_applied_to_each_row(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode);
        var customers = db.Set<Customer>().AsNoTracking().OrderBy(c => c.Id);

        Assert.Equal([3], customers.Where(c => c is Vip).Select(c => (Vip)c).ToList().Select(v => v.Level));
        Assert.Equal([3, null], customers.Select(c => c as Vip).ToList().Select(v => v?.Level));
        Assert.Throws<InvalidCastException>(() => customers.Select(c => (Vip)c).ToList());
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Cast_after_a_set_operator(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode);

        Assert.Equal(
            ["Customer b   0", "Vip a 7 Oslo 2"],
            db.Set<Customer>().AsNoTracking().Distinct().Select(c => (object)c).ToList().Select(Show).Order());
    }

    // EF adds no Include for the owned types and auto-included navigations here, so the entities would come back without them, and saving one
    // would overwrite the stored data. These must throw rather than return such entities.
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Set_operator_after_a_cast_does_not_return_partial_entities(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode);
        var objects = db.Set<Customer>().Select(c => (object)c);

        IQueryable<object>[] queries =
        [
            objects.Distinct(), objects.Union(objects), objects.Concat(objects), objects.Intersect(objects), objects.Except(objects),
            db.Set<Vip>().Select(c => (Customer)c).Distinct()
        ];

        foreach (var query in queries)
        {
            Assert.ThrowsAny<Exception>(() => query.ToList());
        }
    }

    // The fallback answers these, though a joined entity comes back once for each row: the cast must not change how it reads them.
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Set_operator_after_a_cast_of_a_joined_entity(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode);
        var joined = db.Set<Pet>().Join(db.Set<City>(), p => p.CityId, c => c.Id, (p, c) => new { p, c });

        IQueryable<object>[] queries =
        [
            joined.Select(x => (object)x.c).Distinct(), joined.Select(x => (object)x.p).Distinct(),
            db.Set<Pet>().Select(p => (object)p.City!).Distinct()
        ];

        foreach (var query in queries)
        {
            if (mode == MongoQueryProvider.NativeOnly)
            {
                Assert.Throws<NativeTranslationNotSupportedException>(() => query.ToList());
            }
            else
            {
                Assert.All(query.ToList(), Assert.NotNull);
            }
        }

        Assert.Equal(["Oslo", "Oslo"], joined.Select(x => (object)x.c).ToList().Select(c => ((City)c).Name));
        Assert.Equal([1, 2], joined.OrderBy(x => x.p.Id).Select(x => (object)x.p).ToList().Select(p => ((Pet)p).Id));
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public async Task Query_filter_applies_before_the_cast(MongoQueryProvider mode)
    {
        await using (var db = CreateContext(mode, b => b.HasQueryFilter(c => c.Name != "a")))
        {
            Assert.Null(await db.FindAsync(typeof(Customer), 1));
            Assert.Equal("Customer b   0", Show(await db.FindAsync(typeof(Customer), 2)));
        }

        await using (var db = CreateContext(mode, b => b.HasQueryFilter(c => c.City!.Name == "Oslo"), nameof(Query_filter_applies_before_the_cast) + "Nav"))
        {
            Assert.Equal("Vip a 7 Oslo 2", Show(await db.FindAsync(typeof(Customer), 1)));
            Assert.Null(await db.FindAsync(typeof(Customer), 2));
        }
    }

    private static string? Show(object? entity)
        => entity is Customer c ? $"{c.GetType().Name} {c.Name} {c.Address?.Zip} {c.City?.Name} {c.Pets.Count}" : null;

    private CustomerContext CreateContext(
        MongoQueryProvider mode, Action<EntityTypeBuilder<Customer>>? configure = null, [CallerMemberName] string? test = null)
    {
        var customers = database.NewCollection(test + "C", mode);
        var cities = database.NewCollection(test + "T", mode);
        var pets = database.NewCollection(test + "P", mode);
        cities.Insert(new BsonDocument { { "_id", 5 }, { "Name", "Oslo" } });
        pets.Insert(
            new BsonDocument { { "_id", 1 }, { "CustomerId", 1 }, { "CityId", 5 } },
            new BsonDocument { { "_id", 2 }, { "CustomerId", 1 }, { "CityId", 5 } });
        customers.Insert(
            new BsonDocument
            {
                { "_id", 1 }, { "_t", "Vip" }, { "Name", "a" }, { "Level", 3 }, { "CityId", 5 }, { "Address", new BsonDocument("Zip", 7) }
            },
            new BsonDocument { { "_id", 2 }, { "_t", "Customer" }, { "Name", "b" }, { "CityId", BsonNull.Value } });

        return new CustomerContext(
            new DbContextOptionsBuilder<CustomerContext>()
                .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, o => o.UseQueryProvider(mode))
                .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning))
                .Options,
            customers.Name, cities.Name, pets.Name, configure);
    }

    private class CustomerContext(DbContextOptions options, string customers, string cities, string pets, Action<EntityTypeBuilder<Customer>>? configure)
        : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<City>().ToCollection(cities);
            modelBuilder.Entity<Pet>().ToCollection(pets);
            modelBuilder.Entity<Vip>();
            modelBuilder.Entity<Customer>(b =>
            {
                b.ToCollection(customers);
                b.OwnsOne(c => c.Address);
                b.HasOne(c => c.City).WithMany().HasForeignKey(c => c.CityId);
                b.HasMany(c => c.Pets).WithOne().HasForeignKey(p => p.CustomerId);
                b.Navigation(c => c.City).AutoInclude();
                b.Navigation(c => c.Pets).AutoInclude();
                configure?.Invoke(b);
            });
        }
    }

    public class Customer
    {
        public int Id { get; set; }
        public string Name { get; set; } = null!;
        public Address? Address { get; set; }
        public int? CityId { get; set; }
        public City? City { get; set; }
        public List<Pet> Pets { get; set; } = [];
    }

    public class Vip : Customer
    {
        public int Level { get; set; }
    }

    public class Address
    {
        public int Zip { get; set; }
    }

    public class City
    {
        public int Id { get; set; }
        public string Name { get; set; } = null!;
    }

    public class Pet
    {
        public int Id { get; set; }
        public int CustomerId { get; set; }
        public int CityId { get; set; }
        public City? City { get; set; }
    }
}
