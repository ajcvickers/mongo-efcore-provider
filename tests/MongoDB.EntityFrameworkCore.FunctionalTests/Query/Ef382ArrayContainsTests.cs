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

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Native <c>arrayField.Contains(constant)</c>, the mirror of <c>values.Contains(e.Field)</c> (<c>$in</c>).
/// Translates to MongoDB's implicit array-element match <c>{ field: value }</c>.
/// </summary>
/// <remarks>
/// The item must be serialized with the array's element serializer (<c>IBsonArraySerializer</c>), not
/// <c>BsonValue.Create</c>, which throws for <see cref="Guid"/>. A whole-collection value converter has no
/// per-element serializer, so the translator declines.
/// </remarks>
public class Ef382ArrayContainsTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Row
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
        public List<string> Tags { get; set; } = [];
        public List<Guid> Codes { get; set; } = [];
    }

    private static readonly Guid CodeA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CodeB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid CodeC = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public void Array_field_contains_constant_goes_native_and_returns_correct_rows()
    {
        var collection = Seed(nameof(Array_field_contains_constant_goes_native_and_returns_correct_rows));

        using var native = CreateContext(collection, MongoQueryProvider.Native);
        var nativeLabels = native.Entities
            .Where(e => e.Tags.Contains("keep"))
            .OrderBy(e => e.Label)
            .Select(e => e.Label)
            .ToList();
        Assert.Equal(["A", "C"], nativeLabels);

        using var nativeOnly = CreateContext(collection, MongoQueryProvider.NativeOnly);
        var nativeOnlyLabels = nativeOnly.Entities
            .Where(e => e.Tags.Contains("keep"))
            .OrderBy(e => e.Label)
            .Select(e => e.Label)
            .ToList();
        Assert.Equal(["A", "C"], nativeOnlyLabels);
    }

    // negation — !arrayField.Contains(constant) → { field: { $ne: value } }, the exact complement.

    [Fact]
    public void Negated_array_field_contains_constant_goes_native_and_returns_correct_rows()
    {
        var collection = Seed(nameof(Negated_array_field_contains_constant_goes_native_and_returns_correct_rows));

        using var nativeOnly = CreateContext(collection, MongoQueryProvider.NativeOnly);
        var labels = nativeOnly.Entities
            .Where(e => !e.Tags.Contains("keep"))
            .OrderBy(e => e.Label)
            .Select(e => e.Label)
            .ToList();

        Assert.Equal(["B"], labels);
    }

    // Guid element: BsonValue.Create would throw; the array's element serializer (GuidSerializer) must be
    // used and must match real stored documents.

    [Fact]
    public void Array_field_of_guids_contains_constant_goes_native_and_returns_correct_rows()
    {
        var collection = Seed(nameof(Array_field_of_guids_contains_constant_goes_native_and_returns_correct_rows));

        using var nativeOnly = CreateContext(collection, MongoQueryProvider.NativeOnly);
        var labels = nativeOnly.Entities
            .Where(e => e.Codes.Contains(CodeA))
            .OrderBy(e => e.Label)
            .Select(e => e.Label)
            .ToList();

        Assert.Equal(["A", "C"], labels);
    }

    // #40: a captured value of a type that cannot be null is translated too (serialized through the element serializer);
    // a captured string can be null at run time, so it is not (it falls back as before).

    [Fact]
    public void Array_field_contains_a_captured_non_nullable_value_goes_native_and_returns_correct_rows()
    {
        var collection = Seed(nameof(Array_field_contains_a_captured_non_nullable_value_goes_native_and_returns_correct_rows));
        var code = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var other = CodeB;

        foreach (var mode in new[] { MongoQueryProvider.Native, MongoQueryProvider.NativeOnly })
        {
            using var db = CreateContext(collection, mode);
            Assert.Equal(["A", "C"], db.Entities.Where(e => e.Codes.Contains(code)).OrderBy(e => e.Label).Select(e => e.Label).ToList());
            Assert.Equal(["B"], db.Entities.Where(e => !e.Codes.Contains(code)).OrderBy(e => e.Label).Select(e => e.Label).ToList());
            Assert.Equal(["A", "B"], db.Entities.Where(e => e.Codes.Contains(other)).OrderBy(e => e.Label).Select(e => e.Label).ToList());
        }
    }

    [Fact]
    public void Array_field_contains_a_captured_string_still_falls_back()
    {
        var collection = Seed(nameof(Array_field_contains_a_captured_string_still_falls_back));
        var tag = "keep";

        using (var native = CreateContext(collection, MongoQueryProvider.Native))
        {
            Assert.Equal(["A", "C"], native.Entities.Where(e => e.Tags.Contains(tag)).OrderBy(e => e.Label).Select(e => e.Label).ToList());
        }

        using var nativeOnly = CreateContext(collection, MongoQueryProvider.NativeOnly);
        Assert.Throws<NativeTranslationNotSupportedException>(
            () => nativeOnly.Entities.Where(e => e.Tags.Contains(tag)).Select(e => e.Label).ToList());
    }

    [Fact]
    public void Values_contains_field_is_unaffected_and_still_goes_native_as_in()
    {
        var collection = Seed(nameof(Values_contains_field_is_unaffected_and_still_goes_native_as_in));
        var labelsToMatch = new[] { "A", "B" };

        using var nativeOnly = CreateContext(collection, MongoQueryProvider.NativeOnly);
        var labels = nativeOnly.Entities
            .Where(e => labelsToMatch.Contains(e.Label))
            .OrderBy(e => e.Label)
            .Select(e => e.Label)
            .ToList();

        Assert.Equal(["A", "B"], labels);
    }

    // inside an owned SelectMany's inner filter, the predicate's paths are rewritten by
    // MongoFieldPrefixRewriter, which must have an arm for MongoArrayContainsExpression (otherwise it throws).

    public class SelectManyOwner
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public List<SelectManyItem> Items { get; set; } = [];
    }

    public class SelectManyItem
    {
        public string Name { get; set; } = "";
        public List<string> Tags { get; set; } = [];
    }

    [Fact]
    public void Array_contains_inside_owned_select_many_inner_filter_goes_native()
    {
        var collectionName = TemporaryDatabaseFixtureBase.CreateCollectionName(
            nameof(Array_contains_inside_owned_select_many_inner_filter_goes_native)) + Guid.NewGuid().ToString("N")[..8];
        var mongoCollection = database.MongoDatabase.GetCollection<SelectManyOwner>(collectionName);
        mongoCollection.InsertMany([
            new SelectManyOwner
            {
                Name = "Alice",
                Items =
                [
                    new SelectManyItem { Name = "Widget", Tags = ["keep"] },
                    new SelectManyItem { Name = "Gadget", Tags = ["discard"] }
                ]
            },
            new SelectManyOwner { Name = "Bob", Items = [new SelectManyItem { Name = "Thing", Tags = ["keep"] }] }
        ]);

        using var nativeOnly = SingleEntityDbContext.Create(
            mongoCollection,
            modelBuilderAction: mb => mb.Entity<SelectManyOwner>().OwnsMany(o => o.Items),
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(MongoQueryProvider.NativeOnly);
            });

        var names = nativeOnly.Entities
            .SelectMany(o => o.Items.Where(i => i.Tags.Contains("keep")), (o, i) => new { OwnerName = o.Name, ItemName = i.Name })
            .ToList()
            .Select(n => n.ItemName)
            .OrderBy(n => n)
            .ToList();

        Assert.Equal(["Thing", "Widget"], names);
    }

    // a whole-collection value converter has no per-element serializer, so the translator declines (falls
    // back under Native, throws under NativeOnly) rather than comparing against the wrong shape.

    public class ConvertedRow
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
        public List<Tier> Ratings { get; set; } = [];
    }

    public enum Tier { Bronze, Silver, Gold }

    [Fact]
    public void Whole_collection_value_converted_array_contains_declines_at_translate_time()
    {
        // Translate-time only: NativeOnly turns the decline into NativeTranslationNotSupportedException before any
        // document is read. (Under Native, driver-LINQ can't translate this either — a separate limitation.)
        var collectionName = TemporaryDatabaseFixtureBase.CreateCollectionName(
            nameof(Whole_collection_value_converted_array_contains_declines_at_translate_time)) + Guid.NewGuid().ToString("N")[..8];
        var mongoCollection = database.MongoDatabase.GetCollection<ConvertedRow>(collectionName);

        Action<ModelBuilder> configureConverter = mb => mb.Entity<ConvertedRow>().Property(e => e.Ratings)
            .HasConversion(
                v => v.Select(x => x.ToString()).ToList(),
                v => v.Select(x => Enum.Parse<Tier>(x)).ToList());

        using var nativeOnly = SingleEntityDbContext.Create(
            mongoCollection,
            configureConverter,
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(MongoQueryProvider.NativeOnly);
            });

        Assert.Throws<NativeTranslationNotSupportedException>(
            () => nativeOnly.Entities.Where(e => e.Ratings.Contains(Tier.Gold)).ToList());
    }

    // arrayField.Contains(constant) inside an owned-collection Any/All. For All the element predicate is
    // negated via MongoExpressionNegator, exercising MongoArrayContainsExpression's negator arm in the real
    // pipeline. Differential test: same expression evaluated on the server and in memory.

    public class QuantifierOwner
    {
        public ObjectId Id { get; set; }
        public string Title { get; set; } = "";
        public List<QuantifierPost> Posts { get; set; } = [];
    }

    public class QuantifierPost
    {
        public string Heading { get; set; } = "";
        public List<string> Tags { get; set; } = [];
        public List<int> Scores { get; set; } = [];
    }

    private static readonly Action<ModelBuilder> QuantifierModel =
        mb => mb.Entity<QuantifierOwner>().OwnsMany(o => o.Posts);

    public static TheoryData<string, System.Linq.Expressions.Expression<Func<QuantifierOwner, bool>>> QuantifierContainsCases() => new()
    {
        { "any",          o => o.Posts.Any(p => p.Tags.Contains("keep")) },
        { "all",          o => o.Posts.All(p => p.Tags.Contains("keep")) },
        { "any-negated",  o => !o.Posts.Any(p => p.Tags.Contains("keep")) },
        { "all-negated",  o => !o.Posts.All(p => p.Tags.Contains("keep")) },
    };

    [Theory]
    [MemberData(nameof(QuantifierContainsCases))]
    public void Quantifier_over_array_contains_equals_the_in_memory_oracle(
        string name, System.Linq.Expressions.Expression<Func<QuantifierOwner, bool>> predicate)
    {
        var collectionName = TemporaryDatabaseFixtureBase.CreateCollectionName(
            $"Quantifier_over_array_contains_{name}") + Guid.NewGuid().ToString("N")[..8];
        var mongoCollection = database.MongoDatabase.GetCollection<QuantifierOwner>(collectionName);
        mongoCollection.InsertMany([
            new QuantifierOwner
            {
                Title = "mixed",
                Posts = [new QuantifierPost { Tags = ["keep", "x"] }, new QuantifierPost { Tags = ["y"] }]
            },
            new QuantifierOwner
            {
                Title = "allKeep",
                Posts = [new QuantifierPost { Tags = ["keep"] }, new QuantifierPost { Tags = ["keep", "z"] }]
            },
            new QuantifierOwner
            {
                Title = "noneKeep",
                Posts = [new QuantifierPost { Tags = ["y"] }, new QuantifierPost { Tags = ["z"] }]
            },
            // Empty Posts: Any is vacuously false, All vacuously true.
            new QuantifierOwner { Title = "emptyPosts", Posts = [] },
            // A post whose Tags array is itself empty: Contains is false for that element, so it fails All
            // and contributes nothing to Any.
            new QuantifierOwner
            {
                Title = "emptyTagsElement",
                Posts = [new QuantifierPost { Tags = [] }]
            }
        ]);

        List<string> expected;
        using (var db = SingleEntityDbContext.Create(
                   mongoCollection, QuantifierModel,
                   optionsBuilderAction: b =>
                   {
                       b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                       new MongoDbContextOptionsBuilder(b).UseQueryProvider(MongoQueryProvider.Native);
                   }))
        {
            expected = db.Entities.AsNoTracking().ToList()
                .Where(predicate.Compile()).Select(o => o.Title).OrderBy(t => t).ToList();
        }

        List<string> actual;
        using (var db = SingleEntityDbContext.Create(
                   mongoCollection, QuantifierModel,
                   optionsBuilderAction: b =>
                   {
                       b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                       new MongoDbContextOptionsBuilder(b).UseQueryProvider(MongoQueryProvider.NativeOnly);
                   }))
        {
            actual = db.Entities.AsNoTracking().Where(predicate).ToList()
                .Select(o => o.Title).OrderBy(t => t).ToList();
        }

        Assert.Equal(expected, actual);
    }

    // MongoArrayContainsExpression has a query-dialect rendering ({ field: value }) and an aggregation-dialect one
    // ({ $in: [value, { $ifNull: [<array>, []] }] }, #40): $eq over an array is whole-array equality, not membership, so
    // the aggregation form is $in. These pin the two aggregation-dialect positions reached via TranslateOperand's Contains
    // routing (a computed sort key and a filtered count's element predicate), which used to decline.

    [Fact]
    public void Array_contains_as_a_computed_sort_key_is_native()
    {
        var collection = Seed(nameof(Array_contains_as_a_computed_sort_key_is_native));

        foreach (var mode in new[] { MongoQueryProvider.Native, MongoQueryProvider.NativeOnly })
        {
            using var db = CreateContext(collection, mode);
            Assert.Equal(
                ["B", "A", "C"],
                db.Entities.OrderBy(e => e.Tags.Contains("keep")).ThenBy(e => e.Label).Select(e => e.Label).ToList());
            Assert.Equal(
                ["A", "C", "B"],
                db.Entities.OrderByDescending(e => e.Tags.Contains("keep")).ThenBy(e => e.Label).Select(e => e.Label).ToList());
        }
    }

    [Fact]
    public void Array_contains_as_a_filtered_count_element_predicate_is_native()
    {
        var collectionName = TemporaryDatabaseFixtureBase.CreateCollectionName(
            nameof(Array_contains_as_a_filtered_count_element_predicate_is_native))
            + Guid.NewGuid().ToString("N")[..8];
        var mongoCollection = database.MongoDatabase.GetCollection<QuantifierOwner>(collectionName);
        mongoCollection.InsertMany([
            new QuantifierOwner
            {
                Title = "mixed",
                Posts = [new QuantifierPost { Tags = ["keep", "x"] }, new QuantifierPost { Tags = ["y"] }]
            },
            new QuantifierOwner
            {
                Title = "noneKeep",
                Posts = [new QuantifierPost { Tags = ["y"] }, new QuantifierPost { Tags = ["z"] }]
            }
        ]);

        foreach (var mode in new[] { MongoQueryProvider.Native, MongoQueryProvider.NativeOnly })
        {
            using var db = CreateQuantifierContext(mongoCollection, mode);
            var counts = db.Entities
                .OrderBy(o => o.Title)
                .Select(o => new {o.Title, N = o.Posts.Count(p => p.Tags.Contains("keep"))})
                .ToList();
            Assert.Equal([("mixed", 1), ("noneKeep", 0)], counts.Select(c => (c.Title, c.N)));

            var negated = db.Entities
                .OrderBy(o => o.Title)
                .Select(o => new {o.Title, N = o.Posts.Count(p => !p.Tags.Contains("keep"))})
                .ToList();
            Assert.Equal([("mixed", 1), ("noneKeep", 2)], negated.Select(c => (c.Title, c.N)));
        }
    }

    // #40: a captured non-nullable item inside an owned collection's element predicate ($elemMatch, the query dialect, with a
    // parameter placeholder), the same item in an aggregation-dialect filtered count, and a missing / BSON-null / empty list.
    [Fact]
    public void Owned_collection_element_contains_a_constant_or_captured_value_matches_in_memory_LINQ()
    {
        var collectionName = TemporaryDatabaseFixtureBase.CreateCollectionName(
            nameof(Owned_collection_element_contains_a_constant_or_captured_value_matches_in_memory_LINQ))
            + Guid.NewGuid().ToString("N")[..8];
        var mongoCollection = database.MongoDatabase.GetCollection<QuantifierOwner>(collectionName);
        mongoCollection.InsertMany([
            new QuantifierOwner { Title = "a", Posts = [new QuantifierPost { Scores = [5, 6] }, new QuantifierPost { Scores = [] }] },
            new QuantifierOwner { Title = "b", Posts = [new QuantifierPost { Scores = [7] }] },
            new QuantifierOwner { Title = "c", Posts = [] }
        ]);
        var raw = database.MongoDatabase.GetCollection<MongoDB.Bson.BsonDocument>(collectionName);
        raw.InsertMany([
            new MongoDB.Bson.BsonDocument
            {
                { "_id", ObjectId.GenerateNewId() }, { "Title", "d_missing" },
                { "Posts", new MongoDB.Bson.BsonArray { new MongoDB.Bson.BsonDocument { { "Heading", "h" } } } }
            },
            new MongoDB.Bson.BsonDocument
            {
                { "_id", ObjectId.GenerateNewId() }, { "Title", "e_null" },
                { "Posts", new MongoDB.Bson.BsonArray { new MongoDB.Bson.BsonDocument { { "Heading", "h" }, { "Scores", MongoDB.Bson.BsonNull.Value } } } }
            }
        ]);

        var data = new List<QuantifierOwner>
        {
            new() { Title = "a", Posts = [new QuantifierPost { Scores = [5, 6] }, new QuantifierPost { Scores = [] }] },
            new() { Title = "b", Posts = [new QuantifierPost { Scores = [7] }] },
            new() { Title = "c", Posts = [] },
            new() { Title = "d_missing", Posts = [new QuantifierPost()] },
            new() { Title = "e_null", Posts = [new QuantifierPost()] }
        };

        foreach (var wanted in new[] { 5, 7, 99 })
        {
            foreach (var mode in new[] { MongoQueryProvider.Native, MongoQueryProvider.NativeOnly })
            {
                using var db = CreateQuantifierContext(mongoCollection, mode);
                Assert.Equal(
                    [.. data.Where(o => o.Posts.Any(p => p.Scores.Contains(wanted))).Select(o => o.Title).Order()],
                    db.Entities.Where(o => o.Posts.Any(p => p.Scores.Contains(wanted))).OrderBy(o => o.Title).Select(o => o.Title).ToList());
                Assert.Equal(
                    [.. data.Where(o => o.Posts.All(p => !p.Scores.Contains(wanted))).Select(o => o.Title).Order()],
                    db.Entities.Where(o => o.Posts.All(p => !p.Scores.Contains(wanted))).OrderBy(o => o.Title).Select(o => o.Title).ToList());
                Assert.Equal(
                    [.. data.OrderBy(o => o.Title, StringComparer.Ordinal).Select(o => o.Posts.Count(p => p.Scores.Contains(wanted)))],
                    db.Entities.OrderBy(o => o.Title).Select(o => o.Posts.Count(p => p.Scores.Contains(wanted))).ToList());
                Assert.Equal(
                    [.. data.OrderBy(o => o.Title, StringComparer.Ordinal).Select(o => o.Posts.Count(p => !p.Scores.Contains(wanted)))],
                    db.Entities.OrderBy(o => o.Title).Select(o => o.Posts.Count(p => !p.Scores.Contains(wanted))).ToList());
            }
        }

        using var constants = CreateQuantifierContext(mongoCollection, MongoQueryProvider.NativeOnly);
        Assert.Equal(["a"], constants.Entities.Where(o => o.Posts.Any(p => p.Scores.Contains(5))).OrderBy(o => o.Title).Select(o => o.Title).ToList());
    }

    private static SingleEntityDbContext<QuantifierOwner> CreateQuantifierContext(
        IMongoCollection<QuantifierOwner> collection, MongoQueryProvider mode)
        => SingleEntityDbContext.Create(
            collection,
            QuantifierModel,
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });

    // #40: outside a complex element scope the query dialect's `{f: null}` also matches a MISSING array, so an item that can be null
    // (null constant, nullable or string parameter) must not be translated there; it declines (NativeOnly throws) rather than
    // answering a missing array as "contains null".

    public class NullableRow
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
        public List<int?> Maybe { get; set; } = [];
        public List<Guid?> OptCodes { get; set; } = [];
        public List<string?> Names { get; set; } = [];
    }

    [Fact]
    public void Null_capable_items_outside_a_complex_element_scope_decline_natively()
    {
        var raw = database.MongoDatabase.GetCollection<BsonDocument>(UniqueCollectionName(nameof(Null_capable_items_outside_a_complex_element_scope_decline_natively)));
        raw.InsertMany([
            new BsonDocument { { "Label", "has" }, { "Maybe", new BsonArray { 5, BsonNull.Value } }, { "OptCodes", new BsonArray() }, { "Names", new BsonArray() } },
            new BsonDocument { { "Label", "missing" } },
            new BsonDocument { { "Label", "nulls" }, { "Maybe", BsonNull.Value }, { "OptCodes", BsonNull.Value }, { "Names", BsonNull.Value } }
        ]);
        var collection = database.MongoDatabase.GetCollection<NullableRow>(raw.CollectionNamespace.CollectionName);

        int? five = 5;
        int? noInt = null;
        Guid? code = CodeA;
        string? name = "n";

        using var db = SingleEntityDbContext.Create(
            collection,
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(MongoQueryProvider.NativeOnly);
            });

        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Entities.Where(e => e.Maybe.Contains(null)).Select(e => e.Label).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Entities.Where(e => !e.Maybe.Contains(null)).Select(e => e.Label).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Entities.Where(e => e.Maybe.Contains(five)).Select(e => e.Label).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Entities.Where(e => e.Maybe.Contains(noInt)).Select(e => e.Label).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Entities.Where(e => e.OptCodes.Contains(code)).Select(e => e.Label).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Entities.Where(e => e.Names.Contains(name)).Select(e => e.Label).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Entities.Where(e => e.Names.Contains(null)).Select(e => e.Label).ToList());
    }

    private IMongoCollection<Row> Seed(string name)
    {
        var collection = database.MongoDatabase.GetCollection<Row>(UniqueCollectionName(name));
        collection.InsertMany([
            new Row { Label = "A", Tags = ["keep", "other"], Codes = [CodeA, CodeB] },
            new Row { Label = "B", Tags = ["other"], Codes = [CodeB] },
            new Row { Label = "C", Tags = ["keep"], Codes = [CodeA, CodeC] }
        ]);
        return collection;
    }

    private string UniqueCollectionName(string name)
        => TemporaryDatabaseFixtureBase.CreateCollectionName(name) + Guid.NewGuid().ToString("N")[..8];

    private static SingleEntityDbContext<Row> CreateContext(IMongoCollection<Row> collection, MongoQueryProvider mode)
        => SingleEntityDbContext.Create(
            collection,
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });
}
