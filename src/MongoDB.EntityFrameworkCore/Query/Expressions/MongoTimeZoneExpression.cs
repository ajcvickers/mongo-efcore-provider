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

namespace MongoDB.EntityFrameworkCore.Query.Expressions;

internal enum MongoTimeZoneOperation
{
    /// <summary>The clock time in the time zone at an instant, as if it were UTC.</summary>
    ToClockTime,

    /// <summary>The instant at which clocks in the time zone show a time: the reverse of <see cref="ToClockTime"/>.</summary>
    ToInstant,

    /// <summary>The offset of the time zone at an instant, in minutes.</summary>
    OffsetMinutes
}

/// <summary>
/// Converts between instants and the clock times of a time zone. A local <see cref="DateTime"/> computed from the server's clock is held as a clock
/// time, because .NET takes its parts and adds to it without looking at the time zone, and becomes an instant where it is compared or stored.
/// </summary>
/// <remarks>
/// A clock time that the time zone skips or repeats is taken as standard time, as <see cref="DateTime.ToUniversalTime"/> does. Aggregation dialect only.
/// </remarks>
internal sealed class MongoTimeZoneExpression(MongoExpression operand, MongoTimeZoneOperation operation, string timeZone) : MongoExpression
{
    public MongoExpression Operand { get; } = operand;

    public MongoTimeZoneOperation Operation { get; } = operation;

    /// <summary>The time zone, as the server knows it (<c>ClientTimeZone</c>).</summary>
    public string TimeZone { get; } = timeZone;

    /// <inheritdoc />
    public override Type Type
        => Operation == MongoTimeZoneOperation.OffsetMinutes ? typeof(int) : typeof(DateTime);
}
