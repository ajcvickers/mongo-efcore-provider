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

/// <summary>
/// Captures the final query expression for the driver-LINQ fallback while following the transformation's shape so the
/// shaper can be adjusted; early-terminates unsupported operations.
/// </summary>
internal sealed partial class MongoQueryableMethodTranslatingExpressionVisitor : QueryableMethodTranslatingExpressionVisitor
{
    private readonly MongoProjectionBindingExpressionVisitor _projectionBindingExpressionVisitor = new();
    private Expression? _finalExpression;

    // The selectors of each Select whose rows another operator reads, rather than returns as they are.
    private readonly HashSet<LambdaExpression> _selectorsReadByAnOperator = [];

    /// <summary>
    /// Create a <see cref="MongoQueryableMethodTranslatingExpressionVisitor"/>.
    /// </summary>
    /// <param name="dependencies">The <see cref="QueryableMethodTranslatingExpressionVisitorDependencies"/> this visitor depends upon.</param>
    /// <param name="queryCompilationContext">The <see cref="QueryCompilationContext"/> this visitor should use to correctly translate the expressions.</param>
    public MongoQueryableMethodTranslatingExpressionVisitor(
        QueryableMethodTranslatingExpressionVisitorDependencies dependencies,
        QueryCompilationContext queryCompilationContext)
        : base(dependencies, queryCompilationContext, subquery: false)
    {
    }

    public override Expression? Visit(Expression? expression)
    {
        var result = base.Visit(expression);

        if (result == QueryCompilationContext.NotTranslatedExpression)
        {
            var originalExpression = ((MongoQueryCompilationContext)QueryCompilationContext).OriginalExpression;
            throw new InvalidOperationException(
                TranslationErrorDetails is null
                    ? CoreStrings.TranslationFailed(originalExpression?.Print())
                    : CoreStrings.TranslationFailedWithDetails(originalExpression?.Print(), TranslationErrorDetails));
        }

        return result;
    }

    private static readonly Type[] AllowedQueryableExtensions =
        [typeof(Queryable), typeof(MongoQueryableExtensions), typeof(Driver.Linq.MongoQueryable)];

#if EF8 || EF9
    // EF8/EF9 nav-expansion lowers both a user GroupJoin+SelectMany(DefaultIfEmpty) and EF's optional-reference-navigation
    // onto this internal shim (no BCL Queryable.LeftJoin before .NET 10). Nothing survives to tell the two origins apart,
    // so it is admitted unconditionally by MethodInfo identity, as EF10 admits Queryable.LeftJoin.
    internal static readonly MethodInfo Ef8Ef9LeftJoinMethod =
        typeof(Microsoft.EntityFrameworkCore.Internal.QueryableExtensions)
            .GetTypeInfo().GetDeclaredMethods("LeftJoin").Single(mi => mi.GetParameters().Length == 5);
#endif

    /// <summary>
    /// Whether <paramref name="method"/> is EF8/EF9's internal <c>LeftJoin</c> shim. Always <see langword="false"/> on EF10.
    /// </summary>
    internal static bool IsEf8Ef9LeftJoinShim(MethodInfo method)
#if EF8 || EF9
        => (method.IsGenericMethod ? method.GetGenericMethodDefinition() : method) == Ef8Ef9LeftJoinMethod;
#else
        => false;
#endif

    private static readonly HashSet<string> OrderingMethodNames =
    [
        nameof(Queryable.OrderBy), nameof(Queryable.OrderByDescending),
        nameof(Queryable.ThenBy), nameof(Queryable.ThenByDescending)
    ];

    /// <summary>
    /// Drops a <c>ThenBy</c>/<c>ThenByDescending</c> whose key matches an earlier key in the same chain (see
    /// <see cref="KeySelectorsMatch"/>); the driver would render both into one <c>$sort</c> and MongoDB rejects the
    /// duplicate field (EF-253 / CSHARP-5690). Orderings with an explicit <see cref="IComparer{T}"/> are left alone.
    /// </summary>
    internal static Expression ElideRedundantOrderings(Expression expression)
    {
        if (expression is not MethodCallExpression { Arguments.Count: > 0 } methodCall
            || !AllowedQueryableExtensions.Contains(methodCall.Method.DeclaringType))
        {
            return expression;
        }

        if (!OrderingMethodNames.Contains(methodCall.Method.Name))
        {
            var visitedSource = ElideRedundantOrderings(methodCall.Arguments[0]);
            if (ReferenceEquals(visitedSource, methodCall.Arguments[0]))
            {
                return methodCall;
            }

            var updatedArgs = methodCall.Arguments.ToArray();
            updatedArgs[0] = visitedSource;
            return methodCall.Update(methodCall.Object, updatedArgs);
        }

        // Collect the contiguous ordering chain outer-to-inner, then reverse it to replay chronologically.
        var chain = new List<MethodCallExpression>();
        var node = methodCall;
        while (AllowedQueryableExtensions.Contains(node.Method.DeclaringType) && OrderingMethodNames.Contains(node.Method.Name))
        {
            chain.Add(node);
            if (node.Arguments[0] is not MethodCallExpression next)
            {
                break;
            }

            node = next;
        }

        chain.Reverse();

        Expression current = ElideRedundantOrderings(chain[0].Arguments[0]);
        var seenKeys = new List<LambdaExpression>();
        foreach (var call in chain)
        {
            // OrderBy/OrderByDescending start a new ordering even mid-chain, superseding what came before.
            if (call.Method.Name is nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending))
            {
                seenKeys.Clear();
            }

            var keySelector = call.Arguments.Count == 2 ? call.Arguments[1].UnwrapLambdaFromQuote() : null;
            var isDuplicate = keySelector is not null && seenKeys.Any(seen => KeySelectorsMatch(seen, keySelector));

            if (keySelector is not null)
            {
                seenKeys.Add(keySelector);
            }

            if (isDuplicate)
            {
                continue;
            }

            if (ReferenceEquals(current, call.Arguments[0]))
            {
                current = call;
                continue;
            }

            var newArgs = call.Arguments.ToArray();
            newArgs[0] = current;
            current = call.Update(call.Object, newArgs);
        }

        return current;
    }

    /// <summary>
    /// Whether both key selectors are a direct single-hop access to the same member (<c>x =&gt; x.CustomerId</c>). Only
    /// those collide in the driver's <c>$sort</c>; computed keys get their own projected field and must not be elided.
    /// </summary>
    internal static bool KeySelectorsMatch(LambdaExpression a, LambdaExpression b)
    {
        if (a.Parameters.Count != 1 || b.Parameters.Count != 1)
        {
            return false;
        }

        var membersA = a.Parameters[0].MatchMemberAccess<MemberInfo>(a.Body);
        var membersB = b.Parameters[0].MatchMemberAccess<MemberInfo>(b.Body);

        return membersA is [var memberA] && membersB is [var memberB] && memberA == memberB;
    }

    /// <summary>
    /// Visit the <see cref="MethodCallExpression"/> to capture the cardinality and final expression
    /// when found on a <see cref="Queryable"/> method.
    /// </summary>
    /// <param name="methodCallExpression">The <see cref="MethodCallExpression"/> to visit.</param>
    /// <returns>A <see cref="ShapedQueryExpression"/> if this method was on a <see cref="Queryable"/>,
    /// otherwise <see cref="QueryCompilationContext.NotTranslatedExpression"/>.</returns>
    protected override Expression VisitMethodCall(MethodCallExpression methodCallExpression)
    {
        _finalExpression ??= ElideRedundantOrderings(methodCallExpression);

        var method = methodCallExpression.Method;
        if (!IsProjectedValueFreeOperator(method.IsGenericMethod ? method.GetGenericMethodDefinition() : method))
        {
            foreach (var argument in methodCallExpression.Arguments)
            {
                if (argument is MethodCallExpression { Method.Name: nameof(Queryable.Select), Arguments: [_, var projection] } select
                    && select.Method.DeclaringType == typeof(Queryable))
                {
                    _selectorsReadByAnOperator.Add(projection.UnwrapLambdaFromQuote());
                }
            }
        }
#if !EF8
        // ExecuteDelete/ExecuteUpdate markers live on EntityFrameworkQueryableExtensions; the base dispatches them.
        if (method.DeclaringType == typeof(EntityFrameworkQueryableExtensions))
            return base.VisitMethodCall(methodCallExpression);
#endif
        if (!AllowedQueryableExtensions.Contains(method.DeclaringType) && !IsEf8Ef9LeftJoinShim(method))
            return QueryCompilationContext.NotTranslatedExpression;

        var source = Visit(methodCallExpression.Arguments[0]);
        if (source is ShapedQueryExpression shapedQueryExpression)
        {
            var methodDefinition = method.IsGenericMethod ? method.GetGenericMethodDefinition() : method;
            // A set operation's second source has the same element type, which holds a complex value only if it is a
            // complex-value projection too, so checking the first source covers both.
            ThrowIfComplexValueOperand(shapedQueryExpression, methodDefinition);

            var sourceHasCaseMappingLeaf =
                ((MongoQueryExpression)shapedQueryExpression.QueryExpression).Select.HasClientCaseMappingProjectionLeaf;
            var sourceHasClientEvaluatedLeaf =
                ((MongoQueryExpression)shapedQueryExpression.QueryExpression).Select.HasClientEvaluatedProjectionLeaf;
            var sourceHasClientConditionalLeaf =
                ((MongoQueryExpression)shapedQueryExpression.QueryExpression).Select.HasClientConditionalProjectionLeaf;
            var sourceIsEvaluatedOnClient =
                ((MongoQueryExpression)shapedQueryExpression.QueryExpression).Select.EvaluatesProjectionOnClient;
            var sourceHasComplexValueLeaf =
                ((MongoQueryExpression)shapedQueryExpression.QueryExpression).Select.HasComplexValueProjectionLeaf;
            switch (method.Name)
            {
                // Operations that need tweaks
                case nameof(Queryable.Select) when methodDefinition == QueryableMethods.Select:
                case nameof(Queryable.OfType) when methodDefinition == QueryableMethods.OfType:
                case nameof(Queryable.Distinct) when methodDefinition == QueryableMethods.Distinct:
                case nameof(Queryable.Union) when methodDefinition == QueryableMethods.Union:
                case nameof(Queryable.Concat) when methodDefinition == QueryableMethods.Concat:

                // Operations that only require reshaping
                case nameof(Queryable.Any) when methodDefinition == QueryableMethods.AnyWithoutPredicate:
                case nameof(Queryable.All) when methodDefinition == QueryableMethods.All:
                case nameof(Queryable.Cast) when methodDefinition == QueryableMethods.Cast:
                case nameof(Queryable.Count) when methodDefinition == QueryableMethods.CountWithoutPredicate:
                case nameof(Queryable.LongCount) when methodDefinition == QueryableMethods.LongCountWithoutPredicate:
                case nameof(Queryable.Average) when QueryableMethods.IsAverageWithSelector(methodDefinition)
                                                    || QueryableMethods.IsAverageWithoutSelector(methodDefinition):
                case nameof(Queryable.Sum) when QueryableMethods.IsSumWithSelector(methodDefinition)
                                                || QueryableMethods.IsSumWithoutSelector(methodDefinition):
                case nameof(Queryable.Min) when methodDefinition == QueryableMethods.MinWithoutSelector
                                                || methodDefinition == QueryableMethods.MinWithSelector:
                case nameof(Queryable.Max) when methodDefinition == QueryableMethods.MaxWithoutSelector
                                                || methodDefinition == QueryableMethods.MaxWithSelector:

                // Join operations - delegate to base class which calls our Translate* overrides
                case nameof(Queryable.Join) when methodDefinition == QueryableMethods.Join:
                case nameof(Queryable.GroupJoin) when methodDefinition == QueryableMethods.GroupJoin:
#if !EF8 && !EF9
                case nameof(Queryable.LeftJoin) when methodDefinition == QueryableMethods.LeftJoin:
#else
                // See Ef8Ef9LeftJoinMethod.
                case "LeftJoin" when methodDefinition == Ef8Ef9LeftJoinMethod:
#endif
                case nameof(Queryable.DefaultIfEmpty) when methodDefinition == QueryableMethods.DefaultIfEmptyWithArgument
                                                           || methodDefinition == QueryableMethods.DefaultIfEmptyWithoutArgument:

                // Operations not supported, but we want to bubble through for better error messages
#if !EF8 && !EF9
                case nameof(Queryable.RightJoin) when methodDefinition == QueryableMethods.RightJoin:
#endif
                case nameof(Queryable.GroupBy) when methodDefinition == QueryableMethods.GroupByWithKeySelector
                                                    || methodDefinition == QueryableMethods.GroupByWithKeyElementSelector:
                case nameof(Queryable.Contains) when methodDefinition == QueryableMethods.Contains:
                case nameof(Queryable.Except) when methodDefinition == QueryableMethods.Except:
                case nameof(Queryable.Intersect) when methodDefinition == QueryableMethods.Intersect:
                case nameof(Queryable.SelectMany) when methodDefinition == QueryableMethods.SelectManyWithCollectionSelector:
                    {
                        if (base.VisitMethodCall(methodCallExpression) is not ShapedQueryExpression visitedShapedQueryExpression)
                        {
                            return QueryCompilationContext.NotTranslatedExpression;
                        }

                        shapedQueryExpression = visitedShapedQueryExpression;
                        break;
                    }
            }

            // The native projection holds the raw receiver of a client-reapplied ToLower/ToUpper, so value-reading operators
            // would see the wrong value. Marked after the switch because base.VisitMethodCall builds a new query expression.
            // Distinct and Contains over such a projection are finished by the client (MongoClientOperators); nothing after a client Distinct can run on
            // the server, as the rows it would see are not yet distinct.
            var translatedSelect = ((MongoQueryExpression)shapedQueryExpression.QueryExpression).Select;
            var finishedByClient = sourceHasCaseMappingLeaf
                                   && (methodDefinition == QueryableMethods.Distinct
                                       || methodDefinition == QueryableMethods.Contains && translatedSelect.ClientContains != null);
            // A projected whole complex value is its STORED subdocument/array (element order, unmapped elements), not the
            // CLR value, so an operator that reads projected values (Distinct, a set op, a later Where/OrderBy/Select)
            // would compare or read the wrong thing (HasComplexValueProjectionLeaf).
            if ((sourceHasCaseMappingLeaf && !finishedByClient || sourceHasComplexValueLeaf || sourceIsEvaluatedOnClient) && !IsProjectedValueFreeOperator(methodDefinition)
                || translatedSelect.ClientDistinct && !finishedByClient)
            {
                translatedSelect.MarkNotNativelyRepresentable();
            }

            // A client-evaluated leaf is never projected, so value-reading operators would read a missing field. Distinct is
            // exempt (the leaf is constant per execution); set ops are exempt because their own gate declines the flag. A
            // client-evaluated ternary is NOT exempt from Distinct: its value differs between rows.
            if (sourceHasClientEvaluatedLeaf
                && !IsProjectedValueFreeOperator(methodDefinition)
                && (methodDefinition != QueryableMethods.Distinct || sourceHasClientConditionalLeaf)
                && !IsSetOperation(methodDefinition))
            {
                ((MongoQueryExpression)shapedQueryExpression.QueryExpression).Select.MarkNotNativelyRepresentable();
            }

            // Operates on the already-visited source; never re-traverse.
            NativeSlotPopulator.PopulateNativeSlots(shapedQueryExpression, methodDefinition, methodCallExpression);

            if (sourceHasCaseMappingLeaf && methodDefinition == QueryableMethods.Distinct
                && ((MongoQueryExpression)shapedQueryExpression.QueryExpression).Select is { Route: not NativeRoute.Fallback } distinctSelect)
            {
                distinctSelect.ClientDistinct = true;
            }

            var newCardinality = GetResultCardinality(method);
            if (newCardinality != shapedQueryExpression.ResultCardinality)
                shapedQueryExpression = shapedQueryExpression.UpdateResultCardinality(newCardinality);

            // Null-coalesce a pushed-down bare collection-navigation Count body (ProjectionAliasTier.Synthetic). Must be
            // here, not in the projection binder: _finalExpression is re-captured after every translated call.
            var capturingQueryExpression = (MongoQueryExpression)shapedQueryExpression.QueryExpression;
            capturingQueryExpression.CapturedExpression =
                NativeProjectionBinder.NullCoalesceSyntheticBareCountBody(
                    _finalExpression, capturingQueryExpression.Select);
            return shapedQueryExpression;
        }

        return QueryCompilationContext.NotTranslatedExpression;
    }

    /// <summary>
    /// Operators that never read projected values, so they stay native over a client-reapplied case-mapping projection.
    /// </summary>
    private static bool IsProjectedValueFreeOperator(MethodInfo methodDefinition)
        => methodDefinition == QueryableMethods.Take
           || methodDefinition == QueryableMethods.Skip
           || methodDefinition == QueryableMethods.FirstWithoutPredicate
           || methodDefinition == QueryableMethods.FirstOrDefaultWithoutPredicate
           || methodDefinition == QueryableMethods.SingleWithoutPredicate
           || methodDefinition == QueryableMethods.SingleOrDefaultWithoutPredicate
           || methodDefinition == QueryableMethods.LastWithoutPredicate
           || methodDefinition == QueryableMethods.LastOrDefaultWithoutPredicate
           || methodDefinition == QueryableMethods.CountWithoutPredicate
           || methodDefinition == QueryableMethods.LongCountWithoutPredicate
           || methodDefinition == QueryableMethods.AnyWithoutPredicate;

    /// <summary>
    /// Refuses, in every query provider, a value-reading operator (<c>Distinct</c>, a set operation, <c>GroupBy</c>, a later
    /// <c>Select</c>, ...) over a source whose shaper reads a whole complex value (<see cref="MongoSelectDefinition.HasComplexValueShaperLeaf"/>).
    /// No path answers it correctly: natively the operator would dedupe/combine the STORED subdocuments, and
    /// the driver-LINQ push-down can't read a complex value back (<c>ComplexTypeSerializer</c> can't deserialize; the
    /// shaper would see a missing element and read null/empty for an optional property or a collection). Paging and
    /// predicate-less cardinality/count terminals don't read the values (<see cref="IsProjectedValueFreeOperator"/>).
    /// </summary>
    private static void ThrowIfComplexValueOperand(ShapedQueryExpression source, MethodInfo methodDefinition)
    {
        if (((MongoQueryExpression)source.QueryExpression).Select.HasComplexValueShaperLeaf
            && !IsProjectedValueFreeOperator(methodDefinition))
        {
            throw ComplexValueOperandRefusal(methodDefinition.Name);
        }
    }

    /// <summary>
    /// Refuses (in every mode) a projection holding a conditional whose BOTH branches read a whole complex value
    /// (<c>e.Flag ? e.Home : e.Work</c>, <c>a is Dog ? ((Dog)a).Kennel : a.Base</c>): the staged test and the two complex
    /// reads collide, so the plain form fails with a deserialization error and the TPH form silently returns the same
    /// branch for every row. A single complex branch against null, a coalesce, and conditionals over leaves are unaffected.
    /// </summary>
    private static void ThrowIfConditionalBetweenWholeComplexValues(ShapedQueryExpression source, LambdaExpression selector)
    {
        // Only an entity-shaped source (a join or grouping source has a different shaper type and is not substituted), and only
        // when the selector holds a conditional at all.
        if (source.QueryExpression is not MongoQueryExpression mongoQuery
            || source.ShaperExpression.Type != selector.Parameters[0].Type
            || !ConditionalFinder.Finds(selector.Body))
        {
            return;
        }

        var body = ReplacingExpressionVisitor.Replace(selector.Parameters[0], source.ShaperExpression, selector.Body);
        var model = mongoQuery.CollectionExpression.EntityType.Model;
        if (ConditionalBetweenComplexValuesFinder.Finds(body, model))
        {
            throw new NotSupportedException(ComplexTypeRefusals.ConditionalBetweenWholeValues());
        }
    }

    private sealed class ConditionalFinder : System.Linq.Expressions.ExpressionVisitor
    {
        private bool _found;

        internal static bool Finds(Expression body)
        {
            var finder = new ConditionalFinder();
            finder.Visit(body);
            return finder._found;
        }

        protected override Expression VisitConditional(ConditionalExpression node)
        {
            _found = true;
            return node;
        }
    }

    private sealed class ConditionalBetweenComplexValuesFinder(IModel model) : System.Linq.Expressions.ExpressionVisitor
    {
        private bool _found;

        internal static bool Finds(Expression body, IModel model)
        {
            var finder = new ConditionalBetweenComplexValuesFinder(model);
            finder.Visit(body);
            return finder._found;
        }

        // EF's shaper nodes cannot be walked (their children throw); a conditional never hides inside one.
        [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
            => node is ShapedQueryExpression or GroupByShaperExpression or StructuralTypeShaperExpression ? node : base.Visit(node);

        protected override Expression VisitConditional(ConditionalExpression node)
        {
            if (IsWholeComplexValue(node.IfTrue) && IsWholeComplexValue(node.IfFalse))
            {
                _found = true;
                return node;
            }

            return base.VisitConditional(node);
        }

        // A member read typed as the complex property it names, off the entity shaper or a hop chain, or off a DOWNCAST of it
        // (`((Dog)a).Kennel`: a property declared on a derived type, which the shaper's own base type does not have).
        private bool IsWholeComplexValue(Expression branch)
        {
            branch = branch.RemoveConvert();
            return MongoProjectionBindingExpressionVisitor.ResolveComplexValueProperty(branch) != null
                   || branch is MemberExpression { Expression: { } owner } member
                   && model.FindEntityType(owner.Type)?.FindComplexProperty(member.Member.Name) is { } complexProperty
                   && complexProperty.ClrType == member.Type;
        }
    }

    // The single complex-value-operand message, shared by every refusal site.
    private static NotSupportedException ComplexValueOperandRefusal(string operatorName)
        => new(ComplexTypeRefusals.WholeValueOperand(operatorName));

    /// <summary>
    /// Refuses (in every mode) a GroupBy whose source projection or key selector reads a whole complex value
    /// (<c>GroupBy(c =&gt; c.Address)</c>, an anonymous key holding one, a projected complex value upstream). A complex
    /// LEAF key (<c>GroupBy(c =&gt; c.Address.City)</c>) is a scalar and is unaffected. Selectors are checked with the
    /// source shaper substituted for their parameter, through the same predicate the projection binder uses
    /// (<see cref="MongoProjectionBindingExpressionVisitor.ResolveComplexValueProperty"/>).
    /// </summary>
    /// <remarks>
    /// <c>Select(c =&gt; c.Address).GroupBy(a =&gt; a.City)</c> is NOT caught here: EF rewrites it to a leaf key over the
    /// ENTITY (<c>GroupBy(c =&gt; c.Address.City)</c>) with no element selector, erasing the complex value before
    /// translation; its outcome equals its scalar analogue's (pinned). The element-selector branch is live only for a
    /// join-scope grouping (EF passes <c>ti =&gt; ti.Outer</c>/<c>ti.Inner</c> as the element; measured 25 of 4477
    /// GroupBy translations over the GroupBy and ComplexType suites); a user element selector reading a complex value
    /// (<c>GroupBy(c =&gt; c.Rank, c =&gt; c.Address)</c>) is dropped by EF when unread, else folded into the post-group
    /// Select, which the two-argument overload below checks. EF never passed a result selector in that measurement
    /// (<c>GroupBy(key, resultSelector)</c> fails in EF before reaching the provider); that branch is defence in depth.
    /// </remarks>
    private static void ThrowIfGroupByOverComplexValue(
        ShapedQueryExpression source, LambdaExpression keySelector, LambdaExpression? elementSelector, LambdaExpression? resultSelector)
    {
        if (((MongoQueryExpression)source.QueryExpression).Select.HasComplexValueShaperLeaf
            || ReadsWholeComplexValue(source, keySelector)
            || elementSelector != null && ReadsWholeComplexValue(source, elementSelector)
            || resultSelector != null && WholeComplexValueReadFinder.Finds(resultSelector.Body))
        {
            throw ComplexValueOperandRefusal(nameof(Queryable.GroupBy));
        }

        static bool ReadsWholeComplexValue(ShapedQueryExpression source, LambdaExpression selector)
            => WholeComplexValueReadFinder.Finds(
                ReplacingExpressionVisitor.Replace(selector.Parameters[0], source.ShaperExpression, selector.Body));
    }

    // The post-group Select variant: the selector's parameter is the grouping; a whole complex value of an element is read
    // inside a nested element lambda (`g.Select(x => x.Address)`) or off an element (`g.First().Address`), so look for a
    // complex-typed member access over any entity-typed receiver in the body.
    private static void ThrowIfGroupByOverComplexValue(ShapedQueryExpression source, LambdaExpression selector)
    {
        if (ComplexMemberOfEntityFinder.Finds(selector.Body, source.QueryExpression is MongoQueryExpression mq ? mq.CollectionExpression.EntityType : null))
        {
            throw ComplexValueOperandRefusal(nameof(Queryable.GroupBy));
        }
    }

    // A member/EF.Property access whose receiver is typed as an entity type of the model (or a hop chain to one) and that
    // names one of its complex properties typed as the access itself: a whole complex value read.
    private sealed class ComplexMemberOfEntityFinder(IEntityType rootEntityType) : System.Linq.Expressions.ExpressionVisitor
    {
        private bool _found;

        internal static bool Finds(Expression body, IEntityType? rootEntityType)
        {
            if (rootEntityType == null)
            {
                return false;
            }

            var finder = new ComplexMemberOfEntityFinder(rootEntityType);
            finder.Visit(body);
            return finder._found;
        }

        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
        {
            if (_found || node is null)
            {
                return node;
            }

            if (node.TryGetMemberOrEFProperty(out var receiver, out var name) && ResolveType(receiver) is { } owner)
            {
                if (owner.FindComplexProperty(name) is { } complexProperty && complexProperty.ClrType == node.Type)
                {
                    _found = true;
                    return node;
                }

                // A leaf (or hop) over a resolvable receiver (`x.Address.Floor`): the receiver is a hop, not a value read.
                return node;
            }

            return node is ShapedQueryExpression or StructuralTypeShaperExpression or ProjectionBindingExpression
                   || node.NodeType == ExpressionType.Extension && !node.CanReduce
                ? node
                : base.Visit(node);
        }

        // The structural type a receiver denotes: an entity type of the model by CLR type (a lambda parameter over the
        // group's elements), or a complex hop of one.
        private ITypeBase? ResolveType(Expression receiver)
        {
            receiver = receiver.RemoveConvert();
            if (receiver.TryGetMemberOrEFProperty(out var inner, out var name))
            {
                return ResolveType(inner) is { } owner && owner.FindComplexProperty(name) is { IsCollection: false } hop
                    ? hop.ComplexType
                    : null;
            }

            return rootEntityType.Model.FindEntityType(receiver.Type) is { } entityType
                   && (rootEntityType.IsAssignableFrom(entityType) || entityType.IsAssignableFrom(rootEntityType))
                ? entityType
                : null;
        }
    }

    // Finds a member/EF.Property access that reads a whole complex value of an entity shaper (directly or through hops).
    private sealed class WholeComplexValueReadFinder : System.Linq.Expressions.ExpressionVisitor
    {
        private bool _found;

        // A chain of member/EF.Property accesses down to an entity shaper (no other node kind in between).
        private static bool IsHopChain(Expression expression)
        {
            var current = expression.RemoveConvert();
            while (current.TryGetMemberOrEFProperty(out var inner, out _))
            {
                current = inner.RemoveConvert();
            }

            return current is StructuralTypeShaperExpression;
        }

        internal static bool Finds(Expression expression)
        {
            var finder = new WholeComplexValueReadFinder();
            finder.Visit(expression);
            return finder._found;
        }

        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
        {
            if (_found || node is null)
            {
                return node;
            }

            if (node is MemberExpression or MethodCallExpression
                && MongoProjectionBindingExpressionVisitor.ResolveComplexValueProperty(node) != null)
            {
                _found = true;
                return node;
            }

            // A member/EF.Property access over a hop chain (`c.Address.City`) reads a leaf: its receiver `c.Address` is a
            // hop, not a whole-value read, so don't visit it (the receiver can only hold a complex read as a hop).
            if (node.TryGetMemberOrEFProperty(out var receiver, out _) && IsHopChain(receiver))
            {
                return node;
            }

            // Shapers and nested queries are leaves here (walking a ShapedQueryExpression throws).
            return node is StructuralTypeShaperExpression or ShapedQueryExpression or ProjectionBindingExpression
                ? node
                : node.NodeType == ExpressionType.Extension && !node.CanReduce && node is not IncludeExpression
                    ? node
                    : base.Visit(node);
        }
    }

    private static bool IsSetOperation(MethodInfo methodDefinition)
        => methodDefinition == QueryableMethods.Union
           || methodDefinition == QueryableMethods.Concat
           || methodDefinition == QueryableMethods.Intersect
           || methodDefinition == QueryableMethods.Except;

    protected override ShapedQueryExpression TranslateSelect(ShapedQueryExpression source, LambdaExpression selector)
    {
        // Every arm below returns its shaper through here, so the complex-value refusal flag is set from ONE predicate
        // whichever arm built the shaper (generic fold, positional-ctor, join scope, GroupBy, SelectMany, ...).
        // A post-group Select reading a whole complex value of the group's elements (`g.Select(x => x.Address)`,
        // `g.First().Address`): refused like a complex grouping key.
        if (source.ShaperExpression is GroupByShaperExpression)
        {
            ThrowIfGroupByOverComplexValue(source, selector);
        }

        ThrowIfConditionalBetweenWholeComplexValues(source, selector);

        var translated = TranslateSelectCore(source, selector);
        RecordComplexValueShaperLeaf(translated);
        return translated;
    }

    /// <summary>
    /// Sets <see cref="MongoSelectDefinition.HasComplexValueShaperLeaf"/> when the projection reads a whole complex value:
    /// the shaper holds a <see cref="ComplexValueProjectionExpression"/> at any depth, or the native projection staged one
    /// (<see cref="MongoSelectDefinition.HasComplexValueProjectionLeaf"/>). The second input is a seam, not reachable today
    /// (every arm that stages a complex value also binds the node: positional ctors decline one); kept so a future arm that
    /// stages one without the node is still refused. The single source for <see cref="ThrowIfComplexValueOperand"/>.
    /// </summary>
    private static void RecordComplexValueShaperLeaf(ShapedQueryExpression translated)
    {
        var select = ((MongoQueryExpression)translated.QueryExpression).Select;
        if (select.HasComplexValueProjectionLeaf || ComplexValueProjectionExpression.IsContainedIn(translated.ShaperExpression))
        {
            select.HasComplexValueShaperLeaf = true;
        }
    }

    private ShapedQueryExpression TranslateSelectCore(ShapedQueryExpression source, LambdaExpression selector)
    {
        // The selector the native projection binder sees: Tuple.Create(..) normalized to a construction. Equal to `selector`
        // unless that rewrite applies and native admits it (see the native projection branch below).
        var nativeSelector = selector;
        // Handle .Select(p => p) no-op/pass-thru
        if (selector.Body == selector.Parameters[0])
        {
            return source;
        }

        // A whole entity cast to another reference type (`x => (object)x`, which EF adds for `FindAsync(Type, ...)`): the query reads the entity,
        // and the cast is applied to each row. Not when an operator reads the cast entities (Distinct, a set operation): EF adds no Include for owned
        // types and auto-included navigations there, so the entities would come back without them, and saving one would overwrite the stored data.
        if (!_selectorsReadByAnOperator.Contains(selector)
            && selector.Body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs, Method: null } cast
            && !cast.Type.IsValueType
            && IsWholeEntityLeaf(cast.Operand, selector.Parameters[0]))
        {
            var entity = TranslateSelectCore(source, Expression.Lambda(cast.Operand, selector.Parameters));
            return entity.UpdateShaperExpression(Expression.MakeUnary(cast.NodeType, entity.ShaperExpression, cast.Type));
        }

        // An identity re-projection over an already-bound construction shaper, appended by nav-expansion after
        // Distinct/Union/Concat/Intersect/Except when the projection holds an entity reference. Substituting the shaper folds
        // member accesses back to the bound nodes; re-running projection binding over them would throw in every mode.
        // Not for a whole-entity leaf (`new { Customer = c, ... }`), which driver-LINQ can't shape under a set op either.
        if (source.ShaperExpression is NewExpression or MemberInitExpression
            && !ContainsBoundEntityShaper(source.ShaperExpression)
            && ExpressionEqualityComparer.Instance.Equals(
                ReplacingExpressionVisitor.Replace(selector.Parameters[0], source.ShaperExpression, selector.Body),
                source.ShaperExpression))
        {
            return source;
        }

        // Join/LeftJoin/GroupJoin TransparentIdentifier selectors pass through; any other projecting Select
        // this method can't lower natively marks the query non-representable.
        var mongoQueryExpression = (MongoQueryExpression)source.QueryExpression;
        mongoQueryExpression.AllowsComputedLeafBesideDocument
            = ((MongoQueryCompilationContext)QueryCompilationContext).QueryProvider != Infrastructure.MongoQueryProvider.DriverLinq
              && !mongoQueryExpression.Select.HasUnsupportedOperator
              && !_selectorsReadByAnOperator.Contains(selector);

        // The join-scope bare-leaf arms below each stage one leaf under the synthetic "_v" alias and read it back whole.
        ShapedQueryExpression BindBareJoinScopeLeaf()
            => source.UpdateShaperExpression(
                TryBindJoinedClientMember(
                    mongoQueryExpression, NativeProjectionBinder.SyntheticBareProjectionAlias, selector.Body, out var clientMember)
                    ? clientMember
                    : BindProjectionByAlias(
                        mongoQueryExpression, NativeProjectionBinder.SyntheticBareProjectionAlias, selector.Body));

        if (source.ShaperExpression is GroupByShaperExpression grouped)
        {
            // Bind the accumulators and finalize Grouping for a supported shape, else mark non-native. Either way the
            // rewritten shaper reads top-level aliases with no entity reference, so driver-LINQ can still push GroupBy down.
            if (!NativeGroupByBinder.TryBindGroupProjection(mongoQueryExpression, selector, out var bareGroupLeafAlias)
                || ReadsWholeKeyWithLocalTime(selector, grouped.KeySelector))
            {
                mongoQueryExpression.Select.MarkNotNativelyRepresentable();
            }

            // Keyed on the binder's answer so the shaper can't disagree with what was bound: a bare result selector is
            // read under the alias the binder returned, otherwise walk the construction member by member.
            // A whole-document leaf (`g.First()`) is read as the plain entity: the lowerer replaces the root with that document.
            var groupShaper = mongoQueryExpression.Select.GroupsToWholeDocument
                ? ((GroupByShaperExpression)source.ShaperExpression).GroupingEnumerable.ShaperExpression
                : bareGroupLeafAlias != null
                ? BindGroupMember(mongoQueryExpression, bareGroupLeafAlias, selector.Body, selector.Parameters[0], grouped.KeySelector)
                : TryBuildGroupResultShaper(mongoQueryExpression, selector, grouped.KeySelector);

            // A shape we cannot rewrite keeps the placeholder GroupByShaperExpression; the gate rejects it under
            // NativeOnly and the driver reports it under Native.
            return groupShaper == null ? source : source.UpdateShaperExpression(groupShaper);
        }

        // Trailing projection of an explicit-result-selector / query-syntax owned SelectMany: bind ti.Outer/ti.Inner into a
        // by-alias shaper, skipping the generic fold. A rejected projection falls through to the guards below.
        if (mongoQueryExpression.Select.UnwindSource != null
            && mongoQueryExpression.Select.Projection.Count == 0
            && NativeSelectManyBinder.TryBindTransparentIdentifierProjection(
                mongoQueryExpression, selector, out var bareSelectManyLeafAlias))
        {
            // Bare body: bound under the alias the binder returned. Wrapped: walk member by member.
            return bareSelectManyLeafAlias != null
                ? BindBareJoinScopeLeaf()
                : source.UpdateShaperExpression(
                    BuildSelectManyResultShaper(mongoQueryExpression, selector.Body, _projectionBindingExpressionVisitor));
        }

        if (TryGetJoinedIncludes(selector, mongoQueryExpression.Joins.Count) is { } joinedIncludes)
        {
            // Declined joins stay unconfirmed, so Route is Fallback in any case (HasUnconfirmedCandidateJoin). The $lookup of an included
            // collection is registered later, when the projection is bound (MongoProjectionBindingExpressionVisitor's IncludeExpression case).
            if (!TryConfirmJoinedIncludes(mongoQueryExpression, joinedIncludes))
            {
                mongoQueryExpression.Select.MarkNotNativelyRepresentable();
            }
        }
        else if (IsSingleLevelCollectionIncludeSelector(selector) && mongoQueryExpression.Select.HasTerminalOperator
                 && !mongoQueryExpression.Select.IsSetOpTerminalOnly)
        {
        // Collection Include after a terminal operator: EF hoists a matching Include on both set-op operands to after the
        // combinator (Union(A, B).Select(x => Include(x))). A set-op-only terminal is exempt because MongoSelectLowerer defers
        // the lookup block until after the set-op stage and TrailingOps; this gate and that emission must move together.
        // Includes over a join are handled above.
            mongoQueryExpression.Select.MarkNotNativelyRepresentable();
        }
        // A bare `x.Outer`/`x.Inner` selector over an eligible single-level join, recorded as an unconfirmed candidate.
        // Confirming here rather than in TranslateJoinCore defers AddLookup until the consuming Select is known; registering
        // eagerly would flip UsesDriverJoinFields and change the driver-LINQ fallback's document shape (see
        // Recording_join_scope_does_not_change_driver_LINQ_fallback_MQL). Depth-1 only; a root leaf over a chain is the next arm.
        else if (IsTransparentIdentifierMemberAccessSelector(selector)
                 && mongoQueryExpression.Select.JoinScope is { Levels.Count: 1 } bareLeafScope
                 && NativeJoinScopeGate.TryAdmitSingleEligibleNativeJoinScope(mongoQueryExpression, out var bareLeafJoin))
        {
            // Without confirmation, a later operator could record a native op that lowers before the $lookup and resolves against
            // the outer entity type (MongoSelectDefinition.HasConfirmedJoinLookup).
            NativeJoinScopeProjectionBinder.ConfirmEntireChain(mongoQueryExpression, bareLeafScope);
            // The Inner spelling is read off the join's _lookup_<Nav> field of a whole document, which the driver-LINQ
            // fallback's pushed-down `_v` projection doesn't provide — see HasBareJoinInnerEntityLeaf.
            var isInnerLeaf = IsInnerLeaf(selector);
            if (isInnerLeaf)
            {
                mongoQueryExpression.Select.MarkBareJoinInnerEntityLeaf();
            }
            // A following Distinct must dedup the selected side only — see TryBindWholeEntityDistinct.
            mongoQueryExpression.Select.MarkBareJoinEntityLeaf(bareLeafJoin.Lookup!, isInnerLeaf);
        }
        // A bare ROOT-entity leaf over a chained join scope (`ti => ti.Outer.Outer`), what nav-expansion leaves after a
        // multi-hop reference-navigation filter, or that entity cast to a derived type, which the shaper does. Root only: a non-root whole-entity leaf needs HasBareJoinInnerEntityLeaf's
        // read-side handling, which exists only at depth 1.
        //
        // Paging in PipelineOps recorded after a join may sit BETWEEN two joins, and confirming would defer it past both
        // $lookups, so decline. Checked before TryAdmitSingleEligibleNativeJoinScope, which may itself defer PipelineOps. Paging
        // already in PostJoinOps lowers after every $lookup, correct only if no row-changing join follows; TranslateJoinCore
        // declines when one does (HasNonCommutingPostJoinOp).
        else if (mongoQueryExpression.Select.JoinScope is { Levels.Count: > 1 } chainedLeafScope
                 && NativeJoinScopeTranslator.TryResolveBareScopeLeaf(
                     chainedLeafScope, selector.Parameters[0], NativeJoinScopeProjectionBinder.RemoveEmbeddedIncludes(selector.Body.RemoveConvert()),
                     out var chainedLeafScopeIndex)
                 && chainedLeafScopeIndex == 0
                 && !mongoQueryExpression.Select.HasPagingDeferredPastAChainJoin
                 && NativeJoinScopeGate.TryAdmitSingleEligibleNativeJoinScope(mongoQueryExpression, out _))
        {
            NativeJoinScopeProjectionBinder.ConfirmEntireChain(mongoQueryExpression, chainedLeafScope);
        }
        // A bare entity of a chain that is not the root (`Select(o => o.Customer.Region)`): projected and read like one that is a member of a
        // construction. At depth 1 the bare-leaf arm above reads it from the whole row.
        else if (mongoQueryExpression.Select.JoinScope is { Levels.Count: > 1 }
                 && (!mongoQueryExpression.Select.HasPagingDeferredPastAChainJoin || mongoQueryExpression.AreAllJoinsRowCountPreserving())
                 && NativeJoinScopeGate.TryAdmitSingleEligibleNativeJoinScope(mongoQueryExpression, out var joinedEntityJoin)
                 && NativeJoinScopeProjectionBinder.TryBindJoinedEntityProjection(
                     mongoQueryExpression, selector, joinedEntityJoin, out var joinedEntityLevel))
        {
            mongoQueryExpression.Select.MarkJoinLookupConfirmed();
            // Also when it has the root's type, the entity is not the row's own document: see HasBareJoinInnerEntityLeaf.
            mongoQueryExpression.Select.MarkBareJoinInnerEntityLeaf();
            mongoQueryExpression.Select.MarkBareJoinEntityLeaf(
                mongoQueryExpression.Joins.Single(j => j.Lookup!.As == joinedEntityLevel.InnerPrefix).Lookup!, isInner: true);
            return source.UpdateShaperExpression(
                BindResultMember(
                    mongoQueryExpression, joinedEntityLevel.InnerPrefix, selector.Body, _projectionBindingExpressionVisitor,
                    ReplacingExpressionVisitor.Replace(selector.Parameters.Single(), source.ShaperExpression, selector.Body)));
        }
        // One of the joined entities, chosen by whether another is there (`Select(ti => ti.Inner ?? ti.Outer)`).
        else if (TryTranslateJoinedEntityChoice(source, mongoQueryExpression, selector) is { } joinedEntityChoice)
        {
            return joinedEntityChoice;
        }
        // A wrapped `new {...}`/MemberInit projection over the same eligible single-level join. TryBindProjection is the
        // whole gate and mutates nothing on decline, so false falls through to the projected-Select branch.
        else if (NativeJoinScopeGate.TryAdmitSingleEligibleNativeJoinScope(mongoQueryExpression, out var wrappedLeafJoin)
                 && NativeJoinScopeProjectionBinder.TryBindProjection(mongoQueryExpression, selector, wrappedLeafJoin))
        {
            // Build the shaper by index, not via the generic fold: ApplyProjection early-returns because a join query's
            // Projection is already non-empty, so members would never resolve and GetProjectionIndex would throw. Same
            // post-confirmation gate as the bare-leaf arm, else a later Take/Skip/First could page un-joined outer rows.
            mongoQueryExpression.Select.MarkJoinLookupConfirmed();

            // Fold the join's shaper into the body first, so a whole-entity leaf (x.Outer/x.Inner) arrives as the
            // join's StructuralTypeShaperExpression and is re-bound by index rather than as a scalar alias read.
            var foldedJoinBody = ReplacingExpressionVisitor.Replace(
                selector.Parameters.Single(), source.ShaperExpression, selector.Body);

            return source.UpdateShaperExpression(
                BuildSelectManyResultShaper(
                    mongoQueryExpression, selector.Body, _projectionBindingExpressionVisitor, foldedJoinBody,
                    allowContainerElements: true));
        }
        // A bare ternary null-checking a join scope's Inner side (`ti => ti.Inner != null ? ti.Inner.City : null`), bound as
        // a single leaf under the synthetic "_v" alias TryBindConditionalProjection staged.
        else if (NativeJoinScopeGate.TryAdmitSingleEligibleNativeJoinScope(mongoQueryExpression, out var conditionalLeafJoin)
                 && NativeJoinScopeProjectionBinder.TryBindConditionalProjection(mongoQueryExpression, selector, conditionalLeafJoin))
        {
            return BindBareJoinScopeLeaf();
        }
        // A bare join scope null check (`ti => ti.Inner == null`) at any chain depth: a bool leaf under "_v", bound like the
        // conditional arm above; an inner join's degenerate check declines inside TryBindNullCheckProjection.
        else if (NativeJoinScopeGate.TryAdmitSingleEligibleNativeJoinScope(mongoQueryExpression, out var nullCheckLeafJoin)
                 && NativeJoinScopeProjectionBinder.TryBindNullCheckProjection(mongoQueryExpression, selector, nullCheckLeafJoin))
        {
            return BindBareJoinScopeLeaf();
        }
        // A whole complex value of a document of the row, or an owned object of a joined entity (`Select(o => o.Customer.Address)`).
        else if (NativeJoinScopeGate.TryAdmitSingleEligibleNativeJoinScope(mongoQueryExpression, out var structuralValueJoin)
                 && NativeJoinScopeProjectionBinder.TryBindStructuralValueProjection(mongoQueryExpression, selector, structuralValueJoin))
        {
            return source.UpdateShaperExpression(
                BindResultMember(
                    mongoQueryExpression, NativeProjectionBinder.SyntheticBareProjectionAlias, selector.Body, _projectionBindingExpressionVisitor,
                    ReplacingExpressionVisitor.Replace(selector.Parameters.Single(), source.ShaperExpression, selector.Body)));
        }
        // A bare scalar/computed body over a join scope (`ti => ti.Inner.City`, what EF's null-check removal leaves of
        // `nav != null ? nav.Member : null`). A chain re-roots the leaf onto the one scope it resolves to, by hop chain and
        // never by CLR type; a leaf spanning scopes declines.
        else if (TryStageBareJoinScopeValue(mongoQueryExpression, selector, out var bareValueLeaf, out var bareValueRead))
        {
            mongoQueryExpression.Select.AddProjection(
                NativeJoinScopeProjectionBinder.CreateValueProjection(
                    mongoQueryExpression.Select.JoinScope!, NativeProjectionBinder.SyntheticBareProjectionAlias, selector.Body,
                    bareValueLeaf, bareValueRead == NonNullableValueRead.ThrowOnNull));
            NativeJoinScopeProjectionBinder.ConfirmEntireChain(mongoQueryExpression, mongoQueryExpression.Select.JoinScope!);

            return BindBareJoinScopeLeaf();
        }
        // A parameter-free body over a join scope (`Select(ti => "Foo")` after Skip/Take), which the bare-value arm can't
        // take. Staged as a `$literal` `_v` projection; confirming keeps the $lookup/$unwind so inner-join-dropped rows stay
        // dropped. Pure checks run before the predicate that may defer ops, so nothing is mutated on a decline.
        else if (mongoQueryExpression.Select.JoinScope is { Levels.Count: 1 } parameterFreeScope
                 && mongoQueryExpression.Select.Projection.Count == 0
                 && !selector.Body.ReferencesParameter(selector.Parameters[0])
                 && TryTranslateParameterFreeJoinProjection(parameterFreeScope, selector.Body, out var parameterFreeLeaf)
                 && NativeJoinScopeGate.TryAdmitSingleEligibleNativeJoinScope(mongoQueryExpression, out _))
        {
            mongoQueryExpression.Select.AddProjection(
                new MongoProjection(NativeProjectionBinder.SyntheticBareProjectionAlias, parameterFreeLeaf));
            NativeJoinScopeProjectionBinder.ConfirmEntireChain(mongoQueryExpression, parameterFreeScope);

            return BindBareJoinScopeLeaf();
        }
        else if (!IsTransparentIdentifierSelector(selector) && !IsSingleLevelCollectionIncludeSelector(selector)
                 && !IsTransparentIdentifierMemberAccessSelector(selector)
                 && !IsUnwoundDocumentSelector(mongoQueryExpression.Select, selector)
                 && !IsOwnedEmbeddedIncludeSelector(selector))
        {
            // Post-terminal guard: a projected Select after a native GroupBy/Distinct/finalized Grouping reaches this branch
            // (the terminal already replaced the shaper), bypassing the guards in NativeSlotPopulator/NativeCardinalityBinder.
            // Appending field refs would reference fields that no longer exist after $group (silent nulls). Mirrors
            // TranslateGroupBy. A set-op-only terminal is exempt (the lowerer emits the $project after the set-op stage);
            // IsSetOpTerminalOnly requires Projection.Count == 0, so a second projection still falls back.
            // A group of whole documents is exempt: its rows are plain entities (GroupsToWholeDocument), so the projection binds against the entity.
            if (mongoQueryExpression.Select.HasTerminalOperator && !mongoQueryExpression.Select.IsSetOpTerminalOnly
                && !mongoQueryExpression.Select.GroupsToWholeDocument)
            {
                mongoQueryExpression.Select.MarkNotNativelyRepresentable();
            }
            // A constructor argument with a change of case: the shaper has to apply that, and can read each argument from the whole document.
            else if (CanEvaluateProjectionOnClient(mongoQueryExpression, selector)
                     && HasBindableCaseMappingArgument(NativeProjectionBinder.NormalizeTupleFactory(selector), source.ShaperExpression))
            {
                mongoQueryExpression.Select.EvaluatesProjectionOnClient = true;
            }
            // Native $project pushdown. Tuple.Create(a, b, ..) is a static call, not a construction: normalize it to
            // `new Tuple<..>(a, b, ..)` for the positional-ctor arm; the original selector is kept for the fallback.
            else if (!NativeProjectionBinder.TryPopulateNativeProjection(
                         mongoQueryExpression, nativeSelector = NativeProjectionBinder.NormalizeTupleFactory(selector)))
            {
                if (CanEvaluateProjectionOnClient(mongoQueryExpression, selector))
                {
                    mongoQueryExpression.Select.EvaluatesProjectionOnClient = true;
                }
                else if (CanEvaluateJoinedProjectionOnClient(mongoQueryExpression, selector)
                         && NativeJoinScopeGate.TryAdmitSingleEligibleNativeJoinScope(mongoQueryExpression, out _))
                {
                    NativeJoinScopeProjectionBinder.ConfirmEntireChain(mongoQueryExpression, mongoQueryExpression.Select.JoinScope!);
                    mongoQueryExpression.Select.EvaluatesProjectionOnClient = true;
                }
                else
                {
                    mongoQueryExpression.Select.MarkNotNativelyRepresentable();
                }
            }
            // A positional-ctor DTO needs the index-based shaper (HasPositionalCtorProjectionShaper), unless it holds a client
            // case mapping the mixed reader can bind per argument (DeclinePositionalCtorCaseMappingForMemberBinding).
            else if (mongoQueryExpression.Select.HasPositionalCtorProjectionShaper
                     && !DeclinePositionalCtorCaseMappingForMemberBinding(mongoQueryExpression, nativeSelector, source.ShaperExpression))
            {
                return source.UpdateShaperExpression(
                    BuildPositionalCtorProjectionShaper(mongoQueryExpression, nativeSelector.Body));
            }
            // A wrapped client-method call over a join scope (`ti => ti.Inner != null ? "..." + ClientMethod(ti.Outer) : ""`)
            // needs the same confirm/register step as the bare pass-through arm, else Route stays Fallback.
            else if (mongoQueryExpression.Select.HasClientWrappedWholeEntityShaper
                     && mongoQueryExpression.Select.JoinScope is { Levels.Count: 1 } clientMethodScope
                     && NativeJoinScopeGate.TryAdmitSingleEligibleNativeJoinScope(mongoQueryExpression, out _))
            {
                NativeJoinScopeProjectionBinder.ConfirmEntireChain(mongoQueryExpression, clientMethodScope);
            }
        }

        // A bare-nav owned/reference SelectMany whose trailing selector is a whole-inner-entity `ti => ti.Inner` bypasses both
        // the projection branch and the post-terminal guard above. UnwindSource.WholeElement makes the lowerer emit $unwind +
        // $replaceRoot and roots the DOM shaper at the element type; without it the gate would go native for an element never
        // materialized and crash with KeyNotFoundException. A computed-leaf selector falls back; a whole-outer or
        // unrepresentable element throws NotSupportedException (not the Native* one: this runs before the compile-time gate).
        if (mongoQueryExpression.Select.UnwindSources is { Count: > 0 } unwindSources
            && mongoQueryExpression.Select.Projection.Count == 0)
        {
            var wholeEntityScope = TryGetWholeEntityScope(selector, unwindSources.Count);

            if (wholeEntityScope is > 0
                && unwindSources[wholeEntityScope.Value - 1] is var wholeElementCandidateUnwind
                && !wholeElementCandidateUnwind.MayBeMissing
                && IsWholeElementRepresentable(wholeElementCandidateUnwind.InnerEntityType, wholeElementCandidateUnwind.Kind))
            {
                // Falls through to the generic fold below, which resolves TransparentIdentifier(outer, item).Inner
                // to the element shaper BuildBareNavWrappedShaper built.
                wholeElementCandidateUnwind.WholeElement = true;

                // Re-root the ROOT ProjectionMember at the element type; it still pointed at the owner's projection, which makes a
                // nested owned navigation's auto-Include call BindNavigation on the owner and throw. Must be here, not in
                // BuildBareNavWrappedShaper, which runs before it is known whether the selector projects the whole element.
                mongoQueryExpression.ReRootProjectionAt(wholeElementCandidateUnwind.InnerEntityType);
            }
            else if (mongoQueryExpression.Select.WholeElementSource is not null
                     && selector.Body.UnwrapIncludes() == selector.Parameters[0]
                     && !HasNonEmbeddedThenInclude(selector.Body))
            {
                // The element itself, with its owned types, after an operator over the whole elements (`Distinct`).
            }
            else if (wholeEntityScope != null)
            {
                throw new NotSupportedException(
                    "Projecting a whole entity other than an owned or reference collection element from a "
                    + "SelectMany (e.g. 'from o in q from i in o.Items select o', 'SelectMany(o => o.Items, "
                    + "(o, i) => o)', a reference collection element with an eager-loaded navigation, or an "
                    + "owned collection element with a cross-collection navigation or a real element name that "
                    + "collides with the provider's internal owned-key sentinel field) is not supported. Project "
                    + "members instead, e.g. 'from o in q from i in o.Items select new { o.Name, "
                    + "i.SomeProperty }', or project the owned element itself with 'select i'.");
            }
            else
            {
                mongoQueryExpression.Select.MarkNotNativelyRepresentable();
            }
        }

        var newSelectorBody =
            ReplacingExpressionVisitor.Replace(selector.Parameters.Single(), source.ShaperExpression, selector.Body);

        // Same replacement over each recorded leaf source, so the binding visitor can match a leaf against the
        // exact subtree it visits (structural equality) rather than by member name.
        mongoQueryExpression.Select.RebaseProjectionSources(
            leafSource => ReplacingExpressionVisitor.Replace(selector.Parameters.Single(), source.ShaperExpression, leafSource));

        var newShaper = _projectionBindingExpressionVisitor.Translate(mongoQueryExpression, newSelectorBody);

        // A selector node the binder couldn't bind became a default(T) stand-in; running that natively would silently
        // read default (null rows). Decline so the query takes the driver-LINQ path (NativeOnly throws).
        if (_projectionBindingExpressionVisitor.TranslationFailed)
        {
            mongoQueryExpression.Select.MarkNotNativelyRepresentable();
        }

        return source.UpdateShaperExpression(newShaper);
    }

    // Whether the shaper can evaluate a selector that has no `$project` over the whole documents of the pipeline. The documents of a join are not
    // those of the root entity, and those of an unwind hold one element.
    // The current date and time is the server's (#281): a selector that reads it is never evaluated on the client.
    private bool CanEvaluateProjectionOnClient(MongoQueryExpression mongoQueryExpression, LambdaExpression selector)
        => mongoQueryExpression.AllowsComputedLeafBesideDocument
           && !RuntimeClock.ContainsClock(selector.Body)
           && mongoQueryExpression.Select is { Route: NativeRoute.WholeEntity, HasComputedLeafBesideDocument: false, EvaluatesProjectionOnClient: false } select
           && select.JoinScope is null
           && select.UnwindSource is null
           && !mongoQueryExpression.IsJoinQuery
           // An owned type in a collection of its own isn't in the document, and would be read as null.
           && !mongoQueryExpression.CollectionExpression.EntityType.GetNavigations().Any(n => n.TargetEntityType.IsOwned() && !n.IsOnDependent && !n.IsEmbedded());

    // The same for the rows of a join, whose documents hold the joined ones.
    private static bool CanEvaluateJoinedProjectionOnClient(MongoQueryExpression mongoQueryExpression, LambdaExpression selector)
        => mongoQueryExpression.AllowsComputedLeafBesideDocument
           && !RuntimeClock.ContainsClock(selector.Body)
           && mongoQueryExpression.Select is
           {
               JoinScope: not null, UnwindSource: null, Projection.Count: 0, HasTerminalOperator: false, HasComputedLeafBesideDocument: false,
               EvaluatesProjectionOnClient: false
           };

    // Whether TranslateSelectCore bound a whole entity cast to another type.
    internal static bool IsCastEntityShaper(Expression shaperExpression)
        => shaperExpression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs, Method: null } cast
           && !cast.Type.IsValueType
           && cast.Operand.UnwrapIncludes() is StructuralTypeShaperExpression;

    // The selector's row, or a side of the join it is a row of (`ti.Outer.Inner`), as an entity that is not owned, with or without Includes.
    private bool IsWholeEntityLeaf(Expression expression, ParameterExpression row)
    {
        var leaf = expression.UnwrapIncludes();
        if (QueryCompilationContext.Model.FindEntityType(leaf.Type) is not { } entityType || entityType.IsOwned())
        {
            return false;
        }

        while (leaf is MemberExpression { Expression: { } side } member && member.IsTransparentIdentifierOuterOrInnerAccess())
        {
            leaf = side;
        }

        return leaf == row;
    }

    // The Select-over-join-scope arm for a bare scalar or computed body (`ti => ti.Inner.City`). TryAdmitSingleEligibleNativeJoinScope
    // may defer recorded ops before a later conjunct declines; that ordering is unchanged from when this was inline in TranslateSelect.
    private static bool TryStageBareJoinScopeValue(
        MongoQueryExpression mongoQueryExpression, LambdaExpression selector,
        [NotNullWhen(true)] out MongoExpression? bareValueLeaf, out NonNullableValueRead bareValueRead)
    {
        bareValueLeaf = null;
        bareValueRead = NonNullableValueRead.Plain;
        return mongoQueryExpression.Select.JoinScope is { } bareValueScope
             && NativeJoinScopeGate.TryAdmitSingleEligibleNativeJoinScope(mongoQueryExpression, out _)
             && mongoQueryExpression.Select.Projection.Count == 0
             && selector.Body is not ConditionalExpression
             && !selector.Body.TryGetProjectionMembers(out _)
             && ((bareValueScope.Levels.Count == 1
                     ? NativeJoinScopeTranslator.TryTranslateValue(
                         bareValueScope, selector.Parameters[0], selector.Body, out bareValueLeaf)
                     : NativeJoinScopeTranslator.TryTranslateSingleScope(
                         bareValueScope, selector.Parameters[0], selector.Body, valueMode: true, out bareValueLeaf))
                 || NativeJoinScopeProjectionBinder.TryTranslateJoinedValue(
                     mongoQueryExpression, selector.Parameters[0], selector.Body, out bareValueLeaf))
             // Read back whole by alias; see NativeProjectionBinder.IsMisreadWholeValueLeaf.
             && !NativeProjectionBinder.IsMisreadWholeValueLeaf(bareValueLeaf!)
             // A non-nullable Length/IndexOf over an unmatched (or null) inner string: throw on null, or decline
             // where an operator may absorb the null; the same single classification as the wrapped arm.
             && MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(
                 NativeSlotPopulator.UnwrapBoxingToObjectType(selector.Body), bareValueLeaf!) is var read
             && (bareValueRead = read) != NonNullableValueRead.Decline;
    }

    // True when the shaper holds an entity shaper bound through a ProjectionBindingExpression (a whole-entity or
    // join-inner leaf), as opposed to an owned navigation shaper bound directly to its EntityProjectionExpression.
    private static bool ContainsBoundEntityShaper(Expression shaper)
    {
        var finder = new BoundEntityShaperFinder();
        finder.Visit(shaper);
        return finder.Found;
    }

    private sealed class BoundEntityShaperFinder : System.Linq.Expressions.ExpressionVisitor
    {
        public bool Found { get; private set; }

        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
        {
            if (Found)
                return node;

            if (node is StructuralTypeShaperExpression { ValueBufferExpression: ProjectionBindingExpression })
            {
                Found = true;
                return node;
            }

            // Extension nodes don't all implement VisitChildren; descend only through the ones that wrap shapers.
            return node switch
            {
                StructuralTypeShaperExpression or ProjectionBindingExpression => node,
                IncludeExpression include => Visit(include.EntityExpression),
                CollectionShaperExpression collection => Visit(collection.InnerShaper),
                _ when node?.NodeType == ExpressionType.Extension => node,
                _ => base.Visit(node)
            };
        }
    }

    /// <summary>
    /// Builds the <c>GroupBy(key).Select(aggregate)</c> result shaper, rebinding each member to its top-level alias in the
    /// flattened <c>$group</c> output. <see langword="null"/> for a non-construction body.
    /// </summary>
    private static Expression? TryBuildGroupResultShaper(
        MongoQueryExpression mongoQueryExpression, LambdaExpression selector, Expression key)
    {
        // Decide admissibility fully before any BindGroupMember call, so a decline never leaves the query
        // half-populated. Bare bodies (e.g. `g.Sum(...)`) are bound by the caller's bareGroupLeafAlias branch.
        if (!selector.Body.TryGetProjectionMembers(out var members, allowPositionalConstructorArguments: true))
            return null;

        var boundValues = new Expression[members.Count];
        for (var i = 0; i < boundValues.Length; i++)
        {
            boundValues[i] = BindGroupMember(
                mongoQueryExpression, members[i].MemberName, members[i].Value, selector.Parameters[0], key);
        }

        return selector.Body.RebuildProjectionMembers(boundValues);
    }

    // Registers a projection for one grouped-result member and returns an index-based binding. The stored source
    // expression matters only for dedup and CLR type; the DOM shaper reads the value raw by alias.
    // A nested-construction member was already staged by NativeGroupByBinder as a MongoDocumentConstructionExpression,
    // which must be registered instead of the raw MemberInitExpression (else a plain alias read of the whole nested type
    // misreads members; same carve-out as BindResultMember). A client case mapping (`K = g.Key.ToUpper()`) staged only its
    // receiver, which is read and the call re-applied client-side, null propagated.
    private static Expression BindGroupMember(
        MongoQueryExpression mongoQueryExpression, string alias, Expression valueExpression, ParameterExpression grouping, Expression key)
    {
        if (TryBindDocumentConstruction(mongoQueryExpression, alias, valueExpression, out var boundConstruction))
        {
            return boundConstruction;
        }

        var receiver = NativeCaseMapping.PeelResultMemberCaseMapping(valueExpression);
        var index = mongoQueryExpression.AddToProjection(receiver, alias);
        var boundReceiver = RuntimeClock.ReadAsLocalTime(
            ResolveGroupKey(receiver, grouping, key), new ProjectionBindingExpression(mongoQueryExpression, index, receiver.Type));
        return ReapplyCaseMapping(valueExpression, receiver, boundReceiver);
    }

    // A whole composite key is read through its class map, which can't know that a member of it is a local time.
    private static bool ReadsWholeKeyWithLocalTime(LambdaExpression selector, Expression key)
        => key.TryGetProjectionMembers(out var parts, allowPositionalConstructorArguments: true)
           && parts.Any(p => RuntimeClock.IsLocalDateTime(p.Value))
           && selector.Body.TryGetProjectionMembers(out var members, allowPositionalConstructorArguments: true)
           && members.Any(m => m.Value is MemberExpression { Member.Name: "Key" } read && read.Expression == selector.Parameters[0]);

    // What `g.Key` or `g.Key.Sub` was written as in the key selector, which is what says whether it is a local time.
    private static Expression ResolveGroupKey(Expression value, ParameterExpression grouping, Expression key)
    {
        if (value is not MemberExpression member)
        {
            return value;
        }

        if (member.Member.Name == "Key" && member.Expression == grouping)
        {
            return key;
        }

        if (member.Expression is not MemberExpression { Member.Name: "Key" } inner || inner.Expression != grouping
            || !key.TryGetProjectionMembers(out var parts, allowPositionalConstructorArguments: true))
        {
            return value;
        }

        foreach (var (name, part) in parts)
        {
            if (name == member.Member.Name)
            {
                return part;
            }
        }

        return value;
    }

    // Re-applies the case-mapping chain peeled off `original` down to `receiver` over `boundReceiver`, null propagated as
    // MongoProjectionBindingExpressionVisitor does for a named member.
    private static Expression ReapplyCaseMapping(Expression original, Expression receiver, Expression boundReceiver)
        => MongoProjectionBindingExpressionVisitor.ReapplyClientStringChain(original, receiver, boundReceiver);

    /// <summary>
    /// Builds the index-based result shaper for a positional-ctor DTO <c>Select</c> after the native binder committed its
    /// <c>$project</c>. See <see cref="MongoSelectDefinition.HasPositionalCtorProjectionShaper"/> for why the fold can't be used.
    /// </summary>
    private static Expression BuildPositionalCtorProjectionShaper(MongoQueryExpression mongoQueryExpression, Expression projectionBody)
    {
        // TryPopulateNativeProjection already validated this shape with the same reader; throw rather than
        // silently mis-shape if that ever stops holding.
        if (!projectionBody.TryGetProjectionMembers(
                out var members, allowPositionalConstructorArguments: true, allowContainerElements: true))
        {
            throw new InvalidOperationException(
                $"Unexpected positional-ctor projection shape '{projectionBody.GetType().Name}' after successful native binding.");
        }

        // A container element was staged without its boxing Convert (NativeProjectionBinder's container arm), so bind
        // the operand with its own type and re-box it. A constructor argument has no such layer to peel.
        var isContainer = projectionBody is NewArrayExpression;
        var boundValues = new Expression[members.Count];
        for (var i = 0; i < boundValues.Length; i++)
        {
            var value = members[i].Value;
            var operand = isContainer ? NativeProjectionBinder.UnwrapContainerElementBoxing(value) : value;
            var bound = BindPositionalCtorProjectionMember(mongoQueryExpression, members[i].MemberName, operand);
            boundValues[i] = ReferenceEquals(operand, value) ? bound : Expression.Convert(bound, value.Type);
        }

        return projectionBody.RebuildProjectionMembers(boundValues);
    }

    // Registers one positional-ctor-DTO member and returns an index-based binding. The alias goes through
    // Select.TryGetProjectionAlias because an owned leaf may have registered a document-path alias differing from the
    // synthetic "_ctorArg<N>" name. A peeled client case mapping is re-applied client-side over the bound receiver
    // ($toUpper/$toLower are ASCII-only).
    private static Expression BindPositionalCtorProjectionMember(MongoQueryExpression mongoQueryExpression, string memberName, Expression valueExpression)
    {
        var alias = mongoQueryExpression.Select.ResolveProjectionAlias(memberName);
        var receiver = NativeCaseMapping.PeelCaseMapping(valueExpression);
        var index = mongoQueryExpression.AddToProjection(receiver, alias);
        return ReapplyCaseMapping(
            valueExpression, receiver,
            RuntimeClock.ReadAsLocalTime(receiver, new ProjectionBindingExpression(mongoQueryExpression, index, receiver.Type)));
    }

    /// <summary>
    /// For a positional-ctor projection holding a client case mapping whose arguments the mixed reader can bind per member,
    /// declines the native projection so the generic fold binds it that way; <see langword="true"/> when it declined.
    /// </summary>
    /// <remarks>
    /// A whole-document read can't find the synthetic <c>_ctorArg&lt;N&gt;</c> alias, so on driver-LINQ this shape would
    /// push down ASCII-only <c>$toUpper</c>. Bound per argument, the mixed reader applies the .NET call in every mode. When
    /// arguments can't be bound per member, the native shaper stays and re-applies the call itself. Uses the binder's own
    /// peel and the binding visitor's own member match so neither drifts from this gate.
    /// </remarks>
    private static bool DeclinePositionalCtorCaseMappingForMemberBinding(
        MongoQueryExpression mongoQueryExpression, LambdaExpression selector, Expression sourceShaper)
    {
        if (!HasBindableCaseMappingArgument(selector, sourceShaper))
        {
            return false;
        }

        mongoQueryExpression.Select.HasPositionalCtorProjectionShaper = false;
        mongoQueryExpression.Select.MarkNotNativelyRepresentable();
        return true;
    }

    private static bool HasBindableCaseMappingArgument(LambdaExpression selector, Expression sourceShaper)
        => selector.Body is NewExpression { Members: null } positionalNew
           && !positionalNew.Arguments.All(a => ReferenceEquals(NativeCaseMapping.PeelCaseMapping(a), a))
           && MongoProjectionBindingExpressionVisitor.TryMatchConstructorArgumentMembers(
               (NewExpression)ReplacingExpressionVisitor.Replace(selector.Parameters.Single(), sourceShaper, positionalNew),
               memberInitBindingNames: null) is not null;

    /// <summary>
    /// Translates a <c>Select</c> body that doesn't reference its parameter to a bare constant or query parameter, which
    /// <c>RenderProject</c> <c>$literal</c>-wraps. Declines anything else, or a value that would throw at pipeline-build
    /// time (<see cref="NativeSlotPopulator.TryProbeBareValueRenders"/>). Pure.
    /// </summary>
    private static bool TryTranslateParameterFreeJoinProjection(
        MongoJoinScope scope, Expression body, [NotNullWhen(true)] out MongoExpression? leaf)
    {
        leaf = null;

        if (!new MongoExpressionTranslator(scope.OuterEntityType).TryTranslateValue(body, out var translated)
            || translated is not (MongoConstantExpression or MongoParameterExpression)
            || !NativeSlotPopulator.TryProbeBareValueRenders(translated, NativeSlotPopulator.UnwrapBoxingToObjectType(body)))
        {
            return false;
        }

        leaf = translated;
        return true;
    }

    /// <summary>
    /// Whether <paramref name="selector"/> is a transparent-identifier selector produced by a Join/GroupJoin/LeftJoin
    /// rewrite: an anonymous object whose fields are the outer and inner parameters untransformed.
    /// </summary>
    private static bool IsTransparentIdentifierSelector(LambdaExpression selector)
    {
        // EF generates transparent-identifier selectors as NewExpression nodes.
        if (selector.Body is not NewExpression newExpr)
            return false;

        var typeName = newExpr.Type.Name;
        if (!typeName.StartsWith("TransparentIdentifier", StringComparison.Ordinal)
            && !typeName.StartsWith("<>f__AnonymousType", StringComparison.Ordinal))
            return false;

        // The type-name prefix alone is ambiguous with a user's two-member anonymous projection; a real
        // transparent identifier has exactly "Outer"/"Inner" members bound directly to parameters.
        return newExpr.Members is { Count: 2 } members
               && members[0].Name == "Outer" && members[1].Name == "Inner"
               && newExpr.Arguments[0] is ParameterExpression
               && newExpr.Arguments[1] is ParameterExpression;
    }

    // `ti.Inner`, also below the Includes of the entity's owned types. Missing those would read an entity of the root's own type from the root document.
    private static bool IsInnerLeaf(LambdaExpression selector)
        => NativeJoinScopeProjectionBinder.RemoveEmbeddedIncludes(selector.Body) is MemberExpression { Member.Name: "Inner" };

    /// <summary>
    /// Whether <paramref name="selector"/> is the <c>Select(ti =&gt; ti.Outer)</c>/<c>Select(ti =&gt; ti.Inner)</c> unwrap
    /// nav-expansion inserts after a Join/GroupJoin/LeftJoin/SelectMany. It projects nothing, so it must bypass the
    /// post-terminal guard and <see cref="NativeProjectionBinder"/>, else a SelectMany's <c>UnwindSource</c> would be marked
    /// non-native by EF's bookkeeping Select.
    /// </summary>
    private static bool IsTransparentIdentifierMemberAccessSelector(LambdaExpression selector)
    {
        if (selector.Parameters.Count != 1
            || !selector.Parameters[0].Type.IsTransparentIdentifierType())
        {
            return false;
        }

        // EF auto-Includes owned navigations of the projected side, so this unwrap can arrive Include-wrapped; unwrap only
        // embedded navigations (as IsOwnedEmbeddedIncludeSelector does): a cross-collection Include needs a $lookup and must
        // keep tripping the guard, also when it is nested past an owned one (Include(o => o.Address.Region), whose join this
        // unwrap follows): the shaper does not read that join, so accepting it would leave Region null (#231).
        var body = selector.Body;
        while (body is IncludeExpression { Navigation: INavigation navigation } include
               && navigation.IsEmbedded()
               && !HasNonEmbeddedThenInclude(include.NavigationExpression))
        {
            body = include.EntityExpression;
        }

        return body is MemberExpression member
               && member.IsTransparentIdentifierOuterOrInnerAccess()
               && member.Expression == selector.Parameters[0];
    }

    /// <summary>
    /// The same unwrap past the joins from the rows of a <c>SelectMany</c>: <c>ti.Outer.Inner</c>, the element. Includes as in
    /// <see cref="IsTransparentIdentifierMemberAccessSelector"/>.
    /// </summary>
    private static bool IsUnwoundDocumentSelector(MongoSelectDefinition select, LambdaExpression selector)
        => select is { UnwindSources: { Count: > 1 } sources, Projection.Count: 0 }
           && selector.Parameters is [{ } row]
           && row.Type.IsTransparentIdentifierType()
           && MongoTransparentScopeResolver.TryResolveScopeDepth(
               NativeJoinScopeProjectionBinder.RemoveEmbeddedIncludes(selector.Body), row,
               MongoTransparentScopeResolver.TransparentIdentifierHops, sources.Count, out _);

    /// <summary>
    /// Which document of the row a bare-nav SelectMany's trailing selector returns whole (<c>ti.Inner</c>, or <c>ti.Outer.Inner</c> with a join after
    /// it), unwrapping auto-Include layers first: 0 for the root, k for the k-th source; otherwise <see langword="null"/>.
    /// </summary>
    private static int? TryGetWholeEntityScope(LambdaExpression selector, int sourceCount)
        => selector.Parameters is [{ } row]
           && row.Type.IsTransparentIdentifierType()
           && MongoTransparentScopeResolver.TryResolveScopeDepth(
               selector.Body.UnwrapIncludes(), row, MongoTransparentScopeResolver.TransparentIdentifierHops, sourceCount, out var scope)
            ? scope
            : null;

    /// <summary>
    /// Whether the element type is supported by whole-element re-rooting (<c>$unwind</c> + <c>$replaceRoot</c>, see
    /// <see cref="Expressions.MongoUnwindSource.WholeElement"/>). Each rejected case declines at translation time rather
    /// than returning silently wrong data.
    /// </summary>
    /// <remarks>
    /// <see cref="MongoUnwindSourceKind.Reference"/>: an eager-loaded navigation is rejected (it would bind against the wrong
    /// <see cref="Microsoft.EntityFrameworkCore.Query.ProjectionMember"/>). <see cref="MongoUnwindSourceKind.Owned"/> (the
    /// <c>$mergeObjects</c> sentinel merge) rejects:
    /// <list type="bullet">
    /// <item>A non-embedded navigation (needs a <c>$lookup</c> this shape never emits). Nested owned navigations work because
    /// <see cref="Expressions.MongoQueryExpression.ReRootProjectionAt"/> re-roots the projection at the element type.</item>
    /// <item>A property (scalar or complex) named <see cref="MongoReplaceRootStage.ShadowField"/>: the sentinel is merged
    /// after the element and would overwrite it. Complex properties need <see cref="MongoStructuralMemberExtensions.GetElementName(IReadOnlyComplexProperty)"/>
    /// because <see cref="IEntityType.GetProperties"/> omits them.</item>
    /// <item>An owned-key property without default serialization (<see cref="StoredSerialization.HasDefaultKeySerialization"/>):
    /// the <c>__ownerKey</c> sentinel is copied from the owner's raw <c>_id</c>, bypassing any converter.</item>
    /// </list>
    /// </remarks>
    private static bool IsWholeElementRepresentable(IEntityType innerEntityType, MongoUnwindSourceKind kind)
    {
        // See the method remarks. Reference merges no sentinels, so only the eager-load check applies.
        if (kind == MongoUnwindSourceKind.Reference)
            return !innerEntityType.GetNavigations().Any(n => n.IsEagerLoaded);

        return !innerEntityType.GetNavigations().Any(n => !n.IsEmbedded())
               && innerEntityType.GetProperties().All(p => p.GetElementName() != MongoReplaceRootStage.ShadowField)
               && innerEntityType.GetComplexProperties().All(c =>
                   c.GetElementName() != MongoReplaceRootStage.ShadowField)
               && innerEntityType.GetProperties().Where(p => p.IsOwnedTypeKey())
                   .All(StoredSerialization.HasDefaultKeySerialization);
    }

    protected override ShapedQueryExpression CreateShapedQueryExpression(IEntityType entityType)
    {
        var queryExpression = new MongoQueryExpression(entityType);
        return new ShapedQueryExpression(
            queryExpression,
            shaperExpression: new StructuralTypeShaperExpression(
                entityType,
                new ProjectionBindingExpression(queryExpression, new ProjectionMember(), typeof(ValueBuffer)),
                false));
    }

    private static ResultCardinality GetResultCardinality(MethodInfo method)
    {
        var genericMethod = method.IsGenericMethod ? method.GetGenericMethodDefinition() : null;
        switch (method.Name)
        {
            // Singles
            case nameof(Queryable.All)
                when genericMethod == QueryableMethods.All:
            case nameof(Queryable.Any)
                when genericMethod == QueryableMethods.AnyWithoutPredicate:
            case nameof(Queryable.Any)
                when genericMethod == QueryableMethods.AnyWithPredicate:
            case nameof(Queryable.Average)
                when QueryableMethods.IsAverageWithoutSelector(method) || QueryableMethods.IsAverageWithSelector(method):
            case nameof(Queryable.Contains)
                when genericMethod == QueryableMethods.Contains:
            case nameof(Queryable.Count)
                when genericMethod == QueryableMethods.CountWithoutPredicate:
            case nameof(Queryable.Count)
                when genericMethod == QueryableMethods.CountWithPredicate:
            case nameof(Queryable.ElementAt)
                when genericMethod == QueryableMethods.ElementAt:
            case nameof(Queryable.First)
                when genericMethod == QueryableMethods.FirstWithoutPredicate ||
                     genericMethod == QueryableMethods.FirstWithPredicate:
            case nameof(Queryable.Last)
                when genericMethod == QueryableMethods.LastWithoutPredicate ||
                     genericMethod == QueryableMethods.LastWithPredicate:
            case nameof(Queryable.LongCount)
                when genericMethod == QueryableMethods.LongCountWithoutPredicate ||
                     genericMethod == QueryableMethods.LongCountWithPredicate:
            case nameof(Queryable.Max)
                when genericMethod == QueryableMethods.MaxWithoutSelector || genericMethod == QueryableMethods.MaxWithSelector:
            case nameof(Queryable.Min)
                when genericMethod == QueryableMethods.MinWithoutSelector || genericMethod == QueryableMethods.MinWithSelector:
            case nameof(Queryable.Single)
                when genericMethod == QueryableMethods.SingleWithoutPredicate ||
                     genericMethod == QueryableMethods.SingleWithPredicate:
            case nameof(Queryable.Sum)
                when QueryableMethods.IsSumWithoutSelector(method) || QueryableMethods.IsSumWithSelector(method):

                return ResultCardinality.Single;

            // Single or defaults
            case nameof(Queryable.ElementAtOrDefault)
                when genericMethod == QueryableMethods.ElementAtOrDefault:
            case nameof(Queryable.FirstOrDefault)
                when genericMethod == QueryableMethods.FirstOrDefaultWithoutPredicate ||
                     genericMethod == QueryableMethods.FirstOrDefaultWithPredicate:
            case nameof(Queryable.LastOrDefault)
                when genericMethod == QueryableMethods.LastOrDefaultWithoutPredicate ||
                     genericMethod == QueryableMethods.LastOrDefaultWithPredicate:
            case nameof(Queryable.SingleOrDefault)
                when genericMethod == QueryableMethods.SingleOrDefaultWithoutPredicate ||
                     genericMethod == QueryableMethods.SingleOrDefaultWithPredicate:

                return ResultCardinality.SingleOrDefault;
        }

        return ResultCardinality.Enumerable;
    }

    protected override ShapedQueryExpression? TranslateOfType(ShapedQueryExpression source, Type resultType)
    {
        if (source.ShaperExpression is StructuralTypeShaperExpression entityShaperExpression)
        {
            if (entityShaperExpression.StructuralType is not IEntityType entityType)
            {
                throw new NotSupportedException(
                    ComplexTypeRefusals.ComplexTypeOfTypeNotSupported(entityShaperExpression.StructuralType.DisplayName()));
            }

            if (entityType.ClrType == resultType) return source;

            var resultEntityType = entityType.Model.FindEntityType(resultType);
            if (resultEntityType != null)
            {
                // OfType<TDerived>() narrows a TPH hierarchy; the DOM shaper already materializes derived types
                // polymorphically, so only the discriminator $eq/$in conjunct is needed.
                var mongoQueryExpression = (MongoQueryExpression)source.QueryExpression;
                if (mongoQueryExpression.Select.HasTerminalOperator)
                {
                    // After a terminal (set op, GroupBy, Distinct) the conjunct would land in the outer select's
                    // $match ahead of $unionWith/$group, leaving operand/grouped rows unfiltered.
                    mongoQueryExpression.Select.MarkNotNativelyRepresentable();
                    return source.UpdateShaperExpression(entityShaperExpression.WithType(resultEntityType));
                }

                if (MongoDiscriminatorPredicate.TryBuild(resultEntityType, includeDerived: true, negated: false, out var predicate))
                {
                    mongoQueryExpression.Select.AddPredicateConjunct(predicate);
                }
                else
                {
                    mongoQueryExpression.Select.MarkNotNativelyRepresentable();
                }

                return source.UpdateShaperExpression(entityShaperExpression.WithType(resultEntityType));
            }
        }

        return null;
    }

    /// <summary>
    /// A projected <c>Select(new {...}).Distinct()</c> becomes a zero-accumulator <c>$group</c>
    /// (<see cref="NativeGroupByBinder.TryBindDistinctFromProjection"/>); a whole-entity source records a plain
    /// <see cref="MongoDistinctOp"/>. Anything else falls back.
    /// </summary>
    protected override ShapedQueryExpression? TranslateDistinct(ShapedQueryExpression source)
    {
        if (RefusesChosenEntity(source.ShaperExpression, nameof(Queryable.Distinct)))
            return null;

        var mongoQ = (MongoQueryExpression)source.QueryExpression;
        if (!NativeGroupByBinder.TryBindDistinctFromProjection(mongoQ) && !TryBindWholeEntityDistinct(mongoQ))
            mongoQ.Select.MarkNotNativelyRepresentable();
        return source; // shaper unchanged: either path leaves the existing shaper (projection or entity) valid
    }

    // The shaper chooses the entity (`x.Parent ?? x.Node`), so the rows on the server still hold all of them. `Distinct` or a set operation there, or
    // in the driver, would compare the joined documents together and count one entity several times.
    private bool RefusesChosenEntity(Expression shaper, string method)
    {
        if (!SelectsChosenEntity(shaper))
            return false;

        AddTranslationErrorDetails(
            $"'{method}' can't be applied to an entity that is chosen from several joined entities with '??' or '?:'. "
            + "Apply it after 'AsEnumerable()' instead.");
        return true;

        static bool SelectsChosenEntity(Expression? expression)
            => expression switch
            {
                UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } unary
                    => SelectsChosenEntity(unary.Operand),
                BinaryExpression { NodeType: ExpressionType.Coalesce } coalesce
                    => ContainsBoundEntityShaper(coalesce.Left) && ContainsBoundEntityShaper(coalesce.Right),
                ConditionalExpression conditional
                    => !conditional.Type.IsValueType
                       && (ContainsBoundEntityShaper(conditional.IfTrue) || ContainsBoundEntityShaper(conditional.IfFalse)),
                NewExpression construction => construction.Arguments.Any(SelectsChosenEntity),
                NewArrayExpression array => array.Expressions.Any(SelectsChosenEntity),
                MemberInitExpression init
                    => SelectsChosenEntity(init.NewExpression)
                       || init.Bindings.OfType<MemberAssignment>().Any(binding => SelectsChosenEntity(binding.Expression)),
                _ => false
            };
    }

    /// <summary>
    /// Records a <see cref="MongoDistinctOp"/> for a whole-entity <c>Distinct()</c>. Declines if a projection, grouping
    /// or cardinality is already present.
    /// </summary>
    /// <remarks>
    /// Over a bare join leaf (<see cref="MongoSelectDefinition.BareJoinEntityLeaf"/>) the op must run after the
    /// <c>$lookup</c>/<c>$unwind</c> and dedup the selected side only. Declines if any other <c>$lookup</c> is registered (its
    /// field would be dropped for Inner, compared for Outer), or if paging was deferred past the join (it lowers after
    /// <see cref="MongoSelectDefinition.PostJoinOps"/>, so it would wrongly run after this Distinct).
    /// </remarks>
    private static bool TryBindWholeEntityDistinct(MongoQueryExpression mongoQ)
    {
        var select = mongoQ.Select;

        // The rows a set operation over projected operands combines are whole projected documents: deduplicated as its own Union would.
        if (select is { IsProjectedSetOpOutput: true, HasStringSequenceProjectionLeaf: false })
        {
            select.AppendDistinct();
            return true;
        }

        if (select.Projection.Count > 0 || select.Grouping != null || select.Cardinality != null)
            return false;

        // Every row of a SelectMany is an element of its own: an owned one by its owner and its position, a referenced one by its key, and it has one
        // owner. A join can give one document in several rows.
        if (select.UnwindSources.Count > 0)
            return select.WholeElementSource is not null && !select.UnwindSources.Any(source => source.IsJoin);

        if (select.BareJoinEntityLeaf is var (lookup, isInner))
        {
            if (mongoQ.GetPendingLookups() is not [var only] || only.As != lookup.As
                || select.PostLookupPagingOps.Count > 0)
                return false;

            select.AppendPostJoinDistinct(isInner
                ? new MongoDistinctOp(KeepOnlyField: lookup.As)
                : new MongoDistinctOp(ExcludeField: lookup.As));
            return true;
        }

        select.AppendDistinct();
        return true;
    }

    #region Methods that just require shaper reshaping

    protected override ShapedQueryExpression TranslateAll(ShapedQueryExpression source, LambdaExpression predicate)
        => BindAggregateOrFallback(source, MongoAggregateOperator.All, null, predicate, typeof(bool));

    protected override ShapedQueryExpression TranslateAny(ShapedQueryExpression source, LambdaExpression? predicate)
        => BindAggregateOrFallback(source, MongoAggregateOperator.Any, null, predicate, typeof(bool));

    protected override ShapedQueryExpression TranslateAverage(ShapedQueryExpression source, LambdaExpression? selector,
        Type resultType)
        => BindAggregateOrFallback(source, MongoAggregateOperator.Average, selector, null, resultType);

    protected override ShapedQueryExpression TranslateCast(ShapedQueryExpression source, Type castType)
        => ReshapeShaperExpression(source, castType);

    protected override ShapedQueryExpression TranslateContains(ShapedQueryExpression source, Expression item)
    {
        var mongoQ = (MongoQueryExpression)source.QueryExpression;

        // Over a projected client case mapping the sought value is compared with the mapped rows, which only the client holds: the rows come from the
        // native query and the client looks for the item among them.
        if (mongoQ.Select is { HasClientCaseMappingProjectionLeaf: true, ClientDistinct: false, Route: NativeRoute.Projection }
            && IsRuntimeValue(item))
        {
            mongoQ.Select.ClientContains = new ClientContainsTerminal(item, source.ShaperExpression);
            return ReshapeShaperExpression(source, typeof(bool));
        }

        if (!NativeCardinalityBinder.TryBindContains(mongoQ, source.ShaperExpression, item))
            mongoQ.Select.MarkNotNativelyRepresentable();
        return ReshapeShaperExpression(source, typeof(bool));
    }

    // A constant or a query parameter: a value the query context holds at execution.
    private static bool IsRuntimeValue(Expression item)
        => item is ConstantExpression
#if EF8 || EF9
           || item is ParameterExpression parameter
           && parameter.Name?.StartsWith(QueryCompilationContext.QueryParameterPrefix, StringComparison.Ordinal) == true;
#else
           || item is QueryParameterExpression;
#endif

    protected override ShapedQueryExpression TranslateCount(ShapedQueryExpression source, LambdaExpression? predicate)
        => BindAggregateOrFallback(source, MongoAggregateOperator.Count, null, predicate, typeof(int));

    protected override ShapedQueryExpression TranslateLongCount(ShapedQueryExpression source, LambdaExpression? predicate)
        => BindAggregateOrFallback(source, MongoAggregateOperator.LongCount, null, predicate, typeof(long));

    protected override ShapedQueryExpression TranslateMax(ShapedQueryExpression source, LambdaExpression? selector,
        Type resultType)
        => BindAggregateOrFallback(source, MongoAggregateOperator.Max, selector, null, resultType);

    protected override ShapedQueryExpression TranslateMin(ShapedQueryExpression source, LambdaExpression? selector,
        Type resultType)
        => BindAggregateOrFallback(source, MongoAggregateOperator.Min, selector, null, resultType);

    protected override ShapedQueryExpression TranslateSum(ShapedQueryExpression source, LambdaExpression? selector,
        Type resultType)
        => BindAggregateOrFallback(source, MongoAggregateOperator.Sum, selector, null, resultType);

    /// <summary>
    /// Binds a scalar aggregate via <see cref="NativeCardinalityBinder.TryBindAggregate"/>, marking the query non-native on
    /// failure; reshapes to <paramref name="resultType"/> either way.
    /// </summary>
    private static ShapedQueryExpression BindAggregateOrFallback(ShapedQueryExpression source, MongoAggregateOperator op,
        LambdaExpression? selector, LambdaExpression? predicate, Type resultType)
    {
        var mongoQ = (MongoQueryExpression)source.QueryExpression;
        var bareSource = selector is null && predicate is null
            ? NativeCardinalityBinder.TryGetBareServerValueProjection(mongoQ, source.ShaperExpression)
            : null;
        var reshaped = ReshapeShaperExpression(source, resultType);
        if (!NativeCardinalityBinder.TryBindAggregate(mongoQ, op, selector, predicate, resultType, bareSource))
        {
            mongoQ.Select.MarkNotNativelyRepresentable();
        }
        // The greatest or least of local times is read back as one.
        else if (op is MongoAggregateOperator.Max or MongoAggregateOperator.Min
                 && (selector is null ? RuntimeClock.IsReadAsLocalTime(source.ShaperExpression) : RuntimeClock.IsLocalDateTime(selector.Body)))
        {
            return reshaped.UpdateShaperExpression(RuntimeClock.ToLocalTimeRead(reshaped.ShaperExpression));
        }

        return reshaped;
    }

    private static ShapedQueryExpression ReshapeShaperExpression(ShapedQueryExpression source, Type returnType)
        => source.UpdateShaperExpression(
            Expression.Convert(
                new ProjectionBindingExpression(
                    source.QueryExpression, new ProjectionMember(), returnType.MakeNullable()), returnType));

    #endregion

    #region Never called by visit as translation is handled by C# Driver LINQ (with some minor tweaks)

    protected override QueryableMethodTranslatingExpressionVisitor CreateSubqueryVisitor()
        => throw new NotSupportedException("Subqueries are not supported by MongoDB.");

    protected override ShapedQueryExpression? TranslateConcat(ShapedQueryExpression source1, ShapedQueryExpression source2)
        => TryTranslateSetOperation(source1, source2, MongoSetOperationKind.Concat);

    protected override ShapedQueryExpression? TranslateDefaultIfEmpty(ShapedQueryExpression source, Expression? defaultValue)
        => null;

    protected override ShapedQueryExpression? TranslateElementAtOrDefault(ShapedQueryExpression source,
        Expression index, bool returnDefault)
        => null;

    protected override ShapedQueryExpression? TranslateExcept(ShapedQueryExpression source1, ShapedQueryExpression source2)
        => TryTranslateSetOperation(source1, source2, MongoSetOperationKind.Except);

    protected override ShapedQueryExpression? TranslateFirstOrDefault(ShapedQueryExpression source, LambdaExpression? predicate,
        Type returnType, bool returnDefault)
        => null;

    protected override ShapedQueryExpression? TranslateGroupBy(ShapedQueryExpression source, LambdaExpression keySelector,
        LambdaExpression? elementSelector, LambdaExpression? resultSelector)
    {
        // The base TranslateGroupBy is abstract, so the grouped query is built here. Native supports only
        // GroupBy(key).Select(aggregate), over the root collection or an eligible join scope; a non-null resultSelector or an
        // unbindable key marks non-native.
        ThrowIfGroupByOverComplexValue(source, keySelector, elementSelector, resultSelector);
        var mongoQueryExpression = (MongoQueryExpression)source.QueryExpression;

        // A GroupBy over an existing grouping/distinct terminal must not rebind by default: TryBindGroupKey would overwrite the
        // Grouping and silently drop the Distinct. This override bypasses the guards in NativeSlotPopulator/
        // NativeCardinalityBinder. Read before IsGroupBy is set below, which would make HasTerminalOperator always true.
        var hadTerminalGrouping = mongoQueryExpression.Select.HasTerminalOperator;

        // A completed set-op terminal has no Grouping to overwrite, so it is exempt (as in TranslateSelect).
        var wasSetOpTerminalOnly = mongoQueryExpression.Select.IsSetOpTerminalOnly;

        // A GroupBy over an already-finalized Grouping isn't the overwrite hazard: SnapshotPriorGroupingForNestedGroupBy moves
        // the prior grouping into PriorGrouping and the lowerer emits both $group stages in order. Only
        // TryBindGroupProjection/TryBindDistinctFromProjection leave Grouping set here (TryBindGroupTerminalAggregate also
        // sets Cardinality, ending the query).
        var hasFinalizedPriorGrouping = mongoQueryExpression.Select.Grouping != null;

        // Decided before IsGroupBy is set (which makes HasTerminalOperator true). A nested GroupBy over a finalized
        // grouping resolves against the prior stage's alias, never a join scope.
        var groupByJoinScope = hadTerminalGrouping || hasFinalizedPriorGrouping
            ? null
            : NativeJoinScopeGate.TryGetGroupByJoinScope(mongoQueryExpression, keySelector);

        // Set unconditionally so TranslateJoinCore can detect a join over a grouped source.
        mongoQueryExpression.Select.IsGroupBy = true;

        if (hadTerminalGrouping && !hasFinalizedPriorGrouping && !wasSetOpTerminalOnly)
        {
            mongoQueryExpression.Select.MarkNotNativelyRepresentable();
        }
        // A GroupBy over a group of whole documents would resolve against the entity, not the prior grouping's aliases: decline.
        else if (mongoQueryExpression.Select.GroupsToWholeDocument)
        {
            mongoQueryExpression.Select.MarkNotNativelyRepresentable();
        }
        // The prior stage's Skip/Take lives in GroupPagingOps, which the snapshot doesn't move and the next
        // TryBindGroupProjection resets, so its paging would be silently lost. Decline.
        else if (hasFinalizedPriorGrouping && mongoQueryExpression.Select.GroupPagingOps.Count > 0)
        {
            mongoQueryExpression.Select.MarkNotNativelyRepresentable();
        }
        // A third grouping level: there is a single Prior* slot, so snapshotting again would overwrite it and the first
        // $group would silently vanish from the pipeline. N-level chains aren't supported; decline.
        else if (hasFinalizedPriorGrouping && mongoQueryExpression.Select.PriorGrouping != null)
        {
            mongoQueryExpression.Select.MarkNotNativelyRepresentable();
        }
        else
        {
            if (hasFinalizedPriorGrouping)
            {
                mongoQueryExpression.Select.SnapshotPriorGroupingForNestedGroupBy();

                // The prior stage's read-side projection entries (e.g. "Key"/"Count") would collide with this
                // stage's aliases.
                mongoQueryExpression.ClearReadProjectionForNestedGroupBy();
            }

            mongoQueryExpression.Select.GroupByJoinScope = groupByJoinScope;

            if (resultSelector != null
                || !NativeGroupByBinder.TryBindGroupKey(mongoQueryExpression, keySelector))
            {
                mongoQueryExpression.Select.MarkNotNativelyRepresentable();
            }
        }

        // Carry a GroupByShaperExpression so a subsequent Select over the IGrouping is recognized. The definitive grouped-row
        // shaper is compiled in the gate; this key shaper is a lightweight placeholder.
        var keyShaper = ReplacingExpressionVisitor.Replace(keySelector.Parameters[0], source.ShaperExpression, keySelector.Body);
        var groupByShaper = new GroupByShaperExpression(keyShaper, source);
        return source.UpdateShaperExpression(groupByShaper);
    }

    protected override ShapedQueryExpression? TranslateLastOrDefault(ShapedQueryExpression source, LambdaExpression? predicate,
        Type returnType, bool returnDefault)
        => null;

    // Translate{Where,OrderBy,ThenBy,Skip,Take} are inert: slots are populated in NativeSlotPopulator.PopulateNativeSlots
    // (see VisitMethodCall), since routing them through base.VisitMethodCall would build a fresh MongoQueryExpression per
    // operator. Don't add them to the VisitMethodCall switch without removing that handling, or slots double-populate.

    protected override ShapedQueryExpression? TranslateOrderBy(ShapedQueryExpression source, LambdaExpression keySelector,
        bool ascending)
        => null;

    protected override ShapedQueryExpression? TranslateReverse(ShapedQueryExpression source)
        => null;

    protected override ShapedQueryExpression? TranslateSelectMany(ShapedQueryExpression source, LambdaExpression collectionSelector,
        LambdaExpression resultSelector)
    {
        // EF normalizes every SelectMany to this overload with a trivial TransparentIdentifier(Outer, Inner) resultSelector,
        // followed by a .Select(ti => ti.Inner) unwrap in TranslateSelect, so the returned shaper must keep that shape (EF's
        // ReplacingExpressionVisitor member fold resolves ti.Inner back to our projected shaper).
        var mongoQueryExpression = (MongoQueryExpression)source.QueryExpression;

        // A source already destined for the driver-LINQ fallback (e.g. an OrderBy/Where over a client method) cannot take a
        // native SelectMany either: the by-index wrapped shaper built below has no fallback reading, so the compile would
        // later fail with an opaque projection-mapping error. Decline here for the standard translation-failed error.
        if (mongoQueryExpression.Select.HasUnsupportedOperator)
            return null;

        // Before the terminal guard: when the only terminal so far is a single reference unwind, this may be the second
        // SelectMany of a nested reference shape; BuildBareNavWrappedShaper reads the now-second UnwindSource.
        if (mongoQueryExpression.Select.IsSingleReferenceUnwindTerminalOnly
            && NativeSelectManyBinder.TryBindNestedReferenceNavUnwind(mongoQueryExpression, collectionSelector))
        {
            return BuildBareNavWrappedShaper(source, mongoQueryExpression, resultSelector);
        }

        // Post-terminal guard: after a set op, GroupBy, Distinct or prior SelectMany, the lowerer picks one terminal by fixed
        // precedence and silently drops the other (`Union(a,b).SelectMany(...)` emits only $unionWith, even under NativeOnly).
        // SelectManyWithCollectionSelector is allowed in NativeSlotPopulator, so the catch-all doesn't back this up.
        // Return null (a hard fail in every mode) rather than MarkNotNativelyRepresentable: the native by-index shaper can't be
        // re-read by the driver-LINQ fallback. See NativeSelectManyTests.
        if (mongoQueryExpression.Select.HasTerminalOperator)
            return null;

        mongoQueryExpression.Select.UnwoundRootType =
            (source.ShaperExpression.UnwrapIncludes() as StructuralTypeShaperExpression)?.StructuralType as IEntityType;

        // Query-syntax / explicit-result-selector form: a bare owned nav collection selector (o => o.Items.AsQueryable()), with
        // the real projection in the trailing Select (NativeSelectManyBinder.TryBindTransparentIdentifierProjection). The Inner
        // item shaper only type-checks as the TransparentIdentifier and lets an unsupported trailing projection fold during
        // fallback shaper construction; it isn't read when the trailing Select binds natively.
        if (NativeSelectManyBinder.TryBindBareNavUnwind(mongoQueryExpression, collectionSelector))
            return BuildBareNavWrappedShaper(source, mongoQueryExpression, resultSelector);

        // Cross-collection reference bare-nav: a correlated Queryable.Where(EntityQueryRoot, o => c.pk==o.fk)
        // collection selector. Same wrapped shape as owned bare-nav.
        if (NativeSelectManyBinder.TryBindReferenceNavUnwind(mongoQueryExpression, collectionSelector))
            return BuildBareNavWrappedShaper(source, mongoQueryExpression, resultSelector);

        if (!NativeSelectManyBinder.TryBind(mongoQueryExpression, collectionSelector))
            return null;

        return BuildSelectManyWrappedShaper(source, mongoQueryExpression, collectionSelector, resultSelector, _projectionBindingExpressionVisitor);
    }

    /// <summary>
    /// Builds the <c>TransparentIdentifier(Outer, Inner)</c> shaper after a bare-nav SelectMany bind, which set only
    /// <see cref="Expressions.MongoSelectDefinition.UnwindSource"/>. The Inner item shaper exists only to type-check.
    /// </summary>
    private static ShapedQueryExpression BuildBareNavWrappedShaper(
        ShapedQueryExpression source, MongoQueryExpression mongoQueryExpression, LambdaExpression resultSelector)
    {
        var itemShaper = new StructuralTypeShaperExpression(
            mongoQueryExpression.Select.UnwindSource!.InnerEntityType,
            new ProjectionBindingExpression(mongoQueryExpression, new ProjectionMember(), typeof(ValueBuffer)),
            false);

        var wrapped = ReplacingExpressionVisitor.Replace(
            resultSelector.Parameters[0], source.ShaperExpression,
            ReplacingExpressionVisitor.Replace(resultSelector.Parameters[1], itemShaper, resultSelector.Body));

        return source.UpdateShaperExpression(wrapped);
    }

    /// <summary>
    /// Builds the shaper for a native inner-<c>Select</c> owned-collection <c>SelectMany</c> after
    /// <see cref="NativeSelectManyBinder.TryBind"/>: each projected member binds to the alias the binder registered, wrapped in
    /// <paramref name="resultSelector"/>'s <c>TransparentIdentifier(Outer, Inner)</c> for the following <c>.Select(ti =&gt; ti.Inner)</c>.
    /// </summary>
    private static ShapedQueryExpression BuildSelectManyWrappedShaper(
        ShapedQueryExpression source, MongoQueryExpression mongoQueryExpression, LambdaExpression collectionSelector,
        LambdaExpression resultSelector, MongoProjectionBindingExpressionVisitor projectionBindingExpressionVisitor)
    {
        // TryBind already validated collectionSelector.Body as Queryable.Select(<source>, innerLambda).
        var innerLambda = ((MethodCallExpression)collectionSelector.Body).Arguments[1].UnwrapLambdaFromQuote();
        var innerShaper = BuildSelectManyResultShaper(mongoQueryExpression, innerLambda.Body, projectionBindingExpressionVisitor);

        // Two nested single-argument Replace calls: EF8 lacks the list overload (a collection expression would
        // bind to the single-Expression overload and fail with CS9174).
        var wrappedShaper = ReplacingExpressionVisitor.Replace(
            resultSelector.Parameters[0], source.ShaperExpression,
            ReplacingExpressionVisitor.Replace(
                resultSelector.Parameters[1], innerShaper, resultSelector.Body));

        return source.UpdateShaperExpression(wrappedShaper);
    }

    // allowContainerElements: only the join-scope Select arm, whose binder (NativeJoinScopeProjectionBinder
    // .TryBindProjection) admits a positional container; the SelectMany callers keep rejecting one.
    private static Expression BuildSelectManyResultShaper(
        MongoQueryExpression mongoQueryExpression, Expression projectionBody,
        MongoProjectionBindingExpressionVisitor projectionBindingExpressionVisitor, Expression? foldedBody = null,
        bool allowContainerElements = false)
    {
        // TryBind already validated this shape with the same reader; throw rather than silently mis-shape.
        if (!projectionBody.TryGetProjectionMembers(
                out var members, allowPositionalConstructorArguments: true, allowContainerElements: allowContainerElements))
        {
            throw new InvalidOperationException(
                $"Unexpected SelectMany projection shape '{projectionBody.GetType().Name}' after successful native binding.");
        }

        // The folded body (the join's shaper substituted in, EF-444) goes through the same reader, so members
        // pair up by index.
        IReadOnlyList<(string MemberName, Expression Value)>? foldedMembers = null;
        if (foldedBody is not null
            && foldedBody.TryGetProjectionMembers(
                out var readFolded, allowPositionalConstructorArguments: true, allowContainerElements: allowContainerElements))
        {
            foldedMembers = readFolded;
        }

        // A container element was staged without its boxing Convert (NativeJoinScopeProjectionBinder), so bind the
        // operand (a whole-entity element then arrives as the join's entity shaper and is rebound by index) and re-box it.
        var isContainer = projectionBody is NewArrayExpression;
        var boundValues = new Expression[members.Count];
        for (var i = 0; i < boundValues.Length; i++)
        {
            var value = members[i].Value;
            var folded = foldedMembers is not null && i < foldedMembers.Count ? foldedMembers[i].Value : null;
            var operand = value;
            if (isContainer)
            {
                operand = NativeProjectionBinder.UnwrapContainerElementBoxing(value);
                folded = folded is null ? null : NativeProjectionBinder.UnwrapContainerElementBoxing(folded);
            }

            var bound = BindResultMember(
                mongoQueryExpression, members[i].MemberName, operand, projectionBindingExpressionVisitor, folded);
            boundValues[i] = ReferenceEquals(operand, value) ? bound : Expression.Convert(bound, value.Type);
        }

        return projectionBody.RebuildProjectionMembers(boundValues);
    }

    // Registers one projection leaf under `alias` and returns an index-based binding (SelectMany-result members, join-scope
    // bare leaves, set-op operands; like BindGroupMember). The DOM shaper reads the value raw by alias.
    private static Expression BindProjectionByAlias(MongoQueryExpression mongoQueryExpression, string alias, Expression valueExpression)
    {
        // A boxed value is read as what it is, and boxed again: `object` has no serializer that would. Null, where there is no value, boxes to null.
        if (valueExpression is UnaryExpression { NodeType: ExpressionType.Convert } boxing
            && boxing.Type == typeof(object)
            && boxing.Operand.Type.IsValueType)
        {
            var type = boxing.Operand.Type;
            return Expression.Convert(
                BindProjectionByAlias(
                    mongoQueryExpression, alias,
                    Nullable.GetUnderlyingType(type) is null
                        ? Expression.Convert(boxing.Operand, typeof(Nullable<>).MakeGenericType(type))
                        : boxing.Operand),
                typeof(object));
        }

        var index = mongoQueryExpression.AddToProjection(valueExpression, alias);
        return RuntimeClock.ReadAsLocalTime(
            valueExpression, new ProjectionBindingExpression(mongoQueryExpression, index, valueExpression.Type));
    }

    // BindProjectionByAlias for join results (EF-444). When the folded leaf (the join's shaper substituted in) is a whole-entity
    // StructuralTypeShaperExpression, rebind its EntityProjectionExpression under this alias; registering the raw leaf would be a
    // scalar alias read that throws "No known serializer for type '<Entity>'". Inert for non-join callers (no folded expression).
    //
    // A whole-entity leaf that is also an Include target arrives wrapped in IncludeExpressions: unwrap, rebind, re-wrap in
    // order, and route through VisitIncludeExpression so the Include's $lookup registration runs (as
    // NativeJoinScopeProjectionBinder.TryBindProjection does); else the raw wrapped leaf would be registered under an alias the
    // native $project never emits, silently misreading it.
    private static Expression BindResultMember(
        MongoQueryExpression mongoQueryExpression, string alias, Expression valueExpression,
        MongoProjectionBindingExpressionVisitor projectionBindingExpressionVisitor, Expression? foldedExpression)
    {
        if (TryBindJoinedClientMember(mongoQueryExpression, alias, valueExpression, out var clientMember))
        {
            return clientMember;
        }

        if (foldedExpression is not null
            && TryBindStructuralValue(mongoQueryExpression, alias, foldedExpression, out var structuralValue))
        {
            return structuralValue;
        }

        if (foldedExpression is not null
            && projectionBindingExpressionVisitor.TryBindJoinedCollection(mongoQueryExpression, foldedExpression, out var collection))
        {
            return collection;
        }

        // Two kinds of Include wrapper can be rebound:
        //  * Collection: NavigationExpression is left as is; its $lookup is registered by MongoProjectionBindingExpressionVisitor
        //    via VisitIncludeExpression below.
        //  * Reference (Set<Order>().Include(o => o.Customer).Select(o => new { o, o.CustomerID }), lowered to a LeftJoin): its
        //    target is the join's Inner side, so its NavigationExpression is rebound by index like the leaf, and so are the Includes
        //    around it (a ThenInclude). NativeJoinScopeProjectionBinder.TryUnwrapIncludes admits only that shape and has staged the
        //    Inner documents into the $project.
        // Anything else falls through to BindProjectionByAlias, which fails loudly rather than yielding
        // silent nulls. Every wrapper is checked before anything is rebound, since AddToProjection mutates.
        if (foldedExpression is not null && AreIncludesRebindable(foldedExpression))
        {
            return RebindIncludes(foldedExpression, alias) is var rebound && rebound is IncludeExpression reboundInclude
                ? projectionBindingExpressionVisitor.VisitIncludeExpression(mongoQueryExpression, reboundInclude)
                : rebound;
        }

        // A construction whose members are all whole-entity shapers (`o1 = new { o2 }`): the binder staged each level whole and
        // gave the wrapper no projection, so rebind each member's shaper by index (alias null: dedup onto the level's entry, the
        // same instance a sibling `o1.o2` leaf reads).
        if (foldedExpression is not null
            && foldedExpression.TryGetProjectionMembers(out var wrapperMembers)
            && wrapperMembers.Count > 0
            && wrapperMembers.All(m => IsRebindableEntityShaper(m.Value)))
        {
            return foldedExpression.RebuildProjectionMembers(
                wrapperMembers.Select(m => RebindEntityShaper(
                    mongoQueryExpression, (StructuralTypeShaperExpression)m.Value, alias: null)).ToArray());
        }

        // A nested wrapped leaf from a join scope was already staged by NativeJoinScopeProjectionBinder.TryBindProjection as a
        // MongoDocumentConstructionExpression; register that, not the raw `new { ... }` (an alias read of an anonymous type
        // would throw). Same lookup as MongoProjectionBindingExpressionVisitor.TryGetNativeDocumentConstructionLeaf so the two
        // can't diverge on admission rules.
        return TryBindDocumentConstruction(mongoQueryExpression, alias, valueExpression, out var boundConstruction)
            ? boundConstruction
            : BindProjectionByAlias(mongoQueryExpression, alias, valueExpression);

        // An owned object is read from the document of its owner, so only the references that are included below it are rebound.
        static bool AreIncludesRebindable(Expression expression, bool isOwned = false)
            => expression is IncludeExpression include
                ? AreIncludesRebindable(include.EntityExpression, isOwned)
                  && (include.Navigation is { IsCollection: true }
                      || AreIncludesRebindable(include.NavigationExpression, IsEmbeddedNavigation(include.Navigation)))
                : isOwned || IsRebindableEntityShaper(expression);

        Expression RebindIncludes(Expression expression, string? entityAlias, bool isOwned = false)
            => expression is IncludeExpression include
                ? include.Update(
                    RebindIncludes(include.EntityExpression, entityAlias, isOwned),
                    include.Navigation is { IsCollection: true }
                        ? include.NavigationExpression
                        : RebindIncludes(include.NavigationExpression, null, IsEmbeddedNavigation(include.Navigation)))
                : isOwned
                    ? expression
                    : RebindEntityShaper(mongoQueryExpression, (StructuralTypeShaperExpression)expression, entityAlias);
    }

    // The read side of what NativeJoinScopeProjectionBinder stages for a whole complex value and for an owned object of a joined entity.
    private static bool TryBindStructuralValue(
        MongoQueryExpression mongoQueryExpression, string alias, Expression foldedExpression, [NotNullWhen(true)] out Expression? bound)
    {
        bound = null;
        var value = NativeJoinScopeProjectionBinder.UnwrapLifting(foldedExpression);
        if (mongoQueryExpression.Select.Projection.FirstOrDefault(p => p.Alias == alias).Expression
            is MongoElementRefExpression { ComplexValue: { } complexProperty })
        {
            // The entity's document is known here. Once the shaper is replaced, all that is left is its type, which another document may share.
            var source = MongoProjectionBindingExpressionVisitor.ResolveJoinedEntities(mongoQueryExpression, value);
            var index = mongoQueryExpression.AddToProjection(value, alias);
            bound = new ComplexValueProjectionExpression(
                new ProjectionBindingExpression(mongoQueryExpression, index, value.Type), complexProperty, source);
        }
        else if (NativeJoinScopeTranslator.TryMatchOwnedReference(
                     foldedExpression,
                     e => IsRebindableEntityShaper(e) ? ((StructuralTypeShaperExpression)e).StructuralType as IEntityType : null,
                     out var owner, out var path))
        {
            var projection = GetEntityProjection(mongoQueryExpression, (StructuralTypeShaperExpression)owner);
            foreach (var navigation in path.SkipLast(1))
            {
                projection = (EntityProjectionExpression)projection.BindNavigation(navigation);
            }

            bound = MongoProjectionBindingExpressionVisitor.ConvertCollection(
                MongoProjectionBindingExpressionVisitor.CreateOwnedNavigationShaper(path[^1], projection), foldedExpression.Type);
        }

        if (bound is not null && bound.Type != foldedExpression.Type)
        {
            bound = Expression.Convert(bound, foldedExpression.Type);
        }

        return bound is not null;
    }

    // A member the shaper constructs over a join scope (NativeJoinScopeProjectionBinder.TryStageClientMember): binds each node that reads the row
    // under the alias it was staged with, and keeps the rest.
    private static bool TryBindJoinedClientMember(
        MongoQueryExpression mongoQueryExpression, string memberName, Expression valueExpression, [NotNullWhen(true)] out Expression? bound)
    {
        bound = mongoQueryExpression.Select.TryGetJoinedClientMember(memberName, out var reads)
            ? new JoinedClientMemberBinder(mongoQueryExpression, reads).Visit(valueExpression)
            : null;
        return bound is not null;
    }

    private sealed class JoinedClientMemberBinder(
        MongoQueryExpression mongoQueryExpression, IReadOnlyDictionary<Expression, string> reads) : System.Linq.Expressions.ExpressionVisitor
    {
        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
            => node is not null && reads.TryGetValue(node, out var alias)
                ? BindProjectionByAlias(mongoQueryExpression, alias, node)
                : MongoProjectionBindingExpressionVisitor.TryBindQueryParameter(node) ?? base.Visit(node);
    }

    // Registers the MongoDocumentConstructionExpression already staged under `alias` (if any) in place of the raw
    // construction, so the shaper reads each member by path rather than alias-reading the whole CLR type.
    private static bool TryBindDocumentConstruction(
        MongoQueryExpression mongoQueryExpression, string alias, Expression valueExpression,
        [NotNullWhen(true)] out Expression? bound)
    {
        if (mongoQueryExpression.Select.TryGetDocumentConstructionProjection(
                alias, valueExpression.Type, out var construction))
        {
            var constructionIndex = mongoQueryExpression.AddToProjection(construction, alias);
            bound = new ProjectionBindingExpression(mongoQueryExpression, constructionIndex, valueExpression.Type);
            return true;
        }

        bound = null;
        return false;
    }

    // An embedded (owned) Include keeps its NavigationExpression as is: its data lives in the leaf's own document.
    private static bool IsEmbeddedNavigation(INavigationBase? navigation)
        => navigation is INavigation { } navigationWithOwnership && navigationWithOwnership.IsEmbedded();

    // Whether BindResultMember can rebind this folded expression by index: a whole-entity
    // StructuralTypeShaperExpression reading a ProjectionBindingExpression.
    private static bool IsRebindableEntityShaper(Expression? expression)
        => expression is StructuralTypeShaperExpression { ValueBufferExpression: ProjectionBindingExpression };

    // Rebinds a folded whole-entity shaper by index over its EntityProjectionExpression, registered under `alias`
    // (or deduplicated onto an existing entry).
    private static Expression RebindEntityShaper(
        MongoQueryExpression mongoQueryExpression, StructuralTypeShaperExpression shaper, string? alias)
    {
        var entityIndex = mongoQueryExpression.AddToProjection(GetEntityProjection(mongoQueryExpression, shaper), alias);

        return shaper.Update(new ProjectionBindingExpression(mongoQueryExpression, entityIndex, typeof(ValueBuffer)));
    }

    private static EntityProjectionExpression GetEntityProjection(
        MongoQueryExpression mongoQueryExpression, StructuralTypeShaperExpression shaper)
    {
        var shaperBinding = (ProjectionBindingExpression)shaper.ValueBufferExpression;
        return shaperBinding.Index is int existingIndex
               && shaperBinding.QueryExpression == mongoQueryExpression
            ? (EntityProjectionExpression)mongoQueryExpression.Projection[existingIndex].Expression
            : (EntityProjectionExpression)mongoQueryExpression.GetMappedProjection(shaperBinding.ProjectionMember!);
    }

    protected override ShapedQueryExpression? TranslateSelectMany(ShapedQueryExpression source, LambdaExpression selector)
        => null;

    protected override ShapedQueryExpression? TranslateSingleOrDefault(ShapedQueryExpression source, LambdaExpression? predicate,
        Type returnType, bool returnDefault)
        => null;

    protected override ShapedQueryExpression? TranslateSkip(ShapedQueryExpression source, Expression count)
        => null;

    protected override ShapedQueryExpression? TranslateSkipWhile(ShapedQueryExpression source, LambdaExpression predicate)
        => null;

    protected override ShapedQueryExpression? TranslateTake(ShapedQueryExpression source, Expression count)
        => null;

    protected override ShapedQueryExpression? TranslateTakeWhile(ShapedQueryExpression source, LambdaExpression predicate)
        => null;

    protected override ShapedQueryExpression? TranslateThenBy(ShapedQueryExpression source, LambdaExpression keySelector,
        bool ascending)
        => null;

    protected override ShapedQueryExpression? TranslateUnion(ShapedQueryExpression source1, ShapedQueryExpression source2)
        => TryTranslateSetOperation(source1, source2, MongoSetOperationKind.Union);

    protected override ShapedQueryExpression? TranslateWhere(ShapedQueryExpression source, LambdaExpression predicate)
        => null;

    #endregion
}
