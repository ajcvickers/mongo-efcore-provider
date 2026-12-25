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
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.Visitors;

// Cross-collection $lookup Include machinery. The driver's LINQ provider has no native LeftJoin and cannot express
// collection or multi-hop joins, so collection navigations (Include / projected collections / ThenInclude / filtered
// Include) become manual $lookup + $unwind stages. Entry points: TryBindProjectedCollectionNavigation and
// TryBindProjectedCollectionNavigationCount, called from VisitMethodCall.
internal sealed partial class MongoProjectionBindingExpressionVisitor : ExpressionVisitor
{
    /// <summary>
    /// Detects and binds a projected cross-collection collection navigation such as
    /// <c>select new { ..., Orders = c.Orders.ToList() }</c>. EF Core lowers the projected collection to
    /// <c>Enumerable.ToList(Queryable.Select(Queryable.Where(DbSet&lt;Target&gt;(), joinPredicate), selector))</c>
    /// where there is no enclosing <see cref="IncludeExpression"/> to register the $lookup. This binds the
    /// projection to a <see cref="CollectionShaperExpression"/> over a dedicated <c>_lookup_&lt;Nav&gt;</c>
    /// array (added as a $lookup on the query), mirroring the cross-collection Include path including the
    /// owned types and any nested $lookups carried by the selector.
    /// </summary>
    private bool TryBindProjectedCollectionNavigation(
        MethodCallExpression methodCallExpression,
        [NotNullWhen(true)] out Expression? result)
    {
        result = null;

        // The emit side (NativeProjectionBinder, NativeJoinScopeProjectionBinder) recognizes the leaf with the same predicate. Without a join, a
        // list that needs no selector is an element leaf (TryBindReferencedElementLeaf).
        if (!TryMatchProjectedCollectionList(
                methodCallExpression, allowNoSelector: QueryExpression.Select is { Route: NativeRoute.Projection, JoinScope: not null },
                out var source, out var selectorBody)
            || !NativeTranslation.NativeCorrelationMatcher.TryMatchRootWhere(source, out var rootExpression, out var correlation))
        {
            return false;
        }

        var targetEntityType = rootExpression.EntityType;

        var outerShaper = FindOuterShaper(correlation);
        if (outerShaper?.StructuralType is not IEntityType outerEntityType)
        {
            return false;
        }

        var navigation = ResolveCollectionNavigation(outerShaper, outerEntityType, targetEntityType, correlation);
        if (navigation == null)
        {
            return false;
        }

        var lookup = new LookupExpression(navigation);
        ExtractFilteredIncludePipeline(source, lookup, targetEntityType);
        ExtractThenIncludesFromSubquery(methodCallExpression.Arguments[0], lookup);

        // On the native route, Visit(outerShaper) would hit VisitExtension's whole-root-entity leaf arm and, inside
        // VisitNew's per-argument loop, replace this member's array-leaf mapping with the whole entity: resolve the
        // EntityProjectionExpression directly. Other routes never reach that arm.
        _includedNavigations.Push(navigation);
        EntityProjectionExpression outerEntityProjection;
        if (QueryExpression.Select.Route == NativeRoute.Projection)
        {
            // FindOuterShaper only returns shapers bound by a ProjectionBindingExpression.
            var outerProjectionBinding = (ProjectionBindingExpression)outerShaper.ValueBufferExpression;
            if (outerProjectionBinding.Index is int existingOuterIndex
                && outerProjectionBinding.QueryExpression == QueryExpression)
            {
                outerEntityProjection = (EntityProjectionExpression)QueryExpression.Projection[existingOuterIndex].Expression;
            }
            else if (outerProjectionBinding.ProjectionMember is not null)
            {
                outerEntityProjection = (EntityProjectionExpression)QueryExpression.GetMappedProjection(
                    outerProjectionBinding.ProjectionMember);
            }
            else
            {
                // Index-bound to a different query expression: practically unreachable; GetMappedProjection(null) would throw.
                _includedNavigations.Pop();
                return false;
            }
        }
        else
        {
            var visitedOuter = Visit(outerShaper);
            if (visitedOuter is not StructuralTypeShaperExpression
                {
                    ValueBufferExpression: ProjectionBindingExpression { Index: int outerIndex }
                })
            {
                _includedNavigations.Pop();
                return false;
            }

            outerEntityProjection = (EntityProjectionExpression)QueryExpression.Projection[outerIndex].Expression;
        }

        // As for an Include, the array goes in the document of the entity it belongs to, which is where the shaper reads it from.
        string ownerPath;
        switch (outerEntityProjection.ParentAccessExpression)
        {
            case RootReferenceExpression:
                ownerPath = "";
                if (QueryExpression.UsesDriverJoinFields)
                {
                    ownerPath = "_outer.";
                    lookup.PrefixLocalField("_outer");
                }

                break;
            case ObjectAccessExpression { AccessExpression: RootReferenceExpression } joined:
                var joinedPath = QueryExpression.UsesDriverJoinFields ? "_inner" : joined.Name;
                ownerPath = $"{joinedPath}.";
                lookup.ReadLocalFieldThrough(joinedPath, QueryExpression.IsJoinedDocumentOptional(joinedPath));
                break;
            default:
                throw new InvalidOperationException(CoreStrings.TranslationFailed(methodCallExpression.Print()));
        }

        QueryExpression.PlaceProjectedCollection(lookup, ownerPath);
        var lookupAlias = lookup.As[ownerPath.Length..];
        QueryExpression.AddLookup(lookup);

        var objectArrayProjection = CreateIncludedArrayProjection(
            navigation, outerEntityProjection.ParentAccessExpression, lookupAlias);

        Expression innerShaperExpression = CreateNullableEntityShaper(
            navigation.TargetEntityType, objectArrayProjection.InnerProjection);

        innerShaperExpression = WrapWithElementIncludes(selectorBody, innerShaperExpression, objectArrayProjection);

        var collectionShaper = new CollectionShaperExpression(
            objectArrayProjection,
            innerShaperExpression,
            navigation,
            navigation.TargetEntityType.ClrType);

        QueryExpression.AddToProjection(objectArrayProjection);
        _includedNavigations.Pop();

        result = ConvertCollection(collectionShaper, methodCallExpression.Type);
        return true;
    }

    /// <summary>
    /// Makes <paramref name="collection"/>, which has the type of its navigation, what the query asked for. A list of an <c>ICollection&lt;T&gt;</c>
    /// is a copy: EF creates a <see cref="HashSet{T}"/> for such a navigation.
    /// </summary>
    internal static Expression ConvertCollection(Expression collection, Type type)
        => type == collection.Type
            ? collection
            : !type.IsAssignableFrom(collection.Type) && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)
                ? Expression.Call(EnumerableMethods.ToList.MakeGenericMethod(type.GetGenericArguments()), collection)
                : Expression.Convert(collection, type);

    /// <summary>
    /// Detects and binds a projected cross-collection collection-navigation Count such as
    /// <c>select new { ..., TotalOrders = c.Orders.Count }</c>. EF Core lowers the count to
    /// <c>Queryable.Count(Queryable.Where(DbSet&lt;Target&gt;(), joinPredicate))</c> (no predicate on the
    /// Count). This registers a dedicated <c>_lookup_&lt;Nav&gt;</c> $lookup (flagged to be injected right
    /// after the root collection source) and binds the count as a scalar projection. The EF-to-driver
    /// translator rewrites the same subtree into a server-side <c>{ $size: "$_lookup_&lt;Nav&gt;" }</c>.
    /// </summary>
    private bool TryBindProjectedCollectionNavigationCount(
        MethodCallExpression methodCallExpression,
        [NotNullWhen(true)] out Expression? result)
    {
        result = null;

        if (methodCallExpression.Method.DeclaringType != typeof(Queryable)
            || methodCallExpression.Arguments.Count != 1)
        {
            return false;
        }

        switch (methodCallExpression.Method.Name)
        {
            case nameof(Queryable.Count):
            case nameof(Queryable.LongCount):
                break;
            default:
                return false;
        }

        if (methodCallExpression.Arguments[0] is not MethodCallExpression
            {
                Method: { Name: nameof(Queryable.Where), DeclaringType: var whereDeclaring },
                Arguments: [EntityQueryRootExpression rootExpression, _]
            } whereCall
            || whereDeclaring != typeof(Queryable))
        {
            return false;
        }

        var targetEntityType = rootExpression.EntityType;

        var outerShaper = FindOuterShaper(whereCall.Arguments[1]);
        if (outerShaper?.StructuralType is not IEntityType outerEntityType)
        {
            return false;
        }

        var navigation = ResolveCollectionNavigation(outerShaper, outerEntityType, targetEntityType, whereCall.Arguments[1].UnwrapLambdaFromQuote());
        if (navigation == null)
        {
            return false;
        }

        // Flagged so the EF-to-driver translator injects it right after the root source, before downstream stages that
        // read the _lookup_<Nav> array.
        // A bare Count reads only the count, which the native renderer may bring back instead of the array (the bridge always reads the plain array).
        var lookup = new LookupExpression(navigation) { InjectAfterRoot = true, IsCountConsumerLookup = true, HasCountConsumer = true };
        QueryExpression.AddLookup(lookup);

        // Keeping a plain MethodCallExpression in the mapping leaves the projection push-down-able
        // (ProjectionAnalyzer.CanPushDown stays true); the EF-to-driver translator rewrites it to $size.
        result = BindWholeLeaf(methodCallExpression);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="call"/> is a quantifier or aggregate (<c>Any</c>/<c>All</c>/<c>Count</c>/<c>LongCount</c>/
    /// <c>Sum</c>/<c>Min</c>/<c>Max</c>/<c>Average</c>) over <c>Where(DbSet&lt;Target&gt;(), predicate)</c>. Structural
    /// only: whether the correlation is the navigation's foreign key is decided by the native binder
    /// (<c>ResolveReferencedCollection</c>), which must have accepted the projection before this is consulted.
    /// </summary>
    private static bool IsReferencedCollectionAggregateLeaf(MethodCallExpression call)
        => call.Method.DeclaringType == typeof(Queryable)
           && call.Method.Name is nameof(Queryable.Any) or nameof(Queryable.All) or nameof(Queryable.Count)
               or nameof(Queryable.LongCount) or nameof(Queryable.Sum) or nameof(Queryable.Min) or nameof(Queryable.Max)
               or nameof(Queryable.Average)
           && call.Arguments is [MethodCallExpression
           {
               Method: { Name: nameof(Queryable.Where), DeclaringType: var whereDeclaring },
               Arguments: [EntityQueryRootExpression, _]
           }, ..]
           && whereDeclaring == typeof(Queryable);

    /// <summary>
    /// Unwrap a (possibly quoted) lambda selector, returning its body and single parameter.
    /// </summary>
    private static Expression UnwrapLambdaBody(Expression selector, out ParameterExpression? parameter)
    {
        var unwrapped = selector.UnwrapQuote();
        if (unwrapped is LambdaExpression { Parameters: [var p] } lambda)
        {
            parameter = p;
            return lambda.Body;
        }

        parameter = null;
        return unwrapped;
    }

    /// <summary>
    /// Whether the selector body materializes the element entity itself — either the identity parameter
    /// or an <see cref="IncludeExpression"/> chain (ThenInclude) whose innermost entity is that parameter.
    /// </summary>
    private static bool IsEntityMaterializingSelector(Expression body, ParameterExpression parameter)
        => body.UnwrapIncludes() == parameter;

    /// <summary>
    /// Matches <c>c.Orders.ToList()</c> (or <c>ToArray</c>, <c>ToHashSet</c>) selected as a value, whose elements are the entities themselves:
    /// <c>ToList(Select(<paramref name="source"/>, selector))</c>. EF adds the <c>Select</c> for what the element includes, its owned types among them, so
    /// an element that includes nothing has none (<paramref name="allowNoSelector"/>). Any other selector is an arbitrary subquery.
    /// </summary>
    internal static bool TryMatchProjectedCollectionList(
        Expression leaf, bool allowNoSelector,
        [NotNullWhen(true)] out Expression? source, [NotNullWhen(true)] out Expression? selectorBody)
    {
        source = selectorBody = null;
        if (leaf is not MethodCallExpression { Method: { DeclaringType: var declaringType, Name: var name }, Arguments: [var argument] }
            || declaringType != typeof(Enumerable)
            || name is not (nameof(Enumerable.ToList) or nameof(Enumerable.ToArray) or nameof(Enumerable.ToHashSet)))
        {
            return false;
        }

        if (argument is MethodCallExpression { Method: { Name: nameof(Queryable.Select), DeclaringType: var selectDeclaring } } select
            && selectDeclaring == typeof(Queryable))
        {
            if (!IsProjectedNavigationListSelector(select.Arguments[1]))
            {
                return false;
            }

            source = select.Arguments[0];
            selectorBody = UnwrapLambdaBody(select.Arguments[1], out _);
            return true;
        }

        source = selectorBody = argument;
        return allowNoSelector;
    }

    /// <summary>
    /// Binds the collection of an entity of a joined row (<c>Select(o => new { o, Others = o.Customer.Orders.ToList() })</c>), whose entity shapers are
    /// already in it. As for <see cref="VisitIncludeExpression"/>, the caller's index-based mapping survives.
    /// </summary>
    internal bool TryBindJoinedCollection(
        MongoQueryExpression queryExpression, Expression expression, [NotNullWhen(true)] out Expression? result)
    {
        result = null;
        if (expression is not MethodCallExpression methodCall)
        {
            return false;
        }

        var previousQueryExpression = _currentQueryExpression;
        _currentQueryExpression = queryExpression;
        try
        {
            return TryBindProjectedCollectionNavigation(methodCall, out result);
        }
        finally
        {
            _currentQueryExpression = previousQueryExpression;
        }
    }

    /// <summary>
    /// Whether a projected collection-navigation list's element <c>Select</c> selector (possibly quoted) materializes the element entity itself, the
    /// only selector <see cref="TryBindProjectedCollectionNavigation"/> binds. The emit side's list arm calls it so the two sides claim the same leaves.
    /// </summary>
    internal static bool IsProjectedNavigationListSelector(Expression selector)
    {
        var body = UnwrapLambdaBody(selector, out var parameter);
        return parameter != null && IsEntityMaterializingSelector(body, parameter);
    }

    /// <summary>
    /// Locate the outer entity <see cref="StructuralTypeShaperExpression"/> — the principal side of the join —
    /// referenced inside a projected collection navigation's FK-correlation predicate (e.g. the <c>c</c> in
    /// <c>o =&gt; o.CustomerId == c.Id</c>). The shaper can sit at any depth within the predicate tree, so we
    /// walk the tree with <see cref="ShaperFinder"/> and keep the first shaper that is bound through a
    /// <see cref="ProjectionBindingExpression"/> — that one is an entity projected by the enclosing query (the
    /// outer entity we want), as opposed to any transient shaper introduced inside the subquery itself.
    /// Returns <see langword="null"/> when no such shaper is present.
    /// </summary>
    private static StructuralTypeShaperExpression? FindOuterShaper(Expression predicate)
    {
        StructuralTypeShaperExpression? found = null;
        var finder = new ShaperFinder(shaper =>
        {
            if (found == null && shaper.ValueBufferExpression is ProjectionBindingExpression)
            {
                found = shaper;
            }
        });
        finder.Visit(predicate);
        return found;
    }

    /// <summary>
    /// A minimal <see cref="ExpressionVisitor"/> that surfaces every <see cref="StructuralTypeShaperExpression"/>
    /// in a subtree by invoking the supplied callback for each one. A visitor (rather than a positional
    /// pattern-match) is required because a shaper node — EF Core's representation of a materialized entity — is
    /// an <see cref="ExpressionType.Extension"/> node that can be nested at arbitrary depth inside a predicate
    /// (under <c>==</c>, <c>&amp;&amp;</c>, conversions, <c>EF.Property</c> calls, …), with no fixed position to
    /// match against, so the whole tree must be traversed. Reporting every match through a callback (instead of
    /// returning one) lets the caller apply its own selection policy — see <see cref="FindOuterShaper"/>.
    /// </summary>
    private sealed class ShaperFinder(Action<StructuralTypeShaperExpression> onFound) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            if (node is StructuralTypeShaperExpression shaper)
            {
                onFound(shaper);
                return node;
            }

            return base.VisitExtension(node);
        }
    }

    /// <summary>
    /// Resolves the collection navigation off <paramref name="outerEntityType"/> whose target is
    /// <paramref name="targetEntityType"/> AND whose foreign-key correlation <paramref name="correlationPredicate"/> is;
    /// <see langword="null"/> otherwise, in which case the caller declines the <c>$lookup</c> fast-path.
    /// </summary>
    /// <remarks>
    /// The target type alone is not enough: binding emits <c>$lookup {localField: principalKey, foreignField: fk}</c>, so any
    /// other predicate (<c>Orders.Where(o =&gt; o.Total &gt; 5).Count()</c>, a <c>GroupJoin</c> on <c>Name == Tag</c>, a
    /// non-key outer member) would silently answer with the foreign-key rows. Same strict match as the native binders
    /// (<see cref="NativeTranslation.NativeCorrelationMatcher.TryMatchCorrelatedCollection"/>).
    /// </remarks>
    internal static INavigation? ResolveCollectionNavigation(
        StructuralTypeShaperExpression outerShaper,
        IEntityType outerEntityType,
        IEntityType targetEntityType,
        LambdaExpression correlationPredicate)
        => NativeTranslation.NativeCorrelationMatcher.TryMatchCorrelatedCollection(
            correlationPredicate.Body, outerEntityType, outerShaper, targetEntityType, requireEmbedded: false, out var navigation)
            ? navigation
            : null;

    /// <summary>
    /// Finds the document that the entity of a collection <c>Include</c> is read from. <paramref name="lookup"/> is the <c>$lookup</c> of the join
    /// it comes from, matched by alias, or <see langword="null"/> for the root. <see langword="false"/> if the entity doesn't say.
    /// </summary>
    private bool TryGetDeclaringDocument(IncludeExpression includeExpression, out LookupExpression? lookup)
    {
        lookup = null;
        if (includeExpression.EntityExpression.UnwrapIncludes() is not StructuralTypeShaperExpression
            {
                ValueBufferExpression: ProjectionBindingExpression binding
            }
            || binding.QueryExpression != QueryExpression)
        {
            return false;
        }

        var projection = binding switch
        {
            { Index: int index } => QueryExpression.Projection[index].Expression,
            { ProjectionMember: { } member } => QueryExpression.GetMappedProjection(member),
            _ => null
        };

        switch ((projection as EntityProjectionExpression)?.ParentAccessExpression)
        {
            case RootReferenceExpression:
                return true;
            case ObjectAccessExpression { AccessExpression: RootReferenceExpression } access
                when access.Navigation is not { } navigation || !navigation.IsEmbedded():
                lookup = QueryExpression.GetPendingLookups().FirstOrDefault(l => l.As == access.Name && l.ShouldUnwind);
                return lookup is not null;
            default:
                return false;
        }
    }

    /// <summary>
    /// For cross-collection collection Include (e.g., Customer.Include(c => c.Orders)),
    /// build an IncludeExpression with a CollectionShaperExpression that reads from the $lookup array.
    /// The $lookup stage is appended via AppendLookupStages in the LINQ translator.
    /// </summary>
    private Expression RewriteCollectionIncludeForLookup(
        IncludeExpression includeExpression,
        INavigation navigation,
        string lookupAlias)
    {
        _includedNavigations.Push(navigation);
        var visitedEntity = Visit(includeExpression.EntityExpression);

        // A reference Include off the same root may already wrap the entity in IncludeExpressions: unwrap to the shaper
        // carrying the projection index; visitedEntity is passed to Update below to preserve the wrapping.
        var shaperCandidate = visitedEntity.UnwrapIncludes();

        EntityProjectionExpression outerEntityProjection;
        if (shaperCandidate is StructuralTypeShaperExpression { ValueBufferExpression: ProjectionBindingExpression { Index: int idx } })
        {
            outerEntityProjection = (EntityProjectionExpression)QueryExpression.Projection[idx].Expression;
        }
        else if (shaperCandidate is StructuralTypeShaperExpression
                 {
                     ValueBufferExpression: ProjectionBindingExpression { ProjectionMember: { } member }
                 }
                 && _projectionMapping.TryGetValue(member, out var rootLeaf)
                 && rootLeaf is EntityProjectionExpression rootEntityProjection)
        {
            // The whole root beside other members of a native projection is bound by its member (VisitExtension's first arm).
            outerEntityProjection = rootEntityProjection;
        }
        else
        {
            _includedNavigations.Pop();
            return base.VisitExtension(includeExpression);
        }

        var objectArrayProjection = CreateIncludedArrayProjection(
            navigation, outerEntityProjection.ParentAccessExpression, lookupAlias);

        Expression innerShaperExpression = CreateNullableEntityShaper(
            navigation.TargetEntityType, objectArrayProjection.InnerProjection);

        // Wrap with IncludeExpressions for the element's owned navigations and nested collections (ThenInclude) so the binding
        // remover processes them per parent document.
        innerShaperExpression = WrapWithNestedCollectionIncludes(
            includeExpression.NavigationExpression, innerShaperExpression, objectArrayProjection);

        var collectionShaper = new CollectionShaperExpression(
            objectArrayProjection,
            innerShaperExpression,
            navigation,
            navigation.TargetEntityType.ClrType);

        QueryExpression.AddToProjection(objectArrayProjection);
        _includedNavigations.Pop();

        return includeExpression.Update(visitedEntity, collectionShaper);
    }

    /// <summary>
    /// The array of an included collection. Its elements get an identity of their own: a plain <see cref="RootReferenceExpression"/> of the
    /// element type equals the query root's when the root has that type (a self-reference, or <c>Kids.Include(k => k.Owner.Kids)</c>), and the
    /// shaper would then read the root from the element's variable.
    /// </summary>
    private static ObjectArrayProjectionExpression CreateIncludedArrayProjection(
        INavigation navigation, Expression parentAccessExpression, string lookupAlias)
        => new(
            navigation,
            parentAccessExpression,
            lookupAlias,
            new EntityProjectionExpression(
                navigation.TargetEntityType,
                new RootReferenceExpression(navigation.TargetEntityType, (navigation, lookupAlias, parentAccessExpression))));

    /// <summary>
    /// Process the NavigationExpression of an Include, extracting:
    /// - Nested ThenInclude $lookups (added as pipeline stages on the parent lookup)
    /// - Filtered Include operations (OrderBy, Skip, Take)
    /// </summary>
    private static void ExtractNestedIncludePipeline(
        Expression navigationExpression,
        LookupExpression parentLookup,
        IEntityType targetEntityType)
    {
        while (navigationExpression is IncludeExpression nestedInclude
               && nestedInclude.Navigation is INavigation nestedNav
               && !nestedNav.IsEmbedded() && nestedNav.IsCollection)
        {
            var nestedLookup = new LookupExpression(nestedNav);
            ExtractNestedIncludePipeline(nestedInclude.NavigationExpression, nestedLookup, nestedNav.TargetEntityType);

            parentLookup.PipelineStages.Add(BuildLookupDocument(nestedLookup));
            // PipelineKind is write-once: don't overwrite DiscriminatorNarrowed or FilteredInclude.
            if (parentLookup.PipelineKind == LookupPipelineKind.None)
            {
                parentLookup.PipelineKind = LookupPipelineKind.NestedInclude;
            }

            navigationExpression = nestedInclude.EntityExpression;
        }

        if (navigationExpression is MaterializeCollectionNavigationExpression materialize)
        {
            var subquery = materialize.Subquery;
            ExtractFilteredIncludePipeline(subquery, parentLookup, targetEntityType);

            ExtractThenIncludesFromSubquery(subquery, parentLookup);
        }
    }

    /// <summary>
    /// Look for IncludeExpressions inside a Select lambda of a collection Include subquery.
    /// These represent ThenInclude on collection-then-collection paths.
    /// </summary>
    private static void ExtractThenIncludesFromSubquery(Expression subquery, LookupExpression parentLookup)
    {
        if (subquery is not MethodCallExpression { Method.Name: "Select" } selectCall)
            return;

        var selectorArg = selectCall.Arguments[1].UnwrapQuote();

        if (selectorArg is not LambdaExpression { Body: IncludeExpression includeExpr })
            return;

        // The includes of one element are siblings on the entity axis, in any order.
        var current = (Expression)includeExpr;
        while (current is IncludeExpression nested)
        {
            if (nested.Navigation is not INavigation nav)
            {
                // A many-to-many navigation is not translated. Ending the walk here would also lose the includes below it.
                throw new InvalidOperationException(CoreStrings.TranslationFailed(subquery.Print()));
            }

            if (nav.IsEmbedded())
            {
                // The element's owned auto-include needs no stage. An include of another collection past it does, and is not
                // translated: fail rather than leave that navigation silently unloaded.
                if (MongoQueryableMethodTranslatingExpressionVisitor.HasNonEmbeddedThenInclude(nested.NavigationExpression))
                {
                    throw new InvalidOperationException(CoreStrings.TranslationFailed(subquery.Print()));
                }
            }
            else if (nav.IsCollection)
            {
                var nestedLookup = new LookupExpression(nav);

                if (nested.NavigationExpression is MaterializeCollectionNavigationExpression innerMaterialize)
                {
                    // In this order, as at the root: a filter's $lookup of a reference also serves a ThenInclude of it.
                    ExtractFilteredIncludePipeline(innerMaterialize.Subquery, nestedLookup, nav.TargetEntityType);
                    ExtractThenIncludesFromSubquery(innerMaterialize.Subquery, nestedLookup);
                }

                parentLookup.PipelineStages.Add(BuildLookupDocument(nestedLookup));
                // Write-once, as in ExtractNestedIncludePipeline.
                if (parentLookup.PipelineKind == LookupPipelineKind.None)
                {
                    parentLookup.PipelineKind = LookupPipelineKind.NestedInclude;
                }
            }
            else
            {
                // Reference ThenInclude on a collection item (`od => od.Order`): EF lowers it to a Join inside the collection
                // subquery; emit a nested $lookup + $unwind in the parent pipeline so each element carries the document under
                // "_lookup_<RefNav>". A further include of another collection from the referenced entity is not translated.
                if (MongoQueryableMethodTranslatingExpressionVisitor.HasNonEmbeddedThenInclude(nested.NavigationExpression))
                {
                    throw new InvalidOperationException(CoreStrings.TranslationFailed(subquery.Print()));
                }

                AddReferenceLookupStages(parentLookup, nav);
            }

            current = nested.EntityExpression;
        }
    }

    /// <summary>
    /// Add the $lookup + $unwind stages for a cross-collection reference ThenInclude nested under a
    /// collection Include into the parent lookup's pipeline. The referenced document is unwound
    /// (preserving null) so each parent element carries a single "_lookup_&lt;RefNav&gt;" sub-document.
    /// </summary>
    private static void AddReferenceLookupStages(LookupExpression parentLookup, INavigation referenceNavigation)
    {
        var refLookup = new LookupExpression(referenceNavigation);

        // A filter reads the reference, or the referenced type has one, so ExtractFilteredIncludePipeline has added both stages.
        if (parentLookup.PipelineStages.Exists(s => s.LookupAlias == refLookup.As))
        {
            return;
        }

        parentLookup.PipelineStages.Add(BuildLookupDocument(refLookup));
        // Always preserving, unlike the flat-lookup path: this $unwind runs inside the parent's sub-pipeline, so a
        // non-preserving one would drop collection elements, and an Include must never change the result set.
        parentLookup.PipelineStages.Add(refLookup.ToUnwindStageDocument(preserveNullAndEmptyArrays: true));
        // Write-once, as in ExtractNestedIncludePipeline.
        if (parentLookup.PipelineKind == LookupPipelineKind.None)
        {
            parentLookup.PipelineKind = LookupPipelineKind.NestedInclude;
        }
    }

    /// <summary>
    /// Builds the <c>$lookup</c> stage for a nested lookup. Every nested-lookup construction site must
    /// go through this, or a lookup carrying <see cref="LookupExpression.PipelineStages"/> gets silently
    /// flattened and loses them (EF-374).
    /// </summary>
    private static LookupPipelineStage BuildLookupDocument(LookupExpression lookup)
        => lookup.HasNativeOnlyStages ? new LookupNestedStage(lookup) : lookup.ToLookupStageDocument();

    /// <summary>
    /// Extract filtered Include operations (OrderBy, Skip, Take) from a subquery expression
    /// and add them as pipeline stages to the LookupExpression.
    /// </summary>
    /// <remarks>
    /// Every operator down to the element's query root is either applied or fails the translation. One that is skipped, or that ends the
    /// walk early, silently loses what is below it, which may be a query filter.
    /// Also extracts the source of a joined reference, which has no correlation with the including entity
    /// (<paramref name="isCorrelated"/>).
    /// </remarks>
    private static void ExtractFilteredIncludePipeline(
        Expression navigationExpression,
        LookupExpression lookup,
        IEntityType targetEntityType,
        bool isCorrelated = true)
    {
        var scopes = new NativeTranslation.NativeIncludeScopes(targetEntityType);
        var includedReferences = new HashSet<string>();

        // Walks outermost-first; consecutive OrderBy/ThenBy keys are buffered and flushed as one $sort, since a later
        // $sort would re-sort from scratch and discard earlier keys.
        var stages = new List<LookupPipelineStage>();
        var sortKeys = new List<(string Field, int Direction)>();
        var current = navigationExpression;
        var sawFkCorrelation = !isCorrelated;

        while (current is MethodCallExpression methodCall)
        {
            var methodName = methodCall.Method.Name;
            switch (methodName)
            {
                case "OrderBy" or "ThenBy":
                    sortKeys.Add((GetSortField(methodCall, scopes), 1));
                    current = methodCall.Arguments[0];
                    break;

                case "OrderByDescending" or "ThenByDescending":
                    sortKeys.Add((GetSortField(methodCall, scopes), -1));
                    current = methodCall.Arguments[0];
                    break;

                case "Skip":
                    FlushSortKeys(sortKeys, stages);
                    stages.Add(new BsonDocument("$skip", GetConstantCount(methodCall)));
                    current = methodCall.Arguments[0];
                    break;

                case "Take":
                    FlushSortKeys(sortKeys, stages);
                    stages.Add(new BsonDocument("$limit", GetConstantCount(methodCall)));
                    current = methodCall.Arguments[0];
                    break;

                case "Where":
                    FlushSortKeys(sortKeys, stages);

                    // The synthetic FK-correlation Where is dropped ($lookup localField/foreignField handles it). A user
                    // filtered-Include predicate or HasQueryFilter also lowers to a Where: a $match, in its place among the other
                    // stages. Dropping it would return wrong data (bypassing a soft-delete filter, say), so fail if it can't be
                    // translated. There is one correlation: another predicate that reads the parent is a filter too, and isn't.
                    var predicate = methodCall.Arguments[1].UnwrapLambdaFromQuote();
                    var readsParent = IsFkCorrelationPredicate(predicate);
                    if (!sawFkCorrelation && readsParent)
                    {
                        sawFkCorrelation = true;
                    }
                    else if (!readsParent && NativeTranslation.NativeIncludeFilterTranslator.Translate(scopes, predicate, methodCall.Arguments[0]) is { } match)
                    {
                        stages.Add(new LookupFilterStage(match, predicate));
                    }
                    else
                    {
                        throw new InvalidOperationException(CoreStrings.TranslationFailed(navigationExpression.Print()));
                    }

                    current = methodCall.Arguments[0];
                    break;

                // The Select nav-expansion adds for the element's owned auto-includes and ThenIncludes projects nothing: the user's
                // operators and any query filter are below it.
                case "Select" when IsElementSelector(methodCall.Arguments[1].UnwrapLambdaFromQuote()):
                    AddIncludedReferences(methodCall.Arguments[1].UnwrapLambdaFromQuote().Body, includedReferences);
                    current = methodCall.Arguments[0];
                    break;

                // The join nav-expansion adds for a reference of the element. One that a filter reads, or whose inner side has the
                // referenced type's query filter, runs here. Any other is for a ThenInclude, which adds its own $lookup.
                case "Join" or "LeftJoin":
                    var reference = scopes.GetReference(methodCall);
                    var isFiltered = methodCall.Arguments[1] is not EntityQueryRootExpression;
                    if (reference is { IsRead: true } || isFiltered)
                    {
                        if (reference is null)
                        {
                            throw new InvalidOperationException(CoreStrings.TranslationFailed(navigationExpression.Print()));
                        }

                        reference.MarkRead();
                        ExtractFilteredIncludePipeline(
                            methodCall.Arguments[1], reference.Lookup, reference.Lookup.TargetEntityType, isCorrelated: false);

                        FlushSortKeys(sortKeys, stages);
                        stages.Add(reference.ToUnwindStageDocument());
                        stages.Add(BuildLookupDocument(reference.Lookup));
                    }

                    current = methodCall.Arguments[0];
                    break;

                default:
                    throw new InvalidOperationException(CoreStrings.TranslationFailed(navigationExpression.Print()));
            }
        }

        FlushSortKeys(sortKeys, stages);

        stages.Reverse();
        if (!TryRemoveRepeatedReferences(stages, out var aliases))
        {
            throw new InvalidOperationException(CoreStrings.TranslationFailed(navigationExpression.Print()));
        }

        // The shaper reads only what a ThenInclude loads.
        aliases.ExceptWith(includedReferences);
        if (aliases.Count > 0)
        {
            stages.Add(new BsonDocument("$unset", new BsonArray(aliases)));
        }

        if (stages.Count > 0)
        {
            lookup.PipelineStages.AddRange(stages);

            // Don't overwrite DiscriminatorNarrowed (TPH-narrowed target with its own $match): that combination isn't
            // validated for the native FilteredInclude path.
            if (lookup.PipelineKind == LookupPipelineKind.None)
            {
                lookup.PipelineKind = LookupPipelineKind.FilteredInclude;
            }
        }
    }

    /// <summary>
    /// Removes each <c>$lookup</c> of a reference, with its <c>$unwind</c>, that an earlier one has already run: nav-expansion joins a
    /// reference once for the included type's query filter and again for the user's operators. Returns <see langword="false"/> if two that
    /// share an alias are different, and otherwise the aliases that are left.
    /// </summary>
    private static bool TryRemoveRepeatedReferences(List<LookupPipelineStage> stages, out HashSet<string> aliases)
    {
        aliases = [];
        for (var i = 0; i < stages.Count; i++)
        {
            if (stages[i].LookupAlias is not { } alias || aliases.Add(alias))
            {
                continue;
            }

            // The $unwind is compared too: it is what tells a join that drops elements from one that keeps them.
            var first = stages.FindIndex(s => s.LookupAlias == alias);
            if (!stages[i].Equals(stages[first]) || !stages[i + 1].Equals(stages[first + 1]))
            {
                return false;
            }

            stages.RemoveRange(i, 2);
            i--;
        }

        return true;
    }

    // The aliases that the references loaded by a ThenInclude are read from.
    private static void AddIncludedReferences(Expression selectorBody, HashSet<string> aliases)
    {
        for (var current = selectorBody; current is IncludeExpression include; current = include.EntityExpression)
        {
            aliases.Add(LookupExpression.GetLookupAlias(include.Navigation));
        }
    }

    /// <summary>
    /// The count of a <c>Skip</c> or <c>Take</c> in an included collection's subquery. The stages are built once, when the query is compiled,
    /// so a count that is a query parameter can't be read.
    /// </summary>
    private static int GetConstantCount(MethodCallExpression pagingCall)
        => pagingCall.Arguments[1] is ConstantExpression { Value: int count }
            ? count
            : throw new InvalidOperationException(CoreStrings.TranslationFailed(pagingCall.Print()));

    /// <summary>
    /// Whether <paramref name="selector"/> returns the included collection's element itself, with or without includes: the parameter, or
    /// the outer side of the joins nav-expansion put over the element (<c>ti => Include(ti.Outer, Region, ti.Inner)</c>).
    /// </summary>
    private static bool IsElementSelector(LambdaExpression selector)
    {
        var body = selector.Body.UnwrapIncludes();
        while (body is MemberExpression { Member.Name: "Outer", Expression: { } source } && source.Type.IsTransparentIdentifierType())
        {
            body = source;
        }

        return selector.Parameters.Count == 1 && body == selector.Parameters[0];
    }

    /// <summary>
    /// Emits one $sort stage from the buffered sort keys, if any, and clears the buffer.
    /// </summary>
    /// <remarks>Keys are buffered last-first, so they're walked in reverse to restore key order.</remarks>
    private static void FlushSortKeys(List<(string Field, int Direction)> sortKeys, List<LookupPipelineStage> stages)
    {
        if (sortKeys.Count == 0)
        {
            return;
        }

        var sortDocument = new BsonDocument();
        for (var i = sortKeys.Count - 1; i >= 0; i--)
        {
            sortDocument.Add(sortKeys[i].Field, sortKeys[i].Direction);
        }

        stages.Add(new BsonDocument("$sort", sortDocument));
        sortKeys.Clear();
    }

    /// <summary>
    /// Determines whether a Where predicate lowered into a collection-Include subquery is the synthetic
    /// FK-correlation predicate (the join condition between the parent and the dependent) rather than a
    /// user-supplied filtered-Include predicate or a dependent-side query filter.
    /// </summary>
    /// <remarks>
    /// The FK-correlation predicate references the OUTER (parent) entity — EF lowers that reference as a
    /// <see cref="StructuralTypeShaperExpression"/> (and/or a <see cref="ParameterExpression"/> that is not
    /// the predicate lambda's own parameter). A self-contained user filter / query filter references only
    /// the lambda's own element parameter plus constants / captured closure values, which are query parameters (on
    /// EF8 and EF9 also a <see cref="ParameterExpression"/>, told apart by its name). Classifying
    /// conservatively: only a predicate that references the parent is treated as the (droppable) correlation;
    /// anything self-contained is reported as an (untranslated) filter so it is never silently dropped.
    /// </remarks>
    private static bool IsFkCorrelationPredicate(LambdaExpression predicate)
    {
        var detector = new OuterReferenceDetector(predicate.Parameters);
        detector.Visit(predicate.Body);
        return detector.ReferencesOuter;
    }

    /// <summary>
    /// Walks a predicate body to decide whether it references the OUTER (parent) query — the hallmark of an
    /// FK-correlation/join predicate, as opposed to a self-contained filter on the dependent element. Two
    /// things count as an outer reference: a <see cref="StructuralTypeShaperExpression"/> (a materialized
    /// parent entity), or a <see cref="ParameterExpression"/> the predicate lambda did not itself declare
    /// (a parameter captured from an enclosing scope). A visitor is needed because either can appear at any
    /// depth in the tree; the walk short-circuits via <see cref="ReferencesOuter"/> as soon as one is found,
    /// so the rest of the tree is skipped.
    /// </summary>
    private sealed class OuterReferenceDetector(IReadOnlyList<ParameterExpression> ownParameters) : ExpressionVisitor
    {
        // The parameters of lambdas inside the predicate (`k => k.Stickers.Any(s => ..)`), which are its own too.
        private readonly List<ParameterExpression> _nestedParameters = [];

        public bool ReferencesOuter { get; private set; }

        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
        {
            if (ReferencesOuter || node == null)
            {
                return node;
            }

            if (node is StructuralTypeShaperExpression)
            {
                ReferencesOuter = true;
                return node;
            }

            return base.Visit(node);
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            _nestedParameters.AddRange(node.Parameters);
            return base.VisitLambda(node);
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (!ownParameters.Contains(node) && !_nestedParameters.Contains(node) && !NativeTranslation.NativeQueryParameter.TryGetQueryParameterName(node, out _))
            {
                ReferencesOuter = true;
            }

            return node;
        }
    }

    /// <summary>
    /// Extract the sort field name from an OrderBy/OrderByDescending method call.
    /// </summary>
    private static string GetSortField(MethodCallExpression orderByCall, NativeTranslation.NativeIncludeScopes scopes)
    {
        // The key selector is the second argument: e.g., o => o.OrderID, or through owned/complex hops o => o.Ship.City.
        // The whole chain is resolved (StructuralPath): resolving the leaf's simple name would sort by the root's own
        // same-named property (`City` for `o.Ship.City`). Anything else (not a mapped property: `o.Label.Length`, a
        // computed key) has no element to sort on; a raw member name would $sort on an absent field, which MongoDB treats
        // as all-equal (arbitrary order), so fail loudly.
        // A property of a joined reference (`o.Customer.Name`) is not resolved either.
        if (scopes.Rewrite(orderByCall.Arguments[1].UnwrapLambdaFromQuote(), orderByCall.Arguments[0], out var references) is not { } key
            || references.Count > 0
            || !NativeTranslation.StructuralPath.TryResolveSelectorLeaf(
                Expression.Lambda(key, scopes.Element), scopes.ElementType, out _, out var path))
        {
            throw new InvalidOperationException(CoreStrings.TranslationFailed(orderByCall.Print()));
        }

        return path;
    }

    /// <summary>
    /// Extract the IncludeExpressions nav-expansion put in the subquery's Select lambda (the element's owned auto-includes and
    /// its ThenIncludes) and wrap them around the inner shaper, so the shaper reads the owned data and the nested $lookup
    /// arrays from each parent document.
    /// </summary>
    private Expression WrapWithNestedCollectionIncludes(
        Expression navigationExpression,
        Expression innerShaper,
        ObjectArrayProjectionExpression parentArrayProjection)
    {
        if (navigationExpression is not MaterializeCollectionNavigationExpression materialize)
            return innerShaper;

        if (materialize.Subquery is not MethodCallExpression { Method.Name: "Select" } selectCall)
            return innerShaper;

        var selectorArg = selectCall.Arguments[1].UnwrapQuote();

        return selectorArg is LambdaExpression lambda
            ? WrapWithElementIncludes(lambda.Body, innerShaper, parentArrayProjection)
            : innerShaper;
    }

    /// <summary>
    /// Wrap <paramref name="innerShaper"/> with the IncludeExpressions in <paramref name="selectorBody"/>, the body of the selector
    /// nav-expansion puts over the elements of an included or projected collection.
    /// </summary>
    private Expression WrapWithElementIncludes(
        Expression selectorBody,
        Expression innerShaper,
        ObjectArrayProjectionExpression parentArrayProjection)
    {
        var includes = new List<IncludeExpression>();
        var body = selectorBody;
        while (body is IncludeExpression include)
        {
            includes.Add(include);
            body = include.EntityExpression;
        }

        if (includes.Count == 0)
            return innerShaper;

        var result = innerShaper;
        for (var i = includes.Count - 1; i >= 0; i--)
        {
            var include = includes[i];
            if (include.Navigation is INavigation ownedNav && ownedNav.IsEmbedded())
            {
                result = new IncludeExpression(
                    result, CreateOwnedNavigationShaper(ownedNav, parentArrayProjection.InnerProjection), ownedNav, include.SetLoaded);
            }
            else if (include.Navigation is INavigation { IsCollection: true } nav)
            {
                var nestedLookupAlias = LookupExpression.GetLookupAlias(nav);
                var nestedArrayProjection = CreateIncludedArrayProjection(
                    nav, parentArrayProjection.InnerProjection.ParentAccessExpression, nestedLookupAlias);

                var nestedInnerShaper = CreateNullableEntityShaper(
                    nav.TargetEntityType, nestedArrayProjection.InnerProjection);

                // Recurse so deeper ThenIncludes are wrapped onto this element shaper, else the deepest navigation comes
                // back null. Reads "_lookup_<Nav>" sub-documents relative to THIS collection's element, matching the
                // pipeline from ExtractThenIncludesFromSubquery / AddReferenceLookupStages.
                var wrappedNestedInnerShaper = WrapWithNestedCollectionIncludes(
                    include.NavigationExpression, nestedInnerShaper, nestedArrayProjection);

                var nestedCollectionShaper = new CollectionShaperExpression(
                    nestedArrayProjection,
                    wrappedNestedInnerShaper,
                    nav,
                    nav.TargetEntityType.ClrType);

                result = new IncludeExpression(result, nestedCollectionShaper, nav, include.SetLoaded);
            }
            else if (include.Navigation is INavigation refNav)
            {
                // Reference ThenInclude on a collection item (`od.Order`): the document is unwound under "_lookup_<RefNav>" in
                // each parent element (AddReferenceLookupStages). Visiting the raw EF Join field gives a non-materializable
                // scalar binding, so build the shaper reading it relative to the parent element.
                var refAccess = new NavigationObjectAccessExpression(
                    refNav,
                    parentArrayProjection.InnerProjection.ParentAccessExpression,
                    false,
                    LookupExpression.GetLookupAlias(refNav));
                var refEntityProjection = new EntityProjectionExpression(refNav.TargetEntityType, refAccess);
                var refShaper = CreateElementShaperWithOwnedIncludes(refNav.TargetEntityType, refEntityProjection);

                result = new IncludeExpression(result, refShaper, refNav, include.SetLoaded);
            }
        }

        return result;
    }
}
