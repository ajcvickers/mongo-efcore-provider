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
using MongoDB.Bson;

namespace MongoDB.EntityFrameworkCore.Query.Expressions;

/// <summary>
/// One item of an array, by position (<c>x.Nums[1]</c>, <c>First()</c>, <c>Last()</c>), or a member of an item that is a document
/// (<c>x.Addresses[0].City</c>).
/// </summary>
/// <remarks>
/// A position the array doesn't have (past the end, or negative) reads as null, as a missing field does, whatever the CLR type: it equals null,
/// differs from every value, and is not less or greater than any. <see cref="DefaultValue"/> replaces that null for the <c>OrDefault</c> operators.
/// </remarks>
internal sealed class MongoArrayItemExpression : MongoExpression
{
    public MongoArrayItemExpression(
        MongoArrayExpression array, MongoExpression? index, MongoArrayElementInfo value, string? memberPath = null, BsonValue? defaultValue = null)
    {
        Array = array;
        Index = index;
        Value = value;
        MemberPath = memberPath;
        DefaultValue = defaultValue;
    }

    public MongoArrayExpression Array { get; }

    /// <summary>The zero-based position, or <see langword="null"/> for the last item. A constant is never negative.</summary>
    public MongoExpression? Index { get; }

    /// <summary>What is read: the item itself, or its member at <see cref="MemberPath"/>.</summary>
    public MongoArrayElementInfo Value { get; }

    /// <summary>The dotted path of the member read from the item; <see langword="null"/> for the item itself.</summary>
    public string? MemberPath { get; }

    /// <summary>The stored form of <c>default(T)</c> for an <c>OrDefault</c> operator over a non-nullable value type.</summary>
    public BsonValue? DefaultValue { get; }

    /// <summary>
    /// Whether the value is a member that isn't stored as its type's default BSON. As a projection leaf only its property can read it, which
    /// neither the output of a <c>Distinct</c> nor that of a set operation records.
    /// </summary>
    public bool IsReadThroughProperty
        => Value is { Property: not null, IsDefaultSerialized: false };

    /// <inheritdoc />
    public override Type Type
        => Value.ClrType;
}
