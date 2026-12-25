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
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.Query.Visitors;

/// <summary>
/// Replaces each largest subexpression that depends on query parameters only, such as <c>customer.Address.City</c> or
/// <c>filter.From.Date</c> in a compiled query, with an EF runtime parameter that is evaluated once per execution.
/// </summary>
/// <remarks>
/// EF Core does this itself for an ordinary query, where it knows the values before it compiles the query. In a compiled query
/// (<c>EF.CompileQuery</c>) it only knows the parameter, and leaves everything the query computes from it in the tree.
/// <para>
/// A value behind a check of a parameter is only evaluated if the check allows it, as in C#: <c>c.Address == null || x.City == c.Address.City</c>
/// does not throw for a customer without an address. Without such a check it throws, as the ordinary query does. A check of the row
/// (<c>x.IsActive &amp;&amp; x.City == c.Address.City</c>) can't prevent that, because the value is evaluated before there are rows.
/// </para>
/// </remarks>
internal sealed class ParameterExpressionEvaluatingVisitor : ExpressionVisitor
{
    private readonly QueryCompilationContext _queryCompilationContext;
    private readonly HashSet<Expression> _evaluatable;
    private readonly Dictionary<Expression, Expression> _parameters = new(ExpressionEqualityComparer.Instance);

    // Whether C# would evaluate the node being visited, in terms of query parameters only; null when it always would.
    private Expression? _condition;

    // Whether the node being visited is what a lambda returns, as opposed to a value used to compute that.
    private bool _isResult;

    // Whether the node being visited is an operand of a binary operator.
    private bool _isOperand;

    private ParameterExpressionEvaluatingVisitor(QueryCompilationContext queryCompilationContext, HashSet<Expression> evaluatable)
    {
        _queryCompilationContext = queryCompilationContext;
        _evaluatable = evaluatable;
    }

    public static Expression Evaluate(
        Expression query, QueryCompilationContext queryCompilationContext, IEvaluatableExpressionFilter evaluatableExpressionFilter)
    {
        query = new PropertyMethodRewriter(queryCompilationContext.Model).Visit(query);
        var evaluatable = EvaluatableExpressionFinder.Find(query, queryCompilationContext.Model, evaluatableExpressionFilter);

        return evaluatable.Count == 0
            ? query
            : new ParameterExpressionEvaluatingVisitor(queryCompilationContext, evaluatable).Visit(query);
    }

    /// <inheritdoc />
    [return: NotNullIfNotNull(nameof(node))]
    public override Expression? Visit(Expression? node)
    {
        if (node is null)
            return null;

        if (_evaluatable.Contains(node) && !IsTranslatedByParts(node))
            return CreateParameter(node);

        var (isResult, isOperand) = (_isResult, _isOperand);
        _isOperand = node is BinaryExpression;
        _isResult = node is LambdaExpression
                    || (isResult && node is NewExpression or MemberInitExpression or ConditionalExpression
                        or { NodeType: ExpressionType.Convert });
        try
        {
            return base.Visit(node);
        }
        finally
        {
            (_isResult, _isOperand) = (isResult, isOperand);
        }
    }

    // These must keep their NewExpression, so only its arguments can become parameters.
    /// <inheritdoc />
    protected override Expression VisitMemberInit(MemberInitExpression node)
        => node.Update((NewExpression)VisitNew(node.NewExpression), Visit(node.Bindings, VisitMemberBinding));

    /// <inheritdoc />
    protected override Expression VisitListInit(ListInitExpression node)
        => node.Update((NewExpression)VisitNew(node.NewExpression), Visit(node.Initializers, VisitElementInit));

    /// <inheritdoc />
    protected override Expression VisitBinary(BinaryExpression node)
    {
        var conditions = node.NodeType switch
        {
            ExpressionType.AndAlso => ConditionsIn(node.Left, value: true),
            ExpressionType.OrElse => ConditionsIn(node.Left, value: false),
            ExpressionType.Coalesce when DependsOnParametersOnly(node.Left)
                => [Expression.Equal(node.Left, Expression.Constant(null, node.Left.Type))],
            _ => []
        };

        return node.Update(Visit(node.Left), node.Conversion, VisitWhen(conditions, node.Right));
    }

    /// <inheritdoc />
    protected override Expression VisitConditional(ConditionalExpression node)
        => node.Update(
            Visit(node.Test),
            VisitWhen(ConditionsIn(node.Test, value: true), node.IfTrue),
            VisitWhen(ConditionsIn(node.Test, value: false), node.IfFalse));

    /// <summary>
    /// What <paramref name="test"/> having the given <paramref name="value"/> says about the parameters, in evaluation order. For
    /// <c>c != null &amp;&amp; x.IsActive</c> to be true, <c>c != null</c> has to be. For it to be false, nothing has to be.
    /// </summary>
    private IEnumerable<Expression> ConditionsIn(Expression test, bool value)
    {
        if (test.Type != typeof(bool))
            return [];

        if (DependsOnParametersOnly(test))
            return [value ? test : Expression.Not(test)];

        return test switch
        {
            UnaryExpression { NodeType: ExpressionType.Not } not => ConditionsIn(not.Operand, !value),
            BinaryExpression { NodeType: ExpressionType.AndAlso } both when value
                => ConditionsIn(both.Left, value).Concat(ConditionsIn(both.Right, value)),
            BinaryExpression { NodeType: ExpressionType.OrElse } either when !value
                => ConditionsIn(either.Left, value).Concat(ConditionsIn(either.Right, value)),
            _ => []
        };
    }

    private Expression VisitWhen(IEnumerable<Expression> conditions, Expression node)
    {
        var enclosing = _condition;
        _condition = conditions.Aggregate(enclosing, (all, next) => all is null ? next : Expression.AndAlso(all, next));
        try
        {
            return Visit(node);
        }
        finally
        {
            _condition = enclosing;
        }
    }

    // The items of an inline array are compared one by one, and each can be a parameter. An object that a lambda returns is a projection or
    // a key: its shape is part of the query, and only the values in it are evaluated.
    private bool IsTranslatedByParts(Expression node)
        => node is LambdaExpression or NewArrayExpression or NewExpression { Members: not null }
           || IsPreservedConversion(node)
           || (_isResult && node is NewExpression or MemberInitExpression or ListInitExpression
               && node.Type.Assembly != typeof(object).Assembly);

    // C# adds these conversions to call Equals(object) and HasFlag(Enum), and to compare or combine enums. The translators look at the type
    // below them. Elsewhere a converted enum is just a number, as in Take((int)o.Size).
    private bool IsPreservedConversion(Expression node)
        => node is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Method: null } convert
           && (convert.Type == typeof(object) || convert.Type == typeof(Enum) || convert.Type == typeof(ValueType)
               || (_isOperand && convert.Operand.Type.UnwrapNullableType().IsEnum));

    // A bare query parameter is not in the set, because there is nothing to evaluate.
    private bool DependsOnParametersOnly(Expression node)
        => _evaluatable.Contains(node) || NativeQueryParameter.TryGetQueryParameterName(node, out _);

    private Expression CreateParameter(Expression node)
    {
        var value = _condition is null
            ? node
            : Expression.Condition(_condition, node, Expression.Default(node.Type));

        // One value used twice stays one parameter: a grouping key, for example, is recognized by comparing expressions.
        if (!_parameters.TryGetValue(value, out var parameter))
        {
            // CreateSyntheticName can't collide with a name EF derives from a variable.
            parameter = _queryCompilationContext.RegisterRuntimeParameter(
                NativeQueryParameter.CreateSyntheticName("evaluated", _parameters.Count),
                Expression.Lambda(
                    QueryParameterLocalizer.Localize(value, QueryCompilationContext.QueryContextParameter),
                    QueryCompilationContext.QueryContextParameter));
            _parameters.Add(value, parameter);
        }

        return parameter;
    }

    /// <summary>
    /// Reads the query parameters of an expression into variables first. The value can be a lazy sequence (<c>names.Where(n => n != excluded)</c>)
    /// that is enumerated later, when its lambda can't read the query context anymore.
    /// </summary>
    private sealed class QueryParameterLocalizer : ExpressionVisitor
    {
        private readonly Dictionary<string, (ParameterExpression Variable, Expression Parameter)> _locals = [];

        public static Expression Localize(Expression value, ParameterExpression queryContext)
        {
            var localizer = new QueryParameterLocalizer();
            var body = localizer.Visit(value);
            var locals = localizer._locals.Values;

            return Expression.Block(
                locals.Select(l => l.Variable),
                locals.Select(l => (Expression)Expression.Assign(
                    l.Variable, NativeQueryParameter.ReplaceQueryParameters(l.Parameter, queryContext))).Append(body));
        }

        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
        {
            if (node is null || !NativeQueryParameter.TryGetQueryParameterName(node, out var name))
                return base.Visit(node);

            if (!_locals.TryGetValue(name, out var local))
                _locals.Add(name, local = (Expression.Variable(node.Type, "value"), node));

            return local.Variable;
        }
    }

    /// <summary>
    /// Replaces <c>EF.Property(customer, "Name")</c>, where <c>customer</c> comes from a query parameter, with the member itself.
    /// A shadow property has no member, and its value is not in the object.
    /// </summary>
    private sealed class PropertyMethodRewriter(IModel model) : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var visited = base.VisitMethodCall(node);

            return visited is MethodCallExpression { Arguments: [var instance, ConstantExpression { Value: string name }] } call
                   && call.Method.IsEFPropertyMethod()
                   && IsReadFromQueryParameter(instance)
                   && FindMember(StripConvert(instance), name) is { } member
                   && member.Type == call.Type
                ? member
                : visited;
        }

        private MemberExpression? FindMember(Expression instance, string name)
            => model.FindEntityType(instance.Type) is { } entityType
               && ((IReadOnlyPropertyBase?)entityType.FindProperty(name) ?? entityType.FindNavigation(name)) is { } property
               && (property.PropertyInfo ?? (MemberInfo?)property.FieldInfo) is { } member
               && !property.IsIndexerProperty()
                ? Expression.MakeMemberAccess(instance, member)
                : null;

        private static bool IsReadFromQueryParameter(Expression node)
        {
            while (true)
            {
                node = StripConvert(node);
                if (node is not MemberExpression { Expression: { } instance })
                    return NativeQueryParameter.TryGetQueryParameterName(node, out _);

                node = instance;
            }
        }

        private static Expression StripConvert(Expression node)
        {
            while (node is UnaryExpression { NodeType: ExpressionType.Convert, Method: null } convert
                   && convert.Type.IsAssignableFrom(convert.Operand.Type))
            {
                node = convert.Operand;
            }

            return node;
        }
    }

    /// <summary>
    /// Finds the expressions that compute something from at least one query parameter and from nothing that belongs to a row.
    /// </summary>
    private sealed class EvaluatableExpressionFinder(IModel model, IEvaluatableExpressionFilter filter) : ExpressionVisitor
    {
        private readonly HashSet<Expression> _found = new(ReferenceEqualityComparer.Instance);

        // What is known about the subtree being visited.
        private bool _canEvaluate = true;
        private bool _readsQueryParameter;
        private bool _computes;
        private HashSet<ParameterExpression> _freeVariables = [];

        public static HashSet<Expression> Find(Expression query, IModel model, IEvaluatableExpressionFilter filter)
        {
            var finder = new EvaluatableExpressionFinder(model, filter);
            finder.Visit(query);
            return finder._found;
        }

        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
        {
            if (node is null)
                return null;

            var (canEvaluate, readsQueryParameter, computes, freeVariables)
                = (_canEvaluate, _readsQueryParameter, _computes, _freeVariables);
            (_canEvaluate, _readsQueryParameter, _computes, _freeVariables) = (true, false, false, []);

            if (NativeQueryParameter.TryGetQueryParameterName(node, out _))
            {
                _readsQueryParameter = true;
            }
            else if (node is ParameterExpression variable)
            {
                _freeVariables.Add(variable);
            }
            else if (node.NodeType == ExpressionType.Extension)
            {
                _canEvaluate = false;
                base.Visit(node);
            }
            else
            {
                base.Visit(node);
                if (node is LambdaExpression lambda)
                    _freeVariables.ExceptWith(lambda.Parameters);

                _canEvaluate = _canEvaluate && CanEvaluate(node);

                // The translators read a parameter through a conversion.
                _computes |= node.NodeType is not (ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.Constant);

                if (_canEvaluate && _readsQueryParameter && _computes && _freeVariables.Count == 0)
                    _found.Add(node);
            }

            _canEvaluate &= canEvaluate;
            _readsQueryParameter |= readsQueryParameter;
            _computes |= computes;
            _freeVariables.UnionWith(freeVariables);

            return node;
        }

        // A lambda that is not passed to a method belongs to the query, such as the property in a setter of ExecuteUpdate, which EF Core
        // writes as `new Tuple<Delegate, object>(x => x.Name, value)`.
        // The filter keeps what has no single value for the whole query, or belongs to the server: the clock, random values, EF.Functions.
        // The methods of the driver (Mql, DateTime.Truncate) can only run on the server too.
        private bool CanEvaluate(Expression node)
            => filter.IsEvaluatableExpression(node, model)
               && node.NodeType != ExpressionType.Quote
               && !(node is NewExpression construction && construction.Arguments.Any(a => a is LambdaExpression))
               && node.Type != typeof(void)
               && !node.Type.IsByRefLike
               && !typeof(IQueryable).IsAssignableFrom(node.Type)
               && !(node is MethodCallExpression { Method.DeclaringType: { } type } && (type == typeof(EF) || type.Assembly == typeof(Mql).Assembly));
    }
}
