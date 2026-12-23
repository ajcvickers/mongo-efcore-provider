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
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// An <c>Include</c> of a reference declared on an owned type, as the only cross-collection include (#231). The reference must be
/// loaded, or the query refused: never returned with the navigation left <see langword="null"/>.
/// </summary>
public class IncludeReferenceOnOwnedTypeTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Owner
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public Address? Address { get; set; }
        public List<Visit> Visits { get; set; } = [];
    }

    public class Address
    {
        public string City { get; set; } = "";
        public int? RegionId { get; set; }
        public Region? Region { get; set; }
        public Building? Building { get; set; }
    }

    public class Building
    {
        public string Label { get; set; } = "";
        public int? KeeperId { get; set; }
        public Region? Keeper { get; set; }
    }

    public class Visit
    {
        public string Day { get; set; } = "";
        public int? PlaceId { get; set; }
        public Region? Place { get; set; }
    }

    public class Region
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    private class OwnerContext(TemporaryDatabaseFixture database, string suffix, MongoQueryProvider mode)
        : DbContext(new DbContextOptionsBuilder<OwnerContext>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, b => b.UseQueryProvider(mode))
            .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options)
    {
        public DbSet<Owner> Owners { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder mb)
        {
            mb.Entity<Region>().ToCollection("regions" + suffix).Property(r => r.Id).ValueGeneratedNever();
            mb.Entity<Owner>(o =>
            {
                o.ToCollection("owners" + suffix);
                o.Property(x => x.Id).ValueGeneratedNever();
                o.OwnsOne(x => x.Address, a =>
                {
                    a.HasOne(x => x.Region).WithMany().HasForeignKey(x => x.RegionId);
                    a.OwnsOne(x => x.Building, b => b.HasOne(x => x.Keeper).WithMany().HasForeignKey(x => x.KeeperId));
                });
                o.OwnsMany(x => x.Visits, v => v.HasOne(x => x.Place).WithMany().HasForeignKey(x => x.PlaceId));
            });
        }
    }

    private string Seed()
    {
        var suffix = "_" + Guid.NewGuid().ToString("N")[..12];
        using var db = new OwnerContext(database, suffix, MongoQueryProvider.Native);
        db.AddRange(
            new Region { Id = 1, Name = "north" },
            new Region { Id = 2, Name = "south" },
            new Region { Id = 3, Name = "east" },
            new Owner
            {
                Id = 1, Name = "ann",
                Address = new Address { City = "Oslo", RegionId = 1, Building = new Building { Label = "b1", KeeperId = 2 } },
                Visits = [new Visit { Day = "mon", PlaceId = 3 }, new Visit { Day = "tue" }]
            },
            new Owner { Id = 2, Name = "bob", Address = new Address { City = "Rome" } },
            new Owner { Id = 3, Name = "cat" },
            // points at a region that does not exist
            new Owner { Id = 4, Name = "dan", Address = new Address { City = "Bern", RegionId = 99 } });
        db.SaveChanges();
        return suffix;
    }

    private static string Describe(Owner o)
        => string.Join(
            "|",
            o.Name,
            o.Address is null ? "-" : $"{o.Address.City}:{o.Address.Region?.Name ?? "-"}",
            o.Address?.Building is not { } b ? "-" : $"{b.Label}:{b.Keeper?.Name ?? "-"}",
            string.Join(",", o.Visits.Select(v => $"{v.Day}:{v.Place?.Name ?? "-"}")));

    private static readonly string[] AllWithRegion =
        ["ann|Oslo:north|b1:-|mon:-,tue:-", "bob|Rome:-|-|", "cat|-|-|", "dan|Bern:-|-|"];

    // Every mode in `mustLoad` returns `expected`; any other mode does too, or refuses the query.
    private void AssertLoadedOrRefused(
        string[] expected, Func<OwnerContext, IQueryable<Owner>> query, MongoQueryProvider[] mustLoad)
    {
        var suffix = Seed();
        foreach (var mode in new[] { MongoQueryProvider.DriverLinq, MongoQueryProvider.Native, MongoQueryProvider.NativeOnly })
        {
            foreach (var tracking in new[] { QueryTrackingBehavior.TrackAll, QueryTrackingBehavior.NoTracking })
            {
                using var db = new OwnerContext(database, suffix, mode);
                string[]? rows = null;
                var failure = Record.Exception(() => rows = query(db).AsTracking(tracking).ToList().Select(Describe).ToArray());
                if (failure is null)
                {
                    Assert.True(expected.SequenceEqual(rows!), $"{mode}, {tracking}:\n{string.Join("\n", rows!)}");
                }
                else
                {
                    Assert.True(
                        !mustLoad.Contains(mode) && failure is NativeTranslationNotSupportedException or InvalidOperationException,
                        $"{mode}, {tracking}: {failure}");
                }
            }
        }
    }

    private static readonly MongoQueryProvider[] FallbackModes = [MongoQueryProvider.DriverLinq, MongoQueryProvider.Native];

    [Fact]
    public void Include_through_the_owned_reference()
        => AssertLoadedOrRefused(AllWithRegion, db => db.Owners.Include(o => o.Address!.Region).OrderBy(o => o.Id), FallbackModes);

    [Fact]
    public void ThenInclude_from_the_owned_reference()
        => AssertLoadedOrRefused(
            AllWithRegion, db => db.Owners.Include(o => o.Address).ThenInclude(a => a!.Region).OrderBy(o => o.Id), FallbackModes);

    [Fact]
    public void With_a_filter_a_sort_and_paging()
        => AssertLoadedOrRefused(
            [AllWithRegion[3], AllWithRegion[1]],
            db => db.Owners.Include(o => o.Address!.Region).Where(o => o.Id != 3).OrderByDescending(o => o.Id).Take(2), FallbackModes);

    [Fact]
    public void With_a_filter_on_the_included_reference()
        => AssertLoadedOrRefused(
            [AllWithRegion[0]],
            db => db.Owners.Include(o => o.Address!.Region).Where(o => o.Address!.Region!.Name == "north"), FallbackModes);

    [Fact]
    public void After_Distinct()
        => AssertLoadedOrRefused(
            [AllWithRegion[0]], db => db.Owners.Where(o => o.Id == 1).Distinct().Include(o => o.Address!.Region), FallbackModes);

    [Fact]
    public void From_a_nested_owned_type()
        => AssertLoadedOrRefused(
            ["ann|Oslo:-|b1:south|mon:-,tue:-", .. AllWithRegion[1..]],
            db => db.Owners.Include(o => o.Address!.Building!.Keeper).OrderBy(o => o.Id), FallbackModes);

    [Fact]
    public void Two_references_on_owned_types()
        => AssertLoadedOrRefused(
            ["ann|Oslo:north|b1:south|mon:-,tue:-", .. AllWithRegion[1..]],
            db => db.Owners.Include(o => o.Address!.Region).Include(o => o.Address!.Building!.Keeper).OrderBy(o => o.Id), FallbackModes);

    [Fact]
    public void From_an_element_of_an_owned_collection()
        => AssertLoadedOrRefused(
            ["ann|Oslo:-|b1:-|mon:east,tue:-", .. AllWithRegion[1..]],
            db => db.Owners.Include(o => o.Visits).ThenInclude(v => v.Place).OrderBy(o => o.Id), []);

    [Fact]
    public void Owned_types_alone_still_run_natively()
        => AssertLoadedOrRefused(
            ["ann|Oslo:-|b1:-|mon:-,tue:-", .. AllWithRegion[1..]],
            db => db.Owners.Include(o => o.Address).OrderBy(o => o.Id),
            [MongoQueryProvider.DriverLinq, MongoQueryProvider.Native, MongoQueryProvider.NativeOnly]);
}
