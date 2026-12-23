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
using System.Linq;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Metadata;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// The joins that navigation expansion put under an included collection, one for each reference of the element that a filter reads or a
/// ThenInclude loads. Resolves <c>ti.Outer</c> and <c>ti.Inner</c> chains to the element or to one of the references, and builds the
/// <c>$lookup</c> and <c>$unwind</c> of a reference.
/// </summary>
/// <remarks>
/// A chain is resolved from the shape of the source it ranges over, never by the type or the name of a member: a self-reference joins two
/// entities of one type.
/// </remarks>
internal sealed class NativeIncludeScopes(IEntityType elementType)
{
    private readonly Dictionary<MethodCallExpression, JoinedReference?> _references = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(string? Parent, INavigation Navigation), string> _aliases = [];

    /// <summary>What a predicate's or key selector's body reads the element through, once <see cref="Rewrite"/> has resolved it.</summary>
    public ParameterExpression Element { get; } = Expression.Parameter(elementType.ClrType, "element");

    public IEntityType ElementType { get; } = elementType;

    /// <summary>A reference joined to the element, or to another reference.</summary>
    internal sealed class JoinedReference(LookupExpression lookup, bool isOptional, JoinedReference? parent)
    {
        /// <summary>What a rewritten body reads the referenced entity through.</summary>
        public ParameterExpression Parameter { get; } = Expression.Parameter(lookup.TargetEntityType.ClrType, lookup.As);

        /// <summary>The join as a <c>$lookup</c>, whose alias is at the root of the element's document.</summary>
        public LookupExpression Lookup { get; } = lookup;

        /// <summary>The reference this one is read from, or <see langword="null"/> if that is the element.</summary>
        public JoinedReference? Parent { get; } = parent;

        /// <summary>Whether something reads the referenced document, so the join has to run ahead of it.</summary>
        public bool IsRead { get; private set; }

        public void MarkRead()
        {
            IsRead = true;
            Parent?.MarkRead();
        }

        /// <summary>The <c>$unwind</c>, which keeps an element that references nothing only for an optional navigation, as the join does.</summary>
        public BsonDocument ToUnwindStageDocument() => Lookup.ToUnwindStageDocument(preserveNullAndEmptyArrays: isOptional);
    }

    /// <summary>
    /// The body of <paramref name="lambda"/>, which ranges over <paramref name="source"/>, with the element read through <see cref="Element"/>
    /// and each reference through its <see cref="JoinedReference.Parameter"/>, or <see langword="null"/> if it reads anything else of the row.
    /// </summary>
    public Expression? Rewrite(LambdaExpression lambda, Expression source, out IReadOnlyList<JoinedReference> references)
    {
        var visitor = new ScopeRewriter(lambda.Parameters[0], GetScope(source), Element);
        var body = visitor.Visit(lambda.Body);
        references = visitor.References;
        return visitor.IsUnresolved ? null : body;
    }

    /// <summary>
    /// The reference that <paramref name="join"/> joins, or <see langword="null"/> if its keys are not those of a navigation with one
    /// foreign key property.
    /// </summary>
    public JoinedReference? GetReference(MethodCallExpression join)
    {
        if (!_references.TryGetValue(join, out var reference))
        {
            _references.Add(join, reference = CreateReference(join));
        }

        return reference;
    }

    private JoinedReference? CreateReference(MethodCallExpression join)
    {
        var innerScopes = FindRoot(join.Arguments[1]) is { } targetType ? new NativeIncludeScopes(targetType) : null;
        if (innerScopes is null
            || Rewrite(join.Arguments[2].UnwrapLambdaFromQuote(), join.Arguments[0], out var references) is not { } outerKey
            || references.Count > 1
            || innerScopes.Rewrite(join.Arguments[3].UnwrapLambdaFromQuote(), join.Arguments[1], out var innerReferences) is not { } innerKey
            || innerReferences.Count > 0)
        {
            return null;
        }

        var parent = references.SingleOrDefault();
        var outerType = parent?.Lookup.TargetEntityType ?? ElementType;
        if (!StructuralPath.TryResolveSelectorLeaf(
                Expression.Lambda(outerKey, parent?.Parameter ?? Element), outerType, out var outerProperty, out var outerPath)
            || !StructuralPath.TryResolveSelectorLeaf(
                Expression.Lambda(innerKey, innerScopes.Element), innerScopes.ElementType, out var innerProperty, out _)
            || outerProperty.DeclaringType is not IEntityType declaringType)
        {
            return null;
        }

        // An owned type is found from the property, and any other type is the one read, which can inherit the property.
        var readType = declaringType.IsOwned() ? declaringType : outerType;
        var navigations = readType.GetNavigations().Where(n => IsJoinOf(n, innerScopes.ElementType, outerProperty, innerProperty)).ToList();
        if (navigations is not [var navigation])
        {
            return null;
        }

        var lookup = new LookupExpression(navigation)
        {
            LocalField = parent is null ? outerPath : $"{parent.Lookup.As}.{outerPath}",
            As = GetAlias(parent, navigation, isOnElement: parent is null && readType == ElementType),
            // Where the reference holds the foreign key, one that references nothing is not the reference of an element without a key.
            ExcludesNullLocalKey = !navigation.IsOnDependent
        };

        return new JoinedReference(lookup, isOptional: join.Method.Name == "LeftJoin", parent);
    }

    private static bool IsJoinOf(INavigation navigation, IEntityType targetType, IProperty outerProperty, IProperty innerProperty)
    {
        if (navigation.IsCollection || navigation.IsEmbedded() || navigation.TargetEntityType != targetType)
        {
            return false;
        }

        var (outer, inner) = navigation.IsOnDependent
            ? (navigation.ForeignKey.Properties, navigation.ForeignKey.PrincipalKey.Properties)
            : (navigation.ForeignKey.PrincipalKey.Properties, navigation.ForeignKey.Properties);

        return outer.Count == 1 && outer[0] == outerProperty && inner[0] == innerProperty;
    }

    // A reference of the element has the alias a ThenInclude of it is read from. Any other is also at the root of the document, because
    // a $lookup into a reference that is missing would create it, but under an alias no navigation of the element has.
    private string GetAlias(JoinedReference? parent, INavigation navigation, bool isOnElement)
    {
        if (isOnElement)
        {
            return LookupExpression.GetLookupAlias(navigation);
        }

        var key = (parent?.Lookup.As, navigation);
        if (!_aliases.TryGetValue(key, out var alias))
        {
            var reserved = ElementType.GetNavigations().Select(LookupExpression.GetLookupAlias).Concat(_aliases.Values).ToHashSet();
            var candidate = parent is null
                ? $"{LookupExpression.LookupAliasPrefix}{navigation.DeclaringEntityType.ShortName()}_{navigation.Name}"
                : $"{parent.Lookup.As}_{navigation.Name}";

            alias = candidate;
            for (var suffix = 1; reserved.Contains(alias); suffix++)
            {
                alias = $"{candidate}_{suffix}";
            }

            _aliases.Add(key, alias);
        }

        return alias;
    }

    private static IEntityType? FindRoot(Expression source)
    {
        while (source is MethodCallExpression call)
        {
            source = call.Arguments[0];
        }

        return (source as EntityQueryRootExpression)?.EntityType;
    }

    // What one row of a source is made of.
    private abstract record Scope;

    private sealed record ElementScope : Scope;

    private sealed record ReferenceScope(JoinedReference Reference) : Scope;

    private sealed record JoinScope(Scope? Outer, Scope? Inner) : Scope;

    private Scope? GetScope(Expression source)
        => source switch
        {
            EntityQueryRootExpression => new ElementScope(),
            MethodCallExpression { Method.Name: "Join" or "LeftJoin" } join when join.Type.GetGenericArguments()[0].IsTransparentIdentifierType()
                => new JoinScope(GetScope(join.Arguments[0]), GetInnerScope(join)),
            MethodCallExpression { Method.Name: "Join" or "LeftJoin" } => null,
            MethodCallExpression { Method.Name: "Select" } select => GetSelectedScope(
                select.Arguments[1].UnwrapLambdaFromQuote(), GetScope(select.Arguments[0])),
            MethodCallExpression call => GetScope(call.Arguments[0]),
            _ => null
        };

    // The referenced type's query filter can have joins of its own, and then the inner side is a pair like the outer one. What those joins
    // read stays inside the reference's $lookup, so only the referenced entity can be read from here.
    private Scope? GetInnerScope(MethodCallExpression join)
    {
        return GetReference(join) is { } reference
            ? Within(new NativeIncludeScopes(reference.Lookup.TargetEntityType).GetScope(join.Arguments[1]), reference)
            : null;

        static Scope? Within(Scope? scope, JoinedReference reference)
            => scope switch
            {
                ElementScope => new ReferenceScope(reference),
                JoinScope inner => new JoinScope(Within(inner.Outer, reference), Within(inner.Inner, reference)),
                _ => null
            };
    }

    // `ti => ti.Outer`, perhaps under the element's includes.
    private static Scope? GetSelectedScope(LambdaExpression selector, Scope? rowScope)
        => Resolve(selector.Body.UnwrapIncludes(), selector.Parameters[0], rowScope);

    private static Scope? Resolve(Expression node, ParameterExpression row, Scope? rowScope)
        => node == row
            ? rowScope
            : node is MemberExpression { Member.Name: var name and ("Outer" or "Inner"), Expression: { } source }
              && source.Type.IsTransparentIdentifierType()
              && Resolve(source, row, rowScope) is JoinScope join
                ? name == "Outer" ? join.Outer : join.Inner
                : null;

    private sealed class ScopeRewriter(ParameterExpression row, Scope? rowScope, ParameterExpression element) : ExpressionVisitor
    {
        public List<JoinedReference> References { get; } = [];

        public bool IsUnresolved { get; private set; }

        protected override Expression VisitMember(MemberExpression node)
            => TryReplace(node) ?? base.VisitMember(node);

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (node != row)
            {
                return node;
            }

            if (TryReplace(node) is { } replaced)
            {
                return replaced;
            }

            // The row itself, or a side of it that isn't a navigation.
            IsUnresolved = true;
            return node;
        }

        private Expression? TryReplace(Expression node)
        {
            switch (Resolve(node, row, rowScope))
            {
                case ElementScope when node.Type.IsAssignableFrom(element.Type):
                    return element;

                case ReferenceScope { Reference: var reference }:
                    if (!References.Contains(reference))
                    {
                        References.Add(reference);
                    }

                    return reference.Parameter;

                default:
                    return null;
            }
        }
    }
}
