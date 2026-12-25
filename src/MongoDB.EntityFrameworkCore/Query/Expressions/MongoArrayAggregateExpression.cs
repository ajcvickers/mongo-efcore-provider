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
/// An array reduced to one value: <c>$size</c>, <c>$max</c>, <c>$min</c>, <c>$sum</c> or <c>$avg</c> over a <see cref="MongoArrayExpression"/>.
/// </summary>
/// <remarks>
/// As in LINQ, null elements are skipped, an empty array has a sum of 0, and its maximum, minimum and average are null.
/// </remarks>
internal sealed class MongoArrayAggregateExpression : MongoExpression
{
    public const string SizeOperator = "$size";

    public MongoArrayAggregateExpression(string operatorName, MongoArrayExpression array, Type type)
    {
        OperatorName = operatorName;
        Array = array;
        Type = type;
    }

    public string OperatorName { get; }

    public MongoArrayExpression Array { get; }

    /// <summary>Whether the result is one of the elements (<c>$max</c>/<c>$min</c>), so it is stored as they are.</summary>
    public bool ReturnsElement
        => OperatorName is "$max" or "$min";

    /// <summary>Whether an empty array reduces to null rather than to a number.</summary>
    public bool IsNullWhenEmpty
        => OperatorName is "$max" or "$min" or "$avg";

    /// <inheritdoc />
    public override Type Type { get; }
}
