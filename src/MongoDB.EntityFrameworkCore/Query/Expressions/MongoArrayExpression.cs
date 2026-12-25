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
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson.Serialization;

namespace MongoDB.EntityFrameworkCore.Query.Expressions;

/// <summary>What one element of a <see cref="MongoArrayExpression"/> is.</summary>
/// <param name="ClrType">The CLR type of an element.</param>
/// <param name="Serializer">The serializer that stored a scalar element; <see langword="null"/> for a document.</param>
/// <param name="Property">The property a scalar element was read from by a <c>Select</c> over documents, if any.</param>
/// <param name="StructuralType">The owned or complex type of a document element; <see langword="null"/> for a scalar.</param>
/// <param name="IsDefaultSerialized">Whether a scalar element is stored as its type's default BSON, so a server operator can read it raw.</param>
internal sealed record MongoArrayElementInfo(
    Type ClrType, IBsonSerializer? Serializer, IProperty? Property, ITypeBase? StructuralType, bool IsDefaultSerialized);

/// <summary>The step a <see cref="MongoArrayExpression"/> performs.</summary>
internal enum MongoArrayOperation
{
    /// <summary>A stored array, read by its document path.</summary>
    Path,

    /// <summary>A stored array inside one element of another array (<c>x.Addresses[0].Codes</c>).</summary>
    ItemMember,

    /// <summary><c>Where</c>: the elements <see cref="MongoArrayExpression.Argument"/> is true for.</summary>
    Filter,

    /// <summary><c>Select</c>: <see cref="MongoArrayExpression.Argument"/> computed for each element.</summary>
    Map,

    /// <summary><c>Skip</c>: all but the first <see cref="MongoArrayExpression.Argument"/> elements.</summary>
    Skip,

    /// <summary><c>Take</c>: the first <see cref="MongoArrayExpression.Argument"/> elements.</summary>
    Take,

    /// <summary><c>Distinct</c>, in no particular order.</summary>
    Distinct
}

/// <summary>
/// An array-valued expression: a stored array, or a LINQ operator over another one. Renders in the aggregation dialect and is always an
/// array there: a missing or null stored array reads as an empty one.
/// </summary>
/// <remarks>
/// The <see cref="Argument"/> of a <see cref="MongoArrayOperation.Filter"/> or <see cref="MongoArrayOperation.Map"/> is relative to the
/// element (<see cref="MongoCurrentElementExpression"/>, or element-relative field paths), so <c>MongoFieldPrefixRewriter</c> must not prefix
/// it. The argument of a <see cref="MongoArrayOperation.Skip"/> or <see cref="MongoArrayOperation.Take"/> belongs to the enclosing scope.
/// </remarks>
internal sealed class MongoArrayExpression : MongoExpression
{
    private MongoArrayExpression(MongoArrayOperation operation, MongoArrayElementInfo element, bool isOrdered)
    {
        Operation = operation;
        Element = element;
        IsOrdered = isOrdered;
    }

    public MongoArrayOperation Operation { get; }

    public MongoArrayElementInfo Element { get; }

    /// <summary>Whether the elements are in the order LINQ gives them, so an element or a slice can be taken by position.</summary>
    public bool IsOrdered { get; }

    /// <summary>The dotted document path of a <see cref="MongoArrayOperation.Path"/> array, relative to the enclosing scope.</summary>
    public string? Path { get; private init; }

    /// <summary>Whether <see cref="Path"/> is relative to the root document although the array is read inside an element scope.</summary>
    public bool IsOuter { get; private init; }

    /// <summary>The item a <see cref="MongoArrayOperation.ItemMember"/> array is read from.</summary>
    public MongoArrayItemExpression? Item { get; private init; }

    /// <summary>The array an operator reads.</summary>
    public MongoArrayExpression? Source { get; private init; }

    /// <summary>The predicate, selector or count of an operator.</summary>
    public MongoExpression? Argument { get; private init; }

    /// <inheritdoc />
    public override Type Type
        => typeof(IEnumerable<>).MakeGenericType(Element.ClrType);

    public static MongoArrayExpression ForPath(string path, bool isOuter, MongoArrayElementInfo element)
        => new(MongoArrayOperation.Path, element, isOrdered: true) { Path = path, IsOuter = isOuter };

    public static MongoArrayExpression ForItemMember(MongoArrayItemExpression item, MongoArrayElementInfo element)
        => new(MongoArrayOperation.ItemMember, element, isOrdered: true) { Item = item };

    public MongoArrayExpression Filter(MongoExpression predicate)
        => new(MongoArrayOperation.Filter, Element, IsOrdered) { Source = this, Argument = predicate };

    public MongoArrayExpression Map(MongoExpression selector, MongoArrayElementInfo element)
        => new(MongoArrayOperation.Map, element, IsOrdered) { Source = this, Argument = selector };

    public MongoArrayExpression Skip(MongoExpression count)
        => new(MongoArrayOperation.Skip, Element, IsOrdered) { Source = this, Argument = count };

    public MongoArrayExpression Take(MongoExpression count)
        => new(MongoArrayOperation.Take, Element, IsOrdered) { Source = this, Argument = count };

    public MongoArrayExpression Distinct()
        => new(MongoArrayOperation.Distinct, Element, isOrdered: false) { Source = this };

    /// <summary>This expression over another <paramref name="source"/>, with the same step and <paramref name="argument"/>.</summary>
    public MongoArrayExpression WithSource(MongoArrayExpression source, MongoExpression? argument)
        => new(Operation, Element, IsOrdered) { Source = source, Argument = argument };
}
