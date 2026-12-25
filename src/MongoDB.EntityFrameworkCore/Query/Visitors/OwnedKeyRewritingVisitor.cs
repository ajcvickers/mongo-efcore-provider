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
/// The collection can also be below an owned reference, <c>o.Shipping.Lines</c>.
/// </summary>
/// <remarks>
/// EF Core reads an owned entity by that key in <c>Reload</c> and <c>GetDatabaseValues</c>. An owned entity that isn't there has no key, so
/// a comparison also tests that it is there. Otherwise an owner without an address would match, and EF Core would take the address for
/// one whose values are all null. A key compared with a parameter that is null throws when the query runs. Runs after navigation expansion, which has moved everything onto the root entity. What is not rewritten
/// here, such as a collection inside a collection, is still refused (<c>UnstoredOwnedKeyRefusal</c>).
/// </remarks>
internal sealed class OwnedKeyRewritingVisitor : ExpressionVisitor
{
    // The entity type of each lambda parameter that is a row of the query's own collection.
    private readonly Dictionary<ParameterExpression, IEntityType> _rows = [];

    // The owned references that a filter of the source has found to be there, by the lambda parameter that is its row.
    private readonly Dictionary<ParameterExpression, HashSet<string>> _present = [];

    private readonly QueryCompilationContext _queryCompilationContext;
    private int _parameters;

    private OwnedKeyRewritingVisitor(QueryCompilationContext queryCompilationContext)
        => _queryCompilationContext = queryCompilationContext;

    public static Expression Rewrite(Expression query, QueryCompilationContext queryCompilationContext)
        => new OwnedKeyRewritingVisitor(queryCompilationContext).Visit(query);

    /// <inheritdoc />
    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (TryRewriteElementQuery(node) is { } elementQuery)
            return VisitMethodCall(elementQuery);

        if (node.Method.DeclaringType == typeof(Queryable) && node.Arguments.Count > 1)
        {
            var arguments = new Expression[node.Arguments.Count];
            for (var i = 0; i < arguments.Length; i++)
            {
                // The rows of the inner key selector of a join are those of its second source.
                var source = i == 3 && node.Arguments.Count >= 5 ? 1 : 0;
                if (node.Arguments[i] is UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression { Parameters: [var row, ..] } }
                    && FindRowType(node.Arguments[source]) is { } rowType
                    && row.Type.IsAssignableFrom(rowType.ClrType))
                {
                    _rows[row] = rowType;
                    _present[row] = FindPresentReferences(arguments[source]);
                }

                arguments[i] = Visit(node.Arguments[i]);
            }

            return node.Update(null, arguments);
        }

        return TryRewriteComparison(node, negate: false) ?? TryRewriteKey(node) ?? base.VisitMethodCall(node);
    }

    /// <inheritdoc />
    protected override Expression VisitMember(MemberExpression node)
        => TryRewriteKey(node) ?? base.VisitMember(node);

    /// <inheritdoc />
    protected override Expression VisitBinary(BinaryExpression node)
        => TryRewriteComparison(node, negate: false) ?? base.VisitBinary(node);

    /// <inheritdoc />
    protected override Expression VisitUnary(UnaryExpression node)
        => (node.NodeType == ExpressionType.Not ? TryRewriteComparison(node.Operand, negate: true) : null) ?? base.VisitUnary(node);

    // `o.Address.OrderId == 1` becomes `o.Id == 1 && o.Address != null`, which can use the index on the key. The opposite is written out,
    // because the translator can't negate that.
    private Expression? TryRewriteComparison(Expression node, bool negate)
    {
        Expression? owned = null;
        if (TryMatchKeyComparison(node, FindKey) is not { } comparison)
            return null;

        var missing = Expression.Equal(owned!, Expression.Constant(null, owned!.Type));
        var equal = comparison.IsEqual != negate;

        // A key is never null, so only an owned entity that isn't there has a null one.
        if (comparison.Value is null)
            return equal ? missing : IsThere(owned);

        var value = Visit(comparison.Value);
        var valueIsNull = CanBeNull(value) ? Expression.Equal(value, Expression.Constant(null, value.Type)) : null;
        if (equal)
        {
            var same = Expression.AndAlso(AreEqual(comparison.Key, value), IsThere(owned));
            return valueIsNull is null ? same : Expression.OrElse(same, Expression.AndAlso(missing, valueIsNull));
        }

        var different = Expression.Not(AreEqual(comparison.Key, value));
        return valueIsNull is null
            ? Expression.OrElse(different, missing)
            : Expression.OrElse(
                Expression.AndAlso(different, IsThere(owned)),
                Expression.AndAlso(missing, Expression.NotEqual(value, Expression.Constant(null, value.Type))));

        Expression? FindKey(Expression side)
            => TryFindOwnerKey(side, out var key, out owned) ? key : null;
    }

    /// <summary>A comparison of a stored key with a value, which is <see langword="null"/> for the constant null.</summary>
    private sealed record KeyComparison(Expression Key, Expression? Value, bool IsEqual);

    /// <summary>
    /// Matches <c>==</c>, <c>!=</c> and <c>Equals</c> when <paramref name="findKey"/> has the stored key for one side. EF Core compares a key of
    /// a type such as <see cref="Guid"/> as <c>object.Equals(EF.Property&lt;object&gt;(e, "Id"), value)</c>; here that gets the key's own type.
    /// </summary>
    private KeyComparison? TryMatchKeyComparison(Expression node, Func<Expression, Expression?> findKey)
    {
        var isEqual = node is not BinaryExpression { NodeType: ExpressionType.NotEqual };
        var comparison = node is BinaryExpression { NodeType: ExpressionType.NotEqual } notEqual
            ? Expression.MakeBinary(ExpressionType.Equal, notEqual.Left, notEqual.Right)
            : node;
        if (comparison is UnaryExpression || !NativeCorrelationMatcher.TryExtractEqualitySides(comparison, out var side, out var value))
            return null;

        if (findKey(side.RemoveConvert()) is not { } key)
        {
            (side, value) = (value, side);
            if (findKey(side.RemoveConvert()) is not { } otherKey)
                return null;

            key = otherKey;
        }

        if (value.RemoveConvert() is ConstantExpression { Value: null })
            return new KeyComparison(key, null, isEqual);

        value = value.RemoveObjectConvert();
        if ((value.Type == typeof(object) || value.Type.UnwrapNullableType() == key.Type)
            && NativeQueryParameter.TryGetQueryParameterName(value, out _))
        {
            return new KeyComparison(key, value.Type.IsNullableType() ? RegisterKeyParameter(value, key.Type) : value, isEqual);
        }

        // `(long)o.Address.OrderId == 1L` keeps its conversion.
        var read = side.RemoveConvert();
        key = ReplacingExpressionVisitor.Replace(read, key.ConvertIfRequired(read.Type), side).RemoveObjectConvert();
        return new KeyComparison(key, value, isEqual);
    }

    private static Expression AreEqual(Expression key, Expression value)
    {
        if (key.Type != value.Type && key.Type.UnwrapNullableType() == value.Type.UnwrapNullableType())
        {
            key = key.ConvertIfRequired(key.Type.MakeNullable());
            value = value.ConvertIfRequired(key.Type);
        }

        var type = key.Type.UnwrapNullableType();
        return key.Type == value.Type && (!type.IsValueType || type.IsPrimitive || type.IsEnum || type.GetMethod("op_Equality", [type, type]) is not null)
            ? Expression.Equal(key, value)
            : Expression.Call(
                typeof(object).GetMethod(nameof(object.Equals), [typeof(object), typeof(object)])!,
                key.ConvertIfRequired(typeof(object)), value.ConvertIfRequired(typeof(object)));
    }

    // A registered parameter is never null.
    private static bool CanBeNull(Expression value)
        => value.Type.IsNullableType()
           && value.RemoveConvert() is not (ConstantExpression or NewExpression or MemberInitExpression)
           && !NativeQueryParameter.TryGetQueryParameterName(value, out _);

    // Comparing with null would need a second condition, `o.Address == null`, on which the server can't use the index on the key.
    private Expression RegisterKeyParameter(Expression parameter, Type keyType)
    {
        var error = Expression.New(
            typeof(InvalidOperationException).GetConstructor([typeof(string)])!,
            Expression.Constant(
                "The key of an owned entity was compared with a parameter that is null. An owned entity always has a key, so compare the owned "
                + "entity itself with null to find out whether it is there."));

        return RegisterParameter(
            "key", Expression.Convert(Expression.Coalesce(parameter, Expression.Throw(error, parameter.Type)), keyType));
    }

    private Expression? TryRewriteKey(Expression node)
    {
        if (!TryFindOwnerKey(node, out var ownerKey, out var owned))
            return null;

        if (TryGetPath(owned, out var row, out var names) && _present.TryGetValue(row, out var present) && present.Contains(string.Join(".", names)))
            return ownerKey.ConvertIfRequired(node.Type);

        return KeyOrNull(ownerKey, owned, node.Type);
    }

    private static Expression KeyOrNull(Expression ownerKey, Expression owned, Type type)
    {
        var nullableType = type.IsValueType ? type.MakeNullable() : type;
        var key = Expression.Condition(
            IsThere(owned), ownerKey.ConvertIfRequired(nullableType), Expression.Constant(null, nullableType));

        return key.ConvertIfRequired(type);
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
        if (FindStoredKey(node) is not { } storedKey || !node.TryGetMemberOrEFProperty(out var receiver, out _))
            return false;

        owned = receiver.RemoveConvert();
        if (!TryGetPath(owned, out var row, out _))
            return false;

        ownerKey = ReadKey(row, storedKey);
        return true;
    }

    // The owner's stored key that the key read by the node is a copy of.
    private IProperty? FindStoredKey(Expression node)
        => node.TryGetMemberOrEFProperty(out var receiver, out var keyName)
           && TryGetPath(receiver, out var row, out var names)
           && _rows.TryGetValue(row, out var rowType)
           && FindOwnedType(rowType, names) is { } ownedType
           && ownedType.FindProperty(keyName) is { } key
           && FindStoredKey(key) is { } storedKey
           && CanReadAs(storedKey, node.Type)
            ? storedKey
            : null;

    private static IProperty? FindStoredKey(IProperty key)
    {
        if (!key.IsOwnedTypeKey() || key.GetElementName().Length > 0)
            return null;

        while (key.IsOwnedTypeKey())
        {
            if (key.FindFirstPrincipal() is not { } principal || principal == key)
                return null;

            key = principal;
        }

        return key;
    }

    private static bool CanReadAs(IProperty key, Type type)
        => type == typeof(object) || type.UnwrapNullableType() == key.ClrType;

    private static MethodCallExpression ReadKey(ParameterExpression row, IProperty key)
        => Expression.Call(typeof(EF), nameof(EF.Property), [key.ClrType], row, Expression.Constant(key.Name));

    // The members read from a lambda parameter, from the root down.
    private static bool TryGetPath(Expression expression, [NotNullWhen(true)] out ParameterExpression? row, out List<string> names)
    {
        names = [];
        expression = expression.RemoveConvert();
        while (expression.TryGetMemberOrEFProperty(out var receiver, out var name))
        {
            names.Insert(0, name);
            expression = receiver.RemoveConvert();
        }

        row = expression as ParameterExpression;
        return row is not null && names.Count > 0;
    }

    private static IEntityType? FindOwnedType(IEntityType entityType, IEnumerable<string> references)
    {
        foreach (var reference in references)
        {
            if (entityType.FindNavigation(reference) is not { IsCollection: false } navigation || !navigation.IsEmbedded())
                return null;

            entityType = navigation.TargetEntityType;
        }

        return entityType;
    }

    // The owned references that every row of the source has, because a filter tested them.
    private static HashSet<string> FindPresentReferences(Expression source)
    {
        var present = new HashSet<string>();
        while (source is MethodCallExpression { Arguments: [var inner, ..] } call
               && call.Method.DeclaringType == typeof(Queryable)
               && call.Method.Name is nameof(Queryable.Where) or nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending)
                   or nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending) or nameof(Queryable.Skip) or nameof(Queryable.Take))
        {
            if (call.Method.Name == nameof(Queryable.Where))
            {
                var predicate = call.Arguments[1].UnwrapLambdaFromQuote();
                foreach (var conjunct in predicate.Body.FlattenAndAlso())
                {
                    if (conjunct is BinaryExpression { NodeType: ExpressionType.NotEqual, Right: ConstantExpression { Value: null } } test
                        && TryGetPath(test.Left, out var row, out var names)
                        && row == predicate.Parameters[0])
                    {
                        present.Add(string.Join(".", names));
                    }
                }
            }

            source = inner;
        }

        return present;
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

        // o.Lines, or o.Shipping.Lines
        if (!TryGetPath(array, out var row, out var names)
            || row != owner
            || FindOwnedType(ownerType, names.SkipLast(1))?.FindNavigation(names[^1]) is not { IsCollection: true } navigation
            || !navigation.IsEmbedded())
        {
            return null;
        }

        var predicate = where.Arguments[1].UnwrapLambdaFromQuote();
        var conjuncts = predicate.Body.FlattenAndAlso();
        var positions = conjuncts.Select(c => FindPosition(c, predicate.Parameters[0], navigation.TargetEntityType)).OfType<Expression>().ToList();
        if (positions is not [var position])
            return null;

        var exists = RegisterParameter("position", Expression.GreaterThan(position, Expression.Constant(0)));
        var index = RegisterParameter("position", Expression.Subtract(position, Expression.Constant(1)));
        var elementReader = new ElementReader(this, navigation.TargetEntityType, owner, array, position, index);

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
                selectMany.Arguments[0],
                Expression.Quote(Expression.Lambda(condition, owner))),
            Expression.Quote(Expression.Lambda(body, owner)));
    }

    private static bool IsQueryable(MethodCallExpression call, string name)
        => call.Method.DeclaringType == typeof(Queryable) && call.Method.Name == name;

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

    private Expression RegisterParameter(string kind, Expression value)
        => _queryCompilationContext.RegisterRuntimeParameter(
            NativeQueryParameter.CreateSyntheticName(kind, _parameters++),
            Expression.Lambda(
                NativeQueryParameter.ReplaceQueryParameters(value, QueryCompilationContext.QueryContextParameter),
                QueryCompilationContext.QueryContextParameter));

    /// <summary>
    /// Replaces what is read from the element of the unwound collection with a read from the array of the owner.
    /// </summary>
    private sealed class ElementReader(
        OwnedKeyRewritingVisitor visitor, IEntityType elementType, ParameterExpression owner, Expression array, Expression position, Expression index)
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
            if (node is null)
                return node;

            // The element is there, so it has a key.
            if (visitor.TryMatchKeyComparison(node, FindOwnerKey) is { } comparison)
            {
                if (comparison.Value is null)
                    return Expression.Constant(!comparison.IsEqual);

                var equal = AreEqual(comparison.Key, Visit(comparison.Value));
                return comparison.IsEqual ? equal : Expression.Not(equal);
            }

            if (!node.TryGetMemberOrEFProperty(out var receiver, out var name))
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

                if (FindOwnerKey(node) is { } ownerKey)
                    return ownerKey.ConvertIfRequired(node.Type);

                Failed = true;
                return node;
            }

            // o.Lines.ElementAt(index).Product.Name
            return ReplacingExpressionVisitor.Replace(
                current, Expression.Call(typeof(Enumerable), nameof(Enumerable.ElementAt), [elementType.ClrType], array, index), node);
        }

        private Expression? FindOwnerKey(Expression node)
            => node.TryGetMemberOrEFProperty(out var receiver, out var name)
               && IsElement(receiver, _row)
               && elementType.FindProperty(name) is { } key
               && FindStoredKey(key) is { } storedKey
               && CanReadAs(storedKey, node.Type)
                ? ReadKey(owner, storedKey)
                : null;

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
