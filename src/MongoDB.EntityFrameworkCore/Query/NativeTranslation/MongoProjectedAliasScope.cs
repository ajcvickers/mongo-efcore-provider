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
/// <param name="Projections">The flatten <c>$project</c>'s entries; each alias is a top-level field once it has run.</param>
/// <param name="OtherOperands">The projections of a set operation's other operands, which have the same aliases; empty after a <c>GroupBy</c>.</param>
internal sealed record MongoProjectedAliasScope(
    ParameterExpression Parameter, IReadOnlyList<MongoProjection> Projections, IReadOnlyList<IReadOnlyList<MongoProjection>> OtherOperands)
{
    public static MongoProjectedAliasScope For(ParameterExpression parameter, MongoSelectDefinition select)
    {
        var others = new List<IReadOnlyList<MongoProjection>>();
        AddOperands(select);
        return new(parameter, select.Projection, others);

        void AddOperands(MongoSelectDefinition source)
        {
            foreach (var link in source.SetOperations)
            {
                others.Add(link.OperandSelect.Projection);
                AddOperands(link.OperandSelect);
            }
        }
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
            if (Projections is not [{ } only]
                || only.Alias != NativeProjectionBinder.SyntheticBareProjectionAlias
                && (OtherOperands.Count == 0 || only.Expression.Type.UnwrapNullableType() != node.Type.UnwrapNullableType()))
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

        foreach (var candidate in Projections)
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

        if (OtherOperands.Count == 0 || !TryGetProjection(node, out var projection) || !HasValueInEveryRow(projection.Alias))
            return false;

        foreach (var leaf in Leaves(projection.Alias))
        {
            if (leaf.Expression is not MongoFieldExpression { Property: var candidate }
                || candidate.ClrType.UnwrapNullableType() != node.Type.UnwrapNullableType())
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
    /// Whether no operand can store null for a value that C# sees as non-nullable (a value of a joined document or an optional complex property that
    /// is not there, a property of a derived type, the length of a null string). Reading such a row throws, but a comparison with the null would keep
    /// or drop it instead.
    /// </summary>
    public bool HasValueInEveryRow(string alias)
        => Leaves(alias).All(
            leaf => leaf is { Expression: not null, ThrowsOnNull: false, ThrowsOnMalformedNull: false, ThrowsWhenUnmatched: false }
                    && (leaf.Expression is not MongoFieldExpression { Property: { IsNullable: false, ClrType.IsValueType: true } property }
                        || property.DeclaringType is IEntityType { BaseType: null } entityType && entityType.IsDocumentRoot()));

    /// <summary>The leaf of every operand under <paramref name="alias"/>.</summary>
    public IEnumerable<MongoProjection> Leaves(string alias)
        => OtherOperands.Prepend(Projections).Select(operand => operand.FirstOrDefault(p => p.Alias == alias));
}
