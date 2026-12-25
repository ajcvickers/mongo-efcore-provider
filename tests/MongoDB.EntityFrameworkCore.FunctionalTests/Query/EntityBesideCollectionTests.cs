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
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// An entity selected beside one of its own collections or owned types gives the same result whichever member comes first, and each is read from
/// its own document. <see cref="Parent"/> and <see cref="Kid"/> have the same element names, so a read from the wrong document gives a wrong value.
/// </summary>
[XUnitCollection("QueryTests")]
public class EntityBesideCollectionTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Parent
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public Home? Home { get; set; }
        public List<Tag> Tags { get; set; } = [];
        public List<Kid> Kids { get; set; } = [];
    }

    public class Kid
    {
        public int Id { get; set; }
        public int? ParentId { get; set; }
        public int? MentorId { get; set; }
        public int? GuardianId { get; set; }
        public int? PetId { get; set; }
        public string Name { get; set; } = "";
        public Home? Home { get; set; }
        public List<Tag> Tags { get; set; } = [];
        public Parent? Parent { get; set; }
        public Parent? Guardian { get; set; }
        public Dog? Pet { get; set; }
        public Kid? Mentor { get; set; }
        public List<Kid> Mentored { get; set; } = [];
    }

    public class Animal
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    public class Dog : Animal
    {
        public int Tricks { get; set; }
        public Home? Kennel { get; set; }
    }

    public class Home
    {
        public string City { get; set; } = "";
        public int Floor { get; set; }
    }

    public class Tag
    {
        public string Text { get; set; } = "";
    }

    private class FamilyDbContext(TemporaryDatabaseFixture database, string suffix, MongoQueryProvider mode, QueryTrackingBehavior tracking, Action<ModelBuilder>? configure = null)
        : DbContext(new DbContextOptionsBuilder<FamilyDbContext>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, b => b.UseQueryProvider(mode))
            .UseQueryTrackingBehavior(tracking)
            .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options)
    {
        public DbSet<Parent> Parents { get; set; } = null!;
        public DbSet<Kid> Kids { get; set; } = null!;
        public DbSet<Animal> Animals { get; set; } = null!;
        public DbSet<Dog> Dogs { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder mb)
        {
            mb.Entity<Animal>().ToCollection("animals" + suffix).HasDiscriminator<string>("Kind").HasValue<Animal>("animal").HasValue<Dog>("dog");
            mb.Entity<Dog>(d =>
            {
                d.Property(x => x.Tricks).HasElementName("tr").HasConversion<string>();
                d.OwnsOne(x => x.Kennel);
            });
            mb.Entity<Parent>(p =>
            {
                p.ToCollection("parents" + suffix);
                p.OwnsOne(x => x.Home);
                p.OwnsMany(x => x.Tags);
                p.HasMany(x => x.Kids).WithOne(x => x.Parent).HasForeignKey(x => x.ParentId);
            });
            mb.Entity<Kid>(k =>
            {
                k.ToCollection("kids" + suffix);
                k.OwnsOne(x => x.Home);
                k.OwnsMany(x => x.Tags);
                k.HasOne(x => x.Guardian).WithMany().HasForeignKey(x => x.GuardianId);
                k.HasOne(x => x.Pet).WithMany().HasForeignKey(x => x.PetId);
                k.HasMany(x => x.Mentored).WithOne(x => x.Mentor).HasForeignKey(x => x.MentorId);
            });

            configure?.Invoke(mb);
        }
    }

    public static readonly TheoryData<MongoQueryProvider, QueryTrackingBehavior> Modes = new()
    {
        { MongoQueryProvider.NativeOnly, QueryTrackingBehavior.TrackAll },
        { MongoQueryProvider.NativeOnly, QueryTrackingBehavior.NoTracking },
        { MongoQueryProvider.NativeOnly, QueryTrackingBehavior.NoTrackingWithIdentityResolution },
        { MongoQueryProvider.Native, QueryTrackingBehavior.TrackAll },
        { MongoQueryProvider.Native, QueryTrackingBehavior.NoTracking },
        { MongoQueryProvider.Native, QueryTrackingBehavior.NoTrackingWithIdentityResolution },
        { MongoQueryProvider.DriverLinq, QueryTrackingBehavior.TrackAll },
        { MongoQueryProvider.DriverLinq, QueryTrackingBehavior.NoTracking },
        { MongoQueryProvider.DriverLinq, QueryTrackingBehavior.NoTrackingWithIdentityResolution }
    };

    private string Seed()
    {
        var suffix = "_" + Guid.NewGuid().ToString("N")[..8];

        void Insert(string collection, params string[] documents)
            => database.MongoDatabase.GetCollection<BsonDocument>(collection + suffix).InsertMany(documents.Select(BsonDocument.Parse));

        Insert("parents",
            "{ _id: 1, Name: 'pat', Home: { City: 'rome', Floor: 4 }, Tags: [{ Text: 'p1' }, { Text: 'p2' }] }",
            "{ _id: 2, Name: 'quinn', Home: null, Tags: [] }");
        Insert("animals",
            "{ _id: 1, _t: 'dog', Name: 'rex', tr: '3', Kennel: { City: 'graz', Floor: 0 } }");
        Insert("kids",
            "{ _id: 1, ParentId: 1, MentorId: null, GuardianId: 2, PetId: 1, Name: 'ann', Home: { City: 'oslo', Floor: 4 }, Tags: [{ Text: 'k1' }] }",
            "{ _id: 2, ParentId: 1, MentorId: 1, GuardianId: 2, PetId: null, Name: 'bob', Home: null, Tags: [] }",
            "{ _id: 3, ParentId: null, MentorId: null, GuardianId: null, PetId: null, Name: 'cat', Home: { City: 'bern', Floor: 4 }, Tags: [{ Text: 'k3' }] }");
        return suffix;
    }

    private FamilyDbContext CreateContext(MongoQueryProvider mode, QueryTrackingBehavior tracking)
        => new(database, Seed(), mode, tracking);

    private static string Describe(Parent? p)
        => p is null ? "-" : $"{p.Name}({p.Home?.City ?? "-"}|{Describe(p.Tags)})";

    private static string Describe(Kid? k)
        => k is null ? "-" : $"{k.Name}({k.Home?.City ?? "-"}|{Describe(k.Tags)})";

    private static string Describe(IEnumerable<Tag> tags)
        => string.Join(",", tags.Select(t => t.Text));

    private static string Describe(IEnumerable<Kid> kids)
        => $"[{string.Join(" ", kids.OrderBy(k => k.Id).Select(Describe))}]";

    private const string Pat = "pat(rome|p1,p2)", Quinn = "quinn(-|)", Ann = "ann(oslo|k1)", Bob = "bob(-|)", Cat = "cat(bern|k3)";

    [Theory]
    [MemberData(nameof(Modes))]
    public void Entity_and_its_collection_are_the_same_in_any_order(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        string[] expected = [$"{Pat} [{Ann} {Bob}]", $"{Quinn} []"];

        void Check<T>(Func<IQueryable<Parent>, IQueryable<T>> select, Func<T, (string Name, Parent Parent, List<Kid> Kids)> read)
        {
            foreach (var include in new[] { false, true })
            {
                using var db = CreateContext(mode, tracking);
                var rows = select(include ? db.Parents.Include(p => p.Kids) : db.Parents).ToList().Select(read).OrderBy(r => r.Parent.Id).ToList();

                Assert.Equal(expected, rows.Select(r => $"{Describe(r.Parent)} {Describe(r.Kids)}"));
                Assert.Equal(["pat", "quinn"], rows.Select(r => r.Name));

                // The navigation is loaded by the Include, or by fixup when one instance is used for each entity.
                Assert.Equal(include || tracking != QueryTrackingBehavior.NoTracking ? [$"[{Ann} {Bob}]", "[]"] : ["[]", "[]"], rows.Select(r => Describe(r.Parent.Kids)));
            }
        }

        Check(q => q.Select(p => new { p, Kids = p.Kids.ToList() }), r => (r.p.Name, r.p, r.Kids));
        Check(q => q.Select(p => new { Kids = p.Kids.ToList(), p }), r => (r.p.Name, r.p, r.Kids));
        Check(q => q.Select(p => new { p.Name, p, Kids = p.Kids.ToList() }), r => (r.Name, r.p, r.Kids));
        Check(q => q.Select(p => new { p, p.Name, Kids = p.Kids.ToList() }), r => (r.Name, r.p, r.Kids));
        Check(q => q.Select(p => new { p, Kids = p.Kids.ToList(), p.Name }), r => (r.Name, r.p, r.Kids));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Entity_and_its_collection_of_the_same_type_are_the_same_in_any_order(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        string[] expected = [$"{Ann} [{Bob}] oslo", $"{Bob} [] -", $"{Cat} [] bern"];

        using (var db = CreateContext(mode, tracking))
        {
            Assert.Equal(expected, db.Kids.OrderBy(k => k.Id).Select(k => new { k, Mentored = k.Mentored.ToList(), k.Home }).ToList()
                .Select(r => $"{Describe(r.k)} {Describe(r.Mentored)} {r.Home?.City ?? "-"}"));
        }

        using (var db = CreateContext(mode, tracking))
        {
            Assert.Equal(expected, db.Kids.OrderBy(k => k.Id).Select(k => new { Mentored = k.Mentored.ToList(), k.Home, k }).ToList()
                .Select(r => $"{Describe(r.k)} {Describe(r.Mentored)} {r.Home?.City ?? "-"}"));
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Entity_and_its_owned_types_are_the_same_in_any_order(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        string[] expected = [$"{Pat} rome p1,p2", $"{Quinn} - "];

        using (var db = CreateContext(mode, tracking))
        {
            Assert.Equal(expected, db.Parents.OrderBy(p => p.Id).Select(p => new { p, p.Home, p.Tags }).ToList()
                .Select(r => $"{Describe(r.p)} {r.Home?.City ?? "-"} {Describe(r.Tags)}"));
        }

        using (var db = CreateContext(mode, tracking))
        {
            Assert.Equal(expected, db.Parents.OrderBy(p => p.Id).Select(p => new { p.Home, p.Tags, p }).ToList()
                .Select(r => $"{Describe(r.p)} {r.Home?.City ?? "-"} {Describe(r.Tags)}"));
        }
    }

    [Theory] // NativeOnly refuses a conditional entity (#288).
    [MemberData(nameof(Modes))]
    public void Collection_is_loaded_when_the_entity_before_it_is_not(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        using var db = CreateContext(mode, tracking);
        var query = db.Parents.OrderBy(p => p.Id).Select(p => new { Parent = p.Id > 1 ? p : null, Kids = p.Kids.ToList() });
        if (mode == MongoQueryProvider.NativeOnly)
        {
            Assert.Throws<NativeTranslationNotSupportedException>(() => query.ToList());
            return;
        }

        Assert.Equal([$"- [{Ann} {Bob}]", $"{Quinn} []"], query.ToList().Select(r => $"{Describe(r.Parent)} {Describe(r.Kids)}"));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Collection_is_loaded_beside_a_referenced_entity(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        // The reference is joined, which moves the entity's document. The collection was empty.
        string[] expected = [$"{Ann} {Pat} [{Bob}]", $"{Bob} {Pat} []", $"{Cat} - []"];

        void Check<T>(Func<IQueryable<Kid>, IQueryable<T>> select, Func<T, (Kid Kid, Parent? Parent, List<Kid> Mentored)> read)
        {
            using var db = CreateContext(mode, tracking);
            Assert.Equal(expected, select(db.Kids).ToList().Select(read).OrderBy(r => r.Kid.Id)
                .Select(r => $"{Describe(r.Kid)} {Describe(r.Parent)} {Describe(r.Mentored)}"));
        }

        Check(q => q.Select(k => new { k, k.Parent, Mentored = k.Mentored.ToList() }), r => (r.k, r.Parent, r.Mentored));
        Check(q => q.Select(k => new { Mentored = k.Mentored.ToList(), k, k.Parent }), r => (r.k, r.Parent, r.Mentored));
        Check(q => q.Include(k => k.Parent).Select(k => new { k, Mentored = k.Mentored.ToList() }), r => (r.k, r.k.Parent, r.Mentored));
        Check(q => q.Include(k => k.Parent).Select(k => new { Mentored = k.Mentored.ToList(), k }), r => (r.k, r.k.Parent, r.Mentored));

        // Two references are joined differently from one.
        Check(q => q.Select(k => new { k, k.Parent, k.Mentor, Mentored = k.Mentored.ToList() }), r => (r.k, r.Parent, r.Mentored));
        Check(q => q.Select(k => new { Mentored = k.Mentored.ToList(), k, k.Parent, k.Mentor }), r => (r.k, r.Parent, r.Mentored));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Collection_of_an_entity_of_the_row_is_loaded_alone(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        using var db = CreateContext(mode, tracking);

        Assert.Equal([$"[{Ann} {Bob}]", $"[{Ann} {Bob}]", "[]"], db.Kids.OrderBy(k => k.Id).Select(k => k.Parent!.Kids.ToList()).ToList().Select(Describe));
        Assert.Equal([$"[{Bob}]", "[]"],
            db.Kids.Where(k => k.Parent!.Name == "pat").OrderBy(k => k.Id).Select(k => k.Mentored.ToList()).ToList().Select(Describe));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Collection_of_the_outer_entity_of_a_join_is_loaded(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        string[] expected = [$"{Pat} {Ann} [{Ann} {Bob}]", $"{Pat} {Bob} [{Ann} {Bob}]"];

        using (var db = CreateContext(mode, tracking))
        {
            Assert.Equal(expected, db.Parents.Join(db.Kids, p => p.Id, k => k.ParentId, (p, k) => new { p, k, Kids = p.Kids.ToList() }).ToList()
                .OrderBy(r => r.k.Id).Select(r => $"{Describe(r.p)} {Describe(r.k)} {Describe(r.Kids)}"));
        }

        using (var db = CreateContext(mode, tracking))
        {
            Assert.Equal(expected, db.Parents.Join(db.Kids, p => p.Id, k => k.ParentId, (p, k) => new { Kids = p.Kids.ToList(), p, k }).ToList()
                .OrderBy(r => r.k.Id).Select(r => $"{Describe(r.p)} {Describe(r.k)} {Describe(r.Kids)}"));
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Collection_of_a_referenced_entity_is_loaded(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        // It was empty, unless an Include loaded it too. Cat has no parent: her own ParentId is null, which $lookup matches with a missing key.
        string[] expected = [$"{Ann} [{Ann} {Bob}] p1,p2", $"{Bob} [{Ann} {Bob}] p1,p2", $"{Cat} [] "];

        void Check<T>(Func<IQueryable<Kid>, IQueryable<T>> select, Func<T, (Kid Kid, List<Kid> Siblings, List<Tag> Tags)> read)
        {
            using var db = CreateContext(mode, tracking);
            Assert.Equal(expected, select(db.Kids).ToList().Select(read).OrderBy(r => r.Kid.Id)
                .Select(r => $"{Describe(r.Kid)} {Describe(r.Siblings)} {Describe(r.Tags)}"));
        }

        Check(q => q.Select(k => new { k, k.Parent, Siblings = k.Parent!.Kids.ToList(), k.Parent.Tags }), r => (r.k, r.Siblings, r.Tags));
        Check(q => q.Select(k => new { Siblings = k.Parent!.Kids.ToList(), k.Parent.Tags, k.Parent, k }), r => (r.k, r.Siblings, r.Tags));
        Check(q => q.Select(k => new { k, k.Mentor, k.Parent, Siblings = k.Parent!.Kids.ToList(), k.Parent.Tags }), r => (r.k, r.Siblings, r.Tags));
        Check(q => q.Select(k => new { Siblings = k.Parent!.Kids.ToList(), k.Parent.Tags, k, k.Mentor, k.Parent }), r => (r.k, r.Siblings, r.Tags));

        if (tracking != QueryTrackingBehavior.NoTracking) // EF Core refuses an Include that is a cycle.
        {
            Check(q => q.Include(k => k.Parent).ThenInclude(p => p!.Kids).Select(k => new { k, k.Parent, Siblings = k.Parent!.Kids.ToList(), k.Parent.Tags }),
                r => (r.k, r.Siblings, r.Tags));
            Check(q => q.Include(k => k.Parent).ThenInclude(p => p!.Kids).Select(k => new { Siblings = k.Parent!.Kids.ToList(), k.Parent.Tags, k.Parent, k }),
                r => (r.k, r.Siblings, r.Tags));
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Collection_of_a_referenced_entity_does_not_create_the_entity(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        using var db = CreateContext(mode, tracking);

        // The collection of the same type as the root is looked up by the mentor's key, not the root's.
        Assert.Equal([$"{Ann} - []", $"{Bob} {Ann} [{Bob}]", $"{Cat} - []"],
            db.Kids.Select(k => new { k, Peers = k.Mentor!.Mentored.ToList(), k.Mentor }).ToList().OrderBy(r => r.k.Id)
                .Select(r => $"{Describe(r.k)} {Describe(r.Mentor)} {Describe(r.Peers)}"));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Values_of_a_missing_referenced_entity_are_null_beside_its_collection(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        string[] expected = [$"ann pat 1 rome 4 [{Ann} {Bob}]", $"bob pat 1 rome 4 [{Ann} {Bob}]", "cat - - - - []"];

        using (var db = CreateContext(mode, tracking))
        {
            Assert.Equal(expected, db.Kids.OrderBy(k => k.Id)
                .Select(k => new { k.Name, Parent = k.Parent!.Name, Id = (int?)k.Parent.Id, k.Parent.Home!.City, Floor = (int?)k.Parent.Home.Floor, Siblings = k.Parent.Kids.ToList() }).ToList()
                .Select(r => $"{r.Name} {r.Parent ?? "-"} {r.Id?.ToString() ?? "-"} {r.City ?? "-"} {r.Floor?.ToString() ?? "-"} {Describe(r.Siblings)}"));
        }

        using (var db = CreateContext(mode, tracking))
        {
            // Two references are joined differently from one.
            Assert.Equal(expected, db.Kids.OrderBy(k => k.Id)
                .Select(k => new { Siblings = k.Parent!.Kids.ToList(), k.Mentor, k, Parent = k.Parent!.Name, Id = (int?)k.Parent.Id, k.Parent.Home!.City, Floor = (int?)k.Parent.Home.Floor }).ToList()
                .Select(r => $"{r.k.Name} {r.Parent ?? "-"} {r.Id?.ToString() ?? "-"} {r.City ?? "-"} {r.Floor?.ToString() ?? "-"} {Describe(r.Siblings)}"));
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Owned_entity_of_a_missing_referenced_entity_is_null(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        if (tracking == QueryTrackingBehavior.TrackAll)
        {
            return; // EF Core refuses to track an owned entity without its owner, and the test is about reading it.
        }

        using var db = CreateContext(mode, tracking);

        Assert.Equal([$"{Ann} {Pat} rome", $"{Bob} {Pat} rome", $"{Cat} - -"],
            db.Kids.OrderBy(k => k.Id).Select(k => new { k, k.Parent, k.Parent!.Home }).ToList()
                .Select(r => $"{Describe(r.k)} {Describe(r.Parent)} {r.Home?.City ?? "-"}"));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Values_of_a_missing_referenced_entity_that_cannot_be_null_are_not_defaults(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        void Throws<T>(Func<IQueryable<Kid>, IQueryable<T>> select)
        {
            using var db = CreateContext(mode, tracking);
            Assert.Throws<InvalidOperationException>(() => select(db.Kids).ToList());
            Assert.Equal(2, select(db.Kids.Where(k => k.ParentId != null)).ToList().Count);
        }

        Throws(q => q.Select(k => new { k.Parent!.Id, Siblings = k.Parent.Kids.ToList() }));
        Throws(q => q.Select(k => new { k, k.Mentor, k.Parent!.Id, Siblings = k.Parent.Kids.ToList() }));
        Throws(q => q.Select(k => new { k.Parent!.Home!.Floor, Siblings = k.Parent.Kids.ToList() }));
        Throws(q => q.Select(k => new { k, k.Mentor, k.Parent!.Home!.Floor, Siblings = k.Parent.Kids.ToList() }));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Paging_an_include_does_not_page_the_collection_selected_beside_it(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        void Check<T>(Func<FamilyDbContext, IQueryable<T>> query, Func<T, (string Row, List<Kid> Selected, List<Kid>? Included)> read, string[] selected, string[] included)
        {
            using var db = CreateContext(mode, tracking);
            var rows = query(db).ToList().Select(read).OrderBy(r => r.Row).ToList();

            Assert.Equal(selected, rows.Select(r => Describe(r.Selected)));

            if (tracking == QueryTrackingBehavior.NoTracking) // Otherwise the selected entities are added to the navigation too.
            {
                Assert.Equal(included, rows.Select(r => r.Included is null ? "-" : Describe(r.Included)));
            }
        }

        string[] kids = [$"[{Ann} {Bob}]", "[]"], paged = [$"[{Ann}]", "[]"];
        Check(db => db.Parents.Include(p => p.Kids.OrderBy(k => k.Id).Take(1)).Select(p => new { p, Kids = p.Kids.ToList() }), r => (r.p.Name, r.Kids, r.p.Kids), kids, paged);
        Check(db => db.Parents.Include(p => p.Kids.OrderBy(k => k.Id).Take(1)).Select(p => new { Kids = p.Kids.ToList(), p }), r => (r.p.Name, r.Kids, r.p.Kids), kids, paged);

        // The Include is on the root of a query that joins, and on the inner side of a join.
        string[] mentored = [$"[{Bob}]", "[]", "[]"], skipped = ["[]", "[]", "[]"];
        Check(db => db.Kids.Include(k => k.Mentored.OrderBy(x => x.Id).Skip(1)).Select(k => new { k, k.Parent, Mentored = k.Mentored.ToList() }), r => (r.k.Name, r.Mentored, r.k.Mentored), mentored, skipped);
        Check(db => db.Kids.Include(k => k.Mentored.OrderBy(x => x.Id).Skip(1)).Select(k => new { Mentored = k.Mentored.ToList(), k.Parent, k }), r => (r.k.Name, r.Mentored, r.k.Mentored), mentored, skipped);
        Check(db => db.Parents.Join(db.Kids.Include(k => k.Mentored.OrderBy(x => x.Id).Skip(1)), p => p.Id, k => k.ParentId, (p, k) => new { p, k, Mentored = k.Mentored.ToList() }),
            r => (r.k.Name, r.Mentored, r.k.Mentored), mentored[..2], skipped[..2]);
        Check(db => db.Parents.Join(db.Kids.Include(k => k.Mentored.OrderBy(x => x.Id).Skip(1)), p => p.Id, k => k.ParentId, (p, k) => new { Mentored = k.Mentored.ToList(), k, p }),
            r => (r.k.Name, r.Mentored, r.k.Mentored), mentored[..2], skipped[..2]);

        if (tracking != QueryTrackingBehavior.NoTracking) // EF Core refuses an Include that is a cycle.
        {
            string[] siblings = [$"[{Ann} {Bob}]", $"[{Ann} {Bob}]", "[]"];
            Check(db => db.Kids.Include(k => k.Parent).ThenInclude(p => p!.Kids.OrderBy(x => x.Id).Take(1)).Select(k => new { k, Siblings = k.Parent!.Kids.ToList() }),
                r => (r.k.Name, r.Siblings, r.k.Parent?.Kids), siblings, []);
            Check(db => db.Kids.Include(k => k.Parent).ThenInclude(p => p!.Kids.OrderBy(x => x.Id).Take(1)).Select(k => new { Siblings = k.Parent!.Kids.ToList(), k }),
                r => (r.k.Name, r.Siblings, r.k.Parent?.Kids), siblings, []);
        }
    }

    [Theory]
    [InlineData(QueryTrackingBehavior.TrackAll)]
    [InlineData(QueryTrackingBehavior.NoTracking)]
    [InlineData(QueryTrackingBehavior.NoTrackingWithIdentityResolution)]
    public void Included_collection_beside_its_entity_runs_natively(QueryTrackingBehavior tracking)
    {
        void Check<T>(Func<IQueryable<Parent>, IQueryable<T>> query, Func<T, (Parent Parent, List<Kid>? Selected)> read, string included, bool onlyParentsWithKids = false)
        {
            using var db = CreateContext(MongoQueryProvider.NativeOnly, tracking);
            var rows = query(db.Parents).ToList().Select(read).OrderBy(r => r.Parent.Id).ToList();

            Assert.Equal(onlyParentsWithKids ? [Pat] : [Pat, Quinn], rows.Select(r => Describe(r.Parent)));
            Assert.All(rows, r => Assert.Equal(r.Selected is null ? null : r.Parent.Id == 1 ? $"[{Ann} {Bob}]" : "[]", r.Selected is null ? null : Describe(r.Selected)));

            // Unless each entity read is a new instance, the selected entities are added to the navigation too.
            var expected = tracking == QueryTrackingBehavior.NoTracking || rows[0].Selected is null ? included : $"[{Ann} {Bob}]";
            Assert.Equal(expected, Describe(rows[0].Parent.Kids));
        }

        string all = $"[{Ann} {Bob}]", first = $"[{Ann}]", second = $"[{Bob}]";

        Check(q => q.Include(p => p.Kids).Select(p => new { p, p.Name }), r => (r.p, null), all);
        Check(q => q.Include(p => p.Kids.OrderBy(k => k.Id).Take(1)).Select(p => new { p.Name, p }), r => (r.p, null), first);

        Check(q => q.Include(p => p.Kids).Select(p => new { p, Kids = p.Kids.ToList() }), r => (r.p, r.Kids), all);
        Check(q => q.Include(p => p.Kids).Select(p => new { Kids = p.Kids.ToList(), p.Name, p }), r => (r.p, r.Kids), all);

        // The Include leaves elements out, the selected collection doesn't, whichever is bound first.
        Check(q => q.Include(p => p.Kids.OrderBy(k => k.Id).Take(1)).Select(p => new { p, Kids = p.Kids.ToList() }), r => (r.p, r.Kids), first);
        Check(q => q.Include(p => p.Kids.OrderBy(k => k.Id).Take(1)).Select(p => new { Kids = p.Kids.ToList(), p }), r => (r.p, r.Kids), first);
        Check(q => q.Include(p => p.Kids.OrderBy(k => k.Id).Skip(1)).Select(p => new { p, Kids = p.Kids.ToList() }), r => (r.p, r.Kids), second);
        Check(q => q.Where(p => p.Kids.Any()).Include(p => p.Kids.OrderBy(k => k.Id).Skip(1)).Select(p => new { p, Kids = p.Kids.ToList() }), r => (r.p, r.Kids), second, onlyParentsWithKids: true);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Filter_of_an_include_is_not_applied_to_the_collection_selected_beside_it(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        using var db = CreateContext(mode, tracking);

        Assert.Contains("both with and without a filter", Assert.Throws<InvalidOperationException>(
            () => db.Parents.Include(p => p.Kids.Where(k => k.Id == 1)).Select(p => new { p, Kids = p.Kids.ToList() }).ToList()).Message);
        Assert.Contains("both with and without a filter", Assert.Throws<InvalidOperationException>(
            () => db.Parents.Include(p => p.Kids.Where(k => k.Id == 1)).Select(p => new { Kids = p.Kids.ToList(), p }).ToList()).Message);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Values_are_read_from_the_entity_they_belong_to(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        // A kid and its mentor are of the same type, and so are its parent and its guardian.
        void Check<T>(string[] expected, Func<IQueryable<Kid>, IQueryable<T>> select, Func<T, (Kid Kid, List<Kid> Mentored, string Values)> read)
        {
            using var db = CreateContext(mode, tracking);
            Assert.Equal(expected, select(db.Kids).ToList().Select(read).OrderBy(r => r.Kid.Id).Select(r => $"{Describe(r.Kid)} {Describe(r.Mentored)} {r.Values}"));
        }

        string[] own = [$"{Ann} [{Bob}] oslo ann", $"{Bob} [] - bob", $"{Cat} [] bern cat"];
        Check(own, q => q.Select(k => new { k, k.Parent, k.Home!.City, k.Name, Mentored = k.Mentored.ToList() }), r => (r.k, r.Mentored, $"{r.City ?? "-"} {r.Name}"));
        Check(own, q => q.Select(k => new { Mentored = k.Mentored.ToList(), k.Home!.City, k.Name, k.Parent, k }), r => (r.k, r.Mentored, $"{r.City ?? "-"} {r.Name}"));
        Check(own, q => q.Select(k => new { k, k.Parent, k.Guardian, k.Home!.City, k.Name, Mentored = k.Mentored.ToList() }), r => (r.k, r.Mentored, $"{r.City ?? "-"} {r.Name}"));

        string[] mentors = [$"{Ann} [{Bob}] - -", $"{Bob} [] oslo ann", $"{Cat} [] - -"];
        Check(mentors, q => q.Select(k => new { k, k.Mentor!.Home!.City, k.Mentor.Name, Mentored = k.Mentored.ToList() }), r => (r.k, r.Mentored, $"{r.City ?? "-"} {r.Name ?? "-"}"));
        Check(mentors, q => q.Select(k => new { Mentored = k.Mentored.ToList(), k.Mentor!.Home!.City, k.Mentor.Name, k.Mentor, k }), r => (r.k, r.Mentored, $"{r.City ?? "-"} {r.Name ?? "-"}"));
        Check(mentors, q => q.Select(k => new { k, k.Parent, k.Mentor!.Home!.City, k.Mentor.Name, Mentored = k.Mentored.ToList() }), r => (r.k, r.Mentored, $"{r.City ?? "-"} {r.Name ?? "-"}"));

        Check([$"{Ann} [{Bob}] rome pat quinn", $"{Bob} [] rome pat quinn", $"{Cat} [] - - -"],
            q => q.Select(k => new { k, k.Parent!.Home!.City, k.Parent.Name, Guardian = k.Guardian!.Name, Mentored = k.Mentored.ToList() }),
            r => (r.k, r.Mentored, $"{r.City ?? "-"} {r.Name ?? "-"} {r.Guardian ?? "-"}"));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Values_of_a_referenced_entity_of_a_derived_type_are_read(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        void Check<T>(Func<IQueryable<Kid>, IQueryable<T>> select, Func<T, (Kid Kid, string? Name, int? Tricks, string? City)> read)
        {
            using var db = CreateContext(mode, tracking);
            Assert.Equal(["ann rex 3 graz", "bob - - -", "cat - - -"],
                select(db.Kids).ToList().Select(read).OrderBy(r => r.Kid.Id).Select(r => $"{r.Kid.Name} {r.Name ?? "-"} {r.Tricks?.ToString() ?? "-"} {r.City ?? "-"}"));
        }

        Check(q => q.Select(k => new { k, k.Pet, Mentored = k.Mentored.ToList() }), r => (r.k, r.Pet?.Name, r.Pet?.Tricks, r.Pet?.Kennel?.City));

        Check(q => q.Select(k => new { k, k.Pet!.Name, Tricks = (int?)k.Pet.Tricks, k.Pet.Kennel!.City }), r => (r.k, r.Name, r.Tricks, r.City));
        Check(q => q.Select(k => new { k, k.Pet!.Name, Tricks = (int?)k.Pet.Tricks, k.Pet.Kennel!.City, Mentored = k.Mentored.ToList() }), r => (r.k, r.Name, r.Tricks, r.City));
        Check(q => q.Select(k => new { Mentored = k.Mentored.ToList(), k.Pet!.Name, Tricks = (int?)k.Pet.Tricks, k.Pet.Kennel!.City, k.Parent, k }), r => (r.k, r.Name, r.Tricks, r.City));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Collections_of_different_owners_are_not_mixed_up(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        using (var db = CreateContext(mode, tracking))
        {
            // The owner is two references away.
            Assert.Equal([$"{Ann} []", $"{Bob} [{Ann} {Bob}]", $"{Cat} []"],
                db.Kids.Select(k => new { k, Kids = k.Mentor!.Parent!.Kids.ToList() }).ToList().OrderBy(r => r.k.Id)
                    .Select(r => $"{Describe(r.k)} {Describe(r.Kids)}"));
        }

        using (var db = CreateContext(mode, tracking))
        {
            Assert.Equal([$"{Ann} [{Bob}] []", $"{Bob} [] [{Bob}]", $"{Cat} [] []"],
                db.Kids.Select(k => new { k, Mentored = k.Mentored.ToList(), Peers = k.Mentor!.Mentored.ToList() }).ToList().OrderBy(r => r.k.Id)
                    .Select(r => $"{Describe(r.k)} {Describe(r.Mentored)} {Describe(r.Peers)}"));
        }

        using (var db = CreateContext(mode, tracking))
        {
            Assert.Equal([$"{Ann} [{Bob}] {Bob} []"],
                db.Kids.Join(db.Kids, a => a.Id, b => b.MentorId, (a, b) => new { a, A = a.Mentored.ToList(), b, B = b.Mentored.ToList() }).ToList()
                    .Select(r => $"{Describe(r.a)} {Describe(r.A)} {Describe(r.b)} {Describe(r.B)}"));
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Collection_of_the_inner_entity_of_a_join_is_loaded(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        using (var db = CreateContext(mode, tracking))
        {
            Assert.Equal([$"{Pat} {Ann} [{Bob}]", $"{Pat} {Bob} []"],
                db.Parents.Join(db.Kids, p => p.Id, k => k.ParentId, (p, k) => new { p, k, Mentored = k.Mentored.ToList() }).ToList()
                    .OrderBy(r => r.k.Id).Select(r => $"{Describe(r.p)} {Describe(r.k)} {Describe(r.Mentored)}"));
        }

        using (var db = CreateContext(mode, tracking))
        {
            // Quinn has no kids, so there is no inner entity, but ann and cat have no mentor.
            Assert.Equal([$"{Pat} {Ann} [{Bob}]", $"{Pat} {Bob} []", $"{Quinn} - []"],
                (from p in db.Parents
                 join k in db.Kids on p.Id equals k.ParentId into kids
                 from k in kids.DefaultIfEmpty()
                 select new { p, k, Mentored = k.Mentored.ToList() }).ToList()
                .OrderBy(r => r.p.Id).ThenBy(r => r.k?.Id).Select(r => $"{Describe(r.p)} {Describe(r.k)} {Describe(r.Mentored)}"));
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Collection_is_loaded_when_only_a_filter_or_ordering_reads_a_reference(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        using var db = CreateContext(mode, tracking);

        Assert.Equal([$"ann [{Bob}]", "bob []"],
            db.Kids.Where(k => k.Parent!.Name == "pat").Select(k => new { k.Name, Mentored = k.Mentored.ToList() }).ToList()
                .OrderBy(r => r.Name).Select(r => $"{r.Name} {Describe(r.Mentored)}"));
        Assert.Equal(["cat []", $"ann [{Bob}]", "bob []"],
            db.Kids.OrderBy(k => k.Parent!.Name).ThenBy(k => k.Id).Select(k => new { k.Name, Mentored = k.Mentored.ToList() }).ToList()
                .Select(r => $"{r.Name} {Describe(r.Mentored)}"));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Query_filter_of_the_collection_is_not_ignored_beside_a_reference(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        using var db = new FamilyDbContext(database, Seed(), mode, tracking, mb => mb.Entity<Kid>().HasQueryFilter(k => k.Name != "bob"));

        Assert.Contains("could not be translated", Assert.Throws<InvalidOperationException>(
            () => db.Kids.Select(k => new { k, k.Parent, Mentored = k.Mentored.ToList() }).ToList()).Message);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Collection_whose_elements_own_nothing_is_loaded(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        static string Names(IEnumerable<Kid> kids) => string.Join(",", kids.OrderBy(k => k.Id).Select(k => k.Name));

        using var db = new FamilyDbContext(database, Seed(), mode, tracking, mb => mb.Entity<Kid>().Ignore(k => k.Home).Ignore(k => k.Tags));

        Assert.Equal(["pat ann,bob", "quinn "],
            db.Parents.Select(p => new { p, Kids = p.Kids.ToList() }).ToList()
                .OrderBy(r => r.p.Id).Select(r => $"{r.p.Name} {Names(r.Kids)}"));
        Assert.Equal(["ann pat bob", "bob pat ", "cat - "],
            db.Kids.Select(k => new { k, k.Parent, Mentored = k.Mentored.ToList() }).ToList()
                .OrderBy(r => r.k.Id).Select(r => $"{r.k.Name} {r.Parent?.Name ?? "-"} {Names(r.Mentored)}"));
        Assert.Equal(["ann ann,bob", "bob ann,bob", "cat "],
            db.Kids.Select(k => new { k.Name, Siblings = k.Parent!.Kids.ToList() }).ToList()
                .OrderBy(r => r.Name).Select(r => $"{r.Name} {Names(r.Siblings)}"));
        Assert.Equal(["pat ann ann,bob", "pat bob ann,bob"],
            db.Parents.Join(db.Kids, p => p.Id, k => k.ParentId, (p, k) => new { p, k, Kids = p.Kids.ToList() }).ToList()
                .OrderBy(r => r.k.Id).Select(r => $"{r.p.Name} {r.k.Name} {Names(r.Kids)}"));
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Saving_the_entities_keeps_their_stored_data(MongoQueryProvider mode)
    {
        Func<FamilyDbContext, IQueryable<object>>[] queries =
        [
            db => db.Parents.Select(p => new { p, Kids = p.Kids.ToList() }),
            db => db.Parents.Select(p => new { Kids = p.Kids.ToList(), p }),
            db => db.Parents.Include(p => p.Kids).Select(p => new { p.Name, p, Kids = p.Kids.ToList() }),
            db => db.Parents.Select(p => new { p, p.Home, p.Tags }),
            db => db.Kids.Select(k => new { k, Mentored = k.Mentored.ToList() }),
            db => db.Kids.Select(k => new { k, k.Parent, Mentored = k.Mentored.ToList() }),
            db => db.Kids.Include(k => k.Parent).Select(k => new { k, Mentored = k.Mentored.ToList() }),
            db => db.Kids.Select(k => new { k, k.Parent, Siblings = k.Parent!.Kids.ToList() }),
            db => db.Parents.Join(db.Kids, p => p.Id, k => k.ParentId, (p, k) => new { p, k, Kids = p.Kids.ToList(), Mentored = k.Mentored.ToList() })
        ];

        foreach (var query in queries)
        {
            var suffix = Seed();
            var expected = Stored(suffix);
            using (var db = new FamilyDbContext(database, suffix, mode, QueryTrackingBehavior.TrackAll))
            {
                Assert.NotEmpty(query(db).ToList());
                var loaded = db.ChangeTracker.Entries().Where(e => !e.Metadata.IsOwned()).ToList();
                Assert.NotEmpty(loaded);
                foreach (var entry in loaded)
                {
                    var name = entry.Property("Name");
                    name.CurrentValue += "!";
                    expected.Single(d => d["Name"] == (string)name.OriginalValue!)["Name"] = (string)name.CurrentValue!;
                }

                db.SaveChanges();
            }

            Assert.Equal(expected.Select(d => d.ToJson()), Stored(suffix).Select(d => d.ToJson()));
        }
    }

    private BsonDocument[] Stored(string suffix)
        => new[] { "parents", "kids" }.SelectMany(c => database.MongoDatabase.GetCollection<BsonDocument>(c + suffix)
            .Find(FilterDefinition<BsonDocument>.Empty).Sort("{ _id: 1 }").ToList()).ToArray();
}
