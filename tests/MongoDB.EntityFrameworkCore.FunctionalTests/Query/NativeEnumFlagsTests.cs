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
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// <c>HasFlag</c> and the bitwise operators over enums and integers, natively, in filters, sorts and projections. LINQ in memory
/// is the oracle, over rows with null and missing values, zero, several flags and the sign bit.
/// </summary>
public class NativeEnumFlagsTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    [Flags]
    public enum F { None = 0, A = 1, B = 2, C = 4, D = 8, High = int.MinValue }

    [Flags]
    public enum LongF : long { None = 0, A = 1, B = 2, Far = 1L << 40 }

    [Flags]
    public enum ByteF : byte { None = 0, A = 1, B = 2, Top = 128 }

    public class Row
    {
        public int Id { get; set; }
        public F Flags { get; set; }
        public F? Maybe { get; set; }
        public LongF Long { get; set; }
        public ByteF Byte { get; set; }
        public F Text { get; set; }
        public int N { get; set; }
        public int? MaybeN { get; set; }
        public long L { get; set; }
        public List<Part> Parts { get; set; } = [];
    }

    public class Part
    {
        public F Flags { get; set; }
    }

    private static readonly Row[] Rows =
    [
        new() { Id = 1, Flags = F.None, Maybe = F.None, Long = LongF.None, Byte = ByteF.None, N = 0, MaybeN = 0, L = 0, Parts = [new() { Flags = F.A }] },
        new() { Id = 2, Flags = F.A, Maybe = F.A, Long = LongF.A, Byte = ByteF.A, N = 1, MaybeN = 1, L = 1, Parts = [new() { Flags = F.A }, new() { Flags = F.B | F.C }] },
        new() { Id = 3, Flags = F.B | F.C, Maybe = F.B | F.C, Long = LongF.B | LongF.Far, Byte = ByteF.B | ByteF.Top, N = 6, MaybeN = 6, L = 1L << 40, Parts = [new() { Flags = F.B }, new() { Flags = F.High | F.B }] },
        new() { Id = 4, Flags = F.A | F.B | F.D, Maybe = null, Long = LongF.Far, Byte = ByteF.Top, N = -1, MaybeN = null, L = -1 },
        new() { Id = 5, Flags = F.High | F.B, Maybe = F.High | F.B, Long = LongF.A | LongF.B, Byte = ByteF.A | ByteF.B, N = int.MinValue, MaybeN = -8, L = long.MinValue },
        // Maybe and MaybeN are missing from the stored document.
        new() { Id = 6, Flags = F.B, Maybe = null, Long = LongF.B, Byte = ByteF.B, N = 13, MaybeN = null, L = 13 }
    ];

    public static readonly TheoryData<string> PredicateNames = new(Predicates().Keys);
    public static readonly TheoryData<string> ExprPredicateNames = new(ExprPredicates().Keys);
    public static readonly TheoryData<string> ProjectionNames = new(Projections().Keys);

    // These have a query-operator form, which servers older than 6.3 (no $bitAnd) also answer.
    private static Dictionary<string, Expression<Func<Row, bool>>> Predicates()
    {
        F? maybeB = F.B;
        F b = F.B, c = F.C, bc = F.B | F.C, high = F.High, none = F.None;
        var far = LongF.Far;
        var top = ByteF.Top;
        var two = 2;
        var minusEight = -8;
        var one = 1L;

        return new()
        {
            ["HasFlag constant"] = r => r.Flags.HasFlag(F.B),
            ["HasFlag several"] = r => r.Flags.HasFlag(F.B | F.C),
            ["HasFlag none"] = r => r.Flags.HasFlag(F.None),
            ["HasFlag sign bit"] = r => r.Flags.HasFlag(F.High),
            ["HasFlag parameter"] = r => r.Flags.HasFlag(b),
            ["HasFlag several parameter"] = r => r.Flags.HasFlag(bc),
            ["HasFlag nullable parameter"] = r => r.Flags.HasFlag(maybeB),
            ["not HasFlag nullable parameter"] = r => !r.Flags.HasFlag(maybeB),
            ["owned All not nullable parameter"] = r => r.Parts.All(p => !p.Flags.HasFlag(maybeB)),
            ["HasFlag of two parameters"] = r => r.Flags.HasFlag(b | c),
            ["HasFlag none parameter"] = r => r.Flags.HasFlag(none),
            ["HasFlag sign bit parameter"] = r => r.Flags.HasFlag(high),
            ["not HasFlag"] = r => !r.Flags.HasFlag(F.B),
            ["not HasFlag parameter"] = r => !r.Flags.HasFlag(b),
            ["HasFlag == false"] = r => r.Flags.HasFlag(F.B) == false,
            ["HasFlag long"] = r => r.Long.HasFlag(LongF.Far),
            ["HasFlag long parameter"] = r => r.Long.HasFlag(far),
            ["HasFlag byte"] = r => r.Byte.HasFlag(ByteF.Top),
            ["HasFlag byte parameter"] = r => r.Byte.HasFlag(top),
            ["HasFlag and other"] = r => r.Flags.HasFlag(F.B) && r.Id > 3,
            ["HasFlag or HasFlag"] = r => r.Flags.HasFlag(F.A) || r.Flags.HasFlag(F.C),
            ["two flags of one field"] = r => r.Flags.HasFlag(F.A) && r.Flags.HasFlag(F.B),
            ["not both"] = r => !(r.Flags.HasFlag(F.A) && r.Flags.HasFlag(F.B)),

            ["& == flag"] = r => (r.Flags & F.B) == F.B,
            ["flag == &"] = r => F.B == (r.Flags & F.B),
            ["flag & field"] = r => (F.B & r.Flags) == F.B,
            ["& != flag"] = r => (r.Flags & F.B) != F.B,
            ["& == other flag"] = r => (r.Flags & (F.B | F.C)) == F.B,
            ["& ~flag"] = r => (r.Flags & ~F.B) == F.None,
            ["& == 0"] = r => (r.Flags & F.B) == 0,
            ["& != 0"] = r => (r.Flags & F.B) != 0,
            ["& != None, several"] = r => (r.Flags & (F.A | F.C)) != F.None,
            ["& == parameter"] = r => (r.Flags & b) == b,
            ["& parameter != 0"] = r => (r.Flags & b) != 0,
            ["& sign bit != 0"] = r => (r.Flags & F.High) != 0,
            ["& sign bit parameter != 0"] = r => (r.Flags & high) != 0,
            ["!(& == flag)"] = r => !((r.Flags & F.B) == F.B),
            ["!(& != 0)"] = r => !((r.Flags & F.B) != 0),
            ["nullable & == flag"] = r => (r.Maybe & F.B) == F.B,
            ["nullable & != flag"] = r => (r.Maybe & F.B) != F.B,
            ["nullable & == 0"] = r => (r.Maybe & F.B) == 0,
            ["nullable & != 0"] = r => (r.Maybe & F.B) != 0,
            ["!(nullable & == flag)"] = r => !((r.Maybe & F.B) == F.B),
            ["nullable & == parameter"] = r => (r.Maybe & b) == b,
            ["nullable & nullable parameter"] = r => (r.Maybe & maybeB) == maybeB,
            ["long & != 0"] = r => (r.Long & LongF.Far) != 0,
            ["byte & != 0"] = r => (r.Byte & ByteF.Top) != 0,
            ["byte & parameter"] = r => (r.Byte & top) == top,
            ["byte & parameter != 0"] = r => (r.Byte & top) != 0,
            ["owned Any"] = r => r.Parts.Any(p => p.Flags.HasFlag(F.B)),
            ["owned Any parameter"] = r => r.Parts.Any(p => (p.Flags & b) == b),
            ["owned Any not"] = r => r.Parts.Any(p => !p.Flags.HasFlag(F.B)),
            ["owned All"] = r => r.Parts.All(p => p.Flags.HasFlag(F.B)),
            ["not owned Any"] = r => !r.Parts.Any(p => (p.Flags & F.B) != 0),
            ["byte & == flag"] = r => (r.Byte & ByteF.Top) == ByteF.Top,

            ["(short) & flag"] = r => ((short)r.Flags & 2) == 2,
            ["(long) & flag"] = r => ((long)r.Flags & (long)F.B) == (long)F.B,
            ["(byte) & top bit"] = r => ((byte)r.N & 128) != 0,
            ["(sbyte?) & flag"] = r => ((sbyte?)r.MaybeN & 64) == 0,
            ["int & == mask"] = r => (r.N & 2) == 2,
            ["int & == 0"] = r => (r.N & 1) == 0,
            ["int & != 0"] = r => (r.N & 12) != 0,
            ["int & negative mask"] = r => (r.N & -8) == -8,
            ["int & negative parameter"] = r => (r.N & minusEight) == minusEight,
            ["int & parameter"] = r => (r.N & two) == two,
            ["nullable int & == 0"] = r => (r.MaybeN & 1) == 0,
            ["nullable int & != 0"] = r => (r.MaybeN & 1) != 0,
            ["long column & parameter"] = r => (r.L & one) == one,
            ["long column & sign"] = r => (r.L & long.MinValue) != 0
        };
    }

    private static Dictionary<string, Expression<Func<Row, bool>>> ExprPredicates()
    {
        var b = F.B;
        F? nothing = null;
        var ab = F.A | F.B;
        var three = 3;

        return new()
        {
            ["flag.HasFlag(field)"] = r => (F.B | F.C).HasFlag(r.Flags),
            ["parameter.HasFlag(field)"] = r => b.HasFlag(r.Flags),
            ["field.HasFlag(field)"] = r => r.Flags.HasFlag(r.Flags),
            ["HasFlag == HasFlag"] = r => r.Flags.HasFlag(F.A) == r.Flags.HasFlag(F.B),
            ["& > 0"] = r => (r.Flags & F.B) > 0,
            ["nullable & > 0"] = r => (r.Maybe & F.B) > 0,
            ["int parameter & (int)column == (int)column"] = r => (three & (int)r.Flags) == (int)r.Flags,
            ["parameter & column == column"] = r => (ab & r.Flags) == r.Flags,
            ["parameter & column != column"] = r => (ab & r.Flags) != r.Flags,
            ["int parameter & (int)byte column == (int)byte column"] = r => (three & (int)r.Byte) == (int)r.Byte,
            ["| == flags"] = r => (r.Flags | F.B) == (F.A | F.B | F.D),
            ["| > 0"] = r => (r.Flags | F.C) > 0,
            ["^ == flag"] = r => (r.Flags ^ F.B) == F.C,
            ["~ & != 0"] = r => (~r.Flags & F.A) != 0,
            ["nullable & null parameter"] = r => (r.Maybe & nothing) == null,
            ["nullable & null parameter > 0"] = r => (r.Maybe & nothing) > 0,
            ["nullable & == null"] = r => (r.Maybe & F.B) == null,
            ["nullable | != null"] = r => (r.Maybe | F.B) != null,
            ["byte |"] = r => (r.Byte | ByteF.A) == (ByteF.A | ByteF.B),
            ["byte ^"] = r => (r.Byte ^ ByteF.A) == ByteF.B,
            ["long |"] = r => (r.Long | LongF.A) == (LongF.A | LongF.B),
            ["cast to int"] = r => ((int)r.Flags & 2) == 2 && ((int)r.Flags | 1) > 2,
            ["int |"] = r => (r.N | 1) == 7
        };
    }

    private static Dictionary<string, Func<IQueryable<Row>, IQueryable<object?>>> Projections()
    {
        var b = F.B;
        var top = ByteF.Top;
        var two = 2;

        return new()
        {
            ["enum &"] = q => q.Select(r => new { r.Id, V = r.Flags & F.B }),
            ["enum |"] = q => q.Select(r => new { r.Id, V = r.Flags | F.B }),
            ["enum ^"] = q => q.Select(r => new { r.Id, V = r.Flags ^ F.B }),
            ["enum ~"] = q => q.Select(r => new { r.Id, V = ~r.Flags }),
            ["enum & parameter"] = q => q.Select(r => new { r.Id, V = r.Flags & b }),
            ["nullable enum &"] = q => q.Select(r => new { r.Id, V = r.Maybe & F.B }),
            ["nullable enum |"] = q => q.Select(r => new { r.Id, V = r.Maybe | F.B }),
            ["byte enum & parameter"] = q => q.Select(r => new { r.Id, V = r.Byte & top }),
            ["long enum |"] = q => q.Select(r => new { r.Id, V = r.Long | LongF.A }),
            ["byte enum |"] = q => q.Select(r => new { r.Id, V = r.Byte | ByteF.Top }),
            ["HasFlag"] = q => q.Select(r => new { r.Id, V = r.Flags.HasFlag(F.B) }),
            ["HasFlag parameter"] = q => q.Select(r => new { r.Id, V = r.Flags.HasFlag(b) }),
            ["not HasFlag"] = q => q.Select(r => new { r.Id, V = !r.Flags.HasFlag(F.B) }),
            ["& == flag"] = q => q.Select(r => new { r.Id, V = (r.Flags & F.B) == F.B, W = (r.Flags & F.B) == F.C }),
            ["nullable & == flag"] = q => q.Select(r => new { r.Id, V = (r.Maybe & F.B) == F.B }),
            ["conditional"] = q => q.Select(r => new { r.Id, V = r.Flags.HasFlag(F.B) ? "yes" : "no" }),
            ["int &"] = q => q.Select(r => new { r.Id, V = r.N & 3 }),
            ["int |"] = q => q.Select(r => new { r.Id, V = r.N | 4 }),
            ["int ^ parameter"] = q => q.Select(r => new { r.Id, V = r.N ^ two }),
            ["int ~"] = q => q.Select(r => new { r.Id, V = ~r.N }),
            ["nullable int &"] = q => q.Select(r => new { r.Id, V = r.MaybeN & 3 }),
            ["long |"] = q => q.Select(r => new { r.Id, V = r.L | 4 }),
            ["bitwise in arithmetic"] = q => q.Select(r => new { r.Id, V = (r.Id | 8) + 1 }),
            ["sort"] = q => q.OrderBy(r => r.Id & 1).ThenBy(r => r.Id).Select(r => new { r.Id }),
            ["sort by flag"] = q => q.OrderBy(r => r.Flags.HasFlag(F.B)).ThenBy(r => r.Id).Select(r => new { r.Id }),
            ["sort by enum &"] = q => q.OrderBy(r => r.Flags & (F.A | F.B)).ThenBy(r => r.Id).Select(r => new { r.Id })
        };
    }

    [Theory]
    [MemberData(nameof(PredicateNames))]
    public void Predicate_with_a_query_operator_form(string name)
    {
        var predicate = Predicates()[name];
        var stages = AssertSameRows(predicate);

        Assert.DoesNotContain("$expr", stages);
        Assert.Contains("$bits", stages);
    }

    [Theory]
    [MemberData(nameof(ExprPredicateNames))]
    public void Predicate_evaluated_as_an_expression(string name)
    {
        if (database.TestServer.SupportsBitwiseOperators)
        {
            Assert.Contains("$expr", AssertSameRows(ExprPredicates()[name]));
        }
    }

    [Theory]
    [MemberData(nameof(ProjectionNames))]
    public void Projection_and_sort(string name)
    {
        if (!database.TestServer.SupportsBitwiseOperators)
        {
            return;
        }

        var query = Projections()[name];
        var ordered = name.StartsWith("sort", StringComparison.Ordinal);
        List<string?> Run(IQueryable<Row> rows)
        {
            var values = query(rows).AsEnumerable().Select(v => v?.ToString()).ToList();
            return ordered ? values : values.Order().ToList();
        }

        var expected = Run(Rows.AsQueryable());
        var collection = Seed();
        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
        {
            using var db = Create(collection, mode);
            Assert.Equal(expected, Run(db.Entities.AsNoTracking()));
        }
    }

    [Fact]
    public void Bare_projection()
    {
        if (!database.TestServer.SupportsBitwiseOperators)
        {
            return;
        }

        var collection = Seed();
        AssertSame(q => q.Select(r => r.Flags & F.B));
        AssertSame(q => q.Select(r => ~r.Flags));
        AssertSame(q => q.Select(r => r.Maybe | F.B));
        AssertSame(q => q.Select(r => r.Byte ^ ByteF.Top));
        AssertSame(q => q.Select(r => r.N | 4));
        AssertSame(q => q.Select(r => ~r.MaybeN));
        AssertSame(q => q.Select(r => r.Flags.HasFlag(F.B)));

        void AssertSame<T>(Func<IQueryable<Row>, IQueryable<T>> query)
        {
            var expected = query(Rows.AsQueryable().OrderBy(r => r.Id)).ToList();
            foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
            {
                using var db = Create(collection, mode);
                Assert.Equal(expected, query(db.Entities.AsNoTracking().OrderBy(r => r.Id)).ToList());
            }
        }
    }

    [Fact]
    public void Group_distinct_aggregate_and_update()
    {
        if (!database.TestServer.SupportsBitwiseOperators)
        {
            return;
        }

        using var db = Create(Seed(), MongoQueryProvider.NativeOnly);
        var rows = Rows.AsQueryable();
        var entities = db.Entities.AsNoTracking();

        AssertSame(q => q.GroupBy(r => r.Flags & F.B).Select(g => new { g.Key, Count = g.Count() }));
        AssertSame(q => q.GroupBy(r => r.Maybe & F.B).Select(g => new { g.Key, Count = g.Count() }));
        AssertSame(q => q.Select(r => r.Maybe | F.A).Distinct());
        Assert.Equal(rows.Sum(r => r.N & 3), entities.Sum(r => r.N & 3));
        Assert.Equal(rows.Max(r => r.Id | 8), entities.Max(r => r.Id | 8));
        Assert.Equal(rows.Count(r => r.Flags.HasFlag(F.B)), entities.Count(r => r.Flags.HasFlag(F.B)));
        Assert.Equal(rows.All(r => r.Flags.HasFlag(F.B)), entities.All(r => r.Flags.HasFlag(F.B)));

#if !EF8
        Assert.Equal(2, db.Entities.Where(r => r.Flags.HasFlag(F.A)).ExecuteUpdate(s => s.SetProperty(r => r.Flags, r => r.Flags | F.C)));
        Assert.Equal([F.A | F.C, F.A | F.B | F.C | F.D], entities.Where(r => r.Flags.HasFlag(F.A)).OrderBy(r => r.Id).Select(r => r.Flags));
#endif

        void AssertSame<T>(Func<IQueryable<Row>, IQueryable<T>> query)
            => Assert.Equal(
                query(rows).AsEnumerable().Select(v => v?.ToString()).Order(),
                query(entities).AsEnumerable().Select(v => v?.ToString()).Order());
    }

    // Enum.HasFlag throws for a null flag. In a query no value has it, as for the relational providers.
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void No_value_has_a_null_flag(MongoQueryProvider mode)
    {
        if (!database.TestServer.SupportsBitwiseOperators)
        {
            return;
        }

        using var db = Create(Seed(), mode);
        var entities = db.Entities.AsNoTracking();
        F? nothing = null;

        Assert.Contains(Rows, r => r.Maybe is null);
        AssertHasFlag(r => r.Maybe is { } flag && r.Flags.HasFlag(flag), r => r.Flags.HasFlag(r.Maybe!.Value));
        AssertHasFlag(r => r.Maybe is { } flag && r.Flags.HasFlag(flag), r => r.Flags.HasFlag(r.Maybe!));
        AssertHasFlag(r => r.Maybe is { } flag && F.B.HasFlag(flag), r => F.B.HasFlag(r.Maybe!.Value));
        AssertHasFlag(r => r.Maybe is { } flag && flag.HasFlag(flag), r => r.Maybe!.Value.HasFlag(r.Maybe!.Value));
        AssertHasFlag(_ => false, r => r.Flags.HasFlag((F?)null!));
        AssertHasFlag(_ => false, r => r.Flags.HasFlag(default(F?)!));
        AssertHasFlag(_ => false, r => r.Flags.HasFlag(nothing!));
        AssertHasFlag(_ => false, r => r.Maybe!.Value.HasFlag(nothing!));

        void AssertHasFlag(Func<Row, bool> expected, Expression<Func<Row, bool>> hasFlag)
        {
            var not = Expression.Lambda<Func<Row, bool>>(Expression.Not(hasFlag.Body), hasFlag.Parameters);
            Assert.Equal(Rows.Where(expected).Select(r => r.Id), entities.Where(hasFlag).AsEnumerable().Select(r => r.Id).Order());
            Assert.Equal(Rows.Where(r => !expected(r)).Select(r => r.Id), entities.Where(not).AsEnumerable().Select(r => r.Id).Order());
            Assert.Equal(Rows.OrderBy(r => r.Id).Select(expected), entities.OrderBy(r => r.Id).Select(hasFlag).ToList());
        }
    }

    [Fact]
    public void A_flag_parameter_is_read_on_every_execution()
    {
        var collection = Seed();
        using var db = Create(collection, MongoQueryProvider.NativeOnly);

        foreach (var flag in new[] { F.B, F.High, F.None, F.A | F.B, F.B })
        {
            AssertIds(r => r.Flags.HasFlag(flag), db);
            AssertIds(r => (r.Maybe & flag) != flag, db);
            AssertIds(r => (r.Maybe & flag) == 0, db);
        }

        foreach (var flag in new F?[] { F.B, null, F.High, F.None })
        {
            AssertIds(r => (r.Maybe & flag) == flag, db);
            AssertIds(r => (r.Maybe & flag) != flag, db);
            AssertIds(r => (r.Flags & flag) == 0, db);
            AssertIds(r => (r.Flags & flag) != 0, db);

            Assert.Equal(
                Rows.Where(r => flag is { } f && r.Flags.HasFlag(f)).Select(r => r.Id),
                db.Entities.AsNoTracking().Where(r => r.Flags.HasFlag(flag!)).AsEnumerable().Select(r => r.Id).Order());
            Assert.Equal(
                Rows.Where(r => !(flag is { } f && r.Flags.HasFlag(f))).Select(r => r.Id),
                db.Entities.AsNoTracking().Where(r => !r.Flags.HasFlag(flag!)).AsEnumerable().Select(r => r.Id).Order());
        }

        static void AssertIds(Expression<Func<Row, bool>> predicate, SingleEntityDbContext<Row> db)
            => Assert.Equal(
                Rows.AsQueryable().Where(predicate).Select(r => r.Id).ToList(),
                db.Entities.AsNoTracking().Where(predicate).AsEnumerable().Select(r => r.Id).Order());
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void An_enum_stored_as_a_string_is_refused_on_the_server(MongoQueryProvider mode)
    {
        var collection = Seed();
        using var db = Create(collection, mode);
        var messages = new List<string>
        {
            Assert.ThrowsAny<Exception>(() => db.Entities.Where(r => r.Text.HasFlag(F.B)).ToList()).Message,
            Assert.ThrowsAny<Exception>(() => db.Entities.Where(r => (r.Text & F.B) == F.B).ToList()).Message
        };

        // In the final Select the client evaluates it.
        database.MongoDatabase.GetCollection<BsonDocument>(collection.CollectionNamespace.CollectionName)
            .UpdateOne(new BsonDocument("_id", 3), new BsonDocument("$set", new BsonDocument("Text", "B, C")));
        var rows = db.Entities.AsNoTracking().OrderBy(r => r.Id);
        Assert.Contains(rows.AsEnumerable(), r => r.Text.HasFlag(F.B));
        Assert.Equal(rows.AsEnumerable().Select(r => r.Text & F.B), rows.Select(r => new { V = r.Text & F.B }).ToList().Select(r => r.V));
        Assert.Equal(rows.AsEnumerable().Select(r => r.Text.HasFlag(F.B)), rows.Select(r => new { V = r.Text.HasFlag(F.B) }).ToList().Select(r => r.V));

        // The default mode names the property. NativeOnly has only its general message.
        var expected = mode == MongoQueryProvider.Native ? "Text" : "NativeOnly";
        Assert.All(messages, m => Assert.Contains(expected, m));
    }

    private string AssertSameRows(Expression<Func<Row, bool>> predicate)
    {
        var expected = Rows.AsQueryable().Where(predicate).Select(r => r.Id).Order().ToList();
        var collection = Seed();
        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
        {
            using var db = Create(collection, mode);
            Assert.Equal(expected, db.Entities.AsNoTracking().Where(predicate).AsEnumerable().Select(r => r.Id).Order());
        }

        var logs = new List<string>();
        using var logged = Create(collection, MongoQueryProvider.NativeOnly, logs);
        _ = logged.Entities.AsNoTracking().Where(predicate).ToList();
        return Assert.Single(logs, l => l.Contains("$match"));
    }

    private static SingleEntityDbContext<Row> Create(TestCollection<Row> collection, MongoQueryProvider mode, List<string>? logs = null)
        => SingleEntityDbContext.Create(
            collection,
            mb =>
            {
                mb.Entity<Row>().Property(r => r.Text).HasConversion<string>();
                mb.Entity<Row>().OwnsMany(r => r.Parts);
            },
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                if (logs is not null)
                {
                    b.LogTo(logs.Add).EnableSensitiveDataLogging();
                }

                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });

    private TestCollection<Row> Seed()
    {
        var name = TemporaryDatabaseFixtureBase.CreateCollectionName("enumflags") + Guid.NewGuid().ToString("N")[..8];
        var collection = database.OpenCollection<Row>(name);
        using (var db = Create(collection, MongoQueryProvider.NativeOnly))
        {
            db.Entities.AddRange(Rows);
            db.SaveChanges();
        }

        database.MongoDatabase.GetCollection<BsonDocument>(name).UpdateOne(
            "{ _id: 6 }", "{ $unset: { Maybe: 1, MaybeN: 1 } }");
        return collection;
    }
}
