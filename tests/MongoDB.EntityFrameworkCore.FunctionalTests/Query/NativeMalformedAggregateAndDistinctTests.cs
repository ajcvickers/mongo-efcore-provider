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
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Malformed documents (a non-nullable element MISSING, or an explicit BSON null) reaching a value that isn't a
/// projection read: a terminal <c>Min</c>/<c>Max</c>/<c>Average</c>, and a projected <c>Distinct</c> over a bare stored
/// field. Each row set is checked against what canonical main (driver LINQ, upstream/main dec7e26f, EF10 probe) answered.
/// </summary>
public class NativeMalformedAggregateAndDistinctTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    public class Item
    {
        public ObjectId Id { get; set; }
        public string Title { get; set; } = "";
        public int Rank { get; set; }
        public int? Score { get; set; }
        public long Big { get; set; }
        public bool Flag { get; set; }
        public DateTime When { get; set; }
        public int Conv { get; set; }
        public Color E { get; set; }
        public Color EStr { get; set; }
        public ByteColor EB { get; set; }
        public LongColor EL { get; set; }
    }

    public enum Color { Red, Green, Blue }

    public enum ByteColor : byte { Red, Green, Blue }

    public enum LongColor : long { Red, Green, Blue }

    private const string Throws = "throws";

    // Row sets: c (Rank/Score/Big missing), d (explicit null), abc, abd, cd. a: Rank 1, Score 5, Big 10; b: Rank 2, Big 20.
    private static readonly string[] RowSets = ["c", "d", "abc", "abd", "cd"];

    // Not compared: the row set's result order is unspecified on the server (a missing and a null sort key tie).
    private const string Unordered = "unordered";

    /// <summary>
    /// Main's answers per row set. Main's <c>Min</c>/<c>Max</c> reduce <c>{_v: value}</c> documents, which order a MISSING
    /// value (<c>{}</c>, read as <c>default</c>) below a null (read: throws) below any number; its <c>Average</c> answers null
    /// (throws) when no row has a number; its projected <c>Distinct</c> groups the projected document, so MISSING
    /// (<c>default</c>) and null (throws) are two values. A type-changing cast (<c>(long)x.Rank</c>) renders as
    /// <c>$toLong</c>, null for both.
    /// </summary>
    public static readonly Dictionary<string, (Func<IQueryable<Item>, string> Run, string[] Main)> MainParityShapes = new()
    {
        ["max_bare"] = (q => One(q.Max(x => x.Rank)), ["0", Throws, "2", "2", Throws]),
        ["min_bare"] = (q => One(q.Min(x => x.Rank)), ["0", Throws, "0", Throws, "0"]),
        ["avg_bare"] = (q => One(q.Average(x => x.Rank)), [Throws, Throws, "1.5", "1.5", Throws]),
        ["selmax_bare"] = (q => One(q.Select(x => x.Rank).Max()), ["0", Throws, "2", "2", Throws]),
        ["selmin_bare"] = (q => One(q.Select(x => x.Rank).Min()), ["0", Throws, "0", Throws, "0"]),
        ["max_condelse"] = (q => One(q.Max(x => x.Rank > 1 ? -1 : x.Rank)), ["0", Throws, "1", "1", Throws]),
        ["min_condelse"] = (q => One(q.Min(x => x.Rank > 1 ? -1 : x.Rank)), ["0", Throws, "0", Throws, "0"]),
        ["avg_condelse"] = (q => One(q.Average(x => x.Rank > 1 ? -1 : x.Rank)), [Throws, Throws, "0", "0", Throws]),
        ["max_add1"] = (q => One(q.Max(x => x.Rank + 1)), [Throws, Throws, "3", "3", Throws]),
        ["min_add1"] = (q => One(q.Min(x => x.Rank + 1)), [Throws, Throws, Throws, Throws, Throws]),
        ["avg_add1"] = (q => One(q.Average(x => x.Rank + 1)), [Throws, Throws, "2.5", "2.5", Throws]),
        ["max_castlong"] = (q => One(q.Max(x => (long)x.Rank)), [Throws, Throws, "2", "2", Throws]),
        ["selmax_castlong"] = (q => One(q.Select(x => (long)x.Rank).Max()), [Throws, Throws, "2", "2", Throws]),
        ["min_castlong_nullable"] = (q => One(q.Min(x => (long)x.Score!)), [Throws, Throws, Throws, Throws, Throws]),
        ["max_castint"] = (q => One(q.Max(x => (int)x.Rank)), ["0", Throws, "2", "2", Throws]),
        ["max_long"] = (q => One(q.Max(x => x.Big)), ["0", Throws, "20", "20", Throws]),
        ["max_scorevalue"] = (q => One(q.Max(x => x.Score!.Value)), ["0", Throws, "5", "5", Throws]),
        ["min_scorevalue"] = (q => One(q.Min(x => x.Score!.Value)), ["0", Throws, "0", "0", "0"]),
        ["distinct_bare"] = (q => Sorted(q.Select(x => x.Rank).Distinct()), ["0", Throws, "0,1,2", Throws, Throws]),
        ["distinct_castint"] = (q => Sorted(q.Select(x => (int)x.Rank).Distinct()), ["0", Throws, "0,1,2", Throws, Throws]),
        ["distinct_castlong"] = (q => Sorted(q.Select(x => (long)x.Rank).Distinct()), [Throws, Throws, Throws, Throws, Throws]),
        // The driver's $toLong answers null for MISSING too, so a MISSING and a null row are one group.
        ["distinct_castlong_count"] = (q => One(q.Select(x => (long)x.Rank).Distinct().Count()), ["1", "1", "3", "3", "1"]),
        ["distinct_long"] = (q => Sorted(q.Select(x => x.Big).Distinct()), ["0", Throws, "0,10,20", Throws, Throws]),
        ["distinct_castint_nullable"] = (q => Sorted(q.Select(x => (int)x.Score!).Distinct()), ["0", Throws, "0,5", Throws, Throws]),
        ["distinct_castlong_nullable"] = (q => Sorted(q.Select(x => (long)x.Score!).Distinct()), [Throws, Throws, Throws, Throws, Throws]),
        ["distinct_anon"] = (q => Sorted(q.Select(x => new { x.Rank }).Distinct().AsEnumerable().Select(a => a.Rank)), ["0", Throws, "0,1,2", Throws, Throws]),
        ["distinct_anon2"] = (q => Sorted(q.Select(x => new { x.Title, x.Rank }).Distinct().AsEnumerable().Select(a => a.Rank)), ["0", Throws, "0,1,2", Throws, Throws]),
        ["distinct_count"] = (q => One(q.Select(x => x.Rank).Distinct().Count()), ["1", "1", "3", "3", "2"]),
        ["distinct_max"] = (q => One(q.Select(x => x.Rank).Distinct().Max()), ["0", Throws, "2", "2", Throws]),
        ["distinct_min"] = (q => One(q.Select(x => x.Rank).Distinct().Min()), ["0", Throws, "0", Throws, "0"]),
        ["distinct_first"] = (q => One(q.Select(x => x.Rank).Distinct().OrderBy(v => v).First()), ["0", Throws, "0", Throws, Unordered]),
        // An enum's cast to its underlying type: the driver drops it, so MISSING reads default and null throws.
        ["castint_enum"] = (q => Sorted(q.Select(x => (int)x.E)), ["0", Throws, "0,1,2", Throws, Throws]),
        ["anon_castint_enum"] = (q => Sorted(q.Select(x => new { V = (int)x.E }).AsEnumerable().Select(a => a.V)), ["0", Throws, "0,1,2", Throws, Throws]),
        ["distinct_castint_enum"] = (q => Sorted(q.Select(x => (int)x.E).Distinct()), ["0", Throws, "0,1,2", Throws, Throws]),
        ["distinct_castint_enum_count"] = (q => One(q.Select(x => (int)x.E).Distinct().Count()), ["1", "1", "3", "3", "2"]),
        // A long-backed enum's cast to its underlying type relabels like an int-backed one (stored Int64).
        ["castlong_enum_long"] = (q => Sorted(q.Select(x => (long)x.EL)), ["0", Throws, "0,1,2", Throws, Throws]),
        ["anon_castlong_enum_long"] = (q => Sorted(q.Select(x => new { V = (long)x.EL }).AsEnumerable().Select(a => a.V)), ["0", Throws, "0,1,2", Throws, Throws]),
        ["distinct_castlong_enum_long"] = (q => Sorted(q.Select(x => (long)x.EL).Distinct()), ["0", Throws, "0,1,2", Throws, Throws]),
        ["distinct_castlong_enum_long_count"] = (q => One(q.Select(x => (long)x.EL).Distinct().Count()), ["1", "1", "3", "3", "2"]),
        ["castlong_nullable"] = (q => Sorted(q.Select(x => (long)x.Score!)), [Throws, Throws, Throws, Throws, Throws]),
        // The driver's BooleanSerializer reads an explicit null as false, so a malformed bool never throws on main.
        ["flag_bare"] = (q => Sorted(q.Select(x => x.Flag)), ["False", "False", "False,False,True", "False,False,True", "False,False"]),
        ["flag_anon"] = (q => Sorted(q.Select(x => new { x.Flag }).AsEnumerable().Select(a => a.Flag)), ["False", "False", "False,False,True", "False,False,True", "False,False"]),
        ["flag_cond"] = (q => Sorted(q.Select(x => x.Title == "zz" ? true : x.Flag)), ["False", "False", "False,False,True", "False,False,True", "False,False"]),
        ["flag_first"] = (q => One(q.OrderBy(x => x.Title).Select(x => x.Flag).First()), ["False", "False", "True", "True", "False"]),
        ["flag_max"] = (q => One(q.Max(x => x.Flag)), ["False", "False", "True", "True", "False"]),
        ["flag_min"] = (q => One(q.Min(x => x.Flag)), ["False", "False", "False", "False", "False"]),
        // A value-converted key (Conv: HasConversion<string>()) is marked too and read through its property: MISSING
        // reads default, null throws (main's converter throws ArgumentNullException), and the two are separate groups.
        ["distinct_conv"] = (q => Sorted(q.Select(x => x.Conv).Distinct()), ["0", Throws, "0,1,2", Throws, Throws]),
        ["distinct_conv_count"] = (q => One(q.Select(x => x.Conv).Distinct().Count()), ["1", "1", "3", "3", "2"]),
        ["distinct_conv_union"] = (q => Sorted(q.Select(x => x.Conv).Distinct().Union(q.Where(x => x.Title == "a").Select(x => x.Conv))),
            ["0", Throws, "0,1,2", Throws, Throws]),
        ["distinct_conv_concat"] = (q => Sorted(q.Select(x => x.Conv).Distinct().Concat(q.Where(x => x.Title == "a").Select(x => x.Conv))),
            ["0", Throws, "0,1,1,2", Throws, Throws]),
        ["distinct_conv_union_distinct"] = (q => Sorted(q.Select(x => x.Conv).Distinct().Union(q.Where(x => x.Title == "a").Select(x => x.Conv).Distinct())),
            ["0", Throws, "0,1,2", Throws, Throws]),
        ["flag_distinct_anon2"] = (q => Sorted(q.Select(x => new { x.Title, x.Flag }).Distinct().AsEnumerable().Select(a => a.Flag)), ["False", "False", "False,False,True", "False,False,True", "False,False"]),
        ["sum_bare"] = (q => One(q.Sum(x => x.Rank)), ["0", "0", "3", "3", "0"]),
        ["sum_add1"] = (q => One(q.Sum(x => x.Rank + 1)), ["0", "0", "5", "5", "0"]),
        ["distinct_add1"] = (q => Sorted(q.Select(x => x.Rank + 1).Distinct()), [Throws, Throws, Throws, Throws, Throws]),
        ["avg_nullable"] = (q => One(q.Average(x => x.Score)), ["null", "null", "5", "5", "null"]),
        ["max_nullable"] = (q => One(q.Max(x => x.Score)), ["null", "null", "5", "5", "null"]),
        ["first_bare"] = (q => One(q.OrderBy(x => x.Title).Select(x => x.Rank).First()), ["0", Throws, "1", "1", "0"]),
    };

    // Conv is an int stored as a string, which the driver-LINQ bridge now reads through $convert (EF-337): a MISSING element converts to
    // null, so an explicit DriverLinq query throws on it instead of reading default, and a missing and a null row share one group.
    private static readonly Dictionary<string, string[]> DriverLinqConvertedOverrides = new()
    {
        ["distinct_conv"] = [Throws, Throws, Throws, Throws, Throws],
        ["distinct_conv_count"] = ["1", "1", "3", "3", "1"],
        ["distinct_conv_union"] = [Throws, Throws, Throws, Throws, Throws],
        ["distinct_conv_concat"] = [Throws, Throws, Throws, Throws, Throws],
        ["distinct_conv_union_distinct"] = [Throws, Throws, Throws, Throws, Throws]
    };

    public static TheoryData<string> MainParityShapeNames => [.. MainParityShapes.Keys];

    [Theory]
    [MemberData(nameof(MainParityShapeNames))]
    public void Aggregate_or_distinct_over_a_missing_or_null_required_element_matches_main(string shape)
    {
        var collection = Seed(nameof(Aggregate_or_distinct_over_a_missing_or_null_required_element_matches_main) + shape);
        var (run, main) = MainParityShapes[shape];

        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native, MongoQueryProvider.DriverLinq })
        {
            var expected = mode == MongoQueryProvider.DriverLinq && DriverLinqConvertedOverrides.TryGetValue(shape, out var overridden)
                ? overridden
                : main;
            Assert.True(expected.SequenceEqual(RunPerRowSet(collection, mode, run, expected)),
                $"{mode}: expected [{string.Join("; ", expected)}], got [{string.Join("; ", RunPerRowSet(collection, mode, run, expected))}]");
        }
    }

    /// <summary>
    /// Where main is wrong and native is right, pinned with main's answer alongside. A nullable <c>Min</c> reduces main's
    /// <c>{_v: value}</c> documents, so a MISSING or null row wins over every number (LINQ skips nulls); a nullable
    /// projected <c>Distinct</c> keeps a MISSING and a null value apart on main, so it returns null twice.
    /// </summary>
    public static readonly Dictionary<string, (Func<IQueryable<Item>, string> Run, string[] Native, string[] Main)> MainWrongShapes = new()
    {
        ["min_nullable"] = (q => One(q.Min(x => x.Score)), ["null", "null", "5", "5", "null"], ["null", "null", "null", "null", "null"]),
        ["distinct_nullable"] = (q => Sorted(q.Select(x => x.Score).Distinct()), ["null", "null", "5,null", "5,null", "null"],
            ["null", "null", "5,null", "5,null,null", "null,null"]),
        // A bool's MISSING and null both read false, yet group apart from a stored false (both paths), and on main also
        // from each other.
        ["distinct_flag"] = (q => Sorted(q.Select(x => x.Flag).Distinct()), ["False", "False", "False,False,True", "False,False,True", "False"],
            ["False", "False", "False,False,True", "False,False,True", "False,False"]),
    };

    public static TheoryData<string> MainWrongShapeNames => [.. MainWrongShapes.Keys];

    [Theory]
    [MemberData(nameof(MainWrongShapeNames))]
    public void Nullable_aggregate_or_distinct_where_main_is_wrong_stays_correct(string shape)
    {
        var collection = Seed(nameof(Nullable_aggregate_or_distinct_where_main_is_wrong_stays_correct) + shape);
        var (run, native, main) = MainWrongShapes[shape];

        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native, MongoQueryProvider.DriverLinq })
        {
            var expected = mode == MongoQueryProvider.DriverLinq ? main : native;
            var actual = RunPerRowSet(collection, mode, run, expected);
            Assert.True(expected.SequenceEqual(actual), $"{mode}: expected [{string.Join("; ", expected)}], got [{string.Join("; ", actual)}]");
        }
    }

    /// <summary>
    /// A marked bare Distinct key over a default-serialized property still reads through that property, so a Local-kind
    /// <see cref="DateTime"/> keeps its kind (a generic read of the restored key would answer Utc).
    /// </summary>
    [Fact]
    public void Distinct_over_a_bare_local_kind_date_keeps_its_kind()
    {
        var collection = Seed(nameof(Distinct_over_a_bare_local_kind_date_keeps_its_kind));

        Assert.Equal(
            ["Local", "Local"],
            NativeModeAssert.NativeAndParity(mode =>
            {
                using var db = CreateContext(collection, mode);
                return db.Entities.AsNoTracking().Where(x => x.Title == "a" || x.Title == "b")
                    .Select(x => x.When).Distinct().AsEnumerable().Select(v => v.Kind.ToString()).ToList();
            }));
    }

    /// <summary>
    /// A converted bare Distinct key reads a MISSING row as <c>default</c>, as on main (an explicit-null row throws, as
    /// main's converter does: see <c>distinct_conv</c> in <see cref="MainParityShapes"/>).
    /// </summary>
    [Fact]
    public void Distinct_over_a_converted_key_reads_a_missing_row_as_default()
    {
        var collection = Seed(nameof(Distinct_over_a_converted_key_reads_a_missing_row_as_default));

        List<int> Run(MongoQueryProvider mode)
        {
            using var db = CreateContext(collection, mode);
            return db.Entities.AsNoTracking().Where(x => x.Title != "d")
                .Select(x => x.Conv).Distinct().AsEnumerable().Order().ToList();
        }

        Assert.Equal([0, 1, 2], Run(MongoQueryProvider.NativeOnly));
        Assert.Equal([0, 1, 2], Run(MongoQueryProvider.Native));

        // An explicit DriverLinq reads Conv through $convert (EF-337), which turns the missing element into null.
        Assert.Throws<FormatException>(() => Run(MongoQueryProvider.DriverLinq));
    }

    /// <summary>
    /// A byte-backed enum's cast to its underlying type (<c>(byte)x.EB</c>) isn't relabeled natively. In a final Select the client casts the
    /// value it reads from the whole document, so a missing or null element answers as it does when the entity is loaded, where the driver
    /// answers as for a projected member. Under <c>Distinct</c> it declines.
    /// </summary>
    [Fact]
    public void Underlying_cast_of_a_byte_backed_enum_is_evaluated_on_the_client_and_declines_under_Distinct()
    {
        var collection = Seed(nameof(Underlying_cast_of_a_byte_backed_enum_is_evaluated_on_the_client_and_declines_under_Distinct));
        Func<IQueryable<Item>, string>[] shapes =
        [
            q => Sorted(q.Select(x => (byte)x.EB)),
            q => Sorted(q.Select(x => new { V = (byte)x.EB }).AsEnumerable().Select(a => a.V)),
        ];
        string[] main = ["0", Throws, "0,1,2", Throws, Throws];
        string[] entities = [Throws, "0", Throws, "0,1,2", Throws];

        Assert.Equal(entities, RunPerRowSet(collection, MongoQueryProvider.NativeOnly, q => Sorted(q.AsEnumerable().Select(x => (byte)x.EB)), entities));
        foreach (var run in shapes)
        {
            Assert.Equal(entities, RunPerRowSet(collection, MongoQueryProvider.NativeOnly, run, entities));
            Assert.Equal(entities, RunPerRowSet(collection, MongoQueryProvider.Native, run, entities));
            Assert.Equal(main, RunPerRowSet(collection, MongoQueryProvider.DriverLinq, run, main));
        }

        using (var db = CreateContext(collection, MongoQueryProvider.NativeOnly))
        {
            Assert.Throws<MongoDB.EntityFrameworkCore.Query.NativeTranslation.NativeTranslationNotSupportedException>(
                () => db.Entities.AsNoTracking().Select(x => (byte)x.EB).Distinct().ToList());
        }

        Assert.Equal(main, RunPerRowSet(collection, MongoQueryProvider.Native, q => Sorted(q.Select(x => (byte)x.EB).Distinct()), main));
    }

    /// <summary>
    /// An enum stored as a string isn't relabeled bare (its stored value isn't the integer): the client casts it, and where the server would need the number the query declines.
    /// </summary>
    [Fact]
    public void Underlying_cast_of_a_string_stored_enum_is_evaluated_on_the_client_and_declines_under_Distinct()
    {
        var collection = Seed(nameof(Underlying_cast_of_a_string_stored_enum_is_evaluated_on_the_client_and_declines_under_Distinct));

        using var db = CreateContext(collection, MongoQueryProvider.NativeOnly);
        var rows = db.Entities.AsNoTracking().Where(x => x.Title == "a");
        var value = Assert.Single(rows.Select(x => (int)x.EStr).ToList());
        Assert.Equal((int)rows.Single().EStr, value);
        Assert.NotEqual(0, value);
        Assert.Throws<MongoDB.EntityFrameworkCore.Query.NativeTranslation.NativeTranslationNotSupportedException>(() => rows.Select(x => (int)x.EStr).Distinct().ToList());
    }

    public class Labelled
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = null!;
        public int Rank { get; set; }
    }

    /// <summary>
    /// A projected <c>Distinct</c> over a required <c>string</c> stored field whose element is
    /// MISSING reads <see langword="null"/>, as a bare projection of it does (D-F10) and as main did. Its key part is
    /// marked (<c>NativeGroupByBinder.IsRequiredReferenceTypedFieldKey</c>); unmarked, the lone <c>$group</c> sub-key turned
    /// MISSING into an explicit null, which the property read rejects. An explicit null still throws natively.
    /// </summary>
    [Fact]
    public void Distinct_over_a_missing_required_string_reads_null_as_main_did()
    {
        var raw = database.MongoDatabase.GetCollection<BsonDocument>(
            TemporaryDatabaseFixtureBase.CreateCollectionName(nameof(Distinct_over_a_missing_required_string_reads_null_as_main_did))
            + Guid.NewGuid().ToString("N")[..8]);
        raw.InsertMany(
        [
            new() { { "_id", ObjectId.GenerateNewId() }, { "Label", "x" }, { "Rank", 1 } },
            new() { { "_id", ObjectId.GenerateNewId() }, { "Label", "x" }, { "Rank", 2 } },
            new() { { "_id", ObjectId.GenerateNewId() }, { "Rank", 3 } },
            new() { { "_id", ObjectId.GenerateNewId() }, { "Label", BsonNull.Value }, { "Rank", 4 } },
        ]);
        var collection = database.OpenCollection<Labelled>(raw.CollectionNamespace.CollectionName);

        List<string> Run(MongoQueryProvider mode, bool includeNull, bool wrapped)
        {
            using var db = SingleEntityDbContext.Create(collection, optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });
            var rows = db.Entities.AsNoTracking().Where(x => includeNull || x.Rank < 4);
            var values = wrapped
                ? rows.Select(x => new { x.Label }).Distinct().AsEnumerable().Select(a => a.Label)
                : rows.Select(x => x.Label).Distinct().AsEnumerable();
            return values.Select(v => v ?? "<null>").Order(StringComparer.Ordinal).ToList();
        }

        foreach (var wrapped in new[] { false, true })
        {
            Assert.Equal(["<null>", "x"], NativeModeAssert.NativeAndParity(m => Run(m, includeNull: false, wrapped)));

            // An explicit null throws natively (D-F10's explicit-null rule, as for the bare projection). Driver-LINQ reads
            // a reference-typed null as null instead; that pre-existing difference is outside this fix.
            foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
            {
                var ex = Assert.Throws<InvalidOperationException>(() => Run(mode, includeNull: true, wrapped));
                Assert.Contains("is null for required non-nullable property 'Label'", ex.Message);
            }
        }
    }

    public class Blobbed
    {
        public ObjectId Id { get; set; }
        public byte[] Blob { get; set; } = null!;
        public List<string> Tags { get; set; } = null!;
        public int Rank { get; set; }
    }

    /// <summary>
    /// A projected <c>Distinct</c> over a required <c>byte[]</c> or primitive-collection (<c>List&lt;string&gt;</c>) field
    /// whose element is MISSING reads <see langword="null"/>, as main did (marked key part,
    /// <c>NativeGroupByBinder.IsRequiredReferenceTypedFieldKey</c>); unmarked it threw. Present values dedup as usual.
    /// </summary>
    [Fact]
    public void Distinct_over_a_required_byte_array_or_string_list_matches_main()
    {
        var raw = database.MongoDatabase.GetCollection<BsonDocument>(
            TemporaryDatabaseFixtureBase.CreateCollectionName(nameof(Distinct_over_a_required_byte_array_or_string_list_matches_main))
            + Guid.NewGuid().ToString("N")[..8]);
        raw.InsertMany(
        [
            new() { { "_id", ObjectId.GenerateNewId() }, { "Blob", new BsonBinaryData([1, 2]) }, { "Tags", new BsonArray { "a", "b" } }, { "Rank", 1 } },
            new() { { "_id", ObjectId.GenerateNewId() }, { "Blob", new BsonBinaryData([1, 2]) }, { "Tags", new BsonArray { "a", "b" } }, { "Rank", 2 } },
            new() { { "_id", ObjectId.GenerateNewId() }, { "Blob", new BsonBinaryData([3]) }, { "Tags", new BsonArray { "c" } }, { "Rank", 3 } },
            new() { { "_id", ObjectId.GenerateNewId() }, { "Rank", 4 } },
        ]);
        var collection = database.OpenCollection<Blobbed>(raw.CollectionNamespace.CollectionName);

        List<string> Run(MongoQueryProvider mode, bool includeMissing, bool tags)
        {
            using var db = SingleEntityDbContext.Create(collection, optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });
            var rows = db.Entities.AsNoTracking().Where(x => includeMissing || x.Rank < 4);
            var values = tags
                ? rows.Select(x => x.Tags).Distinct().AsEnumerable().Select(t => t == null ? "<null>" : string.Join("|", t))
                : rows.Select(x => x.Blob).Distinct().AsEnumerable().Select(v => v == null ? "<null>" : Convert.ToHexString(v));
            return values.Order(StringComparer.Ordinal).ToList();
        }

        foreach (var tags in new[] { false, true })
        {
            Assert.Equal(tags ? ["a|b", "c"] : ["0102", "03"], NativeModeAssert.NativeAndParity(m => Run(m, includeMissing: false, tags)));
            Assert.Equal(tags ? ["<null>", "a|b", "c"] : ["0102", "03", "<null>"],
                NativeModeAssert.NativeAndParity(m => Run(m, includeMissing: true, tags)));
        }
    }

    public class ManyCollections
    {
        public ObjectId Id { get; set; }
        public byte[]? Blob { get; set; }
        public List<string>? Tags { get; set; }
        public string[]? Codes { get; set; }
        public List<int>? Numbers { get; set; }
        public int Rank { get; set; }
    }

    [Fact]
    public void Distinct_over_collection_typed_properties_reads_explicit_null_and_missing_alike()
    {
        // Deferred pins: an EXPLICIT BSON null beside a MISSING element and a value, for byte[], List<string>,
        // string[] and List<int> (the reference-typed marker covers every reference-typed key, not only string).
        var raw = database.MongoDatabase.GetCollection<BsonDocument>(
            TemporaryDatabaseFixtureBase.CreateCollectionName(nameof(Distinct_over_collection_typed_properties_reads_explicit_null_and_missing_alike))
            + Guid.NewGuid().ToString("N")[..8]);
        raw.InsertMany(
        [
            new() { { "_id", ObjectId.GenerateNewId() }, { "Blob", new BsonBinaryData([1]) }, { "Tags", new BsonArray { "a" } }, { "Codes", new BsonArray { "c" } }, { "Numbers", new BsonArray { 1, 2 } }, { "Rank", 1 } },
            new() { { "_id", ObjectId.GenerateNewId() }, { "Blob", new BsonBinaryData([1]) }, { "Tags", new BsonArray { "a" } }, { "Codes", new BsonArray { "c" } }, { "Numbers", new BsonArray { 1, 2 } }, { "Rank", 2 } },
            new() { { "_id", ObjectId.GenerateNewId() }, { "Blob", BsonNull.Value }, { "Tags", BsonNull.Value }, { "Codes", BsonNull.Value }, { "Numbers", BsonNull.Value }, { "Rank", 3 } },
            new() { { "_id", ObjectId.GenerateNewId() }, { "Rank", 4 } },
        ]);
        var collection = database.OpenCollection<ManyCollections>(raw.CollectionNamespace.CollectionName);

        List<string> Run(MongoQueryProvider mode, string which)
        {
            using var db = SingleEntityDbContext.Create(collection, optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });
            var rows = db.Entities.AsNoTracking();
            IEnumerable<string> values = which switch
            {
                "blob" => rows.Select(x => x.Blob).Distinct().AsEnumerable().Select(v => v == null ? "<null>" : Convert.ToHexString(v)),
                "tags" => rows.Select(x => x.Tags).Distinct().AsEnumerable().Select(v => v == null ? "<null>" : string.Join("|", v)),
                "codes" => rows.Select(x => x.Codes).Distinct().AsEnumerable().Select(v => v == null ? "<null>" : string.Join("|", v)),
                _ => rows.Select(x => x.Numbers).Distinct().AsEnumerable().Select(v => v == null ? "<null>" : string.Join("|", v))
            };
            return values.Order(StringComparer.Ordinal).ToList();
        }

        // Native: explicit null and missing both read null and group together (one <null> row, the C# answer). Driver-LINQ
        // groups the stored forms, so null and missing are two groups that both read <null> (a duplicate row): pinned as
        // a known driver-path divergence (Jira candidate, not filed); the pin breaks loudly when it changes.
        Assert.Equal(["01", "<null>"], NativeModeAssert.NativeAndExpected(m => Run(m, "blob"), ["01", "<null>"], driverKnownWrong: true));
        Assert.Equal(["<null>", "a"], NativeModeAssert.NativeAndExpected(m => Run(m, "tags"), ["<null>", "a"], driverKnownWrong: true));
        Assert.Equal(["<null>", "c"], NativeModeAssert.NativeAndExpected(m => Run(m, "codes"), ["<null>", "c"], driverKnownWrong: true));
        Assert.Equal(["1|2", "<null>"], NativeModeAssert.NativeAndExpected(m => Run(m, "numbers"), ["1|2", "<null>"], driverKnownWrong: true));
        Assert.Equal(["<null>", "<null>", "a"], Run(MongoQueryProvider.DriverLinq, "tags"));
    }

    private static List<string> RunPerRowSet(
        TestCollection<Item> collection, MongoQueryProvider mode, Func<IQueryable<Item>, string> run, string[] expected)
    {
        var perRowSet = new List<string>();
        for (var i = 0; i < RowSets.Length; i++)
        {
            if (expected[i] == Unordered)
            {
                perRowSet.Add(Unordered);
                continue;
            }

            using var db = CreateContext(collection, mode);
            try
            {
                perRowSet.Add(run(Rows(db.Entities.AsNoTracking(), RowSets[i])));
            }
            // A NativeOnly decline (NativeTranslationNotSupportedException) is not a row outcome: it fails the test.
            // Main's value converter throws ArgumentNullException for an explicit null (the exception type for malformed
            // stored data is not contract).
            catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException)
            {
                perRowSet.Add(Throws);
            }
        }

        return perRowSet;
    }

    private static IQueryable<Item> Rows(IQueryable<Item> q, string rowSet)
        => rowSet switch
        {
            "c" => q.Where(x => x.Title == "c"),
            "d" => q.Where(x => x.Title == "d"),
            "abc" => q.Where(x => x.Title != "d"),
            "abd" => q.Where(x => x.Title != "c"),
            _ => q.Where(x => x.Title == "c" || x.Title == "d"),
        };

    private static string One<T>(T value)
        => value is null ? "null" : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!;

    private static string Sorted<T>(IEnumerable<T> values)
        => string.Join(",", values.ToList().Select(One).Order(StringComparer.Ordinal));

    private TestCollection<Item> Seed(string name)
    {
        var raw = database.MongoDatabase.GetCollection<BsonDocument>(
            TemporaryDatabaseFixtureBase.CreateCollectionName(name) + Guid.NewGuid().ToString("N")[..8]);
        raw.InsertMany(
        [
            new() { { "_id", ObjectId.GenerateNewId() }, { "Title", "a" }, { "Rank", 1 }, { "Score", 5 }, { "Big", 10L }, { "Flag", true }, { "When", new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc) }, { "Conv", "1" }, { "E", 1 }, { "EStr", "Green" }, { "EB", 1 }, { "EL", 1L } },
            new() { { "_id", ObjectId.GenerateNewId() }, { "Title", "b" }, { "Rank", 2 }, { "Big", 20L }, { "Flag", false }, { "When", new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc) }, { "Conv", "2" }, { "E", 2 }, { "EStr", "Blue" }, { "EB", 2 }, { "EL", 2L } },
            new() { { "_id", ObjectId.GenerateNewId() }, { "Title", "c" } },
            new()
            {
                { "_id", ObjectId.GenerateNewId() }, { "Title", "d" }, { "Rank", BsonNull.Value }, { "Score", BsonNull.Value },
                { "Big", BsonNull.Value }, { "Flag", BsonNull.Value }, { "When", BsonNull.Value }, { "Conv", BsonNull.Value }, { "E", BsonNull.Value }, { "EStr", BsonNull.Value },
                { "EB", BsonNull.Value }, { "EL", BsonNull.Value }
            },
        ]);
        return database.OpenCollection<Item>(raw.CollectionNamespace.CollectionName);
    }

    private static SingleEntityDbContext<Item> CreateContext(TestCollection<Item> collection, MongoQueryProvider mode)
        => SingleEntityDbContext.Create(
            collection,
            modelBuilderAction: mb =>
            {
                mb.Entity<Item>().Property(x => x.When).HasDateTimeKind(DateTimeKind.Local);
                mb.Entity<Item>().Property(x => x.Conv).HasConversion<string>();
                mb.Entity<Item>().Property(x => x.EStr).HasConversion<string>();
            },
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });
}
