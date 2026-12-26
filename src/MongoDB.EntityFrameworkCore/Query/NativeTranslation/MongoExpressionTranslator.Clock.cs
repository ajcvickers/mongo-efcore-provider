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
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// The current date and time (<c>DateTime.UtcNow</c>, <c>Now</c>, <c>Today</c>, <c>DateTimeOffset.UtcNow</c>, <c>Now</c>). It comes from the
/// server's clock (<see cref="MongoClockExpression"/>), never from the client's: a value that changes on every call isn't evaluated by the client.
/// What the server can't calculate from its clock is refused.
/// </summary>
internal sealed partial class MongoExpressionTranslator
{
    // Whether this translator has produced a clock, which only the aggregation dialect can read.
    private bool _readsClock;

    private enum ClockKind
    {
        Utc,

        /// <summary>A local <see cref="DateTime"/>: its parts and calendar arithmetic are those of the client's time zone.</summary>
        Local,

        /// <summary>A <see cref="DateTimeOffset"/> without an offset.</summary>
        UtcOffset,

        /// <summary>A <see cref="DateTimeOffset"/> with the offset the client's time zone has now.</summary>
        LocalOffset,

        /// <summary>As <see cref="LocalOffset"/>, moved to a time at which the time zone may have another offset than the value.</summary>
        MovedLocalOffset
    }

    private readonly record struct ClockValue(MongoExpression Instant, ClockKind Kind)
    {
        public bool IsLocal
            => Kind is ClockKind.Local or ClockKind.LocalOffset;
    }

    // A DateTime computed from the clock, or one of its parts; null for anything else, also if a part of it reads the clock.
    private MongoExpression? TranslateClock(Expression node)
    {
        if (!RuntimeClock.ContainsClock(node))
            return null;

        node = UnwrapNullableRelabel(node);
        if (node.Type == typeof(DateTime))
            return TranslateClockValue(node)?.Instant;

        if (node.Type == typeof(DateOnly))
            return TranslateClockDate(node);

        // The ticks of a local time include its offset.
        if (node is MemberExpression { Member.Name: nameof(DateTime.Ticks), Expression: { } ticksOf })
        {
            return IsDateType(ticksOf.Type) && TranslateClockValue(ticksOf) is { Kind: ClockKind.Utc or ClockKind.UtcOffset } utc
                ? new MongoBinaryExpression(
                    MongoBinaryOperator.Add,
                    new MongoBinaryExpression(
                        MongoBinaryOperator.Multiply,
                        new MongoConvertExpression(utc.Instant, typeof(long)),
                        new MongoConstantExpression(TimeSpan.TicksPerMillisecond, forSerialization: null)),
                    new MongoConstantExpression(DateTime.UnixEpoch.Ticks, forSerialization: null))
                : null;
        }

        if (node is not MemberExpression { Expression: { } receiver } member
            || !DatePartsByMemberName.TryGetValue(member.Member.Name, out var part)
            || TranslateClockValue(receiver) is not { } clock)
        {
            return null;
        }

        return TranslateClockPart(clock, part);
    }

    // `DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-7)`
    private MongoExpression? TranslateClockDate(Expression node)
    {
        if (node is not MethodCallExpression call || call.Method.DeclaringType != typeof(DateOnly))
            return null;

        if (call.Method.Name == nameof(DateOnly.FromDateTime))
            return TranslateClockValue(call.Arguments[0]) is { } clock ? TranslateClockPart(clock, MongoDatePart.CalendarDate) : null;

        if (call.Object is null
            || !DateAddUnitsByMethodName.TryGetValue(call.Method.Name, out var unit)
            || !RuntimeClock.IsClosed(call.Arguments[0])
            || TranslateClockDate(call.Object) is not { } date)
        {
            return null;
        }

        return new MongoDateAddExpression(
            date, unit,
            TryEvaluateClosedValue(call.Arguments[0], out var amount)
                ? new MongoConstantExpression(amount, forSerialization: null)
                : CreateRuntimeParameter(call.Arguments[0], forSerialization: null));
    }

    private static MongoExpression? TranslateClockPart(ClockValue clock, MongoDatePart part)
        => clock.Kind == ClockKind.MovedLocalOffset || !TryGetTimeZone(clock.IsLocal, out var timeZone)
            ? null
            : new MongoDatePartExpression(clock.Instant, part, timeZone);

    // The instant a DateTime or DateTimeOffset computed from the clock stands for.
    private ClockValue? TranslateClockValue(Expression node)
    {
        node = UnwrapNullableRelabel(node);
        switch (node)
        {
            case MemberExpression member when RuntimeClock.IsClockMember(member):
            {
                _readsClock = true;
                var isOffset = member.Type == typeof(DateTimeOffset);
                var now = new MongoClockExpression();
                return member.Member.Name switch
                {
                    nameof(DateTime.UtcNow) => new ClockValue(now, isOffset ? ClockKind.UtcOffset : ClockKind.Utc),
                    nameof(DateTime.Now) => new ClockValue(now, isOffset ? ClockKind.LocalOffset : ClockKind.Local),
                    _ => TranslateClockPart(new ClockValue(now, ClockKind.Local), MongoDatePart.Date) is { } today
                        ? new ClockValue(today, ClockKind.Local)
                        : null
                };
            }

            // `x.Sent < DateTime.UtcNow`, where Sent is a DateTimeOffset: C# converts the DateTime, which keeps its instant.
            case UnaryExpression { NodeType: ExpressionType.Convert } convert
                when IsDateTimeToOffset(convert):
                return TranslateClockValue(convert.Operand) switch
                {
                    { Kind: ClockKind.Utc } utc => utc with { Kind = ClockKind.UtcOffset },
                    { Kind: ClockKind.Local } local => local with { Kind = ClockKind.LocalOffset },
                    _ => null
                };

            case MemberExpression { Expression: { } receiver } member when IsDateType(receiver.Type):
            {
                if (TranslateClockValue(receiver) is not { } clock)
                    return null;

                return member.Member.Name switch
                {
                    nameof(DateTime.Date) when receiver.Type == typeof(DateTime)
                        => TranslateClockPart(clock, MongoDatePart.Date) is { } date ? clock with { Instant = date } : null,
                    nameof(DateTimeOffset.UtcDateTime) => new ClockValue(clock.Instant, ClockKind.Utc),
                    nameof(DateTimeOffset.LocalDateTime) => new ClockValue(clock.Instant, ClockKind.Local),
                    // DateTimeOffset.DateTime and Date are clock times without a time zone, not instants.
                    _ => null
                };
            }

            case MethodCallExpression { Object: { } receiver } call when IsDateType(receiver.Type) && IsDateType(call.Type):
            {
                if (TranslateClockValue(receiver) is not { } clock)
                    return null;

                var isOffset = call.Type == typeof(DateTimeOffset);
                switch (call.Method.Name)
                {
                    case nameof(DateTime.ToUniversalTime):
                        return clock with { Kind = isOffset ? ClockKind.UtcOffset : ClockKind.Utc };
                    case nameof(DateTime.ToLocalTime):
                        return clock with { Kind = isOffset ? ClockKind.LocalOffset : ClockKind.Local };
                    case nameof(DateTime.Add) or nameof(DateTime.Subtract) when call.Arguments is [{ } span] && span.Type == typeof(TimeSpan):
                        return AddTimeSpan(clock, span, negate: call.Method.Name == nameof(DateTime.Subtract));
                }

                return DateAddUnitsByMethodName.TryGetValue(call.Method.Name, out var unit)
                    ? AddToClock(clock, unit, call.Arguments[0])
                    : null;
            }

            case BinaryExpression { NodeType: ExpressionType.Add or ExpressionType.Subtract } sum
                when IsDateType(sum.Left.Type) && sum.Right.Type == typeof(TimeSpan):
                return TranslateClockValue(sum.Left) is { } start
                    ? AddTimeSpan(start, sum.Right, negate: sum.NodeType == ExpressionType.Subtract)
                    : null;

            default:
                return null;
        }
    }

    private static bool IsDateTimeToOffset(UnaryExpression convert)
        => convert.Type.UnwrapNullableType() == typeof(DateTimeOffset) && convert.Operand.Type.UnwrapNullableType() == typeof(DateTime);

    private static bool IsDateType(Type type)
        => type == typeof(DateTime) || type == typeof(DateTimeOffset);

    // `(DateTime?)DateTime.UtcNow`, as C# writes a comparison with an optional property.
    private static Expression UnwrapNullableRelabel(Expression node)
        => node is UnaryExpression { NodeType: ExpressionType.Convert } convert
           && convert.Type.UnwrapNullableType() == convert.Operand.Type.UnwrapNullableType()
            ? convert.Operand
            : node;

    private static bool TryGetTimeZone(bool isLocal, out string? timeZone)
    {
        timeZone = isLocal ? ClientTimeZone.GetServerName(TimeZoneInfo.Local) : null;
        return !isLocal || timeZone is not null;
    }

    private static ClockValue Moved(ClockValue clock, MongoExpression instant)
        => new(instant, clock.Kind == ClockKind.LocalOffset ? ClockKind.MovedLocalOffset : clock.Kind);

    private static ClockValue? AddTimeSpan(ClockValue clock, Expression span, bool negate)
    {
        if (!RuntimeClock.IsClosed(span))
            return null;

        Expression ticks = Expression.Property(span, nameof(TimeSpan.Ticks));
        return AddMilliseconds(clock, TicksToMilliseconds(negate ? Expression.Negate(ticks) : ticks));
    }

    // $dateAdd takes whole amounts, but the amounts of AddDays and the smaller units are doubles. Those units have a fixed length, so an amount known
    // before the query is sent in milliseconds, except for a whole constant.
    private ClockValue? AddToClock(ClockValue clock, MongoDateAddUnit unit, Expression amount)
    {
        // A day is the same time on the next day, which isn't always 24 hours later in a time zone. A DateTimeOffset keeps its offset, so its days are.
        var isLocalCalendar = clock.Kind == ClockKind.Local && NativeDateTimeKindReadBack.IsCalendarUnit(unit);
        if (!TryGetTimeZone(isLocalCalendar, out var timeZone))
            return null;

        if (!RuntimeClock.IsClosed(amount))
        {
            return !RuntimeClock.ContainsClock(amount) && TranslateOperand(amount, allowNumericWidening: true) is { } computed
                ? Moved(clock, new MongoDateAddExpression(clock.Instant, unit, computed, timeZone))
                : null;
        }

        if (TryEvaluateClosedValue(amount, out var constant)
            && constant is int or double
            && Convert.ToDouble(constant) is var number && number == Math.Truncate(number) && Math.Abs(number) < int.MaxValue)
        {
            return Moved(
                clock, new MongoDateAddExpression(clock.Instant, unit, new MongoConstantExpression((int)number, forSerialization: null), timeZone));
        }

        if (unit is MongoDateAddUnit.Year or MongoDateAddUnit.Month)
            return Moved(clock, new MongoDateAddExpression(clock.Instant, unit, CreateRuntimeParameter(amount, forSerialization: null), timeZone));

        if (!isLocalCalendar)
            return AddMilliseconds(clock, ToMilliseconds(amount));

        // Whole days in the time zone, then the rest of a day.
        var wholeDays = Expression.Call(typeof(Math), nameof(Math.Truncate), null, amount);
        var days = new MongoDateAddExpression(
            clock.Instant, unit, CreateRuntimeParameter(Expression.Convert(wholeDays, typeof(long)), forSerialization: null), timeZone);
        return AddMilliseconds(clock with { Instant = days }, ToMilliseconds(Expression.Subtract(amount, wholeDays)));

        Expression ToMilliseconds(Expression value)
            => TicksToMilliseconds(
                Expression.Convert(
                    Expression.Multiply(value, Expression.Constant((double)TicksPer(unit))), typeof(long)));
    }

    private static long TicksPer(MongoDateAddUnit unit)
        => unit switch
        {
            MongoDateAddUnit.Day => TimeSpan.TicksPerDay,
            MongoDateAddUnit.Hour => TimeSpan.TicksPerHour,
            MongoDateAddUnit.Minute => TimeSpan.TicksPerMinute,
            MongoDateAddUnit.Second => TimeSpan.TicksPerSecond,
            MongoDateAddUnit.Millisecond => TimeSpan.TicksPerMillisecond,
            _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, null)
        };

    private static Expression TicksToMilliseconds(Expression ticks)
        => Expression.Divide(ticks, Expression.Constant(TimeSpan.TicksPerMillisecond));

    private static ClockValue AddMilliseconds(ClockValue clock, Expression milliseconds)
        => Moved(
            clock,
            new MongoDateAddExpression(
                clock.Instant, MongoDateAddUnit.Millisecond,
                TryEvaluateClosedValue(milliseconds, out var constant)
                    ? new MongoConstantExpression(constant, forSerialization: null)
                    : CreateRuntimeParameter(milliseconds, forSerialization: null)));

    /// <summary>
    /// Translates <c>DateTimeOffset.UtcNow</c>, or one computed from it, to the document it is stored as, for a projection leaf or the value of a
    /// bulk update.
    /// </summary>
    public bool TryTranslateClockOffset(Expression expression, [NotNullWhen(true)] out MongoExpression? result)
    {
        result = null;
        if (expression.Type.UnwrapNullableType() != typeof(DateTimeOffset)
            || !RuntimeClock.ContainsClock(expression)
            || TranslateClockValue(expression) is not { Kind: ClockKind.UtcOffset or ClockKind.LocalOffset } clock
            || !TryGetTimeZone(clock.IsLocal, out var timeZone))
        {
            return false;
        }

        result = new MongoClockOffsetExpression(clock.Instant, timeZone);
        return true;
    }

    // `x.Created < DateTimeOffset.UtcNow`. Two DateTimeOffset values compare by their instants, and the stored form holds that as its DateTime.
    // True if a side reads the clock; the result is then final, and null if the other side has no instant the server can read.
    private bool TryTranslateClockOffsetComparison(Expression left, Expression right, ExpressionType nodeType, out MongoBinaryExpression? result)
    {
        result = null;
        if (left.Type.UnwrapNullableType() != typeof(DateTimeOffset)
            || right.Type.UnwrapNullableType() != typeof(DateTimeOffset)
            || !(RuntimeClock.ContainsClock(left) || RuntimeClock.ContainsClock(right)))
        {
            return false;
        }

        if (MapComparisonOperator(nodeType) is { } comparison
            && TranslateInstant(left) is { } leftInstant
            && TranslateInstant(right) is { } rightInstant)
        {
            result = new MongoBinaryExpression(comparison, leftInstant, rightInstant);
        }

        return true;
    }

    private MongoExpression? TranslateInstant(Expression node)
    {
        if (RuntimeClock.ContainsClock(node))
            return TranslateClockValue(node)?.Instant;

        node = UnwrapNullableRelabel(node);

        // `x.Created < DateTimeOffset.UtcNow`, where Created is a DateTime: what is stored is the instant.
        if (node is UnaryExpression { NodeType: ExpressionType.Convert } convert && IsDateTimeToOffset(convert) && !RuntimeClock.IsClosed(node))
        {
            return TranslateOperand(convert.Operand) is { } date && AllFieldsDefaultSerialized(date) ? date : null;
        }

        if (TryResolveMember(node, out var property, out var path, out var isOuter))
        {
            return !isOuter
                   && property.ClrType.UnwrapNullableType() == typeof(DateTimeOffset)
                   && StoredSerialization.HasDefaultKeySerialization(property)
                ? new MongoElementRefExpression(
                    path + ".DateTime", property.IsNullable ? typeof(DateTime?) : typeof(DateTime),
                    nullSafe: ValueScopeField(property, path!, node).NullSafe, valueProperty: property)
                : null;
        }

        if (!RuntimeClock.IsClosed(node))
            return null;

        if (node.Type == typeof(DateTimeOffset))
            return CreateRuntimeParameter(Expression.Property(node, nameof(DateTimeOffset.UtcDateTime)), forSerialization: null);

        return CreateRuntimeParameter(
            Expression.Condition(
                Expression.Property(node, nameof(Nullable<int>.HasValue)),
                Expression.Convert(
                    Expression.Property(Expression.Property(node, nameof(Nullable<int>.Value)), nameof(DateTimeOffset.UtcDateTime)), typeof(DateTime?)),
                Expression.Constant(null, typeof(DateTime?))),
            forSerialization: null);
    }
}
