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
/// Whether an array has an element equal to <see cref="Item"/> (<c>Contains</c>), or one that <see cref="Predicate"/> is true for (<c>Any</c>,
/// or a negated <c>All</c> over the opposite predicate). Exactly one of the two is set.
/// </summary>
/// <remarks>
/// <see cref="Item"/> belongs to the enclosing scope; <see cref="Predicate"/> is relative to the element. The un-negated and negated forms
/// are exact complements in both dialects: a missing or null array has no elements.
/// </remarks>
internal sealed class MongoArrayAnyExpression : MongoExpression
{
    private MongoArrayAnyExpression(MongoArrayExpression array, MongoExpression? item, MongoExpression? predicate, bool negated)
    {
        Array = array;
        Item = item;
        Predicate = predicate;
        Negated = negated;
    }

    public MongoArrayExpression Array { get; }

    public MongoExpression? Item { get; }

    public MongoExpression? Predicate { get; }

    public bool Negated { get; }

    /// <inheritdoc />
    public override Type Type
        => typeof(bool);

    public static MongoArrayAnyExpression Contains(MongoArrayExpression array, MongoExpression item)
        => new(array, item, predicate: null, negated: false);

    public static MongoArrayAnyExpression Any(MongoArrayExpression array, MongoExpression predicate, bool negated = false)
        => new(array, item: null, predicate, negated);

    public MongoArrayAnyExpression Negate()
        => new(Array, Item, Predicate, !Negated);

    /// <summary>This expression over another <paramref name="array"/> and, for a <c>Contains</c>, another <paramref name="item"/>.</summary>
    public MongoArrayAnyExpression With(MongoArrayExpression array, MongoExpression? item)
        => new(array, item, Predicate, Negated);
}
