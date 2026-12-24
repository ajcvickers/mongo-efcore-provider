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
using Microsoft.EntityFrameworkCore.Infrastructure; // IsEFPropertyMethod()
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// Translates a filter on an included collection (the user's, or the included type's query filter) to the predicate of a <c>$match</c> in the
/// <c>$lookup</c>'s sub-pipeline.
/// </summary>
/// <remarks>
/// <para>
/// Nulls are handled as EF Core's in-memory provider handles them. A comparison is always true or false (<c>null &lt; 1</c> is false, so its
/// negation is true), but a boolean read through something that is null (<c>k.Name.StartsWith("n")</c> for a null <c>Name</c>,
/// <c>k.Badge.Shiny</c> for a null <c>Badge</c>) is itself null: it is neither true nor false, and a <c>Not</c> of it is null too. So
/// <c>!k.Name.StartsWith("n")</c> does not keep a kid that has no name.
/// </para>
/// <para>
/// <see cref="MongoExpressionTranslator"/> is two-valued, so this class walks the boolean structure itself, asking of each part one of four
/// questions (<see cref="Truth"/>), and hands the translator the leaves. A part that can't be translated exactly makes the whole filter
/// untranslatable, and the caller fails the query.
/// </para>
/// <para>
/// A leaf can read the element and one of the references joined to it (<see cref="NativeIncludeScopes"/>). A reference that matched nothing
/// is null, and so is all that is read through it.
/// </para>
/// </remarks>
internal sealed class NativeIncludeFilterTranslator
{
    /// <summary>What is asked of a part of the filter whose value is true, false or null.</summary>
    private enum Truth
    {
        IsTrue,
        IsFalse,
        IsNotTrue,
        IsNotFalse
    }

    private readonly NativeIncludeScopes _scopes;
    private readonly IReadOnlyList<NativeIncludeScopes.JoinedReference> _references;
    private readonly MongoExpressionTranslator _elementTranslator;

    private NativeIncludeFilterTranslator(NativeIncludeScopes scopes, IReadOnlyList<NativeIncludeScopes.JoinedReference> references)
    {
        _scopes = scopes;
        _references = references;
        _elementTranslator = new MongoExpressionTranslator(scopes.ElementType, scopes.Element) { ReadsMissingAsNull = true };
    }

    /// <summary>
    /// Translates <paramref name="filter"/>, a predicate over <paramref name="source"/>, or returns <see langword="null"/>. Marks the
    /// references it reads. The caller must have ruled out a filter that reads the including entity: this class would take it for the element.
    /// </summary>
    public static MongoExpression? Translate(NativeIncludeScopes scopes, LambdaExpression filter, Expression source)
    {
        if (scopes.Rewrite(filter, source, out var references) is not { } body
            || new NativeIncludeFilterTranslator(scopes, references).Translate(body, Truth.IsTrue) is not { } translated)
        {
            return null;
        }

        foreach (var reference in references)
        {
            reference.MarkRead();
        }

        return translated;
    }

    private MongoExpression? Translate(Expression node, Truth truth)
    {
        node = node.RemoveConvert();

        switch (node)
        {
            case UnaryExpression { NodeType: ExpressionType.Not } not:
                return Translate(not.Operand, Negate(truth));

            // Three-valued logic: a conjunction is false if either side is, and a disjunction is true if either side is, whatever the other is.
            case BinaryExpression { NodeType: ExpressionType.AndAlso or ExpressionType.And } conjunction when IsBoolean(conjunction):
                return Combine(
                    truth is Truth.IsTrue or Truth.IsNotFalse ? MongoBinaryOperator.AndAlso : MongoBinaryOperator.OrElse,
                    Translate(conjunction.Left, truth), Translate(conjunction.Right, truth));

            case BinaryExpression { NodeType: ExpressionType.OrElse or ExpressionType.Or } disjunction when IsBoolean(disjunction):
                return Combine(
                    truth is Truth.IsTrue or Truth.IsNotFalse ? MongoBinaryOperator.OrElse : MongoBinaryOperator.AndAlso,
                    Translate(disjunction.Left, truth), Translate(disjunction.Right, truth));

            case ConditionalExpression conditional:
                return Combine(
                    MongoBinaryOperator.OrElse,
                    Combine(MongoBinaryOperator.AndAlso, Translate(conditional.Test, Truth.IsTrue), Translate(conditional.IfTrue, truth)),
                    Combine(MongoBinaryOperator.AndAlso, Translate(conditional.Test, Truth.IsNotTrue), Translate(conditional.IfFalse, truth)));

            // `predicate == true` and the like. `member == true` is an ordinary comparison, below.
            case BinaryExpression { NodeType: ExpressionType.Equal or ExpressionType.NotEqual } equality
                when IsBoolean(equality.Left) && !(IsComparand(equality.Left) && IsComparand(equality.Right)):
                return TranslatePredicateEquality(equality, truth);

            default:
                return TranslateLeaf(node, truth);
        }
    }

    // `p == true` is never null: it asks whether p is true. Two predicates are only compared if neither can be null.
    private MongoExpression? TranslatePredicateEquality(BinaryExpression equality, Truth truth)
    {
        var holds = (truth is Truth.IsTrue or Truth.IsNotFalse) == (equality.NodeType == ExpressionType.Equal);
        var left = equality.Left.RemoveConvert();
        var right = equality.Right.RemoveConvert();

        var (predicate, constant) = right is ConstantExpression ? (left, right) : (right, left);
        if (constant is ConstantExpression { Value: bool expected })
        {
            return Translate(predicate, (expected, holds) switch
            {
                (true, true) => Truth.IsTrue,
                (true, false) => Truth.IsNotTrue,
                (false, true) => Truth.IsFalse,
                (false, false) => Truth.IsNotFalse
            });
        }

        if (constant is ConstantExpression || CanBeNull(left) || CanBeNull(right))
        {
            return null;
        }

        return Combine(
            MongoBinaryOperator.OrElse,
            Combine(MongoBinaryOperator.AndAlso, Translate(left, Truth.IsTrue), Translate(right, holds ? Truth.IsTrue : Truth.IsFalse)),
            Combine(MongoBinaryOperator.AndAlso, Translate(left, Truth.IsFalse), Translate(right, holds ? Truth.IsFalse : Truth.IsTrue)));
    }

    private MongoExpression? TranslateLeaf(Expression leaf, Truth truth)
    {
        // `k.Region == null`: whether the $lookup matched a document.
        if (leaf is BinaryExpression { NodeType: ExpressionType.Equal or ExpressionType.NotEqual } nullCheck
            && (GetReference(nullCheck.Left) ?? GetReference(nullCheck.Right)) is { } reference)
        {
            var other = GetReference(nullCheck.Left) is null ? nullCheck.Left : nullCheck.Right;
            return other.RemoveConvert() is ConstantExpression { Value: null }
                ? new MongoLookupNullCheckExpression(
                    reference.Lookup.As, isNotNull: (truth is Truth.IsTrue or Truth.IsNotFalse) == (nullCheck.NodeType == ExpressionType.NotEqual))
                : null;
        }

        // `k.Badge.Shiny`: missing, so neither true nor false, when the badge is. Each comparison and its $not match a missing element as
        // needed.
        if (IsMember(leaf) && !IsMemberOfElement(leaf))
        {
            var isTrue = Expression.Equal(leaf, Expression.Constant(true, leaf.Type));
            var isFalse = Expression.Equal(leaf, Expression.Constant(false, leaf.Type));
            return TranslateTwoValued(truth switch
            {
                Truth.IsTrue => isTrue,
                Truth.IsFalse => isFalse,
                Truth.IsNotTrue => Expression.Not(isTrue),
                _ => Expression.Not(isFalse)
            });
        }

        var translated = TranslateTwoValued(truth is Truth.IsTrue or Truth.IsNotFalse ? leaf : Expression.Not(leaf));
        if (truth is Truth.IsTrue or Truth.IsNotTrue || !CanBeNull(leaf))
        {
            return translated;
        }

        // The translator answers "is true" and "is not true" for a call on a null string. The other two differ by the null.
        if (!TryGetNullableReceiver(leaf, out var receiver))
        {
            return null;
        }

        // An int is null too when what it is read from is missing.
        if (receiver.Type.IsValueType && !receiver.Type.IsNullableType())
        {
            if (IsMemberOfElement(receiver))
            {
                return translated;
            }

            receiver = Expression.Convert(receiver, receiver.Type.MakeNullable());
        }

        var isNull = Expression.Constant(null, receiver.Type);
        return truth is Truth.IsFalse
            ? Combine(MongoBinaryOperator.AndAlso, TranslateTwoValued(Expression.NotEqual(receiver, isNull)), translated)
            : Combine(MongoBinaryOperator.OrElse, TranslateTwoValued(Expression.Equal(receiver, isNull)), translated);
    }

    private NativeIncludeScopes.JoinedReference? GetReference(Expression node)
        => _references.FirstOrDefault(r => r.Parameter == node.RemoveConvert());

    private MongoExpression? TranslateTwoValued(Expression node)
    {
        var translator = _references.Where(r => node.ReferencesParameter(r.Parameter)).ToList() switch
        {
            [] => _elementTranslator,
            [var reference] => new MongoExpressionTranslator(
                reference.Lookup.TargetEntityType, _scopes.Element, _scopes.ElementType, reference.Lookup.As)
            {
                ReadsMissingAsNull = true
            },
            _ => null
        };

        return translator?.TryTranslate(node, out var result) == true ? result : null;
    }

    /// <summary>
    /// Whether <paramref name="predicate"/> is null when something it reads is, rather than true or false: a boolean member of something that
    /// may be missing, or an instance method called on something that may be null. EF Core turns <c>a.Equals(b)</c> into a comparison.
    /// </summary>
    private bool CanBeNull(Expression predicate)
        => predicate.RemoveConvert() switch
        {
            UnaryExpression { NodeType: ExpressionType.Not } not => CanBeNull(not.Operand),
            BinaryExpression { NodeType: ExpressionType.AndAlso or ExpressionType.And or ExpressionType.OrElse or ExpressionType.Or } binary
                => CanBeNull(binary.Left) || CanBeNull(binary.Right),
            ConditionalExpression conditional => CanBeNull(conditional.IfTrue) || CanBeNull(conditional.IfFalse),
            MethodCallExpression { Object: not null, Method.Name: not nameof(Equals) } call
                => call.Object.RemoveConvert() is not ConstantExpression && !NativeQueryParameter.TryGetQueryParameterName(call.Object, out _),
            var node => IsMember(node) && !IsMemberOfElement(node)
        };

    // `k.Name` for `k.Name.StartsWith("n")` and for `k.Name.Trim().StartsWith("n")`.
    private static bool TryGetNullableReceiver(Expression call, out Expression receiver)
    {
        receiver = call;
        while (receiver is MethodCallExpression { Object: { } instance })
        {
            receiver = instance.RemoveConvert();
        }

        return IsMember(receiver);
    }

    private static bool IsMember(Expression node)
        => node is MemberExpression { Expression: not null, Member.Name: not (nameof(Nullable<int>.HasValue)) }
           || node is MethodCallExpression call && call.Method.IsEFPropertyMethod();

    // Read directly from the element, which is there, and not through another entity or an owned type.
    private bool IsMemberOfElement(Expression member)
        => (member is MemberExpression access ? access.Expression : ((MethodCallExpression)member).Arguments[0])!.RemoveConvert()
            == _scopes.Element;

    // Something whose stored or given value is compared, not a predicate to evaluate.
    private static bool IsComparand(Expression node)
    {
        node = node.RemoveConvert();
        return node is ConstantExpression || IsMember(node) || NativeQueryParameter.TryGetQueryParameterName(node, out _);
    }

    private static bool IsBoolean(Expression node)
        => node.Type == typeof(bool) || node.Type == typeof(bool?);

    private static Truth Negate(Truth truth)
        => truth switch
        {
            Truth.IsTrue => Truth.IsFalse,
            Truth.IsFalse => Truth.IsTrue,
            Truth.IsNotTrue => Truth.IsNotFalse,
            _ => Truth.IsNotTrue
        };

    private static MongoExpression? Combine(MongoBinaryOperator op, MongoExpression? left, MongoExpression? right)
        => left is null || right is null ? null : new MongoBinaryExpression(op, left, right);
}
