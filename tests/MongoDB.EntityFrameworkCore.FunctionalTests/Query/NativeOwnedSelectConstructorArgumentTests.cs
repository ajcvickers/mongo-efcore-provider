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
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// An element <c>Select</c> over an OWNED collection passed as an argument of a construction that names no members
/// (<c>new Holder(r.Name, r.Kids.Select(k =&gt; new Info(k.W + 100)).ToList())</c>, <c>Tuple.Create(r.Name, ...)</c>) is staged as the whole stored
/// array, and a positional read of it never runs the selector: the stored values came back instead of the computed ones. The native translator
/// declines it, as it does the same leaf over a cross-document collection (<see cref="ElementLeafDeclineReasons.ConstructorArgument"/>), so
/// <c>Native</c> falls back to the driver (which runs the selector) and <c>NativeOnly</c> refuses; the default <c>DriverLinq</c> was never affected.
/// </summary>
public class NativeOwnedSelectConstructorArgumentTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Kid
    {
        public int W { get; set; }
        public string Label { get; set; } = "";
    }

    public class Root
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public List<Kid> Kids { get; set; } = [];
    }

    [BsonIgnoreExtraElements]
    public class Info
    {
        public int W { get; set; }
        public string Label { get; set; } = "";
    }

    public class Holder(string name, List<Info> infos)
    {
        public string Name { get; } = name;
        public List<Info> Infos { get; } = infos;
    }

    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void A_computing_owned_select_as_a_constructor_argument_runs_the_selector(MongoQueryProvider mode)
    {
        using var db = Create(Seed(), mode);

        var rows = db.Entities.OrderBy(r => r.Id)
            .Select(r => new Holder(r.Name, r.Kids.Select(k => new Info { W = k.W + 100, Label = k.Label + "!" }).ToList()))
            .ToList();

        Assert.Equal(["x:103:c!,101:a!", "y:"], rows.Select(r => r.Name + ":" + string.Join(",", r.Infos.Select(i => $"{i.W}:{i.Label}"))));
    }

    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void A_computing_owned_select_in_a_tuple_runs_the_selector(MongoQueryProvider mode)
    {
        using var db = Create(Seed(), mode);

        var rows = db.Entities.OrderBy(r => r.Id)
            .Select(r => Tuple.Create(r.Name, r.Kids.Select(k => k.W + 100).ToList()))
            .ToList();

        Assert.Equal(["x:103,101", "y:"], rows.Select(r => r.Item1 + ":" + string.Join(",", r.Item2)));
    }

    [Fact]
    public void NativeOnly_refuses_a_computing_owned_select_as_a_constructor_argument()
    {
        using var db = Create(Seed(), MongoQueryProvider.NativeOnly);

        Assert.ThrowsAny<Exception>(
            () => db.Entities
                .Select(r => new Holder(r.Name, r.Kids.Select(k => new Info { W = k.W + 100, Label = k.Label + "!" }).ToList()))
                .ToList());
    }

    [Fact]
    public void An_owned_select_as_an_anonymous_type_member_still_runs_natively()
    {
        using var db = Create(Seed(), MongoQueryProvider.NativeOnly);

        var rows = db.Entities.OrderBy(r => r.Id)
            .Select(r => new { r.Name, Ws = r.Kids.Select(k => k.W + 100).ToList() })
            .ToList();

        Assert.Equal(["x:103,101", "y:"], rows.Select(r => r.Name + ":" + string.Join(",", r.Ws)));
    }

    private static SingleEntityDbContext<Root> Create(IMongoCollection<Root> collection, MongoQueryProvider mode)
        => SingleEntityDbContext.Create(
            collection,
            mb => mb.Entity<Root>().OwnsMany(e => e.Kids),
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                b.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });

    private IMongoCollection<Root> Seed()
    {
        var collection = database.MongoDatabase.GetCollection<Root>(
            TemporaryDatabaseFixtureBase.CreateCollectionName("ownedSelectCtorArg") + Guid.NewGuid().ToString("N")[..8]);
        using var db = Create(collection, MongoQueryProvider.DriverLinq);
        db.Entities.Add(new Root { Id = 1, Name = "x", Kids = [new Kid { W = 3, Label = "c" }, new Kid { W = 1, Label = "a" }] });
        db.Entities.Add(new Root { Id = 2, Name = "y", Kids = [] });
        db.SaveChanges();
        return collection;
    }
}
