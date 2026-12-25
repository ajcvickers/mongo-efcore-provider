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
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// <see cref="MongoQueryLanguageRenderer"/> — the operators over a stored array of scalars that have an index-usable form.
/// </summary>
internal sealed partial class MongoQueryLanguageRenderer
{
    /// <summary>Whether <paramref name="b"/> compares an array field, or an item of one, in a form an index can serve.</summary>
    internal static bool IsArrayFieldComparison(MongoBinaryExpression b)
        => IsArrayItemComparison(b) || IsArrayListComparison(b);

    private static BsonDocument RenderArrayFieldComparison(MongoBinaryExpression comparison, PlaceholderTable placeholders)
        => IsArrayItemComparison(comparison)
            ? RenderArrayItemComparison(comparison, placeholders)
            : new BsonDocument(
                ((MongoArrayExpression)comparison.Left).Path!,
                new BsonDocument(
                    ComparisonOperatorName(comparison.Operator),
                    new BsonArray(((MongoArrayExpression)comparison.Right).Items!.Select(i => MongoValueRenderer.RenderValue(i, placeholders)))));

    // { Nums: { $eq: [1, 10] } }. Not for an empty list, which equals a missing array too.
    private static bool IsArrayListComparison(MongoBinaryExpression b)
        => b is
           {
               Operator: MongoBinaryOperator.Equal or MongoBinaryOperator.NotEqual,
               Left: MongoArrayExpression { Operation: MongoArrayOperation.Path, IsOuter: false },
               Right: MongoArrayExpression { Items: { Count: > 0 } items }
           }
           && items.All(i => i is MongoConstantExpression or MongoParameterExpression);

    /// <summary>
    /// Whether <paramref name="b"/> compares an item at a constant position of a stored array of scalars with a value that can't be null, so it
    /// renders as <c>{ "Nums.1": { $op: value } }</c>.
    /// </summary>
    /// <remarks>
    /// Not against a value that may be null: <c>{ "Nums.1": null }</c> doesn't match an array that is too short, where the item reads as null.
    /// Not an item of an array of documents: <c>"Addresses.0.City"</c> also matches a field named <c>0</c> in any of the documents.
    /// </remarks>
    private static bool IsArrayItemComparison(MongoBinaryExpression b)
        => b is
           {
               IsComparison: true,
               Left: MongoArrayItemExpression
               {
                   Index: MongoConstantExpression { Value: int },
                   MemberPath: null,
                   DefaultValue: null,
                   Value.StructuralType: null,
                   Array: { Operation: MongoArrayOperation.Path, IsOuter: false }
               }
           }
           && IsNeverNullValue(b.Right);

    private static bool IsNeverNullValue(MongoExpression value)
        => value switch
        {
            MongoConstantExpression constant => constant.Value is not (null or BsonNull),
            MongoParameterExpression { ValueType: { } type } => type.IsValueType && Nullable.GetUnderlyingType(type) is null,
            _ => false
        };

    private static BsonDocument RenderArrayItemComparison(MongoBinaryExpression comparison, PlaceholderTable placeholders)
    {
        var item = (MongoArrayItemExpression)comparison.Left;
        var index = (int)((MongoConstantExpression)item.Index!).Value!;
        var value = MongoValueRenderer.RenderValue(comparison.Right, placeholders);
        return new BsonDocument(
            $"{item.Array.Path}.{index}",
            new BsonDocument(ComparisonOperatorName(comparison.Operator), value)); // see Eq for why $eq is spelled out
    }

    /// <summary>
    /// Whether <paramref name="any"/> renders as <c>{ Nums: { $elemMatch: { $gt: 7 } } }</c>: a stored array, and either a value or a
    /// conjunction of tests that each have an operator form and share none (<c>$elemMatch</c> over scalars has no <c>$and</c>/<c>$or</c>).
    /// </summary>
    internal static bool IsQueryDialectArrayAny(MongoArrayAnyExpression any)
        => any.Array is { Operation: MongoArrayOperation.Path, IsOuter: false }
           && (any.Item is MongoConstantExpression or MongoParameterExpression
               || (any.Predicate is { } predicate && TryGetElementTests(predicate, [])));

    private static BsonDocument RenderArrayAny(MongoArrayAnyExpression any, PlaceholderTable placeholders)
    {
        var operators = new BsonDocument();
        if (any.Item is { } item)
        {
            // Not `{ Nums: null }`, which also matches a missing array.
            operators.Add("$eq", MongoValueRenderer.RenderValue(item, placeholders));
        }
        else
        {
            var tests = new Dictionary<string, MongoExpression>();
            TryGetElementTests(any.Predicate!, tests);
            foreach (var (name, test) in tests)
                operators.Add(name, RenderElementTest(test, placeholders));
        }

        var match = new BsonDocument("$elemMatch", operators);
        return new BsonDocument(any.Array.Path!, any.Negated ? new BsonDocument("$not", match) : match);
    }

    private static bool TryGetElementTests(MongoExpression predicate, Dictionary<string, MongoExpression> tests)
        => predicate switch
        {
            MongoBinaryExpression { Operator: MongoBinaryOperator.AndAlso } and
                => TryGetElementTests(and.Left, tests) && TryGetElementTests(and.Right, tests),
            MongoBinaryExpression comparison when IsElementComparison(comparison)
                => tests.TryAdd(ComparisonOperatorName(comparison.Operator), comparison),
            MongoUnaryExpression { Operator: MongoUnaryOperator.Not, Operand: MongoBinaryExpression comparison }
                when IsElementComparison(comparison)
                => tests.TryAdd("$not", predicate),
            MongoComputedInExpression { Needle: MongoCurrentElementExpression } membership
                when MongoValueRenderer.IsRenderableInValues(membership.Values)
                => tests.TryAdd(membership.Negated ? "$nin" : "$in", membership),
            _ => false
        };

    private static BsonValue RenderElementTest(MongoExpression test, PlaceholderTable placeholders)
        => test switch
        {
            MongoBinaryExpression comparison => MongoValueRenderer.RenderValue(comparison.Right, placeholders),
            MongoUnaryExpression { Operand: MongoBinaryExpression comparison }
                => new BsonDocument(
                    ComparisonOperatorName(comparison.Operator), MongoValueRenderer.RenderValue(comparison.Right, placeholders)),
            MongoComputedInExpression membership => MongoValueRenderer.RenderInValues(membership.Values, placeholders),
            _ => throw new NativeTranslationNotSupportedException($"Unsupported array element test '{test.GetType().Name}'.")
        };

    // `$gte: null` matches a null element, where C#'s `null >= null` is false, so a relational operator needs a value that can't be null.
    private static bool IsElementComparison(MongoBinaryExpression comparison)
        => comparison is
           {
               IsComparison: true, Left: MongoCurrentElementExpression, Right: MongoConstantExpression or MongoParameterExpression
           }
           && (comparison.Operator is MongoBinaryOperator.Equal or MongoBinaryOperator.NotEqual || IsNeverNullValue(comparison.Right));

    private static string ComparisonOperatorName(MongoBinaryOperator op)
        => op switch
        {
            MongoBinaryOperator.Equal => "$eq",
            MongoBinaryOperator.NotEqual => "$ne",
            MongoBinaryOperator.LessThan => "$lt",
            MongoBinaryOperator.LessThanOrEqual => "$lte",
            MongoBinaryOperator.GreaterThan => "$gt",
            MongoBinaryOperator.GreaterThanOrEqual => "$gte",
            _ => throw new NativeTranslationNotSupportedException($"Unsupported comparison operator '{op}'.")
        };
}
