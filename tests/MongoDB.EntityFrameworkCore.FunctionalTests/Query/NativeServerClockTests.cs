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
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// The current date and time in a query is the server's (<c>$$NOW</c>), never the client's (#281). The dates of the rows are days away from now, so
/// a difference between the clocks of the server and the client doesn't matter.
/// </summary>
public class NativeServerClockTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Row
    {
        public int Id { get; set; }
        public int Days { get; set; }
        public DateTime At { get; set; }
        public DateTime? Maybe { get; set; }
        public DateTime Local { get; set; }
        public DateTimeOffset Offset { get; set; }
        public DateTimeOffset? MaybeOffset { get; set; }
        public DateOnly Day { get; set; }
        public TimeOnly Time { get; set; }
        public DateTime AsText { get; set; }
        public DateTime AsTicks { get; set; }
        public string Text { get; set; } = "";
        public List<DateTime> Dates { get; set; } = [];
        public List<Item> Items { get; set; } = [];
        public Item? One { get; set; }
    }

    public class Item
    {
        public DateTime At { get; set; }
        public int N { get; set; }
    }

    private static readonly DateTime Start = new(DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc);

    private static readonly List<Row> Rows = [CreateRow(1, -10), CreateRow(2, 10), CreateRow(3, -10, hasOptional: false), CreateRow(4, -400), CreateRow(5, 400)];

    private static Row CreateRow(int id, int days, bool hasOptional = true)
    {
        var at = Start.AddDays(days);
        return new Row
        {
            Id = id,
            Days = days,
            At = at,
            Maybe = hasOptional ? at : null,
            Local = at.ToLocalTime(),
            Offset = new DateTimeOffset(at).ToOffset(TimeSpan.FromHours(5)),
            MaybeOffset = hasOptional ? new DateTimeOffset(at) : null,
            Day = DateOnly.FromDateTime(at),
            Time = TimeOnly.FromDateTime(at),
            AsText = at,
            AsTicks = at,
            Text = "x",
            Dates = hasOptional ? [at, at.AddDays(1)] : [],
            Items = hasOptional ? [new Item { At = at, N = id }, new Item { At = at.AddDays(1), N = 9 }] : [],
            One = new Item { At = at }
        };
    }

    private static readonly TimeSpan Span = TimeSpan.FromDays(20);

    private static readonly Dictionary<string, Func<IQueryable<Row>, IQueryable<Row>>> Filters = new()
    {
        ["UtcNow"] = q => q.Where(x => x.At < DateTime.UtcNow),
        ["UtcNow on the left"] = q => q.Where(x => DateTime.UtcNow > x.At),
        ["Now"] = q => q.Where(x => x.At < DateTime.Now),
        ["Today"] = q => q.Where(x => x.At < DateTime.Today),
        ["Today range"] = q => q.Where(x => x.At >= DateTime.Today.AddDays(-11) && x.At < DateTime.Today.AddDays(1)),
        // Midnight can pass between Start and the query.
        ["UtcNow.Date"] = q => q.Where(x => x.At.Date == DateTime.UtcNow.Date.AddDays(-10) || x.At.Date == DateTime.UtcNow.Date.AddDays(-11)),
        ["not equal"] = q => q.Where(x => x.At != DateTime.UtcNow),
        ["Equals"] = q => q.Where(x => !x.At.Equals(DateTime.UtcNow)),
        ["CompareTo"] = q => q.Where(x => x.At.CompareTo(DateTime.UtcNow) < 0),
        ["optional"] = q => q.Where(x => x.Maybe < DateTime.UtcNow),
        ["optional, later"] = q => q.Where(x => x.Maybe > DateTime.UtcNow),
        ["optional, negated"] = q => q.Where(x => !(x.Maybe < DateTime.UtcNow)),
        ["optional or null"] = q => q.Where(x => x.Maybe == null || x.Maybe > DateTime.UtcNow),
        ["optional, coalesced"] = q => q.Where(x => (x.Maybe ?? DateTime.UtcNow) < DateTime.UtcNow.AddDays(-1)),
        ["local kind"] = q => q.Where(x => x.Local < DateTime.Now),
        ["whole days"] = q => q.Where(x => x.At > DateTime.UtcNow.AddDays(-20)),
        ["part of a day"] = q => q.Where(x => x.At > DateTime.UtcNow.AddDays(-9.5)),
        ["captured days"] = q => { var days = -10.5; return q.Where(x => x.At > DateTime.UtcNow.AddDays(days)); },
        ["captured local days"] = q => { var days = -10.5; return q.Where(x => x.At > DateTime.Now.AddDays(days)); },
        ["days from the row"] = q => q.Where(x => x.At >= DateTime.UtcNow.AddDays(x.Days - 1)),
        ["months"] = q => q.Where(x => x.At > DateTime.Now.AddMonths(-1)),
        ["captured years"] = q => { var years = -1; return q.Where(x => x.At > DateTime.UtcNow.AddYears(years)); },
        ["minus TimeSpan"] = q => q.Where(x => x.At > DateTime.UtcNow - Span),
        ["Subtract TimeSpan"] = q => q.Where(x => x.At > DateTime.UtcNow.Subtract(Span)),
        ["plus captured TimeSpan"] = q => { var span = -Span; return q.Where(x => x.At > DateTime.UtcNow + span); },
        ["added to the row"] = q => q.Where(x => x.At.AddDays(30) < DateTime.UtcNow),
        ["year"] = q => q.Where(x => x.At.Year < DateTime.UtcNow.Year),
        ["local date"] = q => { var today = DateTime.Today; return q.Where(x => DateTime.Now.Date == today); },
        ["local year"] = q => { var year = DateTime.Now.Year; return q.Where(x => DateTime.Now.Year == year); },
        ["local ticks"] = q => { var ticks = DateTime.Today.Ticks; return q.Where(x => DateTime.Today.Ticks == ticks); },
        ["day of week"] = q => q.Where(x => DateTime.Now.DayOfWeek >= DayOfWeek.Sunday),
        ["ticks"] = q => q.Where(x => DateTime.UtcNow.Ticks > 630822816000000000),
        ["captured date"] = q => { var past = Start.AddYears(-1); return q.Where(x => DateTime.UtcNow > past && x.Days > 0); },
        ["negated and"] = q => q.Where(x => !(x.At < DateTime.UtcNow && x.Days > -100)),
        ["negated or"] = q => q.Where(x => !(x.Maybe < DateTime.UtcNow || x.Days > 300)),
        ["DateTimeOffset.UtcNow"] = q => q.Where(x => x.Offset < DateTimeOffset.UtcNow),
        ["DateTimeOffset.Now"] = q => q.Where(x => x.Offset < DateTimeOffset.Now),
        ["DateTimeOffset, optional"] = q => q.Where(x => x.MaybeOffset < DateTimeOffset.UtcNow),
        ["DateTimeOffset, not equal"] = q => q.Where(x => x.Offset != DateTimeOffset.UtcNow),
        ["DateTimeOffset, days"] = q => q.Where(x => x.Offset > DateTimeOffset.UtcNow.AddDays(-20)),
        ["DateTimeOffset minus TimeSpan"] = q => q.Where(x => x.Offset > DateTimeOffset.UtcNow - Span),
        ["DateTimeOffset, captured"] = q =>
        {
            DateTimeOffset? past = new DateTimeOffset(Start.AddYears(-1)).ToOffset(TimeSpan.FromHours(3));
            return q.Where(x => past < DateTimeOffset.UtcNow && x.Days > 0);
        },
        ["DateTime and DateTimeOffset.UtcNow"] = q => q.Where(x => x.At < DateTimeOffset.UtcNow),
        ["DateTime and DateTimeOffset.Now, days"] = q => q.Where(x => x.At > DateTimeOffset.Now.AddDays(-20)),
        ["optional DateTime and DateTimeOffset.UtcNow"] = q => q.Where(x => x.Maybe < DateTimeOffset.UtcNow),
        ["local DateTime and DateTimeOffset.Now"] = q => q.Where(x => x.Local < DateTimeOffset.Now),
        ["computed DateTime and DateTimeOffset.UtcNow"] = q => q.Where(x => x.At.AddDays(30) < DateTimeOffset.UtcNow),
        ["DateTimeOffset and DateTime.UtcNow"] = q => q.Where(x => x.Offset < DateTime.UtcNow),
        ["DateTimeOffset and DateTime.Now, days"] = q => q.Where(x => x.Offset > DateTime.Now.AddDays(-20)),
        ["optional DateTimeOffset and DateTime.UtcNow"] = q => q.Where(x => x.MaybeOffset < DateTime.UtcNow),
        ["owned DateTime and DateTimeOffset.UtcNow"] = q => q.Where(x => x.Items.Any(i => i.At < DateTimeOffset.UtcNow)),
        ["captured DateTime and DateTimeOffset.UtcNow"] = q =>
        {
            var past = Start.AddYears(-1);
            return q.Where(x => past < DateTimeOffset.UtcNow && x.Days > 0);
        },
        ["UtcDateTime"] = q => q.Where(x => x.Offset.UtcDateTime < DateTimeOffset.UtcNow.UtcDateTime),
        ["DateOnly"] = q => q.Where(x => x.Day < DateOnly.FromDateTime(DateTime.UtcNow)),
        ["DateOnly, captured days"] = q => { var days = -20; return q.Where(x => x.Day > DateOnly.FromDateTime(DateTime.Today).AddDays(days)); },
        ["owned"] = q => q.Where(x => x.One!.At < DateTime.UtcNow),
        ["owned Any"] = q => q.Where(x => x.Items.Any(i => i.At < DateTime.UtcNow && i.N == 9)),
        ["owned Any, negated"] = q => q.Where(x => !x.Items.Any(i => i.At < DateTime.UtcNow)),
        ["owned Any and, negated"] = q => q.Where(x => !(x.Items.Any(i => i.At < DateTime.UtcNow) && x.Days > -100)),
        ["owned All"] = q => q.Where(x => x.Items.All(i => i.At < DateTime.UtcNow)),
        ["owned Count"] = q => q.Where(x => x.Items.Count(i => i.At < DateTime.UtcNow) == 2),
        ["list Any"] = q => q.Where(x => x.Dates.Any(d => d < DateTime.UtcNow)),
        ["list Any and, negated"] = q => q.Where(x => !(x.Dates.Any(d => d < DateTime.UtcNow) && x.Days > -100)),
        ["list All"] = q => q.Where(x => x.Dates.All(d => d < DateTime.UtcNow)),
        ["list Count"] = q => q.Where(x => x.Dates.Count(d => d < DateTime.UtcNow) == 2),
        ["captured list"] = q =>
        {
            DateTime[] dates = [Start.AddDays(-10), Start.AddDays(10)];
            return q.Where(x => dates.Where(d => d < DateTime.UtcNow).Contains(x.At));
        }
    };

    private static readonly Dictionary<string, Func<IQueryable<Row>, IEnumerable<object>>> Projections = new()
    {
        ["UtcNow"] = q => q.Select(x => DateTime.UtcNow).ToList().Select(Hours),
        ["member"] = q => q.Select(x => new { x.Id, Now = DateTime.UtcNow }).ToList().Select(v => Hours(v.Now)),
        ["Now"] = q => q.Select(x => DateTime.Now).ToList().Select(v => (object)(Hours(v.ToUniversalTime()), v.Kind)),
        ["Today"] = q => q.Select(x => new { x.Id, DateTime.Today }).ToList().Select(v => (object)(v.Today, v.Today.Kind)),
        ["Now, days"] = q => q.Select(x => DateTime.Now.AddDays(200)).ToList().Select(v => (object)(v.Date, v.Kind)),
        ["LocalDateTime"] = q => q.Select(x => DateTimeOffset.UtcNow.LocalDateTime).ToList().Select(v => (object)(v.Date, v.Kind)),
        ["Now, text"] = q => q.Select(x => DateTime.Now.ToString("yyyy-MM-dd HH K")).ToList(),
        ["UtcNow, text"] = q => q.Select(x => DateTime.UtcNow.ToString("yyyy-MM-dd HH K")).ToList(),
        ["captured hours"] = q => { var hours = 1.5; return q.Select(x => DateTime.UtcNow.AddHours(hours)).ToList().Select(Hours); },
        ["year"] = q => q.Select(x => DateTime.UtcNow.Year).ToList().Cast<object>(),
        ["DateTimeOffset.UtcNow"] = q => q.Select(x => DateTimeOffset.UtcNow).ToList().Select(v => (object)(Hours(v.UtcDateTime), v.Offset)),
        ["DateTimeOffset.Now"] = q => q.Select(x => new { x.Id, Now = DateTimeOffset.Now }).ToList().Select(v => (object)(Hours(v.Now.UtcDateTime), v.Now.Offset)),
        ["DateTimeOffset.Now, days"] = q => q.Select(x => DateTimeOffset.Now.AddDays(200)).ToList().Select(Offset),
        ["DateTimeOffset.Now, months"] = q => q.Select(x => new { x.Id, Next = DateTimeOffset.Now.AddMonths(7) }).ToList().Select(v => Offset(v.Next)),
        ["DateTimeOffset, ToOffset"] = q => q.Select(x => DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromMinutes(345))).ToList().Select(Offset),
        ["DateTimeOffset, ToOffset and months"]
            = q => { var offset = TimeSpan.FromHours(-9); return q.Select(x => DateTimeOffset.UtcNow.ToOffset(offset).AddMonths(7)).ToList().Select(Offset); },
        ["DateTimeOffset, ToLocalTime"] = q => q.Select(x => DateTimeOffset.UtcNow.AddDays(200).ToLocalTime()).ToList().Select(Offset),
        ["DateTimeOffset, ToUniversalTime"] = q => q.Select(x => DateTimeOffset.Now.AddDays(200).ToUniversalTime()).ToList().Select(Offset),
        ["DateTimeOffset, constructor"] = q => q.Select(x => new DateTimeOffset(DateTime.UtcNow)).ToList().Select(Offset),
        ["DateTimeOffset, constructor and local time"] = q => q.Select(x => new DateTimeOffset(DateTime.Now.AddDays(200))).ToList().Select(Offset),
        ["DateTimeOffset, hour"] = q => q.Select(x => new DateTimeOffset(DateTime.Today).AddDays(200).Hour).ToList().Cast<object>(),
        ["DateTimeOffset, hour with an offset"]
            = q => q.Select(x => new DateTimeOffset(DateTime.UtcNow.Date).ToOffset(TimeSpan.FromHours(3)).Hour).ToList().Cast<object>(),
        ["DateOnly"] = q => q.Select(x => DateOnly.FromDateTime(DateTime.Now)).ToList().Cast<object>(),
        ["DateOnly, member"] = q => q.Select(x => new { x.Id, Day = DateOnly.FromDateTime(DateTime.Today) }).ToList().Select(v => (object)v.Day),
        ["DateOnly, days"] = q => q.Select(x => DateOnly.FromDateTime(DateTime.Now).AddDays(200)).ToList().Cast<object>(),
        ["DateOnly of a moved time"] = q => q.Select(x => DateOnly.FromDateTime(DateTime.Today.AddDays(200))).ToList().Cast<object>(),
        ["DateOnly, UTC"] = q => q.Select(x => DateOnly.FromDateTime(DateTime.UtcNow)).ToList().Cast<object>(),
        ["local hour"] = q => q.Select(x => DateTime.Now.Hour).ToList().Cast<object>(),
        ["local hour of a moved date"] = q => q.Select(x => new { x.Id, DateTime.Today.AddDays(200).Hour }).ToList(),
        ["local hour in a calculation"] = q => q.Select(x => DateTime.Now.Hour + 1).ToList().Cast<object>(),
        ["local day of week"] = q => q.Select(x => DateTime.Now.DayOfWeek).ToList().Cast<object>(),
        ["Today, days"] = q => q.Select(x => DateTime.Today.AddDays(200)).ToList().Select(Local),
        ["Today, nullable"] = q => q.Select(x => (DateTime?)DateTime.Today).ToList().Select(v => Local(v!.Value)),
        ["Today, ToUniversalTime"] = q => q.Select(x => DateTime.Today.ToUniversalTime()).ToList().Select(Local),
        ["Today, array"] = q => q.Select(x => new[] { DateTime.Today, DateTime.Today.AddDays(200) }).ToList().SelectMany(v => v).Select(Local),
        ["Today, constructor"] = q => q.Select(x => new Holder(DateTime.Today.AddDays(200))).ToList().Select(v => Local(v.Date)),
        ["Today, constructor with several arguments"]
            = q => q.Select(x => new Period(DateTime.Today, DateTime.Today.AddDays(200))).ToList().SelectMany(v => new[] { Local(v.From), Local(v.To) }),
        ["Today, SelectMany"] = q => q.SelectMany(x => x.Items, (x, i) => new { i.N, DateTime.Today }).ToList().Select(v => Local(v.Today)),
        ["Today, SelectMany of a value"] = q => q.SelectMany(x => x.Items, (x, i) => DateTime.Today).ToList().Select(Local),
        ["Today, join"]
            = q => q.Join(q, x => x.Id, y => y.Id, (x, y) => new { x.Id, DateTime.Today }).ToList().Select(v => Local(v.Today)).DefaultIfEmpty("none"),
        ["Today, group"] = q => q.GroupBy(x => x.Days).Select(g => new { g.Key, DateTime.Today }).ToList().Select(v => Local(v.Today)),
        ["Today, group key"] = q => q.GroupBy(x => DateTime.Today).Select(g => new { g.Key, Count = g.Count() }).ToList().Select(v => Local(v.Key)),
        ["Today, Distinct"] = q => q.Select(x => DateTime.Today).Distinct().ToList().Select(Local),
        ["Today, Concat"] = q => q.Select(x => DateTime.Today).Concat(q.Select(x => DateTime.Today.AddDays(200))).ToList().Order().Select(Local),
        ["Today, First"] = q => [Local(q.Select(x => DateTime.Today.AddDays(200)).First())],
        ["Today, Max"] = q => [Local(q.Max(x => DateTime.Today))],
        ["Today, Min"] = q => [Local(q.Min(x => DateTime.Today.AddDays(200)))],
        ["Today, group Max"] = q => q.GroupBy(x => x.Days).Select(g => new { g.Key, Max = g.Max(x => DateTime.Today) }).ToList().Select(v => Local(v.Max)),
        ["Today, group key part"] = q => q.GroupBy(x => new { x.Days, DateTime.Today }).Select(g => new { g.Key.Days, g.Key.Today }).ToList().Select(v => Local(v.Today)),
        ["DateTimeOffset, constructor member"]
            = q => q.Select(x => new { x.Id, At = new DateTimeOffset(DateTime.Now.AddDays(200)) }).ToList().Select(v => Offset(v.At)),
        ["Today, member of a class"]
            = q => q.Select(x => new Named { Id = x.Id, Date = DateTime.Today.AddDays(200) }).ToList().Select(v => Local(v.Date)),
        ["Today, nested"] = q => q.Select(x => new { x.Id, Inner = new { DateTime.Today } }).ToList().Select(v => Local(v.Inner.Today)),
        ["Today, conditional"]
            = q => q.OrderBy(x => x.Id).Select(x => x.Days > 0 ? DateTime.Today : DateTime.Today.AddDays(200)).ToList().Select(Local),
        ["Today, conditional member"]
            = q => q.OrderBy(x => x.Id).Select(x => new { x.Id, Date = x.Days > 0 ? DateTime.Today : DateTime.Today.AddDays(200) }).ToList()
                .Select(v => Local(v.Date)),
        // A stored date is read as UTC, and the server's part of the values takes the same form.
        ["Today or a stored date"] = q => q.OrderBy(x => x.Id).Select(x => x.Days > 0 ? DateTime.Today : x.At).ToList().Select(v => (object)v.ToUniversalTime()),
        ["stored date or Today"] = q => q.OrderBy(x => x.Id).Select(x => x.Maybe ?? DateTime.Today).ToList().Select(v => (object)v.ToUniversalTime()),
        ["comparison"] = q => q.OrderBy(x => x.Id).Select(x => x.At < DateTime.UtcNow).ToList().Cast<object>(),
        ["conditional"] = q => q.OrderBy(x => x.Id).Select(x => x.At < DateTime.UtcNow ? "past" : "next").ToList(),
        ["coalesce"] = q => q.OrderBy(x => x.Id).Select(x => x.Maybe ?? DateTime.UtcNow).ToList().Select(Hours),
        ["order"] = q => q.OrderBy(x => x.At < DateTime.UtcNow).ThenBy(x => x.Id).Select(x => x.Id).ToList().Cast<object>(),
        ["group"] = q => q.GroupBy(x => x.At < DateTime.UtcNow).Select(g => new { g.Key, Count = g.Count() }).ToList().OrderBy(g => g.Key),
        ["All"] = q => [q.All(x => x.At > DateTime.UtcNow.AddDays(-500))],
        ["Any"] = q => [q.Any(x => x.At > DateTime.UtcNow.AddDays(500))]
    };

    // Computed from Today, which is the same for the expected and the actual value (except at midnight).
    private static readonly Dictionary<string, Func<IQueryable<Row>, int, IQueryable<DateTime>>> Moves = new()
    {
        ["AddDays"] = (q, days) => q.Select(x => DateTime.Today.AddDays(days)),
        ["AddDays, fraction"] = (q, days) => q.Select(x => DateTime.Today.AddDays(days + 0.25)),
        ["AddMonths"] = (q, days) => q.Select(x => DateTime.Today.AddMonths(days / 30)),
        ["AddHours"] = (q, days) => q.Select(x => DateTime.Today.AddHours(days * 24)),
        ["AddMinutes"] = (q, days) => q.Select(x => DateTime.Today.AddMinutes(days * 24 * 60)),
        ["AddMilliseconds"] = (q, days) => q.Select(x => DateTime.Today.AddMilliseconds(days * 24 * 3_600_000d)),
        ["Add"] = (q, days) => q.Select(x => DateTime.Today.Add(TimeSpan.FromDays(days))),
        ["Subtract"] = (q, days) => q.Select(x => DateTime.Today.Subtract(TimeSpan.FromDays(days))),
        ["plus"] = (q, days) => q.Select(x => DateTime.Today + TimeSpan.FromDays(days)),
        ["minus"] = (q, days) => q.Select(x => DateTime.Today - TimeSpan.FromDays(days)),
        ["several"] = (q, days) => q.Select(x => DateTime.Today.AddDays(days).AddHours(5).AddMonths(6).AddMinutes(30)),
        ["Date"] = (q, days) => q.Select(x => DateTime.Today.AddHours(days * 24 + 5).Date),
        ["first of the month, DateTimeOffset"] = (q, days) =>
        {
            var toFirst = 1 - DateTime.Today.Day;
            return q.Select(x => new DateTimeOffset(DateTime.Today.AddDays(toFirst)).AddMonths(days / 30).UtcDateTime);
        },
        ["DateTimeOffset, days"] = (q, days) => q.Select(x => new DateTimeOffset(DateTime.Today).AddDays(days).UtcDateTime),
        ["to a DateTimeOffset"] = (q, days) => q.Select(x => new DateTimeOffset(DateTime.Today.AddDays(days)).UtcDateTime)
    };

    public record Holder(DateTime Date);

    public record Period(DateTime From, DateTime To);

    public class Named
    {
        public int Id { get; set; }
        public DateTime Date { get; set; }
    }

    private static object Local(DateTime date)
        => (date, date.Kind);

    private static object Offset(DateTimeOffset date)
        => (Hours(date.UtcDateTime), date.Offset);

    // Rounded, because the clock moves on between the expected and the actual value.
    private static object Hours(DateTime date)
        => Math.Round((date - Start).TotalHours, 0, MidpointRounding.ToZero);

    public static TheoryData<string> FilterNames => [.. Filters.Keys];

    public static TheoryData<string> ProjectionNames => [.. Projections.Keys];

    [Theory, MemberData(nameof(FilterNames))]
    public void Filter_uses_the_clock_of_the_server(string name)
    {
        var filter = Filters[name];
        var expected = filter(Rows.AsQueryable()).OrderBy(x => x.Id).Select(x => x.Id).ToList();
        Assert.NotEmpty(expected);

        var mql = new List<string>();
        using var db = CreateContext(Seed(), mql.Add);

        Assert.Equal(expected, filter(db.Entities).OrderBy(x => x.Id).Select(x => x.Id).ToList());
        Assert.Contains("$$NOW", Assert.Single(mql));
    }

    [Theory, MemberData(nameof(ProjectionNames))]
    public void Projection_uses_the_clock_of_the_server(string name)
    {
        var mql = new List<string>();
        using var db = CreateContext(Seed(), mql.Add);

        Assert.Equal(Projections[name](Rows.AsQueryable()), Projections[name](db.Entities));
        Assert.Contains("$$NOW", Assert.Single(mql));
        Assert.DoesNotContain("$date\"", mql[0]);
    }

    public static TheoryData<string> MoveNames => [.. Moves.Keys];

    // DateTime.Now is a clock time, and .NET adds to it without looking at the time zone. The clocks change between now and some of these days, if the
    // time zone has daylight saving time; an instant plus the same number of hours is an hour off then.
    [Theory, MemberData(nameof(MoveNames))]
    public void Local_time_moves_by_the_clock_and_not_by_elapsed_time(string name)
    {
        using var db = CreateContext(Seed());
        var move = Moves[name];
        int[] days = [.. Enumerable.Range(1, 12).SelectMany(m => new[] { m * 30, m * -30 })];

        var expected = days.Select(d => (d, Local(move(Rows.AsQueryable(), d).First()))).ToList();
        Assert.Equal(expected, days.Select(d => (d, Local(move(db.Entities, d).First()))).ToList());

        Assert.All(days, d =>
        {
            var date = move(Rows.AsQueryable(), d).First();
            Assert.Equal(Rows.Count, move(db.Entities, d).Count(v => v == date));
        });
    }

    // The query dialect compares a field with a date only if the document has a date there. $expr sorts a missing field below every date.
    [Fact]
    public void Documents_without_the_field_are_not_earlier_than_now()
    {
        var collection = SeedWithoutDatesInRow1();
        using var db = CreateContext(collection);

        Assert.Equal([3, 4], Ids(db.Entities.Where(x => x.At < DateTime.UtcNow)));
        Assert.Equal([3, 4], Ids(db.Entities.Where(x => DateTime.UtcNow >= x.At)));
        Assert.Equal([3, 4], Ids(db.Entities.Where(x => x.At.AddDays(1) < DateTime.UtcNow)));
        Assert.Equal([3, 4], Ids(db.Entities.Where(x => x.Offset < DateTimeOffset.UtcNow)));
        Assert.Equal([3, 4], Ids(db.Entities.Where(x => x.One!.At < DateTime.UtcNow)));
        Assert.Equal([4], Ids(db.Entities.Where(x => x.Items.Any(i => i.At < DateTime.UtcNow))));
        Assert.Equal([1, 2, 5], Ids(db.Entities.Where(x => !(x.At < DateTime.UtcNow))));
    }

    [Fact]
    public void Index_is_used()
    {
        var collection = Seed();
        Documents(collection).Indexes.CreateOne(new CreateIndexModel<BsonDocument>(new BsonDocument("At", 1)));

        var plan = database.MongoDatabase.RunCommand<BsonDocument>(BsonDocument.Parse(
            $$$"""
            { explain: { aggregate: "{{{collection.CollectionNamespace.CollectionName}}}", cursor: {}, pipeline: [
                { $match: { $expr: { $and: [{ $gt: ["$At", null] }, { $lt: ["$At", "$$NOW"] }] } } }] } }
            """));

        Assert.Contains("IXSCAN", plan.ToJson());
    }

#if !EF8
    [Fact]
    public void ExecuteDelete_keeps_documents_without_the_field()
    {
        using var db = CreateContext(SeedWithoutDatesInRow1());

        Assert.Equal(2, db.Entities.Where(x => x.At < DateTime.UtcNow).ExecuteDelete());
        Assert.Equal([1, 2, 5], Ids(db.Entities));
    }

    [Fact]
    public void ExecuteUpdate_stores_the_clock_of_the_server()
    {
        using var db = CreateContext(Seed());
        var row = db.Entities.Where(x => x.Id == 1);

        Assert.Equal(1, row.ExecuteUpdate(s => s
            .SetProperty(x => x.At, x => DateTime.UtcNow)
            .SetProperty(x => x.Maybe, x => DateTime.UtcNow.AddDays(1))
            .SetProperty(x => x.Local, x => DateTime.Now)
            .SetProperty(x => x.Offset, x => DateTimeOffset.UtcNow)
            .SetProperty(x => x.MaybeOffset, x => DateTimeOffset.Now)
            .SetProperty(x => x.Day, x => DateOnly.FromDateTime(DateTime.UtcNow))
            .SetProperty(x => x.Days, x => DateTime.UtcNow.Year)));

        var updated = row.AsNoTracking().Single();
        var now = DateTime.UtcNow;
        AssertNow(updated.At);
        AssertNow(updated.Maybe!.Value.AddDays(-1));
        AssertNow(updated.Local.ToUniversalTime());
        AssertNow(updated.Offset.UtcDateTime);
        AssertNow(updated.MaybeOffset!.Value.UtcDateTime);
        Assert.Equal(DateTimeKind.Local, updated.Local.Kind);
        Assert.Equal(TimeSpan.Zero, updated.Offset.Offset);
        Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(now), updated.MaybeOffset.Value.Offset);
        Assert.InRange(updated.Day, DateOnly.FromDateTime(now.AddMinutes(-5)), DateOnly.FromDateTime(now.AddMinutes(5)));
        Assert.InRange(updated.Days, now.AddMinutes(-5).Year, now.AddMinutes(5).Year);

        // One value for the whole operation, and the same one in every form.
        Assert.Equal(updated.At, updated.Offset.UtcDateTime);
        Assert.Equal(updated.At, updated.MaybeOffset.Value.UtcDateTime);

        void AssertNow(DateTime actual)
            => Assert.InRange(actual, now.AddMinutes(-5), now.AddMinutes(5));
    }

    [Fact]
    public void ExecuteUpdate_stores_the_offset_of_the_value()
    {
        using var db = CreateContext(Seed());
        var row = db.Entities.Where(x => x.Id == 1);

        AssertStored(DateTimeOffset.Now.AddDays(200), row.ExecuteUpdate(s => s.SetProperty(x => x.Offset, x => DateTimeOffset.Now.AddDays(200))));
        AssertStored(DateTimeOffset.Now.AddMonths(7), row.ExecuteUpdate(s => s.SetProperty(x => x.Offset, x => DateTimeOffset.Now.AddMonths(7))));
        AssertStored(DateTimeOffset.UtcNow.ToOffset(Span / 48), row.ExecuteUpdate(s => s.SetProperty(x => x.Offset, x => DateTimeOffset.UtcNow.ToOffset(Span / 48))));
        AssertStored(DateTime.Today.AddDays(200), row.ExecuteUpdate(s => s.SetProperty(x => x.Offset, x => DateTime.Today.AddHours(200 * 24))));
        AssertStored(DateTimeOffset.UtcNow, row.ExecuteUpdate(s => s.SetProperty(x => x.Offset, x => new DateTimeOffset(DateTime.UtcNow))));

        void AssertStored(DateTimeOffset expected, int updated)
        {
            Assert.Equal(1, updated);
            var actual = row.AsNoTracking().Single().Offset;
            Assert.Equal(expected.Offset, actual.Offset);
            Assert.InRange(actual, expected.AddMinutes(-5), expected.AddMinutes(5));
        }
    }

    [Fact]
    public void ExecuteUpdate_refuses_the_clock_for_a_property_stored_in_another_form()
    {
        using var db = CreateContext(Seed());

        var exception = Assert.Throws<InvalidOperationException>(
            () => db.Entities.ExecuteUpdate(s => s.SetProperty(x => x.AsText, x => DateTime.UtcNow)));

        Assert.Contains("Read the date and time into a variable before the update", exception.ToString());
        Assert.Throws<InvalidOperationException>(
            () => db.Entities.ExecuteUpdate(s => s.SetProperty(x => x.Text, x => DateTime.UtcNow.ToString("O"))));
        Assert.Equal([.. Rows.Select(r => r.AsText)], db.Entities.OrderBy(x => x.Id).Select(x => x.AsText).ToList());
    }
#endif

    [Fact]
    public void What_the_server_cannot_compute_from_its_clock_is_refused()
    {
        using var db = CreateContext(Seed());

        AssertRefused(q => q.Where(x => x.AsText != DateTime.UtcNow));
        AssertRefused(q => q.Where(x => x.AsTicks != DateTime.UtcNow));
        AssertRefused(q => q.Where(x => x.Text != DateTime.UtcNow.ToString()));
        AssertRefused(q => q.Where(x => x.Time < TimeOnly.FromDateTime(DateTime.UtcNow)));
        AssertRefused(q => q.Where(x => x.At < DateTimeOffset.Now.DateTime));

        AssertRefused(q => q.Select(x => DateTime.Today).Max());
        AssertRefused(q => q.Select(x => x.Days > 0 ? new Named { Id = x.Id, Date = DateTime.Today } : new Named { Id = x.Id }));
        AssertRefused(q => q.GroupBy(x => new { x.Days, DateTime.Today }).Select(g => new { g.Key, Count = g.Count() }));

        void AssertRefused<T>(Func<IQueryable<Row>, T> query)
            => Assert.Throws<NativeTranslationNotSupportedException>(() =>
            {
                if (query(db.Entities) is System.Collections.IEnumerable rows)
                    _ = rows.Cast<object>().ToList();
            });
    }

    private static List<int> Ids(IQueryable<Row> rows)
        => rows.OrderBy(x => x.Id).Select(x => x.Id).ToList();

    private TestCollection<Row> Seed()
    {
        var collection = database.OpenCollection<Row>(TemporaryDatabaseFixtureBase.CreateCollectionName("clock") + Guid.NewGuid().ToString("N")[..8]);
        collection.Seed(BuildModel, Rows);
        return collection;
    }

    private IMongoCollection<BsonDocument> Documents(TestCollection<Row> collection)
        => database.MongoDatabase.GetCollection<BsonDocument>(collection.CollectionNamespace.CollectionName);

    private TestCollection<Row> SeedWithoutDatesInRow1()
    {
        var collection = Seed();
        Documents(collection).UpdateOne("{ _id: 1 }", "{ $unset: { At: 1, Offset: 1, One: 1, 'Items.0.At': 1, 'Items.1.At': 1 } }");
        return collection;
    }

    private static SingleEntityDbContext<Row> CreateContext(TestCollection<Row> collection, Action<string>? log = null)
        => SingleEntityDbContext.Create(collection, BuildModel, optionsBuilderAction: b =>
        {
            b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning)).EnableSensitiveDataLogging();
            if (log is not null)
                b.LogTo(log, [MongoEventId.ExecutedMqlQuery]);
            new MongoDbContextOptionsBuilder(b).UseQueryProvider(MongoQueryProvider.NativeOnly);
        });

    private static void BuildModel(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Row>(b =>
        {
            b.Property(x => x.Local).HasDateTimeKind(DateTimeKind.Local);
            b.Property(x => x.AsText).HasBsonRepresentation(BsonType.String);
            b.Property(x => x.AsTicks).HasBsonRepresentation(BsonType.Int64);
            b.OwnsMany(x => x.Items);
            b.OwnsOne(x => x.One);
        });
}
