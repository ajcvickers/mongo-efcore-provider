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
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A navigation declared as an interface, for which EF Core creates a <see cref="HashSet{T}"/>, selected as a list.
/// </summary>
[XUnitCollection("QueryTests")]
public class CollectionInterfaceNavigationTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Team
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public ICollection<Player> Players { get; set; } = null!;
        public ISet<Match> Matches { get; set; } = null!;
        public IList<Fan> Fans { get; set; } = null!;
        public ICollection<Colour> Colours { get; set; } = null!;
    }

    public class Player
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int? TeamId { get; set; }
        public Team? Team { get; set; }
        public Kit? Kit { get; set; }
    }

    public class Kit
    {
        public int Number { get; set; }
    }

    public class Match
    {
        public int Id { get; set; }
        public int? TeamId { get; set; }
    }

    public class Fan
    {
        public int Id { get; set; }
        public int? TeamId { get; set; }
    }

    public class Colour
    {
        public string Name { get; set; } = "";
    }

    private sealed class Db(TemporaryDatabaseFixture database, string suffix, MongoQueryProvider mode, QueryTrackingBehavior tracking)
        : DbContext(new DbContextOptionsBuilder<Db>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, b => b.UseQueryProvider(mode))
            .UseQueryTrackingBehavior(tracking)
            .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options)
    {
        public DbSet<Team> Teams { get; set; } = null!;
        public DbSet<Player> Players { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder mb)
        {
            mb.Entity<Team>(t =>
            {
                t.ToCollection("teams" + suffix);
                t.HasMany(x => x.Players).WithOne(x => x.Team).HasForeignKey(x => x.TeamId);
                t.HasMany(x => x.Matches).WithOne().HasForeignKey(x => x.TeamId);
                t.HasMany(x => x.Fans).WithOne().HasForeignKey(x => x.TeamId);
                t.OwnsMany(x => x.Colours);
            });
            mb.Entity<Player>(p =>
            {
                p.ToCollection("players" + suffix);
                p.OwnsOne(x => x.Kit);
            });
            mb.Entity<Match>().ToCollection("matches" + suffix);
            mb.Entity<Fan>().ToCollection("fans" + suffix);
        }
    }

    // Player 3 has no team, and team 2 has nothing.
    private string Seed()
    {
        var suffix = "_" + Guid.NewGuid().ToString("N")[..8];

        void Insert(string collection, params string[] documents)
            => database.MongoDatabase.GetCollection<BsonDocument>(collection + suffix).InsertMany(documents.Select(BsonDocument.Parse));

        Insert("teams", "{ _id: 1, Name: 'reds', Colours: [{ Name: 'red' }, { Name: 'white' }] }", "{ _id: 2, Name: 'blues', Colours: [] }");
        Insert("players",
            "{ _id: 1, Name: 'ann', TeamId: 1, Kit: { Number: 7 } }", "{ _id: 2, Name: 'bob', TeamId: 1, Kit: null }", "{ _id: 3, Name: 'cat', TeamId: null, Kit: null }");
        Insert("matches", "{ _id: 1, TeamId: 1 }", "{ _id: 2, TeamId: 1 }");
        Insert("fans", "{ _id: 5, TeamId: 1 }");
        return suffix;
    }

    private static string Show(List<Player> players) => $"[{string.Join(",", players.OrderBy(p => p.Id).Select(p => p.Name + p.Kit?.Number))}]";
    private static string Show(List<Match> matches) => $"[{string.Join(",", matches.Select(m => m.Id).Order())}]";
    private static string Show(List<Fan> fans) => $"[{string.Join(",", fans.Select(f => f.Id))}]";
    private static string Show(IEnumerable<Colour> colours) => $"[{string.Join(",", colours.Select(c => c.Name))}]";

    public static readonly TheoryData<MongoQueryProvider, QueryTrackingBehavior> Modes = new(
        from mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native, MongoQueryProvider.DriverLinq }
        from tracking in new[] { QueryTrackingBehavior.TrackAll, QueryTrackingBehavior.NoTracking }
        select (mode, tracking));

    [Theory]
    [MemberData(nameof(Modes))]
    public void Collections_of_the_root(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        using var db = new Db(database, Seed(), mode, tracking);

        Assert.Equal(["[ann7,bob]", "[]"], db.Teams.OrderBy(t => t.Id).Select(t => t.Players.ToList()).ToList().Select(Show));
        Assert.Equal(["reds [ann7,bob]", "blues []"],
            db.Teams.OrderBy(t => t.Id).Select(t => new { t.Name, Players = t.Players.ToList() }).ToList().Select(r => $"{r.Name} {Show(r.Players)}"));
        Assert.Equal(["reds [1,2]", "blues []"],
            db.Teams.OrderBy(t => t.Id).Select(t => new { t.Name, Matches = t.Matches.ToList() }).ToList().Select(r => $"{r.Name} {Show(r.Matches)}"));
        Assert.Equal(["reds [ann7,bob]", "blues []"],
            db.Teams.OrderBy(t => t.Id).Select(t => new { t, Players = t.Players.ToList() }).ToList().Select(r => $"{r.t.Name} {Show(r.Players)}"));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Collections_of_a_referenced_entity(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        using var db = new Db(database, Seed(), mode, tracking);

        Assert.Equal(["[ann7,bob]", "[ann7,bob]", "[]"], db.Players.OrderBy(p => p.Id).Select(p => p.Team!.Players.ToList()).ToList().Select(Show));
        Assert.Equal(["ann [1,2] [5]", "bob [1,2] [5]", "cat [] []"],
            db.Players.OrderBy(p => p.Id).Select(p => new { p.Name, Matches = p.Team!.Matches.ToList(), Fans = p.Team.Fans.ToList() }).ToList()
                .Select(r => $"{r.Name} {Show(r.Matches)} {Show(r.Fans)}"));
        Assert.Equal(["ann7 reds [ann7,bob]", "bob reds [ann7,bob]", "cat - []"],
            db.Players.OrderBy(p => p.Id).Select(p => new { p, p.Team, Players = p.Team!.Players.ToList() }).ToList()
                .Select(r => $"{r.p.Name}{r.p.Kit?.Number} {r.Team?.Name ?? "-"} {Show(r.Players)}"));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Collections_of_both_sides_of_a_join(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        using var db = new Db(database, Seed(), mode, tracking);

        Assert.Equal(["ann reds [ann7,bob] [1,2]", "bob reds [ann7,bob] [1,2]"],
            db.Teams.Join(db.Players, t => t.Id, p => p.TeamId, (t, p) => new { t.Name, Player = p.Name, Players = t.Players.ToList(), Matches = p.Team!.Matches.ToList() })
                .ToList().OrderBy(r => r.Player).Select(r => $"{r.Player} {r.Name} {Show(r.Players)} {Show(r.Matches)}"));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Owned_collection_of_a_referenced_entity(MongoQueryProvider mode, QueryTrackingBehavior tracking)
    {
        using var db = new Db(database, Seed(), mode, tracking);

        // Owned objects are tracked only with their owner.
        Assert.Equal(["[red,white] [red,white]", "[red,white] [red,white]", "[] []"],
            db.Players.OrderBy(p => p.Id).Select(p => new { p.Team, p.Team!.Colours, List = p.Team.Colours.ToList() }).ToList()
                .Select(r => $"{Show(r.Colours)} {Show(r.List)}"));
    }
}
