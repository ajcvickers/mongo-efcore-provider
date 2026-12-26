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
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Query.Expressions;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.UnitTests.Query.NativeTranslation;

/// <summary>The current date and time as the server's clock (#281).</summary>
public class MongoClockExpressionTests
{
    private class Row
    {
        public int Id { get; set; }
        public DateTime Created { get; set; }
        public DateTime? Closed { get; set; }
        public DateTimeOffset Sent { get; set; }
        public DateOnly Day { get; set; }
        public int Days { get; set; }
        public List<Item> Items { get; set; } = [];
    }

    private class Item
    {
        public DateTime At { get; set; }
    }

    private static MongoExpression? Translate(Expression<Func<Row, bool>> predicate)
    {
        using var db = SingleEntityDbContext.Create<Row>(mb => mb.Entity<Row>().OwnsMany(r => r.Items));
        return new MongoExpressionTranslator(db.Model.FindEntityType(typeof(Row))!, predicate.Parameters[0])
            .TryTranslate(predicate.Body, out var result) ? result : null;
    }

    private static string Render(Expression<Func<Row, bool>> predicate)
    {
        var translated = Translate(predicate);
        Assert.NotNull(translated);
        return new MongoQueryLanguageRenderer().Render(translated, new PlaceholderTable()).ToJson().Replace("\"", "'");
    }

    [Fact]
    public void Comparison_with_the_clock_leaves_out_documents_without_the_field()
        => Assert.Equal(
            "{ '$expr' : { '$and' : [{ '$gt' : ['$Created', null] }, { '$lt' : ['$Created', '$$NOW'] }] } }",
            Render(r => r.Created < DateTime.UtcNow));

    [Fact]
    public void Clock_on_the_left_leaves_out_documents_without_the_field()
        => Assert.Equal(
            "{ '$expr' : { '$and' : [{ '$gt' : ['$Created', null] }, { '$gt' : ['$$NOW', '$Created'] }] } }",
            Render(r => DateTime.UtcNow > r.Created));

    // Nothing sorts below a missing field, so there is nothing to leave out.
    [Fact]
    public void Later_than_the_clock_needs_no_guard()
        => Assert.Equal("{ '$expr' : { '$gt' : ['$Created', '$$NOW'] } }", Render(r => r.Created > DateTime.UtcNow));

    [Fact]
    public void DateTimeOffset_compares_the_stored_instant()
        => Assert.Equal("{ '$expr' : { '$gt' : ['$Sent.DateTime', '$$NOW'] } }", Render(r => r.Sent > DateTimeOffset.UtcNow));

    [Fact]
    public void DateOnly_compares_midnight()
        => Assert.Equal(
            "{ '$expr' : { '$gt' : ['$Day', { '$dateTrunc' : { 'date' : '$$NOW', 'unit' : 'day' } }] } }",
            Render(r => r.Day > DateOnly.FromDateTime(DateTime.UtcNow)));

    [Fact]
    public void Whole_constant_amount_keeps_its_unit()
        => Assert.Equal(
            "{ '$expr' : { '$gt' : ['$Created', { '$dateAdd' : { 'startDate' : '$$NOW', 'unit' : 'day', 'amount' : -7 } }] } }",
            Render(r => r.Created > DateTime.UtcNow.AddDays(-7)));

    // $dateAdd rejects a fraction.
    [Fact]
    public void Fractional_amount_is_sent_in_milliseconds()
        => Assert.Equal(
            "{ '$expr' : { '$gt' : ['$Created', { '$dateAdd' : { 'startDate' : '$$NOW', 'unit' : 'millisecond', 'amount' : 5400000 } }] } }",
            Render(r => r.Created > DateTime.UtcNow.AddHours(1.5)).Replace("NumberLong(5400000)", "5400000"));

    [Fact]
    public void Clock_in_an_element_predicate_does_not_use_elemMatch()
    {
        Assert.IsType<MongoQuantifierExpression>(Translate(r => r.Items.Any(i => i.At < DateTime.UtcNow)));
        Assert.DoesNotContain("$elemMatch", Render(r => r.Items.All(i => i.At < DateTime.UtcNow)));
    }

    [Fact]
    public void Clock_is_never_renderable_in_the_query_dialect()
        => Assert.False(MongoQueryLanguageRenderer.IsQueryDialectRenderable(Translate(r => r.Created < DateTime.UtcNow)!));

    [Fact]
    public void Text_and_wall_clock_times_of_the_clock_are_refused()
    {
        Assert.Null(Translate(r => DateTime.UtcNow.ToString() == "x"));
        Assert.Null(Translate(r => r.Created < DateTimeOffset.Now.DateTime));
    }

    private static string Zone
        => ClientTimeZone.GetServerName(TimeZoneInfo.Local)!;

    private const string DateAndTime = "'%Y-%m-%dT%H:%M:%S.%L'";

    // A clock time has no time zone, so adding to it and taking its parts are the operations for UTC.
    [Fact]
    public void Local_time_is_moved_as_a_clock_time()
        => Assert.Equal(
            "{ '$expr' : { '$gt' : ['$Created', { '$dateFromString' : { 'dateString' : { '$dateToString' : { 'date' : { '$dateAdd' : { 'startDate' : "
            + "{ '$dateFromString' : { 'dateString' : { '$dateToString' : { 'date' : '$$NOW', 'format' : " + DateAndTime + ", 'timezone' : '" + Zone + "' } } } }, "
            + "'unit' : 'hour', 'amount' : -7 } }, 'format' : " + DateAndTime + " } }, 'timezone' : '" + Zone + "' } }] } }",
            Render(r => r.Created > DateTime.Now.AddHours(-7)));

    [Fact]
    public void Local_time_that_is_not_moved_needs_no_conversion()
        => Assert.Equal("{ '$expr' : { '$gt' : ['$Created', '$$NOW'] } }", Render(r => r.Created > DateTime.Now));

    [Fact]
    public void Today_is_midnight_in_the_time_zone()
        => Assert.Equal(
            "{ '$expr' : { '$gt' : ['$Created', { '$dateTrunc' : { 'date' : '$$NOW', 'unit' : 'day', 'timezone' : '" + Zone + "' } }] } }",
            Render(r => r.Created > DateTime.Today));

    [Fact]
    public void Months_of_a_DateTimeOffset_are_those_of_its_own_clock()
        => Assert.Equal(
            "{ '$expr' : { '$gt' : ['$Sent.DateTime', { '$dateAdd' : { 'startDate' : { '$dateAdd' : { 'startDate' : { '$dateAdd' : { 'startDate' : '$$NOW', "
            + "'unit' : 'minute', 'amount' : 330 } }, 'unit' : 'month', 'amount' : 1 } }, 'unit' : 'minute', 'amount' : { '$multiply' : [330, -1] } } }] } }",
            Render(r => r.Sent > DateTimeOffset.UtcNow.ToOffset(new TimeSpan(5, 30, 0)).AddMonths(1)));

    [Theory]
    [InlineData("Europe/London", "Europe/London")]
    [InlineData("GMT Standard Time", "Europe/London")]
    [InlineData("UTC", "UTC")]
    public void Time_zone_is_sent_by_its_IANA_name(string id, string expected)
        => Assert.Contains(ClientTimeZone.GetServerName(TimeZoneInfo.FindSystemTimeZoneById(id)), new[] { expected, "Etc/" + expected });

    [Theory]
    [InlineData(330, "+05:30")]
    [InlineData(-210, "-03:30")]
    public void Time_zone_without_a_name_is_sent_as_its_offset(int minutes, string expected)
        => Assert.Equal(
            expected, ClientTimeZone.GetServerName(TimeZoneInfo.CreateCustomTimeZone("x", TimeSpan.FromMinutes(minutes), "x", "x")));

    [Fact]
    public void Time_zone_without_a_name_whose_offset_changes_is_refused()
    {
        var start = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 1);
        var end = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 10, 1);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1), start, end);

        Assert.Null(ClientTimeZone.GetServerName(TimeZoneInfo.CreateCustomTimeZone("x", TimeSpan.FromHours(1), "x", "x", "y", [rule])));
    }
}
