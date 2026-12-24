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

using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// The discriminator test shared by <c>OfType&lt;T&gt;()</c>, <c>x is T</c> and <c>x.GetType() ==/!= typeof(T)</c>
/// over a TPH hierarchy. Values go through the discriminator property's serializer (converter/<c>BsonRepresentation</c>),
/// as the write path does. An abstract type has no discriminator value and contributes nothing, or
/// <c>$in: [null, ...]</c> would also match a document with no discriminator element.
/// </summary>
internal static class MongoDiscriminatorPredicate
{
    /// <summary>
    /// Builds the discriminator test for <paramref name="target"/> (and derived types when
    /// <paramref name="includeDerived"/>); <see langword="false"/> outside a TPH hierarchy. With no concrete type in
    /// scope the test is the constant <paramref name="negated"/>.
    /// </summary>
    /// <param name="target">The type tested for.</param>
    /// <param name="includeDerived">Whether a type derived from <paramref name="target"/> passes too.</param>
    /// <param name="negated">Whether the test is negated.</param>
    /// <param name="predicate">The test.</param>
    /// <param name="pathPrefix">The path of the tested document, or <see langword="null"/> for the root document.</param>
    internal static bool TryBuild(
        IEntityType target, bool includeDerived, bool negated, [NotNullWhen(true)] out MongoExpression? predicate,
        string? pathPrefix = null)
    {
        predicate = null;
        var discriminatorProperty = target.FindDiscriminatorProperty();
        if (discriminatorProperty is null)
            return false;

        var types = includeDerived ? target.GetDerivedTypes().Prepend(target) : [target];
        var values = types
            .Where(t => !t.ClrType.IsAbstract)
            .Select(t => t.GetDiscriminatorValue())
            .Where(v => v is not null)
            .Distinct()
            .ToArray();

        if (values.Length == 0)
        {
            predicate = new MongoConstantExpression(negated, forSerialization: null);
            return true;
        }

        var path = MongoExpressionTranslator.GetPropertyFieldPath(discriminatorProperty);
        var field = new MongoFieldExpression(discriminatorProperty, pathPrefix is null ? path : pathPrefix + "." + path);
        predicate = values.Length == 1
            ? new MongoBinaryExpression(
                negated ? MongoBinaryOperator.NotEqual : MongoBinaryOperator.Equal, field,
                new MongoConstantExpression(values[0], forSerialization: discriminatorProperty))
            : new MongoInExpression(
                field, new MongoConstantExpression(values, forSerialization: discriminatorProperty), negated);
        return true;
    }

    /// <summary>Whether <paramref name="predicate"/> is exactly the test <c>OfType</c> records for <paramref name="target"/>.</summary>
    internal static bool IsOfTypeTest(IEntityType target, MongoExpression predicate)
        => TryBuild(target, includeDerived: true, negated: false, out var expected)
           && (expected, predicate) switch
           {
               (MongoBinaryExpression e, MongoBinaryExpression p)
                   => e.Operator == p.Operator && IsSameField(e.Left, p.Left)
                      && e.Right is MongoConstantExpression ev && p.Right is MongoConstantExpression pv && Equals(ev.Value, pv.Value),
               (MongoInExpression { Negated: false } e, MongoInExpression { Negated: false } p)
                   => IsSameField(e.Values, p.Values)
                      && e.Values is MongoConstantExpression { Value: object?[] ev }
                      && p.Values is MongoConstantExpression { Value: object?[] pv }
                      && ev.SequenceEqual(pv),
               _ => false
           };

    private static bool IsSameField(MongoExpression left, MongoExpression right)
        => left is MongoFieldExpression l && right is MongoFieldExpression r && l.Property == r.Property && l.ElementName == r.ElementName;
}
