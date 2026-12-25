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
using MongoDB.Bson;
using MongoDB.Driver.Linq;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// LINQ operators over a list from the query (#215): a captured list whose operators read the row (<c>ints.Count(i =&gt; i &gt; x.Rank)</c>), a
/// list written in the query that holds values of the row (<c>new[] { 1, x.Rank }.Max()</c>), and a list combined with an array field
/// (<c>ints.Union(x.Nums)</c>).
/// </summary>
/// <remarks>
/// As over an array field, an item that isn't there reads as null. Every predicate also runs negated, which must return exactly the other rows.
/// </remarks>
public class NativeListOperatorTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public enum Color { Red, Green, Blue }

    public class Row
    {
        public string Id { get; set; } = "";
        public int Rank { get; set; }
        public int? NRank { get; set; }
        public int Level { get; set; }
        public short Small { get; set; }
        public double Ratio { get; set; }
        public decimal Price { get; set; }
        public string? Str { get; set; }
        public DateTime Date { get; set; }
        public Guid Key { get; set; }
        public Color Color { get; set; }
        public bool Flag { get; set; }
        public char Grade { get; set; }
        public TimeSpan Span { get; set; }
        public int Converted { get; set; }
        public List<int> Nums { get; set; } = [];
        public List<string> Tags { get; set; } = [];
        public List<Address> Addresses { get; set; } = [];
    }

    public class Address
    {
        public string City { get; set; } = "";
        public int Zip { get; set; }
    }

    private static readonly DateTime D1 = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime D2 = new(2021, 6, 15, 12, 30, 0, DateTimeKind.Utc);
    private static readonly Guid G1 = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid G2 = new("22222222-2222-2222-2222-222222222222");

    private static List<Row> CreateRows()
        =>
        [
            new() { Id = "a", Rank = 0, NRank = null, Level = 0, Small = 1, Ratio = 0.5, Price = 1.5m, Str = null, Date = D1, Key = G1, Grade = 'a' },
            new()
            {
                Id = "b", Rank = 1, NRank = 1, Level = 2, Small = 2, Ratio = 1.5, Price = 2.5m, Str = "a", Date = D2, Key = G2, Color = Color.Green,
                Flag = true, Grade = 'b', Span = TimeSpan.FromHours(1), Converted = 1, Nums = [1, 2, 3], Tags = ["a", "$Str"],
                Addresses = [new() { City = "Oslo", Zip = 10 }]
            },
            new()
            {
                Id = "c", Rank = 2, NRank = 5, Level = 1, Small = -1, Ratio = 2.5, Price = 0.5m, Str = "$Str", Date = D2, Key = G1, Color = Color.Blue,
                Grade = 'c', Span = TimeSpan.FromHours(2), Converted = 2, Nums = [10], Tags = ["b"],
                Addresses = [new() { City = "Rome", Zip = 1 }, new() { City = "Oslo", Zip = 2 }]
            },
            new()
            {
                Id = "d", Rank = -1, NRank = null, Level = 30, Small = 30, Ratio = -1, Price = 30m, Str = "cc", Date = D1, Key = G2, Color = Color.Green,
                Flag = true, Nums = [2, 2, 30], Tags = ["cc", "a", "b"]
            },
            new() { Id = "e", Rank = 30, NRank = 30, Level = 30, Small = 7, Ratio = 30, Price = 30, Str = "b", Date = D2, Key = G2, Nums = [1] }
        ];

    private static T? At<T>(IEnumerable<T> source, int index) where T : struct
        => index >= 0 && index < source.Count() ? source.ElementAt(index) : null;

    private static T? RefAt<T>(IEnumerable<T> source, int index) where T : class
        => index >= 0 && index < source.Count() ? source.ElementAt(index) : null;

    // A string test is false for a null on either side, where C# throws.
    private static bool Test(string? text, string? term, Func<string, string, bool> test)
        => text != null && term != null && test(text, term);

    private static readonly int[] Ints = [1, 2, 30];
    private static readonly List<int> IntList = [1, 2, 30];
    private static readonly HashSet<int> IntSet = [1, 2, 30];
    private static readonly int?[] NInts = [1, null, 5];
    private static readonly string[] Strings = ["$Str", "a", "b"];
    private static readonly string?[] NStrings = ["a", null, "tr"];
    private static readonly DateTime[] Dates = [D1, D2];
    private static readonly Guid[] Guids = [G1];
    private static readonly Color[] Colors = [Color.Green, Color.Blue];
    private static readonly TimeSpan[] Spans = [TimeSpan.FromHours(1)];
    private static readonly char[] Chars = ['a', 'b', 'x'];
    private static readonly char Letter = 'a';
    private static readonly int One = 1;
    private static readonly string Dollar = "$Str";

    // name, the query, and what it means in memory if LINQ to Objects would throw
    private static readonly Dictionary<string, (Expression<Func<Row, bool>> Query, Func<Row, bool>? Oracle)> Predicates = new()
    {
        // A captured or constant list whose lambda reads the row
        ["count"] = (x => Ints.Count(i => i > x.Rank) == 2, null),
        ["count_list"] = (x => IntList.Count(i => i > x.Rank) == 2, null),
        ["count_set"] = (x => IntSet.Count(i => i > x.Rank) == 2, null),
        ["count_inline"] = (x => new[] { 2, 999 }.Count(i => i > x.Rank) == 2, null),
        ["count_inline_one"] = (x => new[] { 2 }.Count(i => i > x.Rank) == 1, null),
        ["count_inline_captured"] = (x => new[] { One, 999 }.Count(i => i > x.Rank) == 2, null),
        ["count_empty"] = (x => new int[0].Count(i => i > x.Rank) == 0, null),
        ["count_nullable"] = (x => NInts.Count(i => i == x.NRank) == 1, null),
        ["count_nullable_lt"] = (x => NInts.Count(i => i < x.Level) == 1, null),
        ["count_widened"] = (x => Ints.Count(i => i > x.Small) == 1, null),
        ["count_double"] = (x => new[] { 0.5, 2 }.Count(d => d > x.Ratio) == 1, null),
        ["count_decimal"] = (x => new[] { 1m, 2m }.Count(d => d > x.Price) == 1, null),
        ["count_string"] = (x => Strings.Count(s => s == x.Str) == 1, null),
        ["count_date"] = (x => Dates.Count(d => d > x.Date) == 1, null),
        ["count_guid"] = (x => Guids.Count(g => g == x.Key) == 1, null),
        ["count_enum"] = (x => Colors.Count(c => c == x.Color) == 1, null),
        ["any"] = (x => Ints.Any(i => i > x.Rank), null),
        ["any_range"] = (x => Ints.Any(i => i > x.Rank && i < x.Level), null),
        ["any_startswith"] = (x => new[] { "a", "c" }.Any(s => x.Str!.StartsWith(s)), x => new[] { "a", "c" }.Any(s => Test(x.Str, s, (a, b) => a.StartsWith(b)))),
        ["any_startswith_null"] = (x => NStrings.Any(s => x.Str!.StartsWith(s!)), x => NStrings.Any(s => Test(x.Str, s, (a, b) => a.StartsWith(b)))),
        ["any_endswith"] = (x => NStrings.Any(s => x.Str!.EndsWith(s!)), x => NStrings.Any(s => Test(x.Str, s, (a, b) => a.EndsWith(b)))),
        ["any_contains_text"] = (x => NStrings.Any(s => x.Str!.Contains(s!)), x => NStrings.Any(s => Test(x.Str, s, (a, b) => a.Contains(b)))),
        ["any_not_startswith"] = (x => NStrings.Any(s => !x.Str!.StartsWith(s!)), x => NStrings.Any(s => !Test(x.Str, s, (a, b) => a.StartsWith(b)))),
        ["all_contains_text"] = (x => new[] { "$", "S" }.All(s => x.Str!.Contains(s)), x => new[] { "$", "S" }.All(s => Test(x.Str, s, (a, b) => a.Contains(b)))),
        ["any_startswith_row"] = (x => Strings.Any(s => s.StartsWith(x.Str!)), x => Strings.Any(s => Test(s, x.Str, (a, b) => a.StartsWith(b)))),
        ["any_startswith_literal"] = (x => Strings.Any(s => x.Str!.StartsWith("$") && s == x.Str), x => x.Str == "$Str"),
        ["all"] = (x => Ints.All(i => i > x.Rank), null),
        ["all_empty"] = (x => new int[0].All(i => i > x.Rank), null),
        ["where_any"] = (x => Ints.Where(i => i != x.Rank).Any(i => i < x.Level), null),
        ["where_contains"] = (x => Ints.Where(i => i > x.Rank).Contains(x.Level), null),
        ["where_max"] = (x => Ints.Where(i => i > x.Rank).Max() == 30, x => Ints.Any(i => i > x.Rank)),
#if EF11 // EF Core 8 to 10 throw while they look for parameters: they try to evaluate the `i` of a Select over a captured list.
        ["select_max"] = (x => Ints.Select(i => i * x.Rank).Max() == 30, null),
#endif
        ["max_selector"] = (x => Ints.Max(i => i + x.Rank) == 31, null),
        ["sum_selector"] = (x => Ints.Sum(i => i * x.Rank) == 33, null),
        ["skip_column"] = (x => Ints.Skip(x.Rank).Count() == 1, null),
        ["take_column"] = (x => Ints.Take(x.Rank).Contains(1), null),

        // A position that the row gives
        ["index"] = (x => Ints[x.Rank] == 2, x => At(Ints, x.Rank) == 2),
        ["index_list"] = (x => IntList[x.Rank] == 2, x => At(Ints, x.Rank) == 2),
        ["index_ne"] = (x => Ints[x.Rank] != 2, x => At(Ints, x.Rank) != 2),
        ["index_lt_column"] = (x => Ints[x.Rank] < x.Level, x => At(Ints, x.Rank) < x.Level),
        ["index_eq_column"] = (x => Ints[x.Rank] == x.Level, x => At(Ints, x.Rank) == x.Level),
        ["index_string"] = (x => Strings[x.Rank] == "$Str", x => RefAt(Strings, x.Rank) == "$Str"),
        ["index_string_column"] = (x => Strings[x.Rank] == x.Str, x => RefAt(Strings, x.Rank) == x.Str),
        ["elementat_inline"] = (x => new[] { 5, 6 }.ElementAt(x.Rank) == 6, x => At([5, 6], x.Rank) == 6),
        ["elementatordefault"] = (x => Ints.ElementAtOrDefault(x.Rank) == 0, null),
        ["first_pred"] = (x => Ints.First(i => i > x.Rank) == 2, x => At(Ints.Where(i => i > x.Rank), 0) == 2),
        ["firstordefault_pred"] = (x => Ints.FirstOrDefault(i => i > x.Rank) == 0, null),
        ["last_inline"] = (x => new[] { 1, x.Rank }.Last() == 2, null),

        // A list that holds values of the row
        ["inline_max"] = (x => new[] { 1, x.Rank }.Max() == 2, null),
        ["inline_min"] = (x => new[] { 1, x.Rank }.Min() == 1, null),
        ["inline_max_three"] = (x => new[] { One, x.Rank, x.Level }.Max() == 30, null),
        ["inline_list_max"] = (x => new List<int> { One, x.Rank, x.Level }.Max() == 30, null),
        ["inline_max_nullable"] = (x => new int?[] { x.NRank, null }.Max() == null, null),
        ["inline_max_nullable_value"] = (x => new int?[] { x.NRank, 2 }.Max() == 2, null),
        ["inline_min_nullable"] = (x => new int?[] { x.NRank, 2 }.Min() == 1, null),
        ["inline_sum"] = (x => new[] { x.Rank, x.Level, 1 }.Sum() == 4, null),
        ["inline_average"] = (x => new[] { x.Rank, x.Level }.Average() == 1.5, null),
        ["inline_max_double"] = (x => new[] { x.Ratio, 1 }.Max() == 1, null),
        ["inline_max_decimal"] = (x => new[] { x.Price, 1m }.Max() == 1.5m, null),
        ["inline_max_date"] = (x => new[] { x.Date, new DateTime(2020, 6, 1, 0, 0, 0, DateTimeKind.Utc) }.Max() > new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc), null),
        ["inline_count"] = (x => new[] { x.Rank, x.Level }.Count() == 2, null),
        ["inline_count_single"] = (x => new[] { x.Rank }.Count() == 1, null),
        ["inline_count_pred"] = (x => new[] { x.Rank, x.Level }.Count(i => i > 1) == 1, null),
        ["inline_any_pred"] = (x => new[] { x.Rank, x.Level }.Any(i => i == 2), null),
        ["inline_distinct"] = (x => new[] { x.Rank, x.Level }.Distinct().Count() == 1, null),
        ["inline_reverse"] = (x => new[] { x.Rank, x.Level }.AsEnumerable().Reverse().First() == 2, null),
        ["inline_index"] = (x => new[] { 1, x.Rank, 3 }[x.Rank] == 1, x => At([1, x.Rank, 3], x.Rank) == 1),
        ["inline_contains_constant"] = (x => new[] { x.Rank, x.Level }.Contains(2), null),
        ["inline_contains_column"] = (x => new[] { 30, One, x.Rank }.Contains(x.Level), null),
        ["inline_contains_computed"] = (x => new[] { 1, x.Rank }.Contains(x.Level - 1), null),
        ["inline_contains_nullable"] = (x => new int?[] { null, x.Rank }.Contains(x.NRank), null),
        ["inline_contains_string"] = (x => new[] { "$Str", x.Str }.Contains("$Str"), null),
        // A captured or constant "$Str" is text, not the field.
        ["inline_contains_dollar"] = (x => new[] { Dollar, x.Str }.Contains("a"), null),
        ["inline_count_dollar"] = (x => new[] { Dollar, "a" }.Count(s => s == x.Str) == 1, null),
        ["inline_contains_null_string"] = (x => new[] { "a", x.Str }.Contains(null), null),
        ["captured_contains_computed"] = (x => Ints.Contains(x.Rank + 1), null),
        ["inline_equals"] = (x => new[] { x.Rank, x.Level }.SequenceEqual(new[] { 1, 2 }), null),
        ["inline_equals_captured"] = (x => new[] { x.Rank, x.Level, 30 }.SequenceEqual(Ints), null),
        ["captured_equals_inline"] = (x => Ints.SequenceEqual(new[] { x.Rank, x.Level, 30 }), null),

        // A list ahead of an array field
        ["union"] = (x => Ints.Union(x.Nums).Count() == 4, null),
        ["union_inline"] = (x => new[] { 1, x.Rank }.Union(x.Nums).Count() == 3, null),
        ["concat_count"] = (x => Ints.Concat(x.Nums).Count() == 4, null),
        ["concat_elementat"] = (x => Ints.Concat(x.Nums).ElementAt(3) == 1, x => At(Ints.Concat(x.Nums), 3) == 1),
        ["intersect"] = (x => Ints.Intersect(x.Nums).Any(), null),
        ["except"] = (x => Ints.Except(x.Nums).Count() == 2, null),
        ["except_inline"] = (x => new[] { 10, 11 }.Except(x.Nums).Count() == 1, null),
        ["except_strings"] = (x => Strings.Except(x.Tags).Count() == 1, null),
        ["skip_union"] = (x => Ints.Skip(1).Union(x.Nums).Count() == 3, null),
        ["where_union"] = (x => Ints.Where(i => i > x.Rank).Union(x.Nums).Count() == 3, null),
        ["array_union_list_where"] = (x => x.Nums.Union(Ints.Where(i => i > x.Rank)).Count() == 3, null),
        ["union_owned_select"] = (x => Ints.Union(x.Addresses.Select(a => a.Zip)).Count() == 4, null),
        ["union_two_lists"] = (x => Ints.Where(i => i > x.Rank).Union(new[] { x.Level }).Count() == 3, null),
        ["prepend"] = (x => Ints.Prepend(x.Rank).Distinct().Count() == 3, null),
        ["all_in_array"] = (x => new[] { 1, 2 }.All(i => x.Nums.Contains(i)), null),
        ["all_captured_in_array"] = (x => Strings.All(s => x.Tags.Contains(s)), null),
        ["any_in_array"] = (x => Ints.Any(i => x.Nums.Contains(i)), null),
        ["equals_mirrored"] = (x => Ints.Take(x.Rank) == x.Nums, x => x.Nums.SequenceEqual(Ints.Take(x.Rank))),
        ["sequenceequal_mirrored"] = (x => new[] { 1, 2, 3 }.SequenceEqual(x.Nums), null),

        // A search term that an array gives
        ["array_any_startswith"] = (x => x.Tags.Any(t => x.Str!.StartsWith(t)), x => x.Tags.Any(t => Test(x.Str, t, (a, b) => a.StartsWith(b)))),
        ["startswith_array_item"] = (x => x.Str!.StartsWith(x.Tags[0]), x => Test(x.Str, RefAt(x.Tags, 0), (a, b) => a.StartsWith(b))),
        ["endswith_array_item"] = (x => x.Str!.EndsWith(x.Tags[0]), x => Test(x.Str, RefAt(x.Tags, 0), (a, b) => a.EndsWith(b))),
        ["endswith_owned_member"] = (x => x.Addresses.Any(a => (x.Str + "Oslo").EndsWith(a.City)), null),
        ["contains_computed_text"] = (x => (x.Str + "1").Contains(x.Str + x.Rank), null),

        // The text "$Str" searched for a value of the row is not the field.
        ["constant_contains_row"] = (x => "$Str".Contains(x.Str!), x => Test("$Str", x.Str, (a, b) => a.Contains(b))),
        ["constant_startswith_row"] = (x => "$Str".StartsWith(x.Str!), x => Test("$Str", x.Str, (a, b) => a.StartsWith(b))),
        ["constant_endswith_row"] = (x => "$Str".EndsWith(x.Str!), x => Test("$Str", x.Str, (a, b) => a.EndsWith(b))),
        ["constant_variable_contains_row"] = (x => "$$ROOT".Contains(x.Str!), x => Test("$$ROOT", x.Str, (a, b) => a.Contains(b))),

        // Characters: C# compares them as integers. Rows d and e have the character 0.
        ["char_index"] = (x => Chars[x.Rank] == 'b', x => At(Chars, x.Rank) == 'b'),
        ["char_count"] = (x => Chars.Count(c => c == x.Grade) == 1, null),
        ["char_count_greater"] = (x => Chars.Count(c => c > x.Grade) == 2, null),
        ["char_first_or_default"] = (x => Chars.FirstOrDefault(c => c < x.Grade) == '\0', null),
        ["char_inline_max"] = (x => new[] { 'b', x.Grade }.Max() == 'b', null),
        ["char_inline_contains"] = (x => new[] { 'a', x.Grade }.Contains('b'), null),
        ["char_contains_row"] = (x => Chars.Contains(x.Grade), null),
        // An array of the first characters is an array of strings on the server
        ["char_map_contains"] = (x => x.Tags.Select(t => t.FirstOrDefault()).Contains('a'), null),
        ["char_map_contains_captured"] = (x => x.Tags.Select(t => t.LastOrDefault()).Contains(Letter), null),
        ["char_map_inline_contains"] = (x => new[] { x.Str ?? "", "b" }.Select(s => s.FirstOrDefault()).Contains('a'), null),
        ["char_map_count"] = (x => x.Tags.Select(t => t.FirstOrDefault()).Count() == 2, null),

        // Combined
        ["conditional"] = (x => (x.Rank >= 0 && x.Rank < 3 ? Ints[x.Rank] : -1) == 30, null)
    };

    public static TheoryData<string> PredicateNames => [.. Predicates.Keys];

    [Theory]
    [MemberData(nameof(PredicateNames))]
    public void Filter_matches_in_memory(string name)
    {
        var (query, oracle) = Predicates[name];
        oracle ??= query.Compile();
        using var db = Seed(out var rows);

        Assert.Equal(rows.Where(oracle).Select(x => x.Id), db.Entities.Where(query).OrderBy(x => x.Id).Select(x => x.Id).ToList());

        var negated = Expression.Lambda<Func<Row, bool>>(Expression.Not(query.Body), query.Parameters);
        Assert.Equal(rows.Where(x => !oracle(x)).Select(x => x.Id), db.Entities.Where(negated).OrderBy(x => x.Id).Select(x => x.Id).ToList());
    }

    private static Action<IQueryable<Row>, List<Row>> Projects<T>(Expression<Func<Row, T>> query, Func<Row, T>? oracle = null)
        => (entities, rows) => Assert.Equal(rows.Select(oracle ?? query.Compile()), entities.OrderBy(x => x.Id).Select(query).ToList());

    private static readonly Dictionary<string, Action<IQueryable<Row>, List<Row>>> Projections = new()
    {
        ["count"] = Projects(x => Ints.Count(i => i > x.Rank)),
        ["any"] = Projects(x => Ints.Any(i => i > x.Rank)),
        ["max"] = Projects(x => new[] { x.Rank, x.Level }.Max()),
        ["max_anonymous"] = Projects(x => new { x.Id, Max = new[] { x.Rank, x.Level }.Max() }),
        ["index_nullable"] = Projects(x => (int?)Ints[x.Rank], x => At(Ints, x.Rank)),
        ["index_string"] = Projects(x => Strings[x.Rank], x => RefAt(Strings, x.Rank)!),
        ["index_guarded"] = Projects(x => x.Rank >= 0 && x.Rank < 3 ? Strings[x.Rank] : "none"),
        ["index_char"] = Projects(x => (char?)Chars[x.Rank], x => At(Chars, x.Rank)),
        ["max_char"] = Projects(x => new[] { 'b', x.Grade }.Max()),
        ["char_map"] = Projects(x => x.Tags.Select(t => t.FirstOrDefault()).ToList()),
        ["contains"] = Projects(x => new[] { 30, x.Rank }.Contains(x.Level)),
        ["concat_list"] = Projects(x => Ints.Concat(x.Nums).ToList()),
        ["where_list"] = Projects(x => Ints.Where(i => i > x.Rank).ToList()),
        ["inline_array"] = Projects(x => new[] { x.Rank, x.Level }),
        ["order_by"] = (entities, rows) => Assert.Equal(
            rows.OrderBy(x => new[] { x.Rank, x.Level }.Max()).ThenBy(x => x.Id).Select(x => x.Id),
            entities.OrderBy(x => new[] { x.Rank, x.Level }.Max()).ThenBy(x => x.Id).Select(x => x.Id).ToList()),
        ["sum"] = (entities, rows) => Assert.Equal(
            rows.Sum(x => Ints.Count(i => i > x.Rank)), entities.Sum(x => Ints.Count(i => i > x.Rank))),
        ["max_of_array_selector"] = (entities, rows) => Assert.Equal(
            rows.Max(x => x.Nums.Sum(n => n * x.Rank)), entities.Max(x => x.Nums.Sum(n => n * x.Rank)))
    };

    public static TheoryData<string> ProjectionNames => [.. Projections.Keys];

    [Theory]
    [MemberData(nameof(ProjectionNames))]
    public void Projection_matches_in_memory(string name)
    {
        using var db = Seed(out var rows);
        Projections[name](db.Entities, rows);
    }

    // The list is a new one each time. A null one is read as empty, as in Contains.
    [Fact]
    public void A_list_is_read_on_every_execution_and_may_be_null()
    {
        using var db = Seed(out var rows);

        void Twice(Func<List<int>?, Expression<Func<Row, bool>>> query, Func<List<int>, Func<Row, bool>> oracle, List<int> first, List<int>? second)
            => NativeModeAssert.TwiceWithDifferentValues(
                v => db.Entities.Where(query((List<int>?)v)).OrderBy(x => x.Id).Select(x => x.Id).ToList(),
                first, rows.Where(oracle(first)).Select(x => x.Id).ToList(),
                second, rows.Where(oracle(second ?? [])).Select(x => x.Id).ToList());

        foreach (var second in new List<int>?[] { [1, 3], [], null })
        {
            Twice(p => x => p!.Count(i => i > x.Rank) == 1, p => x => p.Count(i => i > x.Rank) == 1, [0, 2], second);
            Twice(p => x => p!.Any(i => i > x.Rank), p => x => p.Any(i => i > x.Rank), [0], second);
            Twice(p => x => p!.All(i => i > x.Rank), p => x => p.All(i => i > x.Rank), [0], second);
            Twice(p => x => p![x.Rank] == 3, p => x => At(p, x.Rank) == 3, [3, 4], second);
            Twice(p => x => p!.Union(x.Nums).Count() == 3, p => x => p.Union(x.Nums).Count() == 3, [4, 5], second);
            Twice(p => x => p!.All(i => x.Nums.Contains(i)), p => x => p.All(i => x.Nums.Contains(i)), [2], second);
        }
    }

    [Fact]
    public void A_value_in_a_list_is_read_on_every_execution()
    {
        using var db = Seed(out var rows);

        NativeModeAssert.TwiceWithDifferentValues(
            v =>
            {
                var p = (int)v!;
                return db.Entities.Where(x => new[] { p, x.Rank }.Max() == p).OrderBy(x => x.Id).Select(x => x.Id).ToList();
            },
            1, rows.Where(x => Math.Max(1, x.Rank) == 1).Select(x => x.Id).ToList(),
            2, rows.Where(x => Math.Max(2, x.Rank) == 2).Select(x => x.Id).ToList());
    }

    // The element predicate would compare the stored value, which the server can't convert back. A number stored as a string is converted: see
    // StoredValueConversionTests.Lists.
    [Fact]
    public void A_converted_property_beside_a_list_is_refused()
    {
        using var db = Seed(out _);

        foreach (var predicate in new Expression<Func<Row, bool>>[]
                 {
                     x => Ints.Count(i => i > x.Converted) == 1,
                     x => new[] { 1, x.Converted }.Max() == 1,
                     x => new[] { x.Rank, x.Level }.Contains(x.Converted)
                 })
        {
            Assert.ThrowsAny<Exception>(() => db.Entities.Where(predicate).ToList());
        }
    }

    // The first character of a string is a string on the server, and a char in a list is a number, so they would never be equal.
    [Fact]
    public void The_first_character_of_a_string_beside_a_list_of_characters_is_refused()
    {
        using var db = Seed(out _);

        foreach (var predicate in new Expression<Func<Row, bool>>[]
                 {
                     x => Chars.Count(c => c == x.Str!.FirstOrDefault()) == 1,
                     x => Chars.Contains(x.Str!.FirstOrDefault()),
                     x => Chars.Contains(x.Flag ? x.Str!.LastOrDefault() : x.Grade),
                     x => new[] { 'x', x.Str!.FirstOrDefault() }.Contains('a'),
                     x => new[] { x.Grade, x.Str!.FirstOrDefault() }.Max() == 'b',
                     x => x.Tags.Select(s => s.FirstOrDefault()).Contains(x.Grade),
                     x => x.Tags.Select(s => s.FirstOrDefault()).Any(c => c == x.Grade),
                     x => x.Tags.Select(s => s.FirstOrDefault()).Max() == 'b',
                     x => x.Tags.Select(s => x.Flag ? s.FirstOrDefault() : x.Grade).Contains('b')
                 })
        {
            Assert.Throws<NativeTranslationNotSupportedException>(() => db.Entities.Where(predicate).ToList());
        }
    }

    // The server can only fold ASCII letters of a term that isn't known before the query runs. The driver refuses it too.
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly, typeof(NativeTranslationNotSupportedException))]
    [InlineData(MongoQueryProvider.Native, typeof(ExpressionNotSupportedException))]
    public void A_case_insensitive_search_for_an_item_of_a_list_is_refused(MongoQueryProvider mode, Type expected)
    {
        using var db = Seed(out _, mode);

        Assert.Throws(
            expected,
            () => db.Entities.Where(x => Strings.Any(s => x.Str!.StartsWith(s, StringComparison.OrdinalIgnoreCase))).ToList());
    }

    private SingleEntityDbContext<Row> Seed(out List<Row> rows, MongoQueryProvider mode = MongoQueryProvider.NativeOnly)
    {
        var collection = database.OpenCollection<Row>(TemporaryDatabaseFixtureBase.CreateCollectionName("lists") + Guid.NewGuid().ToString("N")[..8]);
        rows = CreateRows();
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
        => modelBuilder.Entity<Row>(b =>
        {
            b.Property(x => x.Converted).HasConversion(v => 1000 - v, v => 1000 - v);
            b.OwnsMany(x => x.Addresses);
        });
}
