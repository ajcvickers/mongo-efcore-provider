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
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.Query.Visitors;

/// <summary>
/// Replaces the key of an owned entity, which its document doesn't store. For an owned reference it is the key of the owner:
/// <c>o.Address.OrderId</c> becomes <c>o.Id</c>. For an element of an owned collection it is that and the element's position, so a query for
/// one element, <c>orders.SelectMany(o => o.Lines).Where(l => l.OrderId == 1 &amp;&amp; l.Id == 2)</c>, reads the second element of the array.
/// </summary>
/// <remarks>
/// EF Core reads an owned entity by that key in <c>Reload</c> and <c>GetDatabaseValues</c>. An owned entity that isn't there has no key, so
/// a comparison also tests that it is there. Otherwise an owner without an address would match, and EF Core would take the address for
/// one whose values are all null. Runs after navigation expansion, which has moved everything onto the root entity. What is not rewritten
/// here, such as a collection inside a collection, is still refused (<c>UnstoredOwnedKeyRefusal</c>).
/// </remarks>
internal sealed class OwnedKeyRewritingVisitor : ExpressionVisitor
{
    // The entity type of each lambda parameter that is a row of the query's own collection.
    private readonly Dictionary<ParameterExpression, IEntityType> _rows = [];

    private readonly QueryCompilationContext _queryCompilationContext;
    private int _positions;

    private OwnedKeyRewritingVisitor(QueryCompilationContext queryCompilationContext)
        => _queryCompilationContext = queryCompilationContext;

    public static Expression Rewrite(Expression query, QueryCompilationContext queryCompilationContext)
        => new OwnedKeyRewritingVisitor(queryCompilationContext).Visit(query);

    /// <inheritdoc />
    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (TryRewriteElementQuery(node) is { } elementQuery)
            return elementQuery;

        if (node.Method.DeclaringType == typeof(Queryable) && node.Arguments.Count > 1 && FindRowType(node.Arguments[0]) is { } rowType)
        {
            foreach (var argument in node.Arguments.Skip(1))
            {
                if (argument is UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression { Parameters: [var row, ..] } }
                    && row.Type.IsAssignableFrom(rowType.ClrType))
                {
                    _rows[row] = rowType;
                }
            }
        }

        return TryFindOwnerKey(node, out var ownerKey, out var owned)
            ? KeyOrNull(ownerKey, owned, node.Type)
            : base.VisitMethodCall(node);
    }

    /// <inheritdoc />
    protected override Expression VisitMember(MemberExpression node)
        => TryFindOwnerKey(node, out var ownerKey, out var owned)
            ? KeyOrNull(ownerKey, owned, node.Type)
            : base.VisitMember(node);

    /// <inheritdoc />
    protected override Expression VisitBinary(BinaryExpression node)
        => TryRewriteComparison(node, node.NodeType == ExpressionType.Equal) ?? base.VisitBinary(node);

    /// <inheritdoc />
    protected override Expression VisitUnary(UnaryExpression node)
        => node is { NodeType: ExpressionType.Not, Operand: BinaryExpression comparison }
           && TryRewriteComparison(comparison, comparison.NodeType != ExpressionType.Equal) is { } rewritten
            ? rewritten
            : base.VisitUnary(node);

    // `o.Address.OrderId == 1` becomes `o.Id == 1 && o.Address != null`, which can use the index on the key. The opposite is written out,
    // because the translator can't negate that.
    private BinaryExpression? TryRewriteComparison(BinaryExpression node, bool equal)
    {
        if (node.NodeType is not (ExpressionType.Equal or ExpressionType.NotEqual)
            || node.Left.Type != node.Right.Type
            || node.Left.Type.IsNullableType())
        {
            return null;
        }

        var value = node.Right;
        if (!TryFindOwnerKey(node.Left, out var ownerKey, out var owned))
        {
            value = node.Left;
            if (!TryFindOwnerKey(node.Right, out ownerKey, out owned))
                return null;
        }

        var missing = Expression.Constant(null, owned.Type);
        return equal
            ? Expression.AndAlso(Expression.Equal(ownerKey, Visit(value)), Expression.NotEqual(owned, missing))
            : Expression.OrElse(Expression.NotEqual(ownerKey, Visit(value)), Expression.Equal(owned, missing));
    }

    private static Expression KeyOrNull(Expression ownerKey, Expression owned, Type type)
    {
        var nullableType = type.IsValueType ? type.MakeNullable() : type;
        var key = Expression.Condition(
            IsThere(owned),
            ownerKey.Type == nullableType ? ownerKey : Expression.Convert(ownerKey, nullableType),
            Expression.Constant(null, nullableType));

        return nullableType == type ? key : Expression.Convert(key, type);
    }

    private static BinaryExpression IsThere(Expression owned)
        => Expression.NotEqual(owned, Expression.Constant(null, owned.Type));

    /// <summary>
    /// Whether <paramref name="node"/> reads the key of an owned reference (<paramref name="owned"/>) of a row, and the owner's stored key.
    /// </summary>
    private bool TryFindOwnerKey(
        Expression node, [NotNullWhen(true)] out Expression? ownerKey, [NotNullWhen(true)] out Expression? owned)
    {
        ownerKey = null;
        owned = null;

        if (!node.TryGetMemberOrEFProperty(out var receiver, out var keyName))
            return false;

        // The owned references from the row to the key, innermost first.
        var hops = new List<string>();
        var current = receiver.RemoveConvert();
        while (current.TryGetMemberOrEFProperty(out var next, out var name))
        {
            hops.Add(name);
            current = next.RemoveConvert();
        }

        if (hops.Count == 0 || current is not ParameterExpression row || !_rows.TryGetValue(row, out var entityType))
            return false;

        for (var i = hops.Count - 1; i >= 0; i--)
        {
            if (entityType.FindNavigation(hops[i]) is not { IsCollection: false } navigation || !navigation.IsEmbedded())
                return false;

            entityType = navigation.TargetEntityType;
        }

        if (entityType.FindProperty(keyName) is not { } key || !key.IsOwnedTypeKey() || key.GetElementName().Length > 0)
            return false;

        var principal = key;
        while (principal.IsOwnedTypeKey())
        {
            if (principal.FindFirstPrincipal() is not { } next || next == principal)
                return false;

            principal = next;
        }

        if (principal.ClrType != node.Type)
            return false;

        ownerKey = Expression.Call(typeof(EF), nameof(EF.Property), [principal.ClrType], row, Expression.Constant(principal.Name));
        owned = receiver.RemoveConvert();
        return true;
    }

    /// <summary>
    /// Rewrites <c>owners.SelectMany(o => o.Lines, ..).Where(ti => [key of ti.Inner]).Select(ti => [values of ti.Inner])</c> to
    /// <c>owners.Where(o => o.Id == .. &amp;&amp; o.Lines.Count() >= position).Select(o => [values of o.Lines.ElementAt(position - 1)])</c>.
    /// </summary>
    private MethodCallExpression? TryRewriteElementQuery(MethodCallExpression node)
    {
        if (!IsQueryable(node, nameof(Queryable.Select))
            || node.Arguments[0] is not MethodCallExpression where || !IsQueryable(where, nameof(Queryable.Where))
            || where.Arguments[0] is not MethodCallExpression { Arguments.Count: 3 } selectMany
            || !IsQueryable(selectMany, nameof(Queryable.SelectMany))
            || FindRowType(selectMany.Arguments[0]) is not { } ownerType)
        {
            return null;
        }

        var collectionSelector = selectMany.Arguments[1].UnwrapLambdaFromQuote();
        var owner = collectionSelector.Parameters[0];
        var array = collectionSelector.Body;
        while (array is MethodCallExpression { Method.Name: nameof(Queryable.AsQueryable), Arguments: [var inner] })
            array = inner;

        if (!array.TryGetMemberOrEFProperty(out var receiver, out var navigationName)
            || receiver.RemoveConvert() != owner
            || ownerType.FindNavigation(navigationName) is not { IsCollection: true } navigation
            || !navigation.IsEmbedded())
        {
            return null;
        }

        var predicate = where.Arguments[1].UnwrapLambdaFromQuote();
        var conjuncts = SplitConjuncts(predicate.Body).ToList();
        var positions = conjuncts.Select(c => FindPosition(c, predicate.Parameters[0], navigation.TargetEntityType)).OfType<Expression>().ToList();
        if (positions is not [var position])
            return null;

        var exists = RegisterParameter(Expression.GreaterThan(position, Expression.Constant(0)));
        var index = RegisterParameter(Expression.Subtract(position, Expression.Constant(1)));
        var elementReader = new ElementReader(ownerType, navigation.TargetEntityType, owner, array, position, index);

        var condition = conjuncts
            .Where(c => FindPosition(c, predicate.Parameters[0], navigation.TargetEntityType) is null)
            .Select(c => elementReader.Read(c, predicate.Parameters[0]))
            .Append(exists)
            .Append(
                Expression.GreaterThan(
                    Expression.Call(typeof(Enumerable), nameof(Enumerable.Count), [navigation.TargetEntityType.ClrType], array), index))
            .Aggregate(Expression.AndAlso);

        var selector = node.Arguments[1].UnwrapLambdaFromQuote();
        var body = elementReader.Read(selector.Body, selector.Parameters[0]);
        if (elementReader.Failed)
            return null;

        return Expression.Call(
            QueryableMethods.Select.MakeGenericMethod(owner.Type, body.Type),
            Expression.Call(
                QueryableMethods.Where.MakeGenericMethod(owner.Type),
                Visit(selectMany.Arguments[0]),
                Expression.Quote(Expression.Lambda(condition, owner))),
            Expression.Quote(Expression.Lambda(body, owner)));
    }

    private static bool IsQueryable(MethodCallExpression call, string name)
        => call.Method.DeclaringType == typeof(Queryable) && call.Method.Name == name;

    private static IEnumerable<Expression> SplitConjuncts(Expression expression)
        => expression is BinaryExpression { NodeType: ExpressionType.AndAlso } and
            ? SplitConjuncts(and.Left).Concat(SplitConjuncts(and.Right))
            : [expression];

    // The value that a condition compares the position of the element with.
    private static Expression? FindPosition(Expression condition, ParameterExpression row, IEntityType elementType)
    {
        if (condition is not BinaryExpression { NodeType: ExpressionType.Equal } equal)
            return null;

        return IsPosition(equal.Left) && IsValue(equal.Right) ? equal.Right
            : IsPosition(equal.Right) && IsValue(equal.Left) ? equal.Left
            : null;

        bool IsPosition(Expression side)
            => side.Type == typeof(int)
               && side.TryGetMemberOrEFProperty(out var receiver, out var name)
               && IsElement(receiver, row)
               && elementType.FindProperty(name) is { } property
               && property.IsOwnedTypeOrdinalKey();

        static bool IsValue(Expression side)
            => side is ConstantExpression || NativeQueryParameter.TryGetQueryParameterName(side, out _);
    }

    private static bool IsElement(Expression expression, ParameterExpression row)
        => expression.RemoveConvert() is MemberExpression { Member.Name: "Inner", Expression: { } instance } && instance == row;

    private Expression RegisterParameter(Expression value)
        => _queryCompilationContext.RegisterRuntimeParameter(
            NativeQueryParameter.CreateSyntheticName("position", _positions++),
            Expression.Lambda(
                NativeQueryParameter.ReplaceQueryParameters(value, QueryCompilationContext.QueryContextParameter),
                QueryCompilationContext.QueryContextParameter));

    /// <summary>
    /// Replaces what is read from the element of the unwound collection with a read from the array of the owner.
    /// </summary>
    private sealed class ElementReader(
        IEntityType ownerType, IEntityType elementType, ParameterExpression owner, Expression array, Expression position, Expression index)
        : ExpressionVisitor
    {
        private ParameterExpression _row = null!;

        /// <summary>Whether something is read that can't be replaced.</summary>
        public bool Failed { get; private set; }

        public Expression Read(Expression expression, ParameterExpression row)
        {
            _row = row;
            return Visit(expression);
        }

        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
        {
            if (node is null || !node.TryGetMemberOrEFProperty(out var receiver, out var name))
                return base.Visit(node);

            if (receiver == _row && name == "Outer")
                return owner;

            var names = new List<string> { name };
            var current = receiver.RemoveConvert();
            while (!IsElement(current, _row))
            {
                if (!current.TryGetMemberOrEFProperty(out var next, out var hop))
                    return base.Visit(node);

                names.Add(hop);
                current = next.RemoveConvert();
            }

            if (names.Count == 1 && elementType.FindProperty(name) is { } property && property.IsOwnedTypeKey()
                && property.GetElementName().Length == 0)
            {
                if (property.IsOwnedTypeOrdinalKey())
                    return position;

                if (property.FindFirstPrincipal() is { } principal && principal.DeclaringType == ownerType && principal.ClrType == node.Type)
                    return Expression.Call(typeof(EF), nameof(EF.Property), [node.Type], owner, Expression.Constant(principal.Name));

                Failed = true;
                return node;
            }

            // o.Lines.Select(l => l.Product.Name).ElementAt(index)
            var element = Expression.Parameter(elementType.ClrType, "e");
            return Expression.Call(
                typeof(Enumerable), nameof(Enumerable.ElementAt), [node.Type],
                Expression.Call(
                    typeof(Enumerable), nameof(Enumerable.Select), [element.Type, node.Type],
                    array, Expression.Lambda(ReplacingExpressionVisitor.Replace(current, element, node), element)),
                index);
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            // The element, or the row, as a whole.
            Failed |= node == _row;
            return node;
        }
    }

    // The type of the rows of a source that is the collection itself, or a derived type of it, filtered, sorted or paged.
    private static IEntityType? FindRowType(Expression source)
    {
        if (source is EntityQueryRootExpression root)
            return root.EntityType;

        if (source is not MethodCallExpression { Arguments: [var inner, ..] } call
            || call.Method.DeclaringType != typeof(Queryable)
            || FindRowType(inner) is not { } innerType)
        {
            return null;
        }

        if (call.Method.Name == nameof(Queryable.OfType))
            return innerType.GetDerivedTypesInclusive().FirstOrDefault(t => t.ClrType == call.Method.GetGenericArguments()[0]);

        return call.Type.TryGetItemType() == inner.Type.TryGetItemType() ? innerType : null;
    }
}
