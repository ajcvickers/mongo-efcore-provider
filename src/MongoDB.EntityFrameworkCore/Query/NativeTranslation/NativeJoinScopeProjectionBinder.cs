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
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Query.Expressions;
using MongoDB.EntityFrameworkCore.Query.Visitors;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// Populates the native <c>$project</c> slot for a wrapped <c>new {...}</c>/<c>MemberInit</c> <c>Select</c> composed directly after an eligible
/// <c>Join</c>/<c>LeftJoin</c> or chain of them (<see cref="MongoSelectDefinition.JoinScope"/>).
/// </summary>
/// <remarks>
/// Admitted leaves: a whole-entity leaf naming any scope in the chain, or a scalar/computed leaf. At depth 1 the latter uses
/// <see cref="NativeJoinScopeTranslator.TryTranslateValue"/>; for a chain it must resolve to exactly one scope via
/// <see cref="NativeJoinScopeTranslator.TryTranslateSingleScope"/>, since <c>TryTranslateValue</c>'s flat CLR-type check can match the wrong level
/// when a chained join reuses a target type. A leaf spanning scopes declines the whole projection. All leaves are staged, then committed in one
/// block (projections, every level's lookup, one confirmation per level via <see cref="ConfirmEntireChain"/>); nothing is mutated on a decline.
/// <para>
/// A whole-entity Outer leaf stages a <c>$$ROOT</c> reference (<see cref="MongoElementRefExpression.WholeRootDocumentPath"/>) under its own alias;
/// <c>BindResultMember</c> folds the join's shaper into the selector first so the leaf is rebound by index.
/// </para>
/// <para>
/// <b>Alias space.</b> Ordinary leaves are emitted under their member name (the shaper's <c>ProjectionMember</c>), deduped case-insensitively as
/// <c>MongoQueryExpression.AddToProjection</c> does. A whole-entity Inner leaf is the deliberate exception: it stages under the fixed
/// <see cref="MongoJoinScopeLevel.InnerPrefix"/> because <c>MongoProjectionBindingRemovingExpressionVisitor.VisitBinary</c>'s cross-collection arm
/// reads the navigation's <c>_lookup_&lt;Nav&gt;</c> name and ignores the projection alias. Duplicated Inner leaves share it and are emitted once,
/// or pipeline construction fails with a duplicate element name.
/// </para>
/// <para>
/// <b>A computed leaf beside a whole-entity leaf runs only natively</b> (<see cref="MongoSelectDefinition.HasComputedLeafBesideDocument"/>). The driver
/// returns whole documents then; a field leaf is read from one by root-relative path, a computed leaf has no path.
/// </para>
/// </remarks>
internal static class NativeJoinScopeProjectionBinder
{
    internal static bool TryBindProjection(
        MongoQueryExpression mongoQ, LambdaExpression selector, JoinInfo joinInfo)
    {
        if (!TryGetEligibleScope(mongoQ, selector, joinInfo, out var scope))
        {
            return false;
        }

        var rootParam = selector.Parameters[0];

        // A positional container (`new object[] { o, o.Customer }`) is admitted: each element is one `_ctorArg<N>` member read back by index
        // (BuildSelectManyResultShaper's container mode), with the container's boxing Convert peeled so a whole-entity element resolves to its scope.
        if (!selector.Body.TryGetProjectionMembers(out var members, allowContainerElements: true))
        {
            return false;
        }

        var isContainer = selector.Body is NewArrayExpression;

        var staged = new List<MongoProjection>();
        var clientMembers = new List<(string MemberName, IReadOnlyDictionary<Expression, string> Reads)>();
        var readsWithinDocument = false;
        var rootCollections = new Dictionary<string, LookupExpression>();

        // Seeded with aliases already on the query (RebindInnerShaperToOuterQuery registered the inner entity under "_lookup_<Nav>"): AddToProjection would
        // uniquify a colliding user member and the shaper would read a renamed alias the $project never emitted, silently dropping a value. Decline.
        var seenAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var existing in mongoQ.Projection)
        {
            if (existing.Alias is { } existingAlias)
            {
                seenAliases.Add(existingAlias);
            }
        }

        foreach (var (alias, member) in members)
        {
            var leafBody = isContainer ? NativeProjectionBinder.UnwrapContainerElementBoxing(member) : member;

            // A whole-entity leaf naming any scope: root (index 0) or a level's Inner side (1..N), resolved by parameter identity and member-name chain, never CLR
            // type. Root stages $$ROOT under its own alias; Inner under the level's fixed InnerPrefix (see "Alias space").
            //
            // An Include/ThenInclude target arrives wrapped in IncludeExpression; unwrap to the outermost EntityExpression. A reference Include is admitted only
            // when its target is a whole-entity Inner leaf of this scope (its $lookup already is the Include's), which can have Includes of its own;
            // anything else declines, symmetric with BindResultMember.
            var referenceIncludeLevels = new List<MongoJoinScopeLevel>();
            var includesResolvableInLeaf = TryUnwrapIncludes(mongoQ, scope, rootParam, leafBody, referenceIncludeLevels, out var unwrappedLeafBody);

            if (includesResolvableInLeaf && MongoTransparentScopeResolver.TryResolveScopeDepth(
                    unwrappedLeafBody, rootParam, MongoTransparentScopeResolver.TransparentIdentifierHops,
                    sourceCount: scope.Levels.Count, out var scopeIndex))
            {
                if (scopeIndex == 0)
                {
                    if (!TryStage(
                            alias,
                            new MongoElementRefExpression(
                                MongoElementRefExpression.WholeRootDocumentPath, mongoQ.CollectionExpression.EntityType.ClrType)))
                    {
                        return false;
                    }
                }
                else if (!TryStageInnerLevel(scope.Levels[scopeIndex - 1], staged, seenAliases))
                {
                    return false;
                }

                // Each reference Include's target document must survive the $project for its NavigationExpression to read; staged like an Inner leaf, sharing its per-level dedup.
                foreach (var referenceLevel in referenceIncludeLevels)
                {
                    if (!TryStageInnerLevel(referenceLevel, staged, seenAliases))
                    {
                        return false;
                    }
                }

                continue;
            }

            // A whole complex value of any document of the row (`o.Customer.Address`).
            if (TryTranslateComplexValue(mongoQ, rootParam, leafBody, out var complexValue))
            {
                if (!TryStage(alias, complexValue))
                {
                    return false;
                }

                continue;
            }

            // An owned object or the collection of an entity of the row: the shaper reads it from the entity's document. For a joined entity, the
            // document's key says whether there is an entity.
            if (TryResolvePart(mongoQ, scope, rootParam, leafBody, out var part))
            {
                if (!TryStagePart(mongoQ, scope, part, staged, seenAliases, rootCollections))
                {
                    return false;
                }

                readsWithinDocument = true;
                continue;
            }

            // A construction whose members are ALL whole-entity Inner leaves (`o1 = new { o2 = ti.Inner }`): the wrapper has no projection of its own; each member's
            // level is staged whole (shared per level with a sibling leaf) and BindResultMember rebinds by index. Root (index 0) and Include-wrapped members decline.
            if (leafBody.TryGetProjectionMembers(out var wrapperMembers)
                && wrapperMembers.Count > 0
                && TryResolveEntityWrapperLevels(scope, rootParam, wrapperMembers, out var wrapperLevels))
            {
                foreach (var wrapperLevel in wrapperLevels)
                {
                    if (!TryStageInnerLevel(wrapperLevel, staged, seenAliases))
                    {
                        return false;
                    }
                }

                continue;
            }

            // A nested wrapped leaf (`CustomerId = new { Id = o.Customer!.CustomerID }`), one level, depth-1 scope only, all of it fields of the joined document. The
            // shaper constructs one with any other member from separate reads. Separate from
            // NativeProjectionBinder.TryGetDocumentConstructionLeaf, though it builds the same node.
            if (scope.Levels.Count == 1
                && leafBody.TryGetProjectionMembers(out var nestedMembers))
            {
                var translatedNestedMembers = new List<(string, MongoExpression)>();
                var seenNestedMembers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var declined = false;

                foreach (var (nestedMemberName, nestedValue) in nestedMembers)
                {
                    // Must be a MongoFieldExpression: ReadDocumentConstructionMemberTyped hard-casts to it. Unlike TryGetDocumentConstructionLeaf, dotted ElementNames are fine (the Inner side lives under
                    // "_lookup_<Nav>" and both read legs split the path) and no HasDefaultKeySerialization check is needed: the join-scope translator declines
                    // value-converted members, or converts a number stored as a string, which isn't a MongoFieldExpression, and reads are property-aware (NativeJoinScopeNestedProjectionTests.Nested_projection_with_value_converted_member_falls_back).
                    if (!NativeJoinScopeTranslator.TryTranslateValue(scope, rootParam, nestedValue, out var nestedLeaf)
                        || nestedLeaf is not MongoFieldExpression
                        || !seenNestedMembers.Add(nestedMemberName))
                    {
                        declined = true;
                        break;
                    }

                    translatedNestedMembers.Add((nestedMemberName, nestedLeaf));
                }

                if (declined
                        ? !TryStageClientMember(mongoQ, scope, rootParam, alias, leafBody, staged, seenAliases, clientMembers)
                        : !TryStage(alias, new MongoDocumentConstructionExpression(leafBody, translatedNestedMembers)))
                {
                    return false;
                }

                continue;
            }

            // Ordinary scalar/computed leaf. A chain must use TryTranslateSingleScope (re-roots onto the single scope its member-name chain names; TryTranslateValue's
            // flat CLR-type check could resolve against the wrong level's alias). A leaf spanning scopes declines the whole projection.
            //
            // A nav-null-check ternary member is tried first: the ordinary arm has no ternary handling. Other ternaries fall through unchanged.
            if (leafBody is ConditionalExpression conditionalLeaf
                && TryTranslateScopeNullCheckConditional(mongoQ, scope, rootParam, conditionalLeaf, out var conditionalValue))
            {
                // Read back whole by alias, so one with a construction its class map would misread is left to the shaper.
                if (NativeProjectionBinder.IsMisreadWholeValueLeaf(conditionalValue)
                        ? !TryStageClientMember(mongoQ, scope, rootParam, alias, leafBody, staged, seenAliases, clientMembers)
                        : !TryStageValue(CreateValueProjection(scope, alias, leafBody, conditionalValue)))
                {
                    return false;
                }

                continue;
            }

            // A bare null-check member (`new { o.OrderID, NoCustomer = o.Customer == null }`): the ordinary arm has no entity-null comparison.
            if (TryTranslateScopeNullCheck(mongoQ, scope, rootParam, leafBody, out var nullCheckValue))
            {
                if (!TryStage(alias, nullCheckValue))
                {
                    return false;
                }

                continue;
            }

            MongoExpression? computedLeaf;
            if (scope.Levels.Count > 1)
            {
                // The generic NewExpression -> MongoDocumentConstructionExpression path doesn't guarantee field members, which the read side requires.
                if (leafBody.TryGetProjectionMembers(out _))
                {
                    if (!TryStageClientMember(mongoQ, scope, rootParam, alias, leafBody, staged, seenAliases, clientMembers))
                    {
                        return false;
                    }

                    continue;
                }

                if (!NativeJoinScopeTranslator.TryTranslateSingleScope(scope, rootParam, leafBody, valueMode: true, out computedLeaf)
                    && !TryTranslateJoinedValue(mongoQ, rootParam, leafBody, out computedLeaf))
                {
                    if (TryStageClientMember(mongoQ, scope, rootParam, alias, leafBody, staged, seenAliases, clientMembers))
                    {
                        continue;
                    }

                    return false; // one untranslatable leaf declines the whole projection — no partial commit
                }
            }
            else if (!NativeJoinScopeTranslator.TryTranslateValue(scope, rootParam, leafBody, out computedLeaf)
                     && !TryTranslateJoinedValue(mongoQ, rootParam, leafBody, out computedLeaf))
            {
                if (TryStageClientMember(mongoQ, scope, rootParam, alias, leafBody, staged, seenAliases, clientMembers))
                {
                    continue;
                }

                return false; // one untranslatable leaf declines the whole projection — no partial commit
            }

            // The shaper reads a number that is stored as a string through its property, so the server doesn't have to convert it. As a field it can also
            // be read from a whole document.
            if (computedLeaf is MongoConvertExpression { Operand: MongoFieldExpression storedNumber } convert && MongoExpressionTranslator.IsStoredNumberRead(convert))
            {
                computedLeaf = new MongoFieldExpression(storedNumber.Property, storedNumber.ElementName);
            }

            if (!TryStageTranslatedValue(mongoQ, scope, rootParam, alias, leafBody, computedLeaf, staged, seenAliases, clientMembers))
            {
                return false;
            }
        }

        // Beside a whole document the driver returns whole rows, which a field can be read from by its path, but which have no computed value. Same rule
        // as in NativeProjectionBinder.
        var hasComputedLeafBesideDocument
            = staged.Exists(p => p.Expression is MongoElementRefExpression)
              && staged.Exists(p => p.Expression is not (MongoElementRefExpression or MongoFieldExpression or MongoOuterFieldExpression));
        if (hasComputedLeafBesideDocument && !mongoQ.AllowsComputedLeafBesideDocument)
        {
            return false;
        }

        mongoQ.Select.HasComputedLeafBesideDocument = hasComputedLeafBesideDocument;

        foreach (var projection in staged)
        {
            mongoQ.Select.AddProjection(projection);
        }

        FlagStructuralValues(mongoQ, readsWithinDocument);

        foreach (var (clientMember, reads) in clientMembers)
        {
            mongoQ.Select.AddJoinedClientMember(clientMember, reads);
        }

        ConfirmEntireChain(mongoQ, scope);
        AddCollections(mongoQ, rootCollections);
        return true;

        bool TryStage(string alias, MongoExpression value)
            => TryStageValue(new MongoProjection(alias, value));

        bool TryStageValue(MongoProjection projection)
        {
            if (!seenAliases.Add(projection.Alias))
            {
                return false;
            }

            staged.Add(projection);
            return true;
        }
    }

    /// <summary>What the shaper reads from the document of an entity of the row: the entity's index in the scope (0 for the root), and what to read.</summary>
    private readonly record struct DocumentPart(int Owner, INavigation? OwnedObject, LookupExpression? Collection);

    /// <summary>
    /// Matches an owned object (<c>o.Customer.Address</c>), of which <see cref="DocumentPart.OwnedObject"/> is the outermost navigation, or the
    /// collection of an entity of the row. Pure.
    /// </summary>
    private static bool TryResolvePart(
        MongoQueryExpression mongoQ, MongoJoinScope scope, ParameterExpression rootParam, Expression body, out DocumentPart part)
    {
        if (NativeJoinScopeTranslator.TryResolveOwnedReference(mongoQ, scope, rootParam, body, out var owner, out var ownedObject))
        {
            part = new DocumentPart(owner, ownedObject, null);
            return true;
        }

        var matched = TryResolveCollection(mongoQ, scope, rootParam, body, out owner, out var collection);
        part = new DocumentPart(owner, null, collection);
        return matched;
    }

    private static bool TryStagePart(
        MongoQueryExpression mongoQ, MongoJoinScope scope, DocumentPart part, List<MongoProjection> staged, HashSet<string> seenAliases,
        Dictionary<string, LookupExpression> rootCollections)
        => part switch
        {
            { Owner: > 0 } => TryStageInnerLevel(scope.Levels[part.Owner - 1], staged, seenAliases),
            { Collection: { } collection } => TryStageRootCollection(mongoQ, collection, staged, seenAliases, rootCollections),
            // With the root's key, which is the owned object's too.
            { OwnedObject.TargetEntityType: { } type } => type.GetContainingElementName() is { } element
                                                          && TryStageRootElement(element, type.ClrType, staged, seenAliases)
                                                          && TryStageRootElement("_id", typeof(object), staged, seenAliases),
            _ => false
        };

    /// <summary>
    /// Matches the collection of an entity of the row (<c>o.Customer.Orders.ToList()</c>), which nav-expansion makes a query of its own that compares the
    /// entity's key. <paramref name="owner"/> is the entity's index in the scope, 0 for the root. Pure.
    /// </summary>
    private static bool TryResolveCollection(
        MongoQueryExpression mongoQ, MongoJoinScope scope, ParameterExpression rootParam, Expression body,
        out int owner, [NotNullWhen(true)] out LookupExpression? collection)
    {
        owner = -1;
        collection = null;
        if (!MongoProjectionBindingExpressionVisitor.TryMatchProjectedCollectionList(
                body, allowNoSelector: true, out var source, out var selectorBody)
            || !NativeCorrelationMatcher.TryMatchRootWhere(source, out var target, out var correlation))
        {
            return false;
        }

        var ownerReplacer = new ScopeEntityReplacingVisitor(mongoQ, scope, rootParam);
        var predicate = ownerReplacer.Visit(correlation.Body);
        if (ownerReplacer.Entity is not { } entity
            || !NativeCorrelationMatcher.TryMatchCorrelatedCollection(
                predicate, ownerReplacer.EntityType!, entity, target.EntityType, requireEmbedded: false, out var navigation))
        {
            return false;
        }

        owner = ownerReplacer.ScopeIndex;
        collection = new LookupExpression(navigation);

        // The binder registers the root's lookup before the shaper adds the lookups of what an element includes to it, which one that already has a
        // pipeline can't take.
        return owner > 0
               || !collection.HasPipeline
               || !MongoQueryableMethodTranslatingExpressionVisitor.HasNonEmbeddedThenInclude(selectorBody);
    }

    // An element of the root's document, under its own name. Two owned objects can be in one.
    private static bool TryStageRootElement(string name, Type type, List<MongoProjection> staged, HashSet<string> seenAliases)
    {
        if (seenAliases.Add(name))
        {
            staged.Add(new MongoProjection(name, new MongoElementRefExpression(name, type)));
            return true;
        }

        return staged.Exists(p => p.Alias == name && p.Expression is MongoElementRefExpression { ComplexValue: null } element && element.Path == name);
    }

    private static bool TryStageRootCollection(
        MongoQueryExpression mongoQ, LookupExpression collection, List<MongoProjection> staged, HashSet<string> seenAliases,
        Dictionary<string, LookupExpression> rootCollections)
    {
        mongoQ.PlaceProjectedCollection(collection, ownerPath: "");

        // Selected twice, it is read twice from one array.
        if (rootCollections.ContainsKey(collection.As))
        {
            return true;
        }

        // Another operator's lookup of the navigation is shared, unless its array isn't the whole collection.
        if (!seenAliases.Add(collection.As)
            || mongoQ.GetPendingLookups().Any(l => l.As == collection.As && l.PipelineKind != collection.PipelineKind))
        {
            return false;
        }

        rootCollections.Add(collection.As, collection);
        staged.Add(new MongoProjection(
            collection.As, new MongoElementRefExpression(collection.As, collection.TargetEntityType.ClrType)));
        return true;
    }

    // Registered here, ahead of the shaper, so that a paged Include of the navigation gets an array of its own.
    private static void AddCollections(MongoQueryExpression mongoQ, Dictionary<string, LookupExpression> collections)
    {
        foreach (var collection in collections.Values)
        {
            mongoQ.AddLookup(collection);
            (collection.MergedInto ?? collection).IsProjectedCollection = true;
        }
    }

    // Replaces the one entity of the row that an expression reads with a parameter; Entity is null if there is none, or more than one.
    private sealed class ScopeEntityReplacingVisitor(MongoQueryExpression mongoQ, MongoJoinScope scope, ParameterExpression rootParam)
        : System.Linq.Expressions.ExpressionVisitor
    {
        private bool _isAmbiguous;
        private ParameterExpression? _entity;

        public ParameterExpression? Entity => _isAmbiguous ? null : _entity;
        public IEntityType? EntityType { get; private set; }
        public int ScopeIndex { get; private set; } = -1;

        protected override Expression VisitMember(MemberExpression node)
        {
            if (!NativeJoinScopeTranslator.TryResolveBareScopeLeaf(scope, rootParam, node, out var index))
            {
                return base.VisitMember(node);
            }

            _isAmbiguous |= _entity is not null && index != ScopeIndex;
            ScopeIndex = index;
            EntityType = index == 0 ? mongoQ.CollectionExpression.EntityType : scope.Levels[index - 1].InnerEntityType;
            return _entity ??= Expression.Parameter(node.Type);
        }
    }

    /// <summary>
    /// A bare <c>Select</c> body that is a whole complex value of a document of the row, an owned object of a joined entity
    /// (<c>Select(o =&gt; o.Customer.Address)</c>) or the collection of an entity; <see cref="TryBindProjection"/> does the same for one that is a member.
    /// </summary>
    internal static bool TryBindStructuralValueProjection(MongoQueryExpression mongoQ, LambdaExpression selector, JoinInfo joinInfo)
    {
        if (!TryGetEligibleScope(mongoQ, selector, joinInfo, out var scope))
        {
            return false;
        }

        var rootCollections = new Dictionary<string, LookupExpression>();
        if (TryTranslateComplexValue(mongoQ, selector.Parameters[0], selector.Body, out var complexValue))
        {
            mongoQ.Select.AddProjection(new MongoProjection(NativeProjectionBinder.SyntheticBareProjectionAlias, complexValue));
            FlagStructuralValues(mongoQ, readsWithinDocument: false);
        }
        else if (TryResolvePart(mongoQ, scope, selector.Parameters[0], selector.Body, out var part))
        {
            var staged = new List<MongoProjection>();
            if (!TryStagePart(mongoQ, scope, part, staged, new HashSet<string>(StringComparer.OrdinalIgnoreCase), rootCollections))
            {
                return false;
            }

            staged.ForEach(mongoQ.Select.AddProjection);
            FlagStructuralValues(mongoQ, readsWithinDocument: true);
        }
        else
        {
            return false;
        }

        ConfirmEntireChain(mongoQ, scope);
        AddCollections(mongoQ, rootCollections);
        return true;
    }

    /// <summary>The value below the conversion to <c>Nullable&lt;T&gt;</c> that EF adds to a struct that can be missing.</summary>
    internal static Expression UnwrapLifting(Expression value)
        => value is UnaryExpression { NodeType: ExpressionType.Convert } lifting
           && Nullable.GetUnderlyingType(lifting.Type) == lifting.Operand.Type
            ? lifting.Operand
            : value;

    private static bool TryTranslateComplexValue(
        MongoQueryExpression mongoQ, ParameterExpression rootParam, Expression value, [NotNullWhen(true)] out MongoElementRefExpression? result)
        => NativeJoinScopeTranslator.TryTranslateComplexValue(mongoQ, rootParam, UnwrapLifting(value), out result);

    // The operators that can follow are decided by these flags, as for a projection of the root's own values (NativeProjectionBinder.Commit).
    private static void FlagStructuralValues(MongoQueryExpression mongoQ, bool readsWithinDocument)
    {
        if (mongoQ.Select.Projection.Any(p => p.Expression is MongoElementRefExpression { ComplexValue: not null }))
        {
            mongoQ.Select.HasComplexValueProjectionLeaf = true;
        }

        if (readsWithinDocument)
        {
            mongoQ.Select.HasArrayProjectionLeaf = true;
        }
    }

    /// <summary>
    /// Stages a value over any documents of a row, read by the shaper under <paramref name="alias"/>, or the reads of one that the shaper computes.
    /// <see langword="false"/> if it can't be translated; what is in the lists is then not to be used.
    /// </summary>
    internal static bool TryStageRowValue(
        MongoQueryExpression mongoQ, MongoJoinScope scope, ParameterExpression rootParam, string alias, Expression leafBody,
        List<MongoProjection> staged, HashSet<string> seenAliases,
        List<(string MemberName, IReadOnlyDictionary<Expression, string> Reads)> clientMembers)
        => leafBody is not (NewExpression or MemberInitExpression)
           && TryTranslateJoinedValue(mongoQ, rootParam, leafBody, out var value)
            ? TryStageTranslatedValue(mongoQ, scope, rootParam, alias, leafBody, value, staged, seenAliases, clientMembers)
            : TryStageClientMember(mongoQ, scope, rootParam, alias, leafBody, staged, seenAliases, clientMembers, allowRowIndependent: true);

    private static bool TryStageTranslatedValue(
        MongoQueryExpression mongoQ, MongoJoinScope scope, ParameterExpression rootParam, string alias, Expression leafBody, MongoExpression value,
        List<MongoProjection> staged, HashSet<string> seenAliases,
        List<(string MemberName, IReadOnlyDictionary<Expression, string> Reads)> clientMembers)
    {
        // A non-nullable Length/IndexOf over a possibly-null (or unmatched left-outer) string is rendered null-safely, so the server answers null where EF throws
        // "Nullable object must have a value."; flag it (MongoProjection.ThrowsOnNull) so the read side throws rather than reading 0. An operator that may absorb
        // the null ($max/$min, Sign) declines. The flag's only source, as in NativeProjectionBinder.TryTranslateLeaf.
        var read = MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(NativeSlotPopulator.UnwrapBoxingToObjectType(leafBody), value);
        if (read == NonNullableValueRead.Decline)
        {
            return false;
        }

        // A ternary/coalesce over constructions is read back whole by alias through the type's class map, which may name elements differently (`Id` vs `_id`).
        if (NativeProjectionBinder.IsMisreadWholeValueLeaf(value))
        {
            return TryStageClientMember(mongoQ, scope, rootParam, alias, leafBody, staged, seenAliases, clientMembers);
        }

        if (!seenAliases.Add(alias))
        {
            return false;
        }

        staged.Add(CreateValueProjection(scope, alias, leafBody, value, throwsOnNull: read == NonNullableValueRead.ThrowOnNull));
        return true;
    }

    /// <summary>
    /// Stages the row reads of a conditional or construction that the shaper evaluates (<c>o.Customer == null ? null : new Dto { Id = o.Customer.Id }</c>),
    /// each under an alias of its own. A conditional's condition is one read. <see langword="false"/> if another node reads the row, or one can't be translated.
    /// </summary>
    private static bool TryStageClientMember(
        MongoQueryExpression mongoQ, MongoJoinScope scope, ParameterExpression rootParam, string memberName, Expression member,
        List<MongoProjection> staged, HashSet<string> seenAliases,
        List<(string MemberName, IReadOnlyDictionary<Expression, string> Reads)> clientMembers, bool allowRowIndependent = false)
    {
        if (member is not (ConditionalExpression or NewExpression or MemberInitExpression)
            && !(allowRowIndependent && NativeProjectionBinder.IsRowIndependentLeaf(member, rootParam)))
        {
            return false;
        }

        var reads = new Dictionary<Expression, string>(ReferenceEqualityComparer.Instance);
        var projections = new List<MongoProjection>();
        if (!TryCollect(member))
        {
            return false;
        }

        staged.AddRange(projections);
        clientMembers.Add((memberName, reads));
        return true;

        bool TryCollect(Expression node)
            => node switch
            {
                _ when NativeProjectionBinder.IsRowIndependentLeaf(node, rootParam) => true,
                ConditionalExpression conditional
                    => TryRead(conditional.Test) && TryCollect(conditional.IfTrue) && TryCollect(conditional.IfFalse),
                MemberInitExpression memberInit
                    => TryCollect(memberInit.NewExpression)
                       && memberInit.Bindings.All(b => b is MemberAssignment assignment && TryCollect(assignment.Expression)),
                NewExpression construction => construction.Arguments.All(TryCollect),
                _ => TryRead(node)
            };

        bool TryRead(Expression node)
        {
            if (!TryTranslateJoinedValue(mongoQ, rootParam, node, out var value))
            {
                return false;
            }

            var read = MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(node.Type, value);
            if (read == NonNullableValueRead.Decline || NativeProjectionBinder.IsMisreadWholeValueLeaf(value))
            {
                return false;
            }

            var n = 0;
            while (!seenAliases.Add(NativeProjectionBinder.ClientConditionalReadAliasPrefix + n))
            {
                n++;
            }

            var alias = NativeProjectionBinder.ClientConditionalReadAliasPrefix + n;
            projections.Add(CreateValueProjection(scope, alias, node, value, throwsOnNull: read == NonNullableValueRead.ThrowOnNull));
            reads.Add(node, alias);
            return true;
        }
    }

    /// <summary>
    /// The projection of a value leaf over a join scope. A non-nullable value read from the document of an optional reference is projected as null when
    /// that document isn't there, and flagged to throw on it (<see cref="MongoProjection.ThrowsWhenUnmatched"/>): there is no value to return, and
    /// <c>default(T)</c> would look like one. A document that is there but lacks the element is a different case, still read as before (D-F10).
    /// </summary>
    /// <remarks>
    /// A leaf flagged <paramref name="throwsOnNull"/> already throws, and a leaf that can be null (<c>(int?)o.Customer!.Rank</c>, or boxed) reads null.
    /// </remarks>
    internal static MongoProjection CreateValueProjection(
        MongoJoinScope scope, string alias, Expression leafBody, MongoExpression value, bool throwsOnNull = false)
    {
        var rendered = throwsOnNull || !leafBody.Type.IsValueType || Nullable.GetUnderlyingType(leafBody.Type) is not null
            ? value
            : NullWhenUnmatched(scope, value, presentPrefix: null);

        return ReferenceEquals(rendered, value)
            ? new MongoProjection(alias, value, ThrowsOnNull: throwsOnNull)
            : new MongoProjection(alias, value, RenderedAs: rendered, ThrowsWhenUnmatched: true);
    }

    // Rewrites the positions a value is selected from (a bare field, a conditional's branches, the fallback of `??`). Most operators over a field
    // already answer null for a missing operand, so under one (underOperator) only Math.Sign/Min/Max are rewritten, which answer a value.
    // presentPrefix: the level an enclosing null check has proven present.
    private static MongoExpression NullWhenUnmatched(
        MongoJoinScope scope, MongoExpression value, string? presentPrefix, bool underOperator = false)
    {
        switch (value)
        {
            case MongoMathExpression math when !MongoGroupElementTranslator.IsNullPropagatingMathFunction(math.Function):
                return LevelsRead(scope, math).Where(l => l.InnerPrefix != presentPrefix).Aggregate(value, NullWithoutKey);

            case MongoMathExpression math:
                var operands = math.Operands.Select(o => NullWhenUnmatched(scope, o, presentPrefix, underOperator: true)).ToList();
                return operands.SequenceEqual(math.Operands, ReferenceEqualityComparer.Instance)
                    ? value
                    : new MongoMathExpression(math.Function, operands, math.Type);

            case MongoBinaryExpression { IsArithmetic: true } arithmetic:
                var leftOperand = NullWhenUnmatched(scope, arithmetic.Left, presentPrefix, underOperator: true);
                var rightOperand = NullWhenUnmatched(scope, arithmetic.Right, presentPrefix, underOperator: true);
                return ReferenceEquals(leftOperand, arithmetic.Left) && ReferenceEquals(rightOperand, arithmetic.Right)
                    ? value
                    : new MongoBinaryExpression(arithmetic.Operator, leftOperand, rightOperand);

            case MongoConvertExpression convert:
                var converted = NullWhenUnmatched(scope, convert.Operand, presentPrefix, underOperator: true);
                return ReferenceEquals(converted, convert.Operand) ? value : new MongoConvertExpression(converted, convert.Type);

            case MongoConditionalExpression conditional:
                var check = conditional.Test as MongoLookupNullCheckExpression;
                var ifTrue = NullWhenUnmatched(
                    scope, conditional.IfTrue, check is { IsNotNull: true } ? check.LookupAlias : presentPrefix, underOperator);
                var ifFalse = NullWhenUnmatched(
                    scope, conditional.IfFalse, check is { IsNotNull: false } ? check.LookupAlias : presentPrefix, underOperator);
                return ReferenceEquals(ifTrue, conditional.IfTrue) && ReferenceEquals(ifFalse, conditional.IfFalse)
                    ? value
                    : new MongoConditionalExpression(conditional.Test, ifTrue, ifFalse);

            case MongoCoalesceExpression coalesce:
                var right = NullWhenUnmatched(scope, coalesce.Right, presentPrefix, underOperator);
                return ReferenceEquals(right, coalesce.Right) ? value : new MongoCoalesceExpression(coalesce.Left, right);

            case MongoFieldExpression field
                when !underOperator && LevelsRead(scope, field).SingleOrDefault() is { } level && level.InnerPrefix != presentPrefix:
                // A stored null reads false for a bool (MongoAggregationExpressionRenderer.DriverReadsNullAsDefault), so it must not look unmatched.
                return NullWithoutKey(
                    MongoAggregationExpressionRenderer.DriverReadsNullAsDefault(field.Type) && StoredSerialization.HasDefaultKeySerialization(field.Property)
                        ? new MongoCoalesceExpression(field, new MongoConstantExpression(false, forSerialization: null))
                        : field,
                    level);

            default:
                return value;
        }

        // The key, not the document: a $lookup nested in a document that isn't there creates it, without a key.
        static MongoExpression NullWithoutKey(MongoExpression value, MongoJoinScopeLevel level)
            => new MongoConditionalExpression(
                new MongoElementNullCheckExpression(level.InnerPrefix + "._id", isNotNull: true),
                value,
                new MongoConstantExpression(null, forSerialization: null));
    }

    // The optional levels a computed value always reads. Not those under a conditional or `??`, which may not read theirs.
    private static IEnumerable<MongoJoinScopeLevel> LevelsRead(MongoJoinScope scope, MongoExpression value)
        => value switch
        {
            MongoFieldExpression field => scope.Levels
                .Where(l => l.IsLeftOuter && field.ElementName.StartsWith(l.InnerPrefix + ".", StringComparison.Ordinal)).Take(1),
            MongoMathExpression math => math.Operands.SelectMany(o => LevelsRead(scope, o)).Distinct(),
            MongoBinaryExpression { IsArithmetic: true } arithmetic
                => LevelsRead(scope, arithmetic.Left).Union(LevelsRead(scope, arithmetic.Right)),
            MongoConvertExpression convert => LevelsRead(scope, convert.Operand),
            MongoDatePartExpression datePart => LevelsRead(scope, datePart.Operand),
            _ => []
        };

    /// <summary>The shared gate of the <c>Select</c>-over-join-scope binders: a join scope backed by a native <c>$lookup</c>, nothing projected yet, and a selector over the single transparent-identifier parameter.</summary>
    private static bool TryGetEligibleScope(
        MongoQueryExpression mongoQ, LambdaExpression selector, JoinInfo joinInfo,
        [NotNullWhen(true)] out MongoJoinScope? scope)
    {
        scope = mongoQ.Select.JoinScope;
        return scope is not null
               && joinInfo.Lookup is not null
               && mongoQ.Select.Projection.Count == 0
               && selector.Parameters.Count == 1;
    }

    /// <summary>Stages one level's whole Inner document under <see cref="MongoJoinScopeLevel.InnerPrefix"/>, deduplicated per level; <see langword="false"/> only when the alias is staged by something other than this level's Inner reference.</summary>
    private static bool TryStageInnerLevel(
        MongoJoinScopeLevel level, List<MongoProjection> staged, HashSet<string> seenAliases)
    {
        // Claim the alias explicitly (usually already seeded from mongoQ.Projection) so the ordinary-leaf arm doesn't depend solely on seeding to reject a user member named "_lookup_<Nav>".
        seenAliases.Add(level.InnerPrefix);

        // Per-level dedup (a duplicate $project field would crash pipeline construction): the existing entry must really be this level's Inner reference; otherwise decline.
        var existingIndex = staged.FindIndex(p => p.Alias == level.InnerPrefix);
        if (existingIndex < 0)
        {
            staged.Add(new MongoProjection(
                level.InnerPrefix,
                new MongoElementRefExpression(level.InnerPrefix, level.InnerEntityType.ClrType)));
            return true;
        }

        return staged[existingIndex].Expression is MongoElementRefExpression existingRef
               && existingRef.Path == level.InnerPrefix;
    }

    /// <summary>Whether every member of a construction is a bare whole-entity Inner leaf of some level (index &gt;= 1, no Include), yielding those levels in member order.</summary>
    private static bool TryResolveEntityWrapperLevels(
        MongoJoinScope scope, ParameterExpression rootParam, IReadOnlyList<(string MemberName, Expression Value)> members,
        [NotNullWhen(true)] out List<MongoJoinScopeLevel>? levels)
    {
        levels = [];
        foreach (var (_, value) in members)
        {
            if (!MongoTransparentScopeResolver.TryResolveScopeDepth(
                    value, rootParam, MongoTransparentScopeResolver.TransparentIdentifierHops,
                    sourceCount: scope.Levels.Count, out var index)
                || index == 0)
            {
                levels = null;
                return false;
            }

            levels.Add(scope.Levels[index - 1]);
        }

        return true;
    }

    /// <summary>
    /// Removes the Includes around <paramref name="body"/>, and adds the level of each reference that they or a <c>ThenInclude</c> below them load to
    /// <paramref name="levels"/>. A collection or an embedded (owned) object needs nothing beyond the document that it is in, but a reference of the
    /// owned object does.
    /// </summary>
    private static bool TryUnwrapIncludes(
        MongoQueryExpression mongoQ, MongoJoinScope scope, ParameterExpression rootParam, Expression body, List<MongoJoinScopeLevel> levels,
        out Expression entity)
    {
        var resolved = true;
        entity = body;
        while (entity is IncludeExpression include)
        {
            if (include.Navigation is not { IsCollection: true })
            {
                resolved &= TryUnwrapIncludes(mongoQ, scope, rootParam, include.NavigationExpression, levels, out var target);
                if (include.Navigation is not INavigation navigation || !navigation.IsEmbedded())
                {
                    if (TryResolveReferenceIncludeLevel(mongoQ, scope, rootParam, include, target, out var level))
                    {
                        levels.Add(level);
                    }
                    else
                    {
                        resolved = false;
                    }
                }
            }

            entity = include.EntityExpression;
        }

        return resolved;
    }

    /// <summary>
    /// Resolves the target of a reference <see cref="IncludeExpression"/> to the level whose <c>$lookup</c> backs it
    /// (nav-expansion sets <see cref="IncludeExpression.NavigationExpression"/> to the join's <c>ti.Inner</c>). Admitted only for a non-embedded
    /// reference whose <paramref name="target"/> is exactly a whole-entity Inner leaf of a level joined on that navigation.
    /// </summary>
    private static bool TryResolveReferenceIncludeLevel(
        MongoQueryExpression mongoQ, MongoJoinScope scope, ParameterExpression rootParam, IncludeExpression include, Expression target,
        [NotNullWhen(true)] out MongoJoinScopeLevel? level)
    {
        level = null;
        if (include.Navigation is not INavigation { IsCollection: false } navigation
            || navigation.IsEmbedded()
            || !MongoTransparentScopeResolver.TryResolveScopeDepth(
                target, rootParam, MongoTransparentScopeResolver.TransparentIdentifierHops,
                sourceCount: scope.Levels.Count, out var targetScopeIndex)
            || targetScopeIndex == 0
            || mongoQ.Joins[targetScopeIndex - 1].Navigation != navigation)
        {
            return false;
        }

        level = scope.Levels[targetScopeIndex - 1];
        return true;
    }

    /// <summary>Populates the <c>$project</c> slot for a bare <c>Select</c> body that is a ternary null-checking a join scope's Inner side (<c>ti.Inner != null ? ti.Inner.City : null</c>), at any chain depth; <see cref="TryBindProjection"/> only handles wrapped bodies.</summary>
    internal static bool TryBindConditionalProjection(
        MongoQueryExpression mongoQ, LambdaExpression selector, JoinInfo joinInfo)
    {
        if (!TryGetEligibleScope(mongoQ, selector, joinInfo, out var scope)
            || selector.Body is not ConditionalExpression conditional)
        {
            return false;
        }

        MongoExpression? leaf;
        var throwsOnNull = false;
        if (TryTranslateScopeNullCheckConditional(mongoQ, scope, selector.Parameters[0], conditional, out var nullCheckConditional))
        {
            leaf = nullCheckConditional;
        }
        else if (TryTranslateJoinedValue(mongoQ, selector.Parameters[0], conditional, out leaf))
        {
            var read = MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(conditional.Type, leaf);
            if (read == NonNullableValueRead.Decline)
            {
                return false;
            }

            throwsOnNull = read == NonNullableValueRead.ThrowOnNull;
        }
        else
        {
            return false;
        }

        if (NativeProjectionBinder.IsMisreadWholeValueLeaf(leaf))
        {
            var staged = new List<MongoProjection>();
            var clientMembers = new List<(string MemberName, IReadOnlyDictionary<Expression, string> Reads)>();
            if (!TryStageClientMember(
                    mongoQ, scope, selector.Parameters[0], NativeProjectionBinder.SyntheticBareProjectionAlias, conditional, staged,
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase), clientMembers))
            {
                return false;
            }

            staged.ForEach(mongoQ.Select.AddProjection);
            mongoQ.Select.AddJoinedClientMember(clientMembers[0].MemberName, clientMembers[0].Reads);
            ConfirmEntireChain(mongoQ, scope);
            return true;
        }

        mongoQ.Select.AddProjection(
            CreateValueProjection(scope, NativeProjectionBinder.SyntheticBareProjectionAlias, conditional, leaf, throwsOnNull));
        ConfirmEntireChain(mongoQ, scope);
        return true;
    }

    /// <summary>
    /// Translates a projected value over any documents of a joined row (<c>o.Label + o.Customer.Region.Name</c>). Not a construction: its members
    /// have to be fields for the shaper to read them. A member that isn't stored as its type's default BSON is only translated on its own; the shaper
    /// reads it through its property (<see cref="MongoAggregationExpressionRenderer.ReadsJoinScopeBareScalarThroughProperty"/>).
    /// </summary>
    internal static bool TryTranslateJoinedValue(
        MongoQueryExpression mongoQ, ParameterExpression rootParam, Expression body, [NotNullWhen(true)] out MongoExpression? value)
    {
        value = null;

        // `DateTime.Today` beside the columns of a join or SelectMany reads no row, only the server's clock.
        if (RuntimeClock.IsClockDate(body))
        {
            var translator = new MongoExpressionTranslator(mongoQ.CollectionExpression.EntityType);
            return (translator.TryTranslateClockOffset(body, out value) || translator.TryTranslateValue(body, out value))
                   && MongoAggregationExpressionRenderer.CanRender(value);
        }

        if (!NativeJoinScopeTranslator.TryRewriteJoined(mongoQ, rootParam, body, out var joined))
        {
            return false;
        }

        if (joined.TryTranslateValue(out value))
        {
            return value is not MongoDocumentConstructionExpression && MongoAggregationExpressionRenderer.CanRender(value);
        }

        if (!joined.Translator.TryTranslateField(joined.Body, out var field)
            || StoredSerialization.HasDefaultKeySerialization(field.Property)
            || field.Property.ClrType.UnwrapNullableType() != body.Type.UnwrapNullableType())
        {
            return false;
        }

        value = new MongoFieldExpression(field.Property, field.ElementName);
        return true;
    }

    /// <summary>
    /// The entity below the Includes of its owned types, which are part of its document. One that itself includes from another collection stays:
    /// that needs a join of its own.
    /// </summary>
    internal static Expression RemoveEmbeddedIncludes(Expression body)
    {
        while (body is IncludeExpression { Navigation: INavigation navigation } include
               && navigation.IsEmbedded()
               && !MongoQueryableMethodTranslatingExpressionVisitor.HasNonEmbeddedThenInclude(include.NavigationExpression))
        {
            body = include.EntityExpression;
        }

        return body;
    }

    /// <summary>
    /// Stages the whole document of a chain's joined level (<c>Select(o =&gt; o.Customer.Region)</c>), as <see cref="TryBindProjection"/> does for one that is
    /// a member of a construction.
    /// </summary>
    internal static bool TryBindJoinedEntityProjection(
        MongoQueryExpression mongoQ, LambdaExpression selector, JoinInfo joinInfo, [NotNullWhen(true)] out MongoJoinScopeLevel? level)
    {
        level = null;
        if (!TryGetEligibleScope(mongoQ, selector, joinInfo, out var scope))
        {
            return false;
        }

        if (!NativeJoinScopeTranslator.TryResolveBareScopeLeaf(
                scope, selector.Parameters[0], RemoveEmbeddedIncludes(selector.Body), out var index) || index == 0)
        {
            return false;
        }

        level = scope.Levels[index - 1];
        mongoQ.Select.AddProjection(new MongoProjection(
            level.InnerPrefix, new MongoElementRefExpression(level.InnerPrefix, level.InnerEntityType.ClrType)));
        ConfirmEntireChain(mongoQ, scope);
        return true;
    }

    /// <summary>Populates the <c>$project</c> slot for a bare <c>Select</c> body that IS a join scope null check (<c>ti =&gt; ti.Inner == null</c>), at any chain depth, as a <c>bool</c> leaf under the synthetic <c>_v</c> alias; gated by <see cref="TryTranslateScopeNullCheck"/>.</summary>
    internal static bool TryBindNullCheckProjection(
        MongoQueryExpression mongoQ, LambdaExpression selector, JoinInfo joinInfo)
    {
        if (!TryGetEligibleScope(mongoQ, selector, joinInfo, out var scope)
            || !TryTranslateScopeNullCheck(mongoQ, scope, selector.Parameters[0], selector.Body, out var nullCheck))
        {
            return false;
        }

        mongoQ.Select.AddProjection(new MongoProjection(NativeProjectionBinder.SyntheticBareProjectionAlias, nullCheck));
        ConfirmEntireChain(mongoQ, scope);
        return true;
    }

    /// <summary>
    /// Translates a ternary null-checking ONE join scope level's Inner side into a <see cref="MongoConditionalExpression"/> over a
    /// <see cref="MongoLookupNullCheckExpression"/>. Shared by the bare-body arm and the wrapped-leaf arm of <see cref="TryBindProjection"/> (EF Core's
    /// <c>Condition_on_entity_with_include</c> shape). Pure, so either caller can decline afterwards.
    /// </summary>
    private static bool TryTranslateScopeNullCheckConditional(
        MongoQueryExpression mongoQ, MongoJoinScope scope, ParameterExpression rootParam, ConditionalExpression conditional,
        [NotNullWhen(true)] out MongoConditionalExpression? leaf)
    {
        leaf = null;

        if (!TryTranslateScopeNullCheck(mongoQ, scope, rootParam, conditional.Test, out var nullCheck)
            || !TryTranslateConditionalBranch(scope, rootParam, conditional.IfTrue, out var ifTrue)
            || !TryTranslateConditionalBranch(scope, rootParam, conditional.IfFalse, out var ifFalse))
        {
            return false;
        }

        MongoExpressionTranslator.StoreCharsAlike(ref ifTrue, ref ifFalse);

        leaf = new MongoConditionalExpression(nullCheck, ifTrue, ifFalse);
        return true;
    }

    /// <summary>
    /// Translates <c>rootParam.«hop chain» == null</c> / <c>!= null</c> naming ONE join scope level's Inner side into a
    /// <see cref="MongoLookupNullCheckExpression"/>, admitted only where the check is not degenerate. The single gate for every join-scope null check
    /// read as a value (ternary test, bare Select body, wrapped member, and <c>NativeSlotPopulator</c>'s <c>Where</c> conjunct). Pure.
    /// </summary>
    internal static bool TryTranslateScopeNullCheck(
        MongoQueryExpression mongoQ, MongoJoinScope scope, ParameterExpression rootParam, Expression test,
        [NotNullWhen(true)] out MongoLookupNullCheckExpression? nullCheck)
    {
        nullCheck = null;

        if (!NativeJoinScopeTranslator.TryMatchScopeNullCheck(scope, rootParam, test, out var scopeIndex, out var isNotNull))
        {
            return false;
        }

        // scopeIndex is 1-based over Levels (0 is the root, never returned); mongoQ.Joins is 0-based.
        var checkedJoin = mongoQ.Joins[scopeIndex - 1];
        var level = scope.Levels[scopeIndex - 1];

        // The left-outer requirement is a conservative decline, not a correctness guard: on an inner Join the $unwind already dropped unmatched rows, so the
        // check is constant and rendering it would still be right. Checked per level since a chain can mix Join/LeftJoin. The ForceUnwind half is the real
        // guard: MongoLookupNullCheckExpression's $ifNull tests the inner prefix as a single (possibly missing) sub-document, which holds only after the
        // lookup is unwound (an empty array is not null). Not restricted to reference navigations: every JoinInfo.Lookup is ForceUnwind.
        if (!level.IsLeftOuter || checkedJoin.Lookup is not { ForceUnwind: true })
        {
            return false;
        }

        nullCheck = new MongoLookupNullCheckExpression(level.InnerPrefix, isNotNull, level.InnerEntityType.FindPrimaryKey() is not null);
        return true;
    }

    /// <summary>
    /// Translates one branch of <see cref="TryBindConditionalProjection"/>'s ternary: a scope-rooted value via <see cref="NativeJoinScopeTranslator.TryTranslateSingleScope"/>,
    /// or a bare literal (which resolves no scope). Also used by <see cref="NativeTranslation.NativeSlotPopulator"/>'s conditional sort-key arm.
    /// </summary>
    /// <remarks>
    /// Unlike <c>MongoExpressionTranslator.TranslateConditionalBranch</c>, a boxed typed-null branch
    /// (<c>(T?)null</c>) is not special-cased; it declines.
    /// </remarks>
    internal static bool TryTranslateConditionalBranch(
        MongoJoinScope scope, ParameterExpression rootParam, Expression branch,
        [NotNullWhen(true)] out MongoExpression? result)
    {
        if (branch is ConstantExpression constant)
        {
            result = new MongoConstantExpression(constant.Value, forSerialization: null);
            return true;
        }

        return NativeJoinScopeTranslator.TryTranslateSingleScope(scope, rootParam, branch, valueMode: true, out result);
    }

    /// <summary>
    /// Registers every level's <c>$lookup</c> and confirms every level's candidate join, once each, regardless of which levels a leaf named. Each join
    /// recorded a candidate at <c>TranslateJoinCore</c> time, so each needs a confirmation or <see cref="MongoSelectDefinition.HasUnconfirmedCandidateJoin"/>
    /// trips; at depth 1 nothing else registers the <c>$lookup</c>. Also called by <see cref="NativeCardinalityBinder.TryBindAggregate"/> for a Select-less
    /// scalar aggregate over a join scope.
    /// </summary>
    internal static void ConfirmEntireChain(MongoQueryExpression mongoQ, MongoJoinScope scope)
    {
        // Callers reach here only after TryAdmitSingleEligibleNativeJoinScope; fail loudly if a future caller skips it.
        Debug.Assert(
            scope.Levels.Count == mongoQ.Joins.Count,
            "ConfirmEntireChain requires one MongoJoinScopeLevel per join on mongoQ.Joins.");

        for (var i = 0; i < scope.Levels.Count; i++)
        {
            if (mongoQ.Joins[i].Lookup is { } levelLookup)
            {
                mongoQ.AddLookup(levelLookup);
            }

            mongoQ.Select.MarkReferenceIncludeConfirmed();
        }

        mongoQ.Select.MarkJoinLookupConfirmed();
    }
}
