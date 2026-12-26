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
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Collections;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// The entities an <c>Include</c> or a projection of a collection loads have their owned types. Without them, saving a tracked one overwrites the stored
/// owned data with nulls and empty arrays.
/// </summary>
[XUnitCollection("QueryTests")]
public class CollectionIncludeOwnedDataTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Parent
    {
        public int Id { get; set; }
        public List<Kid> Kids { get; set; } = [];
    }

    public class Kid
    {
        public int Id { get; set; }
        public int? ParentId { get; set; }
        public int? MentorId { get; set; }
        public int? RegionId { get; set; }
        public string Name { get; set; } = "";
        public School? School { get; set; }
        public List<Note> Notes { get; set; } = [];
        public Region? Region { get; set; }
        public List<Toy> Toys { get; set; } = [];
        public List<Kid> Mentored { get; set; } = [];
    }

    public class SpecialKid : Kid
    {
        public Medal? Medal { get; set; }
    }

    public class Medal
    {
        public string Rank { get; set; } = "";
    }

    public class School
    {
        public string Title { get; set; } = "";
        public Teacher? Teacher { get; set; }
    }

    public class Teacher
    {
        public string Name { get; set; } = "";
    }

    public class Note
    {
        public string Text { get; set; } = "";
        public int? AuthorId { get; set; }
        public Region? Author { get; set; }
    }

    // Has no derived types, so that the native reader can stream it.
    public class Toy
    {
        public int Id { get; set; }
        public int? KidId { get; set; }
        public string Name { get; set; } = "";
        public Paint? Paint { get; set; }
        public List<Part> Parts { get; set; } = [];
    }

    public class Part
    {
        public string Code { get; set; } = "";
    }

    public class Paint
    {
        public string Color { get; set; } = "";
    }

    public class Region
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int? CountryId { get; set; }
        public Flag? Flag { get; set; }
        public Country? Country { get; set; }
    }

    public class SpecialRegion : Region
    {
        public Crest? Crest { get; set; }
    }

    public class Crest
    {
        public string Motto { get; set; } = "";
    }

    public class Flag
    {
        public int Stripes { get; set; }
    }

    public class Country
    {
        public int Id { get; set; }
    }

    private class OwnedDataDbContext(TemporaryDatabaseFixture database, string suffix, MongoQueryProvider mode, Action<ModelBuilder>? configure = null)
        : DbContext(new DbContextOptionsBuilder<OwnedDataDbContext>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, b => b.UseQueryProvider(mode))
            .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options)
    {
        public DbSet<Parent> Parents { get; set; } = null!;
        public DbSet<Kid> Kids { get; set; } = null!;
        public DbSet<Toy> Toys { get; set; } = null!;
        public DbSet<Region> Regions { get; set; } = null!;
        public DbSet<Country> Countries { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder mb)
        {
            mb.Entity<Country>().ToCollection("countries" + suffix);
            mb.Entity<Parent>(p =>
            {
                p.ToCollection("parents" + suffix);
                p.HasMany(x => x.Kids).WithOne().HasForeignKey(x => x.ParentId);
            });
            mb.Entity<Kid>(k =>
            {
                k.ToCollection("kids" + suffix);
                k.OwnsOne(x => x.School, s => s.OwnsOne(x => x.Teacher));
                k.OwnsMany(x => x.Notes, n => n.HasOne(x => x.Author).WithMany().HasForeignKey(x => x.AuthorId));
                k.HasOne(x => x.Region).WithMany().HasForeignKey(x => x.RegionId);
                k.HasMany(x => x.Toys).WithOne().HasForeignKey(x => x.KidId);
                k.HasMany(x => x.Mentored).WithOne().HasForeignKey(x => x.MentorId);
            });
            mb.Entity<SpecialKid>().OwnsOne(x => x.Medal);
            mb.Entity<SpecialRegion>().OwnsOne(x => x.Crest);
            mb.Entity<Toy>(t =>
            {
                t.ToCollection("toys" + suffix);
                t.OwnsOne(x => x.Paint);
                t.OwnsMany(x => x.Parts);
            });
            mb.Entity<Region>(r =>
            {
                r.ToCollection("regions" + suffix);
                r.OwnsOne(x => x.Flag);
            });

            configure?.Invoke(mb);
        }
    }

    private static void AutoIncludeRegionAndCountry(ModelBuilder mb)
    {
        mb.Entity<Kid>().Navigation(x => x.Region).AutoInclude();
        mb.Entity<Region>().Navigation(x => x.Country).AutoInclude();
    }

    private static readonly string[] Collections = ["kids", "toys", "regions"];

    private BsonDocument[] Stored(string suffix)
        => Collections.SelectMany(c => database.MongoDatabase.GetCollection<BsonDocument>(c + suffix)
            .Find(FilterDefinition<BsonDocument>.Empty).Sort("{ _id: 1 }").ToList()).ToArray();

    private string Seed()
    {
        var suffix = "_" + Guid.NewGuid().ToString("N")[..8];

        void Insert(string collection, params string[] documents)
            => database.MongoDatabase.GetCollection<BsonDocument>(collection + suffix).InsertMany(documents.Select(BsonDocument.Parse));

        Insert("parents", "{ _id: 1 }");
        Insert("regions", "{ _id: 1, _t: 'SpecialRegion', Name: 'north', CountryId: null, Flag: { Stripes: 3 }, Crest: { Motto: 'lion' } }");
        Insert("kids",
            """
            { _id: 1, _t: 'Kid', ParentId: 1, MentorId: null, RegionId: 1, Name: 'ann', School: { Title: 'high', Teacher: { Name: 'may' } },
              Notes: [{ AuthorId: null, Text: 'n1' }, { AuthorId: null, Text: 'n2' }] }
            """,
            "{ _id: 2, _t: 'Kid', ParentId: 1, MentorId: 1, RegionId: null, Name: 'bob', School: null, Notes: [] }",
            "{ _id: 3, _t: 'SpecialKid', ParentId: 1, MentorId: 1, RegionId: null, Name: 'cat', School: { Title: 'low', Teacher: null }, Notes: [], Medal: { Rank: 'gold' } }");
        Insert("toys", "{ _id: 1, KidId: 1, Name: 'car', Paint: { Color: 'red' }, Parts: [{ Code: 'a' }, { Code: 'b' }] }",
            "{ _id: 2, KidId: 1, Name: 'ball', Paint: null, Parts: [] }");
        return suffix;
    }

    private static string Describe(Kid k)
        => $"{k.Name}[{k.School?.Title ?? "-"}/{k.School?.Teacher?.Name ?? "-"}|{string.Join(",", k.Notes.Select(n => n.Text))}|"
           + $"{(k.Region is null ? "-" : k.Region.Name + (k.Region.Flag?.Stripes.ToString() ?? "-") + (k.Region as SpecialRegion)?.Crest?.Motto)}|"
           + $"{string.Join(",", k.Toys.OrderBy(t => t.Id).Select(t => t.Name + ":" + (t.Paint?.Color ?? "-")))}]"
           + (k is SpecialKid s ? s.Medal?.Rank ?? "-" : "");

    public static readonly TheoryData<MongoQueryProvider, bool> Modes = new()
    {
        { MongoQueryProvider.NativeOnly, true }, { MongoQueryProvider.NativeOnly, false },
        { MongoQueryProvider.Native, true }, { MongoQueryProvider.Native, false },
        { MongoQueryProvider.DriverLinq, true }, { MongoQueryProvider.DriverLinq, false }
    };

    private string Run(MongoQueryProvider mode, bool tracked, Func<OwnedDataDbContext, IQueryable<Parent>> query)
    {
        using var db = new OwnedDataDbContext(database, Seed(), mode);
        var source = query(db);
        return string.Join(" ", (tracked ? source : source.AsNoTracking()).ToList().Single().Kids.OrderBy(k => k.Id).Select(Describe));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Included_entities_have_their_owned_types(MongoQueryProvider mode, bool tracked)
        => Assert.Equal("ann[high/may|n1,n2|-|] bob[-/-||-|] cat[low/-||-|]gold", Run(mode, tracked, db => db.Parents.Include(p => p.Kids)));

    [Theory]
    [MemberData(nameof(Modes))]
    public void Entities_referenced_from_included_ones_have_their_owned_types(MongoQueryProvider mode, bool tracked)
        => Assert.Equal("ann[high/may|n1,n2|north3lion|] bob[-/-||-|] cat[low/-||-|]gold",
            Run(mode, tracked, db => db.Parents.Include(p => p.Kids).ThenInclude(k => k.Region)));

    [Theory]
    [MemberData(nameof(Modes))]
    public void Entities_of_a_nested_collection_have_their_owned_types(MongoQueryProvider mode, bool tracked)
        => Assert.Equal("ann[high/may|n1,n2|-|car:red,ball:-] bob[-/-||-|] cat[low/-||-|]gold",
            Run(mode, tracked, db => db.Parents.Include(p => p.Kids).ThenInclude(k => k.Toys)));

    [Theory]
    [MemberData(nameof(Modes))]
    public void Included_entities_of_the_root_type_have_their_own_owned_types(MongoQueryProvider mode, bool tracked)
    {
        using var db = new OwnedDataDbContext(database, Seed(), mode);
        IQueryable<Kid> source = db.Kids.Include(k => k.Mentored).Where(k => k.Id == 1);
        var ann = (tracked ? source : source.AsNoTracking()).ToList().Single();

        Assert.Equal("ann[high/may|n1,n2|-|]", Describe(ann));
        Assert.Equal(["bob[-/-||-|]", "cat[low/-||-|]gold"], ann.Mentored.OrderBy(k => k.Id).Select(Describe));
    }

    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Saving_included_entities_keeps_their_stored_owned_data(MongoQueryProvider mode)
    {
        Func<OwnedDataDbContext, IQueryable<object>>[] queries =
        [
            db => db.Parents.Include(p => p.Kids),
            db => db.Parents.Include(p => p.Kids).ThenInclude(k => k.Region),
            db => db.Parents.Include(p => p.Kids).ThenInclude(k => k.Toys),
            db => db.Kids.Include(k => k.Mentored),
            db => db.Parents.Select(p => new { p.Id, Kids = p.Kids.ToList() }),
            db => db.Parents.Select(p => p.Kids.ToList()),
            db => db.Kids.Select(k => new { k.Id, Mentored = k.Mentored.ToList() }),
            db => db.Kids.Select(k => new { k.Id, Toys = k.Toys.ToList() })
        ];

        foreach (var query in queries)
        {
            var suffix = Seed();
            var expected = Stored(suffix);
            using (var db = new OwnedDataDbContext(database, suffix, mode))
            {
                Assert.NotEmpty(query(db).ToList());
                foreach (var entry in db.ChangeTracker.Entries().Where(e => e.Metadata.FindProperty("Name") != null && !e.Metadata.IsOwned()))
                {
                    var name = entry.Property("Name");
                    name.CurrentValue += "!";
                    var document = expected.Single(d => d["_id"] == (int)entry.Property("Id").CurrentValue! && d["Name"] == (string)name.OriginalValue!);
                    document["Name"] = (string)name.CurrentValue!;
                }

                db.SaveChanges();
            }

            Assert.All(expected.Zip(Stored(suffix)), d => Assert.Equal(d.First.ToJson(), d.Second.ToJson()));
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Includes_that_are_not_translated_are_refused(MongoQueryProvider mode, bool tracked)
    {
        // From an element of the included entity's owned collection, and a second hop from a referenced entity. Both were left null.
        var throughOwned = Assert.Throws<InvalidOperationException>(() => Run(mode, tracked,
            db => db.Parents.Include(p => p.Kids).ThenInclude(k => k.Notes).ThenInclude(n => n.Author)));
        Assert.Contains("could not be translated", throughOwned.Message);

        var secondHop = Assert.Throws<InvalidOperationException>(() => Run(mode, tracked,
            db => db.Parents.Include(p => p.Kids).ThenInclude(k => k.Region).ThenInclude(r => r!.Country)));
        Assert.Contains("could not be translated", secondHop.Message);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Automatic_includes_that_are_not_translated_are_refused(MongoQueryProvider mode, bool tracked)
    {
        // Region is included automatically, and so is the second hop from it, which was left null.
        using var db = new OwnedDataDbContext(database, Seed(), mode, AutoIncludeRegionAndCountry);
        var source = tracked ? db.Parents.Include(p => p.Kids) : db.Parents.Include(p => p.Kids).AsNoTracking();

        Assert.Contains("could not be translated", Assert.Throws<InvalidOperationException>(() => source.ToList()).Message);
        Assert.Equal("ann[high/may|n1,n2|-|] bob[-/-||-|] cat[low/-||-|]gold",
            string.Join(" ", source.IgnoreAutoIncludes().ToList().Single().Kids.OrderBy(k => k.Id).Select(Describe)));
    }

    public static readonly TheoryData<MongoQueryProvider, bool> AllModes = new()
    {
        { MongoQueryProvider.NativeOnly, true }, { MongoQueryProvider.NativeOnly, false },
        { MongoQueryProvider.Native, true }, { MongoQueryProvider.Native, false },
        { MongoQueryProvider.DriverLinq, true }, { MongoQueryProvider.DriverLinq, false }
    };

    private OwnedDataDbContext CreateContext(MongoQueryProvider mode, bool tracked, Action<ModelBuilder>? configure = null)
    {
        var db = new OwnedDataDbContext(database, Seed(), mode, configure);
        db.ChangeTracker.QueryTrackingBehavior = tracked ? QueryTrackingBehavior.TrackAll : QueryTrackingBehavior.NoTracking;
        return db;
    }

    private static string DescribeAll(IEnumerable<Kid> kids)
        => string.Join(" ", kids.OrderBy(k => k.Id).Select(Describe));

    [Theory]
    [MemberData(nameof(AllModes))]
    public void Projected_entities_have_their_owned_types(MongoQueryProvider mode, bool tracked)
    {
        using var db = CreateContext(mode, tracked);

        Assert.Equal("ann[high/may|n1,n2|-|] bob[-/-||-|] cat[low/-||-|]gold",
            DescribeAll(db.Parents.Select(p => new { p.Id, Kids = p.Kids.ToList() }).ToList().Single().Kids));
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void Projected_collection_that_is_not_translated_is_refused(MongoQueryProvider mode, bool tracked)
    {
        using var db = CreateContext(mode, tracked);

        Assert.Contains("could not be translated", Assert.Throws<InvalidOperationException>(
            () => db.Parents.Select(p => new { p.Id, Kids = p.Kids.ToArray() }).ToList()).Message);
        Assert.Contains("could not be translated", Assert.Throws<InvalidOperationException>(
            () => db.Parents.Select(p => new { p.Id, p.Kids }).ToList()).Message);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Projected_entities_have_their_owned_types_when_only_the_collection_is_selected(MongoQueryProvider mode, bool tracked)
    {
        using var db = CreateContext(mode, tracked);
        Assert.Equal("ann[high/may|n1,n2|-|] bob[-/-||-|] cat[low/-||-|]gold",
            DescribeAll(db.Parents.Select(p => p.Kids.ToList()).ToList().Single()));
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void Projected_entities_of_the_root_type_have_their_own_owned_types(MongoQueryProvider mode, bool tracked)
    {
        using var db = CreateContext(mode, tracked);
        var ann = db.Kids.Where(k => k.Id == 1).Select(k => new { k.Name, k.School!.Title, Mentored = k.Mentored.ToList() }).ToList().Single();

        Assert.Equal("ann high bob[-/-||-|] cat[low/-||-|]gold", $"{ann.Name} {ann.Title} {DescribeAll(ann.Mentored)}");
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void Automatic_includes_of_projected_entities_are_loaded_or_refused(MongoQueryProvider mode, bool tracked)
    {
        using (var db = CreateContext(mode, tracked, mb => mb.Entity<Kid>().Navigation(x => x.Region).AutoInclude()))
        {
            // The join of a reference is not translated in a projected collection.
            Assert.Contains("could not be translated", Assert.Throws<InvalidOperationException>(
                () => db.Parents.Select(p => new { p.Id, Kids = p.Kids.ToList() }).ToList()).Message);
        }

        using (var db = CreateContext(mode, tracked, mb => mb.Entity<Kid>().Navigation(x => x.Toys).AutoInclude()))
        {
            Assert.Equal("ann[high/may|n1,n2|-|car:red,ball:-] bob[-/-||-|] cat[low/-||-|]gold",
                DescribeAll(db.Parents.Select(p => new { p.Id, Kids = p.Kids.ToList() }).ToList().Single().Kids));
        }
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void Query_filter_of_an_automatically_included_collection_of_projected_entities_is_applied(MongoQueryProvider mode, bool tracked)
    {
        var name = "car";
        using var db = CreateContext(mode, tracked, mb =>
        {
            mb.Entity<Kid>().Navigation(x => x.Toys).AutoInclude();
            mb.Entity<Toy>().HasQueryFilter(t => t.Name == name);
        });
        var query = db.Parents.Select(p => new { p.Id, Kids = p.Kids.ToList() });

        // Driver LINQ can't apply the filter, and has to refuse the query.
        if (mode == MongoQueryProvider.DriverLinq)
        {
            Assert.Contains("could not be translated", Assert.Throws<InvalidOperationException>(() => query.ToList()).Message);
        }
        else
        {
            Assert.Equal("ann[high/may|n1,n2|-|car:red] bob[-/-||-|] cat[low/-||-|]gold", DescribeAll(query.ToList().Single().Kids));
        }
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void Missing_required_owned_type_of_a_projected_entity_throws(MongoQueryProvider mode, bool tracked)
    {
        // As for a query of the entities themselves.
        using var db = CreateContext(mode, tracked, mb => mb.Entity<Kid>().Navigation(x => x.School).IsRequired());
        var expected = Assert.ThrowsAny<Exception>(() => db.Kids.ToList());
        var actual = Assert.ThrowsAny<Exception>(() => db.Parents.Select(p => new { p.Id, Kids = p.Kids.ToList() }).ToList());

        Assert.Equal(expected.GetType(), actual.GetType());
        Assert.Contains("School", actual.Message);
    }

    private static void AssertStreams<T>(IQueryable<T> query)
    {
        var enumerator = ((IEnumerable)query).GetEnumerator();
        try
        {
            var rowType = enumerator.GetType().GetGenericArguments()[0];
            Assert.True(
                MongoProjectedRowState.IsRowType(rowType),
                $"Expected the streaming projection reader, but the cursor yields {rowType}.");
        }
        finally
        {
            (enumerator as IDisposable)?.Dispose();
        }
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void Projected_entities_that_are_streamed_have_their_owned_types(MongoQueryProvider mode, bool tracked)
    {
        using var db = CreateContext(mode, tracked);
        var query = db.Kids.Where(k => k.Id == 1).Select(k => new { k.Id, Toys = k.Toys.ToList() });

        Assert.Equal(["car:red:ab", "ball:-:"], query.ToList().Single().Toys.OrderBy(t => t.Id)
            .Select(t => $"{t.Name}:{t.Paint?.Color ?? "-"}:{string.Concat(t.Parts.Select(p => p.Code))}"));
        if (mode == MongoQueryProvider.NativeOnly)
        {
            AssertStreams(query);
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Collection_projected_twice_or_beside_the_root_has_its_owned_types(MongoQueryProvider mode, bool tracked)
    {
        const string expected = "ann[high/may|n1,n2|-|] bob[-/-||-|] cat[low/-||-|]gold";

        using (var db = CreateContext(mode, tracked))
        {
            var row = db.Parents.Select(p => new { p.Id, First = p.Kids.ToList(), Second = p.Kids.ToList() }).ToList().Single();
            Assert.Equal([expected, expected], [DescribeAll(row.First), DescribeAll(row.Second)]);
        }

        using (var db = CreateContext(mode, tracked))
        {
            Assert.Equal(expected, DescribeAll(db.Parents.Select(p => new { Kids = p.Kids.ToList(), p }).ToList().Single().Kids));
        }
    }
}
