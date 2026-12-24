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
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A non-nullable value of an optional reference navigation (<c>o.Customer!.Rank</c>). When the reference isn't there, there is no value, so the query
/// throws like <see cref="Nullable{T}.Value"/> of a null, as relational providers do (#244). A customer that is there but omits the field is a different case: it reads
/// <c>default</c>, as driver-LINQ's <c>$project</c> push-down did (D-F10); an explicit null throws, except a <c>bool</c>, which the driver's
/// <c>BooleanSerializer</c> reads as false. The expectations for driver-LINQ, which answers <c>default</c> in both cases, were checked against canonical
/// main (upstream/main dec7e26f, EF10 probe).
/// </summary>
public class NativeJoinScopeMissingScalarTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    private enum Level
    {
        Low,
        High
    }

    private class Region
    {
        public int Id { get; set; }
        public int Size { get; set; }
    }

    private class Customer
    {
        public int Id { get; set; }
        public int Rank { get; set; }
        public List<int> Nums { get; set; } = [];
        public bool Flag { get; set; }
        public Level Level { get; set; }
        public DateTime Since { get; set; }
        public int? RegionId { get; set; }
        public Region? Region { get; set; }
    }

    private class Dto
    {
        public int Rank { get; set; }
    }

    private class Order
    {
        public int Id { get; set; }
        public int? CustomerId { get; set; }
        public Customer? Customer { get; set; }
    }

    private const string Throws = "throws";
    private const string Unmatched = "unmatched";

    // Row sets: unmatched (12: null FK), matched explicit null (13), matched missing (14), well-formed + unmatched.
    private static readonly int[][] RowSets = [[12], [13], [14], [10, 11, 12]];

    private static readonly Dictionary<string, (Func<IQueryable<Order>, string> Run, string[] Native, string[] DriverLinq)> MissingElementShapes = new()
    {
        ["bare_rank"] = (q => Join(q.OrderBy(o => o.Id).Select(o => o.Customer!.Rank)),
            [Unmatched, Unmatched, "0", Unmatched], ["0", Throws, "0", "5,7,0"]),
        ["anon_rank"] = (q => Join(q.OrderBy(o => o.Id).Select(o => new { o.Id, R = o.Customer!.Rank }).AsEnumerable()
            .Select(a => $"{a.Id}:{a.R}")), [Unmatched, Unmatched, "14:0", Unmatched], ["12:0", Throws, "14:0", "10:5,11:7,12:0"]),
        ["bare_flag"] = (q => Join(q.OrderBy(o => o.Id).Select(o => o.Customer!.Flag)),
            [Unmatched, "False", "False", Unmatched], ["False", "False", "False", "True,False,False"]),
        ["anon_flag"] = (q => Join(q.OrderBy(o => o.Id).Select(o => new { o.Id, F = o.Customer!.Flag }).AsEnumerable()
            .Select(a => $"{a.Id}:{a.F}")), [Unmatched, "13:False", "14:False", Unmatched],
            ["12:False", "13:False", "14:False", "10:True,11:False,12:False"]),
        // An order without a customer is skipped, as by SQL's MIN and MAX.
        ["select_min"] = (q => q.Select(o => o.Customer!.Rank).Min().ToString(), [Unmatched, Unmatched, "0", "5"], ["0", Throws, "0", "0"]),
        ["select_max"] = (q => q.Select(o => o.Customer!.Rank).Max().ToString(), [Unmatched, Unmatched, "0", "7"], ["0", Throws, "0", "7"]),
        ["distinct_min"] = (q => q.Select(o => o.Customer!.Rank).Distinct().Min().ToString(), [Unmatched, Unmatched, "0", "5"], ["0", Throws, "0", "0"]),
    };

    public static TheoryData<string> MissingElementShapeNames => [.. MissingElementShapes.Keys];

    [Theory]
    [MemberData(nameof(MissingElementShapeNames))]
    public void Join_scope_scalar_over_a_missing_or_null_element(string shape)
    {
        var (run, native, driverLinq) = MissingElementShapes[shape];
        var prefix = Seed();

        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native, MongoQueryProvider.DriverLinq })
        {
            var expected = mode == MongoQueryProvider.DriverLinq ? driverLinq : native;
            var actual = RowSets.Select(ids => Run(prefix, mode, run, ids)).ToList();

            Assert.True(expected.SequenceEqual(actual), $"{mode}: expected [{string.Join("; ", expected)}], got [{string.Join("; ", actual)}]");
        }
    }

    // Order 12 has no customer, 15 refers to one that doesn't exist, 10 has one; 14's omits every field and has no region.
    private static readonly Dictionary<string, (Func<IQueryable<Order>, string> Run, string Matched, string MissingElement)> UnmatchedShapes = new()
    {
        ["key"] = (q => Join(q.Select(o => o.Customer!.Id)), "1", "4"),
        ["wrapped_key"] = (q => Join(q.Select(o => new { A = o.Id, B = o.Customer!.Id }).AsEnumerable().Select(a => a.B)), "1", "4"),
        ["order_and_rank"] = (q => Join(q.Select(o => new { o.Customer!.Rank, o }).AsEnumerable().Select(a => $"{a.o.Id}:{a.Rank}")), "10:5", Throws),
        ["order_and_key"] = (q => Join(q.Select(o => new { o, o.Customer!.Id }).AsEnumerable().Select(a => $"{a.o.Id}:{a.Id}")), "10:1", Throws),
        ["order_and_rank_untracked"] = (q => Join(q.AsNoTracking().Select(o => new { o, o.Customer!.Rank }).AsEnumerable()
            .Select(a => $"{a.o.Id}:{a.Rank}")), "10:5", Throws),
        ["customer_and_rank"] = (q => Join(q.Select(o => new { o.Customer, o.Customer!.Rank }).AsEnumerable()
            .Select(a => $"{a.Customer!.Id}:{a.Rank}")), "1:5", Throws),
        ["enum"] = (q => Join(q.Select(o => new { o.Customer!.Level }).AsEnumerable().Select(a => a.Level)), "High", "Low"),
        ["date"] = (q => Join(q.Select(o => new { o.Customer!.Since }).AsEnumerable().Select(a => a.Since.Year)), "2020", "1"),
        ["member_init"] = (q => Join(q.Select(o => new Dto { Rank = o.Customer!.Rank }).AsEnumerable().Select(a => a.Rank)), "5", "0"),
        ["array"] = (q => Join(q.Select(o => new[] { o.Id, o.Customer!.Rank }).AsEnumerable().Select(a => a[1])), "5", "0"),
        ["twice"] = (q => Join(q.Select(o => new { A = o.Customer!.Rank, B = o.Customer.Rank }).AsEnumerable().Select(a => $"{a.A}:{a.B}")), "5:5", "0:0"),
        ["widened"] = (q => Join(q.Select(o => new { V = (long)o.Customer!.Rank }).AsEnumerable().Select(a => a.V)), "5", Throws),
        ["conditional_branch"] = (q => Join(q.Select(o => new { V = o.Id > 99 ? -1 : o.Customer!.Rank }).AsEnumerable().Select(a => a.V)), "5", "0"),
        ["conditional_flag"] = (q => Join(q.Select(o => new { V = o.Id > 99 ? false : o.Customer!.Flag }).AsEnumerable().Select(a => a.V)), "True", "False"),
        ["coalesce"] = (q => Join(q.Select(o => new { V = o.Customer!.RegionId ?? o.Customer.Rank }).AsEnumerable().Select(a => a.V)), "1", "0"),
        // Sign orders a missing value below 0, and $min/$max skip it.
        ["sign"] = (q => Join(q.Select(o => Math.Sign(o.Customer!.Rank))), "1", "-1"),
        ["wrapped_max"] = (q => Join(q.Select(o => new { V = Math.Max(o.Customer!.Rank, 1) }).AsEnumerable().Select(a => a.V)), "5", "1"),
        ["min_under_operator"] = (q => Join(q.Select(o => new { V = Math.Min(o.Customer!.Rank + 1, 100) * 2 }).AsEnumerable().Select(a => a.V)), "12", "200"),
        ["max_in_branch"] = (q => Join(q.Select(o => new { V = o.Id > 99 ? 0 : Math.Max(o.Customer!.Rank, 1) }).AsEnumerable().Select(a => a.V)), "5", "1"),
        ["value_of_nullable"] = (q => Join(q.Select(o => new { V = o.Customer!.RegionId!.Value }).AsEnumerable().Select(a => a.V)), "1", Throws),
        ["second_hop"] = (q => Join(q.Select(o => new { o.Id, o.Customer!.Region!.Size }).AsEnumerable().Select(a => a.Size)), "8", Unmatched),
        ["bare_second_hop"] = (q => Join(q.Select(o => o.Customer!.Region!.Size)), "8", Unmatched),
        ["first"] = (q => q.Select(o => o.Customer!.Rank).First().ToString(), "5", "0"),
        ["take"] = (q => Join(q.OrderBy(o => o.Id).Take(5).Select(o => new { o.Id, o.Customer!.Rank }).AsEnumerable().Select(a => a.Rank)), "5", "0"),
        ["distinct"] = (q => Join(q.Select(o => o.Customer!.Rank).Distinct()), "5", "0"),
        ["distinct_flag"] = (q => Join(q.Select(o => o.Customer!.Flag).Distinct()), "True", "False"),
        ["distinct_key"] = (q => Join(q.Select(o => new { o.Customer!.Id, o.Customer.Rank }).Distinct().AsEnumerable().Select(a => $"{a.Id}:{a.Rank}")),
            "1:5", "4:0"),
        ["array_item"] = (q => Join(q.Select(o => o.Customer!.Nums[1])), "4", Unmatched),
        ["wrapped_array_max"] = (q => Join(q.Select(o => new { V = o.Customer!.Nums.Max() }).AsEnumerable().Select(a => a.V)), "4", Unmatched),
        ["concat"] = (q => Join(q.Select(o => o.Customer!.Rank).Concat(q.Where(o => o.Id > 99).Select(o => o.Id))), "5", "0"),
    };

    public static TheoryData<string> UnmatchedShapeNames => [.. UnmatchedShapes.Keys];

    [Theory]
    [MemberData(nameof(UnmatchedShapeNames))]
    public void Value_of_a_reference_that_is_not_there_throws(string shape)
    {
        var (run, matched, missingElement) = UnmatchedShapes[shape];
        var prefix = Seed();

        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
        {
            Assert.Equal(matched, Run(prefix, mode, run, 10));
            Assert.Equal(missingElement, Run(prefix, mode, run, 14));
            Assert.Equal(Unmatched, Run(prefix, mode, run, 12));
            Assert.Equal(Unmatched, Run(prefix, mode, run, 15));
        }
    }

    // What a value can be null in, or what doesn't read it, is unaffected.
    private static readonly Dictionary<string, (Func<IQueryable<Order>, string> Run, string Expected)> NullableShapes = new()
    {
        ["nullable_cast"] = (q => Join(q.Select(o => (int?)o.Customer!.Rank).AsEnumerable().Select(Show)), "5,null,null"),
        ["wrapped_nullable_cast"] = (q => Join(q.Select(o => new { o.Id, R = (int?)o.Customer!.Rank }).AsEnumerable().Select(a => Show(a.R))), "5,null,null"),
        ["order_and_nullable_cast"] = (q => Join(q.Select(o => new { o, R = (int?)o.Customer!.Rank }).AsEnumerable().Select(a => Show(a.R))), "5,null,null"),
        ["order_and_nullable_key"] = (q => Join(q.Select(o => new { o, R = (int?)o.Customer!.Id }).AsEnumerable().Select(a => Show(a.R))), "1,null,null"),
        ["coalesced"] = (q => Join(q.Select(o => new { R = (int?)o.Customer!.Rank ?? -1 }).AsEnumerable().Select(a => a.R)), "5,-1,-1"),
        ["null_check"] = (q => Join(q.Select(o => new { R = o.Customer == null ? -1 : o.Customer.Rank }).AsEnumerable().Select(a => a.R)), "5,-1,-1"),
        ["not_null_check"] = (q => Join(q.Select(o => o.Customer != null ? o.Customer.Rank : -1)), "5,-1,-1"),
        ["sign_of_null_checked"] = (q => Join(q.Select(o => new { R = o.Customer == null ? 7 : Math.Sign(o.Customer.Rank) }).AsEnumerable()
            .Select(a => a.R)), "1,7,7"),
        ["max_compared"] = (q => Join(q.Select(o => new { R = Math.Max(o.Customer!.Rank, 1) > 3 }).AsEnumerable().Select(a => a.R)), "True,False,False"),
        ["comparison"] = (q => Join(q.Select(o => new { R = o.Customer!.Rank > 1 }).AsEnumerable().Select(a => a.R)), "True,False,False"),
        ["other_branch"] = (q => Join(q.Select(o => new { R = o.Id > 11 ? -1 : o.Customer!.Rank }).AsEnumerable().Select(a => a.R)), "5,-1,-1"),
        ["nullable_property"] = (q => Join(q.Select(o => new { o.Customer!.RegionId }).AsEnumerable().Select(a => Show(a.RegionId))), "1,null,null"),
        ["boxed"] = (q => Join(q.Select(o => new { R = (object?)o.Customer!.Rank }).AsEnumerable().Select(a => a.R ?? "null")), "5,null,null"),
        ["count"] = (q => q.Select(o => o.Customer!.Rank).Count().ToString(), "3"),
        ["sum"] = (q => q.Select(o => o.Customer!.Rank).Sum().ToString(), "5"),
    };

    public static TheoryData<string> NullableShapeNames => [.. NullableShapes.Keys];

    [Theory]
    [MemberData(nameof(NullableShapeNames))]
    public void Nullable_value_of_a_reference_that_is_not_there_is_null(string shape)
    {
        var (run, expected) = NullableShapes[shape];
        var prefix = Seed();

        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native, MongoQueryProvider.DriverLinq })
        {
            // Driver-LINQ translates neither Math.Max nor Math.Sign, nor the sum on EF8 and EF9.
            if (shape is "sum" or "sign_of_null_checked" or "max_compared" && mode == MongoQueryProvider.DriverLinq)
                continue;

            Assert.Equal(expected, Run(prefix, mode, q => run(q.OrderBy(o => o.Id)), 10, 12, 15));
        }
    }

    // As in EF Core's relational providers, where a collection is a subquery.
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void Array_of_a_reference_that_is_not_there_is_empty(MongoQueryProvider mode)
    {
        var prefix = Seed();
        string Query(Func<IQueryable<Order>, string> run) => Run(prefix, mode, q => run(q.OrderBy(o => o.Id)), 10, 12, 15);

        Assert.Equal("2,0,0", Query(q => Join(q.Select(o => o.Customer!.Nums.Count))));
        Assert.Equal("1,0,0", Query(q => Join(q.Select(o => o.Customer!.Nums.Count(n => n > 3)))));
        Assert.Equal("7,0,0", Query(q => Join(q.Select(o => o.Customer!.Nums.Sum()))));
        Assert.Equal("True,False,False", Query(q => Join(q.Select(o => o.Customer!.Nums.Any(n => n > 3)))));
        Assert.Equal("4,null,null", Query(q => Join(q.Select(o => (int?)o.Customer!.Nums[1]).AsEnumerable().Select(Show))));
        Assert.Equal("12,15", Query(q => Join(q.Where(o => o.Customer!.Nums[1] != 4).Select(o => o.Id))));
    }

    // Reads whole documents: driver-LINQ, also as the fallback of the default mode.
    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Value_beside_the_included_reference_throws_when_it_is_not_there(MongoQueryProvider mode)
    {
        var prefix = Seed();
        Func<IQueryable<Order>, string>[] shapes =
        [
            q => Join(q.Include(o => o.Customer).Select(o => new { o, V = o.Customer!.Rank }).AsEnumerable().Select(a => a.V)),
            q => Join(q.Include(o => o.Customer).Select(o => new { o, V = o.Customer!.Id }).AsEnumerable().Select(a => a.V + 4))
        ];

        foreach (var run in shapes)
        {
            Assert.Equal("5", Run(prefix, mode, run, 10));

            // Driver-LINQ can report the missing element instead.
            string[] refusals = mode == MongoQueryProvider.DriverLinq ? [Unmatched, Throws] : [Unmatched];
            Assert.Contains(Run(prefix, mode, run, 12), refusals);
            Assert.Contains(Run(prefix, mode, run, 15), refusals);
        }
    }

    [Fact]
    public void Left_join_value_throws_when_nothing_matched()
    {
        var prefix = Seed();
        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
        {
            Assert.Equal("5", LeftJoin(prefix, mode, 10));
            Assert.Equal("0", LeftJoin(prefix, mode, 14));
            Assert.Equal(Unmatched, LeftJoin(prefix, mode, 12));
            Assert.Equal(Unmatched, LeftJoin(prefix, mode, 15));
        }
    }

    private string LeftJoin(string prefix, MongoQueryProvider mode, int id)
    {
        using var db = CreateContext(prefix, mode);
        return Outcome(() => Join(
            (from o in db.Orders.Where(o => o.Id == id)
             join c in db.Customers on o.CustomerId equals c.Id into g
             from c in g.DefaultIfEmpty()
             select new { o.Id, c.Rank }).AsEnumerable().Select(a => a.Rank)));
    }

    private string Run(string prefix, MongoQueryProvider mode, Func<IQueryable<Order>, string> run, params int[] ids)
    {
        using var db = CreateContext(prefix, mode);
        return Outcome(() => run(db.Orders.Where(o => ids.Contains(o.Id))));
    }

    private static string Outcome(Func<string> run)
    {
        try
        {
            return run();
        }
        catch (InvalidOperationException ex) when (NullableValueMessage.Is(ex.Message))
        {
            return Unmatched;
        }
        // A NativeOnly decline (NativeTranslationNotSupportedException) is not a row outcome: it fails the test.
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            return Throws;
        }
    }

    private static string Show(int? value)
        => value?.ToString() ?? "null";

    private static string Join<T>(IEnumerable<T> values)
        => string.Join(",", values.ToList());

    private string Seed()
    {
        var prefix = TemporaryDatabaseFixtureBase.CreateCollectionName("JSM") + Guid.NewGuid().ToString("N")[..8];
        database.MongoDatabase.GetCollection<BsonDocument>(prefix + "c").InsertMany(
        [
            new()
            {
                { "_id", 1 }, { "Rank", 5 }, { "Nums", new BsonArray { 3, 4 } }, { "Flag", true }, { "Level", 1 }, { "Since", new DateTime(2020, 6, 1, 0, 0, 0, DateTimeKind.Utc) },
                { "RegionId", 1 }
            },
            new() { { "_id", 2 }, { "Rank", 7 }, { "Flag", false } },
            new() { { "_id", 3 }, { "Rank", BsonNull.Value }, { "Flag", BsonNull.Value } },
            new() { { "_id", 4 } }
        ]);
        database.MongoDatabase.GetCollection<BsonDocument>(prefix + "o").InsertMany(
        [
            new() { { "_id", 10 }, { "CustomerId", 1 } },
            new() { { "_id", 11 }, { "CustomerId", 2 } },
            new() { { "_id", 12 }, { "CustomerId", BsonNull.Value } },
            new() { { "_id", 13 }, { "CustomerId", 3 } },
            new() { { "_id", 14 }, { "CustomerId", 4 } },
            new() { { "_id", 15 }, { "CustomerId", 99 } }
        ]);
        database.MongoDatabase.GetCollection<BsonDocument>(prefix + "r").InsertOne(new() { { "_id", 1 }, { "Size", 8 } });
        return prefix;
    }

    private Ctx CreateContext(string prefix, MongoQueryProvider mode)
        => new(
            new DbContextOptionsBuilder<Ctx>()
                .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, b => b.UseQueryProvider(mode))
                .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
                .Options,
            prefix);

    private class Ctx(DbContextOptions options, string prefix) : DbContext(options)
    {
        public DbSet<Customer> Customers { get; set; } = null!;
        public DbSet<Order> Orders { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Region>().ToCollection(prefix + "r");
            modelBuilder.Entity<Customer>().ToCollection(prefix + "c");
            modelBuilder.Entity<Order>().ToCollection(prefix + "o")
                .HasOne(o => o.Customer).WithMany().HasForeignKey(o => o.CustomerId);
        }
    }
}
