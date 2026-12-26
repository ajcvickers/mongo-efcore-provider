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
using System.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Real-database tests for paging written between two explicit joins of a chain, after a filter on the first
/// join's Inner side (<c>Join(Ords).Where(x =&gt; x.r.Total &gt; 0).OrderBy(..).Take(1).Join(Lines)</c>). The
/// filter routes later ops into <c>PostJoinOps</c>, which lower after the <c>$lookup</c>/<c>$unwind</c>s, so the second join
/// is placed after the <c>$limit</c> among them (<c>MongoJoinOp</c>): ahead of it, the <c>$limit</c> would page the
/// row-multiplied result of the second join.
/// </summary>
public class NativeChainedJoinPagingTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    private class Owner
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public List<Ord> Ords { get; set; } = [];
    }

    private class Ord
    {
        public int Id { get; set; }
        public int OwnerId { get; set; }
        public Owner? Owner { get; set; }
        public decimal Total { get; set; }
        public List<Line> Lines { get; set; } = [];
    }

    private class Line
    {
        public int Id { get; set; }
        public int OrdId { get; set; }
        public Ord? Ord { get; set; }
        public string Sku { get; set; } = "";
    }

    // Take(1) keeps order 10 (lowest Total), which has three lines, so three owner rows. Paging after the second
    // $unwind would keep one.
    [Fact]
    public void Paging_between_joins_after_a_first_level_filter_pages_before_the_second_join()
    {
        var result = RunsNatively(ctx =>
            ctx.Owners.Join(ctx.Ords, o => o.Id, r => r.OwnerId, (o, r) => new { o, r })
                .Where(x => x.r.Total > 0).OrderBy(x => x.r.Total).Take(1)
                .Join(ctx.Lines, e => e.r.Id, l => l.OrdId, (e, l) => new { e.o, e.r, l })
                .Select(x => x.o)
                .AsEnumerable().Select(o => o.Name).ToList());

        Assert.Equal(["Ann", "Ann", "Ann"], result);
    }

    // As above, with a second-level filter: order 10's two "A" lines survive.
    [Fact]
    public void Paging_between_joins_after_a_first_level_filter_then_a_second_level_filter()
    {
        var result = RunsNatively(ctx =>
            ctx.Owners.Join(ctx.Ords, o => o.Id, r => r.OwnerId, (o, r) => new { o, r })
                .Where(x => x.r.Total > 0).OrderBy(x => x.r.Total).Take(1)
                .Join(ctx.Lines, e => e.r.Id, l => l.OrdId, (e, l) => new { e.o, e.r, l })
                .Where(x => x.l.Sku == "A")
                .Select(x => x.o)
                .AsEnumerable().Select(o => o.Name).ToList());

        Assert.Equal(["Ann", "Ann"], result);
    }

    [Fact]
    public void Paging_between_joins_after_a_first_level_filter_with_a_wrapped_projection()
    {
        var result = RunsNatively(ctx =>
            ctx.Owners.Join(ctx.Ords, o => o.Id, r => r.OwnerId, (o, r) => new { o, r })
                .Where(x => x.r.Total > 0).OrderBy(x => x.r.Total).Take(1)
                .Join(ctx.Lines, e => e.r.Id, l => l.OrdId, (e, l) => new { e.o.Name, l.Sku })
                .AsEnumerable().Select(x => x.Name + ":" + x.Sku).OrderBy(s => s, StringComparer.Ordinal).ToList());

        Assert.Equal(["Ann:A", "Ann:A", "Ann:B"], result);
    }

    [Fact]
    public void Skip_between_joins_after_a_first_level_filter_skips_before_the_second_join()
    {
        var result = RunsNatively(ctx =>
            ctx.Owners.Join(ctx.Ords, o => o.Id, r => r.OwnerId, (o, r) => new { o, r })
                .Where(x => x.r.Total > 0).OrderBy(x => x.r.Total).Skip(1)
                .Join(ctx.Lines, e => e.r.Id, l => l.OrdId, (e, l) => new { e.o, e.r, l })
                .Select(x => x.o)
                .AsEnumerable().Select(o => o.Name).ToList());

        Assert.Equal(["Bob"], result);
    }

    // Control: the same filter and paging written AFTER both joins pages the fully-joined rows, which is what
    // PostJoinOps emits, so it goes native.
    [Fact]
    public void Paging_after_both_joins_following_a_first_level_filter_goes_native()
    {
        var (owners, ords, lines) = CreateCollectionNames(nameof(Paging_after_both_joins_following_a_first_level_filter_goes_native));
        SeedData(owners, ords, lines);

        var result = NativeModeAssert.NativeAndParity(mode =>
        {
            using var ctx = new PagingDbContext(database, owners, ords, lines, mode);
            return ctx.Owners.Join(ctx.Ords, o => o.Id, r => r.OwnerId, (o, r) => new { o, r })
                .Join(ctx.Lines, e => e.r.Id, l => l.OrdId, (e, l) => new { e.o, e.r, l })
                .Where(x => x.l.Sku == "A").OrderBy(x => x.o.Id).Take(2)
                .Select(x => x.o)
                .AsEnumerable().Select(o => o.Name).ToList();
        });

        Assert.Equal(["Ann", "Ann"], result);
    }

    // Paging before a join pages the outer rows, paging after it the joined ones, whatever else is written around them.
    [Theory]
    [InlineData("Both sides")]
    [InlineData("Both sides, skip")]
    [InlineData("Both sides, sorted in between")]
    [InlineData("Both sides, sorted by the inner")]
    [InlineData("Both sides, filtered on the outer after the join")]
    [InlineData("Both sides, then filtered on the inner")]
    [InlineData("Both sides, then sorted by the inner")]
    [InlineData("Both sides, then first")]
    [InlineData("Both sides, then filtered on the inner, first")]
    [InlineData("Both sides, then count")]
    [InlineData("Both sides, whole entities")]
    [InlineData("Both sides, bare outer")]
    [InlineData("Both sides, bare inner")]
    [InlineData("Both sides, optional reference")]
    [InlineData("Both sides, left join")]
    [InlineData("After the join, then filtered on the inner")]
    [InlineData("After the join, then sorted by the inner")]
    [InlineData("Before the join, then filtered on the inner, first")]
    [InlineData("Before, between and after two joins")]
    [InlineData("Before and between two joins")]
    [InlineData("Before and between two joins, bare outer")]
    [InlineData("Before and after two joins")]
    [InlineData("Twice before and twice after")]
    [InlineData("Paged count before a join")]
    [InlineData("Paged count before a join, paged after")]
    [InlineData("Count before a join")]
    [InlineData("Any before a join")]
    [InlineData("Paged count before a join, whole entities")]
    [InlineData("Paged count before two joins")]
    public void Paging_around_joins_matches_LINQ_to_Objects(string shape)
    {
        var (owners, ords, lines) = CreateCollectionNames(nameof(Paging_around_joins_matches_LINQ_to_Objects));
        using (var seed = new PagingDbContext(database, owners, ords, lines, MongoQueryProvider.NativeOnly))
        {
            seed.Owners.AddRange(Enumerable.Range(1, 5).Select(i => new Owner { Id = i, Name = "O" + i }));
            // Owner 1 has no orders, owner 2 has one, and so on. Orders 4 and 8 have no lines, and some lines have no order.
            seed.Ords.AddRange(
                Enumerable.Range(1, 5).SelectMany(i => Enumerable.Repeat(i, i - 1)).Select((o, i) => new Ord { Id = i + 1, OwnerId = o, Total = 20 - i }));
            seed.Lines.AddRange(
                Enumerable.Range(1, 24).Where(i => (i - 1) % 12 % 4 != 3)
                    .Select(i => new Line { Id = i, OrdId = (i - 1) % 12 + 1, Sku = i % 3 == 0 ? "A" : "B" }));
            seed.SaveChanges();
        }

        using var all = new PagingDbContext(database, owners, ords, lines, MongoQueryProvider.NativeOnly);
        all.Lines.Load();
        all.Ords.Load();
        all.Owners.Load();
        var expected = PagingAroundJoins(all.Owners.Local.AsQueryable(), all.Ords.Local.AsQueryable(), all.Lines.Local.AsQueryable(), shape);
        Assert.NotEmpty(expected);

        using var db = new PagingDbContext(database, owners, ords, lines, MongoQueryProvider.NativeOnly);
        Assert.Equal(expected, PagingAroundJoins(db.Owners, db.Ords, db.Lines, shape));
    }

    private static List<string> PagingAroundJoins(IQueryable<Owner> owners, IQueryable<Ord> ords, IQueryable<Line> lines, string shape)
    {
        var last = owners.OrderByDescending(o => o.Id);
        var joined = last.Take(2).Join(ords, o => o.Id, r => r.OwnerId, (o, r) => new { o, r });
        var paged = joined.OrderBy(x => x.r.Id).Take(5);

        return shape switch
        {
            "Both sides" => joined.OrderBy(x => x.r.Id).Take(3).Select(x => new { x.o.Name, x.r.Total })
                .AsEnumerable().Select(x => x.Name + x.Total).ToList(),
            "Both sides, skip" => last.Skip(1).Join(ords, o => o.Id, r => r.OwnerId, (o, r) => new { o, r }).OrderBy(x => x.r.Id).Skip(2)
                .Select(x => new { x.o.Name, x.r.Total }).AsEnumerable().Select(x => x.Name + x.Total).ToList(),
            // Owner 4 has three orders.
            "Both sides, sorted in between" => joined.OrderBy(x => x.o.Name).Take(3).Select(x => new { x.o.Name, x.r.OwnerId })
                .AsEnumerable().Select(x => x.Name + x.OwnerId).ToList(),
            "Both sides, sorted by the inner" => joined.OrderBy(x => x.r.Total).Skip(1).Take(3).Select(x => new { x.o.Name, x.r.Total })
                .AsEnumerable().Select(x => x.Name + x.Total).ToList(),
            "Both sides, filtered on the outer after the join" => joined.Where(x => x.o.Id != 5).OrderBy(x => x.o.Id).Take(2)
                .Select(x => new { x.o.Name, x.r.OwnerId }).AsEnumerable().Select(x => x.Name + x.OwnerId).ToList(),
            "Both sides, then filtered on the inner" => joined.OrderBy(x => x.o.Id).Take(3).Where(x => x.r.OwnerId > 4 || x.r.Total > 0)
                .Select(x => new { x.o.Name, x.r.OwnerId }).AsEnumerable().Select(x => x.Name + x.OwnerId).ToList(),
            "Both sides, then sorted by the inner" => joined.OrderBy(x => x.o.Id).Take(3).OrderBy(x => x.r.Total)
                .Select(x => new { x.o.Name, x.r.Total }).AsEnumerable().Select(x => x.Name + x.Total).ToList(),
            "Both sides, then first" => [joined.OrderBy(x => x.r.Id).Skip(3).Take(2).Select(x => x.o.Name + x.r.Id).First()],
            "Both sides, then filtered on the inner, first" => [paged.Where(x => x.r.Total < 16).OrderBy(x => x.r.Total).Select(x => x.r.Id).First() + ""],
            "Both sides, then count" => [paged.Count() + ""],
            "Both sides, whole entities" => paged.AsEnumerable().Select(x => x.o.Name + x.r.Id).ToList(),
            "Both sides, bare outer" => paged.Select(x => x.o).AsEnumerable().Select(o => o.Name).ToList(),
            "Both sides, bare inner" => paged.Select(x => x.r).AsEnumerable().Select(r => r.Id + "").ToList(),
            "Both sides, optional reference" => lines.OrderByDescending(l => l.Id).Take(6)
                .Join(ords.Where(r => r.Total > 10), l => l.OrdId, r => r.Id, (l, r) => new { l, r }).OrderBy(x => x.l.Id).Take(2)
                .Select(x => new { x.l.Id, x.r.Total }).AsEnumerable().Select(x => x.Id + ":" + x.Total).ToList(),
            "Both sides, left join" => (from o in owners.OrderBy(o => o.Id).Take(3)
                                        join r in ords on o.Id equals r.OwnerId into matches
                                        from r in matches.DefaultIfEmpty()
                                        orderby o.Id
                                        select new { o.Name, Missing = r == null }).Take(3).AsEnumerable().Select(x => x.Name + x.Missing).ToList(),
            "After the join, then filtered on the inner" => owners.Join(ords, o => o.Id, r => r.OwnerId, (o, r) => new { o, r })
                .OrderBy(x => x.o.Id).Take(3).Where(x => x.r.OwnerId == 3).Select(x => new { x.o.Name, x.r.OwnerId })
                .AsEnumerable().Select(x => x.Name + x.OwnerId).ToList(),
            "After the join, then sorted by the inner" => owners.Join(ords, o => o.Id, r => r.OwnerId, (o, r) => new { o, r })
                .OrderBy(x => x.o.Id).Take(3).OrderByDescending(x => x.r.Id).Select(x => new { x.o.Name, x.r.Id })
                .AsEnumerable().Select(x => x.Name + x.Id).ToList(),
            "Before the join, then filtered on the inner, first" => [joined.Where(x => x.r.Total > 12).OrderBy(x => x.r.Total).Select(x => x.r.Id).First() + ""],
            "Before, between and after two joins" => paged.Join(lines, x => x.r.Id, l => l.OrdId, (x, l) => new { x.o, x.r, l })
                .OrderByDescending(x => x.l.Id).Take(4).Select(x => new { x.o.Name, x.r.Total, x.l.Id })
                .AsEnumerable().Select(x => x.Name + ":" + x.Total + ":" + x.Id).ToList(),
            "Before and between two joins" => paged.Join(lines, x => x.r.Id, l => l.OrdId, (x, l) => new { x.o.Name, x.r.Total, l.Id })
                .AsEnumerable().Select(x => x.Name + ":" + x.Total + ":" + x.Id).Order().ToList(),
            "Before and between two joins, bare outer" => paged.Join(lines, x => x.r.Id, l => l.OrdId, (x, l) => new { x.o, x.r, l })
                .Select(x => x.o).AsEnumerable().Select(o => o.Name).Order().ToList(),
            "Before and after two joins" => joined.Join(lines, x => x.r.Id, l => l.OrdId, (x, l) => new { x.o, x.r, l })
                .OrderBy(x => x.l.Id).Skip(1).Take(5).Select(x => new { x.o.Name, x.r.Total, x.l.Id })
                .AsEnumerable().Select(x => x.Name + ":" + x.Total + ":" + x.Id).ToList(),
            "Twice before and twice after" => last.Take(4).OrderBy(o => o.Id).Take(2).Join(ords, o => o.Id, r => r.OwnerId, (o, r) => new { o, r })
                .OrderBy(x => x.r.Id).Take(3).OrderByDescending(x => x.r.Id).Take(2).Select(x => new { x.o.Name, x.r.Id })
                .AsEnumerable().Select(x => x.Name + x.Id).ToList(),
            "Paged count before a join" => owners.Where(o => o.Ords.Count > 1).OrderBy(o => o.Name).Take(1)
                .Join(ords, o => o.Id, r => r.OwnerId, (o, r) => new { o.Name, r.Total })
                .AsEnumerable().Select(x => x.Name + x.Total).Order().ToList(),
            "Paged count before a join, paged after" => owners.Where(o => o.Ords.Count > 1).OrderBy(o => o.Name).Take(2)
                .Join(ords, o => o.Id, r => r.OwnerId, (o, r) => new { o, r }).OrderByDescending(x => x.r.Id).Take(4)
                .Select(x => new { x.o.Name, x.r.Id }).AsEnumerable().Select(x => x.Name + x.Id).ToList(),
            "Count before a join" => owners.Where(o => o.Ords.Count > 2)
                .Join(ords, o => o.Id, r => r.OwnerId, (o, r) => new { o.Name, r.Total })
                .AsEnumerable().Select(x => x.Name + x.Total).Order().ToList(),
            "Any before a join" => owners.Where(o => o.Ords.Any()).OrderBy(o => o.Name).Take(2)
                .Join(ords, o => o.Id, r => r.OwnerId, (o, r) => new { o.Name, r.Total })
                .AsEnumerable().Select(x => x.Name + x.Total).Order().ToList(),
            "Paged count before a join, whole entities" => owners.Where(o => o.Ords.Count > 1).OrderBy(o => o.Name).Take(1)
                .Join(ords, o => o.Id, r => r.OwnerId, (o, r) => new { o, r })
                .AsEnumerable().Select(x => x.o.Name + x.r.Total).Order().ToList(),
            "Paged count before two joins" => owners.Where(o => o.Ords.Count > 1).OrderBy(o => o.Name).Take(2)
                .Join(ords, o => o.Id, r => r.OwnerId, (o, r) => new { o, r }).OrderBy(x => x.r.Id).Take(3)
                .Join(lines, x => x.r.Id, l => l.OrdId, (x, l) => new { x.o.Name, l.Id })
                .AsEnumerable().Select(x => x.Name + ":" + x.Id).Order().ToList(),
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
    }

    private List<T> RunsNatively<T>(
        Func<PagingDbContext, List<T>> query, [System.Runtime.CompilerServices.CallerMemberName] string testName = "")
    {
        var (owners, ords, lines) = CreateCollectionNames(testName);
        SeedData(owners, ords, lines);

        return NativeModeAssert.NativeAndParity(mode =>
        {
            using var ctx = new PagingDbContext(database, owners, ords, lines, mode);
            return query(ctx);
        });
    }

    private void SeedData(string owners, string ords, string lines)
    {
        using var seed = new PagingDbContext(database, owners, ords, lines, MongoQueryProvider.DriverLinq);
        seed.Owners.AddRange(new Owner { Id = 1, Name = "Ann" }, new Owner { Id = 2, Name = "Bob" });
        seed.Ords.AddRange(
            new Ord { Id = 10, OwnerId = 1, Total = 5 },
            new Ord { Id = 20, OwnerId = 2, Total = 7 });
        seed.Lines.AddRange(
            new Line { Id = 100, OrdId = 10, Sku = "A" },
            new Line { Id = 101, OrdId = 10, Sku = "A" },
            new Line { Id = 102, OrdId = 10, Sku = "B" },
            new Line { Id = 200, OrdId = 20, Sku = "A" });
        seed.SaveChanges();
    }

    private static (string Owners, string Ords, string Lines) CreateCollectionNames(string testName)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var baseName = TemporaryDatabaseFixtureBase.CreateCollectionName(testName);
        return (baseName + "W" + suffix, baseName + "O" + suffix, baseName + "L" + suffix);
    }

    private class PagingDbContext : DbContext
    {
        private readonly string _owners;
        private readonly string _ords;
        private readonly string _lines;

        public PagingDbContext(
            TemporaryDatabaseFixture database, string owners, string ords, string lines, MongoQueryProvider mode)
            : base(new DbContextOptionsBuilder<PagingDbContext>()
                .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName,
                    b => b.UseQueryProvider(mode))
                .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
                .Options)
        {
            _owners = owners;
            _ords = ords;
            _lines = lines;
        }

        public DbSet<Owner> Owners => Set<Owner>();
        public DbSet<Ord> Ords => Set<Ord>();
        public DbSet<Line> Lines => Set<Line>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<Owner>(b =>
            {
                b.ToCollection(_owners);
                b.HasMany(o => o.Ords).WithOne(r => r.Owner).HasForeignKey(r => r.OwnerId);
            });
            modelBuilder.Entity<Ord>(b =>
            {
                b.ToCollection(_ords);
                b.HasMany(r => r.Lines).WithOne(l => l.Ord).HasForeignKey(l => l.OrdId);
            });
            modelBuilder.Entity<Line>().ToCollection(_lines);
        }

        private sealed class IgnoreCacheKeyFactory : IModelCacheKeyFactory
        {
            private static int _count;
            public object Create(DbContext context, bool designTime) => Interlocked.Increment(ref _count);
        }
    }
}
