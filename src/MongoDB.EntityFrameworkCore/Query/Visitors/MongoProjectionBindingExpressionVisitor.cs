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
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.Query.Visitors;

/// <summary>
/// Visits an expression tree translating various types of binding expressions.
/// </summary>
internal sealed partial class MongoProjectionBindingExpressionVisitor : ExpressionVisitor
{
    private readonly Dictionary<ProjectionMember, Expression> _projectionMapping = new();
    private readonly Dictionary<ProjectionMember, Type> _aliasedConstructionMembers = new();
    private readonly Dictionary<ProjectionMember, string> _explicitProjectionAliases = new();
    // The element leaf operands BindClientOperands has bound in this Translate() call, by alias.
    private readonly HashSet<string> _boundElementOperandAliases = new(StringComparer.Ordinal);
    private readonly Stack<ProjectionMember> _projectionMembers = new();
    private readonly Dictionary<ParameterExpression, CollectionShaperExpression> _collectionShaperMapping = new();
    private readonly Stack<INavigation> _includedNavigations = new();

    // Set only while a Translate()/VisitIncludeExpression() call is running.
    private MongoQueryExpression? _currentQueryExpression;

    private MongoQueryExpression QueryExpression
        => _currentQueryExpression ?? throw new InvalidOperationException("No query expression is being translated.");

    // Members a MemberInit's bindings assign; set only while its NewExpression is visited.
    private IReadOnlyCollection<string>? _memberInitBindingNames;

    // Selector body of this Translate() call: lets the bare filtered-count arm tell a bare Count(pred) from one nested
    // in a wrapped projection that declined to Fallback.
    private Expression? _translatedRootExpression;

    /// <summary>
    /// Perform translation of the <paramref name="expression" /> that belongs to the
    /// supplied <paramref name="queryExpression"/>.
    /// </summary>
    /// <param name="queryExpression">The <see cref="MongoQueryExpression"/> the expression being translated belongs to.</param>
    /// <param name="expression">The <see cref="Expression"/> being translated.</param>
    /// <returns>The translated expression tree.</returns>
    public Expression Translate(
        MongoQueryExpression queryExpression,
        Expression expression)
    {
        _currentQueryExpression = queryExpression;
        TranslationFailed = false;
        _projectionMembers.Push(new ProjectionMember());
        _translatedRootExpression = expression;
        _aliasedConstructionMembers.Clear();
        _explicitProjectionAliases.Clear();
        _boundElementOperandAliases.Clear();

        var result = Visit(expression);

        QueryExpression.ReplaceProjectionMapping(_projectionMapping);
        _projectionMapping.Clear();
        QueryExpression.ReplaceAliasedConstructionMembers(_aliasedConstructionMembers);
        _aliasedConstructionMembers.Clear();
        QueryExpression.ReplaceExplicitProjectionAliases(_explicitProjectionAliases);
        _explicitProjectionAliases.Clear();
        _currentQueryExpression = null;
        _translatedRootExpression = null;

        _projectionMembers.Clear();

        return MatchTypes(result, expression.Type);
    }

    /// <summary>
    /// Visits an already re-bound <see cref="IncludeExpression"/> (from <c>BindResultMember</c>) without
    /// <see cref="Translate"/>'s <see cref="MongoQueryExpression.ReplaceProjectionMapping"/> side effect, so the caller's
    /// index-based mapping survives. Only the Include handling in <see cref="VisitExtension"/> is needed.
    /// </summary>
    /// <remarks>
    /// Still seeds <see cref="_projectionMembers"/>: a nested auto-included owned collection reaches
    /// <see cref="TryBindNativeArrayProjection"/>, which assumes a non-empty stack. <see cref="_translatedRootExpression"/>
    /// stays null (readers treat that as a decline); <see cref="_projectionMapping"/> is restored on every return path.
    /// </remarks>
    internal Expression VisitIncludeExpression(MongoQueryExpression queryExpression, IncludeExpression includeExpression)
    {
        var previousQueryExpression = _currentQueryExpression;
        _currentQueryExpression = queryExpression;
        _projectionMembers.Push(new ProjectionMember());
        var projectionMappingKeysBefore = _projectionMapping.Keys.ToList();
        try
        {
            return Visit(includeExpression);
        }
        finally
        {
            foreach (var key in _projectionMapping.Keys.Except(projectionMappingKeysBefore).ToList())
            {
                _projectionMapping.Remove(key);
            }
            _projectionMembers.Pop();
            _currentQueryExpression = previousQueryExpression;
        }
    }

    /// <inheritdoc />
    [return: NotNullIfNotNull(nameof(expression))]
    public override Expression? Visit(Expression? expression)
    {
        switch (expression)
        {
            case null:
                return null;

            // An operator or conditional over element leaves that the binder staged operand by operand (IsClientOperandMember): bind each operand under a
            // member of its own and evaluate the operator in the shaper over them (BindClientOperands).
            case BinaryExpression or UnaryExpression or ConditionalExpression
                when QueryExpression.Select.Route == NativeRoute.Projection
                     && QueryExpression.Select.IsClientOperandMember(GetCurrentProjectionMember().Last?.Name)
                     && NativeProjectionBinder.ClassifyClientOperandNode(expression, selectorParameter: null)
                     == NativeProjectionBinder.ClientOperandNodeKind.Operator:
                return BindClientOperands(expression);

            // A leaf computed from a stored array (`x.Nums[1]`, `x.Nums.Max() + 1`, `x.Nums.Skip(1).ToList()`): the server computes it whole.
            case MethodCallExpression or BinaryExpression or UnaryExpression or MemberExpression or ConditionalExpression
                when QueryExpression.Select.TryGetProjectionLeaf(GetCurrentProjectionMember().Last?.Name, out var arrayValueLeaf)
                     && arrayValueLeaf.Value.Source is { } arrayValueSource
                     && NativeProjectionBinder.ReadsArrayValue(arrayValueLeaf.Value.Expression)
                     && ExpressionEqualityComparer.Instance.Equals(arrayValueSource, expression):
                return BindArrayValueLeaf(expression);

            // `DateTime.Now` and what is computed from it: the server's clock gives the instant, and C# expects the local time.
            case MemberExpression or MethodCallExpression or BinaryExpression or UnaryExpression or ConditionalExpression
                when QueryExpression.Select.Route == NativeRoute.Projection && RuntimeClock.IsLocalDateTime(expression):
                return RuntimeClock.ReadAsLocalTime(expression, BindWholeLeaf(expression));

            // Any other date computed from the clock is what C# expects as it is.
            case MemberExpression or MethodCallExpression or BinaryExpression or UnaryExpression or NewExpression
                when QueryExpression.Select.Route == NativeRoute.Projection && RuntimeClock.IsClockDate(expression):
                return BindWholeLeaf(expression);

            // A row-independent Convert/member-of-constant leaf left on the shaper (HasClientEvaluatedProjectionLeaf,
            // IsRowIndependentLeaf). Nothing is projected for it, so the arms below would bind an alias $project never
            // emits: evaluate in place.
            case UnaryExpression or MemberExpression
                when QueryExpression.Select.Route == NativeRoute.Projection
                     && QueryExpression.Select.HasClientEvaluatedProjectionLeaf
                     && NativeProjectionBinder.IsRowIndependentLeaf(expression, selectorParameter: null):
                return base.Visit(expression);

            // A constructed sub-entity leaf already translated to a MongoDocumentConstructionExpression: register the
            // whole node as one member (recursing would map "Book.Id" to root-level reads, but natively it is under the
            // "Book" alias). Reuses the emit side's result rather than re-deriving it.
            case NewExpression or MemberInitExpression
                when TryGetNativeDocumentConstructionLeaf(expression, out var documentConstructionLeaf):
                {
                    var constructionMember = GetCurrentProjectionMember();
                    _projectionMapping[constructionMember] = documentConstructionLeaf;
                    return new ProjectionBindingExpression(QueryExpression, constructionMember, expression.Type);
                }

            case NewExpression:
            case MemberInitExpression:
            case StructuralTypeShaperExpression:
            case MaterializeCollectionNavigationExpression:
                return base.Visit(expression);

#if EF8 || EF9
            case ParameterExpression parameterExpression:
                if (_collectionShaperMapping.ContainsKey(parameterExpression))
                {
                    return parameterExpression;
                }
                if (parameterExpression.Name?.StartsWith(QueryCompilationContext.QueryParameterPrefix, StringComparison.Ordinal)
                    == true)
                {
                    return Expression.Call(
                        GetParameterValueMethodInfo.MakeGenericMethod(parameterExpression.Type),
                        QueryCompilationContext.QueryContextParameter,
                        Expression.Constant(parameterExpression.Name));
                }

                throw CreateTranslationFailedException(parameterExpression);
#else
            case QueryParameterExpression queryParameter:
                return Expression.Call(
                    GetParameterValueMethodInfo.MakeGenericMethod(queryParameter.Type),
                    QueryCompilationContext.QueryContextParameter,
                    Expression.Constant(queryParameter.Name));

            case ParameterExpression parameterExpression:
                return _collectionShaperMapping.ContainsKey(parameterExpression)
                    ? parameterExpression
                    : throw CreateTranslationFailedException(parameterExpression);
#endif

            case ConstantExpression:
                return expression;

            // Already bound by index while still native: a native SelectMany's element shaper reached again through
            // `.Select(ti => ti.Inner)` over EF's TransparentIdentifier. The Route == Projection guard is load-bearing: a
            // Select after GroupBy/Distinct is also bound by index but already set Route = Fallback, and must be reported
            // unsupported rather than read a stale projection
            // (NativeGroupByTests.Select_after_GroupBy_is_unsupported_and_never_returns_silent_null_data).
            case ProjectionBindingExpression { Index: not null } projectionBindingExpression
                when projectionBindingExpression.QueryExpression == QueryExpression
                     && QueryExpression.Select.Route == NativeRoute.Projection:
                return projectionBindingExpression;

            // A member read inside a client-only body over the whole entity (`new Wrapper(x) { Name = x.name }`): nothing
            // is projected, and a projection binding would read the ProjectionMember name (`Name`, not element name
            // `name`) off the raw document: null. Read off the materialized entity instead (VisitMember). VisitMember
            // null-guards as `T?`, so restore the member's own type for consumers that don't (a conditional test).
            case MemberExpression when QueryExpression.Select.Route == NativeRoute.WholeEntity
                                       && QueryExpression.Select.HasClientWrappedWholeEntityShaper:
                return MatchTypes(base.Visit(expression), expression.Type);

            // Same route, a combinator over such member reads (boxing Convert, `x.I + 1`, a ternary): walk it. The arms
            // below would register the whole node as a binding where nothing was projected: null.
            case UnaryExpression or BinaryExpression or ConditionalExpression
                when QueryExpression.Select.Route == NativeRoute.WholeEntity
                     && QueryExpression.Select.HasClientWrappedWholeEntityShaper:
                return base.Visit(expression);

            // A whole complex value (`c.Address`, `c.Address.Location`, `EF.Property<A>(c, "Address")`, a complex
            // collection): bind it whole and materialize it in the shaper (ComplexTypeMaterializationBuilder), never
            // through a serializer. Not inside a client-wrapped whole-entity body, whose member reads come off the
            // materialized entity (the cases above).
            case MemberExpression or MethodCallExpression
                when !(QueryExpression.Select.Route == NativeRoute.WholeEntity
                       && QueryExpression.Select.HasClientWrappedWholeEntityShaper)
                     && ResolveComplexValueProperty(expression) is { } complexValueProperty:
                return new ComplexValueProjectionExpression(
                    BindWholeLeaf(expression), complexValueProperty, ResolveJoinedEntities(QueryExpression, expression));

            case MemberExpression memberExpression:
                return BindWholeLeaf(memberExpression);

            // Arithmetic leaf: register the whole node as one member (the default walk maps both operands to the same
            // member: (A*B)^2). Route == Projection confines this to projections the binder accepted in full; a mixed
            // shape stays Fallback and goes to the mixed shaper, which can't read a raw BinaryExpression.
            case BinaryExpression binaryExpression
                when NativeProjectionBinder.IsArithmeticLeafShape(binaryExpression)
                     && QueryExpression.Select.Route == NativeRoute.Projection
                     && !NativeCaseMapping.TryMatchClientStringConcat(binaryExpression, out _, out _, out _):
                return BindWholeLeaf(binaryExpression);

            // Numeric-cast leaf: register the whole Convert (the default walk keeps only the operand, and the read side
            // would decode the $toInt/$toLong result with the pre-cast property's serializer). Route == Projection as for
            // arithmetic. The Operand exclusion keeps this disjoint from VisitMember's navigation Convert(shaper, T), and
            // a New/MemberInit operand is an upcast of a DTO whose members the binder binds individually.
            case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked,
                    Operand: not (StructuralTypeShaperExpression or NewExpression or MemberInitExpression) } castExpression
                when QueryExpression.Select.Route == NativeRoute.Projection:
                return BindWholeLeaf(castExpression);

            // String-to-char-sequence leaf (`e.City.ToList()`): register the whole call, else the wrapper is dropped and
            // the shaper gets a string where IEnumerable<char>/List<char>/char[] was expected.
            case MethodCallExpression stringSequenceCall
                when QueryExpression.Select.Route == NativeRoute.Projection
                     && NativeProjectionBinder.IsStringSequenceMaterializationCall(stringSequenceCall):
                return BindWholeLeaf(stringSequenceCall);

            // A ternary over client-only constructions whose test the binder staged as this member's bool leaf
            // (IsClientConditionalLeaf). Evaluate it here: the test binds as that leaf, each branch's row reads bind under
            // the member they were staged for, the rest is row-independent. Read whole, it would go through the
            // constructed type's class map (`Id` vs `_id`).
            case ConditionalExpression clientConditional
                when QueryExpression.Select.Route == NativeRoute.Projection
                     && QueryExpression.Select.IsClientConditionalLeaf(
                         GetCurrentProjectionMember().Last?.Name, clientConditional.Test):
            {
                var boundTest = MatchTypes(Visit(clientConditional.Test), typeof(bool));
                var membersBefore = _projectionMapping.Keys.ToHashSet();
                var boundIfTrue = MatchTypes(Visit(clientConditional.IfTrue), clientConditional.Type);
                var boundIfFalse = MatchTypes(Visit(clientConditional.IfFalse), clientConditional.Type);

                // Take each branch read's alias from the staged read, not the member path; an unstaged registration
                // means the two sides disagree about the shape: fail loudly.
                foreach (var (branchMember, branchRead) in _projectionMapping)
                {
                    if (membersBefore.Contains(branchMember))
                    {
                        continue;
                    }

                    _explicitProjectionAliases[branchMember] =
                        QueryExpression.Select.TryGetClientConditionalReadAlias(branchRead, out var readAlias)
                            ? readAlias
                            : throw new InvalidOperationException(
                                $"Client-evaluated ternary branch read '{branchRead.Print()}' was not staged by the native projection binder.");
                }

                return Expression.Condition(boundTest, boundIfTrue, boundIfFalse, clientConditional.Type);
            }

            // Conditional leaf: register whole (the default walk writes Test/IfTrue/IfFalse to one member).
            case ConditionalExpression when QueryExpression.Select.Route == NativeRoute.Projection:
                return BindWholeLeaf(expression);

            // Reference-collection-nav First/FirstOrDefault leaf, staged as a MongoCorrelatedReducerLeaf at emit time.
            // Nav-expansion puts the member access inside the reducer, so the default walk would try to translate the
            // DbSet root and throw. Register opaquely; the read side needs only the alias ("_lookup_<Nav>.<Member>").
            case MethodCallExpression correlatedReducerCandidate
                when TryGetCorrelatedReducerLeaf(correlatedReducerCandidate, out _):
                return BindWholeLeaf(correlatedReducerCandidate);

            // .AddXxx(amount) leaf, already a MongoDateAddExpression: register whole, else start date and amount write
            // the same member and the alias is typed as the amount.
            case MethodCallExpression dateAddCandidate
                when QueryExpression.Select.Route == NativeRoute.Projection
                     && MongoExpressionTranslator.IsDateAddMethod(dateAddCandidate):
                return BindWholeLeaf(dateAddCandidate);

            // ToLower/ToUpper over a string: $toLower/$toUpper are ASCII-only, so the call always runs client-side over
            // the bound receiver (the binder stages only the receiver), null-propagated; also kept off driver-LINQ
            // push-down (ProjectionAnalyzer.HasCaseMappingProjectedValue).
            case MethodCallExpression caseMappingCall
                when NativeCaseMapping.IsCaseMappingCall(caseMappingCall) || NativeCaseMapping.IsClientStringChainStep(caseMappingCall):
                return NullPropagatingStringCall(caseMappingCall, NullPropagatingReceiver(Visit(caseMappingCall.Object)!));

            // A literal concatenation (and any further step) applied to a case-mapped value runs client-side with it, null propagated.
            case BinaryExpression stringConcat
                when NativeCaseMapping.TryMatchClientStringConcat(stringConcat, out var concatChain, out var concatConstant, out var concatChainIsLeft):
                return NullPropagatingStringConcat(
                    Visit(concatChain)!, concatConstant, concatChainIsLeft, stringConcat.Method!);

            // DateTimeOffset.ToString(...): the driver would render the stored sub-document as BSON JSON (EF-217). Bind
            // the receiver and re-apply the call client-side.
            case MethodCallExpression dateTimeOffsetToString when IsDateTimeOffsetToString(dateTimeOffsetToString):
                return Expression.Call(
                    VisitThroughConversions(dateTimeOffsetToString.Object!), dateTimeOffsetToString.Method,
                    dateTimeOffsetToString.Arguments.Select(a => Visit(a)!));

            // DateTime.ToString(...) leaf: the binder staged only the receiver; re-apply the call client-side (D-TOSTRING).
            // Projection route only; the driver-LINQ fallback still sees the original call.
            case MethodCallExpression dateTimeToString
                when QueryExpression.Select.Route == NativeRoute.Projection
                     && NativeCaseMapping.IsDateTimeToString(dateTimeToString):
                return Expression.Call(
                    VisitThroughConversions(dateTimeToString.Object!), dateTimeToString.Method,
                    dateTimeToString.Arguments.Select(a => Visit(a)!));

            // A type test (`a is Dog`, `!(a is Dog)`, `(a as Dog) == null`) that native $project computes: only its value is
            // read, so the entity it tests is never materialized.
            case TypeBinaryExpression or BinaryExpression or UnaryExpression { NodeType: ExpressionType.Not }
                when IsNativeComputedLeaf(expression) && ExpressionSearch.Contains(expression, IsTypeTest):
                return BindWholeLeaf(expression);

            // A computed string/math/predicate leaf (`x.S.Substring(1, 2)`, `x.S == null`) that native $project computes
            // whole. Bind it as usual (receiver to the alias, call re-applied client-side) so the mixed shaper and
            // driver-LINQ push-down keep working, and wrap it so the native alias reader can read the computed value
            // instead (NativeComputedLeafExpression). Matched structurally against the leaf the emit side staged.
            //
            // Numeric Negate/widening-cast leaves (`-x.A`) join via the emit side's IsNumericComputedLeafShape: the
            // default walk would re-apply Negate over the already-negated server value (+x.A). With Route == Projection a
            // top-level widening Convert is claimed by the numeric-cast case above.
            case MethodCallExpression or UnaryExpression { NodeType: ExpressionType.Not } or BinaryExpression
                when IsNativeComputedLeaf(expression):
            case UnaryExpression
                when NativeProjectionBinder.IsNumericComputedLeafShape(expression) && IsNativeComputedLeaf(expression):
                var computedMember = GetCurrentProjectionMember();
                Expression clientExpression;
                if (IsClientComputedLeaf(expression))
                {
                    // The mixed reader re-evaluates the leaf whole: bound operand by operand each operand would read as
                    // the last one bound, and ToString over a bound Length would dereference a null string.
                    clientExpression = BindWholeLeaf(expression);
                }
                else
                {
                    clientExpression = base.Visit(expression);
                }

                return new NativeComputedLeafExpression(
                    clientExpression, new ProjectionBindingExpression(QueryExpression, computedMember, expression.Type));

            case MethodCallExpression methodCallExpression
                when IsScalarMethodPropertyAccess(methodCallExpression):
                return BindWholeLeaf(methodCallExpression);

            // Computed-arithmetic leaf mixed with a whole entity reference (forces the mixed shaper): register whole, else
            // Age * Score materialises as Score * Score. Limited to simple scalar reads/nested arithmetic
            // (IsSimpleArithmeticLeaf): collection-navigation Sum()/Count() must still decompose so their guards fire.
            case BinaryExpression binaryExpression
                when NativeProjectionBinder.IsArithmeticLeafShape(binaryExpression) && IsSimpleArithmeticLeaf(binaryExpression):
                return BindWholeLeaf(binaryExpression);

            // A computed scalar leaf outside a native projection (`S.IndexOf(T)`, `string.Compare(S, T)`), read only by the
            // mixed reader, which re-evaluates it client-side (TryBindClientComputedLeaf): register whole, else every
            // operand writes to this member and reads as the last one visited. Driver-LINQ push-down is unaffected.
            case BinaryExpression or ConditionalExpression or UnaryExpression or MethodCallExpression
                when QueryExpression.Select.Route != NativeRoute.Projection && IsClientComputedLeaf(expression):
                return BindWholeLeaf(expression);

            default:
                return base.Visit(expression);
        }
    }

    /// <summary>
    /// True when <paramref name="expression"/> is the New/MemberInit <c>NativeProjectionBinder</c> translated into a
    /// <see cref="MongoDocumentConstructionExpression"/> for the current projection member; reads the emit side's result
    /// so the bind side can't admit a shape the emit side declined.
    /// </summary>
    /// <remarks>
    /// Matches on alias + CLR type, not reference equality with <c>OriginalExpression</c>:
    /// <see cref="ReplacingExpressionVisitor"/> has already rebuilt the tree.
    /// </remarks>
    private bool TryGetNativeDocumentConstructionLeaf(
        Expression expression, out MongoDocumentConstructionExpression construction)
    {
        // Shared with BindResultMember via MongoSelectDefinition so the two can't drift.
        var found = QueryExpression.Select.TryGetDocumentConstructionProjection(
            GetCurrentProjectionMember().Last?.Name, expression.Type, out var candidate);
        construction = candidate!;
        return found;
    }

    /// <summary>
    /// True when <paramref name="expression"/> is the current member's reference-collection-nav <c>First</c>/
    /// <c>FirstOrDefault</c> leaf staged by the binder, looked up by alias in
    /// <see cref="MongoQueryExpression.CorrelatedReducerLeaves"/>. <paramref name="leaf"/> is unused by the caller.
    /// </summary>
    private bool TryGetCorrelatedReducerLeaf(Expression expression, [NotNullWhen(true)] out MongoCorrelatedReducerLeaf? leaf)
    {
        leaf = null;

        if (QueryExpression.Select.Route != NativeRoute.Projection)
        {
            return false;
        }

        var memberName = GetCurrentProjectionMember().Last?.Name;
        if (memberName is null)
        {
            return false;
        }

        var alias = QueryExpression.Select.ResolveProjectionAlias(memberName);

        foreach (var candidate in QueryExpression.CorrelatedReducerLeaves)
        {
            if (candidate.Alias == alias)
            {
                leaf = candidate;
                return true;
            }
        }

        return false;
    }

    // `receiver == null ? null : receiver.M(args)` (receiver evaluated once): the form IsClientCaseMapping recognizes.
    internal static Expression NullPropagatingStringCall(MethodCallExpression call, Expression receiver)
    {
        var value = Expression.Variable(typeof(string), "value");
        var nullString = Expression.Constant(null, typeof(string));
        return Expression.Block(
            typeof(string),
            [value],
            Expression.Assign(value, receiver),
            Expression.Condition(
                Expression.Equal(value, nullString), nullString, Expression.Call(value, call.Method, call.Arguments)));
    }

    /// <summary>
    /// True for the client-side case-mapping form <see cref="Visit"/> produces for <c>x.S.ToLower()</c> et al.
    /// </summary>
    internal static bool IsClientCaseMapping(Expression expression)
        => expression is BlockExpression { Result: ConditionalExpression { IfFalse: var applied } }
           && (applied is MethodCallExpression call
               && (NativeCaseMapping.IsCaseMappingCall(call) || NativeCaseMapping.IsClientStringStepMethod(call))
               || applied is BinaryExpression { NodeType: ExpressionType.Add, Method.Name: "Concat" });

    // `receiver == null ? null : receiver + literal` (or `literal + receiver`): the concatenation step of a client string chain.
    internal static Expression NullPropagatingStringConcat(
        Expression receiver, ConstantExpression literal, bool receiverIsLeft, MethodInfo? concat)
    {
        var value = Expression.Variable(typeof(string), "value");
        var nullString = Expression.Constant(null, typeof(string));
        return Expression.Block(
            typeof(string),
            [value],
            Expression.Assign(value, receiver),
            Expression.Condition(
                Expression.Equal(value, nullString),
                nullString,
                receiverIsLeft ? Expression.Add(value, literal, concat) : Expression.Add(literal, value, concat)));
    }

    /// <summary>
    /// Re-applies the client string chain peeled off <paramref name="original"/> down to <paramref name="receiver"/> over <paramref name="boundReceiver"/>:
    /// each case mapping, step and literal concatenation, null propagated.
    /// </summary>
    internal static Expression ReapplyClientStringChain(Expression original, Expression receiver, Expression boundReceiver)
        => original switch
        {
            _ when ReferenceEquals(original, receiver) => boundReceiver,
            UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert
                => convert.Update(ReapplyClientStringChain(convert.Operand, receiver, boundReceiver)),
            MethodCallExpression call when NativeCaseMapping.IsCaseMappingCall(call) || NativeCaseMapping.IsClientStringChainStep(call)
                => NullPropagatingStringCall(call, ReapplyClientStringChain(call.Object!, receiver, boundReceiver)),
            BinaryExpression binary when NativeCaseMapping.TryMatchClientStringConcat(binary, out var chain, out var literal, out var chainIsLeft)
                => NullPropagatingStringConcat(ReapplyClientStringChain(chain, receiver, boundReceiver), literal, chainIsLeft, binary.Method),
            _ => throw new InvalidOperationException(
                $"Unexpected case-mapped projection shape '{original.GetType().Name}'.")
        };

    /// <summary>
    /// True for <c>ToString(...)</c> on a <see cref="DateTimeOffset"/> (or nullable), also through a boxing conversion;
    /// evaluated client-side (see <see cref="Visit"/>) and refused by the EF-to-driver bridge.
    /// </summary>
    internal static bool IsDateTimeOffsetToString(Expression expression)
        => expression is MethodCallExpression { Method.Name: nameof(ToString), Object: { } receiver }
           && IsDateTimeOffsetValue(receiver);

    /// <summary>
    /// True for a string concatenation (<c>+</c> or <c>string.Concat</c>, whose object overloads box each operand) with a
    /// <see cref="DateTimeOffset"/> operand. Native and driver both render it as <c>$toString</c> over the stored
    /// sub-document, yielding BSON JSON (EF-217): the native translator declines and the EF-to-driver bridge throws.
    /// </summary>
    internal static bool IsDateTimeOffsetConcatenation(Expression expression)
        => expression switch
        {
            BinaryExpression { NodeType: ExpressionType.Add } add when add.Type == typeof(string)
                => IsDateTimeOffsetValue(add.Left) || IsDateTimeOffsetValue(add.Right),
            MethodCallExpression { Method: { IsStatic: true, Name: nameof(string.Concat) } method } call
                when method.DeclaringType == typeof(string)
                => call.Arguments.Any(
                    a => IsDateTimeOffsetValue(a) || a is NewArrayExpression array && array.Expressions.Any(IsDateTimeOffsetValue)),
            _ => false
        };

    /// <summary>
    /// True when <paramref name="expression"/>, ignoring conversions (e.g. the boxing Convert of <c>string + object</c>),
    /// is a <see cref="DateTimeOffset"/> or nullable one.
    /// </summary>
    internal static bool IsDateTimeOffsetValue(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert)
        {
            expression = convert.Operand;
        }

        return (Nullable.GetUnderlyingType(expression.Type) ?? expression.Type) == typeof(DateTimeOffset);
    }

    // Binds the innermost operand of a conversion chain and re-applies the conversions, so a boxed DateTimeOffset
    // binds as a typed read rather than an object-typed leaf (which reads the stored sub-document as a BsonDocument).
    private Expression VisitThroughConversions(Expression expression)
        => expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert
            ? convert.Update(VisitThroughConversions(convert.Operand))
            : Visit(expression)!;

    // Null propagation down a client-side chain of string instance calls (`x.S.Trim()` under `.ToUpper()`). A native
    // computed leaf keeps its raw read; only its client form (evaluated by the mixed shaper) is rewritten.
    private static Expression NullPropagatingReceiver(Expression receiver)
        => receiver switch
        {
            NativeComputedLeafExpression computedLeaf
                => new NativeComputedLeafExpression(
                    NullPropagatingReceiver(computedLeaf.ClientExpression), computedLeaf.Binding),
            MethodCallExpression { Object: { Type: var objectType } instance } call
                when objectType == typeof(string) && call.Method.DeclaringType == typeof(string)
                     && call.Type == typeof(string)
                => NullPropagatingStringCall(call, NullPropagatingReceiver(instance)),
            _ => receiver
        };

    private bool IsNativeComputedLeaf(Expression expression)
        => QueryExpression.Select.TryGetProjectionLeaf(GetCurrentProjectionMember().Last?.Name, out var projection)
           && projection.Value.Source is { } source
           && ExpressionEqualityComparer.Instance.Equals(source, expression)
           && projection.Value.Expression is MongoRegexExpression or MongoStringIndexOfExpression or MongoBinaryExpression
               or MongoUnaryExpression or MongoMathExpression or MongoTrimExpression or MongoSubstringExpression
               or MongoReplaceExpression or MongoStringFirstOrLastExpression
               // `x.S.Substring(0, 1) ?? "none"`: the server computes the whole $ifNull, so the client form must not
               // re-apply the left-hand call over the alias (it would answer "n" for a null S).
               or MongoCoalesceExpression
               // `x.S.Length.ToString()` ($toString, null for a null S): re-applying ToString over the alias would read
               // the null as a 0 length and answer "0".
               or MongoConvertExpression
               // A translate-time fold of a computed node (`x.S.ToLower() == "Seattle"` is false): the alias holds
               // the folded value, not the receiver the client form would read.
               or MongoConstantExpression
               // A complex value's null check (`c.Address != null`): the client form would materialize the complex value
               // from the alias, which holds the bool.
               or MongoElementNullCheckExpression
               // `a is Dog`, where Dog has derived types.
               or MongoInExpression;

    private static bool IsTypeTest(Expression expression)
        => expression is TypeBinaryExpression
           || expression is BinaryExpression { NodeType: ExpressionType.Equal or ExpressionType.NotEqual } comparison
           && (IsNullCheckOf(comparison.Left, comparison.Right) || IsNullCheckOf(comparison.Right, comparison.Left));

    private static bool IsNullCheckOf(Expression operand, Expression other)
        => MemberOwnerType.IsDowncast(operand, out _, out _) && other.RemoveConvert() is ConstantExpression { Value: null };

    /// <summary>
    /// True for a computed scalar leaf the mixed reader can re-evaluate client-side over document reads
    /// (<c>TryBindClientComputedLeaf</c> calls this to recognize a leaf registered whole): an operator, conditional,
    /// conversion or string/<see cref="Math"/>/value-type method or member at the root, with at least one property read
    /// and nothing outside <see cref="ClientLeafChecker"/>'s set. A property read itself (or its
    /// <c>Nullable&lt;T&gt;.Value</c>) is not computed: the read side resolves those as field accesses.
    /// </summary>
    internal static bool IsClientComputedLeaf(Expression expression)
        => expression switch
           {
               BinaryExpression or ConditionalExpression or UnaryExpression => true,
               MethodCallExpression call => !IsPropertyRead(call),
               MemberExpression { Member.Name: nameof(Nullable<int>.Value), Expression: { } receiver }
                   when Nullable.GetUnderlyingType(receiver.Type) is not null => false,
               MemberExpression member => !IsPropertyRead(member),
               _ => false
           }
           && ClientLeafChecker.Check(expression, out var hasRead)
           && hasRead;

    // A scalar property read off an entity shaper, directly or through owned reference navigations (`x.O.W`, `EF.Property`).
    private static bool IsPropertyRead(Expression expression)
        => expression switch
        {
            MemberExpression { Expression: { } source } member
                => ResolveReadSource(source) is { } entityType && entityType.FindProperty(member.Member) != null,
            MethodCallExpression call when call.TryGetEFPropertyArguments(out var source, out var name)
                => ResolveReadSource(source) is { } entityType && entityType.FindProperty(name) != null,
            _ => false
        };

    private static bool IsEntityShaperSource(Expression source)
        => source.RemoveConvert() is StructuralTypeShaperExpression;

    /// <summary>
    /// The complex property <paramref name="expression"/> reads whole (single or collection): a member or EF.Property
    /// access, typed as the property, over an entity shaper or a hop chain (<see cref="ResolveHopType"/>); otherwise
    /// <see langword="null"/>.
    /// </summary>
    internal static IComplexProperty? ResolveComplexValueProperty(Expression expression)
        => expression.TryGetMemberOrEFProperty(out var owner, out var name)
           && ResolveHopType(owner)?.FindComplexProperty(name) is { } complexProperty
           && complexProperty.ClrType == expression.Type
            ? complexProperty
            : null;

    // The structural type `source` denotes when it is a hop chain (embedded owned references and single complex
    // properties, member or EF.Property spelling) over an entity shaper; null otherwise.
    private static ITypeBase? ResolveHopType(Expression source)
        => (ITypeBase?)ResolveReadSource(source) ?? ResolveComplexHopType(source);

    // The complex type `source` denotes when it is a chain of single complex-property hops (member or EF.Property
    // spelling, through embedded owned references) over an entity shaper; null otherwise.
    private static IComplexType? ResolveComplexHopType(Expression source)
    {
        source = source.RemoveConvert();
        var (owner, name) = source switch
        {
            MemberExpression { Expression: { } memberOwner } member => (memberOwner, member.Member.Name),
            MethodCallExpression call when call.TryGetEFPropertyArguments(out var callOwner, out var callName) => (callOwner, callName),
            _ => (null, null)
        };
        if (owner == null || name == null)
        {
            return null;
        }

        ITypeBase? ownerType = (ITypeBase?)ResolveReadSource(owner) ?? ResolveComplexHopType(owner);
        return ownerType?.FindComplexProperty(name) is { IsCollection: false } complexProperty
            ? complexProperty.ComplexType
            : null;
    }

    private static IEntityType? ResolveReadSource(Expression source)
    {
        source = source.RemoveConvert();
        if (source is StructuralTypeShaperExpression { StructuralType: IEntityType entityType })
        {
            return entityType;
        }

        var (owner, navigationName) = source switch
        {
            MemberExpression { Expression: { } memberOwner } member => (memberOwner, member.Member.Name),
            MethodCallExpression call when call.TryGetEFPropertyArguments(out var callOwner, out var name) => (callOwner, name),
            _ => (null, null)
        };

        return owner != null && navigationName != null
               && ResolveReadSource(owner)?.FindNavigation(navigationName) is { IsCollection: false } navigation
               && navigation.IsEmbedded()
            ? navigation.TargetEntityType
            : null;
    }

    /// <summary>
    /// The admitted-node set for a client-evaluated leaf: constants, property reads, instance members of strings/value
    /// types, methods of <see cref="string"/>/<see cref="Math"/>/value types, unary conversions/negation/not, binary
    /// operators (no coalesce conversion lambda) and conditionals. Any other node rejects the leaf, so entity/collection
    /// materialization and collection-navigation aggregates keep the normal walk.
    /// </summary>
    private sealed class ClientLeafChecker : ExpressionVisitor
    {
        private bool _hasRead;
        private bool _rejected;

        internal static bool Check(Expression expression, out bool hasRead)
        {
            var checker = new ClientLeafChecker();
            checker.Visit(expression);
            hasRead = checker._hasRead;
            return !checker._rejected;
        }

        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
        {
            if (_rejected || node is null)
            {
                return node;
            }

            if (IsPropertyRead(node))
            {
                _hasRead = true;
                return node;
            }

            switch (node)
            {
                case ConstantExpression:
                case ConditionalExpression:
                case BinaryExpression { NodeType: not ExpressionType.ArrayIndex, Conversion: null }:
                case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.Not
                    or ExpressionType.Negate or ExpressionType.NegateChecked or ExpressionType.UnaryPlus }:
                case MemberExpression { Expression: { } receiver }
                    when receiver.Type == typeof(string) || receiver.Type.IsValueType:
                case MethodCallExpression call
                    when !call.Method.IsGenericMethod
                         && (call.Method.DeclaringType == typeof(string)
                             || call.Method.DeclaringType == typeof(Math)
                             || call.Method.DeclaringType?.IsValueType == true):
                    return base.Visit(node);

                default:
                    _rejected = true;
                    return node;
            }
        }
    }

    private static bool IsSimpleArithmeticLeaf(Expression expression)
    {
        expression = expression.RemoveConvert();

        return expression switch
        {
            ConstantExpression => true,
            MemberExpression => true,
            MethodCallExpression methodCallExpression when methodCallExpression.TryGetEFPropertyArguments(out _, out _) => true,
            BinaryExpression binaryExpression when NativeProjectionBinder.IsArithmeticLeafShape(binaryExpression) =>
                IsSimpleArithmeticLeaf(binaryExpression.Left) && IsSimpleArithmeticLeaf(binaryExpression.Right),
            _ => false,
        };
    }

    /// <inheritdoc />
    protected override Expression VisitExtension(Expression extensionExpression)
    {
        switch (extensionExpression)
        {
            // Whole-root-entity leaf in a native projection ($project emits {"c": "$$ROOT"}). The emit side matches on CLR
            // type + parameter identity, this side on entity type + `Index: null`; an index-bound root shaper only arises
            // for a join's inner entity (incl. self-join) and takes the arm below. Any other mismatch fails loudly: the
            // shaper would look for elements $project never emitted.
            case StructuralTypeShaperExpression nativeRootShaper
                when QueryExpression.Select.Route == NativeRoute.Projection
                     && nativeRootShaper.StructuralType == QueryExpression.CollectionExpression.EntityType
                     && nativeRootShaper.ValueBufferExpression is ProjectionBindingExpression { Index: null } rootBinding:
                {
                    var entityProj = (EntityProjectionExpression)QueryExpression.GetMappedProjection(
                        RequireProjectionMember(rootBinding));
                    var member = GetCurrentProjectionMember();
                    _projectionMapping[member] = entityProj;
                    return nativeRootShaper.Update(
                        new ProjectionBindingExpression(QueryExpression, member, typeof(ValueBuffer)));
                }

            case StructuralTypeShaperExpression structuralTypeShaperExpression:
                {
                    var projectionBindingExpression =
                        (ProjectionBindingExpression)structuralTypeShaperExpression.ValueBufferExpression;

                    EntityProjectionExpression entityProjection;
                    if (projectionBindingExpression.Index is int existingIndex
                        && projectionBindingExpression.QueryExpression == QueryExpression)
                    {
                        // Already bound by index to our query expression (e.g., from join rebinding)
                        entityProjection = (EntityProjectionExpression)QueryExpression.Projection[existingIndex].Expression;
                    }
                    else
                    {
                        entityProjection = (EntityProjectionExpression)QueryExpression.GetMappedProjection(
                            RequireProjectionMember(projectionBindingExpression));
                    }

                    return structuralTypeShaperExpression.Update(
                        new ProjectionBindingExpression(
                            QueryExpression, QueryExpression.AddToProjection(entityProjection), typeof(ValueBuffer)));
                }

            case MaterializeCollectionNavigationExpression materializeCollectionNavigationExpression:
                if (materializeCollectionNavigationExpression.Navigation is INavigation materializedNavigation
                    && TryBindNativeArrayProjection(materializedNavigation, out var arrayShaper))
                {
                    return arrayShaper;
                }

                if (materializeCollectionNavigationExpression.Navigation is INavigation embeddableNavigation
                    && embeddableNavigation.IsEmbedded())
                {
                    var visited = base.Visit(materializeCollectionNavigationExpression.Subquery);

                    // The Select arm above rebuilds an element type with its own embedded navigation as an
                    // IEnumerable<T>-typed Enumerable.Select, failing Expression.New's member-type check. Convert is a no-op
                    // at runtime: the removing visitor later discards this shape for the CollectionShaperExpression.
                    if (visited == null)
                    {
                        return null!;
                    }

                    return visited.Type != materializeCollectionNavigationExpression.Type
                        ? Expression.Convert(visited, materializeCollectionNavigationExpression.Type)
                        : visited!; // a declined subquery propagates as null (see VisitMethodCall)
                }

                return base.VisitExtension(materializeCollectionNavigationExpression);

            case IncludeExpression includeExpression:
                {
                    if (includeExpression.Navigation is not INavigation includableNavigation)
                    {
                        throw new InvalidOperationException(
                            $"Including navigation '{
                                nameof(includeExpression.Navigation)
                            }' is not supported.");
                    }

                    if (!includableNavigation.IsEmbedded() && includableNavigation.IsCollection)
                    {
                        var lookup = new LookupExpression(includableNavigation);

                        // Captured before prefixing: ObjectArrayProjectionExpression's Name must stay plain (the prefix is
                        // $lookup bookkeeping; the read side scopes via ParentAccessExpression, so a prefixed name
                        // double-scopes the path).
                        var plainLookupAlias = lookup.As;

                        // When a LeftJoin restructures the document (_outer/_inner) for a cross-collection reference declaring
                        // entity, the $lookup localField must be prefixed with the inner sub-document path.
                        if (QueryExpression.UsesDriverJoinFields)
                        {
                            var declaringType = includableNavigation.DeclaringEntityType;
                            var rootType = QueryExpression.CollectionExpression.EntityType;
                            if (declaringType == rootType || declaringType.IsOwned())
                            {
                                lookup.PrefixLocalField("_outer");
                                lookup.As = $"_outer.{lookup.As}";
                            }
                            else
                            {
                                lookup.ReadLocalFieldThrough("_inner", QueryExpression.IsJoinedDocumentOptional("_inner"));
                                lookup.As = $"_inner.{lookup.As}";
                            }
                        }
                        else
                        {
                            // Flat multi-lookup mode: chained reference navigations are root-level $lookup+$unwind stages
                            // aliased "_lookup_<Nav>", not _outer/_inner. A trailing collection Include declared on one of
                            // those intermediates needs the "_lookup_<Nav>." prefix on localField and "as".
                            // A collection Include on the inner side of a Join/LeftJoin over a collection navigation isn't
                            // found by the reference-only match below; emitted at root it would match the outer _id and every
                            // collection would come back empty. Nest the $lookup inside the join's sub-pipeline instead, which
                            // also avoids a phantom "_lookup_<Join>" document for an unmatched left-outer row (a key-less
                            // entity instead of null).
                            var isDeclaringDocumentKnown = TryGetDeclaringDocument(includeExpression, out var declaringLookup);
                            if (declaringLookup is { Navigation.IsCollection: true, ForceUnwind: true } declaringJoinLookup)
                            {
                                ExtractNestedIncludePipeline(
                                    includeExpression.NavigationExpression, lookup, includableNavigation.TargetEntityType);

                                // The same Include can be visited once per projection member; nest only once.
                                var nestedLookupDocument = BuildLookupDocument(lookup);
                                if (!declaringJoinLookup.PipelineStages.Contains(nestedLookupDocument))
                                {
                                    declaringJoinLookup.PipelineStages.Add(nestedLookupDocument);
                                }

                                if (declaringJoinLookup.PipelineKind == LookupPipelineKind.None)
                                {
                                    declaringJoinLookup.PipelineKind = LookupPipelineKind.NestedInclude;
                                }

                                return RewriteCollectionIncludeForLookup(includeExpression, includableNavigation, plainLookupAlias);
                            }

                            // The entity says which joined document it is read from. Its type doesn't: several references can have one target,
                            // and a join can have the root's type.
                            var intermediateLookup = declaringLookup;
                            if (!isDeclaringDocumentKnown)
                            {
                                var intermediateMatches = QueryExpression.GetPendingLookups().Where(
                                    l => l.IsCollectionIncludeIntermediateFor(includableNavigation.DeclaringEntityType)).ToList();

                                // Guessing would prefix the wrong "_lookup_<Nav>." path and return wrong results, so fail.
                                if (intermediateMatches.Count > 1)
                                {
                                    throw CreateTranslationFailedException(extensionExpression);
                                }

                                intermediateLookup = intermediateMatches.SingleOrDefault();
                            }

                            if (intermediateLookup != null)
                            {
                                lookup.ReadLocalFieldThrough(intermediateLookup.As, intermediateLookup.PreserveNullAndEmptyArrays);
                                lookup.As = $"{intermediateLookup.As}.{lookup.As}";
                            }
                        }

                        ExtractNestedIncludePipeline(includeExpression.NavigationExpression, lookup, includableNavigation.TargetEntityType);

                        // The Include's navigation can share an alias with a join's lookup (`Include(o => o.Orders).Join(
                        // db.Orders, ...)`). AddLookup keeps the first registration (the join's, $unwind-ed) but the Include
                        // needs the bare array: use a distinct alias. Likewise for a bare Count/LongCount lookup
                        // (IsBareCountSizeSource) when this Include is paged (HasPipeline): it would corrupt the Count's $size; and for a
                        // selected collection, which would lose the elements the Include leaves out.
                        var existingIncompatibleLookup = QueryExpression.GetPendingLookups()
                            .FirstOrDefault(l => l.As == lookup.As
                                && (l.ShouldUnwind
                                    || (l.IsBareCountSizeSource && lookup.HasPipeline)
                                    || (l.IsProjectedCollection && lookup.IsPaged)));
                        var readAlias = plainLookupAlias;
                        if (existingIncompatibleLookup != null)
                        {
                            // Normally "_include", suffixed further if taken; a repeat of this renamed Include keeps sharing it.
                            var renamedAs = QueryExpression.GetUnusedLookupAlias(
                                $"{lookup.As}_include",
                                l => l.RenamedToAvoidJoinCollision && l.Navigation == lookup.Navigation);
                            var renameSuffix = renamedAs[lookup.As.Length..];
                            lookup.As = renamedAs;
                            lookup.RenamedToAvoidJoinCollision = true;
                            readAlias = plainLookupAlias + renameSuffix;
                        }

                        QueryExpression.AddLookup(lookup);
                        return RewriteCollectionIncludeForLookup(includeExpression, includableNavigation, readAlias);
                    }

                    _includedNavigations.Push(includableNavigation);
                    var newIncludeExpression = base.VisitExtension(includeExpression);
                    _includedNavigations.Pop();
                    return newIncludeExpression;
                }
            default:
                throw CreateTranslationFailedException(extensionExpression);
        }
    }

    /// <summary>
    /// The element leaf being visited that the native binder recognized and declined (<see cref="MongoQueryExpression.ElementLeafDeclines"/>),
    /// with the reason, while its subtree is visited; <see langword="null"/> outside one.
    /// </summary>
    private (Expression Leaf, string Reason)? _declinedElementLeaf;

    /// <summary>
    /// EF's "could not be translated" for a node this visitor cannot bind. Inside a declined element leaf it names the leaf and the reason
    /// the native binder recorded (R7), since an element leaf has no driver-LINQ fallback; otherwise it names <paramref name="expression"/>.
    /// </summary>
    private InvalidOperationException CreateTranslationFailedException(Expression expression)
        => _declinedElementLeaf is { } declined
            ? new InvalidOperationException(CoreStrings.TranslationFailedWithDetails(declined.Leaf.Print(), declined.Reason))
            : new InvalidOperationException(CoreStrings.TranslationFailed(expression.Print()));

    /// <inheritdoc />
    protected override Expression VisitMethodCall(MethodCallExpression methodCallExpression)
        // A null result means "not bindable here"; callers (see MatchTypes) substitute a default value.
        => VisitMethodCallOrNull(methodCallExpression)!;

    private Expression? VisitMethodCallOrNull(MethodCallExpression methodCallExpression)
    {
        // An element leaf the native binder declined: visit it as before, but a failure inside it names the reason. The binding itself is
        // unchanged, so this changes no outcome, only the message of a failure.
        if (_declinedElementLeaf is null && QueryExpression.FindElementLeafDecline(methodCallExpression) is { } decline)
        {
            _declinedElementLeaf = decline;
            try
            {
                return VisitMethodCall(methodCallExpression);
            }
            finally
            {
                _declinedElementLeaf = null;
            }
        }

        // A projected element leaf over a cross-document collection (`c.Orders.OrderBy(..).ToList()`, `.FirstOrDefault()`), staged at
        // emit time as a keyed array lookup (NativeProjectionBinder.TryTranslateReferencedElementLeaf). Native route only.
        if (TryBindReferencedElementLeaf(methodCallExpression, out var boundElements))
        {
            return boundElements;
        }

        // A projected cross-collection collection navigation (`Orders = c.Orders.ToList()`) is lowered by EF to
        // ToList(Select(Where(DbSet<Target>(), joinPred), selector)) with no enclosing IncludeExpression: bind it to a
        // CollectionShaperExpression over a dedicated "_lookup_<Nav>" array, mirroring the cross-collection Include path.
        if (TryBindProjectedCollectionNavigation(methodCallExpression, out var boundCollection))
        {
            return boundCollection;
        }

        // An element Select over an owned collection staged as that collection's whole array (the emit side's
        // TryMatchOwnedArraySelectLeaf). A selector that only reads mapped scalar members of the element is evaluated over the
        // stored element documents (OwnedElementStoredSelectExpression): no owned entity is built or tracked, whatever the
        // query's tracking, so it reads the stored values. Any other selector is re-applied over the materialized owned
        // entities (under TrackAll the owner's tracked instances), each member read through its owned property's serializer.
        if (TryBindOwnedElementStoredSelect(methodCallExpression, out var storedSelect))
        {
            return storedSelect;
        }

        if (QueryExpression.Select.Route == NativeRoute.Projection
            && NativeProjectionBinder.TryMatchOwnedArraySelectLeaf(
                methodCallExpression, QueryExpression.CollectionExpression.EntityType,
                out var selectedNavigation, out _, out var elementSelector)
            && TryBindNativeArrayProjection(selectedNavigation, out var selectedArrayShaper))
        {
            var elementType = elementSelector.Parameters[0].Type;
            var resultType = elementSelector.ReturnType;
            var elements = Expression.Convert(selectedArrayShaper, typeof(IEnumerable<>).MakeGenericType(elementType));
            return Expression.Call(
                typeof(Enumerable).GetMethods()
                    .Single(m => m.Name == nameof(Enumerable.ToList)).MakeGenericMethod(resultType),
                Expression.Call(
                    typeof(Enumerable).GetMethods()
                        .Single(m => m.Name == nameof(Enumerable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments().Length == 2)
                        .MakeGenericMethod(elementType, resultType),
                    elements,
                    ReadQueryParametersPerExecution(elementSelector)));
        }

        // A projected cross-collection collection-navigation Count (`c.Orders.Count`) is lowered by EF to
        // Count(Where(DbSet<Target>(), joinPred)) with no enclosing IncludeExpression. Register a "_lookup_<Nav>" $lookup
        // and bind the count as a scalar projection; the EF-to-driver translator rewrites it to { $size: "$_lookup_<Nav>" }.
        if (TryBindProjectedCollectionNavigationCount(methodCallExpression, out var boundCount))
        {
            return boundCount;
        }

        // Owned collection-navigation count leaf in a native projection (`b.Posts.Count`, `Count(pred)`): register the
        // whole call as one member, else the Queryable switch below rebuilds it as a client-side Enumerable.Count over a
        // `Posts` array the native $project dropped. Must run before the fall-through and the switch's
        // Visit(Arguments[0]); kept after TryBindProjectedCollectionNavigationCount as defense-in-depth. Matching is by
        // canonical MethodInfo (see Query/AGENTS.md): this block returns unconditionally, so a false positive would hijack
        // an unrelated member.
        if (QueryExpression.Select.Route == NativeRoute.Projection
            && IsCanonicalCount(methodCallExpression.Method))
        {
            return BindWholeLeaf(methodCallExpression);
        }

        // An aggregate or quantifier over a cross-collection collection navigation (`c.Orders.Any(...)`,
        // `.Sum(o => o.Total)`), which nav-expansion lowers over Where(DbSet<Target>(), joinPredicate). The native binder is
        // authoritative: it already matched the FK correlation and committed the `$lookup` (only then is
        // Route == Projection), so the read side only binds the call as one member. Declined shapes keep failing translation.
        if (QueryExpression.Select.Route == NativeRoute.Projection
            && IsReferencedCollectionAggregateLeaf(methodCallExpression))
        {
            return BindWholeLeaf(methodCallExpression);
        }

        if (methodCallExpression.TryGetEFPropertyArguments(out var source, out var memberName))
        {
            // A scalar read through a hop: `EF.Property<T>(c.Address, "City")`, `EF.Property<T>(EF.Property<A>(c,
            // "Address"), "City")`, over a complex property or an embedded owned reference. It is a whole leaf, as its
            // member spelling (`c.Address.City`) is in Visit; the navigation-only arm below can't bind a scalar. Only a
            // hop: a root scalar (`EF.Property(x, "Name")`) keeps its existing arms. Gated exactly like the member arm:
            // every route except a client-wrapped whole-entity body, whose member reads come off the materialized entity.
            if (!(QueryExpression.Select.Route == NativeRoute.WholeEntity
                  && QueryExpression.Select.HasClientWrappedWholeEntityShaper)
                && !IsEntityShaperSource(source)
                && ResolveHopType(source)?.FindProperty(memberName) != null)
            {
                return BindWholeLeaf(methodCallExpression);
            }

            var visitedSource = Visit(source);

            StructuralTypeShaperExpression? shaperExpression;
            switch (visitedSource)
            {
                case StructuralTypeShaperExpression shaper:
                    shaperExpression = shaper;
                    break;

                case UnaryExpression unaryExpression:
                    shaperExpression = unaryExpression.Operand as StructuralTypeShaperExpression;
                    if (shaperExpression == null || unaryExpression.NodeType != ExpressionType.Convert)
                    {
                        return null!;
                    }

                    break;

                case ParameterExpression parameterExpression:
                    if (!_collectionShaperMapping.TryGetValue(parameterExpression, out var collectionShaper))
                    {
                        return null!;
                    }

                    shaperExpression = (StructuralTypeShaperExpression)collectionShaper.InnerShaper;
                    break;

                default:
                    return null!;
            }

            EntityProjectionExpression innerEntityProjection;
            switch (shaperExpression.ValueBufferExpression)
            {
                // A whole-root-entity leaf is bound by ProjectionMember (Index == null), so resolve via the local
                // mapping; ReplaceProjectionMapping only copies it into the query expression at the end of Translate.
                case ProjectionBindingExpression { Index: null } memberBoundBinding:
                    innerEntityProjection = (EntityProjectionExpression)(
                        _projectionMapping.TryGetValue(RequireProjectionMember(memberBoundBinding), out var localEntityProj)
                            ? localEntityProj
                            : QueryExpression.GetMappedProjection(RequireProjectionMember(memberBoundBinding)));
                    break;

                case ProjectionBindingExpression innerProjectionBindingExpression:
                    innerEntityProjection = (EntityProjectionExpression)QueryExpression.Projection[
                        innerProjectionBindingExpression.Index.Value].Expression;
                    break;

                case UnaryExpression unaryExpression:
                    innerEntityProjection = (EntityProjectionExpression)((UnaryExpression)unaryExpression.Operand).Operand;
                    break;

                default:
                    throw CreateTranslationFailedException(methodCallExpression);
            }

            Expression? navigationProjection;
            var navigation = _includedNavigations.FirstOrDefault(n => n.Name == memberName);
            if (navigation == null)
            {
                navigationProjection = innerEntityProjection.BindMember(memberName, visitedSource.Type, out var propertyBase);
                if (propertyBase is not INavigation projectedNavigation
                    || (!projectedNavigation.IsEmbedded() && !_includedNavigations.Contains(projectedNavigation)))
                {
                    return null!;
                }

                navigation = projectedNavigation;
            }
            else
            {
                navigationProjection = innerEntityProjection.BindNavigation(navigation);
            }

            switch (navigationProjection)
            {
                case EntityProjectionExpression entityProjection:
                    return CreateNullableEntityShaper(navigation.TargetEntityType, entityProjection);

                case ObjectArrayProjectionExpression objectArrayProjectionExpression:
                    {
                        var innerShaperExpression = CreateNullableEntityShaper(
                            navigation.TargetEntityType, objectArrayProjectionExpression.InnerProjection);

                        return new CollectionShaperExpression(
                            objectArrayProjectionExpression,
                            innerShaperExpression,
                            navigation,
                            innerShaperExpression.StructuralType.ClrType);
                    }

                default:
                    throw CreateTranslationFailedException(methodCallExpression);
            }
        }

        var method = methodCallExpression.Method;
        if (method.DeclaringType == typeof(Queryable))
        {
            var genericMethod = method.IsGenericMethod ? method.GetGenericMethodDefinition() : null;
            var visitedSource = Visit(methodCallExpression.Arguments[0]);

            switch (method.Name)
            {
                case nameof(Queryable.AsQueryable)
                    when genericMethod == QueryableMethods.AsQueryable:
                    return visitedSource;

                case nameof(Queryable.Select)
                    when genericMethod == QueryableMethods.Select:
                    if (visitedSource is not CollectionShaperExpression shaper)
                    {
                        return null!;
                    }

                    var lambda = methodCallExpression.Arguments[1].UnwrapLambdaFromQuote();

                    _collectionShaperMapping.Add(lambda.Parameters.Single(), shaper);

                    lambda = Expression.Lambda(Visit(lambda.Body) ?? throw CreateTranslationFailedException(lambda.Body), lambda.Parameters);
                    return Expression.Call(
                        EnumerableMethods.Select.MakeGenericMethod(method.GetGenericArguments()),
                        shaper,
                        lambda);

                // Count/LongCount over a materialized List<T> CollectionShaperExpression: MatchTypes leaves it as-is for an
                // IQueryable<T> parameter, so the fall-through's Update(...) would throw in every mode. Rebuild against the
                // Enumerable equivalent. The decline branches use `break`, not `return null`, which would fold to
                // Expression.Default(int) and silently return 0; `break` re-Visits Arguments[0] (not side-effect-free, see
                // the structural guard below), but no known shape reaches it.
                case nameof(Queryable.Count)
                    when genericMethod == QueryableMethods.CountWithoutPredicate:
                case nameof(Queryable.LongCount)
                    when genericMethod == QueryableMethods.LongCountWithoutPredicate:
                    if (visitedSource is not CollectionShaperExpression countShaper)
                    {
                        break;
                    }

                    return Expression.Call(
                        (method.Name == nameof(Queryable.Count)
                            ? EnumerableMethods.CountWithoutPredicate
                            : EnumerableMethods.LongCountWithoutPredicate)
                        .MakeGenericMethod(method.GetGenericArguments()),
                        countShaper);

                // The same rebuild for bare First/FirstOrDefault/Single/SingleOrDefault/Any (`break` vs `return null` as
                // above); predicated overloads and Sum/Min/Max/Average are out of scope. EF doesn't fuse a trailing member
                // access (`b.Posts.First().Heading` is `b.Posts.Select(o => o.Heading).First()`), so the source may be the
                // rebuilt Enumerable.Select; TryRebuildAsEnumerableSource accepts both but only fires on sources that
                // would otherwise crash.
                case var _
                    when genericMethod != null
                         && BareElementOperatorEnumerableMethods.TryGetValue(genericMethod, out var enumerableMethod):
                    if (!TryRebuildAsEnumerableSource(method, visitedSource, methodCallExpression.Arguments[0], out var elementSource))
                    {
                        break;
                    }

                    return Expression.Call(enumerableMethod.MakeGenericMethod(method.GetGenericArguments()), elementSource);

                // The same rebuild for predicated Count/LongCount (optionally behind an arithmetic/cast spine). A native
                // filtered count is claimed earlier, so only non-native shapes get here. The predicate is deliberately not
                // re-Visited: it runs client-side over materialized instances. Guards, all needed:
                // - ContainsQueryParameter: a captured local stays an unresolved EF query-parameter node and would throw
                //   "must be reducible node" at compile time instead of a clean decline.
                // - IsReachableThroughArithmeticSpine: wrapped projections whose element predicate declined to Fallback
                //   for other reasons (see NativeOwnedCollectionFilteredCountTests) also reach here with a genuine
                //   CollectionShaperExpression; only reachability distinguishes them.
                // - ContainsShaperReference: a bare correlated predicate passes reachability but references the outer
                //   shaper.
                case nameof(Queryable.Count)
                    when genericMethod == QueryableMethods.CountWithPredicate:
                case nameof(Queryable.LongCount)
                    when genericMethod == QueryableMethods.LongCountWithPredicate:
                    if (visitedSource is not CollectionShaperExpression filteredCountShaper
                        || _translatedRootExpression is not { } translatedRoot
                        || !IsReachableThroughArithmeticSpine(translatedRoot, methodCallExpression))
                    {
                        break;
                    }

                    var filteredCountLambda = methodCallExpression.Arguments[1].UnwrapLambdaFromQuote();
                    if (ContainsQueryParameter(filteredCountLambda.Body) || ContainsShaperReference(filteredCountLambda.Body))
                    {
                        break;
                    }

                    return Expression.Call(
                        (method.Name == nameof(Queryable.Count)
                            ? EnumerableMethods.CountWithPredicate
                            : EnumerableMethods.LongCountWithPredicate)
                        .MakeGenericMethod(method.GetGenericArguments()),
                        filteredCountShaper,
                        filteredCountLambda);
            }

            // No case above claimed this Queryable operator. The generic fall-through would crash in every mode once the
            // source is a materialized collection (Update(...) needs an IQueryable<T>, and re-Visiting Arguments[0]
            // re-runs the non-idempotent _collectionShaperMapping.Add). Decline before anything mutates;
            // `return null` would fold to Expression.Default (silent null/empty collection). Keyed on assignability so
            // Skip/ElementAt/Where/... are covered.
            if (visitedSource != null
                && !ReferenceEquals(visitedSource, methodCallExpression.Arguments[0])
                && !method.GetParameters()[0].ParameterType.IsAssignableFrom(visitedSource.Type))
            {
                throw CreateTranslationFailedException(methodCallExpression);
            }
        }

        var newObject = Visit(methodCallExpression.Object);
        var newArguments = new Expression[methodCallExpression.Arguments.Count];
        for (var i = 0; i < newArguments.Length; i++)
        {
            var argument = methodCallExpression.Arguments[i];
            var newArgument = Visit(argument);
            newArguments[i] = MatchTypes(newArgument, argument.Type);
        }

        Expression updatedMethodCallExpression = methodCallExpression.Update(
            newObject != null && methodCallExpression.Object != null ? MatchTypes(newObject, methodCallExpression.Object.Type) : null,
            newArguments);

        if (newObject?.Type.IsNullableType() == true && methodCallExpression.Object?.Type.IsNullableType() == false)
        {
            var nullableReturnType = methodCallExpression.Type.MakeNullable();
            if (!methodCallExpression.Type.IsNullableType())
            {
                updatedMethodCallExpression = Expression.Convert(updatedMethodCallExpression, nullableReturnType);
            }

            return Expression.Condition(
                Expression.Equal(newObject, Expression.Default(newObject.Type)),
                Expression.Constant(null, nullableReturnType),
                updatedMethodCallExpression);
        }

        return updatedMethodCallExpression;
    }

    /// <inheritdoc />
    protected override Expression VisitNew(NewExpression newExpression)
    {
        var memberInitBindingNames = _memberInitBindingNames;
        _memberInitBindingNames = null;
        if (newExpression.Arguments.Count == 0) return newExpression;
        var argumentMembers = newExpression.Members ?? TryGetConstructorArgumentMembers(newExpression, memberInitBindingNames);
        var hasMembers = argumentMembers != null;

        // Without a member per argument, every argument registers under the enclosing member, so two different
        // registrations there would read back as the last one (see AliasedConstructionMembers). Recorded rather than
        // thrown: only the mixed reader reads these, and a pushed-down projection never does.
        var ambientMember = !hasMembers && newExpression.Arguments.Count > 1
                            && QueryExpression.Select.Route != NativeRoute.Projection
            ? GetCurrentProjectionMember()
            : null;
        Expression? firstRegistration = null;

        var newArguments = new Expression[newExpression.Arguments.Count];
        for (var i = 0; i < newArguments.Length; i++)
        {
            var argument = newExpression.Arguments[i];

            if (argumentMembers != null)
            {
                EnterProjectionMember(argumentMembers[i]);
            }

            Expression? registrationBefore = null;
            if (ambientMember != null)
            {
                _projectionMapping.TryGetValue(ambientMember, out registrationBefore);
            }

            var visitedArgument = Visit(argument);

            if (hasMembers)
            {
                ExitProjectionMember();
            }

            if (ambientMember != null
                && _projectionMapping.TryGetValue(ambientMember, out var registration)
                && !ReferenceEquals(registration, registrationBefore))
            {
                if (firstRegistration == null)
                {
                    firstRegistration = registration;
                }
                else if (!ExpressionEqualityComparer.Instance.Equals(firstRegistration, registration))
                {
                    _aliasedConstructionMembers[ambientMember] = newExpression.Type;
                }
            }

            if (visitedArgument == null)
            {
                return null!;
            }

            newArguments[i] = MatchTypes(visitedArgument, argument.Type);
        }

        return newExpression.Update(newArguments);
    }

    // A member-less construction (`new KeyValuePair<string, int>(x.S.ToUpper(), x.T.Length)`) would register every argument
    // under the enclosing member, each reading back as the last one bound. Outside a native projection (only the mixed
    // reader reads these), when every argument is client-evaluable (ClientLeafChecker), bind each under the member its
    // constructor parameter initializes by name; otherwise null. Also null when a wrapping MemberInit assigns one of
    // those members (`new Dto(x.S) { Name = x.T }`): argument and binding would share a member.
    private IReadOnlyList<MemberInfo>? TryGetConstructorArgumentMembers(
        NewExpression newExpression, IReadOnlyCollection<string>? memberInitBindingNames)
        => QueryExpression.Select.Route == NativeRoute.Projection
            ? null
            : TryMatchConstructorArgumentMembers(newExpression, memberInitBindingNames);

    /// <summary>
    /// The members <see cref="VisitNew"/> binds a member-less construction's arguments under outside a native
    /// projection, or <see langword="null"/> when they can't each be bound under a member of their own.
    /// <paramref name="newExpression"/> must already have the selector parameter replaced by the source shaper. Also asked
    /// by <c>TranslateSelect</c>, which routes a positional-ctor projection holding a client case mapping here.
    /// </summary>
    internal static IReadOnlyList<MemberInfo>? TryMatchConstructorArgumentMembers(
        NewExpression newExpression, IReadOnlyCollection<string>? memberInitBindingNames)
    {
        if (newExpression.Constructor is not { } constructor
            || newExpression.Arguments.Count < 2)
        {
            return null;
        }

        var candidates = newExpression.Type.GetMembers(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m is PropertyInfo or FieldInfo)
            .ToList();
        var parameters = constructor.GetParameters();
        var members = new MemberInfo[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            if (!ClientLeafChecker.Check(newExpression.Arguments[i], out _))
            {
                return null;
            }

            var matches = candidates.Where(m => string.Equals(m.Name, parameters[i].Name, StringComparison.OrdinalIgnoreCase))
                .Take(2).ToList();
            if (matches is not [var member]
                || members.Contains(member)
                || memberInitBindingNames?.Contains(member.Name) == true)
            {
                return null;
            }

            members[i] = member;
        }

        return members;
    }

    protected override MemberAssignment VisitMemberAssignment(MemberAssignment memberAssignment)
    {
        EnterProjectionMember(memberAssignment.Member);
        var visitedExpression = Visit(memberAssignment.Expression);
        ExitProjectionMember();

        if (visitedExpression == null)
        {
            return null!;
        }

        return memberAssignment.Update(MatchTypes(visitedExpression, memberAssignment.Expression.Type));
    }

    /// <inheritdoc />
    protected override Expression VisitMemberInit(MemberInitExpression memberInitExpression)
    {
        _memberInitBindingNames = memberInitExpression.Bindings.Select(b => b.Member.Name).ToHashSet();
        Expression? newExpression;
        try
        {
            newExpression = Visit(memberInitExpression.NewExpression);
        }
        finally
        {
            _memberInitBindingNames = null;
        }

        if (newExpression == null)
        {
            return null!;
        }

        var newBindings = new MemberBinding[memberInitExpression.Bindings.Count];
        for (var i = 0; i < newBindings.Length; i++)
        {
            if (memberInitExpression.Bindings[i].BindingType != MemberBindingType.Assignment)
            {
                return null!;
            }

            newBindings[i] = VisitMemberBinding(memberInitExpression.Bindings[i]);

            if (newBindings[i] == null)
            {
                return null!;
            }
        }

        return memberInitExpression.Update((NewExpression)newExpression, newBindings);
    }

    protected override Expression VisitMember(MemberExpression memberExpression)
    {
        var innerExpression = Visit(memberExpression.Expression);

        StructuralTypeShaperExpression? shaperExpression;
        switch (innerExpression)
        {
            case StructuralTypeShaperExpression shaper:
                shaperExpression = shaper;
                break;

            case UnaryExpression unaryExpression:
                shaperExpression = unaryExpression.Operand as StructuralTypeShaperExpression;
                if (shaperExpression == null
                    || unaryExpression.NodeType != ExpressionType.Convert)
                {
                    return NullSafeUpdate(innerExpression);
                }

                break;

            default:
                return NullSafeUpdate(innerExpression);
        }

        EntityProjectionExpression innerEntityProjection;
        switch (shaperExpression.ValueBufferExpression)
        {
            // Same unconditional .Index.Value deref as in VisitMethodCall. Member accesses reach here on one route only:
            // a client-only body over the whole entity (Route == WholeEntity, HasClientWrappedWholeEntityShaper), whose
            // root shaper VisitExtension already bound with an Index. Projection-route leaves (incl. Index: null
            // whole-root leaves) return in Visit's plain MemberExpression arm first. Recheck if another route lets a
            // member access fall through.
            case ProjectionBindingExpression { Index: int innerIndex }:
                innerEntityProjection = (EntityProjectionExpression)QueryExpression.Projection[innerIndex].Expression;
                break;

            case UnaryExpression unaryExpression:
                innerEntityProjection = (EntityProjectionExpression)((UnaryExpression)unaryExpression.Operand).Operand;
                break;

            default:
                throw CreateTranslationFailedException(memberExpression);
        }

        var navigationProjection = innerEntityProjection.BindMember(
            memberExpression.Member, innerExpression.Type, out var propertyBase);

        if (propertyBase is not INavigation navigation || !navigation.IsEmbedded())
        {
            return NullSafeUpdate(innerExpression);
        }

        switch (navigationProjection)
        {
            case EntityProjectionExpression entityProjection:
                return CreateNullableEntityShaper(navigation.TargetEntityType, entityProjection);

            case ObjectArrayProjectionExpression objectArrayProjectionExpression:
                {
                    var innerShaperExpression = CreateNullableEntityShaper(
                        navigation.TargetEntityType, objectArrayProjectionExpression.InnerProjection);

                    return new CollectionShaperExpression(
                        objectArrayProjectionExpression,
                        innerShaperExpression,
                        navigation,
                        innerShaperExpression.StructuralType.ClrType);
                }

            default:
                throw CreateTranslationFailedException(memberExpression);
        }

        Expression NullSafeUpdate(Expression? expression)
        {
            Expression updatedMemberExpression = memberExpression.Update(
                expression != null && memberExpression.Expression != null
                    ? MatchTypes(expression, memberExpression.Expression.Type)
                    : expression);

            if (expression?.Type.IsNullableType() == true)
            {
                var nullableReturnType = memberExpression.Type.MakeNullable();
                if (!memberExpression.Type.IsNullableType())
                {
                    updatedMemberExpression = Expression.Convert(updatedMemberExpression, nullableReturnType);
                }

                updatedMemberExpression = Expression.Condition(
                    Expression.Equal(expression, Expression.Default(expression.Type)),
                    Expression.Constant(null, nullableReturnType),
                    updatedMemberExpression);
            }

            return updatedMemberExpression;
        }
    }


    /// <inheritdoc />
    protected override ElementInit VisitElementInit(ElementInit elementInit)
        => elementInit.Update(elementInit.Arguments.Select(e => MatchTypes(Visit(e), e.Type)));

    /// <inheritdoc />
    protected override Expression VisitNewArray(NewArrayExpression newArrayExpression)
        => newArrayExpression.Update(newArrayExpression.Expressions.Select(e => MatchTypes(Visit(e), e.Type)));

    /// <summary>
    /// Binds an owned entity-collection leaf (<c>Select(b =&gt; new { b.Title, b.Posts })</c>) on the native route,
    /// reading the array from the <c>$project</c> alias. Registers it as one member and returns a
    /// <see cref="CollectionShaperExpression"/> over an <see cref="ArrayAliasProjectionExpression"/>; returns
    /// <see langword="false"/> for any other shape.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The alias isn't stored on the node: <c>ApplyProjection</c> derives it from this <see cref="ProjectionMember"/>, as
    /// <c>NativeProjectionBinder</c> does on the emit side, so both agree.
    /// </para>
    /// <para>
    /// Runs before descending (not in <see cref="VisitMember"/>): visiting the owner shaper calls <c>AddToProjection</c>,
    /// after which <c>ApplyProjection</c> returns early and sibling leaves fail in <c>GetProjectionIndex</c>.
    /// </para>
    /// <para>
    /// Route == Projection is load-bearing: a mixed/fallback shape fetches whole documents and must read the array at
    /// its document path via the <c>ObjectArrayProjectionExpression</c> arm.
    /// </para>
    /// <para>
    /// Admissibility lives in <see cref="NativeTranslation.NativeProjectionBinder.IsNativeArrayProjectionLeaf"/>, shared
    /// with the emit side; disagreement means silent wrong data, so change it only there. A fresh
    /// <see cref="RootReferenceExpression"/> is a safe <c>_projectionBindings</c>/<c>_ownerMappings</c> key because
    /// <see cref="EntityTypedExpression"/> equality is by <see cref="IEntityType"/>.
    /// </para>
    /// </remarks>
    private bool TryBindNativeArrayProjection(
        INavigation? candidateNavigation,
        [NotNullWhen(true)] out Expression? arrayShaper)
    {
        arrayShaper = null;
        if (!TryBindNativeArrayLeaf(candidateNavigation, out var arrayBinding, out var aliasedArray))
        {
            return false;
        }

        var navigation = candidateNavigation!;
        var innerShaper = CreateElementShaperWithOwnedIncludes(navigation.TargetEntityType, aliasedArray.InnerProjection);

        arrayShaper = new CollectionShaperExpression(
            arrayBinding,
            innerShaper,
            navigation,
            navigation.TargetEntityType.ClrType);

        return true;
    }

    /// <summary>
    /// Binds an element <c>Select</c> over a root-declared owned collection (<c>e.Kids.Select(k =&gt; k.W).ToList()</c>) whose selector only reads
    /// mapped scalar members of the element (<see cref="NativeReferencedElementMatcher.ClassifySelector"/>) to an
    /// <see cref="OwnedElementStoredSelectExpression"/>, which builds no owned entity. On the native projection route the array is the leaf the
    /// emit side staged (the same <see cref="NativeProjectionBinder.TryMatchOwnedArraySelectLeaf"/> predicate); on any other route the shaper reads
    /// whole documents and the array is the navigation's own (the mixed shaper, a client-wrapped whole entity). Declines, binding nothing, for
    /// any other selector.
    /// </summary>
    private bool TryBindOwnedElementStoredSelect(MethodCallExpression methodCallExpression, [NotNullWhen(true)] out Expression? result)
    {
        result = null;
        var rootEntityType = QueryExpression.CollectionExpression.EntityType;
        if (!NativeProjectionBinder.TryMatchOwnedArraySelectLeaf(
                methodCallExpression, rootEntityType, out var navigation, out var arraySource, out var selector)
            || NativeReferencedElementMatcher.ClassifySelector(selector, navigation.TargetEntityType) != ElementSelectorKind.ScalarMembersOnly)
        {
            return false;
        }

        if (QueryExpression.Select.Route == NativeRoute.Projection)
        {
            if (!TryBindNativeArrayLeaf(navigation, out var arrayBinding, out _))
            {
                return false;
            }

            result = new OwnedElementStoredSelectExpression(arrayBinding, navigation, ReadQueryParametersPerExecution(selector));
            return true;
        }

        // Whole documents: the array is read at the navigation's document path off the root entity's document. Only over the root entity's own
        // shaper (a lambda parameter receiver is a collection element, which this does not bind), and only for an embedded collection: the
        // navigation arm of VisitMethodCall binds exactly that to a CollectionShaperExpression over an ObjectArrayProjectionExpression
        // (EntityProjectionExpression.BindMember/BindNavigation). Everything here is decided before anything is visited, so a decline leaves the
        // query to the generic Select arm below, as before this binding existed.
        if (arraySource.Arguments[0] is not MethodCallExpression { Arguments: [var receiver, _] }
            || receiver.RemoveConvert() is not StructuralTypeShaperExpression
            || !navigation.IsCollection
            || !navigation.IsEmbedded())
        {
            return false;
        }

        // The same visit the Select arm below makes of its source; it binds the navigation's array and builds the collection shaper, of which only
        // the array is kept. The checks above make any other result impossible; the guard only keeps a future change from binding the wrong array.
        if (Visit(arraySource) is not CollectionShaperExpression { Projection: IArrayProjectionExpression array } shaper
            || shaper.Navigation != navigation)
        {
            throw new InvalidOperationException(
                $"Internal error: an embedded owned collection '{navigation.Name}' did not bind to its array.");
        }

        result = new OwnedElementStoredSelectExpression((Expression)array, navigation, ReadQueryParametersPerExecution(selector));
        return true;
    }

    /// <summary>
    /// Registers an owned entity-collection leaf on the native route as one member, read from the <c>$project</c> alias, and returns the
    /// binding of its array, with no element shaper (see <see cref="TryBindNativeArrayProjection"/>, which builds one over it). Registers
    /// nothing when it returns <see langword="false"/>.
    /// </summary>
    private bool TryBindNativeArrayLeaf(
        INavigation? candidateNavigation,
        [NotNullWhen(true)] out ProjectionBindingExpression? arrayBinding,
        [NotNullWhen(true)] out ArrayAliasProjectionExpression? aliasedArray)
    {
        arrayBinding = null;
        aliasedArray = null;

        // Same ProjectionMember (and alias override) ApplyProjection uses; a bare selector body has no last member,
        // so without the override this is null and the alias-agreement check below fails.
        var arrayProjectionMember = GetCurrentProjectionMember();
        var arrayMemberName = arrayProjectionMember.Last?.Name;
        var arrayAlias = QueryExpression.Select.ResolveProjectionAlias(arrayMemberName);

        if (QueryExpression.Select.Route != NativeRoute.Projection
            || !NativeProjectionBinder.IsNativeArrayProjectionLeaf(
                candidateNavigation,
                QueryExpression.CollectionExpression.EntityType,
                arrayAlias))
        {
            return false;
        }

        aliasedArray = new ArrayAliasProjectionExpression(
            candidateNavigation,
            new RootReferenceExpression(candidateNavigation.DeclaringEntityType));

        _projectionMapping[arrayProjectionMember] = aliasedArray;
        arrayBinding = new ProjectionBindingExpression(QueryExpression, arrayProjectionMember, aliasedArray.Type);
        return true;
    }

    /// <summary>
    /// Binds a projected element leaf over a cross-document collection (<see cref="ReferencedElementShape"/>) to a
    /// <see cref="CollectionShaperExpression"/> over the keyed array the emit side staged, read from the member's own
    /// <c>$project</c> alias; <c>FirstOrDefault</c> takes the first element of that (at most one element) list.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only binds what the emit side accepted: the lookup is found by this member's alias in
    /// <see cref="LookupExpression.ElementLeafAliases"/> (written at the projection binder's commit point), never re-derived from the
    /// tree, so the two sides cannot disagree about admissibility. A leaf the emit side declined finds no lookup and falls through.
    /// </para>
    /// <para>
    /// The shaper has no navigation, so materializing it assigns a plain list and does not fix the elements up into a principal's
    /// own collection (which would leave it holding only the filtered subset). Like <see cref="TryBindNativeArrayProjection"/> it runs
    /// before descending, because visiting the outer shaper calls <c>AddToProjection</c>.
    /// </para>
    /// </remarks>
    private static readonly MethodInfo ElementAtMethod = typeof(Enumerable).GetMethods().Single(
        m => m.Name == nameof(Enumerable.ElementAt) && m.GetParameters() is [_, { ParameterType: var index }] && index == typeof(int));

    private static readonly MethodInfo ElementAtOrDefaultMethod = typeof(Enumerable).GetMethods().Single(
        m => m.Name == nameof(Enumerable.ElementAtOrDefault) && m.GetParameters() is [_, { ParameterType: var index }] && index == typeof(int));

    private bool TryBindReferencedElementLeaf(MethodCallExpression methodCallExpression, [NotNullWhen(true)] out Expression? result)
    {
        result = null;

        if (QueryExpression.Select.Route != NativeRoute.Projection
            || !NativeReferencedElementMatcher.TryMatch(methodCallExpression, out var shape))
        {
            return false;
        }

        // A bare selector body has no last member: the alias override registered for it resolves from a null name.
        var arrayProjectionMember = GetCurrentProjectionMember();
        var arrayAlias = QueryExpression.Select.ResolveProjectionAlias(arrayProjectionMember.Last?.Name);
        if (arrayAlias is null)
            return false;

        var targetType = shape.Root.EntityType;
        var lookup = QueryExpression.GetPendingLookups().FirstOrDefault(
            l => l.IsCorrelatedArraySource
                 && l.TargetEntityType == targetType
                 && l.ElementLeafAliases.Contains(arrayAlias)
                 && LookupExpression.SameElementCount(l.ElementLimit, NativeProjectionBinder.TranslateElementLimit(shape))
                 && LookupExpression.SameElementCount(l.ElementSkip, NativeProjectionBinder.TranslateElementSkip(shape))
                 && l.ElementSkipNegativeIsEmpty == (shape.Terminal == ElementTerminal.ElementAtOrDefault));
        if (lookup is null)
            return false;

        // A selector that only reads scalar members of the element and that the streaming shaper does not fuse (MongoElementSelectorRewriter declined it,
        // e.g. `Rank.ToString()`) is answered from the stored row: the elements are materialized outside the change tracker, so it cannot return an
        // unsaved change to a row the context already tracks, and the leaf tracks nothing.
        var aliasedArray = new ArrayAliasProjectionExpression(
            targetType, new RootReferenceExpression(targetType, arrayProjectionMember), arrayProjectionMember,
            untrackedElements: shape.SelectorKind == ElementSelectorKind.ScalarMembersOnly);
        _projectionMapping[arrayProjectionMember] = aliasedArray;

        var innerShaper = CreateElementShaperWithOwnedIncludes(targetType, aliasedArray.InnerProjection);
        var shapeSelector = shape.Selector is { } matchedSelector ? ReadQueryParametersPerExecution(matchedSelector) : null;
        Expression collection = new CollectionShaperExpression(
            new ProjectionBindingExpression(QueryExpression, arrayProjectionMember, aliasedArray.Type),
            innerShaper,
            navigation: null,
            targetType.ClrType);

        if (!shape.IsList)
        {
            // The terminal runs over the (at most one, or for Single two) materialized entities the lookup kept, so it throws for an empty or
            // ambiguous group as LINQ does. Last read the reversed ordering and ElementAt skipped to its index, so each is the first element.
            var elementType = shapeSelector?.ReturnType ?? targetType.ClrType;
            var elements = shapeSelector is { } elementSelector
                ? Expression.Call(
                    EnumerableMethods.Select.MakeGenericMethod(targetType.ClrType, elementSelector.ReturnType), collection, elementSelector)
                : collection;
            result = shape.Terminal switch
            {
                ElementTerminal.First or ElementTerminal.Last
                    => Expression.Call(EnumerableMethods.FirstWithoutPredicate.MakeGenericMethod(elementType), elements),
                ElementTerminal.FirstOrDefault or ElementTerminal.LastOrDefault
                    => Expression.Call(EnumerableMethods.FirstOrDefaultWithoutPredicate.MakeGenericMethod(elementType), elements),
                ElementTerminal.Single
                    => Expression.Call(EnumerableMethods.SingleWithoutPredicate.MakeGenericMethod(elementType), elements),
                ElementTerminal.SingleOrDefault
                    => Expression.Call(EnumerableMethods.SingleOrDefaultWithoutPredicate.MakeGenericMethod(elementType), elements),
                ElementTerminal.ElementAt
                    => Expression.Call(
                        ElementAtMethod.MakeGenericMethod(elementType), elements, Expression.Constant(0)),
                _ => Expression.Call(
                    ElementAtOrDefaultMethod.MakeGenericMethod(elementType), elements, Expression.Constant(0))
            };
        }
        else if (shapeSelector is { } selector)
        {
            // The selector runs over the materialized entities, as for an element Select over an owned collection.
            result = Expression.Call(
                EnumerableMethods.ToList.MakeGenericMethod(selector.ReturnType),
                Expression.Call(
                    EnumerableMethods.Select.MakeGenericMethod(targetType.ClrType, selector.ReturnType),
                    collection,
                    selector));
        }
        else
        {
            result = collection;
        }

        return true;
    }

    /// <summary>
    /// An element selector as the shaper runs it: each query parameter (a captured value) is read from the query context of this execution
    /// (<see cref="NativeQueryParameter.ReplaceQueryParameters"/>), never baked into the cached shaper. Every consumer of the selector downstream (the DOM
    /// and mixed shapers' stored-value lowering, the streaming cursor's <see cref="MongoElementSelectorRewriter"/>) sees this form.
    /// </summary>
    private static LambdaExpression ReadQueryParametersPerExecution(LambdaExpression selector)
        => Expression.Lambda(
            NativeQueryParameter.ReplaceQueryParameters(selector.Body, QueryCompilationContext.QueryContextParameter), selector.Parameters);

    /// <summary>
    /// The shaper for one element of an alias-addressed owned array: wrapped in an <see cref="IncludeExpression"/> per
    /// eager embedded navigation (recursively), as nav-expansion builds it for a whole owned entity; without them a
    /// nested owned collection would never be populated. Those declared on derived types are included too, as nav-expansion does.
    /// </summary>
    private static Expression CreateElementShaperWithOwnedIncludes(IEntityType elementType, EntityProjectionExpression elementProjection)
    {
        Expression shaper = CreateNullableEntityShaper(elementType, elementProjection);
        foreach (var nested in elementType.GetNavigations().Concat(elementType.GetDerivedNavigations())
                     .Where(n => n.IsEagerLoaded && n.IsEmbedded()))
        {
            shaper = new IncludeExpression(shaper, CreateOwnedNavigationShaper(nested, elementProjection), nested);
        }

        return shaper;
    }

    /// <summary>
    /// The shaper for the owned navigation <paramref name="navigation"/> of the entity read from <paramref name="ownerProjection"/>, with the
    /// owned type's own eager embedded navigations included.
    /// </summary>
    internal static Expression CreateOwnedNavigationShaper(INavigation navigation, EntityProjectionExpression ownerProjection)
        => ownerProjection.BindNavigation(navigation) switch
        {
            ObjectArrayProjectionExpression array => new CollectionShaperExpression(
                array,
                CreateElementShaperWithOwnedIncludes(navigation.TargetEntityType, array.InnerProjection),
                navigation,
                navigation.TargetEntityType.ClrType),
            EntityProjectionExpression reference => CreateElementShaperWithOwnedIncludes(navigation.TargetEntityType, reference),
            _ => throw new InvalidOperationException(
                $"Unable to bind owned navigation '{navigation.Name}' of '{ownerProjection.EntityType.DisplayName()}'.")
        };

    /// <summary>
    /// A nullable shaper for <paramref name="entityType"/> reading its value buffer from <paramref name="projection"/>.
    /// </summary>
    private static StructuralTypeShaperExpression CreateNullableEntityShaper(IEntityType entityType, Expression projection)
        => new(
            entityType,
            Expression.Convert(Expression.Convert(projection, typeof(object)), typeof(ValueBuffer)),
            nullable: true);

    private ProjectionMember GetCurrentProjectionMember()
        => _projectionMembers.Peek();

    /// <summary>
    /// Binds a member the native binder staged operand by operand (<c>NativeProjectionBinder.TryStageClientOperandMember</c>): the operators are rebuilt
    /// for the shaper to evaluate, each operand is bound under a member of its own named by the alias the emit side staged it under (taken from the staged
    /// read, <see cref="MongoSelectDefinition.TryGetClientConditionalReadAlias"/>), so an element leaf binds as a member leaf
    /// (<see cref="TryBindReferencedElementLeaf"/>), and a row-independent operand is evaluated in place. The operand reads happen when the row is read;
    /// an element leaf's terminal (<c>First</c>, ...) is part of the operand and runs only where the rebuilt operator evaluates it, so a conditional
    /// runs only the branch it takes.
    /// </summary>
    private Expression BindClientOperands(Expression node)
    {
        switch (NativeProjectionBinder.ClassifyClientOperandNode(node, selectorParameter: null))
        {
            case NativeProjectionBinder.ClientOperandNodeKind.RowIndependent:
                return MatchTypes(Visit(node), node.Type);

            case NativeProjectionBinder.ClientOperandNodeKind.Operator:
                switch (node)
                {
                    case BinaryExpression binary:
                        return binary.Update(
                            MatchTypes(BindClientOperands(binary.Left), binary.Left.Type),
                            binary.Conversion,
                            MatchTypes(BindClientOperands(binary.Right), binary.Right.Type));
                    case UnaryExpression unary:
                        return unary.Update(MatchTypes(BindClientOperands(unary.Operand), unary.Operand.Type));
                    case ConditionalExpression conditional:
                        return Expression.Condition(
                            MatchTypes(BindClientOperands(conditional.Test), typeof(bool)),
                            MatchTypes(BindClientOperands(conditional.IfTrue), conditional.IfTrue.Type),
                            MatchTypes(BindClientOperands(conditional.IfFalse), conditional.IfFalse.Type),
                            conditional.Type);
                }

                break;

            case var kind:
                // Each occurrence of an element leaf was staged under an alias of its own; a scalar operand read twice shares one.
                var isElementLeaf = kind == NativeProjectionBinder.ClientOperandNodeKind.ElementLeaf;
                if (!QueryExpression.Select.TryGetClientConditionalReadAlias(
                        node, out var alias, isElementLeaf ? _boundElementOperandAliases : null))
                {
                    break;
                }

                if (isElementLeaf)
                    _boundElementOperandAliases.Add(alias);

                // Registered explicitly: two members may read one staged operand, which must not be renamed by AddToProjection's de-dup.
                var operandMember = GetCurrentProjectionMember().Append(new ClientOperandMemberInfo(alias));
                _explicitProjectionAliases[operandMember] = alias;
                _projectionMembers.Push(operandMember);
                try
                {
                    return MatchTypes(Visit(node), node.Type);
                }
                finally
                {
                    _projectionMembers.Pop();
                }
        }

        // The two sides disagree about the shape: fail loudly rather than read a field the pipeline does not emit.
        throw new InvalidOperationException(
            $"Operand '{node.Print()}' of a client-evaluated projection member was not staged by the native projection binder.");
    }

    /// <summary>
    /// The member an operand of a client-evaluated projection member is bound under (<see cref="BindClientOperands"/>): named by the alias the operand is
    /// staged under, so every lookup by member name (<see cref="MongoSelectDefinition.ResolveProjectionAlias"/>) resolves to that alias. Not a member of
    /// any type; two are equal when their names are.
    /// </summary>
    private sealed class ClientOperandMemberInfo(string alias) : MemberInfo
    {
        public override Type? DeclaringType => null;

        public override MemberTypes MemberType => MemberTypes.Custom;

        public override string Name { get; } = alias;

        public override Type? ReflectedType => null;

        public override object[] GetCustomAttributes(bool inherit) => [];

        public override object[] GetCustomAttributes(Type attributeType, bool inherit) => [];

        public override bool IsDefined(Type attributeType, bool inherit) => false;

        public override bool Equals(object? obj) => obj is ClientOperandMemberInfo other && other.Name == Name;

        public override int GetHashCode() => Name.GetHashCode(StringComparison.Ordinal);
    }

    /// <summary>
    /// Registers <paramref name="leaf"/> whole as the current projection member's mapping and returns the binding
    /// that reads it, so the default walk doesn't write each operand to the same member.
    /// </summary>
    private ProjectionBindingExpression BindWholeLeaf(Expression leaf)
    {
        var projectionMember = GetCurrentProjectionMember();
        var value = QueryExpression.Select.Route == NativeRoute.Projection
            ? leaf
            : ResolveJoinedEntities(QueryExpression, leaf);
        if (QueryExpression.Select.EvaluatesProjectionOnClient)
        {
            // The shaper evaluates the selector as it is written, so a result member can read several values (`x.A ? x.B : x.C`). Each has a member of
            // its own: registered under the result member, all of them would read as the last one.
            projectionMember = _projectionMapping.FirstOrDefault(
                    m => m.Key.Last is ClientOperandMemberInfo && ExpressionEqualityComparer.Instance.Equals(m.Value, value)).Key
                ?? projectionMember.Append(new ClientOperandMemberInfo("_cd" + _projectionMapping.Count));
        }

        _projectionMapping[projectionMember] = value;
        return new ProjectionBindingExpression(QueryExpression, projectionMember, leaf.Type);
    }

    // A sequence left as IQueryable<T> (`x.Addresses.Select(a => a.City)` with no ToList) has no serializer of its own type.
    private Expression BindArrayValueLeaf(Expression leaf)
    {
        var binding = BindWholeLeaf(leaf);
        if (!leaf.Type.IsGenericType || leaf.Type.GetGenericTypeDefinition() != typeof(IQueryable<>))
        {
            return binding;
        }

        var elementType = leaf.Type.GetGenericArguments()[0];
        return Expression.Call(
            QueryableMethods.AsQueryable.MakeGenericMethod(elementType),
            new ProjectionBindingExpression(QueryExpression, binding.ProjectionMember!, typeof(IEnumerable<>).MakeGenericType(elementType)));
    }

    internal static Expression ResolveJoinedEntities(MongoQueryExpression queryExpression, Expression expression)
        => new JoinedEntityResolver(queryExpression).Visit(expression);

    /// <summary>
    /// Replaces the shaper of a joined entity with the access to its document. What the shaper is bound to is only known until the projection
    /// is replaced; after that there is just its type, which the root or another joined entity may share.
    /// </summary>
    private sealed class JoinedEntityResolver(MongoQueryExpression queryExpression) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            // EF8 and EF9 read a value of an entity through the Includes of its owned types.
            node = NativeJoinScopeProjectionBinder.RemoveEmbeddedIncludes(node);
            if (node is not StructuralTypeShaperExpression { ValueBufferExpression: ProjectionBindingExpression binding }
                || binding.QueryExpression != queryExpression)
            {
                return node;
            }

            var bound = binding switch
            {
                { Index: { } index } => queryExpression.Projection[index].Expression,
                { ProjectionMember: { } member } => queryExpression.GetMappedProjection(member),
                _ => null
            };

            // An access has the type of the joined collection, which the side of a join may be derived from (`db.Dogs`).
            return bound is EntityProjectionExpression
                { ParentAccessExpression: ObjectAccessExpression { AccessExpression: RootReferenceExpression } access }
                && access.Type.IsAssignableFrom(node.Type)
                && access.Navigation?.IsEmbedded() != true
                    ? access.ConvertIfRequired(node.Type)
                    : node;
        }
    }

    private void EnterProjectionMember(MemberInfo memberInfo)
        => _projectionMembers.Push(_projectionMembers.Peek().Append(memberInfo));

    private void ExitProjectionMember()
        => _projectionMembers.Pop();

    /// <summary>
    /// Decides whether <paramref name="visitedSource"/> (the visited <c>Arguments[0]</c> of a bare <c>Queryable.First</c>/
    /// <c>FirstOrDefault</c>/<c>Single</c>/<c>SingleOrDefault</c>/<c>Any</c>) would crash the generic fall-through, and if
    /// so returns it as the source for the <see cref="Enumerable"/> equivalent.
    /// </summary>
    /// <remarks>
    /// Wider than the Count arm's <c>CollectionShaperExpression</c> check because EF doesn't fuse a trailing member
    /// access into these reducers, so the source is often the rebuilt <c>Enumerable.Select</c>. Returns
    /// <see langword="false"/> when the source is null, unchanged, still assignable to <c>IQueryable&lt;TSource&gt;</c>,
    /// or not assignable to <c>IEnumerable&lt;TSource&gt;</c> (rebuilding would trade a clean decline for an
    /// <see cref="ArgumentException"/>).
    /// </remarks>
    private static bool TryRebuildAsEnumerableSource(
        MethodInfo method, Expression? visitedSource, Expression originalSource, [NotNullWhen(true)] out Expression? enumerableSource)
    {
        enumerableSource = null;

        if (visitedSource is null || ReferenceEquals(visitedSource, originalSource))
        {
            return false;
        }

        if (method.GetParameters()[0].ParameterType.IsAssignableFrom(visitedSource.Type))
        {
            return false;
        }

        var elementType = method.GetGenericArguments()[0];
        if (!typeof(IEnumerable<>).MakeGenericType(elementType).IsAssignableFrom(visitedSource.Type))
        {
            return false;
        }

        enumerableSource = visitedSource;
        return true;
    }

    /// <summary>
    /// True when <paramref name="target"/> (a filtered <c>Count</c>/<c>LongCount</c>) is <paramref name="root"/> itself or
    /// reachable from it through only arithmetic and numeric <c>Convert</c> nodes (the rebuild can't thread a
    /// <see cref="CollectionShaperExpression"/> through anything else). Read-only: no <see cref="Visit"/> calls, so no
    /// double-registration hazard.
    /// </summary>
    private static bool IsReachableThroughArithmeticSpine(Expression? root, MethodCallExpression target)
    {
        if (ReferenceEquals(root, target))
        {
            return true;
        }

        return root switch
        {
            BinaryExpression binary when NativeProjectionBinder.IsArithmeticLeafShape(binary)
                => IsReachableThroughArithmeticSpine(binary.Left, target) || IsReachableThroughArithmeticSpine(binary.Right, target),
            UnaryExpression { NodeType: ExpressionType.Convert } unary
                => IsReachableThroughArithmeticSpine(unary.Operand, target),
            _ => false
        };
    }

    /// <summary>
    /// Whether <paramref name="method"/> is one of the eight canonical <c>Count</c>/<c>LongCount</c> methods, by
    /// reference equality on the generic definition (a false positive at the call site is consequential; see
    /// <c>VisitMethodCall</c>).
    /// </summary>
    private static bool IsCanonicalCount(MethodInfo method)
    {
        if (!method.IsGenericMethod)
        {
            return false;
        }

        var definition = method.GetGenericMethodDefinition();

        return definition == QueryableMethods.CountWithoutPredicate
            || definition == QueryableMethods.LongCountWithoutPredicate
            || definition == QueryableMethods.CountWithPredicate
            || definition == QueryableMethods.LongCountWithPredicate
            || definition == EnumerableMethods.CountWithoutPredicate
            || definition == EnumerableMethods.LongCountWithoutPredicate
            || definition == EnumerableMethods.CountWithPredicate
            || definition == EnumerableMethods.LongCountWithPredicate;
    }

    /// <summary>
    /// Whether <paramref name="expression"/> contains an EF query-parameter node. A captured local in the bare
    /// filtered-count predicate would survive the non-re-Visited rebuild and throw "must be reducible node" at compile time.
    /// </summary>
    private static bool ContainsQueryParameter(Expression expression)
        => ExpressionSearch.Contains(expression, node => NativeQueryParameter.TryGetQueryParameterName(node, out _));

    /// <summary>
    /// Whether <paramref name="expression"/> contains a shaper node. A bare correlated predicate
    /// (<c>b.Posts.Count(p => p.Title == b.Title)</c>) passes the reachability check, but <c>b</c> has become a shaper
    /// that would survive the non-re-Visited rebuild and fail with a confusing <c>KeyNotFoundException</c>.
    /// </summary>
    private static bool ContainsShaperReference(Expression expression)
        => ExpressionSearch.Contains(
            expression, node => node is StructuralTypeShaperExpression or ProjectionBindingExpression or EntityProjectionExpression);

    /// <summary>
    /// Checks whether a method call expression represents a scalar property access that should
    /// be stored in the projection mapping (like <see cref="MemberExpression"/>), rather than
    /// being fully visited. This covers <c>EF.Property</c> (for non-navigation properties) and
    /// <c>Mql.Field</c> calls.
    /// </summary>
    private static bool IsScalarMethodPropertyAccess(MethodCallExpression methodCallExpression)
    {
        if (methodCallExpression.TryGetEFPropertyArguments(out var source, out var memberName))
        {
            // The selector parameter is already a shaper, possibly Convert-wrapped when EF.Property's receiver is an
            // unconstrained generic type (Select_Property_when_shadow_unconstrained_generic_method); without RemoveConvert()
            // the call isn't registered as a leaf and silently returns null. No Route guard, deliberately: the read side
            // (TryResolveFieldAccess) also unwraps Convert on every route, so gating here would make the sides disagree.
            if (source.RemoveConvert() is StructuralTypeShaperExpression { StructuralType: IEntityType entityType })
            {
                // A navigation declared by a derived type is reached through a Convert to it, which RemoveConvert dropped.
                var declaringType = entityType.GetDerivedTypesInclusive().FirstOrDefault(t => t.ClrType == source.Type) ?? entityType;
                var navigation = declaringType.FindNavigation(memberName);
                return navigation == null || !navigation.IsEmbedded();
            }

            return false;
        }

        if (methodCallExpression.Method is { Name: "Field", DeclaringType.FullName: "MongoDB.Driver.Mql" })
        {
            return true;
        }

        return false;
    }

    // A null `expression` is always a failed visit of a non-null node (every caller passes Visit(node) for a node that
    // exists; the static-call receiver is guarded at the call site), never a legitimately-null value: a null constant
    // or parameter visits to itself. So it is recorded as a failure (TranslationFailed) and the caller declines; the
    // Default stand-in keeps the tree well-typed but is never executed as a native read.
    private Expression MatchTypes(
        Expression? expression,
        Type targetType)
    {
        if (expression == null)
        {
            TranslationFailed = true;
            return Expression.Default(targetType);
        }

        return targetType != expression.Type && targetType.TryGetItemType() == null
            ? Expression.Convert(expression, targetType)
            : expression;
    }

    /// <summary>
    /// Set by the last <see cref="Translate"/> when some node of the selector could not be bound (a binder arm returned
    /// <see langword="null"/>) and was replaced by a <c>default(T)</c> stand-in. The caller must decline the native
    /// route: executing that shaper natively would silently read <c>default</c> (null rows).
    /// </summary>
    internal bool TranslationFailed { get; private set; }

    // A ProjectionBindingExpression with no Index is bound by its ProjectionMember. When a binding has neither (the joins
    // pinned by EF-X521 and EF-X531), the null member used to reach a dictionary lookup and fail with an ArgumentNullException
    // for 'key'; keep throwing that.
    private static ProjectionMember RequireProjectionMember(ProjectionBindingExpression binding)
        => binding.ProjectionMember ?? throw new ArgumentNullException("key");

    /// <summary>
    /// Bare Queryable element operators the Queryable switch rebuilds against a materialized collection, mapped to their
    /// Enumerable equivalents.
    /// </summary>
    private static readonly Dictionary<MethodInfo, MethodInfo> BareElementOperatorEnumerableMethods = new()
    {
        [QueryableMethods.FirstWithoutPredicate] = EnumerableMethods.FirstWithoutPredicate,
        [QueryableMethods.FirstOrDefaultWithoutPredicate] = EnumerableMethods.FirstOrDefaultWithoutPredicate,
        [QueryableMethods.SingleWithoutPredicate] = EnumerableMethods.SingleWithoutPredicate,
        [QueryableMethods.SingleOrDefaultWithoutPredicate] = EnumerableMethods.SingleOrDefaultWithoutPredicate,
        [QueryableMethods.AnyWithoutPredicate] = EnumerableMethods.AnyWithoutPredicate,
    };

    /// <summary>The value of a query parameter as the shaper reads it, or <see langword="null"/> if <paramref name="node"/> isn't one.</summary>
    internal static Expression? TryBindQueryParameter(Expression? node)
        => node is not null && NativeQueryParameter.TryGetQueryParameterName(node, out var name)
            ? Expression.Call(
                GetParameterValueMethodInfo.MakeGenericMethod(node.Type),
                QueryCompilationContext.QueryContextParameter,
                Expression.Constant(name))
            : null;

    private static readonly MethodInfo GetParameterValueMethodInfo
        = typeof(MongoProjectionBindingExpressionVisitor)
            .GetTypeInfo().GetDeclaredMethod(nameof(GetParameterValue))
          ?? throw new InvalidOperationException($"Method '{nameof(GetParameterValue)}' not found.");

#if EF8 || EF9
    private static T? GetParameterValue<T>(
        QueryContext queryContext,
        string parameterName)
        => (T?)queryContext.ParameterValues[parameterName];
#else
    private static T? GetParameterValue<T>(
        QueryContext queryContext,
        string parameterName)
        => (T?)queryContext.Parameters[parameterName];
#endif
}
