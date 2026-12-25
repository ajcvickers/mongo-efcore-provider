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
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// LINQ operators composed on an array field (#214): an index, <c>ElementAt</c>, <c>First</c>, <c>Last</c>, <c>Skip</c>,
/// <c>Take</c>, <c>Where</c>, <c>Any(pred)</c>, <c>All(pred)</c>, <c>Count(pred)</c>, <c>Contains</c>, <c>Max</c>, <c>Min</c>,
/// <c>Sum</c>, <c>Average</c>, sorting, the set operators and comparison with a list, over a primitive collection and an owned collection.
/// </summary>
/// <remarks>
/// The rule for an element that does not exist (an index past the end, <c>First()</c> or <c>Max()</c> of an empty array), where LINQ
/// to Objects throws: it reads as null, as a missing field does. So <c>== value</c> and the relational operators are false,
/// <c>!= value</c> is true, and <c>== null</c> is true. The <c>OrDefault</c> forms give <c>default(T)</c>. Every predicate
/// also runs negated, which must return exactly the other rows.
/// </remarks>
public class NativeArrayOperatorTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public enum Color { Red, Green, Blue }

    public class Row
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public List<int> Nums { get; set; } = [];
        public int[] Arr { get; set; } = [];
        public List<int?> NNums { get; set; } = [];
        public string[] Tags { get; set; } = [];
        public List<string?> NTags { get; set; } = [];
        public DateTime[] Dates { get; set; } = [];
        public Color[] Colors { get; set; } = [];
        public short[] Shorts { get; set; } = [];
        public char[] Chars { get; set; } = [];
        public Guid[] Guids { get; set; } = [];
        public double[] Doubles { get; set; } = [];
        public bool[] Bools { get; set; } = [];
        public TimeSpan[] Spans { get; set; } = [];
        public int Idx { get; set; }
        public int? NIdx { get; set; }
        public string? Str { get; set; }
        public List<Address> Addresses { get; set; } = [];
        public Home? Home { get; set; }
    }

    public class Address
    {
        public string? City { get; set; }
        public int Zip { get; set; }
        public int? Floor { get; set; }
        public List<int> Codes { get; set; } = [];
    }

    public class Home
    {
        public string? Street { get; set; }
        public List<int> Nums { get; set; } = [];
    }

    private static readonly Guid G1 = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid G2 = new("22222222-2222-2222-2222-222222222222");
    private static readonly DateTime D1 = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime D2 = new(2021, 6, 15, 12, 30, 0, DateTimeKind.Utc);

    // An element that may not be there.
    private static T? At<T>(IEnumerable<T> source, int index) where T : struct
        => index >= 0 && index < source.Count() ? source.ElementAt(index) : null;

    private static T? RefAt<T>(IEnumerable<T> source, int index) where T : class?
        => index >= 0 && index < source.Count() ? source.ElementAt(index) : null;

    private static T? LastOf<T>(IEnumerable<T> source) where T : struct
        => source.Any() ? source.Last() : null;

    private static int? MaxOf(IEnumerable<int> source) => source.Any() ? source.Max() : null;
    private static int? MinOf(IEnumerable<int> source) => source.Any() ? source.Min() : null;
    private static double? AverageOf(IEnumerable<int> source) => source.Any() ? source.Average() : null;

    private static readonly int CapturedIndex = 1;
    private static readonly int CapturedBig = 70000;
    private static readonly string CapturedDollar = "$Str";
    private static readonly string[] CapturedDollars = ["$Str", "a"];
    private static readonly int[] CapturedInts = [2, 3];
    private static readonly Guid[] CapturedGuids = [G1];
    private static readonly TimeSpan[] CapturedSpans = [TimeSpan.FromHours(1)];
    private static readonly short[] CapturedShorts = [7, -1];
    private static readonly Address CapturedAddress = new() { City = "Rome", Zip = 10, Codes = [6] };

    // name, the query, and what it means in memory
    private static readonly Dictionary<string, (Expression<Func<Row, bool>> Query, Func<Row, bool> Oracle)> Predicates = new()
    {
        // An index against a value
        ["index_eq"] = (x => x.Nums[0] == 7, x => At(x.Nums, 0) == 7),
        ["index_1_eq"] = (x => x.Nums[1] == 2, x => At(x.Nums, 1) == 2),
        ["index_ne"] = (x => x.Nums[1] != 2, x => At(x.Nums, 1) != 2),
        ["index_gt"] = (x => x.Nums[1] > 1, x => At(x.Nums, 1) > 1),
        ["index_lt"] = (x => x.Nums[1] < 3, x => At(x.Nums, 1) < 3),
        ["index_le"] = (x => x.Nums[1] <= 2, x => At(x.Nums, 1) <= 2),
        ["index_mirrored"] = (x => 3 > x.Nums[1], x => 3 > At(x.Nums, 1)),
        ["array_index_eq"] = (x => x.Arr[1] == 2, x => At(x.Arr, 1) == 2),
        ["index_past_every_end_eq"] = (x => x.Nums[99] == 1, _ => false),
        ["index_past_every_end_ne"] = (x => x.Nums[99] != 1, _ => true),
        ["elementat_eq"] = (x => x.Nums.ElementAt(1) == 2, x => At(x.Nums, 1) == 2),
        ["elementatordefault_eq_0"] = (x => x.Nums.ElementAtOrDefault(1) == 0, x => x.Nums.ElementAtOrDefault(1) == 0),
        ["elementatordefault_lt_1"] = (x => x.Nums.ElementAtOrDefault(1) < 1, x => x.Nums.ElementAtOrDefault(1) < 1),
        ["elementatordefault_nullable"] = (x => x.NNums.ElementAtOrDefault(1) == null, x => x.NNums.ElementAtOrDefault(1) == null),
        ["first_eq"] = (x => x.Nums.First() == 7, x => At(x.Nums, 0) == 7),
        ["firstordefault_eq_0"] = (x => x.Nums.FirstOrDefault() == 0, x => x.Nums.FirstOrDefault() == 0),
        ["firstordefault_ne_0"] = (x => x.Nums.FirstOrDefault() != 0, x => x.Nums.FirstOrDefault() != 0),
        ["last_eq"] = (x => x.Nums.Last() == 3, x => LastOf(x.Nums) == 3),
        ["lastordefault_eq_0"] = (x => x.Nums.LastOrDefault() == 0, x => x.Nums.LastOrDefault() == 0),
        ["first_with_predicate"] = (x => x.Nums.First(n => n > 1) == 2, x => At(x.Nums.Where(n => n > 1), 0) == 2),
        ["firstordefault_with_predicate"] = (x => x.Nums.FirstOrDefault(n => n > 1) == 0, x => x.Nums.FirstOrDefault(n => n > 1) == 0),

        // An index against null, another field, or an index
        ["index_nullable_eq_null"] = (x => x.NNums[1] == null, x => At(x.NNums.Select(n => n ?? int.MinValue), 1) is null or int.MinValue),
        ["index_nullable_ne_null"] = (x => x.NNums[1] != null, x => At(x.NNums.Select(n => n ?? int.MinValue), 1) is not (null or int.MinValue)),
        ["index_nullable_lt"] = (x => x.NNums[1] < 5, x => At(x.NNums.Select(n => n ?? int.MaxValue), 1) < 5),
        ["index_string_eq"] = (x => x.Tags[1] == "b", x => RefAt(x.Tags, 1) == "b"),
        ["index_string_ne"] = (x => x.Tags[1] != "b", x => RefAt(x.Tags, 1) != "b"),
        ["index_string_eq_null"] = (x => x.Tags[1] == null, x => RefAt(x.Tags, 1) == null),
        ["index_string_ne_null"] = (x => x.Tags[1] != null, x => RefAt(x.Tags, 1) != null),
        ["index_string_eq_dollar"] = (x => x.Tags[0] == "$Str", x => RefAt(x.Tags, 0) == "$Str"),
        ["index_string_eq_column"] = (x => x.Tags[1] == x.Str, x => RefAt(x.Tags, 1) == x.Str),
        ["index_nullable_string_ne_column"] = (x => x.NTags[1] != x.Str, x => RefAt(x.NTags, 1) != x.Str),
        ["index_eq_column"] = (x => x.Nums[1] == x.Idx, x => At(x.Nums, 1) == x.Idx),
        ["index_lt_column"] = (x => x.Nums[0] < x.Idx, x => At(x.Nums, 0) < x.Idx),
        ["index_lt_index"] = (x => x.Nums[0] < x.Nums[1], x => At(x.Nums, 0) < At(x.Nums, 1)),
        ["index_eq_index"] = (x => x.Nums[0] == x.Arr[0], x => At(x.Nums, 0) == At(x.Arr, 0)),
        ["index_column"] = (x => x.Nums[x.Idx] == 3, x => At(x.Nums, x.Idx) == 3),
        ["index_column_ne"] = (x => x.Nums[x.Idx] != 3, x => At(x.Nums, x.Idx) != 3),
        ["index_captured"] = (x => x.Nums[CapturedIndex] == 2, x => At(x.Nums, 1) == 2),
        ["index_length_minus_one"] = (x => x.Nums[x.Nums.Count - 1] == 3, x => At(x.Nums, x.Nums.Count - 1) == 3),
        ["index_arithmetic"] = (x => x.Nums[0] + 1 == 2, x => At(x.Nums, 0) + 1 == 2),
        ["index_arithmetic_lt"] = (x => x.Nums[0] + x.Idx < 4, x => At(x.Nums, 0) + x.Idx < 4),

        // Element types
        ["index_datetime"] = (x => x.Dates[1] == new DateTime(2021, 6, 15, 12, 30, 0, DateTimeKind.Utc), x => At(x.Dates, 1) == D2),
        ["index_datetime_year"] = (x => x.Dates[0].Year == 2020, x => At(x.Dates, 0)?.Year == 2020),
        ["index_enum"] = (x => x.Colors[0] == Color.Green, x => At(x.Colors, 0) == Color.Green),
        ["index_short"] = (x => x.Shorts[0] == 7, x => At(x.Shorts, 0) == 7),
        ["index_short_out_of_range"] = (x => x.Shorts[0] < CapturedBig, x => At(x.Shorts, 0) < CapturedBig),
        ["index_char"] = (x => x.Chars[0] == 'a', x => At(x.Chars, 0) == 'a'),
        ["index_guid"] = (x => x.Guids[0] == new Guid("11111111-1111-1111-1111-111111111111"), x => At(x.Guids, 0) == G1),
        ["index_double"] = (x => x.Doubles[0] >= 1.5, x => At(x.Doubles, 0) >= 1.5),
        ["index_bool"] = (x => x.Bools[0], x => At(x.Bools, 0) == true),
        ["index_bool_eq_false"] = (x => x.Bools[0] == false, x => At(x.Bools, 0) == false),
        ["index_timespan"] = (x => x.Spans[0] == TimeSpan.FromHours(1), x => At(x.Spans, 0) == TimeSpan.FromHours(1)),
        ["index_string_length"] = (x => x.Tags[1].Length == 1, x => RefAt(x.Tags, 1)?.Length == 1),
        ["index_string_startswith"] = (x => x.Tags[0].StartsWith("a"), x => RefAt(x.Tags, 0)?.StartsWith("a") == true),

        // Quantifiers and counts
        ["any_pred"] = (x => x.Nums.Any(n => n > 7), x => x.Nums.Any(n => n > 7)),
        ["any_pred_eq"] = (x => x.Nums.Any(n => n == 3), x => x.Nums.Any(n => n == 3)),
        ["any_pred_ne"] = (x => x.Nums.Any(n => n != 1), x => x.Nums.Any(n => n != 1)),
        ["any_pred_range"] = (x => x.Nums.Any(n => n > 1 && n < 3), x => x.Nums.Any(n => n > 1 && n < 3)),
        ["any_pred_or"] = (x => x.Nums.Any(n => n < 1 || n > 9), x => x.Nums.Any(n => n < 1 || n > 9)),
        ["any_pred_not"] = (x => x.Nums.Any(n => !(n > 2)), x => x.Nums.Any(n => !(n > 2))),
        ["any_pred_modulo"] = (x => x.Nums.Any(n => n % 5 == 0), x => x.Nums.Any(n => n % 5 == 0)),
        ["any_pred_column"] = (x => x.Nums.Any(n => n == x.Idx), x => x.Nums.Any(n => n == x.Idx)),
        ["any_pred_both_sides"] = (x => x.Nums.Any(n => n + n == x.Idx), x => x.Nums.Any(n => n + n == x.Idx)),
        ["any_pred_nullable_null"] = (x => x.NNums.Any(n => n == null), x => x.NNums.Any(n => n == null)),
        ["any_pred_nullable_not_null"] = (x => x.NNums.Any(n => n != null), x => x.NNums.Any(n => n != null)),
        ["any_pred_nullable_lt"] = (x => x.NNums.Any(n => n < 5), x => x.NNums.Any(n => n < 5)),
        ["any_pred_string"] = (x => x.Tags.Any(t => t == "b"), x => x.Tags.Any(t => t == "b")),
        ["any_pred_string_startswith"] = (x => x.Tags.Any(t => t.StartsWith("c")), x => x.Tags.Any(t => t.StartsWith("c"))),
        ["any_pred_string_length"] = (x => x.Tags.Any(t => t.Length > 1), x => x.Tags.Any(t => t.Length > 1)),
        ["any_pred_local_contains"] = (x => x.Nums.Any(n => new[] { 2, 10 }.Contains(n)), x => x.Nums.Any(n => n is 2 or 10)),
        ["any_pred_date_year"] = (x => x.Dates.Any(d => d.Year == 2021), x => x.Dates.Any(d => d.Year == 2021)),
        ["any_pred_bool"] = (x => x.Bools.Any(b => b), x => x.Bools.Any(b => b)),
        ["any_pred_not_bool"] = (x => x.Bools.Any(b => !b), x => x.Bools.Any(b => !b)),
        ["all_pred"] = (x => x.Nums.All(n => n < 5), x => x.Nums.All(n => n < 5)),
        ["all_pred_ne"] = (x => x.Nums.All(n => n != 3), x => x.Nums.All(n => n != 3)),
        ["all_pred_nullable"] = (x => x.NNums.All(n => n > 0), x => x.NNums.All(n => n > 0)),
        ["count_pred"] = (x => x.Nums.Count(n => n > 7) == 3, x => x.Nums.Count(n => n > 7) == 3),
        ["count_pred_equals"] = (x => x.Nums.Count(n => n.Equals(3)) == 2, x => x.Nums.Count(n => n.Equals(3)) == 2),
        ["count_pred_zero"] = (x => x.Nums.Count(n => n > 7) == 0, x => x.Nums.Count(n => n > 7) == 0),
        ["count_pred_column"] = (x => x.Nums.Count(n => n > x.Idx) > 1, x => x.Nums.Count(n => n > x.Idx) > 1),
        ["longcount_pred"] = (x => x.Nums.LongCount(n => n > 1) == 2L, x => x.Nums.LongCount(n => n > 1) == 2L),
        ["where_count"] = (x => x.Nums.Where(n => n > 1).Count() == 2, x => x.Nums.Where(n => n > 1).Count() == 2),
        ["where_any"] = (x => x.Nums.Where(n => n > 7).Any(), x => x.Nums.Where(n => n > 7).Any()),
        ["where_where_count"] = (x => x.Nums.Where(n => n > 1).Where(n => n < 9).Count() == 2, x => x.Nums.Where(n => n > 1).Where(n => n < 9).Count() == 2),
        ["where_elementat"] = (x => x.Nums.Where(n => n > 1).ElementAt(0) == 2, x => At(x.Nums.Where(n => n > 1), 0) == 2),
        ["where_contains"] = (x => x.Nums.Where(n => n > 1).Contains(3), x => x.Nums.Where(n => n > 1).Contains(3)),
        ["guid_count"] = (x => x.Guids.Count(g => g == new Guid("22222222-2222-2222-2222-222222222222")) == 1, x => x.Guids.Count(g => g == G2) == 1),

        // Paging
        ["skip_contains"] = (x => x.Nums.Skip(1).Contains(3), x => x.Nums.Skip(1).Contains(3)),
        ["skip_count"] = (x => x.Nums.Skip(1).Count() == 2, x => x.Nums.Skip(1).Count() == 2),
        ["skip_negative_count"] = (x => x.Nums.Skip(-1).Count() == 3, x => x.Nums.Skip(-1).Count() == 3),
        ["take_contains"] = (x => x.Nums.Take(2).Contains(1), x => x.Nums.Take(2).Contains(1)),
        ["take_zero_count"] = (x => x.Nums.Take(0).Count() == 0, _ => true),
        ["take_negative_any"] = (x => x.Nums.Take(-1).Any(), _ => false),
        ["skip_take_contains"] = (x => x.Nums.Skip(1).Take(1).Contains(1), x => x.Nums.Skip(1).Take(1).Contains(1)),
        ["take_skip_count"] = (x => x.Nums.Take(2).Skip(1).Count() == 1, x => x.Nums.Take(2).Skip(1).Count() == 1),
        ["skip_any"] = (x => x.Nums.Skip(1).Any(), x => x.Nums.Skip(1).Any()),
        ["skip_first"] = (x => x.Nums.Skip(1).First() == 2, x => At(x.Nums.Skip(1), 0) == 2),
        ["skip_column"] = (x => x.Nums.Skip(x.Idx).Count() == 1, x => x.Nums.Skip(x.Idx).Count() == 1),
        ["take_column"] = (x => x.Nums.Take(x.Idx).Contains(1), x => x.Nums.Take(x.Idx).Contains(1)),
        ["where_skip_take_count"] = (x => x.Nums.Where(n => n > 1).Skip(1).Take(2).Count() == 1, x => x.Nums.Where(n => n > 1).Skip(1).Take(2).Count() == 1),
        ["skip_where_count"] = (x => x.Nums.Skip(1).Where(n => n > 1).Count() == 1, x => x.Nums.Skip(1).Where(n => n > 1).Count() == 1),
        ["skip_contains_null"] = (x => x.NNums.Skip(1).Contains(null), x => x.NNums.Skip(1).Contains(null)),
        ["contains_column"] = (x => x.Nums.Contains(x.Idx), x => x.Nums.Contains(x.Idx)),
        ["contains_null"] = (x => x.NNums.Contains(null), x => x.NNums.Contains(null)),
        ["contains_null_string"] = (x => x.NTags.Contains(null), x => x.NTags.Contains(null)),
        ["distinct_count"] = (x => x.Nums.Distinct().Count() == 2, x => x.Nums.Distinct().Count() == 2),

        // Reductions
        ["max_eq"] = (x => x.Nums.Max() == 3, x => MaxOf(x.Nums) == 3),
        ["max_ne"] = (x => x.Nums.Max() != 3, x => MaxOf(x.Nums) != 3),
        ["max_lt"] = (x => x.Nums.Max() < 5, x => MaxOf(x.Nums) < 5),
        ["min_eq"] = (x => x.Nums.Min() == 1, x => MinOf(x.Nums) == 1),
        ["min_le"] = (x => x.Nums.Min() <= 1, x => MinOf(x.Nums) <= 1),
        ["max_nullable_eq_null"] = (x => x.NNums.Max() == null, x => x.NNums.Max() == null),
        ["min_nullable"] = (x => x.NNums.Min() == 1, x => x.NNums.Min() == 1),
        ["sum_eq_0"] = (x => x.Nums.Sum() == 0, x => x.Nums.Sum() == 0),
        ["sum_gt"] = (x => x.Nums.Sum() > 6, x => x.Nums.Sum() > 6),
        ["sum_nullable"] = (x => x.NNums.Sum() == 0, x => x.NNums.Sum() == 0),
        ["average"] = (x => x.Nums.Average() == 2.0, x => AverageOf(x.Nums) == 2.0),
        ["average_lt"] = (x => x.Nums.Average() < 3, x => AverageOf(x.Nums) < 3),
        ["where_max"] = (x => x.Nums.Where(n => n < 9).Max() == 8, x => MaxOf(x.Nums.Where(n => n < 9)) == 8),
        ["max_datetime"] = (x => x.Dates.Max() == new DateTime(2021, 6, 15, 12, 30, 0, DateTimeKind.Utc), x => x.Dates.Any() && x.Dates.Max() == D2),
        ["max_eq_column"] = (x => x.Nums.Max() == x.Idx, x => MaxOf(x.Nums) == x.Idx),

        // Under an owned reference that may be absent
        ["owned_reference_index"] = (x => x.Home!.Nums[1] == 2, x => x.Home != null && At(x.Home.Nums, 1) == 2),
        ["owned_reference_any_pred"] = (x => x.Home!.Nums.Any(n => n > 2), x => x.Home != null && x.Home.Nums.Any(n => n > 2)),
        ["owned_reference_max"] = (x => x.Home!.Nums.Max() == 3, x => x.Home != null && MaxOf(x.Home.Nums) == 3),

        // An owned collection
        ["owned_index_eq"] = (x => x.Addresses[0].City == "Oslo", x => RefAt(x.Addresses, 0)?.City == "Oslo"),
        ["owned_index_ne"] = (x => x.Addresses[0].City != "Oslo", x => RefAt(x.Addresses, 0)?.City != "Oslo"),
        ["owned_index_eq_null"] = (x => x.Addresses[0].City == null, x => RefAt(x.Addresses, 0)?.City == null),
        ["owned_index_ne_null"] = (x => x.Addresses[1].City != null, x => RefAt(x.Addresses, 1)?.City != null),
        ["owned_index_int_lt"] = (x => x.Addresses[1].Zip < 50, x => RefAt(x.Addresses, 1)?.Zip < 50),
        ["owned_index_nullable_eq_null"] = (x => x.Addresses[0].Floor == null, x => RefAt(x.Addresses, 0)?.Floor == null),
        ["owned_index_column"] = (x => x.Addresses[x.Idx].City == "Oslo", x => RefAt(x.Addresses, x.Idx)?.City == "Oslo"),
        ["owned_index_eq_column"] = (x => x.Addresses[1].City == x.Str, x => RefAt(x.Addresses, 1)?.City == x.Str),
        ["owned_elementat"] = (x => x.Addresses.ElementAt(1).City == "Oslo", x => RefAt(x.Addresses, 1)?.City == "Oslo"),
        ["owned_first"] = (x => x.Addresses.First().City == "Oslo", x => RefAt(x.Addresses, 0)?.City == "Oslo"),
        ["owned_firstordefault"] = (x => x.Addresses.FirstOrDefault()!.City == "Oslo", x => RefAt(x.Addresses, 0)?.City == "Oslo"),
        ["owned_where_count"] = (x => x.Addresses.Where(a => a.City == "Oslo").Count() == 1, x => x.Addresses.Where(a => a.City == "Oslo").Count() == 1),
        ["owned_where_any"] = (x => x.Addresses.Where(a => a.Zip > 10).Any(a => a.City == "Oslo"), x => x.Addresses.Where(a => a.Zip > 10).Any(a => a.City == "Oslo")),
        ["owned_skip_count"] = (x => x.Addresses.Skip(1).Count() == 1, x => x.Addresses.Skip(1).Count() == 1),
        ["owned_where_first"] = (x => x.Addresses.Where(a => a.Zip > 10).First().City == "Oslo", x => RefAt(x.Addresses.Where(a => a.Zip > 10), 0)?.City == "Oslo"),
        ["owned_nested_index"] = (x => x.Addresses[0].Codes[1] == 6, x => RefAt(x.Addresses, 0) is { } a && At(a.Codes, 1) == 6),
        ["owned_any_nested_any"] = (x => x.Addresses.Any(a => a.Codes.Any(c => c > 5)), x => x.Addresses.Any(a => a.Codes.Any(c => c > 5))),
        ["owned_select_max"] = (x => x.Addresses.Max(a => a.Zip) == 20, x => MaxOf(x.Addresses.Select(a => a.Zip)) == 20),
        ["owned_select_sum"] = (x => x.Addresses.Sum(a => a.Zip) == 30, x => x.Addresses.Sum(a => a.Zip) == 30),

        // Sorting. A key is a member stored as itself, or the element.
        ["orderby_elementat"] = (x => x.Nums.OrderBy(n => n).ElementAt(0) == 1, x => At(x.Nums.OrderBy(n => n), 0) == 1),
        ["orderbydescending_elementat"] = (x => x.Nums.OrderByDescending(n => n).ElementAt(0) == 3, x => At(x.Nums.OrderByDescending(n => n), 0) == 3),
        ["orderby_skip_first"] = (x => x.Nums.OrderBy(n => n).Skip(1).First() == 3, x => At(x.Nums.OrderBy(n => n).Skip(1), 0) == 3),
        ["orderby_nulls_first"] = (x => x.NNums.OrderBy(n => n).First() == null, x => !x.NNums.Any() || x.NNums.OrderBy(n => n).First() == null),
        ["orderbydescending_last"] = (x => x.NNums.OrderByDescending(n => n).Last() == null, x => !x.NNums.Any() || x.NNums.OrderByDescending(n => n).Last() == null),
        ["where_orderby_take_contains"] = (x => x.Nums.Where(n => n > 1).OrderBy(n => n).Take(1).Contains(2), x => x.Nums.Where(n => n > 1).OrderBy(n => n).Take(1).Contains(2)),
        ["distinct_orderby_elementat"] = (x => x.Nums.Distinct().OrderBy(n => n).ElementAt(1) == 3, x => At(x.Nums.Distinct().OrderBy(n => n), 1) == 3),
        ["orderby_string"] = (x => x.Tags.OrderByDescending(t => t).First() == "cc", x => RefAt(x.Tags.OrderByDescending(t => t, StringComparer.Ordinal), 0) == "cc"),
        ["owned_orderby_first"] = (x => x.Addresses.OrderByDescending(a => a.Zip).First().City == "Oslo", x => RefAt(x.Addresses.OrderByDescending(a => a.Zip), 0)?.City == "Oslo"),
        ["owned_orderby_thenby"] = (x => x.Addresses.OrderBy(a => a.City).ThenByDescending(a => a.Zip).ElementAt(0).Zip == 15, x => RefAt(x.Addresses.OrderBy(a => a.City, StringComparer.Ordinal).ThenByDescending(a => a.Zip), 0)?.Zip == 15),
        ["orderby_thenby_scalar"] = (x => x.Nums.OrderByDescending(n => n).ThenBy(n => n).First() == 3, x => At(x.Nums.OrderByDescending(n => n), 0) == 3),
        ["owned_orderby_thenby_same_key"] = (x => x.Addresses.OrderBy(a => a.Zip).ThenByDescending(a => a.Zip).First().City == "Oslo", x => RefAt(x.Addresses.OrderBy(a => a.Zip), 0)?.City == "Oslo"),
        ["owned_orderby_thenby_repeated_key"] = (x => x.Addresses.OrderByDescending(a => a.Zip).ThenBy(a => a.City).ThenBy(a => a.Zip).First().City == "Oslo", x => RefAt(x.Addresses.OrderByDescending(a => a.Zip).ThenBy(a => a.City, StringComparer.Ordinal), 0)?.City == "Oslo"),
        ["owned_orderby_missing_key"] = (x => x.Addresses.OrderBy(a => a.City).First().City == null, x => RefAt(x.Addresses.OrderBy(a => a.City, StringComparer.Ordinal), 0)?.City == null),
        ["owned_orderby_select_skip_first"] = (x => x.Addresses.OrderBy(a => a.Zip).Select(a => a.City).Skip(1).First() == "Oslo", x => RefAt(x.Addresses.OrderBy(a => a.Zip).Select(a => a.City), 1) == "Oslo"),

        // Set operators, against another array, a list from the query and a captured list
        ["concat_count"] = (x => x.Nums.Concat(x.Arr).Count() == 5, x => x.Nums.Concat(x.Arr).Count() == 5),
        ["concat_elementat"] = (x => x.Nums.Concat(x.Arr).ElementAt(3) == 1, x => At(x.Nums.Concat(x.Arr), 3) == 1),
        ["concat_inline_last"] = (x => x.Nums.Concat(new[] { 4, 5 }).Skip(1).First() == 5, x => At(x.Nums.Concat(new[] { 4, 5 }), 1) == 5),
        ["concat_captured_contains"] = (x => x.Nums.Take(1).Concat(CapturedInts).Contains(2), x => x.Nums.Take(1).Concat(CapturedInts).Contains(2)),
        ["union_count"] = (x => x.Nums.Union(x.Arr).Count() == 2, x => x.Nums.Union(x.Arr).Count() == 2),
        ["union_inline_count"] = (x => x.Nums.Union(new[] { 1, 4 }).Count() == 3, x => x.Nums.Union(new[] { 1, 4 }).Count() == 3),
        ["union_captured_count"] = (x => x.Nums.Skip(1).Union(CapturedInts).Count() == 2, x => x.Nums.Skip(1).Union(CapturedInts).Count() == 2),
        ["union_null_element"] = (x => x.NNums.Union(new int?[] { null, 1 }).Count() == 2, x => x.NNums.Union(new int?[] { null, 1 }).Count() == 2),
        ["intersect_count"] = (x => x.Nums.Intersect(x.Arr).Count() == 2, x => x.Nums.Intersect(x.Arr).Count() == 2),
        ["intersect_inline_any"] = (x => x.Nums.Intersect(new[] { 2, 8 }).Any(), x => x.Nums.Intersect(new[] { 2, 8 }).Any()),
        ["except_count"] = (x => x.Nums.Except(new[] { 1 }).Count() == 1, x => x.Nums.Except(new[] { 1 }).Count() == 1),
        ["except_captured_any"] = (x => x.Nums.Except(CapturedInts).Any(), x => x.Nums.Except(CapturedInts).Any()),
        ["union_string_dollar"] = (x => x.Tags.Union(new[] { "$Str", "a" }).Count() == 2, x => x.Tags.Union(new[] { "$Str", "a" }).Count() == 2),
        ["union_captured_dollar"] = (x => x.Tags.Union(CapturedDollars).Count() == 2, x => x.Tags.Union(CapturedDollars).Count() == 2),
        ["concat_captured_dollar_element"] = (x => x.Tags.Concat(new[] { CapturedDollar }).Contains("$Str"), x => true),
        ["append_captured_dollar"] = (x => x.Tags.Append(CapturedDollar).Contains("$Str"), x => true),
        ["intersect_guid"] = (x => x.Guids.Intersect(CapturedGuids).Any(), x => x.Guids.Intersect(CapturedGuids).Any()),
        ["intersect_enum"] = (x => x.Colors.Intersect(new[] { Color.Green }).Any(), x => x.Colors.Intersect(new[] { Color.Green }).Any()),
        ["intersect_timespan"] = (x => x.Spans.Intersect(CapturedSpans).Any(), x => x.Spans.Intersect(CapturedSpans).Any()),
        ["intersect_short"] = (x => x.Shorts.Intersect(CapturedShorts).Any(), x => x.Shorts.Intersect(CapturedShorts).Any()),
        ["concat_owned_select"] = (x => x.Nums.Concat(x.Addresses.Select(a => a.Zip)).Max() == 20, x => MaxOf(x.Nums.Concat(x.Addresses.Select(a => a.Zip))) == 20),
        ["owned_concat_count"] = (x => x.Addresses.Where(a => a.Zip > 5).Concat(x.Addresses.Where(a => a.City == "Oslo")).Count() == 2, x => x.Addresses.Where(a => a.Zip > 5).Concat(x.Addresses.Where(a => a.City == "Oslo")).Count() == 2),
        ["owned_concat_any"] = (x => x.Addresses.Skip(1).Concat(x.Addresses.Take(1)).Any(a => a.City == "Rome"), x => x.Addresses.Skip(1).Concat(x.Addresses.Take(1)).Any(a => a.City == "Rome")),
        ["owned_distinct_count"] = (x => x.Addresses.Distinct().Count() == 3, x => x.Addresses.Select(a => (a.City, a.Zip)).Distinct().Count() == 3),
        ["owned_distinct_count_pred"] = (x => x.Addresses.Distinct().Count(a => a.City == "Rome") == 1, x => x.Addresses.Select(a => (a.City, a.Zip)).Distinct().Count(a => a.City == "Rome") == 1),
        ["owned_select_array_distinct"] = (x => x.Addresses.Select(a => a.Codes).Distinct().Count() == 2, x => x.Addresses.Select(a => string.Join(",", a.Codes)).Distinct().Count() == 2),

        // An array compared with a list: the same elements in the same order
        ["equals_inline"] = (x => x.Nums == new List<int> { 1, 2, 3 }, x => x.Nums.SequenceEqual([1, 2, 3])),
        ["equals_captured_elements"] = (x => x.Arr == new[] { CapturedIndex, 3 }, x => x.Arr.SequenceEqual([1, 3])),
        ["not_equals_captured_elements"] = (x => x.Arr != new[] { CapturedIndex, 3 }, x => !x.Arr.SequenceEqual([1, 3])),
        ["equals_captured_strings"] = (x => x.Tags == new[] { CapturedDollar, "$b" }, x => x.Tags.SequenceEqual(["$Str", "$b"])),
        ["where_equals_inline"] = (x => x.Nums.Where(n => n != 2) == new[] { 1, 3 }, x => x.Nums.Where(n => n != 2).SequenceEqual([1, 3])),
        ["where_not_equals_inline"] = (x => x.Nums.Where(n => n != 2) != new[] { 1, 3 }, x => !x.Nums.Where(n => n != 2).SequenceEqual([1, 3])),
        ["equals_mirrored"] = (x => new[] { 2, 3 } == x.Nums.Skip(1), x => x.Nums.Skip(1).SequenceEqual([2, 3])),
        ["concat_equals_captured"] = (x => x.Nums.Take(1).Concat(CapturedInts) == new[] { 1, 2, 3 }, x => x.Nums.Take(1).Concat(CapturedInts).SequenceEqual([1, 2, 3])),
        ["skip_equals_array"] = (x => x.Nums.Skip(0) == x.Arr, x => x.Nums.SequenceEqual(x.Arr)),
        ["orderby_equals_inline"] = (x => x.Nums.OrderBy(n => n).Take(9) == new[] { 1, 3, 3 }, x => x.Nums.OrderBy(n => n).SequenceEqual([1, 3, 3])),
        ["where_equals_dollar"] = (x => x.Tags.Where(t => t != "$b") == new[] { "$Str" }, x => x.Tags.Where(t => t != "$b").SequenceEqual(["$Str"])),

        ["where_equals_captured_dollar"] = (x => x.Tags.Where(t => t != "$b") == new[] { CapturedDollar }, x => x.Tags.Where(t => t != "$b").SequenceEqual(["$Str"])),
        ["where_sequenceequal_captured_dollars"] = (x => x.Tags.Where(t => t != "$b").SequenceEqual(CapturedDollars), x => x.Tags.Where(t => t != "$b").SequenceEqual(CapturedDollars)),
        ["sequenceequal_inline"] = (x => x.Nums.SequenceEqual(new[] { 1, 2, 3 }), x => x.Nums.SequenceEqual([1, 2, 3])),
        ["sequenceequal_array"] = (x => x.Nums.SequenceEqual(x.Arr), x => x.Nums.SequenceEqual(x.Arr)),
        ["sequenceequal_array_inline"] = (x => x.Arr.SequenceEqual(new[] { 1, 3 }), x => x.Arr.SequenceEqual([1, 3])),
        ["sequenceequal_empty"] = (x => x.Nums.SequenceEqual(new List<int>()), x => x.Nums.Count == 0),
        ["skip_equals_null"] = (x => x.Nums.Skip(1) == null, x => false),

        // Adding elements, and counting from the end
        ["append_count"] = (x => x.Nums.Append(9).Count() == 4, x => x.Nums.Append(9).Count() == 4),
        ["append_column"] = (x => x.Nums.Append(x.Idx).Contains(2), x => x.Nums.Append(x.Idx).Contains(2)),
        ["prepend_elementat"] = (x => x.Nums.Prepend(9).ElementAt(1) == 1, x => At(x.Nums.Prepend(9), 1) == 1),
        ["append_dollar"] = (x => x.Tags.Append("$Str").Contains("$Str"), x => true),
        ["concat_inline_column"] = (x => x.Nums.Concat(new[] { x.Idx, 100 }).Contains(2), x => x.Nums.Concat(new[] { x.Idx, 100 }).Contains(2)),
        ["concat_inline_missing_column"] = (x => x.NNums.Concat(new[] { x.NIdx }).Count(n => n == null) == 1, x => x.NNums.Concat([x.NIdx]).Count(n => n == null) == 1),
        ["reverse_elementat"] = (x => x.Nums.AsEnumerable().Reverse().ElementAt(1) == 2, x => At(x.Nums.AsEnumerable().Reverse(), 1) == 2),
        ["takelast_contains"] = (x => x.Nums.TakeLast(2).Contains(1), x => x.Nums.TakeLast(2).Contains(1)),
        ["takelast_first"] = (x => x.Nums.TakeLast(2).First() == 2, x => At(x.Nums.TakeLast(2), 0) == 2),
        ["takelast_none"] = (x => x.Nums.TakeLast(0).Any(), x => false),
        ["skiplast_contains"] = (x => x.Nums.SkipLast(1).Contains(3), x => x.Nums.SkipLast(1).Contains(3)),
        ["skiplast_all"] = (x => x.Nums.SkipLast(9).Any(), x => false),

        // An owned value in a composed collection: every stored member is compared
        ["owned_where_contains"] = (x => x.Addresses.Where(a => a.Zip > 5).Contains(CapturedAddress), x => x.Addresses.Any(a => a is { City: "Rome", Zip: 10, Floor: null } && a.Codes.SequenceEqual([6]))),

        // Bitwise operators and HasFlag
        ["bits_index_eq"] = (x => (x.Nums[1] & 2) == 2, x => (At(x.Nums, 1) & 2) == 2),
        ["bits_index_eq_0"] = (x => (x.Nums[1] & 1) == 0, x => (At(x.Nums, 1) & 1) == 0),
        ["bits_index_ne_0"] = (x => (x.Nums[1] & 1) != 0, x => (At(x.Nums, 1) & 1) != 0),
        ["bits_index_short"] = (x => (x.Shorts[0] & 1) == 1, x => (At(x.Shorts, 0) & 1) == 1),
        ["bits_any"] = (x => x.Nums.Any(n => (n & 1) == 1), x => x.Nums.Any(n => (n & 1) == 1)),
        ["bits_any_nullable"] = (x => x.NNums.Any(n => (n & 1) == 0), x => x.NNums.Any(n => (n & 1) == 0)),
        ["bits_all"] = (x => x.Nums.All(n => (n & 1) == 1), x => x.Nums.All(n => (n & 1) == 1)),
        ["bits_count_or"] = (x => x.Nums.Count(n => (n | 1) == 3) == 1, x => x.Nums.Count(n => (n | 1) == 3) == 1),
        ["bits_where_not"] = (x => x.Nums.Where(n => ~n < -2).Count() == 2, x => x.Nums.Where(n => ~n < -2).Count() == 2),
        ["bits_owned_any"] = (x => x.Addresses.Any(a => (a.Zip & 4) == 4), x => x.Addresses.Any(a => (a.Zip & 4) == 4)),
        ["bits_owned_item"] = (x => (x.Addresses[0].Zip & 2) == 2, x => (RefAt(x.Addresses, 0)?.Zip & 2) == 2),
        ["bits_owned_nullable"] = (x => (x.Addresses[0].Floor & 1) == 1, x => (RefAt(x.Addresses, 0)?.Floor & 1) == 1),
        ["flag_index"] = (x => x.Colors[0].HasFlag(Color.Green), x => At(x.Colors, 0)?.HasFlag(Color.Green) == true),
        ["flag_index_past_end"] = (x => x.Colors[9].HasFlag(Color.Red), x => false),
        ["flag_any"] = (x => x.Colors.Any(c => c.HasFlag(Color.Green)), x => x.Colors.Any(c => c.HasFlag(Color.Green))),
        ["flag_all"] = (x => x.Colors.All(c => c.HasFlag(Color.Blue)), x => x.Colors.All(c => c.HasFlag(Color.Blue))),
        ["flag_of_item"] = (x => x.Colors.Any(c => c.HasFlag(x.Colors[0])), x => x.Colors.Any(c => c.HasFlag(x.Colors[0]))),

        // Combined
        ["guarded_index"] = (x => x.Nums.Count > 1 && x.Nums[1] == 2, x => x.Nums.Count > 1 && x.Nums[1] == 2),
        ["or_index"] = (x => x.Nums[0] == 7 || x.Tags[0] == "a", x => At(x.Nums, 0) == 7 || RefAt(x.Tags, 0) == "a"),
        ["conditional_index"] = (x => (x.Nums.Count > 1 ? x.Nums[1] : -1) == -1, x => (x.Nums.Count > 1 ? x.Nums[1] : -1) == -1)
    };

    public static TheoryData<string> PredicateNames => [.. Predicates.Keys];

    [Theory]
    [MemberData(nameof(PredicateNames))]
    public void Filter_matches_in_memory(string name)
    {
        if (!database.TestServer.SupportsSortArray && name.Contains("orderby"))
        {
            return;
        }

        var (query, oracle) = Predicates[name];
        var (collection, rows) = Seed();
        using var db = Create(collection);
        Assert.Equal(8, rows.Count);

        Assert.Equal(
            rows.Where(oracle).Select(x => x.Name),
            db.Entities.Where(query).OrderBy(x => x.Name).Select(x => x.Name).ToList());

        var negated = Expression.Lambda<Func<Row, bool>>(Expression.Not(query.Body), query.Parameters);
        Assert.Equal(
            rows.Where(x => !oracle(x)).Select(x => x.Name),
            db.Entities.Where(negated).OrderBy(x => x.Name).Select(x => x.Name).ToList());
    }

    [Fact]
    public void Parameters_are_read_on_every_execution()
    {
        var (collection, rows) = Seed();
        using var db = Create(collection);

        void Twice(Func<int, Expression<Func<Row, bool>>> query, Func<int, Func<Row, bool>> oracle, int first, int second)
            => NativeModeAssert.TwiceWithDifferentValues(
                v => db.Entities.Where(query((int)v!)).OrderBy(x => x.Name).Select(x => x.Name).ToList(),
                first, rows.Where(oracle(first)).Select(x => x.Name).ToList(),
                second, rows.Where(oracle(second)).Select(x => x.Name).ToList());

        Twice(p => x => x.Nums[p] == 1, p => x => At(x.Nums, p) == 1, 0, 1);
        // C# throws for a negative index; $arrayElemAt would count from the end.
        Twice(p => x => x.Nums[p] == 3, p => x => At(x.Nums, p) == 3, 2, -1);
        Twice(p => x => x.Nums[1] == p, p => x => At(x.Nums, 1) == p, 2, 8);
        Twice(p => x => x.Nums[1] < p, p => x => At(x.Nums, 1) < p, 2, 8);
        Twice(p => x => x.Nums.Any(n => n > p), p => x => x.Nums.Any(n => n > p), 2, 8);
        Twice(p => x => (x.Nums[1] & p) == p, p => x => (At(x.Nums, 1) & p) == p, 2, 1);
        Twice(p => x => x.Nums.Any(n => (n & p) == 0), p => x => x.Nums.Any(n => (n & p) == 0), 1, 2);
        Twice(p => x => x.Addresses.Any(a => (a.Zip & p) == p), p => x => x.Addresses.Any(a => (a.Zip & p) == p), 4, 2);
        Twice(p => x => x.Colors.Any(c => c.HasFlag((Color)p)), p => x => x.Colors.Any(c => c.HasFlag((Color)p)), 1, 2);
        Twice(p => x => x.Nums.All(n => n < p), p => x => x.Nums.All(n => n < p), 2, 8);
        Twice(p => x => x.Nums.Count(n => n > p) == 1, p => x => x.Nums.Count(n => n > p) == 1, 2, 9);
        Twice(p => x => x.Nums.Skip(p).Contains(3), p => x => x.Nums.Skip(p).Contains(3), -1, 1);
        Twice(p => x => x.Nums.Take(p).Contains(1), p => x => x.Nums.Take(p).Contains(1), 2, 0);
        Twice(p => x => x.Nums.Take(p).Any(), p => x => x.Nums.Take(p).Any(), 1, -3);
        Twice(p => x => x.Nums.Skip(1).Contains(p), p => x => x.Nums.Skip(1).Contains(p), 3, 1);
        Twice(p => x => x.Nums.Max() == p, p => x => MaxOf(x.Nums) == p, 3, 10);
        Twice(p => x => x.Nums.TakeLast(p).Contains(1), p => x => x.Nums.TakeLast(p).Contains(1), 2, 3);
        Twice(p => x => x.Arr == new[] { p, 3 }, p => x => x.Arr.SequenceEqual([p, 3]), 1, 2);
        Twice(p => x => !(x.Arr == new[] { p, 3 }), p => x => !x.Arr.SequenceEqual([p, 3]), 1, 2);
        Twice(p => x => x.Nums.Union(new[] { p, 100 }).Count() == 3, p => x => x.Nums.Union(new[] { p, 100 }).Count() == 3, 1, 5);
        Twice(p => x => x.Addresses.Any(a => a.Codes == new List<int> { p }), p => x => x.Addresses.Any(a => a.Codes.SequenceEqual([p])), 6, 5);
        Twice(p => x => x.Addresses[p].City == "Oslo", p => x => RefAt(x.Addresses, p)?.City == "Oslo", 0, 1);
    }

    // A set operator reads a null list as an empty one, as Contains does; no array equals it. The list is a new one each time.
    [Fact]
    public void A_list_parameter_is_read_on_every_execution_and_may_be_null()
    {
        var (collection, rows) = Seed();
        using var db = Create(collection);

        void Twice(Func<List<int>?, Expression<Func<Row, bool>>> query, Func<List<int>?, Func<Row, bool>> oracle, List<int> first, List<int>? second)
            => NativeModeAssert.TwiceWithDifferentValues(
                v => db.Entities.Where(query((List<int>?)v)).OrderBy(x => x.Name).Select(x => x.Name).ToList(),
                first, rows.Where(oracle(first)).Select(x => x.Name).ToList(),
                second, rows.Where(oracle(second)).Select(x => x.Name).ToList());

        foreach (var second in new List<int>?[] { [1, 3], [], null })
        {
            Twice(p => x => x.Nums.Concat(p!).Count() == 3, p => x => x.Nums.Concat(p ?? []).Count() == 3, [4, 5], second);
            Twice(p => x => x.Nums.Union(p!).Count() == 3, p => x => x.Nums.Union(p ?? []).Count() == 3, [4, 5], second);
            Twice(p => x => x.Nums.Intersect(p!).Any(), p => x => x.Nums.Intersect(p ?? []).Any(), [2], second);
            Twice(p => x => x.Nums.Except(p!).Any(), p => x => x.Nums.Except(p ?? []).Any(), [7, 8, 9, 10], second);
            Twice(p => x => x.Nums.Skip(1) == p, p => x => p != null && x.Nums.Skip(1).SequenceEqual(p), [2, 3], second);
            Twice(p => x => x.Nums.Skip(1) != p, p => x => p == null || !x.Nums.Skip(1).SequenceEqual(p), [2, 3], second);
            Twice(p => x => x.Nums.SequenceEqual(p!), p => x => p != null && x.Nums.SequenceEqual(p), [1, 2, 3], second);
        }
    }

    [Fact]
    public void A_nullable_parameter_compared_with_an_element_may_be_null()
    {
        var (collection, rows) = Seed();
        using var db = Create(collection);

        NativeModeAssert.TwiceWithDifferentValues(
            v =>
            {
                var p = (string?)v;
                return db.Entities.Where(x => x.Tags[1] == p).OrderBy(x => x.Name).Select(x => x.Name).ToList();
            },
            "b", rows.Where(x => RefAt(x.Tags, 1) == "b").Select(x => x.Name).ToList(),
            null, rows.Where(x => RefAt(x.Tags, 1) == null).Select(x => x.Name).ToList());

        NativeModeAssert.TwiceWithDifferentValues(
            v =>
            {
                var p = (string?)v;
                return db.Entities.Where(x => x.NTags.Any(t => t == p)).OrderBy(x => x.Name).Select(x => x.Name).ToList();
            },
            "b", rows.Where(x => x.NTags.Any(t => t == "b")).Select(x => x.Name).ToList(),
            null, rows.Where(x => x.NTags.Any(t => t == null)).Select(x => x.Name).ToList());
    }


    private static Action<IQueryable<Row>, List<Row>> Projects<T>(Expression<Func<Row, T>> query, Func<Row, T> oracle)
        => (entities, rows) => Assert.Equal(rows.Select(oracle), entities.OrderBy(x => x.Name).Select(query).ToList());

    // An array value as (part of) a projection.
    private static readonly Dictionary<string, Action<IQueryable<Row>, List<Row>>> Projections = new()
    {
        ["index_string"] = Projects(x => x.Tags[1], x => RefAt(x.Tags, 1)!),
        ["index_nullable"] = Projects(x => x.NNums[1], x => At(x.NNums.Select(n => n ?? int.MinValue), 1) is { } n and > int.MinValue ? n : null),
        ["index_as_nullable"] = Projects(x => (int?)x.Nums[1], x => At(x.Nums, 1)),
        ["index_anonymous"] = Projects(x => new { x.Name, Tag = x.Tags[0], Num = (int?)x.Nums[0] }, x => new { x.Name, Tag = RefAt(x.Tags, 0)!, Num = At(x.Nums, 0) }),
        ["index_guarded"] = Projects(x => new { Num = x.Nums.Count > 1 ? x.Nums[1] : -1 }, x => new { Num = At(x.Nums, 1) ?? -1 }),
        ["index_column"] = Projects(x => x.Tags[x.Idx], x => RefAt(x.Tags, x.Idx)!),
        ["elementatordefault"] = Projects(x => x.Nums.ElementAtOrDefault(1), x => x.Nums.ElementAtOrDefault(1)),
        ["firstordefault"] = Projects(x => x.Nums.FirstOrDefault(), x => x.Nums.FirstOrDefault()),
        ["firstordefault_date"] = Projects(x => x.Dates.FirstOrDefault(), x => x.Dates.FirstOrDefault()),
        ["firstordefault_guid"] = Projects(x => x.Guids.FirstOrDefault(), x => x.Guids.FirstOrDefault()),
        ["firstordefault_enum"] = Projects(x => x.Colors.FirstOrDefault(), x => x.Colors.FirstOrDefault()),
        ["firstordefault_timespan"] = Projects(x => x.Spans.FirstOrDefault(), x => x.Spans.FirstOrDefault()),
        ["firstordefault_bool"] = Projects(x => x.Bools.FirstOrDefault(), x => x.Bools.FirstOrDefault()),
        ["lastordefault_string"] = Projects(x => x.Tags.LastOrDefault(), x => x.Tags.LastOrDefault()),
        ["count_pred"] = Projects(x => x.Nums.Count(n => n > 1), x => x.Nums.Count(n => n > 1)),
        ["skip_count"] = Projects(x => x.Nums.Skip(1).Count(), x => x.Nums.Skip(1).Count()),
        ["bits"] = Projects(x => (int?)(x.Nums[1] & 3), x => At(x.Nums, 1) & 3),
        ["bits_any"] = Projects(x => x.Nums.Any(n => (n & 1) == 1), x => x.Nums.Any(n => (n & 1) == 1)),
        ["flag_index"] = Projects(x => x.Colors[0].HasFlag(Color.Green), x => At(x.Colors, 0)?.HasFlag(Color.Green) == true),
        ["flag_where"] = Projects(x => x.Colors.Count(c => c.HasFlag(Color.Green)), x => x.Colors.Count(c => c.HasFlag(Color.Green))),
        ["sum"] = Projects(x => x.Nums.Sum(), x => x.Nums.Sum()),
        ["max_nullable"] = Projects(x => x.NNums.Max(), x => x.NNums.Max()),
        ["max_as_nullable"] = Projects(x => (int?)x.Nums.Max(), x => MaxOf(x.Nums)),
        ["contains"] = Projects(x => x.Nums.Contains(3), x => x.Nums.Contains(3)),
        ["any_pred"] = Projects(x => x.Nums.Any(n => n > 7), x => x.Nums.Any(n => n > 7)),
        ["all_pred"] = Projects(x => x.Nums.All(n => n < 5), x => x.Nums.All(n => n < 5)),
        ["index_compared"] = Projects(x => x.Nums[1] == 2, x => At(x.Nums, 1) == 2),
        ["index_compared_lt"] = Projects(x => x.Nums[1] < 3, x => At(x.Nums, 1) < 3),
        ["owned_index_member"] = Projects(x => x.Addresses[0].City, x => RefAt(x.Addresses, 0)?.City),
        ["owned_index_nullable_member"] = Projects(x => x.Addresses[1].Floor, x => RefAt(x.Addresses, 1)?.Floor),
        ["owned_index_member_anonymous"] = Projects(x => new { x.Name, x.Addresses[0].City }, x => new { x.Name, RefAt(x.Addresses, 0)?.City }),
        ["owned_firstordefault_member"] = Projects(x => x.Addresses.FirstOrDefault()!.City, x => x.Addresses.FirstOrDefault()?.City),
        ["owned_firstordefault_wrapped"] = Projects(
            x => new { x.Name, x.Addresses.FirstOrDefault()!.City }, x => new { x.Name, x.Addresses.FirstOrDefault()?.City }),
        ["owned_select_firstordefault"] = Projects(
            x => x.Addresses.Select(a => a.Zip).FirstOrDefault(), x => x.Addresses.Select(a => a.Zip).FirstOrDefault()),
        ["owned_where_count"] = Projects(x => x.Addresses.Where(a => a.City == "Oslo").Count(), x => x.Addresses.Count(a => a.City == "Oslo")),
        ["order_by_index"] = (entities, rows) => Assert.Equal(
            rows.OrderBy(x => At(x.Nums, 0)).ThenBy(x => x.Name, StringComparer.Ordinal).Select(x => x.Name),
            entities.OrderBy(x => x.Nums[0]).ThenBy(x => x.Name).Select(x => x.Name).ToList()),
        ["order_by_count"] = (entities, rows) => Assert.Equal(
            rows.OrderByDescending(x => x.Nums.Count(n => n > 1)).ThenBy(x => x.Name, StringComparer.Ordinal).Select(x => x.Name),
            entities.OrderByDescending(x => x.Nums.Count(n => n > 1)).ThenBy(x => x.Name).Select(x => x.Name).ToList()),
        ["group_by_index"] = (entities, rows) => Assert.Equal(
            rows.GroupBy(x => RefAt(x.Tags, 0)).Select(g => (g.Key, g.Count())).OrderBy(g => g.Key, StringComparer.Ordinal),
            entities.GroupBy(x => x.Tags[0]).Select(g => new { g.Key, Count = g.Count() }).ToList()
                .Select(g => ((string?)g.Key, g.Count)).OrderBy(g => g.Item1, StringComparer.Ordinal)),
        ["sum_of_sums"] = (entities, rows) => Assert.Equal(rows.Sum(x => x.Nums.Sum()), entities.Sum(x => x.Nums.Sum())),
        ["slice"] = Projects(x => x.Nums.Skip(1).ToList(), x => x.Nums.Skip(1).ToList()),
        ["slice_array"] = Projects(x => x.Nums.Take(2).ToArray(), x => x.Nums.Take(2).ToArray()),
        ["where_list"] = Projects(x => x.Nums.Where(n => n > 1).ToList(), x => x.Nums.Where(n => n > 1).ToList()),
        ["distinct_list"] = (entities, rows) => Assert.Equal(
            rows.Select(x => string.Join(",", x.Nums.Distinct().Order())),
            entities.OrderBy(x => x.Name).Select(x => x.Nums.Distinct().ToList()).ToList().Select(x => string.Join(",", x.Order()))),
        ["where_list_anonymous"] = (entities, rows) => Assert.Equal(
            rows.Select(x => x.Name + string.Join(",", x.Tags.Where(t => t != "b"))),
            entities.OrderBy(x => x.Name).Select(x => new { x.Name, Tags = x.Tags.Where(t => t != "b").ToList() }).ToList()
                .Select(x => x.Name + string.Join(",", x.Tags))),
        ["orderby_list"] = Projects(x => x.Nums.OrderByDescending(n => n).ToList(), x => x.Nums.OrderByDescending(n => n).ToList()),
        ["orderby_firstordefault"] = Projects(
            x => x.Nums.OrderByDescending(n => n).FirstOrDefault(), x => x.Nums.OrderByDescending(n => n).FirstOrDefault()),
        ["owned_orderby_select_firstordefault"] = Projects(
            x => x.Addresses.OrderByDescending(a => a.Zip).Select(a => a.City).FirstOrDefault(),
            x => x.Addresses.OrderByDescending(a => a.Zip).Select(a => a.City).FirstOrDefault()),
        ["concat_list"] = Projects(x => x.Nums.Concat(x.Arr).ToList(), x => x.Nums.Concat(x.Arr).ToList()),
        ["concat_captured_array"] = Projects(x => x.Nums.Concat(CapturedInts).ToArray(), x => x.Nums.Concat(CapturedInts).ToArray()),
        ["reverse_list"] = Projects(x => x.Nums.AsEnumerable().Reverse().ToList(), x => x.Nums.AsEnumerable().Reverse().ToList()),
        ["except_list"] = (entities, rows) => Assert.Equal(
            rows.Select(x => string.Join(",", x.Nums.Except(CapturedInts).Order())),
            entities.OrderBy(x => x.Name).Select(x => x.Nums.Except(CapturedInts).ToList()).ToList().Select(x => string.Join(",", x.Order()))),
        ["sequenceequal"] = Projects(x => x.Nums.SequenceEqual(x.Arr), x => x.Nums.SequenceEqual(x.Arr)),
        ["not_equals_inline"] = Projects(x => x.Nums.Skip(1) != new[] { 2, 3 }, x => !x.Nums.Skip(1).SequenceEqual([2, 3])),
        ["set_operators_anonymous"] = (entities, rows) => Assert.Equal(
            rows.Select(x => (x.Name, string.Join(",", x.Nums.Concat(x.Arr)), x.Nums.Union(x.Arr).Count(), x.Nums.SequenceEqual(x.Arr))),
            entities.OrderBy(x => x.Name)
                .Select(x => new { x.Name, All = x.Nums.Concat(x.Arr).ToList(), Count = x.Nums.Union(x.Arr).Count(), Same = x.Nums.SequenceEqual(x.Arr) })
                .ToList().Select(x => (x.Name, string.Join(",", x.All), x.Count, x.Same))),
        ["orderby_sorted_item"] = (entities, rows) => Assert.Equal(
            rows.OrderBy(x => At(x.Nums.OrderByDescending(n => n), 0)).ThenBy(x => x.Name, StringComparer.Ordinal).Select(x => x.Name),
            entities.OrderBy(x => x.Nums.OrderByDescending(n => n).First()).ThenBy(x => x.Name).Select(x => x.Name).ToList()),
        // No ToList(): the value is read back as a sequence.
        ["where_sequence"] = Projects(x => x.Nums.Where(n => n > 1), x => x.Nums.Where(n => n > 1)),
        ["owned_member_sequence_anonymous"] = (entities, rows) => Assert.Equal(
            rows.Select(x => x.Name + string.Join(",", x.Addresses.Select(a => a.City))),
            entities.OrderBy(x => x.Name).Select(x => new { x.Name, Cities = x.Addresses.Select(a => a.City) }).ToList()
                .Select(x => x.Name + string.Join(",", x.Cities)))
    };

    public static TheoryData<string> ProjectionNames => new(Projections.Keys);

    [Theory]
    [MemberData(nameof(ProjectionNames))]
    public void Projection_matches_in_memory(string name)
    {
        if (!database.TestServer.SupportsSortArray && name.Contains("orderby"))
        {
            return;
        }

        var (collection, rows) = Seed();
        using var db = Create(collection);
        Projections[name](db.Entities, rows);
    }

    [Fact]
    public void Projecting_an_item_that_is_not_there_as_a_non_nullable_value_throws()
    {
        var (collection, rows) = Seed();
        using var db = Create(collection);

        Assert.Equal(
            rows.Where(x => x.Nums.Count > 1).Select(x => x.Nums[1]),
            db.Entities.Where(x => x.Nums.Count > 1).OrderBy(x => x.Name).Select(x => x.Nums[1]).ToList());
        Assert.Equal(
            rows.Where(x => x.Nums.Count > 0).Select(x => x.Nums.Max()),
            db.Entities.Where(x => x.Nums.Count > 0).OrderBy(x => x.Name).Select(x => x.Nums.Max()).ToList());

        Assert.Throws<InvalidOperationException>(() => db.Entities.Select(x => x.Nums[1]).ToList());
        Assert.Throws<InvalidOperationException>(() => db.Entities.Select(x => new { x.Name, First = x.Nums.First() }).ToList());
        Assert.Throws<InvalidOperationException>(() => db.Entities.Select(x => x.Nums.Max()).ToList());
        Assert.Throws<InvalidOperationException>(() => db.Entities.Select(x => x.Addresses[1].Zip).ToList());
        Assert.Throws<InvalidOperationException>(() => db.Entities.Select(x => x.Addresses.FirstOrDefault()!.Zip).ToList());
        Assert.Throws<InvalidOperationException>(() => db.Entities.Select(x => new { x.Name, x.Addresses.FirstOrDefault()!.Zip }).ToList());
    }

    public class BlobRow
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public List<byte[]> Blobs { get; set; } = [];
    }

    // The server compares binary values by content, as EF does.
    [Fact]
    public void Byte_array_elements_compare_by_content()
    {
        var collection = database.NewCollection<BlobRow>(TemporaryDatabaseFixtureBase.CreateCollectionName("Blobs"));
        collection.Seed(
        [
            new BlobRow { Name = "a", Blobs = [[1, 2, 3], [4, 5], [1, 2, 3]] },
            new BlobRow { Name = "b", Blobs = [[4, 5]] },
            new BlobRow { Name = "c" }
        ]);
        using var db = SingleEntityDbContext.Create(
            collection, optionsBuilderAction: b => new MongoDbContextOptionsBuilder(b).UseQueryProvider(MongoQueryProvider.NativeOnly));
        var value = new byte[] { 1, 2, 3 };

        List<string> Names(Expression<Func<BlobRow, bool>> predicate)
            => db.Entities.Where(predicate).OrderBy(x => x.Name).Select(x => x.Name).ToList();

        Assert.Equal(["a"], Names(x => x.Blobs[0] == value));
        Assert.Equal(["a"], Names(x => x.Blobs.Contains(value)));
        Assert.Equal(["a"], Names(x => x.Blobs.Any(b => b == value)));
        Assert.Equal(["a"], Names(x => x.Blobs.Count(b => b == value) == 2));
        Assert.Equal(["a"], Names(x => x.Blobs.Count(b => b.Equals(value)) == 2));
    }

    // The array is read from a joined or unwound document, at a path under that document's own.
    [Fact]
    public void Array_operators_work_on_joined_and_unwound_documents()
    {
        var (collection, rows) = Seed();
        using var db = Create(collection);

        void Same(IEnumerable<string> expected, IEnumerable<string> actual)
        {
            var expectedNames = expected.Order(StringComparer.Ordinal).ToList();
            Assert.NotEmpty(expectedNames);
            Assert.Equal(expectedNames, actual.ToList().Order(StringComparer.Ordinal));
        }

        Same(
            rows.Join(rows, o => o.Name, i => i.Name, (o, i) => new { o, i }).Where(x => At(x.i.Nums, 1) == 2).Select(x => x.o.Name),
            db.Entities.Join(db.Entities, o => o.Name, i => i.Name, (o, i) => new { o, i }).Where(x => x.i.Nums[1] == 2).Select(x => x.o.Name));
        Same(
            rows.Join(rows, o => o.Name, i => i.Name, (o, i) => new { o, i }).Where(x => x.i.Nums.Any(n => n > 2)).Select(x => x.o.Name),
            db.Entities.Join(db.Entities, o => o.Name, i => i.Name, (o, i) => new { o, i }).Where(x => x.i.Nums.Any(n => n > 2)).Select(x => x.o.Name));
        Same(
            rows.Join(rows, o => o.Name, i => i.Name, (o, i) => new { o, i }).Where(x => x.i.Nums.Skip(1).Count() == 2).Select(x => x.o.Name),
            db.Entities.Join(db.Entities, o => o.Name, i => i.Name, (o, i) => new { o, i }).Where(x => x.i.Nums.Skip(1).Count() == 2).Select(x => x.o.Name));
        if (database.TestServer.SupportsSortArray)
        {
            Same(
                rows.Join(rows, o => o.Name, i => i.Name, (o, i) => new { o, i })
                    .Where(x => x.i.Nums.Union(x.i.Arr).OrderByDescending(n => n).Concat(new[] { x.i.Idx }).Skip(1).SequenceEqual([2, 1, 2]))
                    .Select(x => x.o.Name),
                db.Entities.Join(db.Entities, o => o.Name, i => i.Name, (o, i) => new { o, i })
                    .Where(x => x.i.Nums.Union(x.i.Arr).OrderByDescending(n => n).Concat(new[] { x.i.Idx }).Skip(1).SequenceEqual(new[] { 2, 1, 2 }))
                    .Select(x => x.o.Name));
        }

        Same(
            rows.SelectMany(x => x.Addresses.Where(a => a.Codes.Any(c => c > 5))).Select(a => a.City!),
            db.Entities.SelectMany(x => x.Addresses.Where(a => a.Codes.Any(c => c > 5)), (x, a) => new { x.Name, a.City }).AsEnumerable().Select(x => x.City!));
        Same(
            rows.SelectMany(x => x.Addresses.Where(a => At(a.Codes, 0) == 5)).Select(a => a.City!),
            db.Entities.SelectMany(x => x.Addresses.Where(a => a.Codes[0] == 5), (x, a) => new { x.Name, a.City }).AsEnumerable().Select(x => x.City!));

        // The element predicate reads the unwound document, whose path is not the root's.
        Assert.Contains(
            "could not be translated",
            Assert.Throws<InvalidOperationException>(
                () => db.Entities.SelectMany(x => x.Addresses.Where(a => a.Codes.Count(c => c < a.Zip) == 1), (x, a) => new { x.Name, a.City })
                    .ToList()).Message);
    }

    // A position in a sequence without an order could be any element, so these are refused rather than answered at random.
    [Fact]
    public void A_position_after_a_set_operator_is_refused()
    {
        var (collection, _) = Seed();
        using var db = Create(collection);

        foreach (var predicate in new Expression<Func<Row, bool>>[]
                 {
                     x => x.Nums.Distinct().First() == 1,
                     x => x.Nums.Union(x.Arr).Skip(1).Any(),
                     x => x.Nums.Intersect(x.Arr).ElementAt(0) == 1,
                     x => x.Nums.Except(CapturedInts) == new[] { 1 }
                 })
        {
            Assert.ThrowsAny<Exception>(() => db.Entities.Where(predicate).ToList());
        }
    }

    public class Outer
    {
        public string Id { get; set; } = "";
        public List<Middle> Middles { get; set; } = [];
    }

    public class Middle
    {
        public List<Item> Items { get; set; } = [];
    }

    // An array of owned arrays: a missing or null one is an empty one, and arrays with equal items are equal.
    [Fact]
    public void Distinct_over_nested_owned_collections()
    {
        var collection = database.NewCollection<Outer>();
        BsonDocument Middle(params int[] colors)
            => new("Items", new BsonArray(colors.Select(c => new BsonDocument { { "Color", c }, { "When", new BsonDateTime(0) } })));
        collection.Insert(
            new BsonDocument { { "_id", "same" }, { "Middles", new BsonArray { Middle(1, 2), Middle(1, 2) } } },
            new BsonDocument { { "_id", "order" }, { "Middles", new BsonArray { Middle(1, 2), Middle(2, 1) } } },
            new BsonDocument
            {
                { "_id", "empty" }, { "Middles", new BsonArray { Middle(), new BsonDocument(), new BsonDocument("Items", BsonNull.Value) } }
            },
            new BsonDocument("_id", "missing"));
        using var db = SingleEntityDbContext.Create(
            collection, optionsBuilderAction: b => new MongoDbContextOptionsBuilder(b).UseQueryProvider(MongoQueryProvider.NativeOnly));

        List<string> Ids(int count)
            => db.Entities.Where(x => x.Middles.Select(m => m.Items).Distinct().Count() == count).OrderBy(x => x.Id).Select(x => x.Id).ToList();

        Assert.Equal(["missing"], Ids(0));
        Assert.Equal(["empty", "same"], Ids(1));
        Assert.Equal(["order"], Ids(2));
    }

    public class StoredRow
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public List<Item> First { get; set; } = [];
        public List<Item> Second { get; set; } = [];
    }

    public class Item
    {
        public Color Color { get; set; }
        public DateTime When { get; set; }
    }

    // The server combines stored values, so both arrays must hold a value in the same form.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Set_operators_need_both_arrays_stored_alike(bool alike)
    {
        var collection = database.NewCollection<StoredRow>(TemporaryDatabaseFixtureBase.CreateCollectionName("Stored") + alike);
        var when = new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        List<StoredRow> rows =
        [
            new StoredRow
            {
                Name = "a", First = [new Item { Color = Color.Red, When = when }, new Item { Color = Color.Blue, When = when }],
                Second = [new Item { Color = Color.Red, When = when }]
            },
            new StoredRow { Name = "b", First = [new Item { Color = Color.Green, When = when }] },
            new StoredRow { Name = "c" }
        ];

        void Model(ModelBuilder mb)
            => mb.Entity<StoredRow>(b =>
            {
                b.OwnsMany(x => x.First, o => o.Property(i => i.Color).HasConversion<string>());
                b.OwnsMany(
                    x => x.Second, o =>
                    {
                        if (alike)
                            o.Property(i => i.Color).HasConversion<string>();
                    });
            });

        collection.Seed(Model, rows);
        using var db = SingleEntityDbContext.Create(
            collection, Model, optionsBuilderAction: b => new MongoDbContextOptionsBuilder(b).UseQueryProvider(MongoQueryProvider.NativeOnly));

        foreach (var (query, oracle) in new (Expression<Func<StoredRow, bool>>, Func<StoredRow, bool>)[]
                 {
                     (x => x.First.Concat(x.Second).Count() == 3, x => x.First.Count + x.Second.Count == 3),
                     (x => x.First.Union(x.Second).Count() == 2, x => x.First.Concat(x.Second).Select(i => i.Color).Distinct().Count() == 2),
                     (x => x.First.Select(i => i.Color).Intersect(x.Second.Select(i => i.Color)).Any(),
                         x => x.First.Select(i => i.Color).Intersect(x.Second.Select(i => i.Color)).Any())
                 })
        {
            if (alike)
                Assert.Equal(rows.Where(oracle).Select(x => x.Name), db.Entities.Where(query).OrderBy(x => x.Name).Select(x => x.Name).ToList());
            else
                Assert.Throws<NativeTranslationNotSupportedException>(() => db.Entities.Where(query).ToList());
        }

        Assert.Equal(["a"], db.Entities.Where(x => x.First.Select(i => i.Color).Distinct().Count() == 2).Select(x => x.Name).ToList());
    }

    // The key EF gives an element of an owned collection is its position, which isn't stored, so there is no field to compare.
    // The generated key of an owned element is not in the document, so the driver would compare or return a value that is never there.
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void The_key_of_an_owned_element_is_refused(MongoQueryProvider mode)
    {
        var (collection, rows) = Seed();
        using var db = Create(collection, mode);

        void Refused<T>(Func<IQueryable<Row>, IQueryable<T>> query)
        {
            var exception = Assert.ThrowsAny<Exception>(() => query(db.Entities).ToList());
            Assert.True(exception is NativeTranslationNotSupportedException || exception.Message.Contains("could not be translated"), exception.Message);
        }

        Refused(q => q.Where(x => EF.Property<int>(x.Addresses[1], "Id") == 2));
        Refused(q => q.Where(x => x.Addresses.Any(a => EF.Property<int>(a, "Id") == 2)));
        Refused(q => q.Where(x => x.Addresses.All(a => EF.Property<int>(a, "Id") == 2)));
        Refused(q => q.Where(x => x.Addresses.Count(a => EF.Property<int>(a, "Id") == 2) == 1));
        Refused(q => q.Where(x => x.Addresses.Where(a => EF.Property<int>(a, "Id") > 1).Any()));
        Refused(q => q.Where(x => x.Addresses.Max(a => EF.Property<int>(a, "Id")) == 2));
        Refused(q => q.Where(x => x.Addresses.Select(a => EF.Property<int>(a, "Id")).Contains(2)));
        Refused(q => q.OrderBy(x => EF.Property<int>(x.Addresses[0], "Id")).Select(x => x.Name));
        Refused(q => q.Select(x => EF.Property<int>(x.Addresses[0], "Id")));
        Refused(q => q.Select(x => new { x.Name, N = x.Addresses.Count(a => EF.Property<int>(a, "Id") > 1) }));
        Refused(q => q.SelectMany(x => x.Addresses, (x, a) => new { x.Name, Key = EF.Property<int>(a, "Id") }));
        Refused(q => q.SelectMany(x => x.Addresses).Select(a => EF.Property<int>(a, "Id")));
        Refused(q => q.SelectMany(x => x.Addresses).OrderBy(a => EF.Property<int>(a, "Id")).Select(a => a.City));

        // The elements at one position can be found, because the position is the index in the array.
        Assert.Equal(
            rows.Where(x => x.Addresses.Count > 1).Select(x => x.Addresses[1].City).Order(StringComparer.Ordinal),
            db.Entities.SelectMany(x => x.Addresses).Where(a => EF.Property<int>(a, "Id") == 2).Select(a => a.City).ToList()
                .Order(StringComparer.Ordinal));

        // A stored property of the element can still be read.
        Assert.Equal(
            rows.SelectMany(x => x.Addresses, (x, a) => x.Name + a.City).Order(StringComparer.Ordinal),
            db.Entities.SelectMany(x => x.Addresses, (x, a) => new { x.Name, a.City }).ToList()
                .Select(x => x.Name + x.City).Order(StringComparer.Ordinal));
    }

    private static SingleEntityDbContext<Row> Create(TestCollection<Row> collection, MongoQueryProvider mode = MongoQueryProvider.NativeOnly)
        => SingleEntityDbContext.Create(
            collection,
            mb => mb.Entity<Row>(b =>
            {
                b.OwnsMany(x => x.Addresses);
                b.OwnsOne(x => x.Home);
            }),
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });

    // Arrays that are empty, missing, null, short, repeated and holding nulls. A filter reads a missing or null array as an empty one,
    // but materializing a row without a required array throws, so the in-memory rows come from a copy that has the empty arrays written out.
    private (TestCollection<Row> Collection, List<Row> Rows) Seed()
    {
        var documents = CreateDocuments();
        var collection = Insert(documents);

        foreach (var document in documents)
        {
            foreach (var field in ArrayFields.Where(f => document.GetValue(f, BsonNull.Value).IsBsonNull))
                document[field] = new BsonArray();

            foreach (var owner in document["Addresses"].AsBsonArray.Select(a => (a.AsBsonDocument, "Codes"))
                         .Concat(document.GetValue("Home", BsonNull.Value) is BsonDocument home ? [(home, "Nums")] : []))
            {
                if (!owner.Item1.Contains(owner.Item2))
                    owner.Item1.Add(owner.Item2, new BsonArray());
            }
        }

        using var db = Create(Insert(documents));
        return (collection, db.Entities.AsNoTracking().AsEnumerable().OrderBy(x => x.Name, StringComparer.Ordinal).ToList());
    }

    private TestCollection<Row> Insert(List<BsonDocument> documents)
    {
        var name = TemporaryDatabaseFixtureBase.CreateCollectionName("arrays") + Guid.NewGuid().ToString("N")[..8];
        var typed = database.OpenCollection<Row>(name);
        database.MongoDatabase.GetCollection<BsonDocument>(name).InsertMany(documents);
        return typed;
    }

    private static readonly string[] ArrayFields =
        ["Nums", "Arr", "NNums", "Tags", "NTags", "Dates", "Colors", "Shorts", "Chars", "Guids", "Doubles", "Bools", "Spans", "Addresses"];

    private static List<BsonDocument> CreateDocuments()
    {

        static BsonDocument Doc(string name, int idx, BsonValue nIdx, BsonValue str, params (string Name, BsonValue Value)[] arrays)
        {
            var doc = new BsonDocument { { "_id", ObjectId.GenerateNewId() }, { "Name", name }, { "Idx", idx }, { "NIdx", nIdx }, { "Str", str } };
            foreach (var (field, value) in arrays)
                doc.Add(field, value);
            return doc;
        }

        static BsonArray A(params BsonValue[] values) => new(values);
        static BsonDocument Addr(BsonValue? city, int zip, BsonValue? floor = null, BsonArray? codes = null)
        {
            var doc = new BsonDocument();
            if (city is not null)
                doc.Add("City", city);
            doc.Add("Zip", zip);
            if (floor is not null)
                doc.Add("Floor", floor);
            if (codes is not null)
                doc.Add("Codes", codes);
            return doc;
        }

        var g1 = new BsonBinaryData(G1, GuidRepresentation.Standard);
        var g2 = new BsonBinaryData(G2, GuidRepresentation.Standard);

        return
        [
            Doc("empty", 0, 0, "b", [.. ArrayFields.Select(f => (f, (BsonValue)A())), ("Home", new BsonDocument { { "Street", "s" }, { "Nums", A() } })]),
            Doc("missing", 0, BsonNull.Value, BsonNull.Value),
            Doc("null", 1, BsonNull.Value, BsonNull.Value, [.. ArrayFields.Select(f => (f, (BsonValue)BsonNull.Value)), ("Home", BsonNull.Value)]),
            Doc("one", 1, 1, "a",
                ("Nums", A(1)), ("Arr", A(1)), ("NNums", A(1)), ("Tags", A("a")), ("NTags", A("a")), ("Dates", A(D1)), ("Colors", A(1)),
                ("Shorts", A(7)), ("Chars", A((int)'a')), ("Guids", A(g1)), ("Doubles", A(1.5)), ("Bools", A(true)), ("Spans", A("01:00:00")),
                ("Addresses", A(Addr("Oslo", 10, 1, A(5, 6)))), ("Home", new BsonDocument { { "Street", "s" }, { "Nums", A(1) } })),
            Doc("three", 2, 2, "b",
                ("Nums", A(1, 2, 3)), ("Arr", A(1, 2, 3)), ("NNums", A(1, 2, 3)), ("Tags", A("a", "b", "cc")), ("NTags", A("a", "b", "cc")),
                ("Dates", A(D1, D2)), ("Colors", A(0, 1, 2)), ("Shorts", A(1, 2, 3)), ("Chars", A((int)'b', (int)'a')), ("Guids", A(g2, g1)),
                ("Doubles", A(0.5, 2.5)), ("Bools", A(false, true)), ("Spans", A("02:00:00", "01:00:00")),
                ("Addresses", A(Addr("Rome", 10, BsonNull.Value, A(6)), Addr("Oslo", 20, 3))),
                ("Home", new BsonDocument { { "Street", "s" }, { "Nums", A(1, 2, 3) } })),
            Doc("repeated", 0, 3, "b",
                ("Nums", A(3, 1, 3)), ("Arr", A(1, 3)), ("NNums", A(3, 1, 3)), ("Tags", A("b", "b")), ("NTags", A("b", "b")),
                ("Dates", A(D2, D2)), ("Colors", A(1, 1)), ("Shorts", A(-1)), ("Chars", A((int)'z')), ("Guids", A(g2, g2)),
                ("Doubles", A(-1.0)), ("Bools", A(false, false)), ("Spans", A("01:00:00")),
                // The first element has no City: "$Addresses.City" would skip it and shift the second into its place.
                ("Addresses", A(Addr(null, 10), Addr("Oslo", 20))), ("Home", new BsonDocument { { "Street", "s" } })),
            Doc("nulls", -1, BsonNull.Value, BsonNull.Value,
                ("Nums", A(5, 10)), ("Arr", A(5)), ("NNums", A(BsonNull.Value, BsonNull.Value)), ("Tags", A("$Str", "$b")),
                ("NTags", A(BsonNull.Value, BsonNull.Value)), ("Addresses", A(Addr(BsonNull.Value, 1), Addr("Oslo", 60)))),
            Doc("seven", 3, 1, "x",
                ("Nums", A(7, 8, 9, 10)), ("Arr", A(7)), ("NNums", A(7, BsonNull.Value, 9)), ("Tags", A("x", "y")),
                ("NTags", A("x", BsonNull.Value, "b")), ("Addresses", A(Addr("Rome", 5), Addr("Rome", 5), Addr("Bern", 5), Addr("Oslo", 15))))
        ];
    }
}
