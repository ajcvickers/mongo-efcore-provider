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
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A projection that reads an owner beside its owned array (<c>new { r, Ws = r.Kids.Select(k =&gt; k.W).ToList() }</c>,
/// <c>new { r, r.Kids }</c>) reads the array from the same document the owner was read from. The document variables the
/// shaper declares per entity are lifted to the lambda, and a read outside the entity's own block must not see a second,
/// unassigned declaration of the same variable (#121).
/// </summary>
public class OwnerBesideOwnedArrayLeafTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Kid
    {
        public int W { get; set; }
        public string Label { get; set; } = "";
    }

    public class Spot
    {
        public string City { get; set; } = "";
    }

    public class Root
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public List<Kid> Kids { get; set; } = [];
        public Spot Address { get; set; } = new();
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly, QueryTrackingBehavior.NoTracking)]
    [InlineData(MongoQueryProvider.NativeOnly, QueryTrackingBehavior.NoTrackingWithIdentityResolution)]
    [InlineData(MongoQueryProvider.NativeOnly, QueryTrackingBehavior.TrackAll)]
    [InlineData(MongoQueryProvider.Native, QueryTrackingBehavior.NoTracking)]
    [InlineData(MongoQueryProvider.Native, QueryTrackingBehavior.NoTrackingWithIdentityResolution)]
    [InlineData(MongoQueryProvider.Native, QueryTrackingBehavior.TrackAll)]
    [InlineData(MongoQueryProvider.DriverLinq, QueryTrackingBehavior.NoTracking)]
    [InlineData(MongoQueryProvider.DriverLinq, QueryTrackingBehavior.NoTrackingWithIdentityResolution)]
    [InlineData(MongoQueryProvider.DriverLinq, QueryTrackingBehavior.TrackAll)]
    public void Owner_beside_owned_select_leaf_reads_both(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        using var db = Create(Seed(), mode, tracking);

        var row = db.Entities.Where(r => r.Id == 1)
            .Select(r => new { r, Ws = r.Kids.Select(k => k.W).ToList() }).Single();

        Assert.Equal([1, 2], row.r.Kids.Select(k => k.W));
        Assert.Equal([1, 2], row.Ws);
    }

    // Native since #122 (a whole-root leaf beside an array leaf): NativeOnly proves the native read side serves the row.
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly, QueryTrackingBehavior.NoTracking)]
    [InlineData(MongoQueryProvider.NativeOnly, QueryTrackingBehavior.NoTrackingWithIdentityResolution)]
    [InlineData(MongoQueryProvider.NativeOnly, QueryTrackingBehavior.TrackAll)]
    [InlineData(MongoQueryProvider.Native, QueryTrackingBehavior.NoTracking)]
    [InlineData(MongoQueryProvider.Native, QueryTrackingBehavior.NoTrackingWithIdentityResolution)]
    [InlineData(MongoQueryProvider.Native, QueryTrackingBehavior.TrackAll)]
    [InlineData(MongoQueryProvider.DriverLinq, QueryTrackingBehavior.NoTracking)]
    [InlineData(MongoQueryProvider.DriverLinq, QueryTrackingBehavior.NoTrackingWithIdentityResolution)]
    [InlineData(MongoQueryProvider.DriverLinq, QueryTrackingBehavior.TrackAll)]
    public void Owner_beside_owned_collection_reads_both(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        using var db = Create(Seed(), mode, tracking);

        var row = db.Entities.Where(r => r.Id == 1).Select(r => new { r, r.Kids }).Single();

        Assert.Equal(1, row.r.Id);
        Assert.Equal(["a", "b"], row.Kids.Select(k => k.Label));
        Assert.Equal([1, 2], row.Kids.Select(k => k.W));
        Assert.Equal([1, 2], row.r.Kids.Select(k => k.W));
        if (tracking == QueryTrackingBehavior.TrackAll)
        {
            for (var i = 0; i < row.Kids.Count; i++)
            {
                Assert.Same(row.r.Kids[i], row.Kids[i]);
            }

            AssertOwnedHeldByTrackedOwner(db, expectedKids: 2);
        }
        else
        {
            Assert.Empty(db.ChangeTracker.Entries());
        }
    }

    // An owned REFERENCE beside the whole root (native since #122): the same instance as the root's, held by its tracked owner (R6).
    [Theory]
    [InlineData(QueryTrackingBehavior.NoTracking)]
    [InlineData(QueryTrackingBehavior.NoTrackingWithIdentityResolution)]
    [InlineData(QueryTrackingBehavior.TrackAll)]
    public void Owner_beside_owned_reference_reads_both(QueryTrackingBehavior tracking)
    {
        using var db = Create(Seed(), MongoQueryProvider.NativeOnly, tracking);

        var row = db.Entities.Where(r => r.Id == 1).Select(r => new { r, r.Address }).Single();

        Assert.Equal(1, row.r.Id);
        Assert.Equal("Oslo", row.Address.City);
        Assert.Equal("Oslo", row.r.Address.City);
        if (tracking == QueryTrackingBehavior.TrackAll)
        {
            Assert.Same(row.r.Address, row.Address);
            var spot = Assert.Single(db.ChangeTracker.Entries<Spot>());
            Assert.Same(row.Address, spot.Entity);
            Assert.Same(spot.Entity, Assert.Single(db.ChangeTracker.Entries<Root>()).Entity.Address);
        }
        else
        {
            Assert.Empty(db.ChangeTracker.Entries());
        }
    }

    // The owned reference listed BEFORE the whole root (`new { r.Address, r }`) and AFTER it: the two leaves project equal entity expressions, and the
    // root must still be read from its own document, not from the owned element's (the root's key was read from the Address sub-document).
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly, QueryTrackingBehavior.NoTracking, true)]
    [InlineData(MongoQueryProvider.NativeOnly, QueryTrackingBehavior.NoTrackingWithIdentityResolution, true)]
    [InlineData(MongoQueryProvider.NativeOnly, QueryTrackingBehavior.TrackAll, true)]
    [InlineData(MongoQueryProvider.Native, QueryTrackingBehavior.NoTracking, true)]
    [InlineData(MongoQueryProvider.Native, QueryTrackingBehavior.NoTrackingWithIdentityResolution, true)]
    [InlineData(MongoQueryProvider.Native, QueryTrackingBehavior.TrackAll, true)]
    [InlineData(MongoQueryProvider.DriverLinq, QueryTrackingBehavior.NoTracking, true)]
    [InlineData(MongoQueryProvider.DriverLinq, QueryTrackingBehavior.NoTrackingWithIdentityResolution, true)]
    [InlineData(MongoQueryProvider.DriverLinq, QueryTrackingBehavior.TrackAll, true)]
    [InlineData(MongoQueryProvider.NativeOnly, QueryTrackingBehavior.NoTracking, false)]
    [InlineData(MongoQueryProvider.NativeOnly, QueryTrackingBehavior.TrackAll, false)]
    [InlineData(MongoQueryProvider.Native, QueryTrackingBehavior.NoTracking, false)]
    [InlineData(MongoQueryProvider.Native, QueryTrackingBehavior.TrackAll, false)]
    [InlineData(MongoQueryProvider.DriverLinq, QueryTrackingBehavior.NoTracking, false)]
    [InlineData(MongoQueryProvider.DriverLinq, QueryTrackingBehavior.NoTrackingWithIdentityResolution, false)]
    [InlineData(MongoQueryProvider.DriverLinq, QueryTrackingBehavior.TrackAll, false)]
    public void Owned_reference_beside_the_whole_root_in_either_order_reads_both(
        MongoQueryProvider mode, QueryTrackingBehavior tracking, bool ownedReferenceFirst)
    {
        using var db = Create(Seed(), mode, tracking);

        var query = db.Entities.Where(r => r.Id == 1);
        var (root, address) = ownedReferenceFirst
            ? query.Select(r => new { r.Address, r }).AsEnumerable().Select(x => (x.r, x.Address)).Single()
            : query.Select(r => new { r, r.Address }).AsEnumerable().Select(x => (x.r, x.Address)).Single();

        Assert.Equal(1, root.Id);
        Assert.Equal("x", root.Name);
        Assert.Equal([1, 2], root.Kids.Select(k => k.W));
        Assert.Equal("Oslo", address.City);
        Assert.Equal("Oslo", root.Address.City);
        if (tracking == QueryTrackingBehavior.TrackAll)
        {
            Assert.Same(root.Address, address);
        }
    }

    // R4: the owned reference is an entity, not a scalar read, so a tracking query returns the tracked instance with its unsaved change.
    [Fact]
    public void Owner_beside_owned_reference_is_the_tracked_instance()
    {
        using var db = Create(Seed(), MongoQueryProvider.NativeOnly);
        var tracked = db.Entities.Single(r => r.Id == 1);
        tracked.Address.City = "Bergen";

        var row = db.Entities.Where(r => r.Id == 1).Select(r => new { r, r.Address }).Single();

        Assert.Same(tracked, row.r);
        Assert.Same(tracked.Address, row.Address);
        Assert.Equal("Bergen", row.Address.City);
        Assert.Single(db.ChangeTracker.Entries<Spot>());
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Owner_beside_owned_select_leaf_tracks_owner_and_owned_graph(MongoQueryProvider mode)
    {
        using var db = Create(Seed(), mode, QueryTrackingBehavior.TrackAll);

        var row = db.Entities.Where(r => r.Id == 1)
            .Select(r => new { r, Ws = r.Kids.Select(k => k.W).ToList() }).Single();

        Assert.Equal([1, 2], row.Ws);
        var owners = db.ChangeTracker.Entries<Root>().ToList();
        Assert.Single(owners);
        var kids = db.ChangeTracker.Entries<Kid>().ToList();
        Assert.Equal(2, kids.Count);
        foreach (var kid in kids)
        {
            Assert.Equal(EntityState.Unchanged, kid.State);
            Assert.Contains(kid.Entity, owners[0].Entity.Kids);
        }
    }

    // R6: every tracked owned entity is held by a tracked owner.
    private static void AssertOwnedHeldByTrackedOwner(SingleEntityDbContext<Root> db, int expectedKids)
    {
        var owners = db.ChangeTracker.Entries<Root>().Select(o => o.Entity).ToList();
        var kids = db.ChangeTracker.Entries<Kid>().ToList();
        Assert.Equal(expectedKids, kids.Count);
        Assert.All(kids, kid => Assert.Contains(owners, owner => owner.Kids.Contains(kid.Entity)));
        Assert.All(db.ChangeTracker.Entries<Spot>(), spot => Assert.Contains(owners, owner => ReferenceEquals(owner.Address, spot.Entity)));
    }

    private static SingleEntityDbContext<Root> Create(
        IMongoCollection<Root> collection, MongoQueryProvider mode, QueryTrackingBehavior tracking = QueryTrackingBehavior.TrackAll)
        => SingleEntityDbContext.Create(
            collection,
            mb =>
            {
                mb.Entity<Root>().OwnsMany(e => e.Kids);
                mb.Entity<Root>().OwnsOne(e => e.Address);
            },
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                b.UseQueryTrackingBehavior(tracking);
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });

    private IMongoCollection<Root> Seed()
    {
        var collection = database.MongoDatabase.GetCollection<Root>(
            TemporaryDatabaseFixtureBase.CreateCollectionName("ownerBesideLeaf") + Guid.NewGuid().ToString("N")[..8]);
        using var db = Create(collection, MongoQueryProvider.DriverLinq);
        db.Entities.Add(new Root { Id = 1, Name = "x", Kids = [new Kid { W = 1, Label = "a" }, new Kid { W = 2, Label = "b" }], Address = new Spot { City = "Oslo" } });
        db.SaveChanges();
        return collection;
    }
}
