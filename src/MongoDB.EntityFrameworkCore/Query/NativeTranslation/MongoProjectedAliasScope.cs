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
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// The output schema of a keyed <c>GroupBy(key).Select(...)</c>'s flattening <c>$project</c>, or of a set operation over projected operands, as seen
/// by a later lambda (<c>Where</c>, sort key, terminal aggregate). See <see cref="MongoExpressionTranslator.ProjectedAliasScope"/>.
/// </summary>
/// <param name="Parameter">The lambda parameter naming a flattened row; matched by reference identity, never by name.</param>
/// <param name="Operands">
/// The selects whose rows have these aliases: the grouped select, or every operand of the set operation, first operand first.
/// </param>
internal sealed record MongoProjectedAliasScope(ParameterExpression? Parameter, IReadOnlyList<MongoSelectDefinition> Operands)
{
    public static MongoProjectedAliasScope For(ParameterExpression? parameter, MongoSelectDefinition select)
    {
        var operands = new List<MongoSelectDefinition>();
        AddOperands(select);
        return new(parameter, operands);

        void AddOperands(MongoSelectDefinition operand)
        {
            operands.Add(operand);

            // Otherwise the set operation came before a GroupBy, whose output is what the aliases name.
            if (operand.IsProjectedSetOpOutput)
            {
                foreach (var link in operand.SetOperations)
                    AddOperands(link.OperandSelect);
            }
        }
    }

    /// <summary>Whether the rows come from more than one operand.</summary>
    public bool IsSetOperation
        => Operands.Count > 1;

    /// <summary>
    /// Whether an aggregate without a selector can reduce the bare value under <paramref name="alias"/>: every operand stores it in its default form,
    /// and none has a null that a non-nullable result would have to throw for.
    /// </summary>
    public static bool CanReduce(MongoSelectDefinition select, string alias, Type resultType, bool convertsStoredNumber)
    {
        // A number stored as a string is converted, which every operand must need.
        var scope = For(parameter: null, select);
        return (convertsStoredNumber
                   ? scope.Values(alias).All(MongoExpressionTranslator.IsStoredNumberField)
                   : scope.HasDefaultStorage(alias))
               && scope.HasValueInEveryRow(alias, resultType);
    }

    /// <summary>The projection that <paramref name="node"/> reads: the row itself when it is a bare value, or a member of the row.</summary>
    public bool TryGetProjection(Expression node, out MongoProjection projection)
    {
        projection = default;

        string alias;
        if (ReferenceEquals(node, Parameter))
        {
            // A bare Select(g => g.Sum(...)) projects under the reserved bare alias, and a bare column under its own path. A wrapped
            // projection has no single target for the bare parameter.
            if (Operands[0].Projection is not [{ } only]
                || only.Alias != NativeProjectionBinder.SyntheticBareProjectionAlias
                && (!IsSetOperation || only.Expression.Type.UnwrapNullableType() != node.Type.UnwrapNullableType()))
            {
                return false;
            }

            alias = only.Alias;
        }
        else if (node is MemberExpression { Expression: ParameterExpression memberParam } member && ReferenceEquals(memberParam, Parameter))
        {
            alias = member.Member.Name;
        }
        else
        {
            return false;
        }

        foreach (var candidate in Operands[0].Projection)
        {
            if (candidate.Alias == alias)
            {
                projection = candidate;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// After a set operation, the property whose stored values <paramref name="node"/> reads, when every operand projects a plain property there.
    /// The operands store it alike (<c>OperandSerializationsMatch</c>), so any of them can serialize a value to compare with; a nullable one is
    /// preferred, because the combined rows can hold its nulls.
    /// </summary>
    public bool TryGetProperty(Expression node, [NotNullWhen(true)] out IProperty? property, [NotNullWhen(true)] out string? alias)
    {
        property = null;
        alias = null;

        if (!IsSetOperation || !TryGetProjection(node, out var projection) || !HasValueInEveryRow(projection.Alias, node.Type))
            return false;

        foreach (var value in Values(projection.Alias))
        {
            // A required property of a document that may not be there would be compared as if it always had a value.
            if (value is not MongoFieldExpression { Property: var candidate, ElementName: var path }
                || candidate.ClrType.UnwrapNullableType() != node.Type.UnwrapNullableType()
                || !candidate.IsNullable && !IsRootField(candidate, path))
            {
                return false;
            }

            if (property is null || candidate.IsNullable && !property.IsNullable)
                property = candidate;
        }

        alias = projection.Alias;
        return property is not null;
    }

    /// <summary>
    /// Whether no operand can store null under <paramref name="alias"/> where C# reads the non-nullable type <paramref name="readType"/>: a nullable
    /// property read through <c>Value</c>, a value of a joined or owned document that is not there, a property of a derived type, the length of a null
    /// string. Reading such a row throws, but a filter, a sort or an aggregate would give an answer.
    /// </summary>
    public bool HasValueInEveryRow(string alias, Type readType)
        => Operands.All(operand =>
        {
            var projection = operand.Projection.FirstOrDefault(p => p.Alias == alias);
            return projection is { Expression: { } expression, ThrowsOnNull: false, ThrowsWhenUnmatched: false }
                   && (readType.IsNullableType() || AlwaysHasValue(ValueOf(operand, expression), operand, []));
        });

    /// <summary>Whether every operand stores the value under <paramref name="alias"/> in its type's default form.</summary>
    public bool HasDefaultStorage(string alias)
        => Operands.All(operand => operand.Projection.FirstOrDefault(p => p.Alias == alias).Expression is { } expression
                                   && MongoExpressionTranslator.AllFieldsDefaultSerialized(ValueOf(operand, expression))
                                   && (AccumulatorOf(operand, expression)?.Operand is not { } accumulated
                                       || MongoExpressionTranslator.AllFieldsDefaultSerialized(accumulated)));

    /// <summary>The types of the values under <paramref name="alias"/>, one for each operand.</summary>
    public IEnumerable<Type> Types(string alias)
        => Operands.Select(operand => operand.Projection.First(p => p.Alias == alias).Expression.Type);

    private IEnumerable<MongoExpression> Values(string alias)
        => Operands.Select(operand => ValueOf(operand, operand.Projection.First(p => p.Alias == alias).Expression));

    // What a leaf stores: a projected Distinct's and a GroupBy's leaves read the $group output, so a key is followed to the value it groups by.
    private static MongoExpression ValueOf(MongoSelectDefinition operand, MongoExpression expression)
    {
        if (operand.Grouping is not { } grouping)
            return expression;

        // A Distinct's leaf restores a missing key from its marker (MongoGroupingKeyPart.MarksMissing); the key itself is what was projected.
        var reference = operand.IsDistinct && expression is MongoConditionalExpression { IfFalse: MongoElementRefExpression marked }
            ? marked
            : expression as MongoElementRefExpression;

        return reference is null
            ? expression
            : grouping.Key.FirstOrDefault(key => reference.Path == (key.Name is null ? "_id" : "_id." + key.Name))?.FieldRef ?? expression;
    }

    private static MongoGroupAccumulator? AccumulatorOf(MongoSelectDefinition operand, MongoExpression expression)
        => expression is MongoElementRefExpression reference
            ? operand.Grouping?.Accumulators.FirstOrDefault(accumulator => accumulator.OutputField == reference.Path)
            : null;

    // Lists what is known to have a value, so an expression of any other kind does not. nonNull: what the enclosing conditional tests prove.
    private static bool AlwaysHasValue(MongoExpression node, MongoSelectDefinition operand, IReadOnlyList<MongoExpression> nonNull)
    {
        return node switch
        {
            MongoConstantExpression constant => constant.Value is not null,
            MongoParameterExpression => !MongoAggregationExpressionRenderer.MayBeNullOperand(node),
            _ when IsStoredField(node, out var property, out var path)
                => !property.IsNullable && IsRootField(property, path)
                   || nonNull.Any(proven => MongoAggregationExpressionRenderer.IsSameStoredValue(proven, node)),
            MongoElementRefExpression when ValueOf(operand, node) is var key && !ReferenceEquals(key, node) => Recurse(key),
            // A group is never empty, and $sum skips a null.
            MongoElementRefExpression when AccumulatorOf(operand, node) is { } accumulator
                => accumulator.Operand is null || accumulator.Operator == "$sum" || Recurse(accumulator.Operand),
            MongoBinaryExpression { IsArithmetic: true } arithmetic => Recurse(arithmetic.Left) && Recurse(arithmetic.Right),
            MongoConvertExpression convert => Recurse(convert.Operand),
            MongoMathExpression math => math.Operands.All(Recurse),
            MongoStringLengthExpression length => Recurse(length.Operand),
            MongoClockExpression or MongoClockOffsetExpression => true,
            MongoTimeZoneExpression timeZone => Recurse(timeZone.Operand),
            MongoDatePartExpression datePart => Recurse(datePart.Operand),
            MongoDateAddExpression dateAdd => Recurse(dateAdd.StartDate) && Recurse(dateAdd.Amount),
            MongoDateTimeOffsetLocalExpression local => Recurse(local.Operand),
            MongoCoalesceExpression coalesce => Recurse(coalesce.Left) || Recurse(coalesce.Right),
            MongoConditionalExpression conditional
                => AlwaysHasValue(
                       conditional.IfTrue, operand,
                       [.. nonNull, .. MongoAggregationExpressionRenderer.ProvenNonNullWhen(conditional.Test, true)])
                   && AlwaysHasValue(
                       conditional.IfFalse, operand,
                       [.. nonNull, .. MongoAggregationExpressionRenderer.ProvenNonNullWhen(conditional.Test, false)]),
            MongoSizeExpression or MongoFilteredSizeExpression => true,
            // A test answers true or false.
            MongoBinaryExpression or MongoUnaryExpression { Operator: MongoUnaryOperator.Not } or MongoRegexExpression or MongoInExpression
                or MongoQuantifierExpression or MongoFieldPresenceExpression => true,
            _ => false
        };

        bool Recurse(MongoExpression inner)
            => AlwaysHasValue(inner, operand, nonNull);
    }

    // Over a join, the operand's own fields are outer ones.
    private static bool IsStoredField(
        MongoExpression node, [NotNullWhen(true)] out IProperty? property, [NotNullWhen(true)] out string? path)
    {
        (property, path) = node switch
        {
            MongoFieldExpression field => (field.Property, field.ElementName),
            MongoOuterFieldExpression outer => (outer.Property, outer.ElementName),
            _ => default((IProperty?, string?))
        };

        return property is not null && path is not null;
    }

    // A property of the operand's own documents, which every one of them has: not of a joined or an owned document, nor of a derived type.
    private static bool IsRootField(IProperty property, string path)
        => property.DeclaringType is IEntityType { BaseType: null } entityType
           && entityType.IsDocumentRoot()
           && path == MongoExpressionTranslator.GetPropertyFieldPath(property);
}
