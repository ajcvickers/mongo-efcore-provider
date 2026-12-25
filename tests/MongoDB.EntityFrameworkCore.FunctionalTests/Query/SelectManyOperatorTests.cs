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

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Operators after a <c>SelectMany</c>, over an owned collection and over a referenced one (#284): they run over the unwound rows. Every query is
/// also run over the same objects in memory, and has to give the same rows.
/// </summary>
public class SelectManyOperatorTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    private static readonly string[] Names = ["Widget", "Ann", "r1"];
    private static readonly decimal Limit = 5m;
    private static readonly Grade Captured = Grade.High;
    private static bool Flag { get; } = true;

    // Shapes that only the driver LINQ fallback answers: it runs the join from the element itself, as if no native translation had been tried.
    private static readonly Dictionary<string, Func<Source, IEnumerable<object?>>> OnlyWithFallback = new()
    {
        ["Join_then_GroupBy"] = s => from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id group p by o.Name into g select new { g.Key, N = g.Count() },
        ["Join_then_GroupBy_joined"] = s => from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id group i by p.Name into g select new { g.Key, N = g.Sum(x => x.Price) },
        ["Join_then_Union"] = s => (from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id select p.Name).Union(s.Products.Select(x => x.Name)),
        ["Join_reads_the_unwound_array"] = s => from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id where o.Items.Count > 1 select new { i.Name, P = p.Name },
        ["Join_then_client_value"] = s => from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id select new { X = i.Grade.ToString(), p.Name },
    };

    // Rows whose order the query doesn't say.
    private static readonly Dictionary<string, Func<Source, IEnumerable<object?>>> Unordered = new()
    {
        // Filters
        ["Where_element"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Where(r => r.Price > 5),
        ["Where_owner"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Where(r => r.Name == "Ann"),
        ["Where_both"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Where(r => r.Name == "Ann" && r.Price > 5),
        ["Where_either"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Where(r => r.Name == "Bob" || r.Price > 5),
        ["Where_same_name_in_both"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { Owner = o.Name, Item = i.Name }).Where(r => r.Owner == r.Item),
        ["Where_compares_both"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Rank, i.Price }).Where(r => r.Price > r.Rank),
        ["Where_parameter"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Where(r => r.Price < Limit),
        ["Where_captured_flag"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Where(r => Flag && r.Price > 5),
        ["Where_false"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Where(r => false),
        ["Distinct_whole_element_Count"] = s => [s.Owners.SelectMany(o => o.Items).Distinct().Count()],
        ["Distinct_whole_element_Any"] = s => [s.Owners.SelectMany(o => o.Items).Distinct().Any()],
        ["Distinct_whole_referenced_element_Count"] = s => [s.Owners.SelectMany(o => o.Refs).Distinct().Count()],
        ["Where_twice"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Where(r => r.Price > 1).Where(r => r.Name != "Ann"),
        ["Where_null"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { i.Name, i.Note }).Where(r => r.Note == null),
        ["Where_not_null"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { i.Name, i.Note }).Where(r => r.Note != null),
        ["Where_nullable_less"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Score, i.Name }).Where(r => r.Score < 5),
        ["Where_not_nullable_less"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Score, i.Name }).Where(r => !(r.Score < 5)),
        ["Where_in_list"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, Item = i.Name }).Where(r => Names.Contains(r.Item)),
        ["Where_converted"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { i.Name, i.Grade }).Where(r => r.Grade == Grade.High),
        ["Where_converted_parameter"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { i.Name, i.Grade }).Where(r => r.Grade == Captured),
        ["Where_element_name_differs"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { i.Name, i.Quantity }).Where(r => r.Quantity > 1),
        ["Where_string_method"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, Item = i.Name }).Where(r => r.Item.StartsWith("G")),
        ["Where_concatenation"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { Text = o.Name + i.Name }).Where(r => r.Text == "AnnWidget"),
        ["Where_computed"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { Total = o.Rank * i.Price }).Where(r => r.Total > 10),
        ["Where_owned_reference"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Address.City, i.Name }).Where(r => r.City == "Oslo"),
        ["Where_element_owned_reference"] = s => s.Owners.SelectMany(o => o.Items).Where(i => i.Size.Width > 2).Select(i => new { i.Name, i.Size.Width }),
        ["Where_element_collection_any"] = s => s.Owners.SelectMany(o => o.Items).Where(i => i.Parts.Any(p => p.Weight > 2)).Select(i => new { i.Name }),
        ["Where_element_collection_count"] = s => s.Owners.SelectMany(o => o.Items).Where(i => i.Parts.Count > 1).Select(i => new { i.Name }),
        ["Where_owner_array"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o, i }).Where(r => r.o.Tags.Contains("a")).Select(r => new { r.o.Name, Item = r.i.Name }),
        ["Where_array_value_from_other"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o, i }).Where(r => r.o.Tags.Contains(r.i.Name)).Select(r => new { r.o.Name, Item = r.i.Name }),
        ["Where_query_syntax"] = s => from o in s.Owners from i in o.Items where i.Price > 5 && o.Rank > 1 select new { o.Name, i.Price },
        ["Where_before_and_after"] = s => s.Owners.Where(o => o.Rank > 1).SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Where(r => r.Price > 5),
        ["Where_in_selector_and_after"] = s => s.Owners.SelectMany(o => o.Items.Where(i => i.Price > 1), (o, i) => new { o.Name, i.Price }).Where(r => r.Price < 20),
        ["Where_let"] = s => from o in s.Owners from i in o.Items let total = i.Price * i.Quantity where total > 10 select new { o.Name, total },
        ["Where_after_paging"] = s => s.Owners.OrderBy(o => o.Name).Take(2).SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Where(r => r.Price > 5),
        ["Where_whole_element"] = s => s.Owners.SelectMany(o => o.Items).Where(i => i.Price > 5),

        // Values
        ["Select_member"] = s => s.Owners.SelectMany(o => o.Items).Select(i => i.Name),
        ["Select_nullable_member"] = s => s.Owners.SelectMany(o => o.Items).Select(i => i.Note),
        ["Select_number"] = s => s.Owners.SelectMany(o => o.Items).Select(i => (object)i.Price),
        ["Select_renamed_member"] = s => s.Owners.SelectMany(o => o.Items).Select(i => i.Quantity).ToList().Cast<object?>(),
        ["Select_converted_member"] = s => s.Owners.SelectMany(o => o.Items).Select(i => i.Grade).ToList().Cast<object?>(),
        ["Select_date"] = s => s.Owners.SelectMany(o => o.Items).Select(i => i.When).ToList().Cast<object?>(),
        ["Select_owner_member"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => o.Name),
        ["Select_owner_key"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => o.Id).ToList().Cast<object?>(),
        ["Select_nested_member"] = s => s.Owners.SelectMany(o => o.Items).Select(i => i.Size.Width).ToList().Cast<object?>(),
        ["Select_member_filtered"] = s => s.Owners.SelectMany(o => o.Items).Where(i => i.Price > 5).Select(i => i.Name),
        ["Select_concatenation"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { Text = o.Name + i.Name }),
        ["Select_concatenation_null"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { Text = o.Name + i.Note }),
        ["Select_bare_concatenation"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => o.Name + " " + i.Name),
        ["Select_comparison"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { i.Name, Same = o.Name == i.Name }),
        ["Select_conditional"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { Text = i.Price > 5 ? o.Name : i.Name }),
        ["Select_coalesce"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { Text = i.Note ?? o.Name }),
        ["Select_length"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { i.Name.Length }),
        ["Select_nested_members"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Address.City, i.Size.Width }),

        ["Select_constant"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { i.Name, One = 1 }),
        ["Select_parameter"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { i.Name, Limit }),
        ["Select_only_constant"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { One = 1 }),
        ["Select_nested_construction"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { i.Name, Inner = new { o.Rank, i.Price } }),
        ["Select_type"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new Pair { Left = o.Name + "!", Right = i.Name }),
        ["Select_type_or_null"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { P = i.Price > 5 ? new Pair { Left = o.Name, Right = i.Name } : null }),
        ["Select_bare_type_or_null"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => i.Price > 5 ? new Pair { Left = o.Name, Right = i.Name } : null),
        ["Select_array"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { i.Name, o.Tags }),
        ["Select_array_count"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { i.Name, o.Tags.Count }),
        ["Select_element_collection_count"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { i.Name, i.Parts.Count }),
        ["Select_date_part"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.When.Day }),
        ["Select_converted_beside_owner"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Grade, i.Quantity }),

        // Distinct
        ["Distinct_owner"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name }).Distinct(),
        ["Distinct_element"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { i.Name, i.Note }).Distinct(),
        ["Distinct_bare"] = s => s.Owners.SelectMany(o => o.Items).Select(i => i.Name).Distinct(),
        ["Distinct_then_Where"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Distinct().Where(r => r.Price > 5),
        ["Where_then_Distinct"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Where(r => r.Price > 5).Distinct(),
        ["Distinct_whole_element"] = s => s.Owners.SelectMany(o => o.Items).Distinct(),

        // The operands of a set operation are not covered here: they have refused a SelectMany in every mode.

        // Scalars
        ["Count"] = s => [s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Count()],
        ["Count_inner_select"] = s => [s.Owners.SelectMany(o => o.Items.Select(i => new { o.Name, i.Price })).Count()],
        ["Count_bare"] = s => [s.Owners.SelectMany(o => o.Items).Count()],
        ["Count_predicate"] = s => [s.Owners.SelectMany(o => o.Items).Count(i => i.Price > 5)],
        ["Count_after_Where"] = s => [s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Where(r => r.Name == "Ann").LongCount()],
        ["Count_after_Take"] = s => [s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Take(2).Count()],
        ["Count_after_Distinct"] = s => [s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name }).Distinct().Count()],
        ["Any"] = s => [s.Owners.SelectMany(o => o.Items).Any()],
        ["Any_predicate"] = s => [s.Owners.SelectMany(o => o.Items).Any(i => i.Price > 1000)],
        ["All"] = s => [s.Owners.SelectMany(o => o.Items).All(i => i.Price > 2)],
        ["All_true"] = s => [s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Rank, i.Price }).All(r => r.Price > 0 && r.Rank > 0)],
        ["All_across"] = s => [s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Rank, i.Price }).All(r => r.Price > r.Rank)],
        ["Sum"] = s => [s.Owners.SelectMany(o => o.Items).Sum(i => i.Price)],
        ["Sum_across"] = s => [s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Rank, i.Price }).Sum(r => r.Rank * r.Price)],
        ["Sum_selected"] = s => [s.Owners.SelectMany(o => o.Items).Select(i => i.Quantity).Sum()],
        ["Min"] = s => [s.Owners.SelectMany(o => o.Items).Min(i => i.Price)],
        ["Max"] = s => [s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Max(r => r.Price)],
        ["Average"] = s => [s.Owners.SelectMany(o => o.Items).Average(i => i.Price)],
        ["Max_empty_nullable"] = s => [s.Owners.SelectMany(o => o.Items).Where(i => i.Price > 1000).Max(i => (decimal?)i.Price)],
        ["Contains"] = s => [s.Owners.SelectMany(o => o.Items).Select(i => i.Name).Contains("Widget")],
        ["Contains_not"] = s => [s.Owners.SelectMany(o => o.Items).Select(i => i.Name).Contains("Ann")],
        ["First_filtered"] = s => [s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).First(r => r.Price == 9)],
        ["Single_filtered"] = s => [s.Owners.SelectMany(o => o.Items).Select(i => i.Name).Single(n => n == "Bob")],
        ["FirstOrDefault_none"] = s => [s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).FirstOrDefault(r => r.Price > 1000)],
        ["FirstOrDefault_none_bare"] = s => [s.Owners.SelectMany(o => o.Items).Where(i => i.Price > 1000).Select(i => i.Name).FirstOrDefault()],

        // The same over a collection of entities, which are joined
        ["Ref_Where_element"] = s => s.Owners.SelectMany(o => o.Refs, (o, r) => new { o.Name, r.Value }).Where(r => r.Value > 5),
        ["Ref_Where_both"] = s => s.Owners.SelectMany(o => o.Refs, (o, r) => new { Owner = o.Name, r.Name, o.Rank, r.Value }).Where(r => r.Owner == r.Name || r.Value > r.Rank),
        ["Ref_Where_whole"] = s => s.Owners.SelectMany(o => o.Refs).Where(r => r.Value > 5).Select(r => new { r.Id, r.Name }),
        ["Ref_Where_key"] = s => s.Owners.SelectMany(o => o.Refs).Where(r => r.Id == 2).Select(r => new { r.Id, r.Name }),
        ["Ref_Select_member"] = s => s.Owners.SelectMany(o => o.Refs).Select(r => r.Name),
        ["Ref_Select_key"] = s => s.Owners.SelectMany(o => o.Refs).Select(r => r.Id).ToList().Cast<object?>(),
        ["Ref_Select_concatenation"] = s => s.Owners.SelectMany(o => o.Refs, (o, r) => new { Text = o.Name + r.Name }),
        ["Ref_Distinct"] = s => s.Owners.SelectMany(o => o.Refs, (o, r) => new { o.Name }).Distinct(),
        ["Ref_Distinct_whole"] = s => s.Owners.SelectMany(o => o.Refs).Distinct().ToList().Select(r => new { r.Id, r.Name }),
        ["Ref_Count"] = s => [s.Owners.SelectMany(o => o.Refs).Count()],
        ["Ref_Count_predicate"] = s => [s.Owners.SelectMany(o => o.Refs, (o, r) => new { o.Name, r.Value }).Count(r => r.Value > 5)],
        ["Ref_All"] = s => [s.Owners.SelectMany(o => o.Refs).All(r => r.Value > 5)],
        ["Ref_Sum"] = s => [s.Owners.SelectMany(o => o.Refs).Sum(r => r.Value)],
        ["Ref_Max"] = s => [s.Owners.SelectMany(o => o.Refs).Max(r => r.Value)],
        ["Ref_nested_Where_between"] = s => from o in s.Owners from r in o.Refs where r.Value > 5 from l in r.Leaves select new { o.Name, Ref = r.Name, Leaf = l.Name },
        ["Ref_nested_filter_in_first"] = s => from o in s.Owners from r in o.Refs.Where(r => r.Value > 5) from l in r.Leaves select new { Ref = r.Name, Leaf = l.Name },
        ["Ref_nested_Where_after"] = s => from o in s.Owners from r in o.Refs from l in r.Leaves where l.Name != r.Name && o.Rank > 1 select new { o.Name, Ref = r.Name, Leaf = l.Name },
        ["Ref_nested_Count"] = s => [(from o in s.Owners from r in o.Refs from l in r.Leaves select l).Count()],
        ["Ref_nested_Select_member"] = s => from o in s.Owners from r in o.Refs from l in r.Leaves select l.Name,

        // A document of the row that isn't the last one (the objects in memory have no foreign keys, so those are left out)
        ["Ref_nested_first_level"] = s => (from o in s.Owners from r in o.Refs from l in r.Leaves select r).AsEnumerable().Select(r => new { r.Id, r.Name, r.Value }),
        ["Join_then_element"] = s => from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id where p.Name != "P2" select i,
        ["Join_then_referenced_element"] = s => (from o in s.Owners from r in o.Refs join p in s.Products on o.ProductId equals p.Id where p.Name != "P2" select r).AsEnumerable().Select(r => new { r.Id, r.Name, r.Value }),
        ["Join_twice_then_element"] = s => from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id join q in s.Products on o.ProductId equals q.Id where q.Name != "P2" select i,
        ["Join_twice_then_first_joined"] = s => from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id join q in s.Products on o.ProductId equals q.Id select p,
        ["Join_then_element_Count"] = s => [(from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id select i).Count()],

        // Joins that start from the element
        ["Join_from_element"] = s => from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id select new { o.Name, Item = i.Name, Product = p.Name },
        ["Join_from_element_filtered"] = s => from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id where p.Name != "P2" && i.Price > 1 select new { o.Name, Item = i.Name, Product = p.Name },
        ["Join_from_owner"] = s => from o in s.Owners from i in o.Items join p in s.Products on o.ProductId equals p.Id select new { o.Name, Item = i.Name, Product = p.Name },
        ["Join_on_owned_reference"] = s => from o in s.Owners from i in o.Items join p in s.Products on i.Size.Width equals p.Id select new { Item = i.Name, Product = p.Name },
        ["Join_twice"] = s => from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id join q in s.Products on o.ProductId equals q.Id select new { o.Name, Item = i.Name, P = p.Name, Q = q.Name },
        ["Join_chained"] = s => from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id join q in s.Products on p.NextId equals q.Id select new { Item = i.Name, P = p.Name, Q = q.Name },
        ["Join_composite"] = s => from o in s.Owners from i in o.Items join p in s.Products on new { A = i.ProductId, B = o.Rank } equals new { A = p.Id, B = p.Rank } select new { o.Name, Item = i.Name, Product = p.Name },
        ["Join_filtered_inner"] = s => from o in s.Owners from i in o.Items join p in s.Products.Where(p => p.Name != "P2") on i.ProductId equals p.Id select new { Item = i.Name, Product = p.Name },
        ["Join_after_paging"] = s => from r in s.Owners.SelectMany(o => o.Items).OrderBy(i => i.Price).Take(3) join p in s.Products on r.ProductId equals p.Id select new { r.Name, Product = p.Name },
        ["Join_sum"] = s => [(from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id select i.Price * p.Rank).Sum()],
        ["Join_distinct"] = s => (from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id select new { p.Name }).Distinct(),
        ["Join_whole"] = s => (from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id select p).ToList().Select(p => new { p.Id, p.Name }),
        ["Left_join"] = s => from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id into g from p in g.DefaultIfEmpty() select new { Item = i.Name, Product = p == null ? null : p.Name },
        ["Left_join_nullable_value"] = s => from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id into g from p in g.DefaultIfEmpty() select new { Item = i.Name, Rank = p == null ? (decimal?)null : p.Rank },
        ["Left_join_unmatched"] = s => from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id into g from p in g.DefaultIfEmpty() where p == null select new { Item = i.Name },
        ["Join_on_nullable_key"] = s => from o in s.Owners from r in o.Refs join p in s.Products on r.OtherId equals p.Id select new { Ref = r.Name, Product = p.Name },

        ["Boxed_enum"] = s => s.Owners.SelectMany(o => o.Items).Select(i => (object)i.Grade),
        ["Boxed_member"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { N = (object)i.Price, o.Name }),
        ["Constant_then_Distinct"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, One = 1 }).Distinct(),

        ["Join_count"] = s => [(from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id select new { o.Name, p.Id }).Count()],
        ["Join_from_joined_element"] = s => from o in s.Owners from r in o.Refs join p in s.Products on r.ProductId equals p.Id select new { o.Name, Ref = r.Name, Product = p.Name },
    };

    // Rows in the order the query says.
    private static readonly Dictionary<string, Func<Source, IEnumerable<object?>>> Ordered = new()
    {
        ["Join_then_element_paged"] = s => (from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id orderby p.Name, i.Name, o.Name select i).Take(3),
        ["Join_then_element_First"] = s => [(from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id where p.Name == "P2" orderby i.Name, o.Name select i).FirstOrDefault()],
        ["OrderBy_element"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).OrderBy(r => r.Price),
        ["OrderByDescending"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).OrderByDescending(r => r.Price),
        ["OrderBy_owner_ThenBy_element"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).OrderBy(r => r.Name).ThenByDescending(r => r.Price),
        ["OrderBy_computed"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { Total = o.Rank * i.Price, i.Price }).OrderBy(r => r.Total).ThenBy(r => r.Price),
        ["OrderBy_unselected"] = s => s.Owners.SelectMany(o => o.Items).OrderBy(i => i.Price).Select(i => i.Name),
        ["OrderBy_bare"] = s => s.Owners.SelectMany(o => o.Items).Select(i => i.Price).OrderBy(p => p).ToList().Cast<object?>(),
        ["OrderBy_nullable"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { i.Note, i.Price }).OrderBy(r => r.Note == null).ThenBy(r => r.Price),
        ["Skip_Take"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).OrderBy(r => r.Price).Skip(1).Take(2),
        ["Take_then_Where"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).OrderBy(r => r.Price).Take(3).Where(r => r.Name == "Ann"),
        ["Take_then_OrderBy"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).OrderBy(r => r.Price).Take(3).OrderByDescending(r => r.Price),
        ["Where_OrderBy_Take"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Where(r => r.Price > 1).OrderBy(r => r.Price).Take(2),
        ["Reverse"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).OrderBy(r => r.Price).Reverse(),
        ["First"] = s => [s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).OrderBy(r => r.Price).First()],
        ["First_bare"] = s => [s.Owners.SelectMany(o => o.Items).OrderBy(i => i.Price).Select(i => i.Name).First()],
        ["Last"] = s => [s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).OrderBy(r => r.Price).Last()],
        ["Distinct_OrderBy"] = s => s.Owners.SelectMany(o => o.Items, (o, i) => new { o.Name }).Distinct().OrderBy(r => r.Name),
        ["Take_whole_element"] = s => s.Owners.SelectMany(o => o.Items).OrderBy(i => i.Price).Take(2),
        ["First_whole_element"] = s => [s.Owners.SelectMany(o => o.Items).OrderByDescending(i => i.Price).First()],
        ["Sum_after_Take"] = s => [s.Owners.SelectMany(o => o.Items).OrderBy(i => i.Price).Take(2).Sum(i => i.Price)],
        ["Ref_OrderBy_Take"] = s => s.Owners.SelectMany(o => o.Refs, (o, r) => new { o.Name, r.Value }).OrderByDescending(r => r.Value).Take(2),
        ["Ref_nested_paged_between"] = s => (from r in s.Owners.SelectMany(o => o.Refs).OrderByDescending(r => r.Value).Take(1) from l in r.Leaves select new { Ref = r.Name, Leaf = l.Name }).OrderBy(r => r.Leaf),
        ["OrderBy_before_Last"] = s => [s.Owners.OrderBy(o => o.Id).SelectMany(o => o.Items, (o, i) => new { o.Name, i.Price }).Last()],
        ["Ref_First_whole"] = s => [.. s.Owners.SelectMany(o => o.Refs).OrderBy(r => r.Value).Take(1).ToList().Select(r => r.Name)],
        ["Join_from_element_ordered"] = s => (from o in s.Owners from i in o.Items join p in s.Products on i.ProductId equals p.Id select new { p.Name, i.Price }).OrderBy(r => r.Name).ThenBy(r => r.Price).Take(3),
    };

    public static TheoryData<string> UnorderedNames => new(Unordered.Keys);
    public static TheoryData<string> OrderedNames => new(Ordered.Keys);
    public static TheoryData<string> OnlyWithFallbackNames => new(OnlyWithFallback.Keys);

    [Theory]
    [MemberData(nameof(UnorderedNames))]
    public void Gives_the_rows_of_LINQ_to_objects(string name)
        => AssertSameRows(Unordered[name], rows => rows.Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(OrderedNames))]
    public void Gives_the_rows_of_LINQ_to_objects_in_order(string name)
        => AssertSameRows(Ordered[name], rows => rows);

    [Theory]
    [MemberData(nameof(OnlyWithFallbackNames))]
    public void Falls_back_with_the_rows_of_LINQ_to_objects(string name)
    {
        AssertSameRows(OnlyWithFallback[name], rows => rows.Order(), MongoQueryProvider.Native);

        Assert.ThrowsAny<Exception>(() => AssertSameRows(OnlyWithFallback[name], rows => rows.Order()));
    }

    [Fact]
    public void Refuses_to_read_the_unwound_array_as_a_whole()
    {
        // The $unwind has put one element where the array was. A pipeline that counted it would fail on the server, or read null.
        using var db = CreateContext();

        Assert.ThrowsAny<Exception>(() => db.Owners.SelectMany(o => o.Items, (o, i) => new { i.Name, o.Items.Count }).ToList());
        Assert.ThrowsAny<Exception>(() => db.Owners.SelectMany(o => o.Items, (o, i) => new { Total = o.Items.Count * i.Price }).ToList());
        Assert.ThrowsAny<Exception>(() => db.Owners.SelectMany(o => o.Items, (o, i) => o.Items.Count).ToList());
        Assert.ThrowsAny<Exception>(
            () => db.Owners.SelectMany(o => o.Items, (o, i) => new { o, i }).Where(r => r.o.Items.Count > 1).Select(r => r.i.Name).ToList());
        Assert.ThrowsAny<Exception>(
            () => db.Owners.SelectMany(o => o.Items, (o, i) => new { o, i }).OrderBy(r => r.o.Items.Count).Select(r => r.i.Name).ToList());
        Assert.ThrowsAny<Exception>(
            () => db.Owners.SelectMany(o => o.Items, (o, i) => new { o, i }).Max(r => r.o.Items.Count));
        Assert.ThrowsAny<Exception>(
            () => db.Owners.SelectMany(o => o.Items.Where(i => o.Items.Count > 1), (o, i) => i.Name).ToList());

        // Ahead of the SelectMany it still is an array.
        Assert.Equal(
            CreateData().Owners.Where(o => o.Items.Count > 1).SelectMany(o => o.Items).Select(i => i.Name).Order(),
            db.Owners.Where(o => o.Items.Count > 1).SelectMany(o => o.Items).Select(i => i.Name).ToList().Order());
    }

#if !EF8
    [Fact]
    public void Refuses_a_bulk_operation_over_the_unwound_rows()
    {
        // The rows' keys are not those of the owners, so a delete that ran would remove the wrong documents.
        using var db = CreateContext();
        var owners = db.Owners.Count();

        Assert.ThrowsAny<Exception>(() => db.Owners.SelectMany(o => o.Refs).ExecuteDelete());
        Assert.ThrowsAny<Exception>(() => db.Owners.SelectMany(o => o.Refs).Where(r => r.Value > 5).ExecuteDelete());
        Assert.ThrowsAny<Exception>(() => db.Owners.SelectMany(o => o.Refs).OrderBy(r => r.Value).Take(2).ExecuteDelete());
        Assert.ThrowsAny<Exception>(() => db.Owners.SelectMany(o => o.Items).OrderBy(i => i.Price).Take(2).ExecuteDelete());

        Assert.NotEqual(0, owners);
        Assert.Equal(owners, db.Owners.Count());
    }
#endif

    private void AssertSameRows(
        Func<Source, IEnumerable<object?>> query, Func<IEnumerable<string>, IEnumerable<string>> order,
        MongoQueryProvider provider = MongoQueryProvider.NativeOnly)
    {
        var (owners, products) = CreateData();
        var expected = order(Rows(query(new(owners.AsQueryable(), products.AsQueryable())))).ToList();

        using var db = CreateContext(provider);
        var actual = order(Rows(query(new(db.Owners.AsNoTracking(), db.Products.AsNoTracking())))).ToList();

        Assert.Equal(expected, actual);
    }

    private static IEnumerable<string> Rows(IEnumerable<object?> rows)
        => rows.Select(row => JsonSerializer.Serialize(row)).ToList();

    private Db CreateContext(MongoQueryProvider provider = MongoQueryProvider.NativeOnly)
    {
        var prefix = Guid.NewGuid().ToString("N")[..8];
        var options = new DbContextOptionsBuilder<Db>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName)
            .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
        new MongoDbContextOptionsBuilder(options).UseQueryProvider(provider);

        var db = new Db(options.Options, prefix);
        var (owners, products) = CreateData();
        db.AddRange(owners);
        db.AddRange(products);
        db.SaveChanges();
        db.ChangeTracker.Clear();

        // An owner whose document doesn't have the array at all.
        database.MongoDatabase.GetCollection<BsonDocument>(prefix + "Owners").UpdateOne(
            Builders<BsonDocument>.Filter.Eq("_id", 4), Builders<BsonDocument>.Update.Unset("Items"));
        return db;
    }

    private static (List<Owner> Owners, List<Product> Products) CreateData()
    {
        List<Owner> owners =
        [
            new()
            {
                Id = 1, Name = "Ann", Rank = 3, Score = null, ProductId = 2, Address = new() { City = "Oslo" }, Tags = ["a", "Widget"],
                Items =
                [
                    new()
                    {
                        Name = "Widget", Price = 9, Quantity = 2, Grade = Grade.High, ProductId = 1, When = Date(1), Size = new() { Width = 3 },
                        Parts = [new() { Weight = 1 }, new() { Weight = 5 }]
                    },
                    new() { Name = "Gadget", Note = "n", Price = 19, Quantity = 1, ProductId = 2, When = Date(2), Size = new() { Width = 1 } }
                ],
                Refs =
                [
                    new() { Id = 1, Name = "r1", Value = 9, ProductId = 1, Leaves = [new() { Id = 1, Name = "r1" }, new() { Id = 2, Name = "l2" }] },
                    new() { Id = 2, Name = "Ann", Value = 1, ProductId = 9, Leaves = [new() { Id = 3, Name = "l3" }] }
                ]
            },
            new()
            {
                Id = 2, Name = "Bob", Rank = 1, Score = 2, ProductId = 9, Address = new() { City = "Rome" }, Tags = [],
                Items =
                [
                    new() { Name = "Bob", Note = "n", Price = 4, Quantity = 5, ProductId = 9, When = Date(3), Size = new() { Width = 7 }, Parts = [new() { Weight = 1 }] },
                    new() { Name = "Widget", Price = 2, Quantity = 1, Grade = Grade.High, ProductId = 1, When = Date(4), Size = new() { Width = 2 } }
                ],
                Refs = [new() { Id = 3, Name = "r3", Value = 7, ProductId = 2, OtherId = 1 }]
            },
            new() { Id = 3, Name = "Cid", Rank = 5, Score = 9, ProductId = 1, Address = new() { City = "Oslo" }, Tags = ["b"] },
            new() { Id = 4, Name = "Dee", Rank = 5, Score = 3, ProductId = 1, Address = new() { City = "Bern" }, Tags = ["a"] },
            new()
            {
                Id = 5, Name = "Ann", Rank = 2, Score = 9, ProductId = 1, Address = new() { City = "Bern" }, Tags = ["Gizmo"],
                Items = [new() { Name = "Gizmo", Price = 6, Quantity = 3, ProductId = 2, When = Date(5), Size = new() { Width = 2 } }]
            }
        ];

        return (owners, [new() { Id = 1, Name = "P1", Rank = 3, NextId = 2 }, new() { Id = 2, Name = "P2", Rank = 2, NextId = 9 }]);

        static DateTime Date(int day)
            => new(2024, 1, day, 0, 0, 0, DateTimeKind.Utc);
    }

    public enum Grade
    {
        Low,
        High
    }

    public class Owner
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public decimal Rank { get; set; }
        public int? Score { get; set; }
        public int ProductId { get; set; }
        public Address Address { get; set; } = new();
        public List<string> Tags { get; set; } = [];
        public List<Item> Items { get; set; } = [];
        public List<Ref> Refs { get; set; } = [];
    }

    public class Pair
    {
        public string? Left { get; set; }
        public string? Right { get; set; }
    }

    public class Address
    {
        public string City { get; set; } = "";
    }

    public class Item
    {
        public string Name { get; set; } = "";
        public string? Note { get; set; }
        public decimal Price { get; set; }
        public int Quantity { get; set; }
        public Grade Grade { get; set; }
        public DateTime When { get; set; }
        public int ProductId { get; set; }
        public Size Size { get; set; } = new();
        public List<Part> Parts { get; set; } = [];
    }

    public class Size
    {
        public int Width { get; set; }
    }

    public class Part
    {
        public int Weight { get; set; }
    }

    public class Ref
    {
        public int Id { get; set; }
        public int OwnerId { get; set; }
        public string Name { get; set; } = "";
        public decimal Value { get; set; }
        public int ProductId { get; set; }
        public int? OtherId { get; set; }
        public List<Leaf> Leaves { get; set; } = [];
    }

    public class Leaf
    {
        public int Id { get; set; }
        public int RefId { get; set; }
        public string Name { get; set; } = "";
    }

    public class Product
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public decimal Rank { get; set; }
        public int NextId { get; set; }
    }

    private sealed record Source(IQueryable<Owner> Owners, IQueryable<Product> Products);

    private sealed class Db(DbContextOptions<Db> options, string prefix) : DbContext(options)
    {
        public DbSet<Owner> Owners { get; set; } = null!;
        public DbSet<Product> Products { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Owner>(b =>
            {
                b.ToCollection(prefix + "Owners");
                b.Property(o => o.Id).ValueGeneratedNever();
                b.OwnsOne(o => o.Address);
                b.OwnsMany(o => o.Items, i =>
                {
                    i.Property(x => x.Quantity).HasElementName("qty");
                    i.Property(x => x.Grade).HasConversion<string>();
                    i.OwnsOne(x => x.Size);
                    i.OwnsMany(x => x.Parts);
                });
                b.HasMany(o => o.Refs).WithOne().HasForeignKey(r => r.OwnerId);
            });
            modelBuilder.Entity<Ref>(b =>
            {
                b.ToCollection(prefix + "Refs");
                b.Property(r => r.Id).ValueGeneratedNever();
                b.HasMany(r => r.Leaves).WithOne().HasForeignKey(l => l.RefId);
            });
            modelBuilder.Entity<Leaf>(b =>
            {
                b.ToCollection(prefix + "Leaves");
                b.Property(l => l.Id).ValueGeneratedNever();
            });
            modelBuilder.Entity<Product>(b =>
            {
                b.ToCollection(prefix + "Products");
                b.Property(p => p.Id).ValueGeneratedNever();
            });
        }
    }

    private sealed class IgnoreCacheKeyFactory : IModelCacheKeyFactory
    {
        private static int _count;

        public object Create(DbContext context, bool designTime) => Interlocked.Increment(ref _count);
    }
}
