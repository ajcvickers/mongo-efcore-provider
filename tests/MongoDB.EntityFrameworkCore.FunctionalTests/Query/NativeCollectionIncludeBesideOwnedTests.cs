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
using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A collection <c>Include</c> to another collection beside owned navigations on the including entity (#212): EF nests the owned
/// auto-includes and the collection include in one selector, and the owned siblings must be transparent to the recognizer. Each shape
/// runs in <c>NativeOnly</c> (goes native), <c>Native</c> and <c>DriverLinq</c> (oracle), over rows and full nested owned data.
/// </summary>
public class NativeCollectionIncludeBesideOwnedTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    public class Owner
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int Rank { get; set; }
        public int? MentorId { get; set; }
        public Mentor? Mentor { get; set; }
        public Address? Address { get; set; }
        public List<Kid> Kids { get; set; } = [];
        public List<Note> Notes { get; set; } = [];
        public List<Pet> Pets { get; set; } = [];
        public Zone? Zone { get; set; }
    }

    public class Address
    {
        public string City { get; set; } = "";
        public Geo? Geo { get; set; }
        public int? RegionId { get; set; }
        public Region? Region { get; set; }
    }

    public class Geo
    {
        public int Lat { get; set; }
    }

    public class Zone
    {
        public string Code { get; set; } = "";
    }

    public class Note
    {
        public string Text { get; set; } = "";
        public List<Mark> Marks { get; set; } = [];
        public int? RegionId { get; set; }
        public Region? Region { get; set; }
    }

    public class Mark
    {
        public string Label { get; set; } = "";
    }

    public class Region
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    public class Mentor
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    public class Kid
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int Age { get; set; }
        public int? OwnerId { get; set; }
        public Owner? Owner { get; set; }
        public Badge? Badge { get; set; }
        public List<Toy> Toys { get; set; } = [];
    }

    public class Badge
    {
        public string Code { get; set; } = "";

        // Not nullable: reading it off a missing badge fails.
        public int Level { get; set; }
    }

    public class Toy
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int KidId { get; set; }
    }

    public class Pet
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int OwnerId { get; set; }
    }

    private class BesideDbContext(TemporaryDatabaseFixture database, string suffix, MongoQueryProvider mode)
        : DbContext(new DbContextOptionsBuilder<BesideDbContext>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, b => b.UseQueryProvider(mode))
            .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options)
    {
        public DbSet<Owner> Owners { get; set; } = null!;
        public DbSet<Kid> Kids { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder mb)
        {
            mb.Entity<Mentor>().ToCollection("mentors" + suffix);
            mb.Entity<Region>().ToCollection("regions" + suffix);
            mb.Entity<Toy>().ToCollection("toys" + suffix);
            mb.Entity<Pet>().ToCollection("pets" + suffix);
            mb.Entity<Kid>(k =>
            {
                k.ToCollection("kids" + suffix);
                k.OwnsOne(x => x.Badge);
                k.HasMany(x => x.Toys).WithOne().HasForeignKey(t => t.KidId);
            });
            mb.Entity<Owner>(o =>
            {
                o.ToCollection("owners" + suffix);
                o.HasOne(x => x.Mentor).WithMany().HasForeignKey(x => x.MentorId);
                o.HasMany(x => x.Kids).WithOne(k => k.Owner).HasForeignKey(k => k.OwnerId);
                o.HasMany(x => x.Pets).WithOne().HasForeignKey(p => p.OwnerId);
                o.OwnsOne(x => x.Address, a =>
                {
                    a.OwnsOne(x => x.Geo);
                    a.HasOne(x => x.Region).WithMany().HasForeignKey(x => x.RegionId);
                });
                o.OwnsOne(x => x.Zone);
                o.OwnsMany(x => x.Notes, n =>
                {
                    n.OwnsMany(x => x.Marks);
                    n.HasOne(x => x.Region).WithMany().HasForeignKey(x => x.RegionId);
                });
            });
        }
    }

    private string Seed(string test)
    {
        var suffix = "_" + test[..Math.Min(test.Length, 40)] + "_" + Guid.NewGuid().ToString("N")[..8];
        var db = database.MongoDatabase;

        void Insert(string collection, params BsonDocument[] documents)
            => db.GetCollection<BsonDocument>(collection + suffix).InsertMany(documents);

        Insert("mentors", new BsonDocument { { "_id", 1 }, { "Name", "mia" } }, new BsonDocument { { "_id", 2 }, { "Name", "max" } });
        Insert("regions", new BsonDocument { { "_id", 1 }, { "Name", "north" } });
        Insert("owners",
            new BsonDocument
            {
                { "_id", 1 }, { "Name", "ann" }, { "Rank", 3 }, { "MentorId", 1 },
                { "Address", new BsonDocument { { "City", "Rome" }, { "Geo", new BsonDocument("Lat", 41) }, { "RegionId", 1 } } },
                { "Zone", new BsonDocument("Code", "z1") },
                {
                    "Notes", new BsonArray
                    {
                        new BsonDocument
                        {
                            { "Text", "n1" }, { "RegionId", 1 },
                            { "Marks", new BsonArray { new BsonDocument("Label", "a"), new BsonDocument("Label", "b") } }
                        },
                        new BsonDocument { { "Text", "n2" }, { "RegionId", BsonNull.Value }, { "Marks", new BsonArray() } }
                    }
                }
            },
            // Owned references without values, an empty owned collection.
            new BsonDocument
            {
                { "_id", 2 }, { "Name", "bob" }, { "Rank", 1 }, { "MentorId", 2 },
                { "Address", BsonNull.Value }, { "Zone", BsonNull.Value }, { "Notes", new BsonArray() }
            },
            // Owned elements missing altogether, no mentor.
            new BsonDocument { { "_id", 3 }, { "Name", "cat" }, { "Rank", 2 }, { "MentorId", BsonNull.Value } },
            // No related documents.
            new BsonDocument
            {
                { "_id", 4 }, { "Name", "dan" }, { "Rank", 4 }, { "MentorId", 1 },
                { "Address", new BsonDocument { { "City", "Oslo" }, { "Geo", BsonNull.Value }, { "RegionId", BsonNull.Value } } },
                { "Zone", new BsonDocument("Code", "z4") },
                { "Notes", new BsonArray { new BsonDocument { { "Text", "n4" }, { "RegionId", BsonNull.Value }, { "Marks", new BsonArray() } } } }
            });
        Insert("kids",
            new BsonDocument { { "_id", 11 }, { "Name", "k11" }, { "Age", 5 }, { "OwnerId", 1 }, { "Badge", new BsonDocument { { "Code", "b11" }, { "Level", 1 } } } },
            new BsonDocument { { "_id", 12 }, { "Name", "k12" }, { "Age", 9 }, { "OwnerId", 1 }, { "Badge", BsonNull.Value } },
            new BsonDocument { { "_id", 21 }, { "Name", "k21" }, { "Age", 7 }, { "OwnerId", 2 }, { "Badge", new BsonDocument { { "Code", "b21" }, { "Level", 1 } } } },
            new BsonDocument { { "_id", 31 }, { "Name", "k31" }, { "Age", 3 }, { "OwnerId", 3 } },
            new BsonDocument { { "_id", 91 }, { "Name", "k91" }, { "Age", 1 }, { "OwnerId", BsonNull.Value } });
        Insert("toys",
            new BsonDocument { { "_id", 111 }, { "Name", "t111" }, { "KidId", 11 } },
            new BsonDocument { { "_id", 112 }, { "Name", "t112" }, { "KidId", 11 } },
            new BsonDocument { { "_id", 211 }, { "Name", "t211" }, { "KidId", 21 } });
        Insert("pets",
            new BsonDocument { { "_id", 1 }, { "Name", "p1" }, { "OwnerId", 1 } },
            new BsonDocument { { "_id", 2 }, { "Name", "p2" }, { "OwnerId", 3 } },
            new BsonDocument { { "_id", 3 }, { "Name", "p3" }, { "OwnerId", 3 } });
        return suffix;
    }

    private const string Ann = "ann|Rome/41/-|z1|n1:a,b/-;n2:/-";

    private static string Describe(Owner o)
        => string.Join(
            "|",
            o.Name,
            o.Address is null ? "-" : $"{o.Address.City}/{o.Address.Geo?.Lat.ToString() ?? "-"}/{o.Address.Region?.Name ?? "-"}",
            o.Zone?.Code ?? "-",
            string.Join(";", o.Notes.Select(n => $"{n.Text}:{string.Join(",", n.Marks.Select(m => m.Label))}/{n.Region?.Name ?? "-"}")),
            string.Join(",", o.Kids.Select(Describe)),
            string.Join(",", o.Pets.Select(p => p.Name)),
            o.Mentor?.Name ?? "-");

    private static string Describe(Kid k)
        => k.Name + ":" + (k.Badge is null ? "-" : k.Badge.Code ?? "empty badge") + (k.Toys.Count == 0 ? "" : $"[{string.Join(" ", k.Toys.Select(t => t.Name))}]");

    // Runs `query` in every mode and returns the NativeOnly rows; Native and DriverLinq must produce the same rows. NativeOnly also runs
    // without tracking. `expectNative` false means NativeOnly must refuse while Native still answers like the oracle.
    private string[] RunAllModes<TEntity>(
        string test, Func<BesideDbContext, IQueryable<TEntity>> query, Func<TEntity, string> describe, bool expectNative,
        bool trackingOnly = false)
        where TEntity : class
    {
        var suffix = Seed(test);

        string[] Run(MongoQueryProvider mode, Func<IQueryable<TEntity>, IQueryable<TEntity>>? tracking = null)
        {
            using var db = new BesideDbContext(database, suffix, mode);
            return (tracking ?? (q => q))(query(db)).ToList().Select(describe).ToArray();
        }

        var oracle = Run(MongoQueryProvider.DriverLinq);
        Assert.Equal(oracle, Run(MongoQueryProvider.Native));

        if (!expectNative)
        {
            Assert.ThrowsAny<NativeTranslationNotSupportedException>(() => Run(MongoQueryProvider.NativeOnly));
            return oracle;
        }

        Assert.Equal(oracle, Run(MongoQueryProvider.NativeOnly));
        if (!trackingOnly)
        {
            Assert.Equal(oracle, Run(MongoQueryProvider.NativeOnly, q => q.AsNoTracking()));
        }

        Assert.Equal(oracle, Run(MongoQueryProvider.NativeOnly, q => q.AsNoTrackingWithIdentityResolution()));
        return oracle;
    }

    private string[] RunOwners(string test, Func<BesideDbContext, IQueryable<Owner>> query, bool expectNative = true)
        => RunAllModes(test, query, Describe, expectNative);

    private static string[] Names(string[] rows)
        => rows.Select(r => r.Split('|')[0]).ToArray();

    [Fact]
    public void Include_beside_owned_navigations_reads_every_level()
        => Assert.Equal(
            [
                Ann + "|k11:b11,k12:-||-",
                "bob|-|-||k21:b21||-",
                "cat|-|-||k31:-||-",
                "dan|Oslo/-/-|z4|n4:/-|||-"
            ],
            RunOwners(nameof(Include_beside_owned_navigations_reads_every_level),
                db => db.Owners.Include(o => o.Kids).OrderBy(o => o.Id)));

    [Fact]
    public void Sibling_collection_Includes_beside_owned_navigations()
    {
        var rows = RunOwners(nameof(Sibling_collection_Includes_beside_owned_navigations),
            db => db.Owners.Include(o => o.Kids).Include(o => o.Pets).OrderBy(o => o.Id));

        Assert.Equal(Ann + "|k11:b11,k12:-|p1|-", rows[0]);
        Assert.Equal("cat|-|-||k31:-|p2,p3|-", rows[2]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Owned_Include_listed_before_or_after_the_collection_Include(bool ownedFirst)
    {
        var rows = RunOwners(nameof(Owned_Include_listed_before_or_after_the_collection_Include),
            db => (ownedFirst
                    ? (IQueryable<Owner>)db.Owners.Include(o => o.Address).Include(o => o.Notes).Include(o => o.Kids)
                    : db.Owners.Include(o => o.Kids).Include(o => o.Notes).Include(o => o.Address!.Geo))
                .OrderBy(o => o.Id));

        Assert.Equal(Ann + "|k11:b11,k12:-||-", rows[0]);
    }

    [Fact]
    public void ThenInclude_off_the_collection_beside_owned_navigations_on_both_entities()
    {
        var rows = RunOwners(nameof(ThenInclude_off_the_collection_beside_owned_navigations_on_both_entities),
            db => db.Owners.Include(o => o.Kids).ThenInclude(k => k.Toys).OrderBy(o => o.Id));

        Assert.Equal(Ann + "|k11:b11[t111 t112],k12:-||-", rows[0]);
        Assert.Equal("bob|-|-||k21:b21[t211]||-", rows[1]);
    }

    [Fact]
    public void Filter_sort_and_paging_beside_the_collection_Include()
    {
        Assert.Equal(["ann"], Names(RunOwners("WhereOwned",
            db => db.Owners.Include(o => o.Kids).Where(o => o.Address!.City == "Rome").OrderBy(o => o.Id))));
        Assert.Equal(["bob", "cat", "dan", "ann"], Names(RunOwners("OrderByOwned",
            db => db.Owners.Include(o => o.Kids).OrderBy(o => o.Address!.City).ThenBy(o => o.Id))));

        var paged = RunOwners("Paged",
            db => db.Owners.Where(o => o.Id != 4).Include(o => o.Kids).OrderByDescending(o => o.Rank).Skip(1).Take(1));
        Assert.Equal(["cat|-|-||k31:-||-"], paged);

        var pagedBefore = RunOwners("PagedBefore",
            db => db.Owners.OrderBy(o => o.Rank).Take(2).Include(o => o.Kids));
        Assert.Equal(["bob|-|-||k21:b21||-", "cat|-|-||k31:-||-"], pagedBefore);
    }

    [Fact]
    public void Ordered_and_paged_Include_of_an_entity_with_an_owned_navigation()
    {
        var rows = RunOwners(nameof(Ordered_and_paged_Include_of_an_entity_with_an_owned_navigation),
            db => db.Owners.Include(o => o.Kids.OrderByDescending(k => k.Age).Take(1)).OrderBy(o => o.Id));

        Assert.Equal(Ann + "|k12:-||-", rows[0]);
        Assert.Equal("bob|-|-||k21:b21||-", rows[1]);

        var withToys = RunOwners("PagedWithToys",
            db => db.Owners.Include(o => o.Kids.OrderBy(k => k.Age).Take(1)).ThenInclude(k => k.Toys).OrderBy(o => o.Id));

        Assert.Equal(Ann + "|k11:b11[t111 t112]||-", withToys[0]);
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Filter_in_an_Include_of_an_entity_with_an_owned_navigation_is_applied_or_refused_not_ignored(MongoQueryProvider mode)
    {
        using var db = new BesideDbContext(database, Seed("FilterRefused"), mode);
        var query = db.Owners.Include(o => o.Kids.Where(k => k.Age > 6));

        if (mode == MongoQueryProvider.DriverLinq)
        {
            Assert.Contains("could not be translated", Assert.Throws<InvalidOperationException>(() => query.ToList()).Message);
            return;
        }

        var ages = query.ToList().SelectMany(o => o.Kids).Select(k => k.Age).ToList();
        Assert.NotEmpty(ages);
        Assert.True(ages.Count < db.Kids.Count());
        Assert.All(ages, age => Assert.True(age > 6));
    }

    [Theory]
    [InlineData("Union", "ann,bob,cat")]
    [InlineData("Concat", "ann,ann,bob,cat")]
    [InlineData("Intersect", "ann")]
    [InlineData("Except", "cat")]
    public void Set_operation_over_collection_Includes_beside_owned_navigations(string operation, string expected)
    {
        var suffix = Seed(operation);

        // Only ann is in both operands.
        string[] Run(MongoQueryProvider mode)
        {
            using var db = new BesideDbContext(database, suffix, mode);
            var left = db.Owners.Where(o => o.Id == 1 || o.Id == 3).Include(o => o.Kids);
            var right = db.Owners.Where(o => o.Id == 1 || o.Id == 2).Include(o => o.Kids);
            var query = operation switch
            {
                "Union" => left.Union(right),
                "Concat" => left.Concat(right),
                "Intersect" => left.Intersect(right),
                _ => left.Except(right)
            };
            return query.AsNoTracking().ToList().Select(Describe).Order(StringComparer.Ordinal).ToArray();
        }

        var native = Run(MongoQueryProvider.NativeOnly);
        Assert.Equal(expected.Split(','), Names(native));
        Assert.All(native, r => Assert.Equal(
            r.StartsWith("ann") ? Ann + "|k11:b11,k12:-||-" : r.StartsWith("bob") ? "bob|-|-||k21:b21||-" : "cat|-|-||k31:-||-", r));
        Assert.Equal(native, Run(MongoQueryProvider.Native));
    }

    [Fact]
    public void Collection_ThenInclude_off_a_reference_whose_target_has_owned_navigations()
    {
        var rows = RunAllModes(nameof(Collection_ThenInclude_off_a_reference_whose_target_has_owned_navigations),
            db => db.Kids.Include(k => k.Owner).ThenInclude(o => o!.Kids).OrderBy(k => k.Id),
            k => $"{Describe(k)} <- {(k.Owner is null ? "-" : Describe(k.Owner))}",
            expectNative: true,
            trackingOnly: true); // EF refuses an Include cycle in a plain no-tracking query

        Assert.Equal("k11:b11 <- " + Ann + "|k11:b11,k12:-||-", rows[0]);
        Assert.Equal("k91:- <- -", rows[4]);
    }

    [Fact]
    public void Reference_ThenInclude_off_a_reference_whose_target_has_owned_navigations()
    {
        var rows = RunAllModes(nameof(Reference_ThenInclude_off_a_reference_whose_target_has_owned_navigations),
            db => db.Kids.Include(k => k.Owner).ThenInclude(o => o!.Mentor).OrderBy(k => k.Id),
            k => $"{k.Name}:{k.Badge?.Code ?? "-"} <- {(k.Owner is null ? "-" : Names([Describe(k.Owner)])[0] + "/" + k.Owner.Address?.City + "/" + k.Owner.Mentor?.Name)}",
            expectNative: true);

        Assert.Equal(["k11:b11 <- ann/Rome/mia", "k12:- <- ann/Rome/mia", "k21:b21 <- bob//max", "k31:- <- cat//", "k91:- <- -"], rows);
    }

    [Fact]
    public void Projected_children_without_their_owned_reference_read_it_as_null()
    {
        var rows = RunAllModes(nameof(Projected_children_without_their_owned_reference_read_it_as_null),
            db => db.Owners.OrderBy(o => o.Id).Select(o => new { o.Name, Kids = o.Kids.OrderBy(k => k.Id).ToList() }),
            r => $"{r.Name}:{string.Join(",", r.Kids.Select(Describe))}",
            expectNative: true);

        Assert.Equal(["ann:k11:b11,k12:-", "bob:k21:b21", "cat:k31:-", "dan:"], rows);
    }

    [Fact]
    public void Collection_Include_beside_owned_navigations_over_a_join_scope()
    {
        // The filter on Mentor, and the user's own join, put the Include over a join scope.
        Assert.Equal([Ann + "|k11:b11,k12:-||-", "dan|Oslo/-/-|z4|n4:/-|||-"], RunOwners("WhereMentor",
            db => db.Owners.Include(o => o.Kids).Where(o => o.Mentor!.Name == "mia").OrderBy(o => o.Id)));
        Assert.Equal([Ann + "|k11:b11,k12:-||-"], RunOwners("WhereMentorAndRegion",
            db => db.Owners.Include(o => o.Kids).Where(o => o.Mentor!.Name == "mia" && o.Address!.Region!.Name == "north")));
        Assert.Equal(["ann", "bob", "dan"], Names(RunOwners("Join",
            db => db.Owners.Include(o => o.Kids).Join(db.Set<Mentor>(), o => o.MentorId, m => m.Id, (o, m) => o).OrderBy(o => o.Id))));
    }

    [Fact]
    public void Distinct_and_paging_after_a_set_operation_beside_owned_navigations()
    {
        Assert.Equal(["ann", "bob", "cat", "dan"], Names(RunOwners("Distinct",
            db => db.Owners.Include(o => o.Kids).Distinct().OrderBy(o => o.Id))));
        Assert.Equal([Ann + "|k11:b11,k12:-||-", "dan|Oslo/-/-|z4|n4:/-|||-"], RunOwners("UnionPaged",
            db => db.Owners.Where(o => o.Id == 1).Include(o => o.Kids)
                .Union(db.Owners.Where(o => o.Id > 1).Include(o => o.Kids))
                .OrderByDescending(o => o.Address!.City).Take(2)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reference_included_from_the_owned_sibling_is_refused_natively_and_loaded_by_the_fallback(bool collectionFirst)
    {
        // Treating the owned sibling as transparent here would leave Address.Region null.
        var rows = RunOwners(nameof(Reference_included_from_the_owned_sibling_is_refused_natively_and_loaded_by_the_fallback),
            db => (collectionFirst
                    ? (IQueryable<Owner>)db.Owners.Include(o => o.Kids).Include(o => o.Address!.Region)
                    : db.Owners.Include(o => o.Address!.Region).Include(o => o.Kids))
                .OrderBy(o => o.Id),
            expectNative: false);

        Assert.StartsWith("ann|Rome/41/north|z1|", rows[0]);
        Assert.Contains("|k11:b11,k12:-|", rows[0]);
    }
}
