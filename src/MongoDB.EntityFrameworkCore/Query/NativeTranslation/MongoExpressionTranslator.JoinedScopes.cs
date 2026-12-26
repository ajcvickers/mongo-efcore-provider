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
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// <see cref="MongoExpressionTranslator"/> — the documents of a join. Once every <c>$lookup</c> has run, a row is the root document with each
/// joined document at its alias, so one translator resolves the members of all of them, each scope by its own parameter.
/// </summary>
/// <remarks>
/// A left-outer join leaves no document where it matched nothing. Everything read from it is then missing, which has to read as null:
/// <see cref="MayBeMissingInJoin"/> marks the field <see cref="MongoFieldExpression.NullSafe"/>, because the aggregation dialect equates missing
/// with nothing and orders it below every value.
/// </remarks>
internal sealed partial class MongoExpressionTranslator
{
    /// <summary>One document of a joined row.</summary>
    /// <param name="Parameter">Stands for the document in the translated expression.</param>
    /// <param name="EntityType">The type its members resolve against.</param>
    /// <param name="Path">The alias it is at, or <see langword="null"/> for the root document.</param>
    /// <param name="MayBeMissing">Whether a row can lack it, because its join is left-outer.</param>
    internal readonly record struct JoinedScope(
        ParameterExpression Parameter, IEntityType EntityType, string? Path, bool MayBeMissing)
    {
        public string Prefix(string path)
            => Path is null ? path : $"{Path}.{path}";
    }

    private readonly IReadOnlyList<JoinedScope>? _joinedScopes;

    /// <summary>Creates a translator over the documents of a join, the root document first.</summary>
    public MongoExpressionTranslator(IReadOnlyList<JoinedScope> joinedScopes)
        : this(joinedScopes[0].EntityType, joinedScopes[0].Parameter)
    {
        _joinedScopes = joinedScopes;
    }

    private JoinedScope? FindJoinedScope(Expression node)
    {
        foreach (var scope in _joinedScopes ?? [])
        {
            if (ReferenceEquals(scope.Parameter, node))
                return scope;
        }

        return null;
    }

    private static string JoinPath(string? scopePath, IEnumerable<string> segments)
        => scopePath is null ? string.Join(".", segments) : $"{scopePath}.{string.Join(".", segments)}";

    /// <summary>
    /// Whether a field of a joined row can be missing: it is nullable, in a document or an owned type that is not there, or read through a cast from
    /// a document of another type.
    /// </summary>
    private bool MayBeMissingInJoin(IProperty property, string path)
    {
        if (_joinedScopes is null)
            return false;

        if (property.IsNullable)
            return true;

        foreach (var scope in _joinedScopes)
        {
            if (scope.Path is not null && path.StartsWith(scope.Path + ".", StringComparison.Ordinal))
                return scope.MayBeMissing || IsMissingFrom(scope);
        }

        return IsMissingFrom(_joinedScopes[0]);

        bool IsMissingFrom(JoinedScope scope)
            => path != scope.Prefix(GetPropertyFieldPath(property))
               || property.DeclaringType is IEntityType declaringType
               && declaringType != scope.EntityType
               && scope.EntityType.IsAssignableFrom(declaringType);
    }

    /// <summary>
    /// A joined document compared as a whole: with null (whether the join matched), with another document of the row, or with a constant,
    /// a parameter or a construction of its type, by key. Two documents that are both missing are equal, like two nulls. A document cast to a
    /// derived type is null for one of another type, so it is not compared here: <see cref="TryTranslateDowncastNullCheck"/> tests it for null.
    /// </summary>
    private bool TryTranslateJoinedEntityComparison(Expression node, [NotNullWhen(true)] out MongoExpression? result)
    {
        result = null;

        Expression left, right;
        var isNotEqual = false;
        switch (node)
        {
            case BinaryExpression { NodeType: ExpressionType.Equal or ExpressionType.NotEqual } binary:
                (left, right, isNotEqual) = (binary.Left, binary.Right, binary.NodeType == ExpressionType.NotEqual);
                break;
            case MethodCallExpression { Method.Name: nameof(Equals), Object: { } receiver, Arguments: [var argument] }:
                (left, right) = (receiver, argument);
                break;
            case MethodCallExpression { Method.Name: nameof(Equals), Object: null, Arguments: [var first, var second] }:
                (left, right) = (first, second);
                break;
            case MethodCallExpression call when TryMatchContainsMethod(call, out var collection, out var item):
                return TryTranslateJoinedEntityContains(collection, item, out result);
            default:
                return false;
        }

        if (IsCastDocument(left) || IsCastDocument(right))
            return false;

        left = Unwrap(left);
        right = Unwrap(right);
        if (FindJoinedScope(left) is not { } scope)
        {
            if (FindJoinedScope(right) is not { } rightScope)
                return false;

            (scope, right) = (rightScope, left);
        }

        if (right is ConstantExpression { Value: null })
        {
            result = scope is { MayBeMissing: true, Path: { } path }
                ? new MongoLookupNullCheckExpression(path, isNotEqual, scope.EntityType.FindPrimaryKey() is not null)
                : new MongoConstantExpression(isNotEqual, forSerialization: null);
            return true;
        }

        if (scope.EntityType.FindPrimaryKey()?.Properties is not { } key)
            return false;

        MongoExpression Key(JoinedScope of, IProperty property)
            => ScopeField(property, of.Prefix(GetPropertyFieldPath(property)));

        var comparison = isNotEqual ? MongoBinaryOperator.NotEqual : MongoBinaryOperator.Equal;
        if (FindJoinedScope(right) is { } other)
        {
            // Within a hierarchy the key is the root's, so it is stored the same way on both sides.
            if (scope.EntityType.GetRootType() != other.EntityType.GetRootType())
                return false;

            result = scope == other
                ? new MongoConstantExpression(!isNotEqual, forSerialization: null)
                : CombineKeyComparisons(
                    key, property => new MongoBinaryExpression(comparison, Key(scope, property), Key(other, property)), !isNotEqual);
            return result is not null;
        }

        // A captured instance has no value to read for a shadow key.
        if (right.Type != scope.EntityType.ClrType || key.Any(p => p.IsShadowProperty()))
            return false;

        result = CombineKeyComparisons(
            key,
            property => TryExtractEntityKeyValue(right, property, out var value)
                ? new MongoBinaryExpression(comparison, Key(scope, property), value)
                : null,
            !isNotEqual);
        return result is not null;
    }

    private bool IsCastDocument(Expression node)
        => MemberOwnerType.IsDowncast(node, out var document, out _) && FindJoinedScope(document) is not null;

    // `customers.Contains(o.Customer)`: a null in the list matches a document that is not there, as in C#.
    private bool TryTranslateJoinedEntityContains(Expression collection, Expression item, [NotNullWhen(true)] out MongoExpression? result)
    {
        result = null;
        if (IsCastDocument(item)
            || FindJoinedScope(Unwrap(item)) is not { Path: not null } scope
            || Unwrap(collection).Type.TryGetEnumerableElementType() != scope.EntityType.ClrType
            || scope.EntityType.FindPrimaryKey()?.Properties is not [var key]
            || key.IsShadowProperty()
            || TranslateEntityKeyInValues(collection, key) is not { } values)
        {
            return false;
        }

        result = new MongoInExpression(ScopeField(key, scope.Prefix(GetPropertyFieldPath(key))), values, negated: false);
        return true;
    }
}
