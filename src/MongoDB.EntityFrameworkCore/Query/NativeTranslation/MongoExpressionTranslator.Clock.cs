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

        /// <summary>A local <see cref="DateTime"/>: a clock time in the client's time zone.</summary>
        Local,

        /// <summary>A <see cref="DateTimeOffset"/>: an instant and an offset.</summary>
        Offset
    }

    /// <param name="Time">The clock time of a <see cref="ClockKind.Local"/> value, the instant of any other.</param>
    /// <param name="Kind">What the value is.</param>
    /// <param name="OffsetMinutes">The offset of a <see cref="DateTimeOffset"/>, or <see langword="null"/> for none.</param>
    private readonly record struct ClockValue(MongoExpression Time, ClockKind Kind, MongoExpression? OffsetMinutes = null);

    // A DateTime computed from the clock, or one of its parts; null for anything else, also if a part of it reads the clock.
    private MongoExpression? TranslateClock(Expression node)
    {
        if (!RuntimeClock.ContainsClock(node))
            return null;

        node = UnwrapNullableRelabel(node);
        if (node.Type == typeof(DateTime))
            return TranslateClockInstant(node);

        if (node.Type == typeof(DateOnly))
            return TranslateClockDate(node);

        if (node is MemberExpression { Member.Name: nameof(DateTime.Ticks), Expression: { } ticksOf })
        {
            return IsDateType(ticksOf.Type) && TranslateClockValue(ticksOf) is { } ticksClock
                ? new MongoBinaryExpression(
                    MongoBinaryOperator.Add,
                    new MongoBinaryExpression(
                        MongoBinaryOperator.Multiply,
                        new MongoConvertExpression(ToClockTime(ticksClock), typeof(long)),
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

        return new MongoDatePartExpression(ToClockTime(clock), part);
    }

    // `DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-7)`
    private MongoExpression? TranslateClockDate(Expression node)
    {
        if (node is not MethodCallExpression call || call.Method.DeclaringType != typeof(DateOnly))
            return null;

        if (call.Method.Name == nameof(DateOnly.FromDateTime))
            return TranslateClockValue(call.Arguments[0]) is { } clock ? new MongoDatePartExpression(ToClockTime(clock), MongoDatePart.CalendarDate) : null;

        if (call.Object is null
            || !DateAddUnitsByMethodName.TryGetValue(call.Method.Name, out var unit)
            || !RuntimeClock.IsClosed(call.Arguments[0])
            || TranslateClockDate(call.Object) is not { } date)
        {
            return null;
        }

        return new MongoDateAddExpression(date, unit, KnownValue(call.Arguments[0]));
    }

    // What a clock shows: the value's parts and calendar are taken from this.
    private static MongoExpression ToClockTime(ClockValue clock)
        => clock.OffsetMinutes is null ? clock.Time : new MongoDateAddExpression(clock.Time, MongoDateAddUnit.Minute, clock.OffsetMinutes);

    // The instant a DateTime or DateTimeOffset computed from the clock stands for.
    private MongoExpression? TranslateClockInstant(Expression node)
        => TranslateClockValue(node) is { } clock ? ToInstant(clock) : null;

    private static MongoExpression? ToInstant(ClockValue clock)
        => clock switch
        {
            { Kind: not ClockKind.Local } => clock.Time,
            { Time: MongoTimeZoneExpression { Operation: MongoTimeZoneOperation.ToClockTime } unmoved } => unmoved.Operand,
            _ => InTimeZone(clock.Time, MongoTimeZoneOperation.ToInstant)
        };

    private static MongoExpression? InTimeZone(MongoExpression time, MongoTimeZoneOperation operation)
        => ClientTimeZone.GetServerName(TimeZoneInfo.Local) is { } timeZone ? new MongoTimeZoneExpression(time, operation, timeZone) : null;

    private static ClockValue? ToLocal(ClockValue clock)
        => clock.Kind == ClockKind.Local
            ? clock
            : InTimeZone(clock.Time, MongoTimeZoneOperation.ToClockTime) is { } clockTime
                ? new ClockValue(clockTime, ClockKind.Local)
                : null;

    private static ClockValue? ToUtc(ClockValue clock)
        => ToInstant(clock) is { } instant ? new ClockValue(instant, ClockKind.Utc) : null;

    // With the offset that the client's time zone has at that instant.
    private static ClockValue? ToLocalOffset(ClockValue clock)
        => ToInstant(clock) is { } instant && InTimeZone(instant, MongoTimeZoneOperation.OffsetMinutes) is { } offset
            ? new ClockValue(instant, ClockKind.Offset, offset)
            : null;

    private ClockValue? TranslateClockValue(Expression node)
    {
        node = UnwrapNullableRelabel(node);
        switch (node)
        {
            case MemberExpression member when RuntimeClock.IsClockMember(member):
            {
                _readsClock = true;
                var isOffset = member.Type == typeof(DateTimeOffset);
                var now = new ClockValue(new MongoClockExpression(), isOffset ? ClockKind.Offset : ClockKind.Utc);
                return member.Member.Name switch
                {
                    nameof(DateTime.UtcNow) => now,
                    nameof(DateTime.Now) => isOffset ? ToLocalOffset(now) : ToLocal(now),
                    _ => ToLocal(now) is { } localNow ? DateOf(localNow) : null
                };
            }

            // `x.Sent < DateTime.UtcNow`, where Sent is a DateTimeOffset: C# converts the DateTime, which keeps its instant.
            case UnaryExpression { NodeType: ExpressionType.Convert } convert when IsDateTimeToOffset(convert):
                return ToOffset(convert.Operand);

            case NewExpression { Arguments: [{ } argument] } created when created.Type == typeof(DateTimeOffset) && argument.Type == typeof(DateTime):
                return ToOffset(argument);

            case MemberExpression { Expression: { } receiver } member when IsDateType(receiver.Type):
            {
                if (TranslateClockValue(receiver) is not { } clock)
                    return null;

                return member.Member.Name switch
                {
                    nameof(DateTime.Date) when receiver.Type == typeof(DateTime) => DateOf(clock),
                    nameof(DateTimeOffset.UtcDateTime) => ToUtc(clock),
                    nameof(DateTimeOffset.LocalDateTime) => ToLocal(clock),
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
                        return isOffset ? clock with { OffsetMinutes = null } : ToUtc(clock);
                    case nameof(DateTime.ToLocalTime):
                        return isOffset ? ToLocalOffset(clock) : ToLocal(clock);
                    case nameof(DateTimeOffset.ToOffset):
                        return TranslateOffset(call.Arguments[0]) is { } offset ? clock with { OffsetMinutes = offset } : null;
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

        ClockValue? ToOffset(Expression date)
            => TranslateClockValue(date) is { } clock
                ? clock.Kind == ClockKind.Local ? ToLocalOffset(clock) : clock with { Kind = ClockKind.Offset }
                : null;

        static ClockValue DateOf(ClockValue clock)
            => clock with { Time = new MongoDatePartExpression(clock.Time, MongoDatePart.Date) };
    }

    // ToOffset throws for a TimeSpan that can't be an offset.
    private static MongoExpression? TranslateOffset(Expression offset)
    {
        if (!RuntimeClock.IsClosed(offset))
            return null;

        var checkedOffset = Expression.Property(
            Expression.Call(Expression.Constant(DateTimeOffset.UnixEpoch), nameof(DateTimeOffset.ToOffset), null, offset), nameof(DateTimeOffset.Offset));
        return KnownValue(
            Expression.Convert(
                Expression.Divide(Expression.Property(checkedOffset, nameof(TimeSpan.Ticks)), Expression.Constant(TimeSpan.TicksPerMinute)), typeof(int)));
    }

    // A value known before the query is sent.
    private static MongoExpression KnownValue(Expression value)
        => TryEvaluateClosedValue(value, out var constant)
            ? new MongoConstantExpression(constant, forSerialization: null)
            : CreateRuntimeParameter(value, forSerialization: null);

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

    private static ClockValue? AddTimeSpan(ClockValue clock, Expression span, bool negate)
    {
        if (!RuntimeClock.IsClosed(span))
            return null;

        Expression ticks = Expression.Property(span, nameof(TimeSpan.Ticks));
        return AddTicks(clock, negate ? Expression.Negate(ticks) : ticks);
    }

    // To the clock time of a local DateTime, and to the instant of a DateTimeOffset, as .NET does. $dateAdd takes whole amounts, but the amounts of
    // AddDays and the smaller units are doubles. Those units have a fixed length, so an amount known before the query is sent in milliseconds, except
    // for a whole constant.
    private ClockValue? AddToClock(ClockValue clock, MongoDateAddUnit unit, Expression amount)
    {
        // The months and years of a DateTimeOffset are those that its own clock shows.
        if (clock.OffsetMinutes is { } offset && unit is MongoDateAddUnit.Year or MongoDateAddUnit.Month)
        {
            var back = new MongoBinaryExpression(MongoBinaryOperator.Multiply, offset, new MongoConstantExpression(-1, forSerialization: null));
            return AddToClock(new ClockValue(ToClockTime(clock), ClockKind.Utc), unit, amount) is { } moved
                ? clock with { Time = new MongoDateAddExpression(moved.Time, MongoDateAddUnit.Minute, back) }
                : null;
        }

        if (!RuntimeClock.IsClosed(amount))
        {
            return !RuntimeClock.ContainsClock(amount) && TranslateOperand(amount, allowNumericWidening: true) is { } computed
                ? Add(computed)
                : null;
        }

        if (TryEvaluateClosedValue(amount, out var constant)
            && constant is int or double
            && Convert.ToDouble(constant) is var number && number == Math.Truncate(number) && Math.Abs(number) < int.MaxValue)
        {
            return Add(new MongoConstantExpression((int)number, forSerialization: null));
        }

        return unit is MongoDateAddUnit.Year or MongoDateAddUnit.Month
            ? Add(CreateRuntimeParameter(amount, forSerialization: null))
            : AddTicks(clock, Expression.Convert(Expression.Multiply(amount, Expression.Constant((double)TicksPer(unit))), typeof(long)));

        ClockValue Add(MongoExpression value)
            => clock with { Time = new MongoDateAddExpression(clock.Time, unit, value) };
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

    private static ClockValue AddTicks(ClockValue clock, Expression ticks)
        => clock with
        {
            Time = new MongoDateAddExpression(
                clock.Time, MongoDateAddUnit.Millisecond,
                KnownValue(Expression.Divide(ticks, Expression.Constant(TimeSpan.TicksPerMillisecond))))
        };

    /// <summary>
    /// Translates <c>DateTimeOffset.UtcNow</c>, or one computed from it, to the document it is stored as, for a projection leaf or the value of a
    /// bulk update.
    /// </summary>
    public bool TryTranslateClockOffset(Expression expression, [NotNullWhen(true)] out MongoExpression? result)
    {
        result = null;
        if (expression.Type.UnwrapNullableType() != typeof(DateTimeOffset)
            || !RuntimeClock.ContainsClock(expression)
            || TranslateClockValue(expression) is not { Kind: ClockKind.Offset } clock)
        {
            return false;
        }

        result = new MongoClockOffsetExpression(clock.Time, clock.OffsetMinutes);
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
            return TranslateClockInstant(node);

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
