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
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A captured value in <c>??</c> or <c>?:</c> (#267, #268). It isn't compared with a property, so it is sent as its type is stored by default.
/// </summary>
public class NativeParameterInConditionalTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Row
    {
        public int Id { get; set; }
        public int I { get; set; }
        public char C { get; set; }
        public char? NC { get; set; }
        public string S { get; set; } = "";
        public Guid G { get; set; }
        public Guid? NG { get; set; }
        public DateOnly Date { get; set; }
        public DateOnly? NDate { get; set; }
        public TimeOnly Time { get; set; }
        public TimeSpan Span { get; set; }
        public TimeSpan? NSpan { get; set; }
        public DateTimeOffset Dto { get; set; }
        public Guid Text { get; set; }
    }

    private static readonly Guid G1 = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid G2 = new("22222222-2222-2222-2222-222222222222");
    private static readonly DateOnly Date1 = new(2020, 1, 1);
    private static readonly TimeOnly Time1 = new(10, 30);
    private static readonly TimeSpan Span1 = TimeSpan.FromHours(1);
    private static readonly DateTimeOffset Dto1 = new(2020, 1, 1, 10, 0, 0, TimeSpan.FromHours(2));

    private static List<Row> CreateRows()
        =>
        [
            new() { Id = 1, I = 1, C = 'z', S = "nz", G = G1, NG = null, Date = Date1, Time = Time1, Span = Span1, Dto = Dto1, Text = G1 },
            new()
            {
                Id = 2, I = 1, C = 'a', S = "ab", G = G2, NG = G2, Date = Date1.AddDays(1), NDate = Date1, Time = Time1.AddHours(1),
                Span = Span1 * 30, NSpan = Span1 * 2, Dto = Dto1.AddDays(1), Text = G2
            },
            new()
            {
                Id = 3, I = -1, C = 'b', NC = 'q', S = "", G = G2, NG = G1, Date = Date1.AddDays(-1), NDate = Date1.AddDays(5), Time = Time1.AddHours(-1),
                Span = Span1 * 3, NSpan = Span1, Dto = Dto1.AddDays(-1), Text = G2
            }
        ];

    private static readonly Dictionary<string, Expression<Func<Row, bool>>> Predicates = CreatePredicates();

    private static Dictionary<string, Expression<Func<Row, bool>>> CreatePredicates()
    {
        var guid = G1;
        Guid? nullGuid = null;
        var date = Date1;
        var time = Time1;
        var span = Span1;
        var dto = Dto1;
        var ch = 'n';
        char[] chars = ['n'];
        object boxed = 'n';
        object boxedNumber = 5;

        return new()
        {
            ["guid_coalesce"] = x => (x.NG ?? guid) == guid,
            ["guid_conditional"] = x => (x.I > 0 ? x.G : guid) == guid,
            ["guid_conditional_null"] = x => (x.I > 0 ? x.NG : nullGuid) == null,
            ["guid_field"] = x => (x.NG ?? guid) == x.G,
            ["guid_constant"] = x => (x.NG ?? Guid.Empty) == guid,
            ["date_conditional"] = x => (x.I > 5 ? x.Date : date) == date,
            ["date_coalesce"] = x => (x.NDate ?? date) == date,
            ["date_less"] = x => (x.NDate ?? date) <= date,
            ["time_conditional"] = x => (x.I > 0 ? x.Time : time) == time,
            ["time_less"] = x => (x.I > 0 ? x.Time : time) <= time,
            ["span_conditional"] = x => (x.I > 0 ? x.Span : span) == span,
            ["span_coalesce"] = x => (x.NSpan ?? span) == span,
            ["offset_conditional"] = x => (x.I > 0 ? x.Dto : dto) == dto,
            ["char_conditional"] = x => (x.I > 0 ? x.C : ch) == ch,
            ["char_conditional_less"] = x => (x.I > 0 ? x.C : ch) <= ch,
            ["char_field"] = x => (x.I > 0 ? ch : x.C) == x.C,
            ["char_array_item"] = x => (x.I > 0 ? x.C : chars[0]) == ch,

            // A string operator needs the text of the character
            ["char_index_of"] = x => x.S.IndexOf(ch) == 0,
            ["char_replace"] = x => x.S.Replace(ch, 'a') == "az",
            ["char_starts_with"] = x => x.S.StartsWith(ch),
            ["char_contains"] = x => x.S.Contains(ch),
            ["char_concat"] = x => x.S + ch == "abn",
            ["char_concat_constant"] = x => x.S + 'n' == "abn",
            ["char_concat_choice"] = x => x.S + (x.I > 0 ? ch : 'b') == "abn",
            ["char_concat_boxed"] = x => x.S + boxed == "abn",
            ["char_concat_boxed_number"] = x => x.S + boxedNumber == "ab5",
            ["char_join"] = x => string.Join(ch, new[] { x.S, x.S }) == "abnab",
            ["char_join_constant"] = x => string.Join('n', new[] { x.S, x.S }) == "abnab",
            ["char_concat_conditional"] = x => (x.I > 0 ? x.S + ch : x.S) == "abn"
        };
    }

    public static TheoryData<string> PredicateNames => [.. Predicates.Keys];

    [Theory]
    [MemberData(nameof(PredicateNames))]
    public void Filter_matches_in_memory(string name)
    {
        var rows = CreateRows();
        var predicate = Predicates[name];
        Assert.Equal(
            rows.Where(predicate.Compile()).Select(x => x.Id),
            Seed(rows, MongoQueryProvider.NativeOnly).Entities.Where(predicate).OrderBy(x => x.Id).Select(x => x.Id).ToList());
    }

    [Fact]
    public void Projection_and_order_match_in_memory()
    {
        var rows = CreateRows();
        using var db = Seed(rows, MongoQueryProvider.NativeOnly);
        var guid = G1;
        var date = Date1;
        var span = Span1;
        var dto = Dto1;
        var ch = 'n';

        void Same<T>(Expression<Func<Row, T>> selector)
            => Assert.Equal(rows.Select(selector.Compile()), db.Entities.OrderBy(x => x.Id).Select(selector).ToList());

        void SameOrder<T>(Expression<Func<Row, T>> key)
            => Assert.Equal(rows.OrderBy(key.Compile()).Select(x => x.Id), db.Entities.OrderBy(key).Select(x => x.Id).ToList());

        Same(x => guid);
        Same(x => span);
        Same(x => x.NG ?? guid);
        Same(x => x.I > 0 ? x.Date : date);
        Same(x => x.NSpan ?? span);
        Same(x => x.I > 0 ? x.Dto : dto);
        Same(x => x.I > 0 ? x.C : ch);
        Same(x => x.I > 0 ? x.S.FirstOrDefault() : ch);
        Same(x => x.S + ch);

        // Text in some rows and a number in others: the client reads both
        Same(x => x.I > 0 ? x.S.FirstOrDefault() : x.C);
        Same(x => new { V = x.I > 0 ? x.C : x.S.LastOrDefault() });
        Same(x => x.NC ?? x.S.FirstOrDefault());
        SameOrder(x => x.I > 0 ? x.C : ch);
        SameOrder(x => x.I > 0 ? x.S.FirstOrDefault() : ch);
        SameOrder(x => x.I > 0 ? x.S.FirstOrDefault() : 'n');
        SameOrder(x => x.I > 0 ? x.Date : date);
        SameOrder(x => x.I > 0 ? x.G : guid);
    }

    [Fact]
    public void A_choice_that_includes_a_captured_value_can_be_a_group_key()
    {
        var rows = CreateRows();
        using var db = Seed(rows, MongoQueryProvider.NativeOnly);
        var guid = G1;
        var date = Date1;
        var time = Time1;
        var span = Span1;
        var dto = Dto1;

        void Same<T>(Expression<Func<Row, T>> key)
        {
            var actual = db.Entities.GroupBy(key).Select(g => new { g.Key, Count = g.Count() }).ToList();
            var expected = rows.GroupBy(key.Compile()).Select(g => new { g.Key, Count = g.Count() });
            Assert.Equal(expected.OrderBy(g => g.Key), actual.OrderBy(g => g.Key));
        }

        Same(x => x.NG ?? guid);
        Same(x => x.I > 0 ? x.Date : date);
        Same(x => x.I > 0 ? x.Time : time);
        Same(x => x.NSpan ?? span);
        Same(x => x.I > 0 ? x.Dto : dto);
    }

    // Only the captured character: a stored char in a concatenation is still written as its number (#298).
    [Fact]
    public void A_captured_character_beside_a_stored_one_is_text_in_a_concatenation()
    {
        using var db = Seed(CreateRows(), MongoQueryProvider.NativeOnly);
        var ch = 'n';

        Assert.Equal([3], db.Entities.Where(x => x.S + (x.I > 0 ? x.C : ch) == "n").Select(x => x.Id).ToList());
        Assert.Equal([2], db.Entities.Where(x => x.S + (x.NC ?? ch) == "abn").Select(x => x.Id).ToList());
    }

    [Fact]
    public void A_set_operation_finds_a_captured_character_equal_to_one_of_a_string()
    {
        var rows = CreateRows();
        using var db = Seed(rows, MongoQueryProvider.NativeOnly);
        var ch = 'n';
        var first = db.Entities.Select(x => x.S.FirstOrDefault());

        Assert.Equal(['\0', 'a', 'n'], first.Union(db.Entities.Select(x => ch)).ToList().Order());
        Assert.Equal(['\0', 'a', 'n'], first.Distinct().Union(db.Entities.Select(x => ch)).ToList().Order());
        Assert.Equal(['a', 'n'], db.Entities.Where(x => x.I > 0).Select(x => x.I > 0 ? ch : 'b')
            .Union(db.Entities.Where(x => x.I > 0).Select(x => x.S.FirstOrDefault())).ToList().Order());
        Assert.Equal(
            2,
            db.Entities.Where(x => x.I > 0).Select(x => new { x.I, V = x.S.FirstOrDefault() })
                .Union(db.Entities.Where(x => x.I > 0).Select(x => new { x.I, V = ch })).ToList().Count);
        Assert.Equal(['a', 'b', 'n', 'z'], db.Entities.Select(x => x.C).Union(db.Entities.Select(x => ch)).ToList().Order());

        Assert.Throws<NativeTranslationNotSupportedException>(() => first.Union(db.Entities.Select(x => x.C)).ToList());
    }

    // The value is not baked into the cached query.
    [Fact]
    public void A_captured_value_is_read_on_every_execution()
    {
        var rows = CreateRows();
        using var db = Seed(rows, MongoQueryProvider.NativeOnly);

        foreach (var guid in new[] { G1, G2 })
        {
            Assert.Equal(
                rows.Where(x => (x.NG ?? guid) == G2).Select(x => x.Id),
                db.Entities.Where(x => (x.NG ?? guid) == G2).OrderBy(x => x.Id).Select(x => x.Id).ToList());
        }
    }

    // One side would be text and the other a number or a binary value, so they would never be equal.
    [Fact]
    public void Values_that_are_stored_differently_are_refused()
    {
        using var db = Seed(CreateRows(), MongoQueryProvider.NativeOnly);
        var guid = G1;
        var ch = 'n';

        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Entities.Where(x => (x.I > 0 ? x.Text : guid) == guid).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Entities.OrderBy(x => x.I > 0 ? x.Text : guid).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Entities.OrderBy(x => x.I > 0 ? x.C : x.S.FirstOrDefault()).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(
            () => db.Entities.GroupBy(x => x.I > 0 ? x.C : x.S.FirstOrDefault()).Select(g => new { g.Key, Count = g.Count() }).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(
            () => db.Entities.Select(x => x.I > 0 ? x.C : x.S.FirstOrDefault()).Distinct().ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(
            () => db.Entities.Where(x => (x.I > 0 ? x.S.FirstOrDefault() : ch) == 'n').ToList());
    }

    // The converted property needs the driver, as before.
    [Fact]
    public void A_converted_property_falls_back_to_the_driver()
    {
        var rows = CreateRows();
        using var db = Seed(rows, MongoQueryProvider.Native);
        var guid = G1;

        Assert.Equal([1, 3], db.Entities.Where(x => (x.I > 0 ? x.Text : guid) == guid).OrderBy(x => x.Id).Select(x => x.Id).ToList());
    }

    private SingleEntityDbContext<Row> Seed(List<Row> rows, MongoQueryProvider mode)
    {
        var collection = database.OpenCollection<Row>(TemporaryDatabaseFixtureBase.CreateCollectionName("cond") + Guid.NewGuid().ToString("N")[..8]);
        collection.Seed(BuildModel, rows);
        return SingleEntityDbContext.Create(
            collection,
            BuildModel,
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });
    }

    private static void BuildModel(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Row>().Property(x => x.Text).HasConversion<string>();
}
