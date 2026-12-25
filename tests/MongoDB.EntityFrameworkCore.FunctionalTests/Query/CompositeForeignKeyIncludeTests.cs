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
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Collection navigations with a foreign key of two properties: a related document matches on both, not only on the first. The data has principals
/// that share the first property, dependents with either part missing, and references that are not there.
/// </summary>
[XUnitCollection("QueryTests")]
public class CompositeForeignKeyIncludeTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public static TheoryData<MongoQueryProvider, bool> Modes
        => new()
        {
            { MongoQueryProvider.NativeOnly, true },
            { MongoQueryProvider.NativeOnly, false },
            { MongoQueryProvider.Native, true },
            { MongoQueryProvider.Native, false },
            { MongoQueryProvider.DriverLinq, true },
            { MongoQueryProvider.DriverLinq, false }
        };

    [Theory, MemberData(nameof(Modes))]
    public void Collection_of_a_composite_primary_key(MongoQueryProvider mode, bool tracking)
    {
        using var db = CreateContext(mode, tracking);
        Assert.Equal(["1.1:1", "1.2:2,3", "2.1:"],
            db.Crates.Include(c => c.Items).ToList().Select(c => $"{c.A}.{c.B}:{Ids(c.Items.Select(i => i.Id))}").Order());
    }

    [Theory, MemberData(nameof(Modes))]
    public void Collection_of_an_alternate_key(MongoQueryProvider mode, bool tracking)
    {
        using var db = CreateContext(mode, tracking);
        Assert.Equal(["1:1,2", "2:3", "3:"],
            db.Regions.Include(r => r.Shops).ToList().Select(r => $"{r.Id}:{Ids(r.Shops.Select(s => s.Id))}").Order());
    }

    [Theory, MemberData(nameof(Modes))]
    public void Two_collections(MongoQueryProvider mode, bool tracking)
    {
        using var db = CreateContext(mode, tracking);
        Assert.Equal(["1:1,2:1", "2:3:2", "3::"],
            db.Regions.Include(r => r.Shops).Include(r => r.Depots).ToList()
                .Select(r => $"{r.Id}:{Ids(r.Shops.Select(s => s.Id))}:{Ids(r.Depots.Select(d => d.Id))}").Order());
    }

    [Theory, MemberData(nameof(Modes))]
    public void Collection_of_a_reference_that_can_be_missing(MongoQueryProvider mode, bool tracking)
    {
        using var db = CreateContext(mode, tracking);
        Assert.Equal(["1:1,2", "2:3", "3:none", "4:none"],
            db.Offices.Include(o => o.Region!.Shops).ToList()
                .Select(o => $"{o.Id}:{(o.Region is null ? "none" : Ids(o.Region.Shops.Select(s => s.Id)))}").Order());
    }

    [Theory, MemberData(nameof(Modes))]
    public void Collection_of_the_elements_of_a_collection(MongoQueryProvider mode, bool tracking)
    {
        using var db = CreateContext(mode, tracking);
        Assert.Equal(["1:1[1,2] 2[3]", "2:3[]"],
            db.Countries.Include(c => c.Regions).ThenInclude(r => r.Shops).ToList()
                .Select(c => $"{c.Id}:{string.Join(" ", c.Regions.OrderBy(r => r.Id).Select(r => $"{r.Id}[{Ids(r.Shops.Select(s => s.Id))}]"))}").Order());
    }

    [Theory, MemberData(nameof(Modes))]
    public void Filtered_and_paged_collection(MongoQueryProvider mode, bool tracking)
    {
        using var db = CreateContext(mode, tracking);
        Assert.Equal(["1:2", "2:3", "3:"],
            db.Regions.Include(r => r.Shops.OrderByDescending(s => s.Id).Take(1)).ToList()
                .Select(r => $"{r.Id}:{Ids(r.Shops.Select(s => s.Id))}").Order());

        if (mode != MongoQueryProvider.DriverLinq)
        {
            using var filtered = CreateContext(mode, tracking);
            Assert.Equal(["1:2", "2:3", "3:"],
                filtered.Regions.Include(r => r.Shops.Where(s => s.Id > 1)).ToList()
                    .Select(r => $"{r.Id}:{Ids(r.Shops.Select(s => s.Id))}").Order());
        }
    }

    [Theory, MemberData(nameof(Modes))]
    public void Collection_of_an_entity_of_a_join(MongoQueryProvider mode, bool tracking)
    {
        using var db = CreateContext(mode, tracking);
        Assert.Equal(["1:1,2", "2:3"],
            (from o in db.Offices join r in db.Regions on o.RegionId equals r.Id select r).Include(r => r.Shops).ToList()
                .Select(r => $"{r.Id}:{Ids(r.Shops.Select(s => s.Id))}").Order());
    }

    [Theory, MemberData(nameof(Modes))]
    public void Join_on_one_part_of_the_key_compares_only_that_part(MongoQueryProvider mode, bool tracking)
    {
        using var db = CreateContext(mode, tracking);
        Assert.Equal(["1-1", "1-2", "1-3", "1-4", "2-1", "2-2", "2-3", "2-4"],
            (from r in db.Regions join s in db.Shops on r.CountryId equals s.CountryId select new { r.Id, ShopId = s.Id }).ToList()
                .Select(x => $"{x.Id}-{x.ShopId}").Order());
    }

    private static string Ids(IEnumerable<int> ids) => string.Join(",", ids.Order());

    private static readonly Lock SeedLock = new();
    private static bool _seeded;

    private Context CreateContext(MongoQueryProvider mode, bool tracking)
    {
        var options = new DbContextOptionsBuilder<Context>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, b => b.UseQueryProvider(mode))
            .UseQueryTrackingBehavior(tracking ? QueryTrackingBehavior.TrackAll : QueryTrackingBehavior.NoTracking)
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options;

        lock (SeedLock)
        {
            if (!_seeded)
            {
                using var db = new Context(options);
                db.AddRange(
                    new Crate { A = 1, B = 1 }, new Crate { A = 1, B = 2 }, new Crate { A = 2, B = 1 },
                    new Item { Id = 1, CrateA = 1, CrateB = 1 }, new Item { Id = 2, CrateA = 1, CrateB = 2 },
                    new Item { Id = 3, CrateA = 1, CrateB = 2 }, new Item { Id = 4, CrateA = 9, CrateB = 1 },
                    new Country { Id = 1 }, new Country { Id = 2 },
                    new Region { Id = 1, CountryId = 1, Code = "a" }, new Region { Id = 2, CountryId = 1, Code = "b" },
                    new Region { Id = 3, CountryId = 2, Code = "a" },
                    new Shop { Id = 1, CountryId = 1, RegionCode = "a" }, new Shop { Id = 2, CountryId = 1, RegionCode = "a" },
                    new Shop { Id = 3, CountryId = 1, RegionCode = "b" }, new Shop { Id = 4, CountryId = 1 },
                    new Shop { Id = 5, RegionCode = "a" }, new Shop { Id = 6 },
                    new Depot { Id = 1, CountryId = 1, RegionCode = "a" }, new Depot { Id = 2, CountryId = 1, RegionCode = "b" }, new Depot { Id = 3 },
                    new Office { Id = 1, RegionId = 1 }, new Office { Id = 2, RegionId = 2 }, new Office { Id = 3 }, new Office { Id = 4, RegionId = 99 });
                db.SaveChanges();
                _seeded = true;
            }
        }

        return new Context(options);
    }

    public class Crate
    {
        public int A { get; set; }
        public int B { get; set; }
        public List<Item> Items { get; set; } = [];
    }

    public class Item
    {
        public int Id { get; set; }
        public int CrateA { get; set; }
        public int CrateB { get; set; }
    }

    public class Country
    {
        public int Id { get; set; }
        public List<Region> Regions { get; set; } = [];
    }

    public class Region
    {
        public int Id { get; set; }
        public int CountryId { get; set; }
        public string Code { get; set; } = "";
        public List<Shop> Shops { get; set; } = [];
        public List<Depot> Depots { get; set; } = [];
    }

    public class Shop
    {
        public int Id { get; set; }
        public int? CountryId { get; set; }
        public string? RegionCode { get; set; }
    }

    public class Depot
    {
        public int Id { get; set; }
        public int? CountryId { get; set; }
        public string? RegionCode { get; set; }
    }

    public class Office
    {
        public int Id { get; set; }
        public int? RegionId { get; set; }
        public Region? Region { get; set; }
    }

    private class Context(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Crate> Crates { get; set; } = null!;
        public DbSet<Country> Countries { get; set; } = null!;
        public DbSet<Region> Regions { get; set; } = null!;
        public DbSet<Shop> Shops { get; set; } = null!;
        public DbSet<Office> Offices { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            foreach (var type in new[] { typeof(Item), typeof(Country), typeof(Region), typeof(Shop), typeof(Depot), typeof(Office) })
            {
                modelBuilder.Entity(type).Property("Id").ValueGeneratedNever();
            }

            modelBuilder.Entity<Crate>(b =>
            {
                b.HasKey(c => new { c.A, c.B });
                b.HasMany(c => c.Items).WithOne().HasForeignKey(i => new { i.CrateA, i.CrateB });
            });
            modelBuilder.Entity<Country>().HasMany(c => c.Regions).WithOne().HasForeignKey(r => r.CountryId);
            modelBuilder.Entity<Region>(b =>
            {
                b.HasMany(r => r.Shops).WithOne().HasForeignKey(s => new { s.CountryId, s.RegionCode }).HasPrincipalKey(r => new { r.CountryId, r.Code });
                b.HasMany(r => r.Depots).WithOne().HasForeignKey(d => new { d.CountryId, d.RegionCode }).HasPrincipalKey(r => new { r.CountryId, r.Code });
            });
            modelBuilder.Entity<Office>().HasOne(o => o.Region).WithMany().HasForeignKey(o => o.RegionId);
        }
    }
}
