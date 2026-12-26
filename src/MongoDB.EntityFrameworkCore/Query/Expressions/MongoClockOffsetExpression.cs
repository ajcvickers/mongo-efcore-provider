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

/// <summary>
/// <c>DateTimeOffset.UtcNow</c> or <c>Now</c> as a value: an <see cref="Instant"/> computed from the server's clock, in the form a
/// <see cref="DateTimeOffset"/> is stored in, <c>{ DateTime, Ticks, Offset }</c>.
/// </summary>
/// <remarks>
/// Only a whole projection leaf or a bulk update value. A comparison reads the instants instead, because equal instants can be stored with
/// different offsets. Aggregation dialect only.
/// </remarks>
internal sealed class MongoClockOffsetExpression(MongoExpression instant, MongoExpression? offsetMinutes) : MongoExpression
{
    public MongoExpression Instant { get; } = instant;

    /// <summary>The offset in minutes, or <see langword="null"/> for none.</summary>
    public MongoExpression? OffsetMinutes { get; } = offsetMinutes;

    /// <inheritdoc />
    public override Type Type
        => typeof(DateTimeOffset);
}
