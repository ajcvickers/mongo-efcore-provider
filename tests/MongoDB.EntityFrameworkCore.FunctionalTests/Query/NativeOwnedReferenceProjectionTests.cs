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
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// An owned reference selected by itself, through another owned reference, more than once, or beside something inside it (#218), with its CLR
/// type used once in the model or twice (#224). A row whose owned reference is null or absent reads null.
/// </summary>
[XUnitCollection("QueryTests")]
public class NativeOwnedReferenceProjectionTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    private const string OwnerlessTrackingMessage = "A tracking query is attempting to project an owned entity without a corresponding owner";

    public class Customer
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public Address? Address { get; set; }
        public Address? Work { get; set; }
    }

    public class Address
    {
        public string? City { get; set; }
        public Geo? Geo { get; set; }
        public List<Tag> Tags { get; set; } = [];
    }

    public class Geo
    {
        public int Lat { get; set; }
        public DateTime Seen { get; set; }
    }

    public class Tag
    {
        public string? Name { get; set; }
    }

    public class Wrapper(Address? address)
    {
        public Address? Address { get; } = address;
    }

    public static TheoryData<MongoQueryProvider, bool> ModesAndUses
    {
        get
        {
            var data = new TheoryData<MongoQueryProvider, bool>();
            foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native, MongoQueryProvider.DriverLinq })
            {
                data.Add(mode, false);
                data.Add(mode, true);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ModesAndUses))]
    public void Bare(MongoQueryProvider mode, bool usedTwice)
    {
        using var db = CreateContext(mode, usedTwice);
        var customers = db.Set<Customer>().AsNoTracking().OrderBy(c => c.Id);

        Assert.Equal(["Oslo 7 x,y", "Bern", null, null], customers.Select(c => c.Address).ToList().Select(Show));
        Assert.Equal("Oslo 7 x,y", Show(customers.Select(c => c.Address).First()));
        Assert.Equal(["Bern", null], customers.Select(c => c.Address).Skip(1).Take(2).ToList().Select(Show));
        Assert.Equal(["Bern"], customers.Select(c => c.Address).Where(a => a!.City == "Bern").ToList().Select(Show));
        Assert.Equal(["Oslo", "Bern", null, null], customers.Select(c => c.Address).Select(a => a!.City).ToList());
    }

    [Theory]
    [MemberData(nameof(ModesAndUses))]
    public async Task Bare_async(MongoQueryProvider mode, bool usedTwice)
    {
        await using var db = CreateContext(mode, usedTwice);

        var results = await db.Set<Customer>().AsNoTracking().OrderBy(c => c.Id).Select(c => c.Address).ToListAsync();

        Assert.Equal(["Oslo 7 x,y", "Bern", null, null], results.Select(Show));
    }

    [Theory]
    [MemberData(nameof(ModesAndUses))]
    public void Through_another_owned_reference(MongoQueryProvider mode, bool usedTwice)
    {
        using var db = CreateContext(mode, usedTwice);
        var customers = db.Set<Customer>().AsNoTracking().OrderBy(c => c.Id);

        Assert.Equal([7, null, null, null], customers.Select(c => c.Address!.Geo).ToList().Select(g => g?.Lat));
        Assert.Equal([7, null, null, null], customers.Select(c => new { G = c.Address!.Geo }).ToList().Select(r => r.G?.Lat));
        Assert.Equal(
            [(1, 7), (2, null), (3, null), (4, null)],
            customers.Select(c => new { c.Id, c.Address!.Geo }).ToList().Select(r => (r.Id, r.Geo?.Lat)));
        Assert.Equal(
            [("Oslo", 7), ("Bern", null), (null, null), (null, null)],
            customers.Select(c => new { c, c.Address!.Geo }).ToList().Select(r => (r.c.Address?.City, r.Geo?.Lat)));
    }

    // The driver LINQ fallback throws when the optional owned reference is not there.
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void Collection_through_an_owned_reference(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode, usedTwice: false);
        var customers = db.Set<Customer>().AsNoTracking().OrderBy(c => c.Id);

        Assert.Equal(["x,y", "", "", ""], customers.Select(c => c.Address!.Tags).ToList().Select(t => string.Join(",", t.Select(n => n.Name))));
        Assert.Equal("x,y", string.Join(",", customers.Select(c => c.Address!.Tags).First().Select(t => t.Name)));

        AssertThrowsWithoutOwner(() => db.Set<Customer>().AsTracking().Select(c => c.Address!.Tags).ToList());
    }

    [Theory]
    [MemberData(nameof(ModesAndUses))]
    public void Twice(MongoQueryProvider mode, bool usedTwice)
    {
        using var db = CreateContext(mode, usedTwice);

        var results = db.Set<Customer>().AsNoTracking().OrderBy(c => c.Id)
            .Select(c => new { c.Name, A = c.Address, B = c.Address }).ToList();

        Assert.Equal(["a", "b", "c", "d"], results.Select(r => r.Name));
        Assert.Equal(["Oslo 7 x,y", "Bern", null, null], results.Select(r => Show(r.A)));
        Assert.Equal(["Oslo 7 x,y", "Bern", null, null], results.Select(r => Show(r.B)));
        // A no-tracking query builds an entity for each use.
        Assert.NotSame(results[0].A, results[0].B);
    }

    [Theory]
    [MemberData(nameof(ModesAndUses))]
    public void Beside_what_is_inside_it(MongoQueryProvider mode, bool usedTwice)
    {
        using var db = CreateContext(mode, usedTwice);

        // The inner members come first and last: neither the order of the leaves nor how deep they are may matter.
        var results = db.Set<Customer>().AsNoTracking().OrderBy(c => c.Id)
            .Select(c => new { c.Address!.Geo, c.Address!.City, c.Address, c.Address!.Tags, c.Address!.Geo!.Lat }).ToList();

        Assert.Equal(["Oslo 7 x,y", "Bern", null, null], results.Select(r => Show(r.Address)));
        Assert.Equal([7, null, null, null], results.Select(r => r.Geo?.Lat));
        Assert.Equal(["Oslo", "Bern", null, null], results.Select(r => r.City));
        Assert.Equal(["x,y", "", "", ""], results.Select(r => string.Join(",", r.Tags.Select(t => t.Name))));
        Assert.Equal([7, 0, 0, 0], results.Select(r => r.Lat));
    }

    // Driver LINQ evaluates the cast over the document in memory and reads 0 for what isn't there.
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void Nullable_cast_beside_an_owned_leaf_reads_null_for_what_is_not_there(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode, usedTwice: false);
        var customers = db.Set<Customer>().AsNoTracking().OrderBy(c => c.Id);

        Assert.Equal(
            [7, null, null, null],
            customers.Select(c => new { c.Address, Lat = (int?)c.Address!.Geo!.Lat }).ToList().Select(r => r.Lat));
        Assert.Equal(
            [7, null, null, null],
            customers.Select(c => new { c.Address!.Tags, Lat = (int?)c.Address!.Geo!.Lat }).ToList().Select(r => r.Lat));
        Assert.Equal(
            [2020, null, null, null],
            customers.Select(c => new { c.Address!.Tags, Seen = (DateTime?)c.Address!.Geo!.Seen }).ToList().Select(r => r.Seen?.Year));
    }

    [Theory]
    [MemberData(nameof(ModesAndUses))]
    public void As_the_only_constructor_argument(MongoQueryProvider mode, bool usedTwice)
    {
        using var db = CreateContext(mode, usedTwice);

        var results = db.Set<Customer>().AsNoTracking().OrderBy(c => c.Id).Select(c => new Wrapper(c.Address)).ToList();

        Assert.Equal(["Oslo 7 x,y", "Bern", null, null], results.Select(r => Show(r.Address)));
    }

    [Theory]
    [MemberData(nameof(ModesAndUses))]
    public void Tracking_query_throws_without_the_owner(MongoQueryProvider mode, bool usedTwice)
    {
        using var db = CreateContext(mode, usedTwice);
        var customers = db.Set<Customer>().AsTracking();

        AssertThrowsWithoutOwner(() => customers.Select(c => c.Address).ToList());
        AssertThrowsWithoutOwner(() => customers.Select(c => c.Address!.Geo).ToList());
        AssertThrowsWithoutOwner(() => customers.Select(c => new { A = c.Address, B = c.Address }).ToList());
    }

    private static void AssertThrowsWithoutOwner(Action query)
        => Assert.Contains(OwnerlessTrackingMessage, Assert.Throws<InvalidOperationException>(query).Message);

    [Theory]
    [MemberData(nameof(ModesAndUses))]
    public void Tracking_query_reads_it_beside_the_owner(MongoQueryProvider mode, bool usedTwice)
    {
        using var db = CreateContext(mode, usedTwice);

        var results = db.Set<Customer>().AsTracking().OrderBy(c => c.Id).Select(c => new { c, c.Address, c.Address!.Geo }).ToList();

        Assert.Equal(["Oslo 7 x,y", "Bern", null, null], results.Select(r => Show(r.Address)));
        Assert.Same(results[0].c.Address, results[0].Address);
        Assert.Same(results[0].c.Address!.Geo, results[0].Geo);
    }

    [Theory]
    [MemberData(nameof(ModesAndUses))]
    public void Identity_resolution_query(MongoQueryProvider mode, bool usedTwice)
    {
        using var db = CreateContext(mode, usedTwice);
        var customers = db.Set<Customer>().AsNoTrackingWithIdentityResolution().OrderBy(c => c.Id);

        Assert.Equal(["Oslo 7 x,y", "Bern", null, null], customers.Select(c => c.Address).ToList().Select(Show));

        var results = customers.Select(c => new { A = c.Address, B = c.Address, c.Address!.Geo }).ToList();
        Assert.Equal(["Oslo 7 x,y", "Bern", null, null], results.Select(r => Show(r.A)));
        Assert.Same(results[0].A, results[0].B);
        Assert.Same(results[0].A!.Geo, results[0].Geo);
    }

    // A scalar member named as the owned element can't be projected together with a path inside that element.
    [Fact]
    public void Member_named_as_the_owned_element_declines()
    {
        using var nativeOnly = CreateContext(MongoQueryProvider.NativeOnly, usedTwice: false);
        Assert.Throws<NativeTranslationNotSupportedException>(
            () => nativeOnly.Set<Customer>().AsNoTracking().Select(c => new { Address = c.Name, c.Address!.Geo }).ToList());

        using var db = CreateContext(MongoQueryProvider.Native, usedTwice: false);
        var results = db.Set<Customer>().AsNoTracking().OrderBy(c => c.Id).Select(c => new { Address = c.Name, c.Address!.Geo }).ToList();
        Assert.Equal([("a", 7), ("b", null), ("c", null), ("d", null)], results.Select(r => (r.Address, r.Geo?.Lat)));
    }

    // A required owned reference that is not stored is an error, as it is when the owner is read.
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Required_owned_reference_that_is_not_there_throws(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode, usedTwice: false, required: true);

        Assert.Equal("Oslo 7 x,y", Show(db.Set<Customer>().AsNoTracking().Where(c => c.Id == 1).Select(c => c.Address).Single()));
        Assert.Contains(
            "'Address' required but not present",
            Assert.Throws<InvalidOperationException>(
                () => db.Set<Customer>().AsNoTracking().Where(c => c.Id == 4).Select(c => c.Address).ToList()).Message);
    }

    // A required reference inside one that is not there: which of the two the error names depends on the query provider.
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Required_owned_reference_through_one_that_is_not_there_throws(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode, usedTwice: false, required: true, geoRequired: true);
        var customers = db.Set<Customer>().AsNoTracking();

        Assert.Equal(7, customers.Where(c => c.Id == 1).Select(c => c.Address!.Geo).Single()!.Lat);
        foreach (var id in new[] { 2, 3, 4 })
        {
            Assert.Contains(
                "required but not present",
                Assert.Throws<InvalidOperationException>(
                    () => customers.Where(c => c.Id == id).Select(c => c.Address!.Geo).ToList()).Message);
        }
    }

    // The members of nested constructions are flattened, and read by their own name.
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Same_reference_under_one_name_in_two_constructions(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode, usedTwice: true);
        var customers = db.Set<Customer>().AsNoTracking().OrderBy(c => c.Id);

        var whole = customers.Select(c => new { c.Address, Inner = new { c.Address, c.Name } }).ToList();
        Assert.Equal(["Oslo 7 x,y", "Bern", null, null], whole.Select(r => Show(r.Address)));
        Assert.Equal(["Oslo 7 x,y", "Bern", null, null], whole.Select(r => Show(r.Inner.Address)));
        Assert.Equal(["a", "b", "c", "d"], whole.Select(r => r.Inner.Name));

        var nested = customers.Select(c => new { c.Address!.Geo, Inner = new { c.Name, c.Address!.Geo } }).ToList();
        Assert.Equal([7, null, null, null], nested.Select(r => r.Geo?.Lat));
        Assert.Equal([7, null, null, null], nested.Select(r => r.Inner.Geo?.Lat));
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Different_values_under_one_name_in_two_constructions_decline(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode, usedTwice: true);
        var customers = db.Set<Customer>().AsNoTracking().Where(c => c.Id == 1);

        AssertRow(
            () => customers.Select(c => new { P = new { A = c.Address, c.Id }, Q = new { A = c.Work, c.Name } }).Single(),
            r => Assert.Equal(("Oslo 7 x,y", "Rome 9"), (Show(r.P.A), Show(r.Q.A))));
        AssertRow(
            () => customers.Select(c => new { P = new { c.Address!.Geo, c.Id }, Q = new { c.Work!.Geo, c.Name } }).Single(),
            r => Assert.Equal((7, 9), (r.P.Geo!.Lat, r.Q.Geo!.Lat)));
        AssertRow(
            () => customers.Select(c => new { P = new Dto { Address = c.Address }, Q = new Dto { Address = c.Work } }).Single(),
            r => Assert.Equal(("Oslo 7 x,y", "Rome 9"), (Show(r.P.Address), Show(r.Q.Address))));
        AssertRow(
            () => customers.Select(c => new { P = new { Name = c.Address }, Q = new { c.Name, c.Id } }).Single(),
            r => Assert.Equal(("Oslo 7 x,y", "a"), (Show(r.P.Name), r.Q.Name)), runsNatively: true);
        AssertRow(
            () => customers.Select(c => new { P = new { c.Name, c.Id }, Q = new { Name = c.Address!.Geo } }).Single(),
            r => Assert.Equal(("a", 7), (r.P.Name, r.Q.Name!.Lat)), runsNatively: true);

        void AssertRow<T>(Func<T> query, Action<T> assert, bool runsNatively = false)
        {
            if (mode == MongoQueryProvider.NativeOnly && !runsNatively)
            {
                Assert.ThrowsAny<NativeTranslationNotSupportedException>(() => query());
            }
            else
            {
                assert(query());
            }
        }
    }

    public class Dto
    {
        public Address? Address { get; set; }
    }

    private static string? Show(Address? address)
        => address is null
            ? null
            : string.Join(
                " ",
                new[] { address.City, address.Geo?.Lat.ToString(), string.Join(",", address.Tags.Select(t => t.Name)) }
                    .Where(s => !string.IsNullOrEmpty(s)));

    private DbContext CreateContext(
        MongoQueryProvider mode, bool usedTwice, bool required = false, bool geoRequired = false, [CallerMemberName] string? test = null)
    {
        var seen = new DateTime(2020, 6, 2, 0, 0, 0, DateTimeKind.Utc);
        var collection = database.NewCollection(test, mode, usedTwice);
        collection.Insert(
            new BsonDocument
            {
                { "_id", 1 }, { "Name", "a" },
                {
                    "Address", new BsonDocument
                    {
                        { "City", "Oslo" },
                        { "Geo", new BsonDocument { { "Lat", 7 }, { "Seen", seen } } },
                        { "Tags", new BsonArray { new BsonDocument("Name", "x"), new BsonDocument("Name", "y") } }
                    }
                },
                { "Work", new BsonDocument { { "City", "Rome" }, { "Geo", new BsonDocument { { "Lat", 9 }, { "Seen", seen } } }, { "Tags", new BsonArray() } } }
            },
            new BsonDocument
            {
                { "_id", 2 }, { "Name", "b" }, { "Address", new BsonDocument { { "City", "Bern" }, { "Tags", new BsonArray() } } }
            },
            new BsonDocument { { "_id", 3 }, { "Name", "c" }, { "Address", BsonNull.Value } },
            new BsonDocument { { "_id", 4 }, { "Name", "d" } });

        var options = new DbContextOptionsBuilder()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, o => o.UseQueryProvider(mode))
            .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options;
        return new CustomerContext(options, collection.Name, usedTwice, required, geoRequired);
    }

    private sealed class CustomerContext(DbContextOptions options, string collectionName, bool usedTwice, bool required, bool geoRequired)
        : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Customer>(
                b =>
                {
                    b.ToCollection(collectionName);
                    b.OwnsOne(c => c.Address, a => a.Navigation(x => x.Geo).IsRequired(geoRequired));
                    b.Navigation(c => c.Address).IsRequired(required);
                    if (usedTwice)
                    {
                        b.OwnsOne(c => c.Work);
                    }
                    else
                    {
                        b.Ignore(c => c.Work);
                    }
                });
    }
}
