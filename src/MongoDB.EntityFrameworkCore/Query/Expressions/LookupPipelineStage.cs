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
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.Bson;

namespace MongoDB.EntityFrameworkCore.Query.Expressions;

/// <summary>
/// One stage of a <see cref="LookupExpression"/>'s sub-pipeline (<see cref="LookupExpression.PipelineStages"/>). Two stages are equal when they
/// render alike, so a lookup registered twice for one Include is recognized as the same one.
/// </summary>
internal abstract class LookupPipelineStage
{
    /// <summary>
    /// Whether only the native renderer can produce this stage, because it holds a predicate that is rendered on each execution. Any other
    /// consumer must refuse the lookup: leaving the stage out would return rows the filter excludes.
    /// </summary>
    public abstract bool IsNativeOnly { get; }

    /// <summary>The alias this stage writes to if it is a <c>$lookup</c>, otherwise <see langword="null"/>.</summary>
    public virtual string? LookupAlias => null;

    public abstract override bool Equals(object? obj);

    public abstract override int GetHashCode();

    public static implicit operator LookupPipelineStage(BsonDocument document)
        => new LookupDocumentStage(document);
}

/// <summary>A stage that is the same on every execution.</summary>
internal sealed class LookupDocumentStage(BsonDocument document) : LookupPipelineStage
{
    public BsonDocument Document { get; } = document;

    /// <inheritdoc />
    public override bool IsNativeOnly => false;

    /// <inheritdoc />
    public override string? LookupAlias
        => Document.TryGetValue("$lookup", out var lookup) ? lookup["as"].AsString : null;

    public override bool Equals(object? obj) => obj is LookupDocumentStage other && Document.Equals(other.Document);

    public override int GetHashCode() => Document.GetHashCode();
}

/// <summary>
/// The <c>$match</c> of a filter on an included collection, relative to the collection's documents. Rendered through the placeholder table, as
/// <see cref="LookupExpression.InnerPredicate"/> is, so a parameter is read on every execution instead of frozen into the cached query.
/// </summary>
/// <param name="predicate">The translated filter.</param>
/// <param name="filter">The filter it was translated from, which identifies it.</param>
internal sealed class LookupFilterStage(MongoExpression predicate, LambdaExpression filter) : LookupPipelineStage
{
    public MongoExpression Predicate { get; } = predicate;

    private LambdaExpression Filter { get; } = filter;

    /// <inheritdoc />
    public override bool IsNativeOnly => true;

    public override bool Equals(object? obj)
        => obj is LookupFilterStage other && ExpressionEqualityComparer.Instance.Equals(Filter, other.Filter);

    public override int GetHashCode() => ExpressionEqualityComparer.Instance.GetHashCode(Filter);
}

/// <summary>A nested <c>$lookup</c> whose own sub-pipeline has a stage that is rendered on each execution.</summary>
internal sealed class LookupNestedStage(LookupExpression lookup) : LookupPipelineStage
{
    public LookupExpression Lookup { get; } = lookup;

    /// <inheritdoc />
    public override bool IsNativeOnly => true;

    /// <inheritdoc />
    public override string LookupAlias => Lookup.As;

    public override bool Equals(object? obj)
        => obj is LookupNestedStage other
           && Lookup.From == other.Lookup.From
           && Lookup.LocalField == other.Lookup.LocalField
           && Lookup.ForeignField == other.Lookup.ForeignField
           && (Lookup.CompositeKey ?? []).SequenceEqual(other.Lookup.CompositeKey ?? [])
           && Lookup.As == other.Lookup.As
           && Lookup.ExcludesNullLocalKey == other.Lookup.ExcludesNullLocalKey
           && Lookup.ParentGuard == other.Lookup.ParentGuard
           && Lookup.PipelineStages.SequenceEqual(other.Lookup.PipelineStages);

    public override int GetHashCode() => HashCode.Combine(Lookup.From, Lookup.LocalField, Lookup.ForeignField, Lookup.As);
}
