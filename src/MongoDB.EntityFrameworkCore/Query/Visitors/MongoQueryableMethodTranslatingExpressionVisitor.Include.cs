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
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Query.Expressions;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation.Stages;

namespace MongoDB.EntityFrameworkCore.Query.Visitors;

// Reference and collection Include chain recognition and confirmation over join scopes.
internal sealed partial class MongoQueryableMethodTranslatingExpressionVisitor
{
    /// <summary>
    /// Whether <paramref name="selector"/> is the <c>Select(x =&gt; IncludeExpression)</c> nav-expansion generates for a
    /// single-level root collection <c>Include</c>. Its <c>$lookup</c> is registered later by
    /// <see cref="MongoProjectionBindingExpressionVisitor"/>, so the Select must not be marked non-representable.
    /// </summary>
    /// <remarks>
    /// The root's owned auto-includes nest in the same selector and are transparent, as in <see cref="TryGetJoinedIncludes"/>. A selector
    /// of owned includes only is <see cref="IsOwnedEmbeddedIncludeSelector"/>'s.
    /// </remarks>
    private static bool IsSingleLevelCollectionIncludeSelector(LambdaExpression selector)
    {
        // Sibling collection Includes (Include(c => c.Orders).Include(c => c.Tags)) nest through EntityExpression; each is its own
        // root-level $lookup, registered when the projection binder visits it.
        var body = selector.Body;
        var sawInclude = false;
        while (body is IncludeExpression { Navigation: INavigation navigation } includeExpression)
        {
            if (navigation.IsEmbedded())
            {
                // Owned data lives in the root document; an include of another collection nested past it needs its own $lookup.
                if (HasNonEmbeddedThenInclude(includeExpression.NavigationExpression))
                {
                    return false;
                }
            }
            else if (navigation.IsCollection)
            {
                sawInclude = true;
            }
            else
            {
                return false;
            }

            body = includeExpression.EntityExpression;
        }

        return sawInclude && body == selector.Parameters[0];
    }

    /// <summary>
    /// The includes of other collections in a <c>Select(ti =&gt; IncludeExpression(...))</c> over joins, each placed by the join it reads.
    /// </summary>
    /// <param name="EntityScope">Which document the selected entity is: 0 for the root, else the 1-based position of its join.</param>
    /// <param name="ReferenceScopes">The join of each reference <c>Include</c>, at any depth.</param>
    /// <param name="Collections">The collection <c>Include</c>s; each registers its own <c>$lookup</c> when the projection is bound.</param>
    internal sealed record JoinedIncludes(
        int EntityScope, IReadOnlyList<int> ReferenceScopes, IReadOnlyList<IncludeExpression> Collections);

    /// <summary>
    /// Recognizes a selector of an entity with includes over <paramref name="joinCount"/> joins. nav-expansion adds one join for every reference
    /// <c>Include</c>, and the include reads it (<c>ti.Outer.Inner</c>), so the join is found by position. Neither the navigation's name nor its
    /// types identify it: two references can have one target, and a navigation can be reached through several parents.
    /// </summary>
    /// <remarks>
    /// Structural only: <see cref="TryConfirmJoinedIncludes"/> decides whether the joins can be translated. Siblings nest through
    /// <see cref="IncludeExpression.EntityExpression"/>, and <c>ThenInclude</c>s through <see cref="IncludeExpression.NavigationExpression"/>. Owned
    /// auto-includes are in their owner's document and need nothing. <see langword="null"/> if there is no include of another collection.
    /// </remarks>
    internal static JoinedIncludes? TryGetJoinedIncludes(LambdaExpression selector, int joinCount)
    {
        if (selector.Parameters.Count != 1
            || !selector.Parameters[0].Type.IsTransparentIdentifierType())
        {
            return null;
        }

        var parameter = selector.Parameters[0];
        var referenceScopes = new List<int>();
        var collections = new List<IncludeExpression>();

        return TryWalkEntity(selector.Body, out var entityScope)
               && referenceScopes.Count + collections.Count > 0
               && referenceScopes.Distinct().Count() == referenceScopes.Count
            ? new JoinedIncludes(entityScope, referenceScopes, collections)
            : null;

        bool TryWalkEntity(Expression expression, out int scope)
        {
            while (expression is IncludeExpression include)
            {
                if (!TryWalkInclude(include))
                {
                    scope = -1;
                    return false;
                }

                expression = include.EntityExpression;
            }

            return TryGetScope(expression, out scope);
        }

        bool TryWalkInclude(IncludeExpression include)
        {
            if (include.Navigation is not INavigation navigation)
            {
                return false;
            }

            if (navigation.IsEmbedded())
            {
                return TryWalkOwned(include);
            }

            if (navigation.IsCollection)
            {
                collections.Add(include);
                return true;
            }

            if (!TryWalkEntity(include.NavigationExpression, out var scope) || scope == 0)
            {
                return false;
            }

            referenceScopes.Add(scope);
            return true;
        }

        // An owned entity's own includes: a reference is a join like any other, reading its key at the owned path. A $lookup can't read a key in
        // each element of an array, and the array of an included collection has no place in the owned document.
        bool TryWalkOwned(IncludeExpression owned)
        {
            var expression = owned.NavigationExpression;
            if (((INavigation)owned.Navigation).IsCollection)
            {
                return !HasNonEmbeddedThenInclude(expression);
            }

            for (; expression is IncludeExpression include; expression = include.EntityExpression)
            {
                if (include.Navigation is INavigation navigation && navigation.IsCollection && !navigation.IsEmbedded()
                    || !TryWalkInclude(include))
                {
                    return false;
                }
            }

            return true;
        }

        // Counted from the newest join: `Inner` after n `Outer`s is the join n before it. Only `Outer`s lead to what the first join was over.
        bool TryGetScope(Expression expression, out int scope)
        {
            var steps = new List<string>();
            while (expression is MemberExpression member && member.IsTransparentIdentifierOuterOrInnerAccess())
            {
                steps.Add(member.Member.Name);
                expression = member.Expression!;
            }

            steps.Reverse();
            var outers = steps.TakeWhile(step => step == "Outer").Count();
            scope = outers == steps.Count ? 0 : joinCount - outers;

            // An `Inner` with a further step reads into a join source that was itself a join.
            return expression == parameter && steps.Count > 0 && scope >= 0 && (scope == 0 || outers == steps.Count - 1 && scope > 0);
        }
    }

    /// <summary>
    /// Confirms every join under a selector with includes, or changes nothing and returns <see langword="false"/>. The joins the includes
    /// don't read are the query's own.
    /// </summary>
    /// <remarks>
    /// Confirming registers the <c>$lookup</c>s, which also changes the fallback's pipeline, so a wrong admission is wrong in every mode.
    /// An eligible join's <c>$lookup</c> is known to implement the written key selectors, and nav-expansion wrote those for the navigation.
    /// </remarks>
    private static bool TryConfirmJoinedIncludes(MongoQueryExpression query, JoinedIncludes includes)
    {
        if (!query.Joins.Any(join => join.IsEligibleForIncludeOnly))
        {
            return TryConfirmEligibleJoinedIncludes(query, includes);
        }

        for (var i = 0; i < query.Joins.Count; i++)
        {
            if (!query.Joins[i].IsNativelyEligible
                && !(query.Joins[i].IsEligibleForIncludeOnly && includes.ReferenceScopes.Contains(i + 1)))
            {
                return false;
            }
        }

        // The scope stops at a join that only an Include can use. This selector is one, so here it is complete.
        var scope = query.Select.JoinScope;
        query.Select.JoinScope = CreateJoinScope(query, scope?.OuterEntityType);
        if (TryConfirmEligibleJoinedIncludes(query, includes))
        {
            return true;
        }

        query.Select.JoinScope = scope;
        return false;
    }

    private static bool TryConfirmEligibleJoinedIncludes(MongoQueryExpression query, JoinedIncludes includes)
    {
        var select = query.Select;
        if (!NativeJoinScopeGate.HasCompleteJoinScope(query, out var scope)
            || select.HasBareJoinInnerEntityLeaf)
        {
            return false;
        }

        foreach (var referenceScope in includes.ReferenceScopes)
        {
            // An included entity with a query filter is a feature of its own, with rules for required and optional references.
            if (query.Joins[referenceScope - 1].Lookup is not { ForceUnwind: true, HasInnerPredicate: false })
            {
                return false;
            }
        }

        var ownJoinCount = query.Joins.Count - includes.ReferenceScopes.Count;
        if (ownJoinCount > 0)
        {
            if (select.ConfirmedReferenceIncludeCount > 0)
            {
                // An earlier selector confirmed the query's own joins. Paging recorded after one of them but still in PipelineOps is lowered
                // before every $lookup.
                if (select.ConfirmedReferenceIncludeCount != ownJoinCount
                    || includes.EntityScope != 0
                    || select.HasPagingDeferredPastAChainJoin && !query.AreAllJoinsRowCountPreserving())
                {
                    return false;
                }
            }
            else if (query.Joins.Count > 1 && select.HasPagingDeferredPastAChainJoin && !query.AreAllJoinsRowCountPreserving()
                     || !NativeJoinScopeGate.TryAdmitSingleEligibleNativeJoinScope(query, out _))
            {
                return false;
            }
        }
        else if (includes.EntityScope != 0)
        {
            return false;
        }

        if (ownJoinCount > 0 && select.ConfirmedReferenceIncludeCount == 0)
        {
            NativeJoinScopeProjectionBinder.ConfirmEntireChain(query, scope);
        }
        else
        {
            foreach (var join in query.Joins)
            {
                query.AddLookup(join.Lookup!);
            }

            for (var i = select.ConfirmedReferenceIncludeCount; i < query.Joins.Count; i++)
            {
                select.MarkReferenceIncludeConfirmed();
            }
        }

        foreach (var referenceScope in includes.ReferenceScopes)
        {
            query.Joins[referenceScope - 1].Lookup!.IsIncluded = true;
        }

        if (includes.EntityScope != 0)
        {
            select.MarkBareJoinInnerEntityLeaf();
            select.MarkBareJoinEntityLeaf(query.Joins[includes.EntityScope - 1].Lookup!, isInner: true);
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="navigationExpression"/> is, or contains through further embedded hops, an
    /// <see cref="IncludeExpression"/> with a non-embedded navigation: a real <c>ThenInclude</c> past the looked-up document,
    /// not an owned auto-include living in the same document. An include from an element of an owned collection is in the <c>Select</c>
    /// of that collection's subquery. Recurses both axes; known shapes are already rejected by the
    /// <c>Joins.Count != chain.Count</c> check, so the recursion is defence in depth.
    /// </summary>
    internal static bool HasNonEmbeddedThenInclude(Expression navigationExpression)
    {
        if (navigationExpression is MaterializeCollectionNavigationExpression
            {
                Subquery: MethodCallExpression { Method.Name: nameof(Queryable.Select) } select
            })
        {
            return HasNonEmbeddedThenInclude(select.Arguments[1].UnwrapLambdaFromQuote().Body);
        }

        if (navigationExpression is not IncludeExpression nested)
        {
            return false;
        }

        if (nested.Navigation is not INavigation nestedNavigation || !nestedNavigation.IsEmbedded())
        {
            return true;
        }

        return HasNonEmbeddedThenInclude(nested.EntityExpression) || HasNonEmbeddedThenInclude(nested.NavigationExpression);
    }

    /// <summary>
    /// Whether <paramref name="selector"/> is the <c>Select(x =&gt; IncludeExpression(...))</c> nav-expansion generates for
    /// auto-included owned (embedded) navigations, possibly nested. Owned data lives in the owner's document, so there is
    /// nothing to push down and the Select must not be marked non-representable; any non-embedded navigation falls back.
    /// Owned collections whose elements have further navigations are kept off the streaming shaper by
    /// <see cref="StreamingEligibility"/>.
    /// </summary>
    private static bool IsOwnedEmbeddedIncludeSelector(LambdaExpression selector)
    {
        if (selector.Parameters.Count != 1)
        {
            return false;
        }

        var body = selector.Body;
        var sawInclude = false;

        while (body is IncludeExpression { Navigation: INavigation navigation } include)
        {
            // Embedded arrays and sub-documents need no extra pipeline stage, unless an include of another collection is nested past one.
            if (!navigation.IsEmbedded() || HasNonEmbeddedThenInclude(include.NavigationExpression))
            {
                return false;
            }

            sawInclude = true;
            body = include.EntityExpression;
        }

        return sawInclude && body == selector.Parameters[0];
    }
}
