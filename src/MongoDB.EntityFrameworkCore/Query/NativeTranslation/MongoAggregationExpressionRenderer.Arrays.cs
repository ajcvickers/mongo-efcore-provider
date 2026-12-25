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

using System.Linq;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// <see cref="MongoAggregationExpressionRenderer"/> — LINQ operators over stored arrays: slices, filters, items by position and reductions.
/// </summary>
/// <remarks>
/// Most array operators are a server error over a missing or null array, so every array renders as an empty one in that case.
/// </remarks>
internal static partial class MongoAggregationExpressionRenderer
{
    private static BsonValue RenderArray(MongoArrayExpression array, PlaceholderTable placeholders, string? elementVariable)
    {
        switch (array.Operation)
        {
            case MongoArrayOperation.Path or MongoArrayOperation.ItemMember:
                return IfNull(RenderStoredArray(array, placeholders, elementVariable), new BsonArray());

            case MongoArrayOperation.Distinct:
                return new BsonDocument("$setUnion", new BsonArray { RenderArray(array.Source!, placeholders, elementVariable) });

            case MongoArrayOperation.Filter:
            {
                CheckBooleanRootSerialization(array.Argument!);
                var variable = NestedElementVariable(elementVariable);
                return new BsonDocument("$filter", new BsonDocument
                {
                    { "input", RenderArray(array.Source!, placeholders, elementVariable) },
                    { "as", variable },
                    { "cond", Render(array.Argument!, placeholders, variable) }
                });
            }

            case MongoArrayOperation.Map:
            {
                var variable = NestedElementVariable(elementVariable);
                return new BsonDocument("$map", new BsonDocument
                {
                    { "input", RenderArray(array.Source!, placeholders, elementVariable) },
                    { "as", variable },
                    { "in", RenderBranch(array.Argument!, placeholders, variable) }
                });
            }

            // sortBy is a direction for scalar elements and a document of member paths for documents. Needs MongoDB 5.2.
            case MongoArrayOperation.Sort:
                return new BsonDocument("$sortArray", new BsonDocument
                {
                    { "input", RenderArray(array.Source!, placeholders, elementVariable) },
                    {
                        "sortBy", array.SortKeys is [{ Path: null } scalar]
                            ? Direction(scalar)
                            : new BsonDocument(array.SortKeys!.Select(k => new BsonElement(k.Path!, Direction(k))))
                    }
                });

            case MongoArrayOperation.Reverse:
                return new BsonDocument("$reverseArray", RenderSoleOperand(array.Source!, placeholders, elementVariable));

            case MongoArrayOperation.Concat or MongoArrayOperation.Union or MongoArrayOperation.Intersect or MongoArrayOperation.Except:
                return new BsonDocument(
                    array.Operation switch
                    {
                        MongoArrayOperation.Concat => "$concatArrays",
                        MongoArrayOperation.Union => "$setUnion",
                        MongoArrayOperation.Intersect => "$setIntersection",
                        _ => "$setDifference"
                    },
                    new BsonArray
                    {
                        RenderArray(array.Source!, placeholders, elementVariable), RenderArray(array.Second!, placeholders, elementVariable)
                    });

            // A captured list that is null is an empty one, as in Contains.
            case MongoArrayOperation.Values when array.Argument is MongoParameterExpression list:
                return new BsonDocument("$literal", placeholders.CreateArrayPlaceholder(list.Name, list.ExplicitSerializer!));

            case MongoArrayOperation.Values:
                return new BsonArray(array.Items!.Select(i => MissingAsNull(i, RenderOperand(i, placeholders, elementVariable))));

            case MongoArrayOperation.Skip:
                return RenderSkip(array, placeholders, elementVariable);

            case MongoArrayOperation.Take:
                return RenderTake(array, placeholders, elementVariable);

            default:
                throw new NativeTranslationNotSupportedException($"Unhandled {nameof(MongoArrayOperation)} '{array.Operation}'.");
        }
    }

    // The operand of an operator with one: the server reads a literal array there as the list of operands.
    private static BsonValue RenderSoleOperand(MongoArrayExpression array, PlaceholderTable placeholders, string? elementVariable)
        => RenderArray(array, placeholders, elementVariable) is var rendered && rendered is BsonArray ? new BsonArray { rendered } : rendered;

    private static BsonValue Direction(MongoArraySortKey key)
        => key.Descending ? -1 : 1;

    // A stored array as it is, for an operator that accepts a missing or null one.
    private static BsonValue RenderStoredArray(MongoArrayExpression array, PlaceholderTable placeholders, string? elementVariable)
        => array.Operation == MongoArrayOperation.Path
            ? FieldRef(array.Path!, array.IsOuter ? null : elementVariable)
            : RenderItemOrMissing(array.Item!, placeholders, elementVariable);

    // $slice counts a negative position from the end, where Skip of a negative count skips nothing.
    private static BsonValue RenderSkip(MongoArrayExpression skip, PlaceholderTable placeholders, string? elementVariable)
    {
        var source = RenderArray(skip.Source!, placeholders, elementVariable);
        if (skip.Argument is MongoConstantExpression { Value: int constant })
            return constant <= 0 ? source : new BsonDocument("$slice", new BsonArray { source, constant, int.MaxValue });

        var count = RenderOperand(skip.Argument!, placeholders, elementVariable);
        return new BsonDocument("$slice", new BsonArray
        {
            source, new BsonDocument("$max", new BsonArray { count, 0 }), int.MaxValue
        });
    }

    // $slice takes a negative count from the end and rejects a zero one after a position; Take of either is empty.
    private static BsonValue RenderTake(MongoArrayExpression take, PlaceholderTable placeholders, string? elementVariable)
    {
        var empty = new BsonDocument("$literal", new BsonArray());
        if (take.Argument is MongoConstantExpression { Value: int constant })
        {
            return constant <= 0
                ? empty
                : new BsonDocument("$slice", new BsonArray { RenderArray(take.Source!, placeholders, elementVariable), constant });
        }

        var source = RenderArray(take.Source!, placeholders, elementVariable);
        var count = RenderOperand(take.Argument!, placeholders, elementVariable);
        return new BsonDocument("$cond", new BsonDocument
        {
            { "if", new BsonDocument("$gt", new BsonArray { count, 0 }) },
            { "then", new BsonDocument("$slice", new BsonArray { source, count.DeepClone() }) },
            { "else", empty }
        });
    }

    private static BsonValue RenderArrayItem(MongoArrayItemExpression item, PlaceholderTable placeholders, string? elementVariable)
        => IfNull(
            RenderItemOrMissing(item, placeholders, elementVariable),
            item.DefaultValue is { } defaultValue ? new BsonDocument("$literal", defaultValue) : BsonNull.Value);

    // Missing or null for a position the array doesn't have. $arrayElemAt counts a negative position from the end, so one that is only known
    // per row or per execution is tested first.
    private static BsonValue RenderItemOrMissing(MongoArrayItemExpression item, PlaceholderTable placeholders, string? elementVariable)
    {
        var array = item.Array.Operation is MongoArrayOperation.Path or MongoArrayOperation.ItemMember
            ? RenderStoredArray(item.Array, placeholders, elementVariable)
            : RenderArray(item.Array, placeholders, elementVariable);

        BsonValue rendered;
        if (item.Index is null or MongoConstantExpression { Value: int })
        {
            var position = item.Index is MongoConstantExpression { Value: int constant } ? constant : -1;
            rendered = new BsonDocument("$arrayElemAt", new BsonArray { array, position });
        }
        else
        {
            var index = RenderOperand(item.Index, placeholders, elementVariable);
            rendered = new BsonDocument("$cond", new BsonDocument
            {
                { "if", new BsonDocument("$gte", new BsonArray { index, 0 }) },
                { "then", new BsonDocument("$arrayElemAt", new BsonArray { array, index.DeepClone() }) },
                { "else", BsonNull.Value }
            });
        }

        // Not `$arrayElemAt: ["$Addresses.City", 0]`: that array leaves out the items without a City, so it can answer with a later item's.
        return item.MemberPath is null
            ? rendered
            : new BsonDocument("$let", new BsonDocument
            {
                { "vars", new BsonDocument("item", rendered) },
                { "in", "$$item." + item.MemberPath }
            });
    }

    private static BsonValue RenderArrayAny(MongoArrayAnyExpression any, PlaceholderTable placeholders, string? elementVariable)
    {
        var array = RenderArray(any.Array, placeholders, elementVariable);
        if (any.Item is { } item)
        {
            // $in tells a missing field from a null element.
            var value = MissingAsNull(item, RenderBranch(item, placeholders, elementVariable));
            return NotIf(any.Negated, new BsonDocument("$in", new BsonArray { value, array }));
        }

        CheckBooleanRootSerialization(any.Predicate!);
        var variable = NestedElementVariable(elementVariable);
        return NotIf(any.Negated, new BsonDocument("$anyElementTrue", new BsonDocument("$map", new BsonDocument
        {
            { "input", array },
            { "as", variable },
            { "in", Render(any.Predicate!, placeholders, variable) }
        })));
    }

    private static bool CanRenderArray(MongoArrayExpression array)
        => (array.Item is null || CanRender(array.Item))
           && (array.Source is null || CanRenderArray(array.Source))
           && (array.Second is null || CanRenderArray(array.Second))
           && (array.Items is null || array.Items.All(CanRender))
           && (array.Argument is null || CanRender(array.Argument))
           && !(array.Operation == MongoArrayOperation.Filter && MongoExpressionTranslator.IsUnsafeTruthinessRoot(array.Argument!, out _));

    private static bool CanRenderArrayAny(MongoArrayAnyExpression any)
        => CanRenderArray(any.Array)
           && (any.Item is null || CanRender(any.Item))
           && (any.Predicate is null
               || (CanRender(any.Predicate) && !MongoExpressionTranslator.IsUnsafeTruthinessRoot(any.Predicate, out _)));
}
