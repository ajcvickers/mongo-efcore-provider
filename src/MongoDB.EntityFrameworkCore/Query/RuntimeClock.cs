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
using System.Linq.Expressions;
using System.Reflection;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.Query;

/// <summary>
/// Recognizes the clock members (<c>DateTime.Now</c>/<c>UtcNow</c>/<c>Today</c>, <c>DateTimeOffset.Now</c>/<c>UtcNow</c>), which EF leaves in the
/// query and the native translator reads from the server's clock (<c>MongoExpressionTranslator.Clock.cs</c>). Also compiles a closed subtree into a
/// delegate that is evaluated once per execution, because the native template is built once and cached with the compiled query.
/// </summary>
internal static class RuntimeClock
{
    /// <summary>Whether <paramref name="member"/> is a static clock property.</summary>
    public static bool IsClockMember(MemberExpression member)
        => member is { Expression: null, Member: PropertyInfo property }
           && ((property.DeclaringType == typeof(DateTime)
                   && property.Name is nameof(DateTime.Now) or nameof(DateTime.UtcNow) or nameof(DateTime.Today))
               || (property.DeclaringType == typeof(DateTimeOffset)
                   && property.Name is nameof(DateTimeOffset.Now) or nameof(DateTimeOffset.UtcNow)));

    /// <summary>Whether <paramref name="node"/> contains a clock member anywhere.</summary>
    public static bool ContainsClock(Expression node)
    {
        var finder = new ClockFinder();
        finder.Visit(node);
        return finder.Found;
    }

    /// <summary>
    /// Whether <paramref name="node"/> is a local <see cref="DateTime"/> computed from the clock: <c>DateTime.Now</c>, <c>DateTime.Today.AddDays(1)</c>,
    /// <c>DateTimeOffset.UtcNow.LocalDateTime</c>. The server sends the instant, which the reader has to convert back.
    /// </summary>
    public static bool IsLocalDateTime(Expression node)
        => node.Type.UnwrapNullableType() == typeof(DateTime)
           && node switch
           {
               UnaryExpression { NodeType: ExpressionType.Convert } convert => IsLocalDateTime(convert.Operand),
               MemberExpression member when IsClockMember(member) => member.Member.Name != nameof(DateTime.UtcNow),
               MemberExpression { Member.Name: nameof(DateTimeOffset.LocalDateTime), Expression: { } offset } => ContainsClock(offset),
               MemberExpression { Member.Name: nameof(DateTime.Date), Expression: { } date } => IsLocalDateTime(date),
               // The greatest or least of local times is one: `g.Max(x => DateTime.Today)`.
               MethodCallExpression { Method.Name: "Max" or "Min", Object: null, Arguments: [_, { } selector] }
                   => selector.UnwrapLambdaFromQuote() is { } lambda && IsLocalDateTime(lambda.Body),
               MethodCallExpression { Method.Name: nameof(DateTime.ToLocalTime), Object: { } converted } => ContainsClock(converted),
               MethodCallExpression { Method.Name: not nameof(DateTime.ToUniversalTime), Object: { } moved } => IsLocalDateTime(moved),
               BinaryExpression { NodeType: ExpressionType.Coalesce } coalesce => IsLocalDateTime(coalesce.Left) && IsLocalDateTime(coalesce.Right),
               BinaryExpression sum => IsLocalDateTime(sum.Left),
               ConditionalExpression conditional
                   => IsLocalDateTime(conditional.IfTrue) && IsLocalOrNull(conditional.IfFalse)
                      || IsLocalDateTime(conditional.IfFalse) && IsLocalOrNull(conditional.IfTrue),
               _ => false
           };

    private static bool IsLocalOrNull(Expression node)
        => node is ConstantExpression { Value: null } or DefaultExpression || IsLocalDateTime(node);

    /// <summary>
    /// Whether <paramref name="node"/> is a date computed from the clock and nothing else: <c>DateTimeOffset.UtcNow.ToOffset(o)</c>,
    /// <c>DateOnly.FromDateTime(DateTime.Now)</c>. The server computes it whole, so no part of it is left to the reader.
    /// </summary>
    public static bool IsClockDate(Expression node)
        => node.Type.UnwrapNullableType() is var type
           && (type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly))
           && node switch
           {
               MemberExpression member => IsClockMember(member) || (member.Expression is { } receiver && IsClockDate(receiver)),
               UnaryExpression { NodeType: ExpressionType.Convert } convert => IsClockDate(convert.Operand),
               MethodCallExpression { Object: { } receiver } => IsClockDate(receiver),
               MethodCallExpression { Method.Name: nameof(DateOnly.FromDateTime), Arguments: [{ } date] } => IsClockDate(date),
               NewExpression { Arguments: [{ } date] } => IsClockDate(date),
               BinaryExpression { NodeType: ExpressionType.Add or ExpressionType.Subtract } sum => IsClockDate(sum.Left),
               _ => false
           };

    /// <summary>
    /// Reads <paramref name="bound"/>, the value the server sent for <paramref name="leaf"/>, as a local time if that is what the leaf is
    /// (<see cref="IsLocalDateTime"/>). Everything that binds a projected value has to call this.
    /// </summary>
    public static Expression ReadAsLocalTime(Expression leaf, Expression bound)
        => IsLocalDateTime(leaf) ? ToLocalTimeRead(bound) : bound;

    /// <summary>Reads <paramref name="bound"/>, a value the server sent as an instant, as a local time.</summary>
    public static Expression ToLocalTimeRead(Expression bound)
        => Expression.Convert(
            Expression.Call(typeof(RuntimeClock), nameof(ToLocalTime), null, Expression.Convert(bound, typeof(DateTime?))), bound.Type);

    /// <summary>Whether <paramref name="shaper"/> is the result of <see cref="ToLocalTimeRead"/>.</summary>
    public static bool IsReadAsLocalTime(Expression shaper)
        => shaper is UnaryExpression { Operand: MethodCallExpression { Method: { Name: nameof(ToLocalTime) } method } }
           && method.DeclaringType == typeof(RuntimeClock);

    private static DateTime? ToLocalTime(DateTime? instant)
        => instant?.ToLocalTime();

    /// <summary>
    /// Whether the value of <paramref name="node"/> is known before the query is sent: it reads no lambda parameter, no extension node other than
    /// EF query parameters and no clock, and makes no non-deterministic call (<see cref="NonDeterministicCalls"/>).
    /// </summary>
    public static bool IsClosed(Expression node)
        => !ContainsClock(node) && IsClosedOverQueryParametersOnly(node);

    /// <summary>
    /// Compiles <paramref name="node"/> into a delegate over the
    /// execution's query-parameter values. Each EF query parameter is read from the dictionary by name.
    /// </summary>
    public static Func<IReadOnlyDictionary<string, object?>, object?> CompileEvaluator(Expression node)
    {
        var values = Expression.Parameter(typeof(IReadOnlyDictionary<string, object?>), "values");
        var body = new QueryParameterLookupRewriter(values).Visit(node);
        return Expression.Lambda<Func<IReadOnlyDictionary<string, object?>, object?>>(
            Expression.Convert(body, typeof(object)), values).Compile();
    }

    private static bool IsClosedOverQueryParametersOnly(Expression node)
    {
        var finder = new OpenNodeFinder();
        finder.Visit(node);
        return !finder.Found;
    }

    private sealed class ClockFinder : ExpressionVisitor
    {
        public bool Found { get; private set; }

        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
        {
            if (node is null || Found)
                return node;

            // An EF10 QueryParameterExpression is an extension node with nothing to search inside.
            if (node.NodeType == ExpressionType.Extension)
                return node;

            return base.Visit(node);
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (IsClockMember(node))
            {
                Found = true;
                return node;
            }

            return base.VisitMember(node);
        }
    }

    // Finds anything that makes the subtree not evaluable in isolation per execution: a lambda parameter (row data)
    // or an extension node other than an EF query parameter, or a non-deterministic call whose per-row semantics
    // one evaluation would silently replace (EF-255).
    private sealed class OpenNodeFinder : ExpressionVisitor
    {
        public bool Found { get; private set; }

        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
        {
            if (node is null || Found)
                return node;

            if (NativeQueryParameter.TryGetQueryParameterName(node, out _))
                return node;

            if (node is ParameterExpression || node.NodeType == ExpressionType.Extension)
            {
                Found = true;
                return node;
            }

            return base.Visit(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (NonDeterministicCalls.IsNonDeterministic(node))
            {
                Found = true;
                return node;
            }

            return base.VisitMethodCall(node);
        }
    }

    private sealed class QueryParameterLookupRewriter(ParameterExpression values) : ExpressionVisitor
    {
        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
        {
            if (node is not null && NativeQueryParameter.TryGetQueryParameterName(node, out var name))
                return Expression.Convert(Expression.Property(values, "Item", Expression.Constant(name)), node.Type);

            return base.Visit(node);
        }
    }
}
