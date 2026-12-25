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

using System.Collections;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Linq;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Sets of <c>Include</c> paths, compared with the same graph of objects: siblings and chains, navigations declared on a base or
/// derived type, several navigations to one type, self-references, and joins or paging before the Include.
/// </summary>
[XUnitCollection("QueryTests")]
public class IncludeShapeTests(IncludeShapeTests.Data data) : IClassFixture<IncludeShapeTests.Data>
{
    // Paths separated by a space. "Special:" reads the derived type.
    public static readonly TheoryData<string> PathSets =
    [
        // One reference, from each side, on a base and a derived type.
        "Home", "Detail", "Parent", "Follower", "Special:Home", "Special:Detail", "Special:Parent", "Special:Extra", "Special:Badge",
        "Special:Patron", "Special:Protege",
        // Navigations of a derived type from the base type, also two of the same name.
        "Extra", "Badge", "Extra Badge", "Extra.Area", "Badge.Issuer",
        // Two references to one type, and what is below them.
        "Home Work", "Home.Area Work", "Home Work.Area", "Home.Area Work.Area", "Home.Shops Work", "Home Work.Shops", "Home.Shops Work.Shops",
        // Self-references.
        "Parent.Parent", "Parent.Parent.Parent", "Parent.Home Home", "Parent.Items Items", "Parent.Detail Detail",
        // Siblings below a reference.
        "Home.Area Home.Shops", "Detail.Sub Detail.Notes", "Detail.Sub Detail.Place", "Detail.Sub Detail.Place Detail.Notes",
        "Detail.Sub.Place Detail.Place.Area", "Parent.Home Parent.Work", "Parent.Home.Area Parent.Work.Area",
        // Sibling collections, with and without references.
        "Items Tags", "Items Tags Home", "Home Items Tags Work", "Home.Shops Items", "Home.Shops Items Tags", "Detail.Notes Items Tags",
        "Items.Place Tags Home.Area", "Items.Place Items.Parts Home",
        // The target is a derived type, and a navigation of its base type is below it.
        "Special:Patron.Home", "Special:Patron.Parent", "Special:Patron.Extra", "Special:Patron.Items", "Special:Patron.Home Special:Parent.Home",
        "Special:Patron.Detail Special:Detail", "Special:Badge.Issuer Special:Badge.Holders",
        // Many at once.
        "Home.Area Work.Area Parent.Home Parent.Parent Detail.Sub Detail.Notes Items.Place Tags Extra Badge"
    ];

    public static readonly TheoryData<string, string> SourcesAndPaths = CreateSourcesAndPaths();

    private static TheoryData<string, string> CreateSourcesAndPaths()
    {
        var result = new TheoryData<string, string>();
        foreach (var source in new[]
                 {
                     "where", "order", "page", "order by reference", "where on reference", "page then where on reference", "join", "left join",
                     "join twice", "join then page", "join inner", "where any", "where count then page", "page then where any", "where any then join",
                     "page then where any then join"
                 })
        {
            foreach (var paths in new[] { "Home", "Home.Shops", "Home Work", "Home.Area", "Parent.Parent", "Items", "Items Tags", "Items Tags Marks", "Home Items", "Home.Shops Items", "Detail" })
            {
                result.Add(source, paths);
            }
        }

        return result;
    }

    // Without owned or derived types, and with single references by _id, the streaming reader is used.
    [Theory]
    [InlineData("", "First")]
    [InlineData("", "First Second")]
    [InlineData("", "First.Area")]
    [InlineData("", "First.Area Second")]
    [InlineData("", "First Second.Area")]
    [InlineData("", "First.Area Second.Area")]
    [InlineData("", "First.Area.Country Second.Area.Country")]
    [InlineData("", "Previous")]
    [InlineData("", "Previous.Previous")]
    [InlineData("", "Previous.Previous.Previous")]
    [InlineData("", "Previous.First")]
    [InlineData("", "Previous.First First")]
    [InlineData("", "Previous.First Previous.Second")]
    [InlineData("", "Previous.First.Area Previous.Second.Area First.Area")]
    [InlineData("", "First.Stops Second")]
    [InlineData("", "First Second.Stops")]
    [InlineData("", "First.Stops Second.Stops")]
    [InlineData("", "Bags")]
    [InlineData("", "Bags Notes")]
    [InlineData("", "Bags Notes First")]
    [InlineData("", "Bags Notes First.Area Second.Stops")]
    [InlineData("", "Previous.Bags Bags")]
    [InlineData("", "Bags.Station First")]
    [InlineData("", "Next")]
    [InlineData("", "Next.First First")]
    [InlineData("", "Next.Next Previous")]
    [InlineData("where", "First.Stops Bags")]
    [InlineData("where", "First.Area Second.Area")]
    [InlineData("join", "First")]
    [InlineData("join", "Bags")]
    [InlineData("join", "Bags Notes")]
    [InlineData("join", "Bags Notes First.Area Second.Area Previous.Previous")]
    [InlineData("join", "First.Stops Second.Stops")]
    [InlineData("self join", "First Second")]
    [InlineData("self join", "Bags Notes Previous")]
    [InlineData("self join inner", "First Second")]
    [InlineData("self join inner", "Bags Notes Previous")]
    public void Includes_of_plain_entities_load_the_same_graph(string source, string paths)
    {
        var pathList = paths.Split(' ');
        var graph = Data.CreateTrips();
        var expected = Dump(Apply(graph.Trips.AsQueryable(), graph.Bags.AsQueryable()).ToList(), pathList);

        // The fallback answers sibling collections of a joined entity as well, and has to agree.
        MongoQueryProvider[] modes = source == "join" && paths == "Bags Notes"
            ? [MongoQueryProvider.NativeOnly, MongoQueryProvider.Native, MongoQueryProvider.DriverLinq]
            : [MongoQueryProvider.NativeOnly, MongoQueryProvider.Native];
        foreach (var mode in modes)
        {
            foreach (var tracking in new[] { false, true })
            {
                using var db = data.CreateContext(mode);
                db.ChangeTracker.QueryTrackingBehavior = tracking ? QueryTrackingBehavior.TrackAll : QueryTrackingBehavior.NoTracking;

                var actual = Dump(Include(Apply(db.Trips, db.Bags), pathList).ToList(), pathList);
                Assert.True(expected == actual, $"{mode}, tracking {tracking}\nExpected:\n{expected}\nActual:\n{actual}");
            }
        }

        IQueryable<Trip> Apply(IQueryable<Trip> trips, IQueryable<Bag> bags)
            => source switch
            {
                "" => trips.OrderBy(t => t.Id),
                "where" => trips.Where(t => t.First != null && t.First.Name != "Z").OrderBy(t => t.Id),
                "join" => trips.Join(bags, t => t.Id, b => b.TripId, (t, b) => new { t, b }).OrderBy(x => x.b.Id).Select(x => x.t),
                "self join" => trips.Join(trips, t => t.Id, u => u.PreviousId, (t, u) => new { t, u }).OrderBy(x => x.u.Id).Select(x => x.t),
                "self join inner" => trips.Join(trips, t => t.Id, u => u.PreviousId, (t, u) => new { t, u }).OrderBy(x => x.u.Id).Select(x => x.u),
                _ => throw new ArgumentOutOfRangeException(nameof(source))
            };
    }

    [Theory]
    [MemberData(nameof(PathSets))]
    public void Includes_load_the_same_graph(string paths)
        => Check("", paths);

    [Theory]
    [MemberData(nameof(SourcesAndPaths))]
    public void Includes_after_other_operators_load_the_same_graph(string source, string paths)
        => Check(source, paths);

    // EF doesn't apply an Include after such a Select, so it is on the sources of the join.
    [Theory]
    [InlineData("coalesce", "")]
    [InlineData("coalesce", "Items")]
    [InlineData("coalesce", "Items Tags")]
    [InlineData("conditional", "")]
    [InlineData("conditional", "Items")]
    [InlineData("conditional on null", "Items Tags")]
    [InlineData("coalesce then page", "Items")]
    [InlineData("choice of three", "")]
    public void One_of_two_joined_entities(string source, string paths)
    {
        var pathList = paths.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var graph = Data.CreateGraph();
        var expected = Dump(Apply(source, graph.Nodes.AsQueryable(), graph.Items.AsQueryable()).ToList(), pathList);

        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native, MongoQueryProvider.DriverLinq })
        {
            foreach (var tracking in new[] { false, true })
            {
                using var db = data.CreateContext(mode);
                db.ChangeTracker.QueryTrackingBehavior = tracking ? QueryTrackingBehavior.TrackAll : QueryTrackingBehavior.NoTracking;

                var actual = Dump(Apply(source, Include(db.Nodes, pathList), db.Items).ToList(), pathList);
                Assert.True(expected == actual, $"{mode}, tracking {tracking}\nExpected:\n{expected}\nActual:\n{actual}");
            }
        }
    }

    // The rows on the server hold both entities, so comparing them there would keep the parent of two nodes twice.
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Comparing_one_of_two_joined_entities_is_refused(MongoQueryProvider mode)
    {
        using var db = data.CreateContext(mode);
        foreach (var source in new[] { "coalesce", "conditional" })
        {
            var nodes = Apply(source, db.Nodes, db.Items);
            AssertRefused("Distinct", nodes.Distinct());
            AssertRefused("Distinct", nodes.Select(n => new { Node = n }).Distinct());
            AssertRefused("Union", nodes.Union(db.Nodes));
            AssertRefused("Union", db.Nodes.Union(nodes));
            AssertRefused("Concat", nodes.Concat(db.Nodes));
            AssertRefused("Intersect", nodes.Intersect(db.Nodes));
            AssertRefused("Except", db.Nodes.Except(nodes));
        }

        AssertRefused("Distinct", LeftJoinParent(db.Nodes).Select(x => new { Node = x.Parent ?? x.Node }).Distinct());
        AssertRefused("Distinct", LeftJoinParent(db.Nodes).Select(x => (object)(x.Parent ?? x.Node)).Distinct());

        static void AssertRefused<T>(string method, IQueryable<T> query)
        {
            var message = $"'{method}' can't be applied to an entity that is chosen";
            Assert.Contains(message, Assert.Throws<InvalidOperationException>(() => query.ToList()).Message);
            Assert.Contains(message, Assert.Throws<InvalidOperationException>(() => query.Count()).Message);
        }
    }

    // The sort is ahead of a join that gives several rows for a node: the last row is the last match of the last node.
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Last_of_a_join_after_a_sort_and_Reverse_is_refused(MongoQueryProvider mode)
    {
        var graph = Data.CreateGraph();
        using var db = data.CreateContext(mode);
        foreach (var descending in new[] { false, true })
        {
            var expected = Join(graph.Nodes.AsQueryable(), graph.Items.AsQueryable());
            var actual = Join(db.Nodes, db.Items);
            Assert.Equal(expected.Last(), actual.Last());
            Assert.Equal(expected.LastOrDefault(), actual.LastOrDefault());
            Assert.Equal(expected.Select(x => x.Item).Last(), actual.Select(x => x.Item).Last());
            Assert.Equal(expected.Skip(1).Last(), actual.Skip(1).Last());

            // Turning the sort round would not turn the items of a node round, and the driver has no Reverse.
            Assert.Equal(
                mode == MongoQueryProvider.NativeOnly ? typeof(NativeTranslationNotSupportedException) : typeof(ExpressionNotSupportedException),
                Assert.ThrowsAny<Exception>(() => actual.Reverse().ToList()).GetType());

            IQueryable<NodeAndItem> Join(IQueryable<Node> nodes, IQueryable<Item> items)
                => (descending ? nodes.OrderByDescending(n => n.Id) : nodes.OrderBy(n => n.Id))
                    .Join(items, n => n.Id, i => i.NodeId, (n, i) => new NodeAndItem { Node = n.Id, Item = i.Id });
        }
    }

    private record NodeAndItem
    {
        public int Node { get; set; }
        public int Item { get; set; }
    }

    // As above, for whole entities.
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Last_entity_of_a_join_after_a_sort(MongoQueryProvider mode)
    {
        var graph = Data.CreateGraph();
        using var db = data.CreateContext(mode);
        Assert.Equal(
            graph.Nodes.OrderByDescending(n => n.Id).Join(graph.Items, n => n.Id, i => i.NodeId, (n, i) => new { n, i }).Select(x => x.i).Last().Id,
            db.Nodes.OrderByDescending(n => n.Id).Join(db.Items, n => n.Id, i => i.NodeId, (n, i) => new { n, i }).Select(x => x.i).Last().Id);
    }

    public static readonly TheoryData<string, string> SourcesAndReducers = CreateSourcesAndReducers();

    private static TheoryData<string, string> CreateSourcesAndReducers()
    {
        var result = new TheoryData<string, string>();
        foreach (var source in new[]
                 {
                     "join", "left join", "join twice", "join then page", "join inner", "page then join", "where any then join", "one of a join",
                     "one of a join inner", "none of a join"
                 })
        {
            foreach (var reducer in new[] { "First", "FirstOrDefault", "Single", "SingleOrDefault", "Last", "LastOrDefault" })
            {
                result.Add(source, reducer);
            }
        }

        return result;
    }

    // The one row, or the exception for none or too many, is that of the joined rows. A limit ahead of the join would be of the outer documents,
    // which can have no match or several.
    [Theory]
    [MemberData(nameof(SourcesAndReducers))]
    public void One_entity_of_a_join(string source, string reducer)
    {
        var graph = Data.CreateGraph();
        foreach (var paths in new string[][] { [], ["Items", "Tags"], ["Home.Shops", "Items", "Tags", "Marks"] })
        {
            var expected = Run(Apply(source, graph.Nodes.AsQueryable(), graph.Items.AsQueryable()), paths);
            foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
            {
                using var db = data.CreateContext(mode);
                Assert.Equal(expected, Run(Include(Apply(source, db.Nodes, db.Items).AsNoTracking(), paths), paths));
            }
        }

        string Run(IQueryable<Node> nodes, string[] paths)
        {
            try
            {
                var node = reducer switch
                {
                    "First" => nodes.First(),
                    "FirstOrDefault" => nodes.FirstOrDefault(),
                    "Single" => nodes.Single(),
                    "SingleOrDefault" => nodes.SingleOrDefault(),
                    "Last" => nodes.Last(),
                    "LastOrDefault" => nodes.LastOrDefault(),
                    _ => throw new ArgumentOutOfRangeException(nameof(reducer))
                };
                return node is null ? "none" : Dump([node], paths);
            }
            catch (InvalidOperationException exception) when (exception.Message.StartsWith("Sequence contains", StringComparison.Ordinal))
            {
                return exception.Message;
            }
        }
    }

    private void Check(string source, string paths)
    {
        // The fallback answers sibling collections of a joined entity as well, and has to agree.
        MongoQueryProvider[] modes = source == "join" && paths is "Items Tags" or "Items Tags Marks"
            ? [MongoQueryProvider.NativeOnly, MongoQueryProvider.Native, MongoQueryProvider.DriverLinq]
            : [MongoQueryProvider.NativeOnly, MongoQueryProvider.Native];

        const string special = "Special:";
        var pathList = paths.Split(' ').Select(p => p.StartsWith(special, StringComparison.Ordinal) ? p[special.Length..] : p).ToArray();
        var isSpecial = paths.StartsWith(special, StringComparison.Ordinal);

        var graph = Data.CreateGraph();
        var expected = Dump(
            isSpecial ? graph.Nodes.OfType<SpecialNode>().ToList() : Apply(source, graph.Nodes.AsQueryable(), graph.Items.AsQueryable()).ToList(), pathList);

        foreach (var mode in modes)
        {
            foreach (var tracking in new[] { false, true })
            {
                using var db = data.CreateContext(mode);
                db.ChangeTracker.QueryTrackingBehavior = tracking ? QueryTrackingBehavior.TrackAll : QueryTrackingBehavior.NoTracking;

                IReadOnlyList<Node> actual = isSpecial
                    ? Include(db.Nodes.OfType<SpecialNode>().OrderBy(n => n.Id), pathList).ToList()
                    : Include(Apply(source, db.Nodes, db.Items), pathList).ToList();
                Assert.True(expected == Dump(actual, pathList), $"{mode}, tracking {tracking}\nExpected:\n{expected}\nActual:\n{Dump(actual, pathList)}");
            }
        }
    }

    private static IQueryable<T> Include<T>(IQueryable<T> source, string[] paths) where T : class
        => paths.Aggregate(source, (query, path) => query.Include(path));

    private static IQueryable<Node> Apply(string source, IQueryable<Node> nodes, IQueryable<Item> items)
        => source switch
        {
            "" => nodes.OrderBy(n => n.Id),
            "where" => nodes.Where(n => n.Rank > 1).OrderBy(n => n.Id),
            "order" => nodes.OrderByDescending(n => n.Name).ThenBy(n => n.Id),
            "page" => nodes.OrderByDescending(n => n.Id).Skip(1).Take(4),
            "order by reference" => nodes.OrderBy(n => n.Home == null ? null : n.Home.Name).ThenBy(n => n.Id),
            "where on reference" => nodes.Where(n => n.Home != null && n.Home.Name != "P2").OrderBy(n => n.Id),
            "page then where on reference" => nodes.OrderBy(n => n.Id).Take(5).Where(n => n.Home != null && n.Home.Name != "P2").OrderBy(n => n.Id),
            "join" => nodes.Join(items, n => n.Id, i => i.NodeId, (n, i) => new { n, i }).OrderBy(x => x.i.Id).Select(x => x.n),
            "left join" => nodes.GroupJoin(items, n => n.Id, i => i.NodeId, (n, g) => new { n, g })
                .SelectMany(x => x.g.DefaultIfEmpty(), (x, i) => new { x.n, i }).OrderBy(x => x.n.Id).ThenBy(x => x.i == null ? 0 : x.i.Id).Select(x => x.n),
            "join twice" => nodes.Join(items, n => n.Id, i => i.NodeId, (n, i) => new { n, i })
                .Join(nodes, x => x.n.ParentId, p => p.Id, (x, p) => new { x.n, x.i, p }).OrderBy(x => x.i.Id).Select(x => x.n),
            "join then page" => nodes.Join(items, n => n.Id, i => i.NodeId, (n, i) => new { n, i }).OrderBy(x => x.i.Id).Skip(1).Take(2).Select(x => x.n),
            "join inner" => items.Join(nodes, i => i.NodeId, n => n.Id, (i, n) => new { n, i }).OrderBy(x => x.i.Id).Select(x => x.n),
            "page then join" => nodes.OrderByDescending(n => n.Id).Take(4).Join(items, n => n.Id, i => i.NodeId, (n, i) => new { n, i })
                .OrderBy(x => x.i.Id).Select(x => x.n),
            "where any" => nodes.Where(n => n.Items.Any()).OrderBy(n => n.Id),
            "where count then page" => nodes.Where(n => n.Items.Count() < 2).OrderBy(n => n.Id).Skip(1).Take(3),
            "page then where any" => nodes.OrderBy(n => n.Id).Take(3).Where(n => n.Items.Any()),
            "where any then join" => nodes.Where(n => n.Tags.Any()).Join(items, n => n.Id, i => i.NodeId, (n, i) => new { n, i })
                .OrderBy(x => x.i.Id).Select(x => x.n),
            "page then where any then join" => nodes.OrderBy(n => n.Id).Take(3).Where(n => n.Tags.Any())
                .Join(items, n => n.Id, i => i.NodeId, (n, i) => new { n, i }).OrderBy(x => x.i.Id).Select(x => x.n),
            "one of a join" => nodes.Join(items.Where(i => i.Id == 3), n => n.Id, i => i.NodeId, (n, i) => n),
            "one of a join inner" => items.Where(i => i.Id == 3).Join(nodes, i => i.NodeId, n => n.Id, (i, n) => n),
            "none of a join" => nodes.Where(n => n.Id == -1).Join(items, n => n.Id, i => i.NodeId, (n, i) => n),
            "coalesce" => LeftJoinParent(nodes).OrderBy(x => x.Node.Id).Select(x => x.Parent ?? x.Node),
            "conditional" => LeftJoinParent(nodes).OrderBy(x => x.Node.Id).Select(x => x.Parent != null ? x.Parent : x.Node),
            "conditional on null" => LeftJoinParent(nodes).OrderBy(x => x.Node.Id).Select(x => null == x.Parent ? x.Node : x.Parent),
            "choice of three" => LeftJoinParent(nodes).OrderBy(x => x.Node.Id)
                .Select(x => x.Parent != null ? x.Parent.Parent ?? x.Parent : x.Node),
            "coalesce then page" => LeftJoinParent(nodes).OrderBy(x => x.Node.Id).Select(x => x.Parent ?? x.Node).Skip(1).Take(3),
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };

    private class NodeAndParent
    {
        public Node Node { get; set; } = null!;
        public Node? Parent { get; set; }
    }

    private static IQueryable<NodeAndParent> LeftJoinParent(IQueryable<Node> nodes)
        => nodes.GroupJoin(nodes, n => n.ParentId, p => p.Id, (n, g) => new { n, g })
            .SelectMany(x => x.g.DefaultIfEmpty(), (x, p) => new NodeAndParent { Node = x.n, Parent = p });

    // The entities, and what the paths load, in a stable text form. A path that is not loaded, or is loaded wrongly, differs.
    private static string Dump(IEnumerable<object> nodes, string[] paths)
    {
        var text = new StringBuilder();
        foreach (var node in nodes)
        {
            Write(node, paths, 0);
        }

        return text.ToString();

        void Write(object entity, IReadOnlyList<string> below, int depth)
        {
            var type = entity.GetType();
            text.Append(' ', depth * 2).Append(type.Name).Append(' ').Append(type.GetProperty("Id")!.GetValue(entity)).Append(' ')
                .Append(type.GetProperty("Name")?.GetValue(entity)).Append(' ').AppendLine((entity as Node)?.Info?.Text ?? (entity as Place)?.Address?.City);
            foreach (var group in below.GroupBy(p => p.Split('.')[0]).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                if (type.GetProperty(group.Key) is not { } navigation)
                {
                    continue; // of another derived type
                }

                var next = group.Where(p => p.Contains('.')).Select(p => p[(p.IndexOf('.') + 1)..]).ToList();
                text.Append(' ', depth * 2 + 1).AppendLine(group.Key);
                switch (navigation.GetValue(entity))
                {
                    case IEnumerable collection:
                        foreach (var element in collection.Cast<object>().OrderBy(e => (int)e.GetType().GetProperty("Id")!.GetValue(e)!))
                        {
                            Write(element, next, depth + 1);
                        }

                        break;
                    case { } reference:
                        Write(reference, next, depth + 1);
                        break;
                }
            }
        }
    }

    public class Node
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int Rank { get; set; }
        public Info? Info { get; set; }
        public int? ParentId { get; set; }
        public Node? Parent { get; set; }
        public Node? Follower { get; set; }
        public int? LeaderId { get; set; }
        public Node? Leader { get; set; }
        public int? HomeId { get; set; }
        public Place? Home { get; set; }
        public int? WorkId { get; set; }
        public Place? Work { get; set; }
        public Detail? Detail { get; set; }
        public List<Item> Items { get; set; } = [];
        public List<Tag> Tags { get; set; } = [];
        public List<Mark> Marks { get; set; } = [];
    }

    public class SpecialNode : Node
    {
        public int? ExtraId { get; set; }
        public Place? Extra { get; set; }
        public Badge? Badge { get; set; }
        public int? PatronId { get; set; }
        public SpecialNode? Patron { get; set; }
        public SpecialNode? Protege { get; set; }
    }

    public class OtherNode : Node
    {
        public int? ExtraId { get; set; }
        public Region? Extra { get; set; }
        public int? BadgeId { get; set; }
        public Badge? Badge { get; set; }
    }

    public class Info
    {
        public string? Text { get; set; }
    }

    public class Place
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public Info2? Address { get; set; }
        public int? AreaId { get; set; }
        public Region? Area { get; set; }
        public List<Shop> Shops { get; set; } = [];
    }

    public class Info2
    {
        public string? City { get; set; }
    }

    public class Region
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    public class Shop
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? PlaceId { get; set; }
    }

    public class Badge
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? NodeId { get; set; }
        public int? IssuerId { get; set; }
        public Region? Issuer { get; set; }
        public List<OtherNode> Holders { get; set; } = [];
    }

    public class Detail
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? NodeId { get; set; }
        public SubDetail? Sub { get; set; }
        public int? PlaceId { get; set; }
        public Place? Place { get; set; }
        public List<Note> Notes { get; set; } = [];
    }

    public class SubDetail
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? DetailId { get; set; }
        public int? PlaceId { get; set; }
        public Place? Place { get; set; }
    }

    public class Note
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? DetailId { get; set; }
    }

    public class Item
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? NodeId { get; set; }
        public int? PlaceId { get; set; }
        public Place? Place { get; set; }
        public List<Part> Parts { get; set; } = [];
    }

    public class Part
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? ItemId { get; set; }
    }

    public class Tag
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? NodeId { get; set; }
    }

    public class Mark
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? NodeId { get; set; }
    }

    public class Trip
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? FirstId { get; set; }
        public Station? First { get; set; }
        public int? SecondId { get; set; }
        public Station? Second { get; set; }
        public int? PreviousId { get; set; }
        public Trip? Previous { get; set; }
        public Trip? Next { get; set; }
        public List<Bag> Bags { get; set; } = [];
        public List<TripNote> Notes { get; set; } = [];
    }

    public class Station
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? AreaId { get; set; }
        public District? Area { get; set; }
        public List<Stop> Stops { get; set; } = [];
    }

    public class District
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? CountryId { get; set; }
        public Country? Country { get; set; }
    }

    public class Country
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    public class Stop
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? StationId { get; set; }
    }

    public class Bag
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? TripId { get; set; }
        public int? StationId { get; set; }
        public Station? Station { get; set; }
    }

    public class TripNote
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int? TripId { get; set; }
    }

    public class ShapeContext(DbContextOptions<ShapeContext> options) : DbContext(options)
    {
        public DbSet<Node> Nodes { get; set; } = null!;
        public DbSet<Item> Items { get; set; } = null!;
        public DbSet<Trip> Trips { get; set; } = null!;
        public DbSet<Bag> Bags { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            foreach (var type in new[]
                     {
                         typeof(Region), typeof(Shop), typeof(Place), typeof(Note), typeof(SubDetail), typeof(Detail), typeof(Part), typeof(Item),
                         typeof(Tag), typeof(Mark), typeof(Badge), typeof(Node), typeof(Country), typeof(District), typeof(Stop), typeof(Station),
                         typeof(Bag), typeof(TripNote), typeof(Trip)
                     })
            {
                modelBuilder.Entity(type).Property("Id").ValueGeneratedNever();
            }

            modelBuilder.Entity<Trip>(b =>
            {
                b.HasOne(t => t.First).WithMany().HasForeignKey(t => t.FirstId);
                b.HasOne(t => t.Second).WithMany().HasForeignKey(t => t.SecondId);
                b.HasOne(t => t.Previous).WithOne(t => t.Next).HasForeignKey<Trip>(t => t.PreviousId);
                b.HasMany(t => t.Bags).WithOne().HasForeignKey(x => x.TripId);
                b.HasMany(t => t.Notes).WithOne().HasForeignKey(x => x.TripId);
            });
            modelBuilder.Entity<Station>().HasMany(x => x.Stops).WithOne().HasForeignKey(x => x.StationId);

            modelBuilder.Entity<Node>(b =>
            {
                b.OwnsOne(n => n.Info);
                b.HasOne(n => n.Parent).WithMany().HasForeignKey(n => n.ParentId);
                b.HasOne(n => n.Leader).WithOne(n => n.Follower).HasForeignKey<Node>(n => n.LeaderId);
                b.HasOne(n => n.Home).WithMany().HasForeignKey(n => n.HomeId);
                b.HasOne(n => n.Work).WithMany().HasForeignKey(n => n.WorkId);
                b.HasOne(n => n.Detail).WithOne().HasForeignKey<Detail>(d => d.NodeId);
                b.HasMany(n => n.Items).WithOne().HasForeignKey(i => i.NodeId);
                b.HasMany(n => n.Tags).WithOne().HasForeignKey(t => t.NodeId);
                b.HasMany(n => n.Marks).WithOne().HasForeignKey(m => m.NodeId);
            });
            modelBuilder.Entity<SpecialNode>(b =>
            {
                b.HasOne(n => n.Extra).WithMany().HasForeignKey(n => n.ExtraId);
                b.Property(n => n.ExtraId).HasElementName("SpecialExtraId");
                b.HasOne(n => n.Badge).WithOne().HasForeignKey<Badge>(e => e.NodeId);
                b.HasOne(n => n.Patron).WithOne(n => n.Protege).HasForeignKey<SpecialNode>(n => n.PatronId);
            });
            modelBuilder.Entity<OtherNode>(b =>
            {
                b.HasOne(n => n.Extra).WithMany().HasForeignKey(n => n.ExtraId);
                b.HasOne(n => n.Badge).WithMany(e => e.Holders).HasForeignKey(n => n.BadgeId);
            });
            modelBuilder.Entity<Place>(b =>
            {
                b.OwnsOne(p => p.Address);
                b.HasMany(p => p.Shops).WithOne().HasForeignKey(s => s.PlaceId);
            });
        }
    }

    public class Data : TemporaryDatabaseFixture
    {
        private bool _seeded;

        public ShapeContext CreateContext(MongoQueryProvider mode)
        {
            lock (this)
            {
                if (!_seeded)
                {
                    using var seed = Create(MongoQueryProvider.Native);
                    var graph = CreateGraph();
                    seed.AddRange(graph.Nodes);
                    seed.AddRange(graph.Items);
                    seed.AddRange(CreateTrips().Trips);
                    seed.SaveChanges();

                    // A reference that is not there is a missing element in some documents and null in others.
                    var nodes = MongoDatabase.GetCollection<BsonDocument>("Nodes");
                    foreach (var name in new[] { "ParentId", "HomeId", "WorkId" })
                    {
                        nodes.UpdateMany(
                            new BsonDocument { { name, BsonNull.Value }, { "_id", new BsonDocument("$gt", 3) } },
                            new BsonDocument("$unset", new BsonDocument(name, "")));
                    }

                    _seeded = true;
                }
            }

            return Create(mode);
        }

        private ShapeContext Create(MongoQueryProvider mode)
            => new(new DbContextOptionsBuilder<ShapeContext>()
                .UseMongoDB(Client, MongoDatabase.DatabaseNamespace.DatabaseName, o => o.UseQueryProvider(mode))
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
                .Options);

        public static (List<Trip> Trips, List<Bag> Bags) CreateTrips()
        {
            var country = new Country { Id = 1, Name = "Y1" };
            District[] areas = [new() { Id = 1, Name = "R1", Country = country }, new() { Id = 2, Name = "R2" }];
            Station[] stations =
            [
                new() { Id = 1, Name = "X1", Area = areas[0], Stops = [new() { Id = 1, Name = "S1" }, new() { Id = 2, Name = "S2" }] },
                new() { Id = 2, Name = "X2", Area = areas[1], Stops = [new() { Id = 3, Name = "S3" }] },
                new() { Id = 3, Name = "X3" }
            ];
            var first = new Trip
            {
                Id = 1, Name = "T1", First = stations[0], Second = stations[1],
                Bags = [new() { Id = 1, Name = "B1", TripId = 1, Station = stations[0] }, new() { Id = 2, Name = "B2", TripId = 1 }],
                Notes = [new() { Id = 1, Name = "N1" }]
            };
            var second = new Trip
            {
                Id = 2, Name = "T2", Previous = first, PreviousId = 1, Second = stations[0], Bags = [new() { Id = 3, Name = "B3", TripId = 2, Station = stations[2] }]
            };
            var third = new Trip { Id = 3, Name = "T3", Previous = second, PreviousId = 2, First = stations[2], Notes = [new() { Id = 2, Name = "N2" }] };
            var fourth = new Trip { Id = 4, Name = "T4", Previous = third, PreviousId = 3, First = stations[1], Second = stations[1] };
            var fifth = new Trip { Id = 5, Name = "T5" };
            first.Next = second;
            second.Next = third;
            third.Next = fourth;

            List<Trip> trips = [first, second, third, fourth, fifth];
            return (trips, [.. trips.SelectMany(t => t.Bags)]);
        }

        public static (List<Node> Nodes, List<Item> Items) CreateGraph()
        {
            Region[] regions = [new() { Id = 1, Name = "R1" }, new() { Id = 2, Name = "R2" }];
            Place[] places =
            [
                new() { Id = 1, Name = "P1", Address = new Info2 { City = "C1" }, Area = regions[0], Shops = [new() { Id = 1, Name = "S1" }, new() { Id = 2, Name = "S2" }] },
                new() { Id = 2, Name = "P2", Address = new Info2 { City = "C2" }, Area = regions[1], Shops = [new() { Id = 3, Name = "S3" }] },
                new() { Id = 3, Name = "P3" }
            ];
            var issued = new Badge { Id = 2, Name = "B2", Issuer = regions[1] };

            var first = new Node { Id = 1, Name = "N1", Rank = 1, Info = new Info { Text = "I1" }, Home = places[0], Work = places[1] };
            var second = new SpecialNode
            {
                Id = 2, Name = "N2", Rank = 2, Info = new Info { Text = "I2" }, Parent = first, Leader = first, Home = places[1], Work = places[0], Extra = places[2],
                Badge = new Badge { Id = 1, Name = "B1", Issuer = regions[0] }
            };
            var third = new OtherNode { Id = 3, Name = "N3", Rank = 3, Parent = second, Work = places[2], Extra = regions[1], Badge = issued };
            var fourth = new SpecialNode
            {
                Id = 4, Name = "N4", Rank = 4, Info = new Info { Text = "I4" }, Parent = third, Leader = second, Home = places[2], Extra = places[0], Patron = second
            };
            var fifth = new Node { Id = 5, Name = "N5", Rank = 5 };
            var sixth = new SpecialNode { Id = 6, Name = "N6", Rank = 1, Home = places[0], Work = places[0], Patron = fourth };
            first.Follower = second;
            second.Follower = fourth;
            second.Protege = fourth;
            fourth.Protege = sixth;
            issued.Holders.Add(third);

            first.Detail = new Detail
            {
                Id = 1, Name = "D1", Place = places[1], Sub = new SubDetail { Id = 1, Name = "U1", Place = places[0] },
                Notes = [new() { Id = 1, Name = "O1" }, new() { Id = 2, Name = "O2" }]
            };
            second.Detail = new Detail { Id = 2, Name = "D2" };
            fourth.Detail = new Detail { Id = 3, Name = "D3", Place = places[0], Notes = [new() { Id = 3, Name = "O3" }] };
            first.Items =
            [
                new() { Id = 1, Name = "T1", NodeId = 1, Place = places[0], Parts = [new() { Id = 1, Name = "A1" }] }, new() { Id = 2, Name = "T2", NodeId = 1 }
            ];
            second.Items = [new() { Id = 3, Name = "T3", NodeId = 2, Place = places[1] }];
            fourth.Items = [new() { Id = 4, Name = "T4", NodeId = 4, Place = places[2] }];
            first.Tags = [new() { Id = 1, Name = "G1" }];
            third.Tags = [new() { Id = 2, Name = "G2" }, new() { Id = 3, Name = "G3" }];
            second.Marks = [new() { Id = 1, Name = "M1" }, new() { Id = 2, Name = "M2" }];

            List<Node> nodes = [first, second, third, fourth, fifth, sixth];
            foreach (var node in nodes)
            {
                node.ParentId = node.Parent?.Id;
            }

            return (nodes, [.. nodes.SelectMany(n => n.Items)]);
        }
    }
}
