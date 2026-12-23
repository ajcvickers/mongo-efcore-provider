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


using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Predicates that render as query operators rather than <c>$expr</c>, so an index on the field can be used (#195): each returns the rows
/// LINQ to Objects returns over null, missing and non-null values, and the filter has no <c>$expr</c>.
/// </summary>
public class NativeIndexablePredicateTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Row
    {
        public int Id { get; set; }
        public string? Maybe { get; set; }
        public int Number { get; set; }
        public int? MaybeNumber { get; set; }
        public bool Flag { get; set; }
        public string Label { get; set; } = "";
        public List<Part> Parts { get; set; } = [];
    }

    public class Part
    {
        public string? Name { get; set; }
        public int Rank { get; set; }
    }

    // One list for all of a test's contexts: a context's options, and so its log target, are cached per collection.
    private readonly List<string> _logs = [];

    // Lower-case ASCII letters only, so that .NET's culture order is the server's binary order.
    private TestCollection<Row> Seed(string name, params object?[] values)
    {
        var collection = database.NewCollection<Row>(name, values);
        BsonDocument Doc(int id, BsonValue? maybe, int number, BsonValue? maybeNumber, bool flag, string label, params BsonDocument[] parts)
        {
            var document = new BsonDocument { { "_id", id }, { "Number", number }, { "Flag", flag }, { "Label", label }, { "Parts", new BsonArray(parts) } };
            if (maybe is not null)
                document.Add("Maybe", maybe);
            if (maybeNumber is not null)
                document.Add("MaybeNumber", maybeNumber);
            return document;
        }

        static BsonDocument Part(BsonValue? partName, int rank)
        {
            var document = new BsonDocument("Rank", rank);
            if (partName is not null)
                document.Add("Name", partName);
            return document;
        }

        collection.Insert(
            Doc(1, "a", -3, 3, true, "x", Part("a", 1)),
            Doc(2, "m", -2, -3, false, "longer", Part("z", 2), Part("a", 4)),
            Doc(3, "z", 0, 4, true, "longer"),
            Doc(4, "", 1, BsonNull.Value, false, "x", Part(BsonNull.Value, 3)),
            Doc(5, BsonNull.Value, 2, 1, true, "x", Part(null, 2)),
            Doc(6, null, 3, null, false, "longer", Part("m", 1)));
        return collection;
    }

    private static List<Row> Expected =>
    [
        new() { Id = 1, Maybe = "a", Number = -3, MaybeNumber = 3, Flag = true, Label = "x", Parts = [new() { Name = "a", Rank = 1 }] },
        new() { Id = 2, Maybe = "m", Number = -2, MaybeNumber = -3, Label = "longer", Parts = [new() { Name = "z", Rank = 2 }, new() { Name = "a", Rank = 4 }] },
        new() { Id = 3, Maybe = "z", Number = 0, MaybeNumber = 4, Flag = true, Label = "longer" },
        new() { Id = 4, Maybe = "", Number = 1, Label = "x", Parts = [new() { Rank = 3 }] },
        new() { Id = 5, Number = 2, MaybeNumber = 1, Flag = true, Label = "x", Parts = [new() { Rank = 2 }] },
        new() { Id = 6, Number = 3, Label = "longer", Parts = [new() { Name = "m", Rank = 1 }] }
    ];

    // Returns the executed pipeline.
    private BsonArray AssertSameRows(
        TestCollection<Row> collection, Expression<Func<Row, bool>> predicate, bool indexable = true)
    {
        using var db = SingleEntityDbContext.Create(
            collection,
            optionsBuilderAction: b =>
            {
                b.LogTo(_logs.Add).EnableSensitiveDataLogging()
                    .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(MongoQueryProvider.NativeOnly);
            });

        _logs.Clear();
        var actual = db.Entities.AsNoTracking().Where(predicate).OrderBy(r => r.Id).Select(r => r.Id).ToList();

        Assert.Equal(Expected.Where(predicate.Compile()).Select(r => r.Id).ToList(), actual);
        var mql = Assert.Single(_logs, l => l.Contains("Executed MQL query"));
        Assert.Equal(indexable, !mql.Contains("$expr"));

        const string call = ".aggregate(";
        var start = mql.IndexOf(call, StringComparison.Ordinal) + call.Length;
        return BsonSerializer.Deserialize<BsonArray>(mql[start..(mql.LastIndexOf(')'))]);
    }

    [Fact]
    public void Compare_with_a_constant_over_a_nullable_field()
    {
        var c = Seed(nameof(Compare_with_a_constant_over_a_nullable_field));
        AssertSameRows(c, r => string.Compare(r.Maybe, "m") > 0);
        AssertSameRows(c, r => string.Compare(r.Maybe, "m") >= 0);
        AssertSameRows(c, r => string.Compare(r.Maybe, "m") < 0);
        AssertSameRows(c, r => string.Compare(r.Maybe, "m") <= 0);
        AssertSameRows(c, r => string.Compare(r.Maybe, "m") == 0);
        AssertSameRows(c, r => string.Compare(r.Maybe, "m") != 0);
        AssertSameRows(c, r => string.Compare("m", r.Maybe) > 0);
        AssertSameRows(c, r => !(string.Compare(r.Maybe, "m") > 0));
        AssertSameRows(c, r => !(string.Compare(r.Maybe, "m") < 0));
    }

    [Theory]
    [InlineData("m")]
    [InlineData("")]
    [InlineData(null)]
    public void Compare_with_a_parameter_over_a_nullable_field(string? value)
    {
        var c = Seed(nameof(Compare_with_a_parameter_over_a_nullable_field), value ?? "null");
        AssertSameRows(c, r => string.Compare(r.Maybe, value) > 0);
        AssertSameRows(c, r => string.Compare(r.Maybe, value) >= 0);
        AssertSameRows(c, r => string.Compare(r.Maybe, value) < 0);
        AssertSameRows(c, r => string.Compare(r.Maybe, value) <= 0);
        AssertSameRows(c, r => string.Compare(r.Maybe, value) == 0);
        AssertSameRows(c, r => string.Compare(r.Maybe, value) != 0);
        AssertSameRows(c, r => string.Compare(value, r.Maybe) > 0);
        AssertSameRows(c, r => !(string.Compare(r.Maybe, value) <= 0));
    }

    [Fact]
    public void Modulo_against_a_constant()
    {
        var c = Seed(nameof(Modulo_against_a_constant));
        AssertSameRows(c, r => r.Number % 2 == 0);
        AssertSameRows(c, r => r.Number % 2 == 1);
        AssertSameRows(c, r => r.Number % 2 == -1);
        AssertSameRows(c, r => r.Number % 2 != 1);
        AssertSameRows(c, r => !(r.Number % 2 == 1));
        AssertSameRows(c, r => r.MaybeNumber % 2 == 1);
        AssertSameRows(c, r => r.MaybeNumber % 2 != 1);
        AssertSameRows(c, r => !(r.MaybeNumber % 2 == 1));
    }

    [Fact]
    public void Double_negated_bool()
        => AssertSameRows(Seed(nameof(Double_negated_bool)), r => !!r.Flag);

    [Fact]
    public void Negated_conjunctions()
    {
        var c = Seed(nameof(Negated_conjunctions));
        AssertSameRows(c, r => !(r.MaybeNumber % 2 == 1 && string.Compare(r.Maybe, "m") > 0 && r.Number > 0));
        AssertSameRows(c, r => !(r.MaybeNumber % 2 == 1 || string.Compare(r.Maybe, "m") > 0));
        AssertSameRows(c, r => !(r.MaybeNumber % 2 == 1 && r.Label.Length > 3), indexable: false);
        AssertSameRows(c, r => !(string.Compare(r.Maybe, "m") > 0 || r.Label.Length > 3), indexable: false);
    }

    [Fact]
    public void Inside_an_owned_collection()
    {
        var c = Seed(nameof(Inside_an_owned_collection));
        AssertSameRows(c, r => r.Parts.Any(p => string.Compare(p.Name, "m") < 0));
        AssertSameRows(c, r => r.Parts.All(p => string.Compare(p.Name, "m") < 0));
        AssertSameRows(c, r => r.Parts.All(p => string.Compare(p.Name, "m") >= 0));
        AssertSameRows(c, r => r.Parts.Any(p => p.Rank % 2 == 1));
        AssertSameRows(c, r => r.Parts.All(p => p.Rank % 2 == 0));
    }

    // The point of the operator forms: the server can satisfy the predicate from an index.
    [Fact]
    public void An_index_is_used()
    {
        var c = Seed(nameof(An_index_is_used));
        c.Indexes.CreateOne(new CreateIndexModel<BsonDocument>(new BsonDocument("Maybe", 1)));
        c.Indexes.CreateOne(new CreateIndexModel<BsonDocument>(new BsonDocument("Number", 1)));

        var value = "m";
        AssertUsesIndex(r => string.Compare(r.Maybe, "m") > 0);
        AssertUsesIndex(r => string.Compare(r.Maybe, "m") < 0);
        AssertUsesIndex(r => string.Compare(r.Maybe, value) > 0);
        AssertUsesIndex(r => string.Compare(r.Maybe, value) <= 0);
        AssertUsesIndex(r => r.Number % 2 == 1);

        void AssertUsesIndex(Expression<Func<Row, bool>> predicate)
        {
            // The $match alone: the $sort on _id would give the planner a reason to prefer the _id index over this few rows.
            var match = AssertSameRows(c, predicate)[0]["$match"].AsBsonDocument;
            var plan = c.Database.RunCommand<BsonDocument>(new BsonDocument(
                "explain", new BsonDocument { { "find", c.Name }, { "filter", match } }));
            Assert.Contains("IXSCAN", plan["queryPlanner"]["winningPlan"].ToJson());
        }
    }
}
