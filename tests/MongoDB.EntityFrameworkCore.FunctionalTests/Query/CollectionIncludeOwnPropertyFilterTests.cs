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

using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A filter on an included collection, the user's (<c>Include(o => o.Kids.Where(..))</c>) or the included type's <c>HasQueryFilter</c>, is a
/// <c>$match</c> in the <c>$lookup</c>'s pipeline (#228). The expected ids of the null handling tests are what EF Core's in-memory provider
/// returns for the same data. What is still refused is in <see cref="CollectionIncludeFilterTests"/>.
/// </summary>
[XUnitCollection("QueryTests")]
public class CollectionIncludeOwnPropertyFilterTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Owner
    {
        public int Id { get; set; }
        public List<Kid> Kids { get; set; } = [];
        public List<Pet> Pets { get; set; } = [];
        public List<Dog> Dogs { get; set; } = [];
    }

    public class Kid
    {
        public int Id { get; set; }
        public int Age { get; set; }
        public string? Name { get; set; }
        public bool Active { get; set; }
        public int? Score { get; set; }
        public int? OwnerId { get; set; }
        public Badge? Badge { get; set; }
        public List<Sticker> Stickers { get; set; } = [];
        public List<Toy> Toys { get; set; } = [];
        public int? MentorId { get; set; }
        public Kid? Mentor { get; set; }
        public List<Kid> Students { get; set; } = [];
    }

    public class Badge
    {
        public int Level { get; set; }
    }

    public class Sticker
    {
        public string Text { get; set; } = "";
    }

    public class Toy
    {
        public int Id { get; set; }
        public int Price { get; set; }
        public int? KidId { get; set; }
    }

    public class Pet
    {
        public int Id { get; set; }
        public int Age { get; set; }
        public int? OwnerId { get; set; }
    }

    public class Dog : Pet;

    public class Cat : Pet;

    public class FilterDbContext(TemporaryDatabaseFixture database, string suffix, MongoQueryProvider mode, string model = "")
        : DbContext(new DbContextOptionsBuilder<FilterDbContext>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, b => b.UseQueryProvider(mode))
            .ReplaceService<IModelCacheKeyFactory, KeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options)
    {
        // Contexts that agree on these share a model and the cached query, so only a parameter can tell their filters apart.
        public (string, string) Key => (suffix, model);

        public int MinAge { get; init; }
        public int MinPrice { get; init; }

        public DbSet<Owner> Owners { get; set; } = null!;
        public DbSet<Kid> Kids { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder mb)
        {
            mb.Entity<Owner>(o =>
            {
                o.ToCollection("owners" + suffix);
                o.HasMany(x => x.Kids).WithOne().HasForeignKey(x => x.OwnerId);
                o.HasMany(x => x.Pets).WithOne().HasForeignKey(x => x.OwnerId);
                o.HasMany(x => x.Dogs).WithOne().HasForeignKey("DogOwnerId");
            });
            mb.Entity<Kid>(k =>
            {
                k.ToCollection("kids" + suffix);
                k.OwnsOne(x => x.Badge);
                k.OwnsMany(x => x.Stickers);
                k.HasMany(x => x.Toys).WithOne().HasForeignKey(x => x.KidId);
                k.HasMany(x => x.Students).WithOne(x => x.Mentor).HasForeignKey(x => x.MentorId);
                if (model.Contains("KidAge"))
                {
                    k.HasQueryFilter(x => x.Age >= MinAge);
                }
            });
            mb.Entity<Toy>(t =>
            {
                t.ToCollection("toys" + suffix);
                if (model.Contains("ToyPrice"))
                {
                    t.HasQueryFilter(x => x.Price >= MinPrice);
                }
            });
            mb.Entity<Pet>(p =>
            {
                p.ToCollection("pets" + suffix);
                p.HasDiscriminator<string>("_t").HasValue<Pet>("Pet").HasValue<Dog>("Dog").HasValue<Cat>("Cat");
            });
        }

        private sealed class KeyFactory : IModelCacheKeyFactory
        {
            public object Create(DbContext context, bool designTime)
                => (typeof(FilterDbContext), ((FilterDbContext)context).Key, designTime);
        }
    }

    public static readonly TheoryData<MongoQueryProvider, bool> Modes = new()
    {
        { MongoQueryProvider.NativeOnly, true }, { MongoQueryProvider.NativeOnly, false },
        { MongoQueryProvider.Native, true }, { MongoQueryProvider.Native, false }
    };

    // Owner 1 has kids 1-5 and owner 2 has kid 6. Kid 1 mentors 2 and 3, and kid 2 mentors 1.
    // Most tests only read, so they share one set of collections. The tests of a class run one at a time.
    private static string? _sharedData;

    private string SharedData() => _sharedData ??= Seed();

    private string Seed()
    {
        var suffix = "_" + Guid.NewGuid().ToString("N")[..8];
        var db = database.MongoDatabase;

        void Insert(string collection, params BsonDocument[] documents)
            => db.GetCollection<BsonDocument>(collection + suffix).InsertMany(documents);

        BsonDocument Kid(int id, int owner, int age, string? name, bool active, int? score, int? mentor) => new()
        {
            { "_id", id }, { "Age", age }, { "Name", (BsonValue?)name ?? BsonNull.Value }, { "Active", active },
            { "Score", (BsonValue?)score ?? BsonNull.Value }, { "OwnerId", owner }, { "MentorId", (BsonValue?)mentor ?? BsonNull.Value },
            { "Badge", id == 4 ? BsonNull.Value : new BsonDocument("Level", id) },
            { "Stickers", new BsonArray { new BsonDocument("Text", "s" + id) } }
        };

        BsonDocument Toy(int id, int price, int kid) => new() { { "_id", id }, { "Price", price }, { "KidId", kid } };
        BsonDocument Pet(int id, int age, string type) => new() { { "_id", id }, { "Age", age }, { "OwnerId", 1 }, { "DogOwnerId", 1 }, { "_t", type } };

        Insert("owners", new BsonDocument("_id", 1), new BsonDocument("_id", 2));
        Insert("kids",
            Kid(1, 1, 5, "north", true, 3, 2), Kid(2, 1, 9, null, false, null, 1), Kid(3, 1, 7, "x", true, 1, 1),
            Kid(4, 1, 3, null, false, null, null), Kid(5, 1, 1, "y", true, 9, null), Kid(6, 2, 8, "z", true, 2, null));
        Insert("toys", Toy(1, 10, 1), Toy(2, 20, 1), Toy(3, 30, 2), Toy(4, 5, 3), Toy(5, 50, 3), Toy(6, 60, 6));
        Insert("pets", Pet(1, 5, "Dog"), Pet(2, 9, "Dog"), Pet(3, 9, "Cat"));
        return suffix;
    }

    private static string Ids(Owner owner) => string.Join(" ", owner.Kids.Select(k => k.Id));

    private static string IdsAndToys(Owner owner)
        => string.Join(" ", owner.Kids.Select(k => $"{k.Id}[{string.Join(",", k.Toys.Select(t => t.Id))}]"));

    private static List<Owner> Load(IQueryable<Owner> query, bool tracked)
        => (tracked ? query : query.AsNoTracking()).OrderBy(o => o.Id).ToList();

    [Theory]
    [MemberData(nameof(Modes))]
    public void User_filter_is_applied_with_a_constant_and_a_captured_value(MongoQueryProvider mode, bool tracked)
    {
        using var db = new FilterDbContext(database, SharedData(), mode);
        var minAge = 6;

        Assert.Equal(["2 3", "6"], Load(db.Owners.Include(o => o.Kids.Where(k => k.Age > 6)), tracked).Select(Ids));
        db.ChangeTracker.Clear();
        Assert.Equal(["2 3", "6"], Load(db.Owners.Include(o => o.Kids.Where(k => k.Age > minAge)), tracked).Select(Ids));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void User_filter_reads_a_captured_value_on_every_execution(MongoQueryProvider mode, bool tracked)
    {
        var suffix = SharedData();

        string Run(int minAge)
        {
            using var db = new FilterDbContext(database, suffix, mode);
            return Ids(Load(db.Owners.Include(o => o.Kids.Where(k => k.Age > minAge)), tracked)[0]);
        }

        Assert.Equal("2 3", Run(6));
        Assert.Equal("2", Run(8));
        Assert.Equal("1 2 3 4 5", Run(0));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Compiled_query_reads_its_argument_on_every_execution(MongoQueryProvider mode, bool tracked)
    {
        using var db = new FilterDbContext(database, SharedData(), mode);
        db.ChangeTracker.QueryTrackingBehavior = tracked ? QueryTrackingBehavior.TrackAll : QueryTrackingBehavior.NoTracking;
        var query = EF.CompileQuery((FilterDbContext c, int minAge)
            => c.Owners.OrderBy(o => o.Id).Include(o => o.Kids.Where(k => k.Age > minAge)));

        Assert.Equal("2 3", Ids(query(db, 6).ToList()[0]));
        db.ChangeTracker.Clear();
        Assert.Equal("2", Ids(query(db, 8).ToList()[0]));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Query_filter_reads_each_contexts_value(MongoQueryProvider mode, bool tracked)
    {
        var suffix = SharedData();

        string Run(int minAge)
        {
            using var db = new FilterDbContext(database, suffix, mode, "KidAge") { MinAge = minAge };
            return Ids(Load(db.Owners.Include(o => o.Kids), tracked)[0]);
        }

        Assert.Equal("1 2 3", Run(5));
        Assert.Equal("2", Run(9));
        Assert.Equal("1 2 3 4 5", Run(0));

        using var unfiltered = new FilterDbContext(database, suffix, mode, "KidAge") { MinAge = 9 };
        Assert.Equal("1 2 3 4 5", Ids(Load(unfiltered.Owners.IgnoreQueryFilters().Include(o => o.Kids), tracked)[0]));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void User_filter_and_query_filter_are_both_applied(MongoQueryProvider mode, bool tracked)
    {
        using var db = new FilterDbContext(database, SharedData(), mode, "KidAge") { MinAge = 5 };
        Assert.Equal("1 3", Ids(Load(db.Owners.Include(o => o.Kids.Where(k => k.Active)), tracked)[0]));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Filter_runs_where_it_is_written_relative_to_ordering_and_paging(MongoQueryProvider mode, bool tracked)
    {
        using var db = new FilterDbContext(database, SharedData(), mode);
        var minAge = 4;

        void AssertIds(string expected, IQueryable<Owner> query)
        {
            Assert.Equal(expected, Ids(Load(query, tracked)[0]));
            db.ChangeTracker.Clear();
        }

        // By age: 5 (1), 4 (3), 1 (5), 3 (7), 2 (9).
        AssertIds("1 3", db.Owners.Include(o => o.Kids.Where(k => k.Age > minAge).OrderBy(k => k.Age).Take(2)));
        AssertIds("3 2", db.Owners.Include(o => o.Kids.Where(k => k.Age > minAge).OrderBy(k => k.Age).Skip(1).Take(2)));
        AssertIds("2 3", db.Owners.Include(o => o.Kids.OrderByDescending(k => k.Age).Where(k => k.Age > minAge).Take(2)));

        // Written after the paging, it filters the page.
        AssertIds("1", db.Owners.Include(o => o.Kids.OrderBy(k => k.Age).Take(3).Where(k => k.Age > minAge)));
        AssertIds("1 3", db.Owners.Include(o => o.Kids.OrderBy(k => k.Age).Skip(1).Take(3).Where(k => k.Age > minAge)));
        AssertIds("3 2", db.Owners.Include(o => o.Kids.OrderBy(k => k.Age).Skip(3).Where(k => k.Age > minAge)));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Query_filter_runs_before_paging(MongoQueryProvider mode, bool tracked)
    {
        using var db = new FilterDbContext(database, SharedData(), mode, "KidAge") { MinAge = 4 };
        Assert.Equal("1 3", Ids(Load(db.Owners.Include(o => o.Kids.OrderBy(k => k.Age).Take(2)), tracked)[0]));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Filter_on_a_nested_collection_is_applied(MongoQueryProvider mode, bool tracked)
    {
        var suffix = SharedData();

        string Run(int minAge, int minPrice)
        {
            using var db = new FilterDbContext(database, suffix, mode);
            return IdsAndToys(Load(
                db.Owners.Include(o => o.Kids.Where(k => k.Age > minAge).OrderBy(k => k.Id))
                    .ThenInclude(k => k.Toys.Where(t => t.Price > minPrice).OrderBy(t => t.Id)), tracked)[0]);
        }

        Assert.Equal("1[2] 2[3] 3[5]", Run(4, 15));
        Assert.Equal("2[3] 3[4,5]", Run(6, 0));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Filter_only_on_a_nested_collection_is_applied(MongoQueryProvider mode, bool tracked)
    {
        var suffix = SharedData();

        string Run(int minPrice)
        {
            using var db = new FilterDbContext(database, suffix, mode, "ToyPrice") { MinPrice = minPrice };
            var result = IdsAndToys(Load(db.Owners.Include(o => o.Kids).ThenInclude(k => k.Toys), tracked)[0]);

            // The rest of the query reads the same elements, with or without the nested filter.
            db.ChangeTracker.Clear();
            Assert.Equal(result, IdsAndToys(Assert.Single(
                Load(db.Owners.Where(o => o.Kids.Count == 5).Include(o => o.Kids).ThenInclude(k => k.Toys), tracked))));
            db.ChangeTracker.Clear();
            Assert.Empty(Load(db.Owners.Where(o => o.Kids.Count == 4).Include(o => o.Kids).ThenInclude(k => k.Toys), tracked));
            return result;
        }

        Assert.Equal("1[2] 2[3] 3[5] 4[] 5[]", Run(15));
        Assert.Equal("1[] 2[] 3[5] 4[] 5[]", Run(40));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Filter_on_a_self_reference_is_applied(MongoQueryProvider mode, bool tracked)
    {
        using var db = new FilterDbContext(database, SharedData(), mode);
        var minAge = 8;
        IQueryable<Kid> query = db.Kids.Where(k => k.Id == 1)
            .Include(k => k.Students.Where(s => s.Age < minAge)).ThenInclude(s => s.Toys);
        var kid = (tracked ? query : query.AsNoTracking()).Single();

        Assert.Equal([3], kid.Students.Select(k => k.Id));
        Assert.Equal([4, 5], kid.Students.Single().Toys.Select(t => t.Id).Order());
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Filter_on_a_derived_type_is_applied_with_its_discriminator(MongoQueryProvider mode, bool tracked)
    {
        using var db = new FilterDbContext(database, SharedData(), mode);
        var minAge = 6;
        Assert.Equal([2], Load(db.Owners.Include(o => o.Dogs.Where(d => d.Age > minAge)), tracked)[0].Dogs.Select(d => d.Id));
        Assert.Equal([2, 3], Load(db.Owners.Include(o => o.Pets.Where(d => d.Age > minAge)), tracked: false)[0].Pets.Select(d => d.Id));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Filter_on_a_collection_included_through_a_reference_is_applied(MongoQueryProvider mode, bool tracked)
    {
        using var db = new FilterDbContext(database, SharedData(), mode);
        var minPrice = 15;

        string Describe(IQueryable<Kid> query)
        {
            db.ChangeTracker.Clear();
            return string.Join(", ", (tracked ? query : query.AsNoTracking()).Where(k => k.Id < 5).OrderBy(k => k.Id).ToList()
                .Select(k => $"{k.Id}:{(k.Mentor == null ? "-" : string.Join(" ", k.Mentor.Toys.Select(t => t.Id)))}"));
        }

        var kids = db.Kids.Include(k => k.Mentor);
        Assert.Equal("1:3, 2:1 2, 3:1 2, 4:-", Describe(kids.ThenInclude(m => m!.Toys)));
        Assert.Equal("1:3, 2:2, 3:2, 4:-", Describe(kids.ThenInclude(m => m!.Toys.Where(t => t.Price > minPrice))));
        Assert.Equal("1:3, 2:2, 3:2, 4:-", Describe(kids.ThenInclude(m => m!.Toys.OrderByDescending(t => t.Price).Take(1))));
        Assert.Equal("1:, 2:1, 3:1, 4:-", Describe(kids.ThenInclude(m => m!.Toys.Where(t => t.Price < 25).OrderBy(t => t.Price).Take(1))));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Included_entities_keep_their_owned_types(MongoQueryProvider mode, bool tracked)
    {
        var suffix = Seed();
        var level = 1;
        using (var db = new FilterDbContext(database, suffix, mode))
        {
            // The badge is read by the filter too, and kid 4 has none.
            var kids = Load(db.Owners.Include(o => o.Kids.Where(k => k.Badge!.Level > level)), tracked)[0].Kids;
            Assert.Equal(["2:2 s2", "3:3 s3", "5:5 s5"], kids.Select(k => $"{k.Id}:{k.Badge!.Level} {k.Stickers.Single().Text}"));

            if (!tracked)
            {
                return;
            }

            kids[0].Age = 10;
            db.SaveChanges();
        }

        var stored = database.MongoDatabase.GetCollection<BsonDocument>("kids" + suffix).Find(new BsonDocument("_id", 2)).Single();
        Assert.Equal(10, stored["Age"].AsInt32);
        Assert.Equal(2, stored["Badge"]["Level"].AsInt32);
        Assert.Equal("s2", stored["Stickers"][0]["Text"].AsString);
        Assert.DoesNotContain(stored.Names, n => n.StartsWith("_lookup_", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Filter_does_not_change_what_the_rest_of_the_query_reads(MongoQueryProvider mode, bool tracked)
    {
        // The root's own operators read the whole collection, whatever the Include keeps of it.
        using var db = new FilterDbContext(database, SharedData(), mode);
        var minAge = 6;

        void AssertIds(IQueryable<Owner> query)
        {
            Assert.Equal(["2 3"], Load(query, tracked).Select(Ids));
            db.ChangeTracker.Clear();
        }

        AssertIds(db.Owners.Where(o => o.Kids.Count > 4).Include(o => o.Kids.Where(k => k.Age > minAge)));
        AssertIds(db.Owners.Where(o => o.Kids.Any(k => k.Age < 2)).Include(o => o.Kids.Where(k => k.Age > minAge)));
        AssertIds(db.Owners.Where(o => o.Kids.Sum(k => k.Age) == 25).Include(o => o.Kids.Where(k => k.Age > minAge)));
        AssertIds(db.Owners.Include(o => o.Kids.Where(k => k.Age > minAge)).Where(o => o.Kids.Count() == 5));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Filter_is_applied_by_other_ways_to_run_the_query(MongoQueryProvider mode, bool tracked)
    {
        using var db = new FilterDbContext(database, SharedData(), mode);
        db.ChangeTracker.QueryTrackingBehavior = tracked ? QueryTrackingBehavior.TrackAll : QueryTrackingBehavior.NoTracking;
        var minAge = 6;
        var query = db.Owners.Include(o => o.Kids.Where(k => k.Age > minAge));

        Assert.Equal("2 3", Ids(await query.FirstAsync(o => o.Id == 1, TestContext.Current.CancellationToken)));
        db.ChangeTracker.Clear();
        Assert.Equal("2 3", Ids(query.OrderBy(o => o.Id).First()));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Null_handling_of_an_own_property_matches_the_in_memory_provider(MongoQueryProvider mode, bool tracked)
    {
        var suffix = SharedData();
        string? noName = null;
        var names = new[] { "north", null };

        AssertFilters(suffix, mode, tracked,
        [
            ("1 2 3 4 5", k => k.Id > 0),
            ("2 4", k => k.Name == null),
            ("2 4", k => k.Name == noName),
            ("1 3 5", k => k.Name != noName),
            ("2 3 4 5", k => k.Name != "north"),
            ("1", k => k.Name!.StartsWith("n")),
            ("3 5", k => !k.Name!.StartsWith("n")),
            ("3 5", k => !(k.Name!.StartsWith("n") || k.Age > 100)),
            ("2 3 4 5", k => !(k.Name!.StartsWith("n") && k.Age < 100) || k.Name == null),
            ("4 5", k => !(k.Name!.StartsWith("n") || k.Age > 5)  || k.Id == 4),
            ("1", k => k.Name!.Length > 4),
            ("2 3 4 5", k => !(k.Name!.Length > 4)),
            ("3", k => k.Score < 2),
            ("1 2 4 5", k => !(k.Score < 2)),
            ("2 4", k => k.Score == null),
            ("1 3 5", k => k.Score.HasValue),
            ("1 2 4", k => names.Contains(k.Name)),
            ("3 5", k => !names.Contains(k.Name)),
            ("2 4", k => !k.Active),
            ("2 4", k => k.Active == false),
            ("2 3 5", k => k.Badge!.Level > 1),
            ("1 4", k => !(k.Badge!.Level > 1)),
            ("4", k => k.Badge == null),
            ("3", k => k.Stickers.Any(s => s.Text == "s3")),
            ("1 2 4 5", k => !k.Stickers.Any(s => s.Text == "s3")),
            ("1 4 5", k => k.Age == 9 ? k.Active : k.Age < 6),
            ("2 3 4", k => k.Name!.StartsWith("n") ? k.Age > 100 : k.Age > 1),
            ("1 2 3 5", k => !(k.Name!.StartsWith("n") && k.Age < 5)),
            ("3 5", k => k.Name!.StartsWith("n") == false),
            ("2 3 4 5", k => k.Name!.StartsWith("n") != true),
            ("3 5", k => !k.Name!.Contains("o")),
            ("2 3 4 5", k => !k.Name!.Equals("north")),
            ("2 3 4 5", k => !EF.Functions.Like(k.Name!, "n%")),
            ("1 3 5", k => !string.IsNullOrEmpty(k.Name)),
            ("5", k => k.Score > k.Age),
            ("1 2 3 4", k => !(k.Score > k.Age)),
            ("1 2 3 4 5", k => k.Score != k.Age),
            ("2 3 4 5", k => !k.Age.ToString().StartsWith("5"))
        ]);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Null_handling_of_a_missing_owned_reference_matches_the_in_memory_provider(MongoQueryProvider mode, bool tracked)
        // Kid 4 has no badge. MongoDB sorts a missing value below every number.
        => AssertFilters(SharedData(), mode, tracked,
        [
            ("1 2 3", k => k.Badge!.Level < k.Age),
            ("1 2 3", k => k.Badge!.Level <= k.Age),
            ("1 2 3", k => k.Age > k.Badge!.Level),
            ("4 5", k => !(k.Badge!.Level < k.Age)),
            ("1 2 3 4 5", k => k.Badge!.Level != k.Age),
            ("1 2 3", k => k.Badge!.Level + 1 < 5),
            ("4 5", k => !(k.Badge!.Level + 1 < 5)),
            ("1 5", k => k.Badge!.Level + k.Age < 9),
            ("4", k => k.Badge!.Level == k.Score),
            ("1 2 3 5", k => k.Badge!.Level != k.Score),
            ("3 4", k => k.Badge!.Level > k.Score || k.Id == 4),
            ("1", k => k.Badge!.Level.ToString().StartsWith("1")),
            ("2 3 5", k => !k.Badge!.Level.ToString().StartsWith("1"))
        ]);

    private void AssertFilters(
        string suffix, MongoQueryProvider mode, bool tracked, (string Expected, Expression<Func<Kid, bool>> Filter)[] cases)
    {
        var mismatches = new List<string>();
        foreach (var (expected, filter) in cases)
        {
            string actual;
            try
            {
                using var db = new FilterDbContext(database, suffix, mode);
                Expression<Func<Owner, IEnumerable<Kid>>> kids = o => o.Kids;
                var where = Expression.Call(typeof(Enumerable), nameof(Enumerable.Where), [typeof(Kid)], kids.Body, filter);
                var include = Expression.Lambda<Func<Owner, IEnumerable<Kid>>>(where, kids.Parameters);
                actual = string.Join(" ", Load(db.Owners.Include(include), tracked)[0].Kids.Select(k => k.Id).Order());
            }
            catch (Exception e)
            {
                actual = e.GetType().Name + ": " + e.Message.Split('\n')[0];
            }

            if (actual != expected)
            {
                mismatches.Add($"{filter.Body}: expected [{expected}] but got [{actual}]");
            }
        }

        Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
    }
}
