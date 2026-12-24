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
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

// Integer and enum & | ^ ~ and Enum.HasFlag. An enum stored by its default serializer is its number, so the casts C# puts around
// the operands (enum -> int -> enum) don't change the stored value and are dropped.
internal sealed partial class MongoExpressionTranslator
{
    /// <summary>
    /// Whether <paramref name="expression"/> is an integer <c>&amp;</c>/<c>|</c>/<c>^</c>/<c>~</c>, possibly under the casts back to the
    /// enum type. Shared by the translator, the projection binder and the projection read side.
    /// </summary>
    internal static bool IsBitwiseShape(Expression expression)
        => expression switch
        {
            BinaryExpression binary => MapBitwiseOperator(binary) is not null,
            UnaryExpression { NodeType: ExpressionType.Not } not => IsBitwiseInteger(not.Type),
            UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert
                => IsValuePreservingBitwiseCast(convert) && IsBitwiseShape(convert.Operand),
            _ => false
        };

    // A cast of a bitwise result that keeps its number: to or from an enum, or only a change of nullability.
    private static bool IsValuePreservingBitwiseCast(UnaryExpression convert)
    {
        var from = convert.Operand.Type.UnwrapNullableType();
        var to = convert.Type.UnwrapNullableType();
        return from == to
               || (from.IsEnum || to.IsEnum) && IsIdentityLikeConvert(from, to)
               // C# computes a byte or short enum's operators as int. The result still fits when each operand does.
               || to.IsEnum && from == typeof(int) && FitsIn(convert.Operand, Enum.GetUnderlyingType(to));
    }

    // Whether an int-typed & | ^ tree only combines values of the smaller integer type `small`, so its result is one too.
    // Not ~: the complement of a byte, computed as int, is negative.
    private static bool FitsIn(Expression expression, Type small)
        => expression switch
        {
            // An unsigned operand of & has no bits above its type, so it clears the other operand's.
            BinaryExpression { NodeType: ExpressionType.And } masked when small == typeof(byte) || small == typeof(ushort)
                => FitsIn(masked.Left, small) || FitsIn(masked.Right, small),
            BinaryExpression binary when MapBitwiseOperator(binary) is not null => FitsIn(binary.Left, small) && FitsIn(binary.Right, small),
            UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert
                => IntegerTypeOf(convert.Operand.Type) == small || FitsIn(convert.Operand, small),
            ConstantExpression { Value: null } => true,
            ConstantExpression { Value: int value } => IsInRange(value, small),
            _ => IntegerTypeOf(expression.Type) == small
        };

    private static bool IsInRange(int value, Type type)
        => Type.GetTypeCode(type) switch
        {
            TypeCode.Byte => value is >= byte.MinValue and <= byte.MaxValue,
            TypeCode.SByte => value is >= sbyte.MinValue and <= sbyte.MaxValue,
            TypeCode.Int16 => value is >= short.MinValue and <= short.MaxValue,
            TypeCode.UInt16 => value is >= ushort.MinValue and <= ushort.MaxValue,
            _ => false
        };

    private static Type IntegerTypeOf(Type type)
    {
        type = type.UnwrapNullableType();
        return type.IsEnum ? Enum.GetUnderlyingType(type) : type;
    }

    /// <summary>
    /// Whether <paramref name="type"/> (or the type it is an enum of) is stored as the number whose bits, sign-extended, are the CLR
    /// value's. <c>uint</c> and <c>ulong</c> are not: the server's results are signed.
    /// </summary>
    internal static bool IsStoredWithClrBits(Type type)
        => Type.GetTypeCode(IntegerTypeOf(type)) is TypeCode.Int32 or TypeCode.Int64 or TypeCode.Int16 or TypeCode.UInt16
            or TypeCode.Byte or TypeCode.SByte;

    /// <summary>Translates <paramref name="node"/> if it is an <see cref="IsBitwiseShape"/>; a <see langword="true"/> with a null
    /// <paramref name="result"/> is a final decline.</summary>
    private bool TryTranslateBitwise(Expression node, bool allowNumericWidening, out MongoExpression? result)
    {
        result = null;
        if (!IsBitwiseShape(node))
            return false;

        while (node is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert)
            node = convert.Operand;

        // $bitAnd, $bitOr, $bitXor and $bitNot answer null for a null or missing operand, like the lifted C# operators.
        if (node is UnaryExpression not)
        {
            var complemented = TranslateBitwiseOperand(not.Operand, allowNumericWidening);
            result = complemented is null ? null : new MongoUnaryExpression(MongoUnaryOperator.BitNot, complemented, not.Type);
            return true;
        }

        var binary = (BinaryExpression)node;
        var isAnd = binary.NodeType == ExpressionType.And;
        if (TranslateBitwiseOperand(isAnd ? DropCastsOutsideMask(binary.Left, binary.Right) : binary.Left, allowNumericWidening) is { } left
            && TranslateBitwiseOperand(isAnd ? DropCastsOutsideMask(binary.Right, binary.Left) : binary.Right, allowNumericWidening) is { } right)
        {
            result = new MongoBinaryExpression(MapBitwiseOperator(binary)!.Value, left, right);
        }

        return true;
    }

    // `(short)x.Flags & 8`: a narrowing cast keeps the low bits, so it changes nothing when the mask only has bits below the sign bit
    // of the narrower type. The server has no operator for such a cast.
    private static Expression DropCastsOutsideMask(Expression operand, Expression mask)
    {
        if (mask.RemoveConvert() is not ConstantExpression { Value: { } value }
            || MongoQueryLanguageRenderer.ToBits(value) is not (>= 0 and var bits))
        {
            return operand;
        }

        var stripped = operand;
        while (stripped is UnaryExpression { NodeType: ExpressionType.Convert } convert
               && IsStoredWithClrBits(convert.Type) && IsStoredWithClrBits(convert.Operand.Type))
        {
            if (bits > MaxValue(convert.Type))
                return operand;

            stripped = convert.Operand;
        }

        return stripped;

        static long MaxValue(Type type)
            => Type.GetTypeCode(IntegerTypeOf(type)) switch
            {
                TypeCode.SByte => sbyte.MaxValue,
                TypeCode.Byte => byte.MaxValue,
                TypeCode.Int16 => short.MaxValue,
                TypeCode.UInt16 => ushort.MaxValue,
                TypeCode.Int32 => int.MaxValue,
                _ => long.MaxValue
            };
    }

    // An operand without the casts that widen it to int or long: the server reads the stored number, whatever its CLR width.
    private MongoExpression? TranslateBitwiseOperand(Expression operand, bool allowNumericWidening)
    {
        var stripped = operand;
        while (stripped is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert
               && (convert.Operand.Type.UnwrapNullableType() == convert.Type.UnwrapNullableType()
                   || IsStoredWithClrBits(convert.Operand.Type)
                   && IsBitwiseInteger(convert.Type)
                   && (IntegerTypeOf(convert.Operand.Type) == IntegerTypeOf(convert.Type)
                       || IsWideningNumericConvert(IntegerTypeOf(convert.Operand.Type), IntegerTypeOf(convert.Type)))))
        {
            stripped = convert.Operand;
        }

        var translated = TranslateOperand(stripped, allowNumericWidening);
        return translated is not null && AllFieldsDefaultSerialized(translated) ? translated : null;
    }

    /// <summary>
    /// Translates <c>value.HasFlag(flag)</c> as <c>(value &amp; flag) == flag</c>, false for a null flag. Declines enums of different types, which C# refuses
    /// at execution, and an enum that is not stored as its number.
    /// </summary>
    private bool TryTranslateHasFlag(MethodCallExpression call, [NotNullWhen(true)] out MongoExpression? result)
    {
        result = null;
        if (!IsHasFlag(call))
            return false;

        var value = StripBoxing(call.Object!);
        var flag = StripBoxing(call.Arguments[0]);
        var enumType = value.Type.UnwrapNullableType();

        if (flag is ConstantExpression { Value: null })
        {
            result = new MongoConstantExpression(false, forSerialization: null);
            return true;
        }

        // A flag boxed by the time it reaches here is a constant, whose value still has its type.
        var flagType = flag is ConstantExpression { Value: { } boxed } ? boxed.GetType() : flag.Type.UnwrapNullableType();
        if (!enumType.IsEnum || !IsStoredWithClrBits(enumType) || flagType != enumType
            || TranslateBitwiseOperand(value, allowNumericWidening: false) is not { } translatedValue
            || TranslateBitwiseOperand(flag, allowNumericWidening: false) is not { } translatedFlag)
        {
            return false;
        }

        // No value has a null flag, but $bitAnd answers null for one, and null == null. So a flag that can be null is compared as `false`,
        // which $bitAnd never answers. One comparison, unlike a null check beside it, is exact when negated.
        var canBeNull = translatedFlag switch
        {
            MongoConstantExpression => false,
            MongoParameterExpression => Nullable.GetUnderlyingType(flag.Type) is not null,
            MongoFieldExpression { NullSafe: false } field => field.Property.IsNullable,
            _ => true
        };

        result = new MongoBinaryExpression(
            MongoBinaryOperator.Equal,
            new MongoBinaryExpression(MongoBinaryOperator.BitAnd, translatedValue, translatedFlag),
            canBeNull ? new MongoCoalesceExpression(translatedFlag, new MongoConstantExpression(false, forSerialization: null)) : translatedFlag);

        return true;

        static Expression StripBoxing(Expression expression)
        {
            while (expression is UnaryExpression { NodeType: ExpressionType.Convert } convert
                   && (convert.Type == typeof(Enum) || convert.Type == typeof(object) || convert.Type == typeof(ValueType)))
            {
                expression = convert.Operand;
            }

            return expression;
        }
    }

    /// <summary>Whether <paramref name="call"/> is <see cref="Enum.HasFlag"/>.</summary>
    internal static bool IsHasFlag(MethodCallExpression call)
        => call is { Method.Name: nameof(Enum.HasFlag), Object: not null, Arguments.Count: 1 }
           && call.Method.DeclaringType == typeof(Enum);
}
