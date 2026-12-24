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
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Operators composed on a set operation whose operands are projections (<c>A.Select(...).Concat(B.Select(...)).Where(...)</c>). They run over the
/// combined rows, whose fields are the projection's aliases. Every query is compared with the same query over in-memory lists.
/// </summary>
public class NativeOperatorsAfterProjectedSetOpTests(NativeOperatorsAfterProjectedSetOpTests.Fixture fixture)
    : IClassFixture<NativeOperatorsAfterProjectedSetOpTests.Fixture>
{
    private static readonly DateTime Date = new(2024, 1, 1, 5, 0, 0, DateTimeKind.Local);
    private static readonly Guid Guid1 = Guid.Parse("5a0a4b0e-0f5b-4a56-8d0e-6b1c1f3a2d11");

    [Theory]
    [MemberData(nameof(TranslatedNames))]
    public void Runs_over_the_combined_rows(string name)
    {
        var query = Translated[name];
        using var db = fixture.CreateContext();

        Assert.Equal(query(fixture.InMemory), query(db));
    }

    [Theory]
    [MemberData(nameof(RefusedNames))]
    public void Is_refused(string name)
    {
        using var db = fixture.CreateContext();

        Assert.Throws<NativeTranslationNotSupportedException>(() => Refused[name](db));
    }

    [Fact]
    public void A_filter_is_applied_after_the_combine_and_reads_the_alias()
    {
        var logs = new List<string>();
        using var db = fixture.CreateContext(logs);

        _ = db.Rows.Select(x => new { Value = x.Id, Id = x.Value })
            .Concat(db.Others.Select(x => new { Value = x.Id, Id = x.Value }))
            .Where(x => x.Value == 3).Count();

        Assert.Contains(
            """
            rows.aggregate([{ "$project" : { "Value" : "$_id", "Id" : "$Value", "_id" : 0 } }, { "$unionWith" : { "coll" : "others", "pipeline" : [{ "$project" : { "Value" : "$_id", "Id" : "$Value", "_id" : 0 } }] } }, { "$match" : { "Value" : { "$eq" : 3 } } }, { "$count" : "v" }])
            """,
            string.Join("\n", logs.Where(l => l.Contains("aggregate("))));
    }

    public static TheoryData<string> TranslatedNames => new(Translated.Keys);
    public static TheoryData<string> RefusedNames => new(Refused.Keys);

    private static readonly int Three = 3;
    private static readonly string? Null = null;

    private static readonly Dictionary<string, Func<ISource, string>> Translated = new()
    {
        ["where int"] = s => S(s.Rows.Select(x => new { x.Name, x.Value })
            .Union(s.Others.Select(x => new { x.Name, x.Value })).Where(x => x.Value > 2)),
        ["where concat"] = s => S(s.Rows.Select(x => new { x.Name, x.Value })
            .Concat(s.Others.Select(x => new { x.Name, x.Value })).Where(x => x.Value < Three && x.Name == "a")),
        ["where null"] = s => S(s.Rows.Select(x => new { x.Name, x.Value })
            .Concat(s.Others.Select(x => new { x.Name, x.Value })).Where(x => x.Name == null)),
        ["where not null"] = s => S(s.Rows.Select(x => new { x.Name, x.Value })
            .Concat(s.Others.Select(x => new { x.Name, x.Value })).Where(x => x.Name != null)),
        ["where captured null"] = s => S(s.Rows.Select(x => new { x.Name, x.Value })
            .Concat(s.Others.Select(x => new { x.Name, x.Value })).Where(x => x.Name == Null)),
        ["where opt lt"] = s => S(s.Rows.Select(x => new { x.Id, x.Opt })
            .Concat(s.Others.Select(x => new { x.Id, x.Opt })).Where(x => x.Opt < 5)),
        ["where opt not lt"] = s => S(s.Rows.Select(x => new { x.Id, x.Opt })
            .Concat(s.Others.Select(x => new { x.Id, x.Opt })).Where(x => !(x.Opt < 5))),
        ["renamed collides"] = s => S(s.Rows.Select(x => new { Value = x.Id, Id = x.Value })
            .Concat(s.Others.Select(x => new { Value = x.Id, Id = x.Value })).Where(x => x.Value == 3).OrderBy(x => x.Id), false),
        ["order"] = s => S(s.Rows.Select(x => new { x.Name, x.Value })
            .Concat(s.Others.Select(x => new { x.Name, x.Value })).OrderBy(x => x.Name).ThenByDescending(x => x.Value), false),
        ["order page"] = s => S(s.Rows.Select(x => new { x.Name, x.Value })
            .Union(s.Others.Select(x => new { x.Name, x.Value })).OrderBy(x => x.Value).Skip(1).Take(2), false),
        ["page then where"] = s => S(s.Rows.Select(x => new { x.Name, x.Value })
            .Union(s.Others.Select(x => new { x.Name, x.Value })).OrderBy(x => x.Value).Take(3).Where(x => x.Value > 1), false),
        ["computed where"] = s => S(s.Rows.Select(x => new { V = x.Value * 2 })
            .Concat(s.Others.Select(x => new { V = x.Value + 1 })).Where(x => x.V > 4)),
        ["computed mixed"] = s => S(s.Rows.Select(x => new { V = x.Value * 2 })
            .Concat(s.Others.Select(x => new { V = x.Value })).Where(x => x.V > 4).OrderByDescending(x => x.V), false),
        ["mixed string null"] = s => S(s.Rows.Select(x => new { N = x.Name + "!" })
            .Concat(s.Others.Select(x => new { N = x.Name! })).Where(x => x.N == null)),
        ["mixed string not null"] = s => S(s.Rows.Select(x => new { N = x.Name + "!" })
            .Concat(s.Others.Select(x => new { N = x.Name! })).Where(x => x.N != null).OrderBy(x => x.N), false),
        ["mixed opt"] = s => S(s.Rows.Select(x => new { N = x.Opt + 1 })
            .Concat(s.Others.Select(x => new { N = x.Opt })).Where(x => x.N < 5)),
        ["mixed opt not"] = s => S(s.Rows.Select(x => new { N = x.Opt + 1 })
            .Concat(s.Others.Select(x => new { N = x.Opt })).Where(x => x.N != 2)),
        ["enum"] = s => S(s.Rows.Select(x => new { x.Id, x.Kind })
            .Concat(s.Rows.Select(x => new { x.Id, x.Kind })).Where(x => x.Kind == Kind.High)),
        ["enum string"] = s => S(s.Rows.Select(x => new { x.Id, x.Text })
            .Concat(s.Others.Select(x => new { x.Id, x.Text })).Where(x => x.Text == Kind.High)),
        ["guid"] = s => S(s.Rows.Select(x => new { x.Id, x.G })
            .Concat(s.Rows.Select(x => new { x.Id, x.G })).Where(x => x.G == Guid1)),
        ["datetime"] = s => S(s.Rows.Select(x => new { x.Id, x.When })
            .Concat(s.Rows.Select(x => new { x.Id, x.When })).Where(x => x.When == Date)),
        ["decimal"] = s => S(s.Rows.Select(x => new { x.Id, x.Price })
            .Concat(s.Rows.Select(x => new { x.Id, x.Price })).Where(x => x.Price > 1m)),
        ["string fn"] = s => S(s.Rows.Select(x => new { x.Id, x.Code })
            .Concat(s.Rows.Select(x => new { x.Id, x.Code })).Where(x => x.Code.StartsWith("a") || x.Code.Length == 1)),
        ["contains"] = s => S(s.Rows.Select(x => new { x.Id, x.Value })
            .Concat(s.Others.Select(x => new { x.Id, x.Value })).Where(x => new[] { 1, 9 }.Contains(x.Value))),
        ["member vs member"] = s => S(s.Rows.Select(x => new { x.Id, x.Value })
            .Concat(s.Others.Select(x => new { x.Id, x.Value })).Where(x => x.Id == x.Value)),
        ["bare where"] = s => S(s.Rows.Select(x => x.Value)
            .Union(s.Others.Select(x => x.Value)).Where(x => x > 2)),
        ["bare mixed"] = s => S(s.Rows.Select(x => x.Value * 2)
            .Concat(s.Others.Select(x => x.Value)).Where(x => x > 4).OrderBy(x => x), false),
        ["bare null"] = s => S(s.Rows.Select(x => x.Name)
            .Concat(s.Others.Select(x => x.Name)).Where(x => x == null)),
        ["count concat"] = s => "" + s.Rows.Select(x => x.Name)
            .Concat(s.Others.Select(x => x.Name)).Count(),
        ["count pred"] = s => "" + s.Rows.Select(x => new { x.Name, x.Value })
            .Concat(s.Others.Select(x => new { x.Name, x.Value })).Count(x => x.Value > 2),
        ["any"] = s => "" + s.Rows.Select(x => new { x.Name, x.Value })
            .Concat(s.Others.Select(x => new { x.Name, x.Value })).Any(x => x.Value == 9) + s.Rows.Select(x => x.Value)
            .Concat(s.Others.Select(x => x.Value)).Any(x => x == 99),
        ["all"] = s => "" + s.Rows.Select(x => new { x.Name, x.Value })
            .Concat(s.Others.Select(x => new { x.Name, x.Value })).All(x => x.Value > 0) + s.Rows.Select(x => new { x.Value })
            .Concat(s.Others.Select(x => new { x.Value })).All(x => x.Value < 9),
        ["sum"] = s => "" + s.Rows.Select(x => new { x.Name, x.Value })
            .Union(s.Others.Select(x => new { x.Name, x.Value })).Sum(x => x.Value),
        ["max opt"] = s => "" + s.Rows.Select(x => new { x.Opt, x.Value })
            .Union(s.Others.Select(x => new { x.Opt, x.Value })).Max(x => x.Opt),
        ["avg"] = s => "" + s.Rows.Select(x => new { x.Value })
            .Concat(s.Others.Select(x => new { x.Value })).Average(x => x.Value),
        ["bare sum"] = s => "" + s.Rows.Select(x => x.Value)
            .Union(s.Others.Select(x => x.Value)).Sum(),
        ["bare min"] = s => "" + s.Rows.Select(x => x.Value)
            .Concat(s.Others.Select(x => x.Value)).Min(),
        ["first"] = s => "" + s.Rows.Select(x => new { x.Name, x.Value })
            .Union(s.Others.Select(x => new { x.Name, x.Value })).OrderBy(x => x.Value).First(),
        ["last"] = s => "" + s.Rows.Select(x => new { x.Name, x.Value })
            .Union(s.Others.Select(x => new { x.Name, x.Value })).OrderBy(x => x.Value).Last(),
        ["single"] = s => "" + s.Rows.Select(x => new { x.Name, x.Value })
            .Union(s.Others.Select(x => new { x.Name, x.Value })).Single(x => x.Value == 9),
        ["firstordefault none"] = s => "" + s.Rows.Select(x => new { x.Name, x.Value })
            .Union(s.Others.Select(x => new { x.Name, x.Value })).FirstOrDefault(x => x.Value == 99),
        ["distinct"] = s => S(s.Rows.Select(x => new { x.Name, x.Value })
            .Concat(s.Others.Select(x => new { x.Name, x.Value })).Distinct()),
        ["distinct bare count"] = s => "" + s.Rows.Select(x => x.Value)
            .Concat(s.Others.Select(x => x.Value)).Distinct().Count(),
        ["distinct where"] = s => S(s.Rows.Select(x => new { x.Name, x.Value })
            .Concat(s.Others.Select(x => new { x.Name, x.Value })).Distinct().Where(x => x.Value < 6).OrderBy(x => x.Value), false),
        ["chain left"] = s => S(s.Rows.Select(x => new { x.Value })
            .Union(s.Others.Select(x => new { x.Value }))
            .Concat(s.Rows.Select(x => new { Value = x.Id }))),
        ["chain ops between"] = s => S(s.Rows.Select(x => new { x.Value })
            .Concat(s.Others.Select(x => new { x.Value })).Where(x => x.Value > 2)
            .Union(s.Rows.Select(x => new { Value = x.Id })).Where(x => x.Value != 3)),
        ["chain right"] = s => S(s.Rows.Select(x => new { x.Value })
            .Concat(s.Others.Select(x => new { x.Value })
            .Union(s.Rows.Select(x => new { Value = x.Id })))),
        ["chain right ops"] = s => S(s.Rows.Select(x => new { x.Value })
            .Concat(s.Others.Select(x => new { x.Value })
            .Union(s.Rows.Select(x => new { Value = x.Id })).OrderBy(x => x.Value).Take(2)).Where(x => x.Value < 3)),
        ["chain bare"] = s => S(s.Rows.Select(x => x.Value)
            .Union(s.Others.Select(x => x.Value))
            .Concat(s.Rows.Select(x => x.Id))),
        ["intersect where"] = s => S(s.Rows.Select(x => new { x.Name, x.Value })
            .Intersect(s.Others.Select(x => new { x.Name, x.Value })).Where(x => x.Value == 1)),
        ["except order"] = s => S(s.Rows.Select(x => new { x.Name, x.Value })
            .Except(s.Others.Select(x => new { x.Name, x.Value })).OrderByDescending(x => x.Value), false),
        ["except count"] = s => "" + s.Rows.Select(x => new { x.Name, x.Value })
            .Except(s.Others.Select(x => new { x.Name, x.Value })).Count(),
        ["intersect then union"] = s => S(s.Rows.Select(x => new { x.Value })
            .Intersect(s.Others.Select(x => new { x.Value }))
            .Union(s.Rows.Select(x => new { Value = x.Id }))),
        ["distinct src where"] = s => S(s.Rows.Select(x => new { x.Name, x.Value }).Distinct()
            .Union(s.Others.Select(x => new { x.Name, x.Value })).Where(x => x.Value > 1 && x.Name == null)),
        ["distinct src count"] = s => "" + s.Rows.Select(x => new { x.Name, x.Value }).Distinct()
            .Union(s.Others.Select(x => new { x.Name, x.Value })).Count(),
        ["distinct src first"] = s => "" + s.Rows.Select(x => new { x.Name, x.Value }).Distinct()
            .Union(s.Others.Select(x => new { x.Name, x.Value })).OrderBy(x => x.Value).First(),
        ["group src where"] = s => S(s.Rows.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })
            .Concat(s.Others.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })).Where(x => x.N > 1)),
        ["group src order"] = s => S(s.Rows.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })
            .Concat(s.Others.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })).OrderByDescending(x => x.Key).Take(2), false),
        ["group src count"] = s => "" + s.Rows.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })
            .Concat(s.Others.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })).Count(x => x.N == 1),
        ["group src first"] = s => "" + s.Rows.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })
            .Concat(s.Others.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })).OrderByDescending(x => x.Key).First(),
        ["group src max"] = s => "" + s.Rows.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })
            .Concat(s.Others.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })).Max(x => x.Key),
        ["join src where"] = s => S(s.Rows.Select(x => new { x.Id, L = x.Ref == null ? null : x.Ref.Label })
            .Concat(s.Rows.Select(x => new { x.Id, L = x.Name })).Where(x => x.L == null)),
        ["join src order"] = s => S(s.Rows.Where(x => x.Ref != null).Select(x => new { x.Id, L = x.Ref!.Label })
            .Concat(s.Others.Select(x => new { x.Id, L = x.Name })).OrderBy(x => x.L).ThenBy(x => x.Id).Take(4), false),
        ["join src count"] = s => "" + s.Rows.Where(x => x.Ref != null).Select(x => new { x.Id, L = x.Ref!.Label })
            .Concat(s.Others.Select(x => new { x.Id, L = x.Name })).Count(),
        ["join src first"] = s => "" + s.Rows.Where(x => x.Ref != null).Select(x => new { x.Id, L = x.Ref!.Label })
            .Concat(s.Others.Select(x => new { x.Id, L = x.Name })).OrderBy(x => x.L).ThenBy(x => x.Id).First(),
        ["entity count"] = s => "" + s.Rows.Select(x => new { E = x, x.Name })
            .Concat(s.Rows.Select(x => new { E = x, x.Name })).Count(),
        ["contains bare"] = s => "" + s.Rows.Select(x => x.Value)
            .Union(s.Others.Select(x => x.Value)).Contains(9) + s.Rows.Select(x => x.Value)
            .Union(s.Others.Select(x => x.Value)).Contains(77),
        ["contains bare null"] = s => "" + s.Rows.Select(x => x.Name)
            .Union(s.Others.Select(x => x.Name)).Contains(Null) + s.Rows.Select(x => x.Id)
            .Union(s.Others.Select(x => x.Id)).Contains(Three),
        ["contains bare mixed"] = s => "" + s.Rows.Select(x => x.Value * 2)
            .Concat(s.Others.Select(x => x.Value)).Contains(9) + s.Rows.Select(x => x.Id)
            .Concat(s.Others.Select(x => x.Value * 2)).Contains(18),
        ["contains enum"] = s => "" + s.Rows.Select(x => x.Text)
            .Concat(s.Others.Select(x => x.Text)).Contains(Kind.High),
        ["mixed bare sum"] = s => "" + s.Rows.Select(x => x.Value * 2)
            .Concat(s.Others.Select(x => x.Value)).Sum() + "," + s.Rows.Select(x => x.Id)
            .Concat(s.Others.Select(x => x.Value * 2)).Max(),
        ["max date"] = s => "" + s.Rows.Select(x => new { D = x.When })
            .Concat(s.Rows.Select(x => new { D = x.When })).Max(x => x.D).ToString("O"),
        ["min date bare"] = s => "" + s.Rows.Select(x => x.When)
            .Concat(s.Rows.Select(x => x.When)).Min().ToString("O"),
        ["first date"] = s => "" + s.Rows.Select(x => new { x.When })
            .Concat(s.Rows.Select(x => new { x.When })).OrderBy(x => x.When).First().When.ToString("O"),
        ["all opt"] = s => "" + s.Rows.Select(x => new { x.Opt })
            .Concat(s.Others.Select(x => new { x.Opt })).All(x => x.Opt < 50) + s.Rows.Where(x => x.Opt != null).Select(x => new { x.Opt })
            .Concat(s.Others.Where(x => x.Opt != null).Select(x => new { x.Opt })).All(x => x.Opt < 50),
        ["all computed"] = s => "" + s.Rows.Select(x => new { V = x.Value * 2 })
            .Concat(s.Others.Select(x => new { V = x.Value })).All(x => x.V < 50) + s.Rows.Select(x => new { V = x.Value * 2 })
            .Concat(s.Others.Select(x => new { V = x.Value })).All(x => x.V < 9),
        ["all computed opt"] = s => "" + s.Rows.Select(x => new { V = x.Opt * 2 })
            .Concat(s.Others.Select(x => new { V = x.Opt })).All(x => x.V < 50),
        ["all group"] = s => "" + s.Rows.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })
            .Concat(s.Others.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })).All(x => x.N < 3),
        ["group src last"] = s => "" + s.Rows.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })
            .Concat(s.Others.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })).OrderBy(x => x.Key).Last(),
        ["group src distinct"] = s => S(s.Rows.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })
            .Concat(s.Others.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })).Distinct()),
        ["group src chain"] = s => S(s.Rows.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })
            .Concat(s.Others.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() }))
            .Union(s.Rows.Select(x => new { Key = x.Value, N = x.Id }))),
        ["group src sum"] = s => "" + s.Rows.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })
            .Concat(s.Others.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })).Where(x => x.Key > 1).Sum(x => x.N),
        ["group bare min"] = s => "" + s.Rows.GroupBy(x => x.Value).Select(z => z.Count())
            .Concat(s.Others.GroupBy(x => x.Value).Select(z => z.Count())).Max(),
        ["group bare where"] = s => S(s.Rows.GroupBy(x => x.Value).Select(z => z.Count())
            .Concat(s.Others.GroupBy(x => x.Value).Select(z => z.Count())).Where(x => x > 1)),
        ["distinct src chain"] = s => S(s.Rows.Select(x => new { x.Value }).Distinct()
            .Concat(s.Others.Select(x => new { x.Value }))
            .Concat(s.Rows.Select(x => new { Value = x.Id })).Where(x => x.Value > 2)),
        ["distinct src distinct"] = s => S(s.Rows.Select(x => new { x.Value }).Distinct()
            .Concat(s.Others.Select(x => new { x.Value })).Distinct()),
        ["distinct src optional"] = s => S(s.Rows.Select(x => new { x.Value }).Distinct()
            .Concat(s.Others.Select(x => new { Value = x.Value * 2 })).Where(x => x.Value > 9)),
        ["chain except right"] = s => S(s.Rows.Select(x => new { x.Value })
            .Except(s.Others.Select(x => new { x.Value })
            .Union(s.Rows.Where(x => x.Id == 3).Select(x => new { x.Value })))),
        ["chain intersect last"] = s => S(s.Rows.Select(x => new { x.Value })
            .Concat(s.Others.Select(x => new { x.Value }))
            .Intersect(s.Rows.Select(x => new { Value = x.Id }))),
        ["chain right intersect"] = s => S(s.Rows.Select(x => new { x.Value })
            .Concat(s.Others.Select(x => new { x.Value })
            .Intersect(s.Rows.Select(x => new { x.Value })))),
        ["chain right except in"] = s => S(s.Rows.Select(x => new { x.Value })
            .Intersect(s.Others.Select(x => new { x.Value })
            .Except(s.Rows.Where(x => x.Id == 1).Select(x => new { x.Value })))),
        ["chain const later"] = s => S(s.Rows.Select(x => new { x.Value })
            .Concat(s.Others.Select(x => new { x.Value }))
            .Concat(s.Rows.Select(x => new { Value = 5 })).Where(x => x.Value == 5)),
        ["chain ids"] = s => S(s.Rows.Select(x => x.Id)
            .Concat(s.Others.Select(x => x.Value))
            .Concat(s.Rows.Select(x => x.Value * 3)).OrderBy(x => x), false),
        ["last unordered"] = s => "" + s.Rows.Select(x => new { x.Value })
            .Concat(s.Others.Select(x => new { x.Value })).Last(),
        ["join chain"] = s => S(s.Rows.Where(x => x.Ref != null).Select(x => new { x.Id, L = x.Ref!.Label })
            .Concat(s.Others.Select(x => new { x.Id, L = x.Name }))
            .Concat(s.Rows.Select(x => new { x.Id, L = x.Name })).Where(x => x.L == "a")),
        ["take before"] = s => S(s.Rows.OrderBy(x => x.Id).Take(2).Select(x => new { x.Value })
            .Concat(s.Others.OrderBy(x => x.Id).Take(1).Select(x => new { x.Value })).Where(x => x.Value < 2)),
        ["param where in both"] = s => S(s.Rows.Select(x => new { V = x.Value + Three })
            .Concat(s.Others.Select(x => new { V = x.Value })).Where(x => x.V == Three + 1)),
        ["distinct chain groupby"] = s => S(s.Rows.Select(x => new { x.Value }).Distinct()
            .Concat(s.Others.Select(x => new { x.Value }))
            .Concat(s.Rows.Select(x => new { Value = x.Id })).GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })),
        ["distinct where groupby"] = s => S(s.Rows.Select(x => new { x.Value }).Distinct()
            .Concat(s.Others.Select(x => new { x.Value })).Where(x => x.Value > 1).GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })),
        ["distinct distinct groupby"] = s => S(s.Rows.Select(x => new { x.Value }).Distinct()
            .Concat(s.Others.Select(x => new { x.Value })).Distinct().GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })),
        ["group where groupby"] = s => S(s.Rows.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })
            .Concat(s.Others.GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })).Where(x => x.Key < 6).GroupBy(x => x.N).Select(z => new { z.Key, N = z.Count() })),
        ["computed distinct 2nd nullable"] = s => S(s.Rows.Select(x => new { V = x.Opt }).Distinct()
            .Concat(s.Others.Select(x => new { V = x.Opt * 2 })).Where(x => x.V < 5)),
        ["decimal max"] = s => "" + s.Rows.Select(x => new { x.Price })
            .Concat(s.Rows.Select(x => new { x.Price })).Max(x => x.Price) + s.Rows.Select(x => x.Price)
            .Concat(s.Rows.Select(x => x.Price)).Average(),
        ["member vs member computed"] = s => S(s.Rows.Select(x => new { x.Id, V = x.Value * 2 })
            .Concat(s.Others.Select(x => new { x.Id, V = x.Value })).Where(x => x.Id * 2 == x.V)),
        ["nullable member vs member"] = s => S(s.Rows.Select(x => new { x.Value, x.Opt })
            .Concat(s.Others.Select(x => new { x.Value, x.Opt })).Where(x => x.Opt != x.Value)),
        ["nullable mixed vs member"] = s => S(s.Rows.Select(x => new { x.Value, O = x.Opt * 1 })
            .Concat(s.Others.Select(x => new { x.Value, O = x.Opt })).Where(x => x.O == null || x.O == x.Value)),
        ["constant leaf 2"] = s => S(s.Rows.Select(x => new { x.Id, K = x.Name })
            .Concat(s.Others.Select(x => new { x.Id, K = (string?)"b" })).Where(x => x.K == "b")),
        ["coalesced null"] = s => S(s.Rows.Select(x => new { V = x.Opt ?? 0 })
            .Concat(s.Others.Select(x => new { V = x.Value })).Where(x => x.V < 5)),
        ["conditional null test"] = s => S(s.Rows.Select(x => new { V = x.Opt == null ? -1 : x.Opt.Value })
            .Concat(s.Others.Select(x => new { V = x.Value })).Where(x => x.V < 5)),
        ["nullable read of a missing owned object"] = s => S(s.Rows.Select(x => new { x.Id, V = x.Own == null ? null : (int?)x.Own.Num })
            .Concat(s.Others.Select(x => new { x.Id, V = x.Opt })).Where(x => x.V == null)),
        ["bare sum of nullable values"] = s => "" + s.Rows.Select(x => x.Opt)
            .Concat(s.Others.Select(x => x.Opt)).Sum(),
        ["distinct then bare sum"] = s => "" + s.Rows.Select(x => x.Value).Distinct()
            .Concat(s.Others.Select(x => x.Value)).Sum(),
        ["distinct then bare contains"] = s => "" + s.Rows.Select(x => x.Value).Distinct()
            .Concat(s.Others.Select(x => x.Value)).Contains(9),
        ["distinct then bare where"] = s => S(s.Rows.Select(x => x.Value).Distinct()
            .Concat(s.Others.Select(x => x.Value)).Where(x => x > 2)),
        ["computed distinct then where"] = s => S(s.Rows.Select(x => new { V = x.Value * 2 }).Distinct()
            .Concat(s.Others.Select(x => new { V = x.Value })).Where(x => x.V > 4)),
        ["distinct then enum stored as a string"] = s => S(s.Rows.Select(x => x.Text).Distinct()
            .Concat(s.Others.Select(x => x.Text)).Where(x => x == Kind.High)),
        ["distinct then local date"] = s => S(s.Rows.Select(x => new { x.When }).Distinct()
            .Concat(s.Rows.Select(x => new { x.When })).Where(x => x.When == Date)),
        ["distinct then computed sort"] = s => S(s.Rows.Select(x => new { x.Value }).Distinct()
            .Concat(s.Others.Select(x => new { x.Value })).OrderBy(x => -x.Value), false),
        ["computed sort"] = s => S(s.Rows.Select(x => new { x.Id, x.Value })
            .Concat(s.Others.Select(x => new { x.Id, x.Value })).OrderBy(x => x.Value * 10 + x.Id), false),
        ["group count then bare max"] = s => "" + s.Rows.GroupBy(x => x.Value).Select(g => g.Count())
            .Concat(s.Others.Select(x => x.Value)).Max(),
        ["nullable read of a missing owned object, negated"] = s => S(s.Rows.Select(x => new { x.Id, V = x.Own == null ? null : (int?)x.Own.Num })
            .Concat(s.Others.Select(x => new { x.Id, V = x.Opt })).Where(x => !(x.V < 3))),
        ["nullable reads of a missing owned object"] = s => S(s.Rows.Select(x => new { x.Id, V = x.Own == null ? null : (int?)x.Own.Num })
            .Concat(s.Rows.Select(x => new { x.Id, V = x.Own == null ? null : (int?)x.Own.Num })).Where(x => !(x.V > 3) || x.V == 4)),
        ["nullable read of a missing reference"] = s => S(s.Rows.Select(x => new { x.Id, V = x.Ref == null ? null : (int?)x.Ref.Num })
            .Concat(s.Others.Select(x => new { x.Id, V = x.Opt })).Where(x => !(x.V < 3))),
        ["group maximum"] = s => S(s.Rows.GroupBy(x => x.Name).Select(g => new { g.Key, V = g.Max(x => x.Value) })
            .Concat(s.Others.Select(x => new { Key = x.Name, V = x.Value })).Where(x => x.V > 2)),
        ["whole entity union, group, sum"] = s => "" + s.Rows
            .Union(s.Rows).GroupBy(x => x.Value).Select(g => new { g.Key, N = g.Count() }).Sum(x => x.N),
        ["dto"] = s => S(s.Rows.Select(x => new Shape { V = x.Value, W = x.Name })
            .Concat(s.Others.Select(x => new Shape { V = x.Value, W = x.Name })).Where(x => x.V > 2 && x.W != null))
    };

    // These have no translation yet.
    private static readonly Dictionary<string, Func<ISource, string>> Refused = new()
    {
        // Reading a null as a non-nullable value throws. These don't read it, so an answer would hide it.
        ["filter on the value of a null"] = s => S(s.Rows.Select(x => new { V = x.Opt!.Value })
            .Concat(s.Others.Select(x => new { V = x.Value })).Where(x => x.V > 0)),
        ["count by the value of a null in the second operand"] = s => "" + s.Rows.Select(x => new { V = x.Value })
            .Concat(s.Others.Select(x => new { V = x.Opt!.Value })).Count(x => x.V < 5),
        ["sum of the value of a null"] = s => "" + s.Rows.Select(x => new { V = x.Opt!.Value })
            .Concat(s.Others.Select(x => new { V = x.Value })).Sum(x => x.V),
        ["first by the value of a null"] = s => "" + s.Rows.Select(x => new { V = (int)x.Opt! })
            .Concat(s.Others.Select(x => new { V = x.Value })).OrderByDescending(x => x.V).First(),
        ["bare sum of the value of a null"] = s => "" + s.Rows.Select(x => x.Value)
            .Concat(s.Others.Select(x => x.Opt!.Value)).Sum(),
        ["bare average with a missing owned object"] = s => "" + s.Rows.Select(x => x.Value)
            .Concat(s.Rows.Select(x => x.Own!.Num)).Average(),
        ["bare maximum with a missing owned object"] = s => "" + s.Rows.Select(x => x.Value)
            .Concat(s.Rows.Select(x => x.Own!.Num)).Max(),
        ["computed value of a missing reference"] = s => S(s.Rows.Select(x => new { V = x.Ref!.Num * 2 })
            .Concat(s.Others.Select(x => new { V = x.Value })).Where(x => x.V > 5)),
        ["computed value of a missing owned object"] = s => "" + s.Rows.Select(x => new { V = x.Own!.Num * 2 })
            .Concat(s.Others.Select(x => new { V = x.Value })).Count(x => x.V < 100),
        ["group by the value of a null"] = s => "" + s.Rows.Select(x => new { V = x.Value })
            .Concat(s.Rows.GroupBy(x => x.Opt!.Value).Select(g => new { V = g.Key })).Count(x => x.V < 100),
        ["group maximum of the value of a null"] = s => "" + s.Rows.Select(x => new { V = x.Value })
            .Concat(s.Rows.GroupBy(x => x.Id).Select(g => new { V = g.Max(y => y.Opt!.Value) })).Count(x => x.V < 100),
        ["distinct value of a null"] = s => "" + s.Rows.Select(x => new { V = x.Value })
            .Concat(s.Rows.Select(x => new { V = x.Opt!.Value }).Distinct()).Count(x => x.V < 100),
        ["distinct first, then the value of a null"] = s => S(s.Rows.Select(x => new { V = x.Value }).Distinct()
            .Concat(s.Others.Select(x => new { V = x.Opt!.Value })).Where(x => x.V < 3)),

        ["length of a possibly null string"] = s => S(s.Rows.Where(x => x.Name != null).Select(x => new { N = x.Name!.Length })
            .Concat(s.Others.Select(x => new { N = x.Value })).Where(x => x.N < 5)),
        ["enum string order"] = s => S(s.Rows.Select(x => new { x.Id, x.Text })
            .Concat(s.Others.Select(x => new { x.Id, x.Text })).OrderBy(x => x.Text).ThenBy(x => x.Id), false),
        ["max text"] = s => "" + s.Rows.Select(x => new { x.Id, x.Text })
            .Concat(s.Others.Select(x => new { x.Id, x.Text })).Max(x => x.Text),
        ["chain bare right computed"] = s => S(s.Rows.Select(x => x.Value)
            .Concat(s.Others.Select(x => x.Value * 2)
            .Union(s.Rows.Select(x => x.Id * 3)))),
        ["join src num lt"] = s => S(s.Rows.Where(x => x.Ref != null).Select(x => new { x.Id, N = x.Ref!.Num })
            .Concat(s.Others.Select(x => new { x.Id, N = x.Value })).Where(x => x.N < 11)),
        ["group by"] = s => S(s.Rows.Select(x => new { x.Name, x.Value })
            .Concat(s.Others.Select(x => new { x.Name, x.Value })).GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })),
        ["client leaf"] = s => S(s.Rows.Select(x => new { Value = AddHundred(x.Value) })
            .Concat(s.Others.Select(x => new { Value = AddHundred(x.Value) })).Where(x => x.Value > 104)),
        ["client leaf count"] = s => "" + s.Rows.Select(x => new { Value = AddHundred(x.Value) })
            .Concat(s.Others.Select(x => new { Value = AddHundred(x.Value) })).Count(),
        ["upper leaf"] = s => S(s.Rows.Select(x => new { N = x.Name!.ToUpper() })
            .Concat(s.Others.Select(x => new { N = x.Name!.ToUpper() })).Where(x => x.N == "A")),
        ["member computed by the type"] = s => S(s.Rows.Select(x => new Shape { V = x.Value, W = x.Name })
            .Concat(s.Others.Select(x => new Shape { V = x.Value, W = x.Name })).Where(x => x.Twice > 8)),
        ["nested"] = s => S(s.Rows.Select(x => new { x.Id, N = new { x.Value } })
            .Concat(s.Others.Select(x => new { x.Id, N = new { x.Value } })).Where(x => x.N.Value > 2)),
        ["chain const"] = s => S(s.Rows.Select(x => 1)
            .Concat(s.Others.Select(x => x.Value))
            .Concat(s.Rows.Select(x => x.Id))),
        ["take groupby"] = s => S(s.Rows.Select(x => new { x.Value })
            .Concat(s.Others.Select(x => new { x.Value })).OrderBy(x => x.Value).Take(3).GroupBy(x => x.Value).Select(z => new { z.Key, N = z.Count() })),
        ["orderby two concat page"] = s => S(s.Rows.Select(x => new { x.Id, T = 1 })
            .Concat(s.Others.Select(x => new { x.Id, T = 2 })).OrderBy(x => x.T).ThenBy(x => x.Id).Skip(2).Take(3), false),
        ["constant leaf"] = s => S(s.Rows.Select(x => new { x.Id, K = "a" })
            .Concat(s.Others.Select(x => new { x.Id, K = "b" })).Where(x => x.K == "b"))
    };

    // The rows as text, sorted unless the query orders them.
    private static string S<T>(IEnumerable<T> query, bool sort = true)
    {
        var rows = query.ToList().Select(x => x is null ? "null" : x.ToString()!);
        return string.Join(" ", sort ? rows.OrderBy(x => x, StringComparer.Ordinal) : rows);
    }

    private static int AddHundred(int i) => i + 100;

    public enum Kind { Low, High }

    public class Ref
    {
        public int Id { get; set; }
        public int Num { get; set; }
        public string? Label { get; set; }
    }

    public class Owned
    {
        public int Num { get; set; }
    }

    public class Row
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int Value { get; set; }
        public int? Opt { get; set; }
        public Kind Kind { get; set; }
        public Kind Text { get; set; }
        public Guid G { get; set; }
        public DateTime When { get; set; }
        public decimal Price { get; set; }
        public int? RefId { get; set; }
        public Ref? Ref { get; set; }
        public Owned? Own { get; set; }
        public string Code { get; set; } = "";
    }

    public class Other
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public int Value { get; set; }
        public int? Opt { get; set; }
        public Kind Text { get; set; }
    }

    private class Shape
    {
        public int V { get; set; }
        public string? W { get; set; }
        public int Twice => V * 2;
        public override string ToString() => V + ":" + W;
    }

    public interface ISource
    {
        IQueryable<Row> Rows { get; }
        IQueryable<Other> Others { get; }
    }

    private class InMemorySource(List<Row> rows, List<Other> others) : ISource
    {
        public IQueryable<Row> Rows => rows.AsQueryable();
        public IQueryable<Other> Others => others.AsQueryable();
    }

    public class Context(DbContextOptions options) : DbContext(options), ISource
    {
        public IQueryable<Row> Rows => Set<Row>();
        public IQueryable<Other> Others => Set<Other>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Row>(b =>
            {
                b.ToCollection("rows");
                b.Property(x => x.Text).HasConversion<string>();
                b.Property(x => x.When).HasDateTimeKind(DateTimeKind.Local);
                b.OwnsOne(x => x.Own);
            });
            modelBuilder.Entity<Other>(b =>
            {
                b.ToCollection("others");
                b.Property(x => x.Text).HasConversion<string>();
            });
            modelBuilder.Entity<Ref>().ToCollection("refs");
        }
    }

    public class Fixture : TemporaryDatabaseFixture
    {
        public ISource InMemory { get; private set; } = null!;

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();

            var reference = new Ref { Id = 1, Num = 10, Label = "x" };
            List<Row> rows =
            [
                new() { Id = 1, Name = "a", Value = 1, Opt = 1, Text = Kind.High, Kind = Kind.High, G = Guid1, When = Date, Price = 1.5m, Ref = reference, Code = "abc" },
                new() { Id = 2, Value = 2, When = Date.AddDays(1), Price = 2.5m, Own = new() { Num = 4 }, Code = "b" },
                new() { Id = 3, Name = "c", Value = 3, Opt = 7, When = Date, Price = 0.5m, Ref = reference },
                new() { Id = 4, Name = "a", Value = 1, Opt = 1, When = Date }
            ];
            List<Other> others =
            [
                new() { Id = 1, Name = "a", Value = 1, Opt = 1, Text = Kind.High },
                new() { Id = 2, Name = "z", Value = 9 },
                new() { Id = 3, Value = 5, Opt = 3 }
            ];

            await using (var db = CreateContext())
            {
                db.AddRange(rows);
                db.AddRange(others);
                await db.SaveChangesAsync();
            }

            // A document without the Name element, which reads as null.
            OpenCollection("others").Insert(new BsonDocument { { "_id", 4 }, { "Value", 6 }, { "Opt", 2 }, { "Text", "Low" } });
            others.Add(new() { Id = 4, Value = 6, Opt = 2 });

            InMemory = new InMemorySource(rows, others);
        }

        public Context CreateContext(List<string>? logs = null)
            => new(new DbContextOptionsBuilder()
                .UseMongoDB(Client, MongoDatabase.DatabaseNamespace.DatabaseName, o => o.UseQueryProvider(MongoQueryProvider.NativeOnly))
                .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
                .EnableSensitiveDataLogging()
                .LogTo(message => logs?.Add(message))
                .Options);
    }
}
