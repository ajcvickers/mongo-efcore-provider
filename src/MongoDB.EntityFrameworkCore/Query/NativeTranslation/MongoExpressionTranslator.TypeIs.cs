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
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.EntityFrameworkCore.Extensions; // IsInHierarchy()
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// <see cref="MongoExpressionTranslator"/> — <c>root is T</c>; sibling of <c>MongoExpressionTranslator.EntityType.cs</c>.
/// Without a hierarchy it folds to a constant; a TPH hierarchy takes <see cref="MongoDiscriminatorPredicate"/>.
/// </summary>
internal sealed partial class MongoExpressionTranslator
{
    private bool TryTranslateTypeIs(TypeBinaryExpression typeBinary, out MongoExpression? result)
    {
        result = null;

        if (TryGetHierarchyRow(typeBinary.Expression, out var rowType, out var pathPrefix))
            return TryTranslateHierarchyTypeTest(rowType, pathPrefix, typeBinary.TypeOperand, exact: false, negated: false, out result);

        if (SelfParam is null)
            return false;

        // In a Distinct/GroupBy-aggregate scope SelfParam may be a projected value, not the root entity; the
        // constant fold is only valid for the root. See IsSelfParamTheEntity.
        if (!IsSelfParamTheEntity(Unwrap(typeBinary.Expression)))
            return false;

        // A hierarchy needs a discriminator predicate, not a constant.
        if (ScopeEntityType.IsInHierarchy())
            return false;

        var matches = typeBinary.TypeOperand.IsAssignableFrom(_scopeType.ClrType);
        result = new MongoConstantExpression(matches, forSerialization: null);
        return true;
    }

    /// <summary>
    /// <c>(a as Dog) == null</c> / <c>!= null</c>, a type test: the cast answers null for a row of another type, where the row itself is never null.
    /// </summary>
    private bool TryTranslateDowncastNullCheck(BinaryExpression comparison, [NotNullWhen(true)] out MongoExpression? result)
    {
        result = null;
        var row = Unwrap(comparison.Right) is ConstantExpression { Value: null } ? comparison.Left
            : Unwrap(comparison.Left) is ConstantExpression { Value: null } ? comparison.Right
            : null;

        return row is not null
               && TryGetDowncastRow(row, out var derivedType, out _)
               && TryGetHierarchyRow(MemberOwnerType.StripCasts(row), out _, out var pathPrefix)
               && MongoDiscriminatorPredicate.TryBuild(
                   derivedType, includeDerived: true, negated: comparison.NodeType == ExpressionType.Equal, out result, pathPrefix);
    }

    /// <summary>
    /// <c>root is T</c> (<paramref name="exact"/> false: <c>T</c> and subtypes) or <c>root.GetType() ==/!= typeof(T)</c>
    /// (<paramref name="exact"/> true) over a TPH hierarchy, via <see cref="MongoDiscriminatorPredicate"/>.
    /// </summary>
    private static bool TryTranslateHierarchyTypeTest(
        IEntityType entityType, string? pathPrefix, Type operand, bool exact, bool negated, out MongoExpression? result)
    {
        result = null;

        // Every row is _entityType or a subtype, so a supertype operand (object, an unmapped CLR base) is always true.
        if (!exact && operand.IsAssignableFrom(entityType.ClrType))
        {
            // A joined row may be absent, for which it is false: test for any type of the hierarchy.
            if (pathPrefix is not null)
                return MongoDiscriminatorPredicate.TryBuild(entityType, includeDerived: true, negated: false, out result, pathPrefix);

            result = new MongoConstantExpression(true, forSerialization: null);
            return true;
        }

        var operandType = entityType.Model.FindEntityType(operand);
        if (operandType is null || !ReferenceEquals(operandType.GetRootType(), entityType.GetRootType()))
        {
            // Rows are always some mapped member of this hierarchy, so GetType() == typeof(NotInHierarchy) is false. For
            // `is`, a non-entity operand (an interface some subtype implements) can't be decided here: decline.
            if (!exact)
                return false;

            result = new MongoConstantExpression(negated, forSerialization: null);
            return true;
        }

        return MongoDiscriminatorPredicate.TryBuild(operandType, includeDerived: !exact, negated, out result, pathPrefix);
    }

    /// <summary>
    /// Matches a whole row of a TPH hierarchy whose discriminator can be read: the root row, or either side of a join. An element
    /// (<c>$filter</c>/<c>$map</c>) scope and a projected row (after a <c>Distinct</c> or a keyed <c>GroupBy</c>) decline: they read a
    /// different document.
    /// </summary>
    private bool TryGetHierarchyRow(Expression node, [NotNullWhen(true)] out IEntityType? rowType, out string? pathPrefix)
    {
        pathPrefix = null;
        if (!TryGetRow(Unwrap(node), out rowType, out var isOuter)
            || !rowType.IsInHierarchy()
            || (_outerParam is not null && _innerPrefix is null))
        {
            return false;
        }

        pathPrefix = _joinedScopes is not null ? FindJoinedScope(Unwrap(node))?.Path : isOuter ? null : _innerPrefix;
        return true;
    }
}
