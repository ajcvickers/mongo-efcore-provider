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
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Whatever a query does to an included collection is either applied or refused, never dropped: a filter (the user's or a query filter, which
/// may be all that keeps one tenant's rows from another), an ordering, paging, or a further Include. The parts below a reference
/// <c>ThenInclude</c> are the easiest to lose, because EF puts them under a join.
/// </summary>
[XUnitCollection("QueryTests")]
public class CollectionIncludeNothingDroppedTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Owner
    {
        public int Id { get; set; }
        public List<Kid> Kids { get; set; } = [];
        public List<Plain> Plains { get; set; } = [];
        public List<Line> Lines { get; set; } = [];
    }

    // Has owned types.
    public class Kid
    {
        public int Id { get; set; }
        public int Age { get; set; }
        public int Tenant { get; set; }
        public int? OwnerId { get; set; }
        public int? RegionId { get; set; }
        public Region? Region { get; set; }
        public Badge? Badge { get; set; }
        public List<Sticker> Stickers { get; set; } = [];
        public List<Tag> Tags { get; set; } = [];
    }

    public class Tag
    {
        public int Id { get; set; }
    }

    // Has a composite key.
    public class Line
    {
        public int OwnerId { get; set; }
        public int No { get; set; }
    }

    // Has none.
    public class Plain
    {
        public int Id { get; set; }
        public int Age { get; set; }
        public int Tenant { get; set; }
        public int? OwnerId { get; set; }
        public int? RegionId { get; set; }
        public Region? Region { get; set; }
    }

    public class Badge
    {
        public int Level { get; set; }
    }

    public class Sticker
    {
        public string Text { get; set; } = "";
        public int? RegionId { get; set; }
        public Region? Region { get; set; }
    }

    public class Region
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int Tenant { get; set; }
        public Flag? Flag { get; set; }
        public int? CountryId { get; set; }
        public Country? Country { get; set; }
    }

    public class Flag
    {
        public int Stripes { get; set; }
    }

    public class Country
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    public enum FilterModel
    {
        Unfiltered,
        ConstantFilter,
        ContextFilter,
        FilterOnNavigation,
        AutoIncludeWithContextFilter,
        FilterOnReferenced,
        ManyToMany
    }

    private class FilterDbContext(TemporaryDatabaseFixture database, string suffix, MongoQueryProvider mode, FilterModel model)
        : DbContext(new DbContextOptionsBuilder<FilterDbContext>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, b => b.UseQueryProvider(mode))
            .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options)
    {
        public int CurrentTenant { get; } = 1;

        public DbSet<Owner> Owners { get; set; } = null!;
        public DbSet<Kid> Kids { get; set; } = null!;
        public DbSet<Plain> Plains { get; set; } = null!;
        public DbSet<Region> Regions { get; set; } = null!;
        public DbSet<Country> Countries { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder mb)
        {
            mb.Entity<Owner>().ToCollection("owners" + suffix);
            mb.Entity<Line>(l =>
            {
                l.ToCollection("lines" + suffix);
                l.HasKey(x => new { x.OwnerId, x.No });
            });
            if (model == FilterModel.ManyToMany)
            {
                mb.Entity<Kid>().HasMany(k => k.Tags).WithMany();
            }
            else
            {
                mb.Entity<Kid>().Ignore(k => k.Tags);
            }

            mb.Entity<Country>().ToCollection("countries" + suffix);
            mb.Entity<Region>(r =>
            {
                r.ToCollection("regions" + suffix);
                r.OwnsOne(x => x.Flag);
                if (model == FilterModel.FilterOnReferenced)
                {
                    r.HasQueryFilter(x => x.Tenant == CurrentTenant);
                }
            });
            mb.Entity<Kid>(k =>
            {
                k.ToCollection("kids" + suffix);
                k.OwnsOne(x => x.Badge);
                k.OwnsMany(x => x.Stickers, s => s.HasOne(x => x.Region).WithMany().HasForeignKey(x => x.RegionId));
                switch (model)
                {
                    case FilterModel.ConstantFilter:
                        k.HasQueryFilter(x => x.Tenant == 1);
                        break;
                    case FilterModel.ContextFilter:
                        k.HasQueryFilter(x => x.Tenant == CurrentTenant);
                        break;
                    case FilterModel.FilterOnNavigation:
                        k.HasQueryFilter(x => x.Region!.Tenant == CurrentTenant);
                        break;
                    case FilterModel.AutoIncludeWithContextFilter:
                        k.HasQueryFilter(x => x.Tenant == CurrentTenant);
                        k.Navigation(x => x.Region).AutoInclude();
                        break;
                }
            });
            mb.Entity<Plain>(p =>
            {
                p.ToCollection("plains" + suffix);
                switch (model)
                {
                    case FilterModel.ConstantFilter:
                        p.HasQueryFilter(x => x.Tenant == 1);
                        break;
                    case FilterModel.ContextFilter:
                        p.HasQueryFilter(x => x.Tenant == CurrentTenant);
                        break;
                    case FilterModel.FilterOnNavigation:
                        p.HasQueryFilter(x => x.Region!.Tenant == CurrentTenant);
                        break;
                    case FilterModel.AutoIncludeWithContextFilter:
                        p.HasQueryFilter(x => x.Tenant == CurrentTenant);
                        p.Navigation(x => x.Region).AutoInclude();
                        break;
                }
            });
        }
    }

    // Ids 1-3 with ages 5, 9 and 7. The second is another tenant's, and is in another tenant's region.
    // Most tests only read, so they share one set of collections. The tests of a class run one at a time.
    private static string? _sharedData;

    private string SharedData() => _sharedData ??= Seed();

    private string Seed()
    {
        var suffix = "_" + Guid.NewGuid().ToString("N")[..8];
        var db = database.MongoDatabase;

        void Insert(string collection, params BsonDocument[] documents)
            => db.GetCollection<BsonDocument>(collection + suffix).InsertMany(documents);

        BsonDocument Child(int id, int age, int tenant) => new()
        {
            { "_id", id }, { "Age", age }, { "Tenant", tenant }, { "OwnerId", 1 }, { "RegionId", tenant },
            { "Badge", new BsonDocument("Level", id) },
            { "Stickers", new BsonArray { new BsonDocument { { "Text", "s" + id }, { "RegionId", 1 } } } }
        };

        Insert("owners", new BsonDocument("_id", 1));
        Insert("countries", new BsonDocument { { "_id", 1 }, { "Name", "land" } });
        Insert("regions",
            new BsonDocument { { "_id", 1 }, { "Name", "north" }, { "Tenant", 1 }, { "CountryId", 1 }, { "Flag", new BsonDocument("Stripes", 3) } },
            new BsonDocument { { "_id", 2 }, { "Name", "south" }, { "Tenant", 2 }, { "CountryId", BsonNull.Value }, { "Flag", BsonNull.Value } });
        Insert("kids", Child(1, 5, 1), Child(2, 9, 2), Child(3, 7, 1));
        Insert("lines", new[] { 2, 3, 1 }.Select(n => new BsonDocument("_id", new BsonDocument { { "OwnerId", 1 }, { "No", n } })).ToArray());
        Insert("plains", Child(1, 5, 1), Child(2, 9, 2), Child(3, 7, 1));
        return suffix;
    }

    private static string Describe(Region? r)
        => r is null ? "-" : r.Name + (r.Flag is null ? "" : "/" + r.Flag.Stripes) + (r.Country is null ? "" : "/" + r.Country.Name);

    private static string Describe(Owner o)
        => string.Join(" ", o.Kids.Select(k => $"{k.Id}:{Describe(k.Region)}").Concat(o.Plains.Select(k => $"p{k.Id}:{Describe(k.Region)}")));

    public static readonly TheoryData<MongoQueryProvider, bool> Modes = new()
    {
        { MongoQueryProvider.NativeOnly, true }, { MongoQueryProvider.NativeOnly, false },
        { MongoQueryProvider.Native, true }, { MongoQueryProvider.Native, false },
        { MongoQueryProvider.DriverLinq, true }, { MongoQueryProvider.DriverLinq, false }
    };

    private string Run(MongoQueryProvider mode, bool tracked, FilterModel model, Func<FilterDbContext, IQueryable<Owner>> query)
    {
        using var db = new FilterDbContext(database, SharedData(), mode, model);
        var source = query(db);
        return Describe((tracked ? source : source.AsNoTracking()).ToList().Single());
    }

    private void AssertRefused(MongoQueryProvider mode, bool tracked, FilterModel model, Func<FilterDbContext, IQueryable<Owner>> query)
    {
        // Reported by what was returned, so that a filter that is dropped shows the rows it let through.
        string? returned = null;
        var exception = Record.Exception(() => returned = Run(mode, tracked, model, query));
        Assert.True(exception is InvalidOperationException, $"Expected a refusal, but got {exception?.ToString() ?? returned}");
        Assert.Contains("could not be translated", exception!.Message);
    }

    // The native translator applies a filter. Driver LINQ can't, and has to refuse the query.
    private void AssertFiltered(
        string expected, MongoQueryProvider mode, bool tracked, FilterModel model, Func<FilterDbContext, IQueryable<Owner>> query)
    {
        if (mode == MongoQueryProvider.DriverLinq)
        {
            AssertRefused(mode, tracked, model, query);
        }
        else
        {
            Assert.Equal(expected, Run(mode, tracked, model, query));
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void User_filter_is_applied(MongoQueryProvider mode, bool tracked)
    {
        var minAge = 6;
        AssertFiltered("2:- 3:-", mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Kids.Where(k => k.Age > 6)));
        AssertFiltered("p2:- p3:-", mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Plains.Where(k => k.Age > 6)));
        AssertFiltered("2:- 3:-", mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Kids.Where(k => k.Age > minAge)));
        AssertFiltered("p2:- p3:-", mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Plains.Where(k => k.Age > minAge)));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void User_filter_before_a_reference_ThenInclude_is_applied(MongoQueryProvider mode, bool tracked)
    {
        var minAge = 6;
        AssertFiltered("2:south 3:north/3", mode, tracked, FilterModel.Unfiltered,
            db => db.Owners.Include(o => o.Kids.Where(k => k.Age > 6)).ThenInclude(k => k.Region));
        AssertFiltered("p2:south p3:north/3", mode, tracked, FilterModel.Unfiltered,
            db => db.Owners.Include(o => o.Plains.Where(k => k.Age > 6)).ThenInclude(k => k.Region));
        AssertFiltered("2:south 3:north/3", mode, tracked, FilterModel.Unfiltered,
            db => db.Owners.Include(o => o.Kids.Where(k => k.Age > minAge)).ThenInclude(k => k.Region));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void User_filter_on_a_navigation_is_applied(MongoQueryProvider mode, bool tracked)
        => AssertFiltered("p1:- p3:-", mode, tracked, FilterModel.Unfiltered,
            db => db.Owners.Include(o => o.Plains.Where(k => k.Region!.Name == "north")));

    [Theory]
    [MemberData(nameof(Modes))]
    public void Query_filter_of_the_included_type_is_applied(MongoQueryProvider mode, bool tracked)
    {
        foreach (var model in new[] { FilterModel.ConstantFilter, FilterModel.ContextFilter, FilterModel.AutoIncludeWithContextFilter })
        {
            var region = model == FilterModel.AutoIncludeWithContextFilter ? "north/3" : "-";
            AssertFiltered($"1:{region} 3:{region}", mode, tracked, model, db => db.Owners.Include(o => o.Kids));
            AssertFiltered($"p1:{region} p3:{region}", mode, tracked, model, db => db.Owners.Include(o => o.Plains));
            AssertFiltered("1:north/3 3:north/3", mode, tracked, model, db => db.Owners.Include(o => o.Kids).ThenInclude(k => k.Region));
            AssertFiltered("p1:north/3 p3:north/3", mode, tracked, model, db => db.Owners.Include(o => o.Plains).ThenInclude(k => k.Region));
        }

        Assert.Equal("1:north/3 2:south 3:north/3", Run(mode, tracked, FilterModel.ContextFilter,
            db => db.Owners.IgnoreQueryFilters().Include(o => o.Kids.OrderBy(k => k.Id)).ThenInclude(k => k.Region)));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Query_filter_that_reads_a_navigation_is_applied(MongoQueryProvider mode, bool tracked)
    {
        AssertFiltered("1:- 3:-", mode, tracked, FilterModel.FilterOnNavigation, db => db.Owners.Include(o => o.Kids));
        AssertFiltered("p1:- p3:-", mode, tracked, FilterModel.FilterOnNavigation, db => db.Owners.Include(o => o.Plains));
        AssertFiltered("1:north/3 3:north/3", mode, tracked, FilterModel.FilterOnNavigation,
            db => db.Owners.Include(o => o.Kids).ThenInclude(k => k.Region));
        AssertFiltered("p1:north/3 p3:north/3", mode, tracked, FilterModel.FilterOnNavigation,
            db => db.Owners.Include(o => o.Plains).ThenInclude(k => k.Region));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Query_filter_of_a_referenced_type_is_applied(MongoQueryProvider mode, bool tracked)
    {
        AssertFiltered("1:north/3 2:- 3:north/3", mode, tracked, FilterModel.FilterOnReferenced,
            db => db.Owners.Include(o => o.Kids).ThenInclude(k => k.Region));
        AssertFiltered("p1:north/3 p2:- p3:north/3", mode, tracked, FilterModel.FilterOnReferenced,
            db => db.Owners.Include(o => o.Plains).ThenInclude(k => k.Region));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Ordering_and_paging_before_a_reference_ThenInclude_are_applied(MongoQueryProvider mode, bool tracked)
    {
        Assert.Equal("2:south 3:north/3", Run(mode, tracked, FilterModel.Unfiltered,
            db => db.Owners.Include(o => o.Kids.OrderByDescending(k => k.Age).Take(2)).ThenInclude(k => k.Region)));
        Assert.Equal("p3:north/3 p1:north/3", Run(mode, tracked, FilterModel.Unfiltered,
            db => db.Owners.Include(o => o.Plains.OrderByDescending(k => k.Age).Skip(1)).ThenInclude(k => k.Region)));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Ordering_by_a_member_of_the_referenced_entity_is_refused(MongoQueryProvider mode, bool tracked)
        => AssertRefused(mode, tracked, FilterModel.Unfiltered,
            db => db.Owners.Include(o => o.Plains.OrderBy(k => k.Region!.Tenant)).ThenInclude(k => k.Region));

    [Theory]
    [MemberData(nameof(Modes))]
    public void Paging_by_a_captured_variable_is_refused(MongoQueryProvider mode, bool tracked)
    {
        var count = 1;
        AssertRefused(mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Kids.OrderBy(k => k.Id).Take(count)));
        AssertRefused(mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Plains.OrderBy(k => k.Id).Take(count)));
        AssertRefused(mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Plains.OrderBy(k => k.Id).Skip(count)));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Includes_that_are_not_translated_are_refused(MongoQueryProvider mode, bool tracked)
    {
        // From an element of the included entity's owned collection, and a second hop from a referenced entity.
        AssertRefused(mode, tracked, FilterModel.Unfiltered,
            db => db.Owners.Include(o => o.Kids).ThenInclude(k => k.Stickers).ThenInclude(s => s.Region));
        AssertRefused(mode, tracked, FilterModel.Unfiltered,
            db => db.Owners.Include(o => o.Plains).ThenInclude(k => k.Region).ThenInclude(r => r!.Country));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Ordering_by_a_member_of_a_composite_key_is_applied(MongoQueryProvider mode, bool tracked)
    {
        using var db = new FilterDbContext(database, SharedData(), mode, FilterModel.Unfiltered);
        var source = db.Owners.Include(o => o.Lines.OrderByDescending(l => l.No).Take(2));
        Assert.Equal([3, 2], (tracked ? source : source.AsNoTracking()).ToList().Single().Lines.Select(l => l.No));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void ThenInclude_of_a_many_to_many_navigation_is_refused(MongoQueryProvider mode, bool tracked)
    {
        AssertRefused(mode, tracked, FilterModel.ManyToMany, db => db.Owners.Include(o => o.Kids).ThenInclude(k => k.Tags));
        AssertRefused(mode, tracked, FilterModel.ManyToMany,
            db => db.Owners.Include(o => o.Kids).ThenInclude(k => k.Region).Include(o => o.Kids).ThenInclude(k => k.Tags));
    }
}
