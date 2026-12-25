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

using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using System.Linq.Expressions;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Reference navigations inside larger expressions: method calls, <c>||</c>, sort keys, aggregates, conditional projections, and comparisons
/// of navigations (#217). Each result is compared with the same query over objects, where a reference that is not there reads as null.
/// </summary>
public class JoinedNavigationExpressionTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    private static readonly string[] Names = ["Ann", "Cid"];
    private static readonly Customer Captured = new() { Id = 1 };
    private static bool _yes = true;
    private static bool _no = false;

    private static readonly Dictionary<string, (Func<Db, IEnumerable<object?>> Query, Func<List<Order>, IEnumerable<object?>> Expected)> Shapes = new()
    {
        // Method calls and computed values
        ["Where_nested_calls"] = Where(o => o.Where(x => x.Customer!.Name!.ToUpper().StartsWith("A")), x => x.Customer?.Name?.ToUpper().StartsWith("A") == true),
        ["Where_length"] = Where(o => o.Where(x => x.Customer!.Name!.Length > 2), x => x.Customer?.Name?.Length > 2),
        ["Where_length_two_levels"] = Where(o => o.Where(x => x.Customer!.Region!.Name!.Length > 2), x => x.Customer?.Region?.Name?.Length > 2),
        ["Where_concat"] = Where(o => o.Where(x => x.Customer!.Name + "x" == "Annx"), x => x.Customer?.Name + "x" == "Annx"),
        ["Where_coalesce"] = Where(o => o.Where(x => (x.Customer!.Name ?? "none") == "none"), x => (x.Customer?.Name ?? "none") == "none"),
        ["Where_coalesce_two_levels"] = Where(o => o.Where(x => (x.Customer!.Region!.Name ?? x.Customer.Name) == "Bob"), x => (x.Customer?.Region?.Name ?? x.Customer?.Name) == "Bob"),
        ["Where_modulo"] = Where(o => o.Where(x => x.Customer!.Rank % 2 == 0), x => x.Customer?.Rank % 2 == 0),
        ["Where_contains"] = Where(o => o.Where(x => Names.Contains(x.Customer!.Name)), x => Names.Contains(x.Customer?.Name)),
        ["Where_contains_two_levels"] = Where(o => o.Where(x => new[] { "North" }.Contains(x.Customer!.Region!.Name)), x => new[] { "North" }.Contains(x.Customer?.Region?.Name)),
        ["Where_embedded"] = Where(o => o.Where(x => x.Customer!.Address!.City == "Rome"), x => x.Customer?.Address?.City == "Rome"),
        ["Where_embedded_null"] = Where(o => o.Where(x => x.Customer!.Address!.City == null), x => x.Customer?.Address?.City == null),
        ["Where_embedded_two_levels"] = Where(o => o.Where(x => x.Customer!.Region!.Office!.City == "Oslo"), x => x.Customer?.Region?.Office?.City == "Oslo"),

        ["Where_nested_calls_false"] = Where(o => o.Where(x => x.Customer!.Name!.ToUpper().StartsWith("a")), x => x.Customer?.Name?.ToUpper().StartsWith("a") == true),
        ["Where_nested_calls_contains"] = Where(o => o.Where(x => x.Customer!.Name!.ToLower().Contains("n")), x => x.Customer?.Name?.ToLower().Contains("n") == true),
        ["Where_embedded_two_levels_null"] = Where(o => o.Where(x => x.Customer!.Region!.Office!.City == null), x => x.Customer?.Region?.Office?.City == null),
        ["Where_embedded_is_null"] = Where(o => o.Where(x => x.Customer!.Address == null), x => x.Customer?.Address == null),

        // Beside a condition that reads no document
        ["Where_flag_one_level"] = Where(o => o.Where(x => x.Customer!.Name == "Ann" && _yes), x => x.Customer?.Name == "Ann"),
        ["Where_flag_first"] = Where(o => o.Where(x => _yes && x.Customer!.Name == "Ann"), x => x.Customer?.Name == "Ann"),
        ["Where_flag_two_levels"] = Where(o => o.Where(x => x.Customer!.Region!.Name == "North" && _yes), x => x.Customer?.Region?.Name == "North"),
        ["Where_flag_two_levels_not_equal"] = Where(o => o.Where(x => x.Customer!.Region!.Name != "North" && _yes), x => x.Customer?.Region?.Name != "North"),
        ["Where_flag_two_levels_null"] = Where(o => o.Where(x => x.Customer!.Region!.Name == null && _yes), x => x.Customer?.Region?.Name == null),
        ["Where_flag_embedded"] = Where(o => o.Where(x => x.Customer!.Address!.City == "Rome" && _yes), x => x.Customer?.Address?.City == "Rome"),
        ["Where_flag_embedded_two_levels"] = Where(o => o.Where(x => x.Customer!.Region!.Office!.City == "Oslo" && _yes), x => x.Customer?.Region?.Office?.City == "Oslo"),
        ["Where_flag_across"] = Where(o => o.Where(x => x.Customer!.Rank < x.Total && _yes), x => x.Customer?.Rank < x.Total),
        ["Where_flag_root_embedded"] = Where(o => o.Where(x => x.Customer!.Rank < 5 && _yes && x.Ship!.City != "Rome"), x => x.Customer?.Rank < 5 && x.Ship?.City != "Rome"),
        ["Where_flag_false"] = Where(o => o.Where(x => x.Customer!.Region!.Name != "North" && _no || x.Id == 1), x => x.Id == 1),
        ["Where_flag_then_joined_filter"] = Where(o => o.Where(x => x.Ship!.City == null && _yes).Where(x => x.Customer!.Region!.Name == "North"), x => x.Ship?.City == null && x.Customer?.Region?.Name == "North"),
        ["Where_flag_paged"] = (db => db.Orders.OrderBy(x => x.Id).Take(4).Where(x => x.Customer!.Region!.Name == "North" && _yes).OrderBy(x => x.Id).Select(x => (object)x.Id), o => o.Take(4).Where(x => x.Customer?.Region?.Name == "North").Select(x => (object)x.Id)),
        ["Where_flag_joined"] = (db => db.Orders.Join(db.Orders, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Ship!.City == null && _yes && x.a.Ship!.City == null).Select(x => new { A = x.a.Id, B = x.b.Id }).AsEnumerable().Select(x => (object)$"{x.A}:{x.B}").Order(), o => o.Join(o, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Ship?.City == null && x.a.Ship?.City == null).Select(x => (object)$"{x.a.Id}:{x.b.Id}").Order()),

        // Arrays in a joined document
        ["Where_owned_collection_Any"] = Where(o => o.Where(x => x.Customer!.Contacts.Any(c => c.City == "Rome")), x => x.Customer?.Contacts.Any(c => c.City == "Rome") == true),
        ["Where_owned_collection_Any_null"] = Where(o => o.Where(x => x.Customer!.Contacts.Any(c => c.City == null)), x => x.Customer?.Contacts.Any(c => c.City == null) == true),
        ["Where_owned_collection_Count"] = Where(o => o.Where(x => x.Customer!.Contacts.Count > 1 || x.Total == 9), x => x.Customer?.Contacts.Count > 1 || x.Total == 9),
        ["Where_owned_collection_correlated"] = Where(o => o.Where(x => x.Total == 8 || x.Customer!.Contacts.Any(c => c.City == "Oslo")), x => x.Total == 8 || x.Customer?.Contacts.Any(c => c.City == "Oslo") == true),
        ["Where_owned_collection_two_levels"] = Where(o => o.Where(x => x.Customer!.Region!.Codes.Contains("n2")), x => x.Customer?.Region?.Codes.Contains("n2") == true),
        ["Where_list_Contains"] = Where(o => o.Where(x => x.Customer!.Codes.Contains("b")), x => x.Customer?.Codes.Contains("b") == true),
        ["Where_list_Count"] = Where(o => o.Where(x => x.Customer!.Codes.Count == 2), x => x.Customer?.Codes.Count == 2),
        ["OrderBy_list_Count"] = (db => db.Orders.Where(x => x.Customer != null).OrderBy(x => x.Customer!.Codes.Count).ThenBy(x => x.Id).Select(x => (object)x.Id), o => o.Where(x => x.Customer != null).OrderBy(x => x.Customer!.Codes.Count).ThenBy(x => x.Id).Select(x => (object)x.Id)),

        ["Where_list_index"] = Where(o => o.Where(x => x.Customer!.Codes[1] == "b"), x => x.Customer?.Codes.ElementAtOrDefault(1) == "b"),
        ["Where_list_index_null"] = Where(o => o.Where(x => x.Customer!.Codes[1] == null), x => x.Customer?.Codes.ElementAtOrDefault(1) == null),
        ["Where_list_index_two_levels"] = Where(o => o.Where(x => x.Customer!.Region!.Codes[1] == "n2" || x.Total == 9), x => x.Customer?.Region?.Codes.ElementAtOrDefault(1) == "n2" || x.Total == 9),
        ["Where_list_first_across"] = Where(o => o.Where(x => x.Customer!.Codes.First() == x.Label), x => x.Customer?.Codes.FirstOrDefault() == x.Label),
        ["Where_list_first_two_references"] = Where(o => o.Where(x => x.Customer!.Codes.First() == x.Other!.Codes.First()), x => x.Customer?.Codes.FirstOrDefault() == x.Other?.Codes.FirstOrDefault()),
        ["Where_list_Skip_Contains"] = Where(o => o.Where(x => x.Customer!.Codes.Skip(1).Contains("b") || x.Total == 9), x => x.Customer?.Codes.Skip(1).Contains("b") == true || x.Total == 9),
        ["Where_list_filtered_Count"] = Where(o => o.Where(x => x.Customer!.Codes.Count(c => c != "b") == 1 || x.Total == 9), x => x.Customer?.Codes.Count(c => c != "b") == 1 || x.Total == 9),
        ["Where_list_Any_across"] = Where(o => o.Where(x => x.Customer!.Codes.Any(c => c == "b") && x.Customer.Rank < x.Total), x => x.Customer?.Codes.Any(c => c == "b") == true && x.Customer.Rank < x.Total),
        ["Where_list_Contains_across"] = Where(o => o.Where(x => x.Customer!.Codes.Contains(x.Label!) || x.Total == 9), x => (x.Customer != null && x.Customer.Codes.Contains(x.Label!)) || x.Total == 9),
        ["Where_owned_collection_index"] = Where(o => o.Where(x => x.Customer!.Contacts[0].City == "Rome" || x.Total == 9), x => x.Customer?.Contacts.FirstOrDefault()?.City == "Rome" || x.Total == 9),
        ["Where_owned_collection_filtered_Count"] = Where(o => o.Where(x => x.Customer!.Contacts.Where(c => c.City != null).Count() == 1 || x.Total == 9), x => x.Customer?.Contacts.Count(c => c.City != null) == 1 || x.Total == 9),
        ["Where_owned_collection_Select_Contains"] = Where(o => o.Where(x => x.Customer!.Contacts.Select(c => c.City).Contains(x.Customer.Address!.City)), x => x.Customer != null && x.Customer.Contacts.Select(c => c.City).Contains(x.Customer.Address?.City)),
        ["OrderBy_list_first"] = (db => db.Orders.OrderBy(x => x.Customer!.Codes.First()).ThenBy(x => x.Id).Select(x => (object)x.Id), o => o.OrderBy(x => x.Customer?.Codes.FirstOrDefault(), StringComparer.Ordinal).ThenBy(x => x.Id).Select(x => (object)x.Id)),
        ["Select_list_items"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => new { x.Label, A = x.Customer!.Codes.FirstOrDefault(), B = x.Customer.Region!.Codes[1], C = x.Other!.Contacts[0].City }).AsEnumerable().Select(x => (object?)$"{x.Label}/{x.A}/{x.B}/{x.C}"), o => o.Select(x => (object?)$"{x.Label}/{x.Customer?.Codes.FirstOrDefault()}/{x.Customer?.Region?.Codes.ElementAtOrDefault(1)}/{x.Other?.Contacts.FirstOrDefault()?.City}")),
        ["Select_list_items_after_joined_filter"] = (db => db.Orders.Where(x => x.Customer!.Rank < 5 || x.Customer.Region!.Size == 7).OrderBy(x => x.Id).Select(x => x.Customer!.Codes.Last()), o => o.Where(x => x.Customer?.Rank < 5 || x.Customer?.Region?.Size == 7).Select(x => (object?)x.Customer!.Codes.LastOrDefault())),

        // Paging ahead of the first operator that reads a joined document
        ["Take_then_where"] = (db => db.Orders.OrderBy(x => x.Id).Take(4).Where(x => x.Customer!.Rank < x.Total).OrderBy(x => x.Id).Select(x => (object)x.Id), o => o.Take(4).Where(x => x.Customer?.Rank < x.Total).Select(x => (object)x.Id)),
        ["Take_then_where_null"] = (db => db.Orders.OrderBy(x => x.Id).Take(5).Where(x => x.Customer!.Name == null).OrderBy(x => x.Id).Select(x => (object)x.Id), o => o.Take(5).Where(x => x.Customer?.Name == null).Select(x => (object)x.Id)),
        ["Take_then_where_entity"] = (db => db.Orders.OrderByDescending(x => x.Id).Take(3).Where(x => x.Customer!.Name == "Ann" || x.Total == 9).ToList().Select(x => (object)x.Id), o => o.OrderByDescending(x => x.Id).Take(3).Where(x => x.Customer?.Name == "Ann" || x.Total == 9).Select(x => (object)x.Id)),
        ["Skip_take_then_where_two_levels"] = (db => db.Orders.OrderBy(x => x.Id).Skip(1).Take(6).Where(x => x.Customer!.Region!.Name == x.Label || x.Customer.Region.Name == null).OrderBy(x => x.Id).Select(x => (object)x.Id), o => o.Skip(1).Take(6).Where(x => x.Customer?.Region?.Name == x.Label || x.Customer?.Region?.Name == null).Select(x => (object)x.Id)),
        ["Take_then_where_then_take"] = (db => db.Orders.OrderBy(x => x.Id).Take(6).Where(x => x.Customer!.Rank > 1).OrderByDescending(x => x.Customer!.Rank).ThenBy(x => x.Id).Take(3).Select(x => (object)x.Id), o => o.Take(6).Where(x => x.Customer?.Rank > 1).OrderByDescending(x => x.Customer!.Rank).ThenBy(x => x.Id).Take(3).Select(x => (object)x.Id)),
        ["Take_then_where_projected_reference"] = (db => db.Orders.OrderBy(x => x.Id).Take(6).Where(x => x.Customer!.Rank > 1).OrderBy(x => x.Id).Select(x => new { x.Id, x.Customer, x.Other!.Name }).AsEnumerable().Select(x => (object)$"{x.Id}:{x.Customer!.Id}:{x.Name}"), o => o.Take(6).Where(x => x.Customer?.Rank > 1).Select(x => (object)$"{x.Id}:{x.Customer!.Id}:{x.Other?.Name}")),
        ["Take_then_where_count"] = One(db => db.Orders.OrderBy(x => x.Id).Take(4).Count(x => x.Customer!.Rank < x.Total), o => o.Take(4).Count(x => x.Customer?.Rank < x.Total)),
        ["Take_then_where_first"] = One(db => db.Orders.OrderByDescending(x => x.Id).Take(4).First(x => x.Customer!.Rank < 5).Id, o => o.OrderByDescending(x => x.Id).Take(4).First(x => x.Customer?.Rank < 5).Id),
        ["Take_then_multiplying_join_then_where"] = (db => db.Orders.OrderBy(x => x.Id).Take(3).Join(db.Orders, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id >= x.a.Id).OrderBy(x => x.a.Id).ThenBy(x => x.b.Id).Select(x => new { A = x.a.Id, B = x.b.Id }).AsEnumerable().Select(x => (object)$"{x.A}:{x.B}"), o => o.Take(3).Join(o, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id >= x.a.Id).OrderBy(x => x.a.Id).ThenBy(x => x.b.Id).Select(x => (object)$"{x.a.Id}:{x.b.Id}")),

        ["Reference_distinct"] = (db => db.Orders.Where(x => x.Customer!.Rank > 1).Select(x => x.Customer).Distinct().ToList().Select(x => (object)x!.Id).Order(), o => o.Where(x => x.Customer?.Rank > 1).Select(x => x.Customer).Distinct().Select(x => (object)x!.Id).Order()),
        ["Reference_distinct_unfiltered"] = (db => db.Orders.Select(x => x.Customer).Distinct().ToList().Select(x => (object?)x?.Id).OrderBy(x => x), o => o.Select(x => x.Customer).Distinct().Select(x => (object?)x?.Id).OrderBy(x => x)),

        // The joined entity has the root's own type
        ["Self_join_inner"] = (db => db.Orders.Join(db.Orders, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > x.a.Id).OrderBy(x => x.a.Id).ThenBy(x => x.b.Id).Select(x => x.b).ToList().Select(x => (object)$"{x.Id}:{x.Label}"), o => o.Join(o, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > x.a.Id).OrderBy(x => x.a.Id).ThenBy(x => x.b.Id).Select(x => (object)$"{x.b.Id}:{x.b.Label}")),
        ["Self_join_inner_unfiltered"] = (db => db.Orders.Join(db.Orders, a => a.Total, b => b.Id, (a, b) => b).ToList().Select(x => (object)x.Id).Order(), o => o.Join(o, a => a.Total, b => b.Id, (a, b) => (object)b.Id).Order()),
        ["Self_join_inner_first"] = One(db => db.Orders.Join(db.Orders, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > 1).OrderBy(x => x.a.Id).ThenBy(x => x.b.Id).Select(x => x.b).First().Id, o => 2),
        ["Self_join_inner_first_or_default"] = One(db => db.Orders.Join(db.Orders, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > x.a.Id).OrderBy(x => x.a.Id).Select(x => x.b).FirstOrDefault()?.Id, o => 2),
        ["Self_join_inner_single"] = One(db => db.Orders.Join(db.Orders, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id == 5 && x.a.Id == 4).Select(x => x.b).Single().Id, o => 5),
        ["Self_join_inner_distinct"] = (db => db.Orders.Join(db.Orders, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > x.a.Id).Select(x => x.b).Distinct().ToList().Select(x => (object)x.Id).Order(), o => o.Join(o, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > x.a.Id).Select(x => x.b).Distinct().Select(x => (object)x.Id).Order()),
        ["Self_join_outer"] = (db => db.Orders.Join(db.Orders, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > x.a.Id).Select(x => x.a).ToList().Select(x => (object)x.Id).Order(), o => o.Join(o, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > x.a.Id).Select(x => (object)x.a.Id).Order()),
        ["Self_reference"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => x.Previous).ToList().Select(x => (object?)x?.Id), o => o.Select(x => (object?)x.Previous?.Id)),
        ["Self_reference_first"] = One(db => db.Orders.Where(x => x.Previous != null && x.Previous.Id < x.Id).OrderBy(x => x.Id).Select(x => x.Previous).First()!.Id, o => 1),
        ["Self_reference_filtered"] = (db => db.Orders.Where(x => x.Previous!.Total >= x.Total).OrderBy(x => x.Id).Select(x => x.Previous).ToList().Select(x => (object?)x?.Id), o => o.Where(x => x.Previous?.Total >= x.Total).Select(x => (object?)x.Previous!.Id)),
        ["Self_reference_paged"] = (db => db.Orders.OrderBy(x => x.Id).Skip(2).Take(4).Select(x => x.Previous).ToList().Select(x => (object?)x?.Id), o => o.Skip(2).Take(4).Select(x => (object?)x.Previous?.Id)),
        ["Self_reference_owned"] = (db => db.Orders.Where(x => x.Previous != null).OrderBy(x => x.Id).Select(x => x.Previous).ToList().Select(x => (object?)$"{x!.Id}:{x.Ship?.City}"), o => o.Where(x => x.Previous != null).Select(x => (object?)$"{x.Previous!.Id}:{x.Previous.Ship?.City}")),

        // Bits and flags
        ["Where_bits_zero"] = Where(o => o.Where(x => (x.Customer!.Rank & 1) == 0), x => (x.Customer?.Rank & 1) == 0),
        ["Where_bits_not_zero"] = Where(o => o.Where(x => (x.Customer!.Rank & 1) != 0), x => (x.Customer?.Rank & 1) != 0),
        ["Where_bits_across"] = Where(o => o.Where(x => (x.Customer!.Rank & x.Total) == x.Total || (x.Customer.Region!.Size | 1) == x.Total), x => (x.Customer?.Rank & x.Total) == x.Total || (x.Customer?.Region?.Size | 1) == x.Total),
        ["Where_bits_two_levels"] = Where(o => o.Where(x => (x.Customer!.Region!.Size & 3) == 3 || x.Total == 9), x => (x.Customer?.Region?.Size & 3) == 3 || x.Total == 9),
        ["Where_flag"] = Where(o => o.Where(x => x.Customer!.Kind.HasFlag(Kinds.B)), x => x.Customer?.Kind.HasFlag(Kinds.B) == true),
        ["Where_flag_or"] = Where(o => o.Where(x => x.Customer!.Kind.HasFlag(Kinds.B) || x.Total == 9), x => x.Customer?.Kind.HasFlag(Kinds.B) == true || x.Total == 9),
        ["Where_flag_across"] = Where(o => o.Where(x => x.Customer!.Kind.HasFlag(x.Wanted)), x => x.Customer?.Kind.HasFlag(x.Wanted) == true),
        ["Where_flag_from_reference"] = Where(o => o.Where(x => x.Wanted.HasFlag(x.Customer!.Kind)), x => x.Customer != null && x.Wanted.HasFlag(x.Customer.Kind)),
        ["Where_flag_two_references"] = Where(o => o.Where(x => x.Customer!.Kind.HasFlag(x.Other!.Kind)), x => x.Customer != null && x.Other != null && x.Customer.Kind.HasFlag(x.Other.Kind)),
        ["Where_enum_mask_across"] = Where(o => o.Where(x => (x.Customer!.Kind & x.Wanted) == Kinds.B), x => (x.Customer?.Kind & x.Wanted) == Kinds.B),
        ["Where_enum_mask_across_none"] = Where(o => o.Where(x => (x.Customer!.Kind & x.Wanted) == Kinds.None), x => (x.Customer?.Kind & x.Wanted) == Kinds.None),
        ["Select_bits_across"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => new { V = (int?)(x.Customer!.Rank & x.Total) }).AsEnumerable().Select(x => (object?)x.V), o => o.Select(x => (object?)(x.Customer?.Rank & x.Total))),
        ["OrderBy_bits_across"] = (db => db.Orders.Where(x => x.Customer != null).OrderBy(x => x.Customer!.Rank ^ x.Total).ThenBy(x => x.Id).Select(x => (object)x.Id), o => o.Where(x => x.Customer != null).OrderBy(x => x.Customer!.Rank ^ x.Total).ThenBy(x => x.Id).Select(x => (object)x.Id)),

        // Several joins to one entity type, also the root's
        ["Select_previous_previous"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => x.Previous!.Previous).AsEnumerable().Select(x => (object?)x?.Id), o => o.Select(x => (object?)x.Previous?.Previous?.Id)),
        ["Select_previous_previous_in_a_row"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => new { x.Id, P = x.Previous!.Previous }).AsEnumerable().Select(x => (object?)$"{x.Id}:{x.P?.Id}"), o => o.Select(x => (object?)$"{x.Id}:{x.Previous?.Previous?.Id}")),
        ["Select_previous_previous_label"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => x.Previous!.Previous!.Label), o => o.Select(x => (object?)x.Previous?.Previous?.Label)),
        ["Where_previous_previous"] = Where(o => o.Where(x => x.Previous!.Previous!.Total == x.Total || x.Previous.Total == 5), x => x.Previous?.Previous?.Total == x.Total || x.Previous?.Total == 5),
        ["Where_previous_previous_entity"] = Where(o => o.Where(x => x.Previous!.Previous == null), x => x.Previous?.Previous == null),
        ["Select_other_region"] = (db => db.Orders.Where(x => x.Customer!.Region!.Name == null).OrderBy(x => x.Id).Select(x => x.Other!.Region).AsEnumerable().Select(x => (object?)x?.Id), o => o.Where(x => x.Customer?.Region?.Name == null).Select(x => (object?)x.Other?.Region?.Id)),
        ["Select_region_parent"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => x.Customer!.Region!.Parent).AsEnumerable().Select(x => (object?)x?.Id), o => o.Select(x => (object?)x.Customer?.Region?.Parent?.Id)),
        ["Select_region_parent_name"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => (object)(x.Customer!.Region!.Parent!.Size + x.Customer.Region.Size == 7)), o => o.Select(x => (object?)(x.Customer?.Region?.Parent?.Size + x.Customer?.Region?.Size == 7))),
        ["Join_twice_last"] = Joined((a, b, c) => c, (a, b, c) => c),
        ["Join_twice_middle"] = Joined((a, b, c) => b, (a, b, c) => b),
        ["Join_twice_first"] = Joined((a, b, c) => a, (a, b, c) => a),

        // Values of the root beside, or instead of, joined ones
        ["Select_root_values_beside_joined"] = (db => db.Orders.Where(x => x.Customer!.Rank > 1).OrderBy(x => x.Id).Select(x => new { x.Ship!.City, C = x.Customer!.Name, T = x.Total + 1 }).AsEnumerable().Select(x => (object?)$"{x.City}/{x.C}/{x.T}"), o => o.Where(x => x.Customer?.Rank > 1).Select(x => (object?)$"{x.Ship?.City}/{x.Customer?.Name}/{x.Total + 1}")),
        ["Select_root_value_after_joined_filter"] = (db => db.Orders.Where(x => x.Customer!.Rank > 1).OrderBy(x => x.Id).Select(x => x.Total > 4 ? x.Ship!.City : "small"), o => o.Where(x => x.Customer?.Rank > 1).Select(x => (object?)(x.Total > 4 ? x.Ship?.City : "small"))),
        ["Join_null_check"] = (db => db.Orders.Join(db.Orders, a => a.PreviousId, b => (int?)b.Id, (a, b) => new { a, b }).OrderBy(x => x.a.Id).Select(x => x.b != null ? x.b.Label : "none"), o => o.Where(x => x.Previous != null).Select(x => (object?)x.Previous!.Label)),
        ["Join_where_null"] = (db => db.Orders.Join(db.Orders, a => a.PreviousId, b => (int?)b.Id, (a, b) => new { a, b }).Where(x => x.b == null || x.a.Total > 7).Select(x => (object)x.a.Id), o => o.Where(x => x.Previous != null && x.Total > 7).Select(x => (object?)x.Id)),

        // Logical operators
        ["Where_or_inner_and_nested"] = Where(o => o.Where(x => x.Customer!.Rank == 9 || x.Customer.Region!.Name == "North"), x => x.Customer?.Rank == 9 || x.Customer?.Region?.Name == "North"),
        ["Where_or_root_and_inner"] = Where(o => o.Where(x => x.Total == 5 || x.Customer!.Rank == 9), x => x.Total == 5 || x.Customer?.Rank == 9),
        ["Where_or_not_equal"] = Where(o => o.Where(x => x.Total == 5 || x.Customer!.Rank != 9), x => x.Total == 5 || x.Customer?.Rank != 9),
        ["Where_or_null_check"] = Where(o => o.Where(x => x.Customer == null || x.Customer.Rank > 3), x => x.Customer == null || x.Customer.Rank > 3),
        ["Where_or_null_check_two_levels"] = Where(o => o.Where(x => x.Customer!.Region == null || x.Customer.Region.Name == "North"), x => x.Customer?.Region == null || x.Customer.Region.Name == "North"),
        ["Where_not_or"] = Where(o => o.Where(x => !(x.Customer!.Rank == 9 || x.Customer.Region!.Name == "North")), x => !(x.Customer?.Rank == 9 || x.Customer?.Region?.Name == "North")),
        ["Where_not_null_check"] = Where(o => o.Where(x => !(x.Customer == null)), x => x.Customer != null),
        ["Where_or_two_references"] = Where(o => o.Where(x => x.Customer!.Rank == 9 || x.Other!.Rank == 9), x => x.Customer?.Rank == 9 || x.Other?.Rank == 9),
        ["Where_and_or"] = Where(o => o.Where(x => (x.Total > 3 && x.Customer!.Rank < 5) || x.Customer!.Name == null), x => (x.Total > 3 && x.Customer?.Rank < 5) || x.Customer?.Name == null),
        ["Where_bool"] = Where(o => o.Where(x => x.Customer!.Active || x.Total == 5), x => x.Customer?.Active == true || x.Total == 5),
        ["Where_conditional"] = Where(o => o.Where(x => (x.Customer != null ? x.Customer.Name : "none") == "none"), x => (x.Customer != null ? x.Customer.Name : "none") == "none"),

        // Across documents
        ["Where_inner_equals_root"] = Where(o => o.Where(x => x.Customer!.Name == x.Label), x => x.Customer?.Name == x.Label),
        ["Where_inner_equals_root_two_levels"] = Where(o => o.Where(x => x.Customer!.Region!.Name == x.Label), x => x.Customer?.Region?.Name == x.Label),
        ["Where_inner_less_than_root"] = Where(o => o.Where(x => x.Customer!.Rank < x.Total), x => x.Customer?.Rank < x.Total),
        ["Where_inner_less_than_root_two_levels"] = Where(o => o.Where(x => x.Customer!.Region!.Size < x.Total), x => x.Customer?.Region?.Size < x.Total),
        ["Where_two_references"] = Where(o => o.Where(x => x.Customer!.Name == x.Other!.Name), x => x.Customer?.Name == x.Other?.Name),
        ["Where_two_references_not_equal"] = Where(o => o.Where(x => x.Customer!.Name != x.Other!.Name), x => x.Customer?.Name != x.Other?.Name),
        ["Where_two_references_less_than"] = Where(o => o.Where(x => x.Customer!.Rank < x.Other!.Rank), x => x.Customer?.Rank < x.Other?.Rank),

        // Navigations compared
        ["Where_navigation_equals_navigation"] = Where(o => o.Where(x => x.Customer == x.Other), x => x.Customer?.Id == x.Other?.Id),
        ["Where_navigation_not_equal_navigation"] = Where(o => o.Where(x => x.Customer != x.Other), x => x.Customer?.Id != x.Other?.Id),
        ["Where_navigation_equals_navigation_two_levels"] = Where(o => o.Where(x => x.Customer!.Region == x.Other!.Region), x => x.Customer?.Region?.Id == x.Other?.Region?.Id),
        ["Where_navigation_equals_new"] = Where(o => o.Where(x => x.Customer == new Customer { Id = 1 }), x => x.Customer?.Id == 1),
        ["Where_navigation_equals_captured"] = Where(o => o.Where(x => x.Customer == Captured), x => x.Customer?.Id == 1),
        ["Where_navigation_not_equal_captured"] = Where(o => o.Where(x => x.Customer != Captured), x => x.Customer?.Id != 1),
        ["Where_navigation_two_levels_equals_new"] = Where(o => o.Where(x => x.Customer!.Region == new Region { Id = 1 }), x => x.Customer?.Region?.Id == 1),

        // Sort keys
        ["OrderBy_two_levels"] = (db => db.Orders.OrderBy(x => x.Customer!.Region!.Name).ThenBy(x => x.Id).Select(x => (object)x.Id), o => o.OrderBy(x => x.Customer?.Region?.Name).ThenBy(x => x.Id).Select(x => (object)x.Id)),
        ["OrderBy_descending_two_levels"] = (db => db.Orders.OrderByDescending(x => x.Customer!.Region!.Name).ThenByDescending(x => x.Id).Select(x => (object)x.Id), o => o.OrderByDescending(x => x.Customer?.Region?.Name).ThenByDescending(x => x.Id).Select(x => (object)x.Id)),
        ["OrderBy_root_then_two_levels"] = (db => db.Orders.OrderBy(x => x.Total).ThenBy(x => x.Customer!.Region!.Name).ThenBy(x => x.Id).Select(x => (object)x.Id), o => o.OrderBy(x => x.Total).ThenBy(x => x.Customer?.Region?.Name).ThenBy(x => x.Id).Select(x => (object)x.Id)),
        ["OrderBy_computed"] = (db => db.Orders.OrderBy(x => x.Customer!.Rank + x.Total).ThenBy(x => x.Id).Select(x => (object)x.Id), o => o.OrderBy(x => x.Customer?.Rank + x.Total).ThenBy(x => x.Id).Select(x => (object)x.Id)),
        ["OrderBy_length"] = (db => db.Orders.OrderBy(x => x.Customer!.Name!.Length).ThenBy(x => x.Id).Select(x => (object)x.Id), o => o.OrderBy(x => x.Customer?.Name?.Length).ThenBy(x => x.Id).Select(x => (object)x.Id)),
        ["OrderBy_null_check"] = (db => db.Orders.OrderBy(x => x.Customer == null).ThenBy(x => x.Id).Select(x => (object)x.Id), o => o.OrderBy(x => x.Customer == null).ThenBy(x => x.Id).Select(x => (object)x.Id)),
        ["OrderBy_two_levels_paged"] = (db => db.Orders.OrderBy(x => x.Customer!.Region!.Name).ThenBy(x => x.Id).Skip(1).Take(3).Select(x => (object)x.Id), o => o.OrderBy(x => x.Customer?.Region?.Name).ThenBy(x => x.Id).Skip(1).Take(3).Select(x => (object)x.Id)),
        ["OrderBy_Select_First"] = One(db => db.Orders.OrderByDescending(x => x.Customer!.Rank).Select(x => (int?)x.Customer!.Rank).First(), o => o.OrderByDescending(x => x.Customer?.Rank).Select(x => x.Customer?.Rank).First()),
        ["OrderBy_Select_First_null"] = One(db => db.Orders.OrderBy(x => x.Customer!.Rank).Select(x => (int?)x.Customer!.Rank).First(), o => o.OrderBy(x => x.Customer?.Rank).Select(x => x.Customer?.Rank).First()),

        // Aggregates
        ["Sum"] = One(db => db.Orders.Sum(x => (int?)x.Customer!.Rank), o => o.Sum(x => x.Customer?.Rank)),
        ["Sum_two_levels"] = One(db => db.Orders.Sum(x => (int?)x.Customer!.Region!.Size), o => o.Sum(x => x.Customer?.Region?.Size)),
        ["Sum_computed"] = One(db => db.Orders.Sum(x => (int?)x.Customer!.Rank * x.Total), o => o.Sum(x => x.Customer?.Rank * x.Total)),
        ["Max"] = One(db => db.Orders.Max(x => (int?)x.Customer!.Rank), o => o.Max(x => x.Customer?.Rank)),
        ["Max_string"] = One(db => db.Orders.Max(x => x.Customer!.Name), o => o.Max(x => x.Customer?.Name)),
        ["Min"] = One(db => db.Orders.Min(x => (int?)x.Customer!.Rank), o => o.Min(x => x.Customer?.Rank)),
        ["Average"] = One(db => db.Orders.Average(x => (int?)x.Customer!.Rank), o => o.Average(x => x.Customer?.Rank)),
        ["Average_of_select"] = One(db => db.Orders.Select(x => (int?)x.Customer!.Rank).Average(), o => o.Average(x => x.Customer?.Rank)),
        ["Max_nullable_none"] = One(db => db.Orders.Where(x => x.Customer == null).Max(x => x.Customer!.Bonus), o => o.Where(x => x.Customer == null).Max(x => x.Customer?.Bonus)),
        ["Count_predicate"] = One(db => db.Orders.Count(x => x.Customer!.Rank == 9 || x.Total == 5), o => o.Count(x => x.Customer?.Rank == 9 || x.Total == 5)),
        ["Any_predicate"] = One(db => db.Orders.Any(x => x.Customer!.Region!.Name == "North"), o => o.Any(x => x.Customer?.Region?.Name == "North")),
        ["All_predicate"] = One(db => db.Orders.All(x => x.Customer!.Rank > 0), o => o.All(x => x.Customer?.Rank > 0)),
        ["All_predicate_true"] = One(db => db.Orders.All(x => x.Customer == null || x.Customer.Rank > 0), o => o.All(x => x.Customer == null || x.Customer.Rank > 0)),
        ["Filtered_sum"] = One(db => db.Orders.Where(x => x.Customer!.Name != null).Sum(x => (int?)x.Customer!.Rank), o => o.Where(x => x.Customer?.Name != null).Sum(x => x.Customer?.Rank)),
        ["Paged_sum"] = One(db => db.Orders.OrderBy(x => x.Id).Take(2).Sum(x => (int?)x.Customer!.Rank), o => o.OrderBy(x => x.Id).Take(2).Sum(x => x.Customer?.Rank)),

        // Projections
        ["Select_conditional_object"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => new { x.Id, C = x.Customer == null ? null : new { x.Customer.Rank } }).ToList().Select(x => (object)$"{x.Id}:{x.C?.Rank}"), o => o.Select(x => (object)$"{x.Id}:{x.Customer?.Rank}")),
        ["Select_conditional_dto"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => x.Customer == null ? null : new Dto { Key = x.Customer.Id, Text = x.Customer.Name }).ToList().Select(x => (object)$"{x?.Key}:{x?.Text}"), o => o.Select(x => (object)$"{x.Customer?.Id}:{x.Customer?.Name}")),
        ["Select_conditional_dto_two_levels"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => x.Customer!.Region == null ? null : new Dto { Key = x.Customer.Region.Id, Text = x.Customer.Region.Name }).ToList().Select(x => (object)$"{x?.Key}:{x?.Text}"), o => o.Select(x => (object)$"{x.Customer?.Region?.Id}:{x.Customer?.Region?.Name}")),
        ["Select_conditionals"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => x.Customer == null ? "none" : x.Customer.Region == null ? "no region" : x.Customer.Region.Name).ToList(), o => o.Select(x => x.Customer == null ? "none" : x.Customer.Region == null ? "no region" : x.Customer.Region.Name)),
        ["Select_conditional_member"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => new { x.Id, C = x.Total > 3 ? x.Customer!.Name : x.Other!.Name }).ToList().Select(x => (object)$"{x.Id}:{x.C}"), o => o.Select(x => (object)$"{x.Id}:{(x.Total > 3 ? x.Customer?.Name : x.Other?.Name)}")),
        ["Select_computed_across"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => new { x.Id, S = x.Label + "/" + x.Customer!.Region!.Name }).ToList().Select(x => (object)$"{x.Id}:{x.S}"), o => o.Select(x => (object)$"{x.Id}:{x.Label + "/" + x.Customer?.Region?.Name}")),
        ["Select_comparison"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => new { x.Id, S = x.Customer!.Name == x.Other!.Name }).ToList().Select(x => (object)$"{x.Id}:{x.S}"), o => o.Select(x => (object)$"{x.Id}:{x.Customer?.Name == x.Other?.Name}")),
        ["Select_nested_reference"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => x.Customer!.Region).ToList().Select(x => (object?)x?.Name), o => o.Select(x => (object?)x.Customer?.Region?.Name)),
        ["Select_nested_reference_no_tracking"] = (db => db.Orders.AsNoTracking().OrderBy(x => x.Id).Select(x => x.Customer!.Region).ToList().Select(x => (object?)x?.Name), o => o.Select(x => (object?)x.Customer?.Region?.Name)),
        ["Select_embedded_value_two_levels"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => x.Customer!.Region!.Office!.City).ToList(), o => o.Select(x => x.Customer?.Region?.Office?.City)),
        ["Select_dto_filtered"] = (db => db.Orders.Select(x => new Dto { Key = x.Id, Text = x.Customer!.Name }).Where(x => x.Text == "Ann" || x.Text == null).OrderBy(x => x.Key).ToList().Select(x => (object)$"{x.Key}:{x.Text}"), o => o.Where(x => x.Customer?.Name is "Ann" or null).Select(x => (object)$"{x.Id}:{x.Customer?.Name}")),

        ["Select_nested_reference_with_its_owned"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => x.Customer!.Region).ToList().Select(x => (object?)x?.Office?.City), o => o.Select(x => (object?)x.Customer?.Region?.Office?.City)),
        ["Select_nested_reference_paged"] = (db => db.Orders.OrderBy(x => x.Id).Skip(3).Take(3).Select(x => x.Customer!.Region).ToList().Select(x => (object?)x?.Name), o => o.Skip(3).Take(3).Select(x => (object?)x.Customer?.Region?.Name)),
        ["Select_nested_reference_then_Take"] = (db => db.Orders.OrderByDescending(x => x.Customer!.Region!.Id).ThenBy(x => x.Id).Select(x => x.Customer!.Region).Take(3).ToList().Select(x => (object?)x?.Name), o => o.OrderByDescending(x => x.Customer?.Region?.Id).ThenBy(x => x.Id).Take(3).Select(x => (object?)x.Customer?.Region?.Name)),
        ["Select_nested_reference_First"] = One(db => db.Orders.OrderBy(x => x.Id).Select(x => x.Customer!.Region).First()!.Name, o => o.Select(x => x.Customer?.Region).First()!.Name),
        ["Select_nested_reference_Count"] = One(db => db.Orders.Select(x => x.Customer!.Region).Count(), o => o.Count),
        ["Select_nested_reference_Count_not_null"] = One(db => db.Orders.Select(x => x.Customer!.Region).Count(x => x != null), o => o.Count(x => x.Customer?.Region != null)),
        ["Select_nested_reference_Where"] = (db => db.Orders.Select(x => x.Customer!.Region).Where(x => x!.Name == "North").ToList().Select(x => (object?)x!.Name), o => o.Select(x => x.Customer?.Region).Where(x => x?.Name == "North").Select(x => (object?)x!.Name)),
        ["Select_nested_reference_Distinct"] = (db => db.Orders.Select(x => x.Customer!.Region).Distinct().ToList().Select(x => x?.Id).Order().Select(x => (object?)x), o => o.Select(x => x.Customer?.Region?.Id).Distinct().Order().Select(x => (object?)x)),

        // Contains over a projected navigation
        ["Contains_null_parameter"] = One(db => { Customer? none = null; return db.Orders.Select(x => x.Customer).Contains(none); }, o => o.Select(x => x.Customer).Contains(null)),
        ["Contains_null_absent"] = One(db => db.Orders.Where(x => x.Total == 8).Select(x => x.Customer).Contains(null), o => false),
        ["Contains_captured_two_levels"] = One(db => { var region = new Region { Id = 2 }; return db.Orders.Select(x => x.Customer!.Region).Contains(region); }, o => o.Any(x => x.Customer?.Region?.Id == 2)),
        ["Contains_paged"] = One(db => db.Orders.OrderBy(x => x.Id).Skip(1).Take(2).Select(x => x.Customer).Contains(Captured), o => o.Skip(1).Take(2).Any(x => x.Customer?.Id == 1)),
        ["Contains_null"] = One(db => db.Orders.Select(x => x.Customer).Contains(null), o => o.Select(x => x.Customer).Contains(null)),
        ["Contains_null_two_levels"] = One(db => db.Orders.Select(x => x.Customer!.Region).Contains(null), o => o.Select(x => x.Customer?.Region).Contains(null)),
        ["Contains_captured"] = One(db => db.Orders.Select(x => x.Customer).Contains(Captured), o => o.Any(x => x.Customer?.Id == 1)),
        ["Contains_absent"] = One(db => db.Orders.Where(x => x.Total == 5).Select(x => x.Customer).Contains(Captured), o => o.Where(x => x.Total == 5).Any(x => x.Customer?.Id == 1)),

        // A conditional construction inside another one
        ["Select_dto_in_dto"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => new Outer { Key = x.Id, Inner = x.Customer == null ? null : new IdDto { Id = x.Customer.Id, Text = x.Customer.Name } }).ToList().Select(ShowOuter), o => o.Select(x => ShowOuter(new Outer { Key = x.Id, Inner = x.Customer == null ? null : new IdDto { Id = x.Customer.Id, Text = x.Customer.Name } }))),
        ["Select_dto_in_dto_not_null"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => new Outer { Key = x.Id, Inner = x.Customer != null ? new IdDto { Id = x.Customer.Id, Text = x.Customer.Name } : null }).ToList().Select(ShowOuter), o => o.Select(x => ShowOuter(new Outer { Key = x.Id, Inner = x.Customer != null ? new IdDto { Id = x.Customer.Id, Text = x.Customer.Name } : null }))),
        ["Select_dto_in_dto_ordered_by_it"] = (db => db.Orders.Select(x => new Outer { Key = x.Id, Inner = x.Customer == null ? null : new IdDto { Id = x.Customer.Id, Text = x.Customer.Name } }).OrderBy(x => x.Inner!.Text).ThenBy(x => x.Key).ToList().Select(ShowOuter), o => o.OrderBy(x => x.Customer?.Name).ThenBy(x => x.Id).Select(x => ShowOuter(new Outer { Key = x.Id, Inner = x.Customer == null ? null : new IdDto { Id = x.Customer.Id, Text = x.Customer.Name } }))),
        ["Select_empty_dto_in_dto"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => new Outer { Key = x.Id, Text = x.Other == null ? null : x.Other.Name, Inner = x.Customer == null ? null : new IdDto() }).ToList().Select(ShowOuter), o => o.Select(x => ShowOuter(new Outer { Key = x.Id, Text = x.Other?.Name, Inner = x.Customer == null ? null : new IdDto() }))),
        ["Select_dto_in_dto_two_levels"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => new Outer { Key = x.Id, Inner = x.Customer!.Region == null ? null : new IdDto { Id = x.Customer.Region.Id, Text = x.Customer.Region.Name } }).ToList().Select(ShowOuter), o => o.Select(x => ShowOuter(new Outer { Key = x.Id, Inner = x.Customer?.Region == null ? null : new IdDto { Id = x.Customer.Region.Id, Text = x.Customer.Region.Name } }))),
        ["Select_id_dto"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => x.Customer == null ? null : new IdDto { Id = x.Customer.Id, Text = x.Customer.Name }).ToList().Select(ShowId), o => o.Select(x => ShowId(x.Customer == null ? null : new IdDto { Id = x.Customer.Id, Text = x.Customer.Name }))),
        ["Select_id_dto_two_levels"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => x.Customer!.Region == null ? new IdDto { Id = x.Id } : new IdDto { Id = x.Customer.Region.Id, Text = x.Customer.Name + x.Label }).ToList().Select(ShowId), o => o.Select(x => ShowId(x.Customer?.Region == null ? new IdDto { Id = x.Id } : new IdDto { Id = x.Customer.Region.Id, Text = x.Customer.Name + x.Label }))),
        ["Select_id_dto_parameter"] = (db => { var text = "p"; var id = 1; return db.Orders.OrderBy(x => x.Id).Select(x => new { x.Id, D = x.Customer == null || x.Customer.Id == id ? new IdDto { Id = id, Text = text } : new IdDto { Id = x.Customer.Rank } }).ToList().Select(x => (object?)$"{x.Id}:{ShowId(x.D)}"); }, o => o.Select(x => (object?)$"{x.Id}:{ShowId(x.Customer == null || x.Customer.Id == 1 ? new IdDto { Id = 1, Text = "p" } : new IdDto { Id = x.Customer.Rank })}")),
        ["Select_id_dto_nested"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => new { x.Id, D = x.Customer == null ? null : new { I = x.Customer.Region == null ? null : new IdDto { Id = x.Customer.Region.Id, Text = x.Customer.Region.Name }, x.Label } }).ToList().Select(x => (object?)$"{x.Id}:{x.D?.Label}:{ShowId(x.D?.I)}"), o => o.Select(x => (object?)$"{x.Id}:{(x.Customer == null ? null : x.Label)}:{ShowId(x.Customer?.Region == null ? null : new IdDto { Id = x.Customer.Region.Id, Text = x.Customer.Region.Name })}")),
        ["Select_construction_two_levels"] = (db => db.Orders.OrderBy(x => x.Id).Select(x => new { x.Id, D = new { x.Customer!.Region!.Name, C = x.Customer.Name, L = x.Label } }).ToList().Select(x => (object?)$"{x.Id}:{x.D.Name}/{x.D.C}/{x.D.L}"), o => o.Select(x => (object?)$"{x.Id}:{x.Customer?.Region?.Name}/{x.Customer?.Name}/{x.Label}")),
        ["Select_id_dto_paged_count"] = One(db => db.Orders.Select(x => x.Customer == null ? null : new IdDto { Id = x.Customer.Id }).Take(5).Count(), o => 5),

        // A member of a conditional reference, `as` a nullable type, and an instance without a key
        ["Where_conditional_reference_member"] = Where(o => o.Where(x => (x.Customer != null ? x.Customer : x.Other)!.Name == "Ann"), x => (x.Customer ?? x.Other)?.Name == "Ann"),
        ["Where_conditional_reference_member_not_equal"] = Where(o => o.Where(x => (x.Customer != null ? x.Customer : x.Other)!.Name != "Ann"), x => (x.Customer ?? x.Other)?.Name != "Ann"),
        ["Where_as_nullable"] = Where(o => o.Where(x => x.Total + 4 == (x.Customer!.Rank as int?)), x => x.Total + 4 == x.Customer?.Rank),
        ["Sum_as_nullable"] = One(db => db.Orders.Sum(x => x.Customer!.Rank as int?), o => o.Sum(x => x.Customer?.Rank)),
        ["Sum_root_as_nullable"] = One(db => db.Orders.Select(x => x.Total as int?).Sum(), o => o.Sum(x => x.Total as int?)),
        ["Where_navigation_equals_empty_new"] = Where(o => o.Where(x => x.Customer == new Customer()), x => false),

        // After paging
        ["Paged_filtered_root_value"] = (db => db.Orders.Where(x => x.Customer!.Region!.Name == "North" || x.Customer.Region.Name == null).OrderBy(x => x.CustomerId).ThenBy(x => x.Id).Skip(1).Take(4).Select(x => x.Label), o => o.Where(x => x.Customer?.Region?.Name is "North" or null).OrderBy(x => x.Customer?.Id).ThenBy(x => x.Id).Skip(1).Take(4).Select(x => (object?)x.Label)),
        ["Paged_projected_reference_value"] = (db => db.Orders.Select(x => new { x.Customer, x.Id, name = x.Label }).OrderBy(x => x.Customer!.Id).ThenBy(x => x.Id).Take(5).Select(x => x.Customer!.Name), o => o.OrderBy(x => x.Customer?.Id).ThenBy(x => x.Id).Take(5).Select(x => (object?)x.Customer?.Name)),
        ["Paged_reference_then_its_value"] = (db => db.Orders.Where(x => x.Total != 8).Select(x => x.Customer).OrderBy(x => x!.Id).Take(7).Select(x => x!.Name), o => o.Where(x => x.Total != 8).Select(x => x.Customer).OrderBy(x => x?.Id).Take(7).Select(x => (object?)x?.Name)),
        ["Paged_reference_then_a_reference_of_it"] = (db => db.Orders.Where(x => x.Total != 8).Select(x => x.Customer).OrderBy(x => x!.Id).Take(5).Select(x => x!.Region!.Name), o => o.Where(x => x.Total != 8).Select(x => x.Customer).OrderBy(x => x?.Id).Take(5).Select(x => (object?)x?.Region?.Name)),
        ["Paged_join_then_first_entity_value"] = (db => (from o in db.Orders join p in db.Orders on o.PreviousId equals p.Id join q in db.Orders on p.PreviousId equals q.Id select new { o, p }).OrderBy(x => x.p.Id).Take(3).Select(x => x.o.Label), o => o.Where(x => x.Previous?.Previous != null).OrderBy(x => x.Previous!.Id).Take(3).Select(x => (object?)x.Label)),
        ["Paged_join_then_middle_entity_value"] = (db => (from o in db.Orders join p in db.Orders on o.PreviousId equals p.Id join q in db.Orders on p.PreviousId equals q.Id select p).OrderBy(x => x.Id).Take(3).Select(x => x.Label), o => o.Where(x => x.Previous?.Previous != null).Select(x => x.Previous!).OrderBy(x => x.Id).Take(3).Select(x => (object?)x.Label)),
        ["Sorted_paged_then_sorted_by_joined"] = (db => db.Orders.OrderByDescending(x => x.Id).Where(x => x.Customer!.Rank > 1).Take(2).OrderBy(x => x.Customer!.Rank).Select(x => (object)x.Id), o => o.OrderByDescending(x => x.Id).Where(x => x.Customer?.Rank > 1).Take(2).OrderBy(x => x.Customer?.Rank).Select(x => (object?)x.Id)),
        ["Paged_reference_First"] = One(db => db.Orders.Select(x => x.Customer).Where(x => x != null).OrderBy(x => x!.Id).First()!.Id, o => 1),
        ["Paged_reference_First_descending"] = One(db => db.Orders.Select(x => x.Customer).Where(x => x!.Name != null).OrderByDescending(x => x!.Id).First()!.Id, o => 2),
        ["Paged_between_multiplying_joins"] = (db => (from o in db.Orders join p in db.Orders on o.Total equals p.Total select new { o, p }).OrderBy(x => x.o.Id).ThenBy(x => x.p.Id).Skip(1).Take(4).Join(db.Orders, x => x.p.Total, q => q.Total, (x, q) => new { A = x.o.Id, B = x.p.Id, C = q.Id }).AsEnumerable().Select(x => (object)$"{x.A}/{x.B}/{x.C}").Order(), o => (from a in o join p in o on a.Total equals p.Total select new { o = a, p }).OrderBy(x => x.o.Id).ThenBy(x => x.p.Id).Skip(1).Take(4).Join(o, x => x.p.Total, q => q.Total, (x, q) => (object?)$"{x.o.Id}/{x.p.Id}/{q.Id}").Order()),
        ["Paged_between_joins_then_filtered_and_paged"] = (db => (from o in db.Orders join p in db.Orders on o.Total equals p.Total select new { o, p }).OrderBy(x => x.o.Id).ThenBy(x => x.p.Id).Take(5).Join(db.Orders, x => x.p.Id, q => q.PreviousId, (x, q) => new { x.o, x.p, q }).Where(x => x.q.Total > 1).OrderByDescending(x => x.q.Id).Take(3).Select(x => (object)(x.o.Id * 100 + x.p.Id * 10 + x.q.Id)), o => (from a in o join p in o on a.Total equals p.Total select new { o = a, p }).OrderBy(x => x.o.Id).ThenBy(x => x.p.Id).Take(5).Join(o, x => x.p.Id, q => q.Previous?.Id, (x, q) => new { x.o, x.p, q }).Where(x => x.q.Total > 1).OrderByDescending(x => x.q.Id).Take(3).Select(x => (object?)(x.o.Id * 100 + x.p.Id * 10 + x.q.Id))),
        ["Paged_join_then_reference_of_it"] = (db => (from o in db.Orders join p in db.Orders on o.Total equals p.Total select new { o, p }).OrderBy(x => x.o.Id).ThenBy(x => x.p.Id).Take(5).Select(x => new { x.o.Id, x.p.Customer!.Region!.Name }).AsEnumerable().Select(x => (object)$"{x.Id}:{x.Name}"), o => (from a in o join p in o on a.Total equals p.Total select new { o = a, p }).OrderBy(x => x.o.Id).ThenBy(x => x.p.Id).Take(5).Select(x => (object?)$"{x.o.Id}:{x.p.Customer?.Region?.Name}")),
        ["Paged_join_Count"] = One(db => db.Orders.Join(db.Orders, a => a.Total, b => b.Total, (a, b) => new { a, b }).OrderBy(x => x.a.Id).ThenBy(x => x.b.Id).Take(5).Join(db.Orders, x => x.b.Id, c => c.PreviousId, (x, c) => c.Id).Count(), o => o.Join(o, a => a.Total, b => b.Total, (a, b) => new { a, b }).OrderBy(x => x.a.Id).ThenBy(x => x.b.Id).Take(5).Join(o, x => x.b.Id, c => c.Previous?.Id, (x, c) => c.Id).Count()),
        ["Left_join_ordered_inner"] = (db => from o in db.Orders join c in db.Set<Customer>().OrderBy(c => c.Rank) on o.CustomerId equals (int?)c.Id into g from c in g.DefaultIfEmpty() orderby o.Id select c.Name, o => o.Select(x => (object?)x.Customer?.Name)),
        ["Paged_left_join_ordered_inner_then_left_join"] = (db => from x in (from o in db.Orders join c in db.Set<Customer>().OrderBy(c => c.Rank) on o.CustomerId equals (int?)c.Id into g from c in g.DefaultIfEmpty() orderby o.Id select c).Take(4) join r in db.Set<Region>() on x.RegionId equals (int?)r.Id into h from r in h.DefaultIfEmpty() select r.Name, o => o.OrderBy(x => x.Id).Take(4).Select(x => (object?)x.Customer?.Region?.Name)),
        ["Multiplying_join_First"] = One(db => db.Orders.Join(db.Orders, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > 1).OrderByDescending(x => x.a.Id).ThenBy(x => x.b.Id).First().b.Id, o => o.Join(o, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > 1).OrderByDescending(x => x.a.Id).ThenBy(x => x.b.Id).First().b.Id),
        ["Multiplying_join_First_projected"] = One(db => db.Orders.Join(db.Orders, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > 1).OrderBy(x => x.a.Id).ThenByDescending(x => x.b.Id).Select(x => new { A = x.a.Id, B = x.b.Id }).First().B, o => o.Join(o, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > 1).OrderBy(x => x.a.Id).ThenByDescending(x => x.b.Id).Select(x => new { A = x.a.Id, B = x.b.Id }).First().B),
        ["Multiplying_join_First_value"] = One(db => db.Orders.Join(db.Orders, a => a.Total, b => b.Total, (a, b) => new { a, b }).OrderByDescending(x => x.b.Id).ThenBy(x => x.a.Id).Select(x => x.a.Id).First(), o => o.Join(o, a => a.Total, b => b.Total, (a, b) => new { a, b }).OrderByDescending(x => x.b.Id).ThenBy(x => x.a.Id).Select(x => x.a.Id).First()),
        ["Multiplying_join_Skip_First"] = One(db => db.Orders.Join(db.Orders, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > 1).OrderBy(x => x.a.Id).ThenBy(x => x.b.Id).Skip(2).First().a.Id, o => o.Join(o, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > 1).OrderBy(x => x.a.Id).ThenBy(x => x.b.Id).Skip(2).First().a.Id),
        ["Multiplying_join_FirstOrDefault_none"] = One(db => db.Orders.Join(db.Orders, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > 1000).Select(x => x.a).FirstOrDefault()?.Id, o => o.Join(o, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > 1000).Select(x => x.a).FirstOrDefault()?.Id),
        ["Multiplying_join_Last"] = One(db => db.Orders.Join(db.Orders, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > 1).OrderBy(x => x.a.Id).ThenBy(x => x.b.Id).Last().b.Id, o => o.Join(o, a => a.Total, b => b.Total, (a, b) => new { a, b }).Where(x => x.b.Id > 1).OrderBy(x => x.a.Id).ThenBy(x => x.b.Id).Last().b.Id),
        ["Dropping_join_First"] = One(db => db.Orders.Join(db.Set<Customer>(), a => a.CustomerId, c => (int?)c.Id, (a, c) => new { a, c }).OrderByDescending(x => x.c.Rank).ThenByDescending(x => x.a.Id).Select(x => x.a).First().Id, o => o.Where(x => x.Customer != null).OrderByDescending(x => x.Customer!.Rank).ThenByDescending(x => x.Id).First().Id),
        ["Filtered_paged_then_other_reference"] = (db => db.Orders.OrderByDescending(x => x.Id).Where(x => x.Customer!.Rank > 1).Skip(1).Take(2).Select(x => new { x.Id, x.Other!.Name }).AsEnumerable().Select(x => (object)$"{x.Id}:{x.Name}"), o => o.OrderByDescending(x => x.Id).Where(x => x.Customer?.Rank > 1).Skip(1).Take(2).Select(x => (object?)$"{x.Id}:{x.Other?.Name}")),
        ["Filtered_paged_then_two_levels"] = (db => db.Orders.OrderBy(x => x.Id).Where(x => x.Customer!.Rank > 1).Take(3).Select(x => new { x.Id, x.Other!.Region!.Name }).AsEnumerable().Select(x => (object)$"{x.Id}:{x.Name}"), o => o.OrderBy(x => x.Id).Where(x => x.Customer?.Rank > 1).Take(3).Select(x => (object?)$"{x.Id}:{x.Other?.Region?.Name}")),
        ["Paged_left_join_then_left_join"] = (db => from x in (from o in db.Orders join p in db.Orders on o.Id equals p.PreviousId into g from p in g.DefaultIfEmpty() orderby o.Id select p).Take(5) join q in db.Orders on x.PreviousId equals q.Id into h from q in h.DefaultIfEmpty() select q.Label, o => o.Select(x => o.SingleOrDefault(p => p.Previous == x)).Take(5).Select(x => (object?)x?.Previous?.Label)),
    };

    public static TheoryData<string> Cases => new(Shapes.Keys);

    [Theory, MemberData(nameof(Cases))]
    public void Matches_the_query_over_objects(string shape)
    {
        using var db = Setup(MongoQueryProvider.NativeOnly);
        var (query, expected) = Shapes[shape];
        Assert.Equal(expected(Objects()).Select(Show), query(db).ToList().Select(Show));
    }

    // From EF Core 9 on, a flag that is captured is evaluated and removed before the query is translated. The parameter of a compiled query is not.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_parameter_beside_a_joined_condition_of_a_compiled_query(bool flag)
    {
        using var db = Setup(MongoQueryProvider.NativeOnly);
        var orders = Objects();

        void Check(Func<Db, bool, IEnumerable<int>> query, Func<Order, bool> predicate)
        {
            var expected = orders.Where(predicate).Select(x => x.Id).Order().ToList();
            Assert.NotEmpty(expected);
            Assert.Equal(flag ? expected : [], query(db, flag).Order());
        }

        Check(EF.CompileQuery((Db c, bool f) => c.Orders.Where(x => x.Customer!.Name == "Ann" && f).Select(x => x.Id)), x => x.Customer?.Name == "Ann");
        Check(EF.CompileQuery((Db c, bool f) => c.Orders.Where(x => f && x.Customer!.Name != "Ann").Select(x => x.Id)), x => x.Customer?.Name != "Ann");
        Check(EF.CompileQuery((Db c, bool f) => c.Orders.Where(x => x.Customer!.Region!.Name == "North" && f).Select(x => x.Id)), x => x.Customer?.Region?.Name == "North");
        Check(EF.CompileQuery((Db c, bool f) => c.Orders.Where(x => x.Customer!.Region!.Name != "North" && f).Select(x => x.Id)), x => x.Customer?.Region?.Name != "North");
        Check(EF.CompileQuery((Db c, bool f) => c.Orders.Where(x => x.Customer!.Region!.Name == null && f).Select(x => x.Id)), x => x.Customer?.Region?.Name == null);
        Check(EF.CompileQuery((Db c, bool f) => c.Orders.Where(x => x.Customer!.Address!.City == "Rome" && f).Select(x => x.Id)), x => x.Customer?.Address?.City == "Rome");
        Check(EF.CompileQuery((Db c, bool f) => c.Orders.Where(x => x.Customer!.Address!.City == null && f).Select(x => x.Id)), x => x.Customer?.Address?.City == null);
        Check(EF.CompileQuery((Db c, bool f) => c.Orders.Where(x => x.Customer!.Region!.Office!.City == "Oslo" && f).Select(x => x.Id)), x => x.Customer?.Region?.Office?.City == "Oslo");
        Check(EF.CompileQuery((Db c, bool f) => c.Orders.Where(x => x.Customer!.Rank < x.Total && f).Select(x => x.Id)), x => x.Customer?.Rank < x.Total);
        Check(EF.CompileQuery((Db c, bool f) => c.Orders.Where(x => f).Where(x => x.Customer!.Region!.Name == "North").Select(x => x.Id)), x => x.Customer?.Region?.Name == "North");
    }

    // An operator over a value that the shaper builds, which may only turn up after the query was taken to be native: the right rows or a refusal.
    [Theory]
    [InlineData("distinct", true)]
    [InlineData("distinct_count", true)]
    [InlineData("concat", true)]
    [InlineData("union", true)]
    [InlineData("where")]
    [InlineData("order")]
    [InlineData("select")]
    [InlineData("group")]
    [InlineData("any")]
    [InlineData("bare_distinct", true)]
    [InlineData("chain_distinct", true)]
    [InlineData("reverse")]
    [InlineData("last")]
    public void An_operator_over_a_value_built_by_the_shaper_is_right_or_refused(string shape, bool refused = false)
    {
        var expected = Run(Objects().AsQueryable());
        using (var db = Setup(MongoQueryProvider.NativeOnly))
        {
            if (refused)
            {
                Assert.Throws<NativeTranslationNotSupportedException>(() => Run(db.Orders));
            }
            else
            {
                Assert.Equal(expected, Run(db.Orders));
            }
        }

        // Driver LINQ reads the null of a set operation's second source as an object with default values: #249.
        if (shape is not ("concat" or "union"))
        {
            using var db = Setup(MongoQueryProvider.Native);
            Assert.Equal(expected, Run(db.Orders));
        }

        List<string> Run(IQueryable<Order> orders)
        {
            var built = orders.Select(o => new Outer
            {
                Key = o.Total, Inner = o.Customer == null ? null : new IdDto { Id = o.Customer.Id, Text = o.Customer.Name }
            });
            var chain = orders.Select(o => new
            {
                o.Total, Inner = new { Name = o.Customer == null || o.Customer.Region == null ? null : o.Customer.Region.Name }
            });
            return shape switch
            {
                "distinct" => orders.Select(o => new { o.Total, Inner = o.Customer == null ? null : new { o.Customer.Id } }).Distinct()
                    .AsEnumerable().Select(x => $"{x.Total}:{x.Inner?.Id}").Order().ToList(),
                "distinct_count" => [$"{orders.Select(o => new { o.Total, Inner = o.Customer == null ? null : new { o.Customer.Id } }).Distinct().Count()}"],
                "concat" => Sorted(built.Concat(built)),
                "union" => orders.Select(o => new { o.Total, Inner = o.Customer == null ? null : new { o.Customer.Id } })
                    .Union(orders.Select(o => new { o.Total, Inner = o.Other == null ? null : new { o.Other.Id } }))
                    .AsEnumerable().Select(x => $"{x.Total}:{x.Inner?.Id}").Order().ToList(),
                "where" => Sorted(built.Where(x => x.Inner == null || x.Inner.Text != "Ann")),
                "order" => built.OrderBy(x => x.Inner == null ? null : x.Inner.Text).ThenBy(x => x.Key).ThenBy(x => x.Inner == null ? 0 : x.Inner.Id)
                    .AsEnumerable().Select(ShowOuter).ToList(),
                "select" => built.Select(x => x.Inner == null ? null : x.Inner.Text).AsEnumerable().Select(x => $"{x}").Order().ToList(),
                "group" => built.GroupBy(x => x.Inner == null ? null : x.Inner.Text).Select(g => new { g.Key, Count = g.Count() })
                    .AsEnumerable().Select(x => $"{x.Key}:{x.Count}").Order().ToList(),
                "any" => [$"{built.Any(x => x.Inner != null && x.Inner.Id == 4)}"],
                "bare_distinct" => orders.Select(o => o.Customer == null ? null : new { o.Customer.Id }).Distinct()
                    .AsEnumerable().Select(x => $"{x?.Id}").Order().ToList(),
                "chain_distinct" => chain.Distinct().AsEnumerable().Select(x => $"{x.Total}:{x.Inner.Name}").Order().ToList(),
                "reverse" => orders.OrderBy(o => o.Id).Select(o => new Outer { Key = o.Id, Inner = o.Customer == null ? null : new IdDto { Id = o.Customer.Id } })
                    .Reverse().AsEnumerable().Select(ShowOuter).ToList(),
                "last" => [ShowOuter(orders.OrderBy(o => o.Id)
                    .Select(o => new Outer { Key = o.Id, Inner = o.Other == null ? null : new IdDto { Id = o.Other.Id, Text = o.Other.Name } }).Last())],
                _ => throw new ArgumentOutOfRangeException(nameof(shape))
            };
        }

        static List<string> Sorted(IQueryable<Outer> rows)
            => rows.AsEnumerable().Select(ShowOuter).Order().ToList();
    }

    // A non-nullable value of a reference that is not there is no value to return, wherever it is selected (#244).
    [Theory]
    [InlineData("conditional")]
    [InlineData("conditional_member")]
    [InlineData("conditional_across")]
    [InlineData("second_reference_paged")]
    [InlineData("second_reference_sorted")]
    [InlineData("construction")]
    [InlineData("min_of_none")]
    [InlineData("max_of_none")]
    public void A_value_of_a_missing_reference_throws(string shape)
    {
        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
        {
            using var db = Setup(mode);
            var missing = db.Orders.Where(x => x.Id == 8);
            var exception = Assert.Throws<InvalidOperationException>(() => shape switch
            {
                "conditional" => missing.Select(x => x.Total == 0 ? 0 : x.Customer!.Rank).ToList(),
                "conditional_member" => missing.Select(x => new { V = x.Total == 0 ? 0 : x.Customer!.Rank }).ToList(),
                "conditional_across" => missing.Select(x => x.Label == x.Customer!.Name ? 0 : x.Customer.Rank).ToList(),
                "second_reference_paged" => missing.OrderBy(x => x.Id).Take(2).Select(x => x.Customer!.Region!.Size).ToList(),
                "second_reference_sorted" => missing.OrderBy(x => x.Customer!.Name).Select(x => x.Customer!.Region!.Size).ToList(),
                "construction" => missing.Select(x => new Outer { Key = x.Total, Inner = new IdDto { Id = x.Customer!.Id } }).ToList(),
                "min_of_none" => (object)missing.Min(x => x.Customer!.Rank),
                "max_of_none" => missing.Max(x => x.Customer!.Rank),
                _ => throw new ArgumentOutOfRangeException(nameof(shape))
            });
            Assert.IsNotType<NativeTranslationNotSupportedException>(exception);
        }
    }

    [Fact]
    public void A_value_that_a_condition_leaves_out_does_not_throw()
    {
        using var db = Setup(MongoQueryProvider.NativeOnly);
        var expected = Objects();

        Assert.Equal(
            expected.Select(x => x.Customer == null ? -1 : x.Customer.Rank),
            db.Orders.OrderBy(x => x.Id).Select(x => x.Customer == null ? -1 : x.Customer.Rank).ToList());
        Assert.Equal(
            expected.Select(x => x.Customer?.Region == null ? -1 : x.Customer.Region.Size),
            db.Orders.OrderBy(x => x.Id).Select(x => x.Customer!.Region == null ? -1 : x.Customer.Region.Size).ToList());
        Assert.Equal(1, db.Orders.Min(x => x.Customer!.Rank));
        Assert.Equal(9, db.Orders.Max(x => x.Customer!.Rank));
    }

    // A customer that the query filter hides is a missing one in every expression, and the filter's value is read for each query.
    [Theory]
    [InlineData("conditional")]
    [InlineData("construction")]
    [InlineData("where")]
    [InlineData("null_check")]
    [InlineData("two_levels")]
    [InlineData("sort_page")]
    [InlineData("paged_then_joined")]
    [InlineData("max")]
    public void A_filtered_reference_is_a_missing_one(string shape)
    {
        foreach (var minimum in new[] { 0, 3, 5, 100 })
        {
            using var db = new FilteredDb(database, MongoQueryProvider.NativeOnly) { MinimumRank = minimum };
            using (Setup(MongoQueryProvider.NativeOnly))
            {
            }

            var objects = Objects();
            foreach (var order in objects)
            {
                order.Customer = order.Customer?.Rank >= minimum ? order.Customer : null;
                order.Other = order.Other?.Rank >= minimum ? order.Other : null;
            }

            Assert.Equal(Run(objects.AsQueryable()), Run(db.Orders));
        }

        List<string> Run(IQueryable<Order> orders)
            => shape switch
            {
                "conditional" => orders.OrderBy(o => o.Id)
                    .Select(o => new Outer
                    {
                        Key = o.Id, Inner = o.Customer == null ? null : new IdDto { Id = o.Customer.Id, Text = o.Customer.Name }
                    }).AsEnumerable().Select(ShowOuter).ToList(),
                "construction" => orders
                    .Select(o => new Outer
                    {
                        Key = o.Id, Inner = o.Customer == null ? null : new IdDto { Id = o.Customer.Id, Text = o.Customer.Name }
                    }).Where(x => x.Key == 1).AsEnumerable().Select(ShowOuter).ToList(),
                "where" => orders.Where(o => (o.Customer == null ? null : o.Customer.Name) == (o.Other == null ? null : o.Other.Name))
                    .OrderBy(o => o.Id).AsEnumerable().Select(o => $"{o.Id}").ToList(),
                "null_check" => orders.Where(o => o.Customer == null || o.Other != null)
                    .OrderBy(o => o.Id).AsEnumerable().Select(o => $"{o.Id}").ToList(),
                "two_levels" => orders.OrderBy(o => o.Id)
                    .Select(o => o.Customer == null || o.Customer.Region == null ? "-" : o.Customer.Region.Name + o.Label).ToList(),
                "sort_page" => orders.OrderBy(o => o.Customer == null ? null : o.Customer.Name).ThenBy(o => o.Id).Skip(2).Take(3)
                    .AsEnumerable().Select(o => $"{o.Id}").ToList(),
                "paged_then_joined" => orders.OrderByDescending(o => o.Id).Where(o => o.Customer != null).Take(2)
                    .Join(orders, o => o.Total, o => o.Total, (a, b) => new { A = a.Id, B = b.Id })
                    .AsEnumerable().Select(x => $"{x.A}:{x.B}").Order().ToList(),
                "max" => [$"{orders.Max(o => o.Customer == null ? (int?)null : o.Customer.Rank + o.Total)}"],
                _ => throw new ArgumentOutOfRangeException(nameof(shape))
            };
    }

    private static (Func<Db, IEnumerable<object?>>, Func<List<Order>, IEnumerable<object?>>) Where(
        Func<IQueryable<Order>, IQueryable<Order>> query, Func<Order, bool> expected)
        => (db => query(db.Orders).OrderBy(o => o.Id).ToList().Select(o => (object?)o.Id), o => o.Where(expected).Select(x => (object?)x.Id));

    // Each order with the two before it, by explicit joins without a navigation.
    private static (Func<Db, IEnumerable<object?>>, Func<List<Order>, IEnumerable<object?>>) Joined(
        Expression<Func<Order, Order, Order, Order>> result, Func<Order, Order, Order, Order> expected)
        => (db => db.Orders.Join(db.Orders, a => a.Total, b => b.Id, (a, b) => new { a, b })
                .Join(db.Orders, x => x.b.Total, c => c.Id, Compose(result, new { a = default(Order)!, b = default(Order)! }))
                .AsEnumerable().OrderBy(o => o.Id).Select(o => (object?)$"{o.Id}:{o.Total}"),
            o => (from a in o join b in o on a.Total equals b.Id join c in o on b.Total equals c.Id select expected(a, b, c))
                .OrderBy(x => x.Id).Select(x => (object?)$"{x.Id}:{x.Total}"));

    private static Expression<Func<TPair, Order, Order>> Compose<TPair>(Expression<Func<Order, Order, Order, Order>> result, TPair _)
    {
        var pair = Expression.Parameter(typeof(TPair), "x");
        var index = result.Parameters.IndexOf((ParameterExpression)result.Body);
        return Expression.Lambda<Func<TPair, Order, Order>>(
            index == 2 ? result.Parameters[2] : Expression.Property(pair, index == 0 ? "a" : "b"), pair, result.Parameters[2]);
    }

    private static (Func<Db, IEnumerable<object?>>, Func<List<Order>, IEnumerable<object?>>) One(
        Func<Db, object?> query, Func<List<Order>, object?> expected)
        => (db => [query(db)], o => [expected(o)]);

    private static string ShowId(IdDto? x)
        => x == null ? "null" : $"{x.Id}/{x.Text}";

    private static string ShowOuter(Outer x)
        => $"{x.Key}/{x.Text}:{(x.Inner == null ? "null" : $"{x.Inner.Id}/{x.Inner.Text}")}";

    private static string Show(object? value)
        => value is null ? "null" : Convert.ToString(value, CultureInfo.InvariantCulture)!;

    // An order without a customer, by a null and by a missing foreign key, and a customer without a name, region or address in both ways.
    private static readonly string[] OrderDocuments =
    [
        "{ _id: 1, Wanted: 1, CustomerId: 1, OtherId: 1, Ship: { City: 'Paris' }, Total: 5, Label: 'Ann' }",
        "{ _id: 2, Wanted: 2, CustomerId: null, OtherId: null, Total: 5, Label: null }",
        "{ _id: 3, Wanted: 0, Total: 2 }",
        "{ _id: 4, Wanted: 2, PreviousId: 1, Ship: { }, CustomerId: 2, OtherId: 1, Total: 4, Label: 'South' }",
        "{ _id: 5, Wanted: 6, PreviousId: 4, CustomerId: 3, OtherId: 2, Total: 4, Label: 'x' }",
        "{ _id: 6, Wanted: 1, CustomerId: 4, Total: 1, Label: '' }",
        "{ _id: 7, Wanted: 3, PreviousId: 5, Ship: { City: null }, CustomerId: 1, OtherId: 4, Total: 8, Label: 'North' }",
        "{ _id: 8, Wanted: 2, OtherId: 1, Total: 9, Label: 'x' }"
    ];

    private static readonly string[] CustomerDocuments =
    [
        "{ _id: 1, Name: 'Ann', Rank: 9, Kind: 3, Codes: ['Ann', 'b'], Contacts: [{ City: 'Rome' }, { City: null }], Bonus: 3, Active: true, RegionId: 1, Address: { City: 'Rome' } }",
        "{ _id: 2, Name: 'Bob', Rank: 2, Kind: 2, Codes: ['b'], Contacts: [], Bonus: null, Active: false, RegionId: null, Address: null }",
        "{ _id: 3, Name: null, Rank: 4, Kind: 4, Codes: [], Contacts: [{ City: 'Oslo' }], Active: true, Address: { City: null } }",
        "{ _id: 4, Rank: 1, Kind: 0, Codes: ['', 'North'], Contacts: [{ }], Active: false, RegionId: 2, Address: { } }"
    ];

    private static readonly string[] RegionDocuments =
    [
        "{ _id: 1, ParentId: 2, Name: 'North', Size: 7, Codes: ['n1', 'n2'], Office: { City: 'Oslo' } }",
        "{ _id: 2, Name: null, Size: 0, Codes: [], Office: null }"
    ];

    private static List<Order> Objects()
    {
        var regions = RegionDocuments.Select(BsonDocument.Parse).ToDictionary(
            d => d["_id"].AsInt32,
            d => new Region { Id = d["_id"].AsInt32, Name = Text(d, "Name"), Size = d["Size"].AsInt32, Codes = Codes(d), Office = Place(d, "Office") });
        var customers = CustomerDocuments.Select(BsonDocument.Parse).ToDictionary(
            d => d["_id"].AsInt32,
            d => new Customer
            {
                Id = d["_id"].AsInt32, Name = Text(d, "Name"), Rank = d["Rank"].AsInt32, Kind = (Kinds)d["Kind"].AsInt32, Bonus = Number(d, "Bonus"), Codes = Codes(d),
                Contacts = d["Contacts"].AsBsonArray.Select(c => new Place { City = Text(c.AsBsonDocument, "City") }).ToList(),
                Active = d["Active"].AsBoolean, Address = Place(d, "Address"),
                Region = Number(d, "RegionId") is { } region ? regions[region] : null
            });
        regions[1].Parent = regions[2];
        var orders = OrderDocuments.Select(BsonDocument.Parse).Select(
            d => new Order
            {
                Id = d["_id"].AsInt32, Total = d["Total"].AsInt32, Wanted = (Kinds)d["Wanted"].AsInt32, Label = Text(d, "Label"), Ship = Place(d, "Ship"),
                Customer = Number(d, "CustomerId") is { } customer ? customers[customer] : null,
                Other = Number(d, "OtherId") is { } other ? customers[other] : null
            }).ToList();
        foreach (var (order, previous) in new[] { (4, 1), (5, 4), (7, 5) })
        {
            orders[order - 1].Previous = orders[previous - 1];
        }

        return orders;

        static string? Text(BsonDocument d, string name) => d.GetValue(name, BsonNull.Value) is BsonString s ? s.Value : null;
        static List<string> Codes(BsonDocument d) => d["Codes"].AsBsonArray.Select(c => c.AsString).ToList();
        static int? Number(BsonDocument d, string name) => d.GetValue(name, BsonNull.Value) is BsonInt32 i ? i.Value : null;
        static Place? Place(BsonDocument d, string name)
            => d.GetValue(name, BsonNull.Value) is BsonDocument p ? new Place { City = Text(p, "City") } : null;
    }

    private static readonly Lock SeedLock = new();
    private static readonly HashSet<string> Seeded = [];

    private Db Setup(MongoQueryProvider mode, Action<string>? log = null)
    {
        var name = database.MongoDatabase.DatabaseNamespace.DatabaseName;
        lock (SeedLock)
        {
            if (Seeded.Add(name))
            {
                Insert("Orders", OrderDocuments);
                Insert("Customers", CustomerDocuments);
                Insert("Regions", RegionDocuments);
            }
        }

        return new Db(database, mode, log);

        void Insert(string collection, string[] documents)
            => database.OpenCollection(collection).Insert(documents.Select(BsonDocument.Parse).ToArray());
    }

    [Flags]
    public enum Kinds
    {
        None = 0,
        A = 1,
        B = 2,
        C = 4
    }

    public class Order
    {
        public int Id { get; set; }
        public int? CustomerId { get; set; }
        public Customer? Customer { get; set; }
        public int? OtherId { get; set; }
        public Customer? Other { get; set; }
        public int? PreviousId { get; set; }
        public Order? Previous { get; set; }
        public int Total { get; set; }
        public Kinds Wanted { get; set; }
        public string? Label { get; set; }
        public Place? Ship { get; set; }
    }

    public class Customer
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int Rank { get; set; }
        public Kinds Kind { get; set; }
        public int? Bonus { get; set; }
        public bool Active { get; set; }
        public int? RegionId { get; set; }
        public Region? Region { get; set; }
        public Place? Address { get; set; }
        public List<Place> Contacts { get; set; } = [];
        public List<string> Codes { get; set; } = [];
    }

    public class Region
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int Size { get; set; }
        public int? ParentId { get; set; }
        public Region? Parent { get; set; }
        public Place? Office { get; set; }
        public List<string> Codes { get; set; } = [];
    }

    public class Place
    {
        public string? City { get; set; }
    }

    public class Outer
    {
        public int Key { get; set; }
        public string? Text { get; set; }
        public IdDto? Inner { get; set; }
    }

    // Its class map calls Id _id, so it can't be read from a document with elements of the members' names.
    public class IdDto
    {
        public int Id { get; set; }
        public string? Text { get; set; }
    }

    public class Dto
    {
        public int Key { get; set; }
        public string? Text { get; set; }
    }

    public class FilteredDb(TemporaryDatabaseFixture fixture, MongoQueryProvider mode) : Db(fixture, mode, null)
    {
        public int MinimumRank { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<Customer>().HasQueryFilter(c => c.Rank >= MinimumRank);
        }
    }

    public class Db(TemporaryDatabaseFixture fixture, MongoQueryProvider mode, Action<string>? log) : DbContext
    {
        public DbSet<Order> Orders { get; set; } = null!;

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            optionsBuilder
                .UseMongoDB(
                    fixture.Client, fixture.MongoDatabase.DatabaseNamespace.DatabaseName, o => o.UseQueryProvider(mode))
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));

            if (log != null)
            {
                optionsBuilder.EnableSensitiveDataLogging().LogTo(log);
            }
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Order>(b =>
            {
                b.ToCollection("Orders");
                b.HasOne(o => o.Customer).WithMany().HasForeignKey(o => o.CustomerId);
                b.HasOne(o => o.Other).WithMany().HasForeignKey(o => o.OtherId);
                b.OwnsOne(o => o.Ship);
                b.HasOne(o => o.Previous).WithMany().HasForeignKey(o => o.PreviousId);
            });
            modelBuilder.Entity<Customer>(b =>
            {
                b.ToCollection("Customers");
                b.HasOne(c => c.Region).WithMany().HasForeignKey(c => c.RegionId);
                b.OwnsOne(c => c.Address);
                b.OwnsMany(c => c.Contacts);
            });
            modelBuilder.Entity<Region>(b =>
            {
                b.ToCollection("Regions");
                b.HasOne(r => r.Parent).WithMany().HasForeignKey(r => r.ParentId);
                b.OwnsOne(r => r.Office);
            });
        }
    }
}
