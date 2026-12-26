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
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;
using Xunit;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Final selectors that the server can't evaluate as a whole (#288): the native pipeline returns whole documents and
/// the client evaluates the selector over them. The expected rows are what the selector gives over objects.
/// </summary>
public class NativeClientEvaluatedProjectionTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    private enum Difficulty
    {
        Unknown,
        Hard
    }

    private class Gear
    {
        public ObjectId Id { get; set; }
        public int Order { get; set; }
        public string FullName { get; set; } = "";
        public string Nickname { get; set; } = "";
        public string? LeaderNickname { get; set; }
        public Difficulty Difficulty { get; set; }
        public Address Address { get; set; } = new();
        public List<Post> Posts { get; set; } = [];
    }

    private class Address
    {
        private readonly Dictionary<string, object?> _values = new();

        public object? this[string name]
        {
            get => _values.GetValueOrDefault(name);
            set => _values[name] = value;
        }
    }

    private class Post
    {
        public string Heading { get; set; } = "";
    }

    private record Pair(string First, string Second);

    private static string ClientMethod(Gear gear, string name) => gear.Nickname + ":" + name;

    private static Gear MakeGear(string? leader, string name) => new() { LeaderNickname = leader, FullName = name };

    private SingleEntityDbContext<Gear> CreateContext()
    {
        var name = TemporaryDatabaseFixtureBase.CreateCollectionName("ClientProjection") + Guid.NewGuid().ToString("N")[..8];
        var documents = database.MongoDatabase.GetCollection<BsonDocument>(name);
        documents.InsertMany([
            new BsonDocument
            {
                { "_id", ObjectId.GenerateNewId() }, { "Order", 1 }, { "FullName", "Augustus Cole" }, { "Nickname", "Cole" },
                { "LeaderNickname", "Marcus" }, { "Difficulty", "Unknown" },
                { "Address", new BsonDocument("AddressLine", "1 First Street") },
                { "Posts", new BsonArray { new BsonDocument("Heading", "a"), new BsonDocument("Heading", "b") } }
            },
            new BsonDocument
            {
                { "_id", ObjectId.GenerateNewId() }, { "Order", 2 }, { "FullName", "Dominic Santiago" }, { "Nickname", "Dom" },
                { "LeaderNickname", BsonNull.Value }, { "Difficulty", "Hard" },
                { "Address", new BsonDocument("AddressLine", "2 Second Street") },
                { "Posts", new BsonArray { new BsonDocument("Heading", "c") } }
            }
        ]);

        return SingleEntityDbContext.Create(
            database.OpenCollection<Gear>(name),
            modelBuilderAction: mb => mb.Entity<Gear>(e =>
            {
                e.Property(g => g.Difficulty).HasConversion<string>();
                e.OwnsOne(g => g.Address, a => a.IndexerProperty<string>("AddressLine"));
                e.OwnsMany(g => g.Posts);
            }),
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(MongoQueryProvider.NativeOnly);
            });
    }

    private static IQueryable<Gear> Gears(SingleEntityDbContext<Gear> db)
        => db.Entities.AsNoTracking().OrderBy(g => g.Order);

    [Fact]
    public void Conditional_over_objects()
    {
        using var db = CreateContext();

        var names = Gears(db)
            .Select(g => g.LeaderNickname != null ? new { Name = g.Nickname } : new { Name = g.FullName })
            .ToList()
            .Select(r => r.Name);

        Assert.Equal(["Cole", "Dominic Santiago"], names);
    }

    [Fact]
    public void Coalesce_over_objects()
    {
        using var db = CreateContext();

        var names = Gears(db)
            .Select(g => new { Name = g.LeaderNickname } ?? new { Name = (string?)g.FullName })
            .ToList()
            .Select(r => r.Name);

        Assert.Equal(["Marcus", null], names);
    }

    [Fact]
    public void Equality_on_a_value_converted_property()
    {
        using var db = CreateContext();

        Assert.Equal([true, false], Gears(db).Select(g => g.Difficulty == Difficulty.Unknown).ToList());
    }

    [Fact]
    public void Indexer_property_of_an_owned_type()
    {
        using var db = CreateContext();

        Assert.Equal(["1 First Street", "2 Second Street"],
            Gears(db).Select(g => (string?)g.Address["AddressLine"]).ToList());
    }

    [Fact]
    public void Key_value_pair_tuple_and_positional_record()
    {
        using var db = CreateContext();

        Assert.Equal([new("COLE", "Augustus Cole"), new("DOM", "Dominic Santiago")],
            Gears(db).Select(g => new KeyValuePair<string, string>(g.Nickname.ToUpper(), g.FullName)).ToList());
        Assert.Equal([new("COLE", "Augustus Cole"), new("DOM", "Dominic Santiago")],
            Gears(db).Select(g => new Tuple<string, string>(g.Nickname.ToUpper(), g.FullName)).ToList());
        Assert.Equal([new("COLE", "Augustus Cole"), new("DOM", "Dominic Santiago")],
            Gears(db).Select(g => new Pair(g.Nickname.ToUpper(), g.FullName)).ToList());
    }

    [Fact]
    public void Arithmetic_over_a_collection_count()
    {
        using var db = CreateContext();

        Assert.Equal([4, 2], Gears(db).Select(g => g.Posts.Count * 2).ToList());
    }

    [Fact]
    public void Member_of_the_first_element()
    {
        using var db = CreateContext();

        Assert.Equal(["a", "c"], Gears(db).Select(g => g.Posts.First().Heading).ToList());
    }

    [Fact]
    public void Client_method_that_uses_the_entity_twice()
    {
        using var db = CreateContext();

        Assert.Equal(["Cole:Cole", "Dom:Dom"], Gears(db).Select(g => ClientMethod(g, g.Nickname)).ToList());
    }

    // The constructed type is the entity's own: it is still a projection, not an entity to read from the document.
    [Fact]
    public void Entity_that_the_selector_constructs()
    {
        using var db = CreateContext();

        Assert.Equal(["Cole:Cole", "Dom:Dom"],
            Gears(db).Select(g => new Gear { FullName = ClientMethod(g, g.Nickname) }).ToList().Select(g => g.FullName));
        Assert.Equal(["1", "2"],
            Gears(db).Select(g => new Gear { Nickname = g.Order.ToString("X") }).ToList().Select(g => g.Nickname));
    }

    // The result type is the entity's own, and the selector is a method call: the values are still read for its arguments.
    [Fact]
    public void Entity_that_a_client_method_constructs()
    {
        using var db = CreateContext();

        Assert.Equal([("Marcus", "x"), (null, "x")],
            Gears(db).Select(g => MakeGear(g.LeaderNickname, "x")).ToList().Select(g => (g.LeaderNickname, g.FullName)));
        Assert.Equal([("Marcus", "Cole"), (null, "Dom")],
            Gears(db).Select(g => MakeGear(g.LeaderNickname, g.Nickname)).ToList().Select(g => (g.LeaderNickname, g.FullName)));
    }

    [Fact]
    public void Member_of_the_first_element_in_a_tracking_query()
    {
        using var db = CreateContext();

        Assert.Equal(["a", "c"], db.Entities.OrderBy(g => g.Order).Select(g => g.Posts.First().Heading).ToList());
    }

    // The current date and time is the server's (#281), so what the server can't compute from it is refused, not evaluated here.
    [Fact]
    public void Selector_that_reads_the_clock_is_not_evaluated_on_the_client()
    {
        using var db = CreateContext();

        Assert.Throws<NativeTranslationNotSupportedException>(
            () => Gears(db).Select(g => ClientMethod(g, g.Nickname + DateTime.UtcNow)).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(
            () => Gears(db).Select(g => new { N = ClientMethod(g, g.Nickname), At = DateTime.UtcNow }).ToList());
    }
}
