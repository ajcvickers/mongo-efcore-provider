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
using System.Reflection;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>Resolves member access over a native join's <c>TransparentIdentifier(Outer, Inner)</c> shape against a <see cref="MongoJoinScope"/>.</summary>
internal static class NativeJoinScopeTranslator
{
    public static bool TryTranslatePredicate(
        MongoJoinScope scope, ParameterExpression rootParam, Expression body,
        [NotNullWhen(true)] out MongoExpression? result)
        => TryTranslateCore(scope, rootParam, body, valueMode: false, out result);

    public static bool TryTranslateValue(
        MongoJoinScope scope, ParameterExpression rootParam, Expression body,
        [NotNullWhen(true)] out MongoExpression? result)
        => TryTranslateCore(scope, rootParam, body, valueMode: true, out result);

    /// <summary>
    /// Whether <paramref name="body"/> references the join's Inner side. <c>NativeSlotPopulator</c>'s Outer-only <c>Where</c>/<c>OrderBy</c> arms
    /// reject such bodies: they record into <c>PipelineOps</c>, which lower before the <c>$lookup</c> materializing Inner, so they would silently
    /// match nothing. Inner-reaching bodies go to separate arms that defer into <c>PostJoinOps</c>.
    /// </summary>
    public static bool ReferencesInnerScope(ParameterExpression rootParam, Expression body)
    {
        var detector = new InnerAccessDetector(rootParam);
        detector.Visit(body);
        return detector.Found;
    }

    /// <summary>
    /// Resolves member access over a chained join's nested <c>TransparentIdentifier</c> shape, restricted to the root scope (index 0), when
    /// <c>scope.Levels.Count > 1</c>. Delegates to <see cref="MongoTransparentScopeResolver"/> with <c>sourceCount = scope.Levels.Count</c>:
    /// index 0 is the root, index <c>k</c> is <c>scope.Levels[k-1]</c>'s Inner.
    /// </summary>
    public static bool TryTranslateRootScopeOnly(
        MongoJoinScope scope, ParameterExpression rootParam, Expression body, bool valueMode,
        [NotNullWhen(true)] out MongoExpression? result)
    {
        result = null;

        if (!TryRerootToSingleScope(scope, rootParam, body, out var scopeIndex, out var rewritten) || scopeIndex != 0)
        {
            return false;
        }

        return TryTranslate(new MongoExpressionTranslator(scope.OuterEntityType), rewritten, valueMode, out result);
    }

    /// <summary>
    /// Resolves a scalar/computed leaf rooted at any single scope of a chained join (never one spanning scopes), by member-name hop chain
    /// rather than CLR type, avoiding the residual gap described in <c>TryTranslateCore</c>. Used by <see cref="NativeJoinScopeProjectionBinder"/>.
    /// </summary>
    public static bool TryTranslateSingleScope(
        MongoJoinScope scope, ParameterExpression rootParam, Expression body, bool valueMode,
        [NotNullWhen(true)] out MongoExpression? result)
        => TryTranslateSingleScopeCore(scope, rootParam, body, valueMode, out _, out result);

    /// <summary>Predicate form of <see cref="TryTranslateSingleScope"/> that also reports the scope index it resolved to (0 = root, <c>k</c> = <c>scope.Levels[k-1]</c>'s Inner) for per-level gates.</summary>
    public static bool TryTranslateSingleScopePredicate(
        MongoJoinScope scope, ParameterExpression rootParam, Expression body,
        out int scopeIndex, [NotNullWhen(true)] out MongoExpression? result)
        => TryTranslateSingleScopeCore(scope, rootParam, body, valueMode: false, out scopeIndex, out result);

    private static bool TryTranslateSingleScopeCore(
        MongoJoinScope scope, ParameterExpression rootParam, Expression body, bool valueMode,
        out int scopeIndex, [NotNullWhen(true)] out MongoExpression? result)
    {
        result = null;
        if (!TryRerootToSingleScope(scope, rootParam, body, out scopeIndex, out var rewritten))
        {
            return false;
        }

        MongoExpressionTranslator translator;
        if (scopeIndex == 0)
        {
            translator = new MongoExpressionTranslator(scope.OuterEntityType);
        }
        else
        {
            var level = scope.Levels[scopeIndex - 1];

            // The throwaway outer parameter never appears in `rewritten` (the body resolves to scopeIndex, not 0), so every member resolves via the inner branch.
            var unusedOuterParam = Expression.Parameter(scope.OuterEntityType.ClrType, "unusedOuterScope");
            translator = new MongoExpressionTranslator(
                level.InnerEntityType, unusedOuterParam, scope.OuterEntityType, level.InnerPrefix);
        }

        return TryTranslate(translator, rewritten, valueMode, out result);
    }

    /// <summary>
    /// A whole complex value of one document of a joined row (<c>o.Customer.Address</c>), as the reference to its stored element that the shaper
    /// materializes it from.
    /// </summary>
    public static bool TryTranslateComplexValue(
        MongoQueryExpression mongoQ, ParameterExpression rootParam, Expression body, [NotNullWhen(true)] out MongoElementRefExpression? result)
    {
        result = null;
        if (!TryRewriteJoined(mongoQ, rootParam, body, out var joined)
            || !joined.Translator.TryTranslateComplexValue(joined.Body, out var path, out var complexProperty))
        {
            return false;
        }

        result = new MongoElementRefExpression(path, complexProperty.ClrType, complexValue: complexProperty);
        return true;
    }

    /// <summary>
    /// Matches an owned object (<c>o.Customer.Address</c>, through owned references only). <paramref name="owner"/> is the index in the scope of the
    /// entity whose document holds it, 0 for the root, and <paramref name="outermost"/> the navigation of that entity which leads to it.
    /// </summary>
    public static bool TryResolveOwnedReference(
        MongoQueryExpression mongoQ, MongoJoinScope scope, ParameterExpression rootParam, Expression body,
        out int owner, [NotNullWhen(true)] out INavigation? outermost)
    {
        var ownerIndex = -1;
        var matched = TryMatchOwnedReference(
            body,
            e => !MongoTransparentScopeResolver.TryResolveScopeDepth(
                e, rootParam, MongoTransparentScopeResolver.TransparentIdentifierHops, scope.Levels.Count, out ownerIndex)
                ? null
                : ownerIndex == 0
                    ? mongoQ.CollectionExpression.EntityType
                    : scope.Levels[ownerIndex - 1].InnerEntityType,
            out _, out var path);
        owner = ownerIndex;
        outermost = matched ? path![0] : null;
        return outermost is not null;
    }

    /// <summary>
    /// Matches a chain of owned references (<c>e.Address.Geo</c>, below the Includes of their own owned types), or one that ends in an owned
    /// collection (<c>e.Address.Lines</c>, <c>e.Address.Lines.ToList()</c>), on an entity that
    /// <paramref name="findEntityType"/> recognizes. Used on the selector and on the shaper made from it, so that both agree on what is one.
    /// </summary>
    public static bool TryMatchOwnedReference(
        Expression body, Func<Expression, IEntityType?> findEntityType,
        [NotNullWhen(true)] out Expression? entity, [NotNullWhen(true)] out IReadOnlyList<INavigation>? path)
    {
        Expression? root = null;
        var navigations = new List<INavigation>();
        var collection = GetOwnedCollection(body);
        var matched = FindSelectedType(collection ?? body, isCollection: collection is not null) is not null;
        entity = matched ? root : null;
        path = matched ? navigations : null;
        return entity is not null && path is not null;

        // The entity type that `node` selects.
        IEntityType? FindSelectedType(Expression node, bool isCollection = false)
        {
            node = NativeJoinScopeProjectionBinder.RemoveEmbeddedIncludes(node);
            if (!node.TryGetMemberOrEFProperty(out var receiver, out var name))
            {
                return null;
            }

            var operand = MemberOwnerType.StripCasts(receiver);
            IEntityType? receiverType;
            if (findEntityType(operand) is { } rootType)
            {
                root = operand;
                receiverType = rootType;
            }
            else
            {
                receiverType = FindSelectedType(operand);
            }

            if (receiverType is null)
            {
                return null;
            }

            var declaringType = (IEntityType)MemberOwnerType.Narrow(receiverType, receiver);
            if (declaringType != receiverType && MemberOwnerType.SharesElementWithSibling(declaringType, name)
                || declaringType.FindNavigation(name) is not { } navigation
                || navigation.IsCollection != isCollection
                || !navigation.IsEmbedded()
                || (isCollection
                    ? !body.Type.IsAssignableFrom(navigation.ClrType)
                      && body.Type != typeof(List<>).MakeGenericType(navigation.TargetEntityType.ClrType)
                    : node.Type != navigation.TargetEntityType.ClrType))
            {
                return null;
            }

            navigations.Add(navigation);
            return navigation.TargetEntityType;
        }
    }

    // The access of the collection in what nav-expansion makes of a selected one: a query over it that includes what its elements own.
    private static Expression? GetOwnedCollection(Expression body)
    {
        var query = body switch
        {
            MaterializeCollectionNavigationExpression materialized => materialized.Subquery,
            MethodCallExpression { Method.Name: nameof(Enumerable.ToList), Arguments: [var source] } toList
                when toList.Method.DeclaringType == typeof(Enumerable) => source,
            _ => null
        };

        if (query is MaterializeCollectionNavigationExpression inner)
        {
            query = inner.Subquery;
        }

        if (query is MethodCallExpression { Method.Name: nameof(Queryable.Select), Arguments: [var elements, var selector] } select
            && select.Method.DeclaringType == typeof(Queryable)
            && selector.UnwrapLambdaFromQuote() is { Parameters: [var element] } lambda
            && NativeJoinScopeProjectionBinder.RemoveEmbeddedIncludes(lambda.Body) == element)
        {
            query = elements;
        }

        return query is MethodCallExpression { Method.Name: nameof(Queryable.AsQueryable), Arguments: [var collection] } asQueryable
               && asQueryable.Method.DeclaringType == typeof(Queryable)
            ? collection
            : query;
    }

    /// <summary>The single scope index <paramref name="body"/> resolves to, as <see cref="TryTranslateSingleScope"/> would, without translating.</summary>
    public static bool TryResolveSingleScopeIndex(
        MongoJoinScope scope, ParameterExpression rootParam, Expression body, out int scopeIndex)
        => TryRerootToSingleScope(scope, rootParam, body, out scopeIndex, out _);

    /// <summary>
    /// Rewrites <paramref name="body"/>'s <c>Outer</c>/<c>Inner</c> hop chain onto one synthetic parameter per scope level
    /// (<see cref="MongoTransparentScopeResolver.ScopeRerootingVisitor"/>). Succeeds only when the whole body resolves to a single scope
    /// index and no other reference to <paramref name="rootParam"/> survives; the caller decides whether the index is acceptable.
    /// </summary>
    private static bool TryRerootToSingleScope(
        MongoJoinScope scope, ParameterExpression rootParam, Expression body,
        out int scopeIndex, [NotNullWhen(true)] out Expression? rewritten)
    {
        scopeIndex = -1;
        rewritten = null;

        // Guard: a parameter that merely exposes members named "Outer"/"Inner" must not be walked as a join chain.
        if (!rootParam.Type.IsTransparentIdentifierType())
        {
            return false;
        }

        var sourceCount = scope.Levels.Count;

        // Index 0 is the root scope's parameter; 1..sourceCount are each level's Inner.
        var scopeParams = new ParameterExpression[sourceCount + 1];
        scopeParams[0] = Expression.Parameter(scope.OuterEntityType.ClrType, "rootScope");
        for (var i = 0; i < sourceCount; i++)
        {
            scopeParams[i + 1] = Expression.Parameter(scope.Levels[i].InnerEntityType.ClrType, $"innerScope{i}");
        }

        var visitor = new MongoTransparentScopeResolver.ScopeRerootingVisitor(
            rootParam, MongoTransparentScopeResolver.TransparentIdentifierHops, sourceCount, scopeParams);
        var candidate = visitor.Visit(body);

        // ScopeRerootingVisitor only rewrites pure Outer*/Inner? hop chains; any other reference to rootParam survives and could resolve against the wrong entity.
        if (visitor.CrossScope
            || visitor.ResolvedScope is not { } resolved
            || candidate.ReferencesParameter(rootParam))
        {
            return false;
        }

        scopeIndex = resolved;
        rewritten = candidate;
        return true;
    }

    /// <summary>
    /// An expression over a joined row, with each document it reads replaced by a parameter that <see cref="Translator"/> resolves.
    /// </summary>
    /// <param name="Translator">Resolves the members of every document of the row.</param>
    /// <param name="Body">The rewritten expression.</param>
    /// <param name="ReadsJoined">Whether it reads a document other than the root.</param>
    /// <param name="ReadsAcross">Whether it reads more than one document.</param>
    internal sealed record JoinedBody(MongoExpressionTranslator Translator, Expression Body, bool ReadsJoined, bool ReadsAcross)
    {
        /// <summary>Translates the expression as a value, which for a condition is its boolean result.</summary>
        public bool TryTranslateValue([NotNullWhen(true)] out MongoExpression? result)
            => Translator.TryTranslateValue(Body, out result)
               || Body.Type == typeof(bool)
               && Translator.TryTranslate(Body, out result)
               && MongoAggregationExpressionRenderer.CanRender(result);
    }

    /// <summary>
    /// Rewrites <paramref name="body"/> to read the documents of the joined row directly, however many it reads. The other methods here resolve an
    /// expression that reads one document (or the two of a single join). <see langword="false"/> if the row has a document that is not a level of
    /// the scope, or the expression reads the row in another way.
    /// </summary>
    /// <remarks>
    /// The result is valid only after every <c>$lookup</c>, and only if <see cref="JoinedBody.ReadsJoined"/> does it need them. An expression that
    /// reads no document (a captured flag) is one only with <paramref name="allowRowIndependent"/>.
    /// </remarks>
    public static bool TryRewriteJoined(
        MongoQueryExpression mongoQ, ParameterExpression rootParam, Expression body, [NotNullWhen(true)] out JoinedBody? joined,
        bool allowRowIndependent = false)
    {
        joined = null;
        if (!rootParam.Type.IsTransparentIdentifierType() || TryGetJoinedScopes(mongoQ) is not { } scopes)
        {
            return false;
        }

        var visitor = new JoinedScopeVisitor(rootParam, scopes);
        var rewritten = visitor.Visit(body);
        if (visitor.Read.Count == 0 && !allowRowIndependent
            || rewritten.ReferencesParameter(rootParam)
            || ReadsUnwoundCollection(mongoQ, rewritten, scopes[0].Parameter))
        {
            return false;
        }

        joined = new JoinedBody(
            new MongoExpressionTranslator(scopes), rewritten, visitor.Read.Any(i => i > 0), visitor.Read.Count > 1);
        return true;
    }

    /// <summary>
    /// The documents of a row: of a join, or of a <c>SelectMany</c> and the joins that start from it. <see langword="null"/> if a join is not a level
    /// of the scope or is not unwound.
    /// </summary>
    public static MongoJoinScope? TryGetRowScope(MongoQueryExpression mongoQ)
    {
        if (mongoQ.Select.UnwindSources is { Count: > 0 } sources)
        {
            return mongoQ.Joins.Count > 0
                ? null
                : new MongoJoinScope(
                    mongoQ.Select.UnwoundRootType ?? mongoQ.CollectionExpression.EntityType,
                    sources.Select(s => new MongoJoinScopeLevel(s.InnerEntityType, s.InnerScopePath, s.MayBeMissing)).ToList());
        }

        return mongoQ.Select.JoinScope is { } scope
               && scope.Levels.Count == mongoQ.Joins.Count
               && mongoQ.Joins.All(j => j.Lookup is { ForceUnwind: true })
            ? scope
            : null;
    }

    /// <summary>
    /// Whether <paramref name="expression"/> reads the array that the <c>$unwind</c> of a <c>SelectMany</c> has replaced with one of its elements:
    /// <c>o.Items.Count</c> after <c>SelectMany(o =&gt; o.Items)</c>. The stage would find a document there, not the array.
    /// </summary>
    public static bool ReadsUnwoundCollection(MongoQueryExpression mongoQ, Expression expression, ParameterExpression root)
    {
        var names = mongoQ.Select.UnwindSources.Select(s => s.UnwoundNavigationName).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (names.Count == 0)
        {
            return false;
        }

        var finder = new NavigationReadFinder(root, names);
        finder.Visit(expression);
        return finder.Found;
    }

    private sealed class NavigationReadFinder(ParameterExpression root, HashSet<string> names) : ExpressionVisitor
    {
        public bool Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            if (!Found
                && node is not null
                && node.TryGetMemberOrEFProperty(out var receiver, out var name)
                && names.Contains(name)
                && MemberOwnerType.StripCasts(receiver) == root)
            {
                Found = true;
            }

            return Found ? node : base.Visit(node);
        }
    }

    /// <summary>The documents of a joined row (<see cref="TryGetRowScope"/>), the root first, each with the parameter that stands for it.</summary>
    public static MongoExpressionTranslator.JoinedScope[]? TryGetJoinedScopes(MongoQueryExpression mongoQ)
    {
        if (TryGetRowScope(mongoQ) is not { } scope)
        {
            return null;
        }

        return
        [
            new(Expression.Parameter(scope.OuterEntityType.ClrType, "root"), scope.OuterEntityType, Path: null, MayBeMissing: false),
            .. scope.Levels.Select((level, i) => new MongoExpressionTranslator.JoinedScope(
                Expression.Parameter(level.InnerEntityType.ClrType, $"joined{i}"), level.InnerEntityType, level.InnerPrefix, level.IsLeftOuter))
        ];
    }

    private sealed class JoinedScopeVisitor(ParameterExpression rootParam, MongoExpressionTranslator.JoinedScope[] scopes) : ExpressionVisitor
    {
        public HashSet<int> Read { get; } = [];

        // EF8 and EF9 read a value of a joined entity through the Includes of its owned types (`Include(ti.Inner, Address).Place`).
        protected override Expression VisitExtension(Expression node)
        {
            var entity = NativeJoinScopeProjectionBinder.RemoveEmbeddedIncludes(node);
            return ReferenceEquals(entity, node) ? base.VisitExtension(node) : Visit(entity);
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.IsTransparentIdentifierOuterOrInnerAccess()
                && MongoTransparentScopeResolver.TryResolveScopeDepth(
                    node, rootParam, MongoTransparentScopeResolver.TransparentIdentifierHops, scopes.Length - 1, out var index)
                && scopes[index].Parameter.Type == node.Type)
            {
                Read.Add(index);
                return scopes[index].Parameter;
            }

            // `(o.Customer != null ? o.Customer : o.Other).Name` is a value of whichever document is chosen.
            if (node.Expression.RemoveConvert() is ConditionalExpression { Type.IsValueType: false } conditional)
            {
                return Visit(
                    Expression.Condition(
                        conditional.Test,
                        Expression.MakeMemberAccess(ConvertTo(conditional.IfTrue, node.Expression!.Type), node.Member),
                        Expression.MakeMemberAccess(ConvertTo(conditional.IfFalse, node.Expression.Type), node.Member)));
            }

            return base.VisitMember(node);

            static Expression ConvertTo(Expression expression, Type type)
                => expression.Type == type ? expression : Expression.Convert(expression, type);
        }
    }

    /// <summary>
    /// Recognizes a top-level <c>rootParam.Inner == null</c> / <c>!= null</c> (either order): a reference-<c>Include</c>'s null check on its
    /// navigation after nav-expansion. Structural only; whether the join may be confirmed is <c>NativeSlotPopulator</c>'s call. Never matches
    /// under <c>Not</c> or a quantifier (see <see cref="MongoLookupNullCheckExpression"/> for why that's safe).
    /// </summary>
    public static bool TryMatchInnerNullCheck(ParameterExpression rootParam, Expression body, out bool isNotNull)
    {
        isNotNull = false;

        if (body is not BinaryExpression { NodeType: ExpressionType.Equal or ExpressionType.NotEqual } binary)
            return false;

        var leftIsInner = IsBareInnerAccess(rootParam, binary.Left);
        var rightIsInner = IsBareInnerAccess(rootParam, binary.Right);

        if (leftIsInner == rightIsInner)
            return false;

        var otherSide = leftIsInner ? binary.Right : binary.Left;
        if (otherSide is not ConstantExpression { Value: null })
            return false;

        isNotNull = binary.NodeType == ExpressionType.NotEqual;
        return true;
    }

    /// <summary>
    /// Depth-agnostic <see cref="TryMatchInnerNullCheck"/> for any non-root scope level, resolved by member-name chain
    /// (<see cref="TryRerootToBareScope"/>). Structural only: callers must check the level is left-outer and its join has a ForceUnwind lookup
    /// (or a non-collection navigation), otherwise the null test is degenerate.
    /// </summary>
    public static bool TryMatchScopeNullCheck(
        MongoJoinScope scope, ParameterExpression rootParam, Expression test,
        out int scopeIndex, out bool isNotNull)
    {
        scopeIndex = -1;
        isNotNull = false;

        if (test is not BinaryExpression { NodeType: ExpressionType.Equal or ExpressionType.NotEqual } binary)
        {
            return false;
        }

        var leftIsBareScope = TryRerootToBareScope(scope, rootParam, binary.Left, out var leftIndex);
        var rightIsBareScope = TryRerootToBareScope(scope, rootParam, binary.Right, out var rightIndex);

        if (leftIsBareScope == rightIsBareScope)
        {
            return false;
        }

        var (matchedIndex, otherSide) = leftIsBareScope ? (leftIndex, binary.Right) : (rightIndex, binary.Left);

        // The root scope (index 0) can never be missing; only an Inner side can.
        if (matchedIndex == 0 || otherSide is not ConstantExpression { Value: null })
        {
            return false;
        }

        scopeIndex = matchedIndex;
        isNotNull = binary.NodeType == ExpressionType.NotEqual;
        return true;
    }

    /// <summary>Resolves a bare scope leaf (a pure <c>Outer</c>/<c>Inner</c> hop chain, e.g. <c>ti.Outer.Outer</c>) to its scope index (0 = root); structural only.</summary>
    public static bool TryResolveBareScopeLeaf(
        MongoJoinScope scope, ParameterExpression rootParam, Expression node, out int scopeIndex)
        => TryRerootToBareScope(scope, rootParam, node, out scopeIndex);

    private static bool TryRerootToBareScope(
        MongoJoinScope scope, ParameterExpression rootParam, Expression node, out int scopeIndex)
    {
        if (!rootParam.Type.IsTransparentIdentifierType())
        {
            scopeIndex = -1;
            return false;
        }

        return MongoTransparentScopeResolver.TryResolveScopeDepth(
            node, rootParam, MongoTransparentScopeResolver.TransparentIdentifierHops, sourceCount: scope.Levels.Count,
            out scopeIndex);
    }

    /// <summary>Translates as a value (<c>TryTranslateValue</c>) or as a predicate/operand (<c>TryTranslate</c>).</summary>
    private static bool TryTranslate(
        MongoExpressionTranslator translator, Expression body, bool valueMode,
        [NotNullWhen(true)] out MongoExpression? result)
        => valueMode
            ? translator.TryTranslateValue(body, out result)
            : translator.TryTranslate(body, out result);

    private static bool IsBareInnerAccess(ParameterExpression rootParam, Expression node)
        => node is MemberExpression { Member.Name: "Inner" } member
           && ReferenceEquals(member.Expression, rootParam)
           && member.IsTransparentIdentifierOuterOrInnerAccess();

    /// <summary>
    /// <c>customers.Contains(od.Order)</c>, arriving as <c>customers.Contains(ti.Inner)</c> after nav-expansion. Needs no <c>$lookup</c>: the
    /// outer document's FK already holds the principal key, so it rewrites to an FK <c>$in</c> over the list's principal keys (the navigation analog
    /// of <see cref="MongoExpressionTranslator.TryTranslateEntityListContains"/>); a dangling FK still compares correctly. Single-property,
    /// non-shadow keys only (<see cref="MongoInExpression"/> can't express a composite <c>$in</c>).
    /// </summary>
    public static bool TryMatchInnerListContains(
        ParameterExpression rootParam, Expression body, INavigation navigation,
        [NotNullWhen(true)] out MongoExpression? result)
    {
        result = null;

        if (body is not MethodCallExpression call
            || !MongoExpressionTranslator.TryMatchContainsMethod(call, out var collection, out var item)
            || !IsBareInnerAccess(rootParam, MongoExpressionTranslator.Unwrap(item)))
            return false;

        if (navigation.IsCollection)
            return false; // reversed (principal-side) shape

        var foreignKey = navigation.ForeignKey;
        if (foreignKey.Properties.Count != 1)
            return false; // composite FK

        var fkProperty = foreignKey.Properties[0];
        if (fkProperty.IsShadowProperty())
            return false;

        var principalKeyProperties = foreignKey.PrincipalKey.Properties;
        if (principalKeyProperties.Count != 1)
            return false; // composite principal key

        var principalKeyProperty = principalKeyProperties[0];
        if (principalKeyProperty.IsShadowProperty())
            return false;

        var valuesNode = MongoExpressionTranslator.TranslateEntityKeyInValues(collection, principalKeyProperty);
        if (valuesNode is null)
            return false;

        result = new MongoInExpression(
            new MongoFieldExpression(fkProperty, MongoExpressionTranslator.GetPropertyFieldPath(fkProperty)),
            valuesNode, negated: false);
        return true;
    }

    private static bool TryTranslateCore(
        MongoJoinScope scope, ParameterExpression rootParam, Expression body, bool valueMode,
        [NotNullWhen(true)] out MongoExpression? result)
    {
        result = null;

        // rootParam.Type must be a flat TransparentIdentifier<TOuter,TInner> whose Outer/Inner types exactly match the recorded scope. A chained second
        // join reuses the first join's JoinScope and its nested top-level Inner can share the recorded InnerEntityType; rewriting it against the first
        // scope would throw or resolve a bogus field (SameTargetTypeJoinTests.Filter_after_a_flattened_multi_join_chain_is_applied_not_dropped).
        //
        // Residual gap: after `.Join(a, b, ...).Select(x => x.Outer).Join(c, d, ...)` the second join's flat TransparentIdentifier can match the first
        // join's recorded types exactly, and scope.InnerPrefix would name the wrong $lookup alias, silently producing wrong data. Every Inner-reaching
        // caller closes it by requiring a single join (Where/OrderBy Inner arms: `mongoQ.Joins.Count == 1`; Select arms: `scope.Levels.Count == Joins.Count`
        // with a depth-1 scope). Any new caller needing Inner access must do likewise.
        //
        // EF's TransparentIdentifier exposes Outer/Inner as fields, not properties (ExpressionExtensionMethods.IsTransparentIdentifierType).
        if (!rootParam.Type.IsTransparentIdentifierType()
            || !TryGetOuterOrInnerMemberType(rootParam.Type, "Outer", out var outerMemberType)
            || outerMemberType != scope.OuterEntityType.ClrType
            || !TryGetOuterOrInnerMemberType(rootParam.Type, "Inner", out var innerMemberType)
            || innerMemberType != scope.Levels[0].InnerEntityType.ClrType)
        {
            return false;
        }

        var outerParam = Expression.Parameter(scope.OuterEntityType.ClrType, "outerScope");
        var innerParam = Expression.Parameter(scope.Levels[0].InnerEntityType.ClrType, "innerScope");
        var splitter = new ScopeSplittingVisitor(rootParam, outerParam, innerParam);
        var rewritten = splitter.Visit(body);

        // Require at least one Outer/Inner access and no other access to rootParam: otherwise a Where after an Include-generated join with an ordinary
        // root-scoped body resolves against scope.InnerEntityType, silently returning zero rows instead of falling back (NativeJoinTests /
        // RequiredNavigationUnwindTests / Ef369MultiJoinComposedTests).
        if (!splitter.SawScopedAccess || splitter.SawUnscopedRootAccess)
            return false;

        var translator = new MongoExpressionTranslator(
            scope.Levels[0].InnerEntityType, outerParam, scope.OuterEntityType, scope.Levels[0].InnerPrefix);

        return TryTranslate(translator, rewritten, valueMode, out result);
    }

    /// <summary>Flat, single-hop rewrite of <c>rootParam.Outer</c>/<c>rootParam.Inner</c> subtrees onto the outer/inner parameters; a bare <c>x.Outer</c> becomes the parameter itself.</summary>
    private sealed class ScopeSplittingVisitor(
        ParameterExpression rootParam, ParameterExpression outerParam, ParameterExpression innerParam)
        : ExpressionVisitor
    {
        /// <summary>Whether at least one <c>rootParam.Outer</c>/<c>rootParam.Inner</c> access was rewritten.</summary>
        public bool SawScopedAccess { get; private set; }

        /// <summary>Whether <c>rootParam</c> was referenced other than via <c>.Outer</c>/<c>.Inner</c>, so the body isn't shaped like the join's TransparentIdentifier.</summary>
        public bool SawUnscopedRootAccess { get; private set; }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (ReferenceEquals(node.Expression, rootParam))
            {
                // Checked by declaring type, not just name, so a joined entity with its own Outer/Inner member isn't mistaken for join plumbing (agree with MongoEFToLinqTranslatingExpressionVisitor.LeftJoin.cs).
                if (node.IsTransparentIdentifierOuterOrInnerAccess())
                {
                    SawScopedAccess = true;
                    return node.Member.Name == "Outer" ? outerParam : innerParam;
                }

                SawUnscopedRootAccess = true;
            }

            return base.VisitMember(node);
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (ReferenceEquals(node, rootParam))
                SawUnscopedRootAccess = true;

            return base.VisitParameter(node);
        }
    }

    private sealed class InnerAccessDetector(ParameterExpression rootParam) : ExpressionVisitor
    {
        public bool Found { get; private set; }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (IsBareInnerAccess(rootParam, node))
            {
                Found = true;
            }

            return base.VisitMember(node);
        }
    }

    /// <summary>The type of a <c>TransparentIdentifier</c>'s "Outer"/"Inner" member, accepting a field (EF Core's shape) or a property (defensively).</summary>
    private static bool TryGetOuterOrInnerMemberType(Type transparentIdentifierType, string memberName, out Type? memberType)
    {
        memberType = transparentIdentifierType
            .GetMember(memberName, MemberTypes.Field | MemberTypes.Property, BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault() switch
        {
            FieldInfo field => field.FieldType,
            PropertyInfo property => property.PropertyType,
            _ => null
        };
        return memberType is not null;
    }
}
