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
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Whippet;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Metadata;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.Query;

/// <summary>
/// Resolves and builds the <c>$vectorSearch</c> stage for a <c>MongoQueryableExtensions.VectorSearch</c> call on the native path.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Resolve"/> is shared by the driver-LINQ bridge and the native translator so both run the same validation,
/// index resolution and diagnostics, and can't drift on observable exceptions and warnings. The native translator builds the
/// stage document itself (<see cref="BuildStage"/>); the bridge hands the driver a stage definition to render
/// (<c>MongoEFToLinqTranslatingExpressionVisitor.CreateDriverVectorSearchStage</c>).
/// </para>
/// <para>
/// <see cref="Resolve"/> has no reflection, so its exceptions (notably the <c>Exact</c>+<c>NumberOfCandidates</c>
/// <see cref="InvalidOperationException"/>) surface unwrapped. Moving them into the reflection-invoked generic
/// would wrap them in <see cref="TargetInvocationException"/> on both paths.
/// </para>
/// <para>
/// Don't add <see cref="BindingFlags.DoNotWrapExceptions"/> to the bridge's reflection <c>Invoke</c>, and don't unwrap the
/// exception in <see cref="BuildStage"/>: a non-positive <c>limit</c> surfacing as <see cref="TargetInvocationException"/>
/// wrapping <see cref="ArgumentOutOfRangeException"/> (<c>Parameter 'limit'</c>) is shipped behavior. Likewise, don't make
/// <c>MongoPipelineFactory.ValidatePagingStages</c> inspect <c>$vectorSearch</c>; that would throw the
/// <c>Take(0)</c>-style <c>Parameter 'count'</c> exception instead and create a divergence.
/// </para>
/// </remarks>
internal static class VectorSearchStageBuilder
{
    /// <summary>
    /// Resolves the target member and index, applies the <c>Exact</c>+<c>NumberOfCandidates</c> guard, and logs
    /// <c>VectorSearchNeedsIndex</c> when the requested index isn't in the model. Must stay reflection-free (see
    /// type remarks).
    /// </summary>
    internal static ResolvedVectorSearch Resolve(
        IEntityType? entityType,
        Type sourceType,
        LambdaExpression propertyLambda,
        VectorQueryOptions? options,
        IDiagnosticsLogger<DbLoggerCategory.Query> queryLogger)
    {
        var concreteOptions = options ?? new();

        if (concreteOptions is { NumberOfCandidates: not null, Exact: true })
        {
            throw new InvalidOperationException(
                "The option 'Exact' is set to 'true' on a call to 'VectorQuery', indicating an exact nearest neighbour (ENN) search, and the number of candidates has also been set. Either 'NumberOfCandidates' or 'Exact' can be set, but not both.");
        }

        var members = propertyLambda.GetMemberAccess<MemberInfo>();
        var memberMetadata = entityType?.FindMember(members[0].Name);

        if (memberMetadata == null)
        {
            throw new InvalidOperationException(
                $"Could not create a vector query for '{(entityType?.ClrType ?? sourceType).ShortDisplayName()}.{members[0].Name}'. Make sure the entity type is included in the EF Core model and that the property or field is mapped.");
        }

        foreach (var memberInfo in members.Skip(1))
        {
            memberMetadata = (memberMetadata as INavigation)?.TargetEntityType.FindMember(memberInfo.Name);
        }

        var vectorIndexesInModel = memberMetadata?.DeclaringType.ContainingEntityType
            .GetIndexes().Where(i => i.GetVectorIndexOptions() != null && i.Properties[0] == memberMetadata).ToList();

        if (concreteOptions.IndexName == null)
        {
            // Index to use was not specified in the query. Throw or warn if there is anything but one index in the model.
            if (vectorIndexesInModel == null || vectorIndexesInModel.Count == 0)
            {
                ThrowForBadOptions(
                    "the vector index for this query could not be found. Use 'HasIndex' on the EF model builder to specify the index, or " +
                    "specify the index name in the call to 'VectorQuery' if indexes are being managed outside of EF Core.");
            }

            if (vectorIndexesInModel!.Count > 1)
            {
                ThrowForBadOptions(
                    "multiple vector indexes are defined for this property in the EF Core model. Specify the index to use in the call to 'VectorSearch'.");
            }

            // There is only one index and none was specified, so use that index.
            concreteOptions = concreteOptions with { IndexName = vectorIndexesInModel[0].Name };
        }
        else
        {
            // Index to use was specified in the query. Throw or warn if it doesn't match any index in the model.
            if (vectorIndexesInModel == null || vectorIndexesInModel.All(i => i.Name != concreteOptions.IndexName))
            {
                queryLogger.VectorSearchNeedsIndex((IProperty)memberMetadata!);
            }
            // Index name in query already matches, so just continue.
        }

        return new ResolvedVectorSearch(memberMetadata!, concreteOptions);

        void ThrowForBadOptions(string reason)
        {
            throw new InvalidOperationException(
                $"A vector query for '{entityType!.DisplayName()}.{members[0].Name}' could not be executed because {reason}");
        }
    }

    /// <summary>
    /// The stored dotted path of the vector property <paramref name="propertyLambda"/> selects: each hop's element name,
    /// then the property's, as the entity serializer would write them. Native path only; the driver-LINQ bridge lets the
    /// driver resolve the path from its member lambda.
    /// </summary>
    /// <exception cref="InvalidOperationException">The members do not resolve to a stored scalar path.</exception>
    internal static string ResolvePath(IEntityType entityType, LambdaExpression propertyLambda)
    {
        var names = propertyLambda.GetMemberAccess<MemberInfo>().Select(m => m.Name).ToList();

        if (!StructuralPath.TryResolve(entityType, names, names.Count - 1, out var resolved) || resolved.Leaf is not IProperty)
        {
            throw new InvalidOperationException(
                $"Could not create a vector query for '{entityType.ClrType.ShortDisplayName()}.{string.Join(".", names)}'. " +
                "Make sure the entity type is included in the EF Core model and that the property is mapped and stored in the document.");
        }

        return string.Join(".", resolved.Segments);
    }

    /// <summary>
    /// Builds the <c>$vectorSearch</c> stage document for the native path: the same fields, option names and key order the
    /// driver's <c>PipelineStageDefinitionBuilder.VectorSearch</c> renders (a unit test holds the captured documents).
    /// </summary>
    /// <param name="path">The stored path of the vector property, from <see cref="ResolvePath"/>.</param>
    /// <param name="options">The options after <see cref="Resolve"/>, so <c>IndexName</c> is set.</param>
    /// <param name="preFilter">The rendered pre-filter, which this stage owns (it is embedded, not copied), or <see langword="null"/>.</param>
    /// <param name="queryVector">The query vector, or text for a server-side embedding model.</param>
    /// <param name="limit">The number of results; must be positive.</param>
    /// <remarks>
    /// A non-positive <paramref name="limit"/> is the shipped <see cref="TargetInvocationException"/> wrapping an
    /// <see cref="ArgumentOutOfRangeException"/> for <c>limit</c>: the driver rejects it inside the reflection call the
    /// driver-LINQ bridge makes, and the native path keeps the same exception so the modes agree.
    /// </remarks>
    internal static BsonDocument BuildStage(
        string path, VectorQueryOptions options, BsonDocument? preFilter, QueryVector queryVector, int limit)
    {
        if (limit <= 0)
        {
            throw new TargetInvocationException(
                new ArgumentOutOfRangeException(nameof(limit), $"Value is not greater than 0: {limit}."));
        }

        var body = new BsonDocument
        {
            { "path", path },
            { "limit", limit }
        };

        // An exact (ENN) search has no candidate list. The driver derives it from the limit otherwise, unchecked.
        if (!options.Exact)
        {
            body.Add("numCandidates", options.NumberOfCandidates ?? unchecked(limit * 10));
        }

        body.Add("index", options.IndexName);

        if (preFilter != null)
        {
            body.Add("filter", preFilter);
        }

        if (options.Exact)
        {
            body.Add("exact", true);
        }

        var vector = GetVector(queryVector);
        if (vector is BsonString text)
        {
            body.Add("query", new BsonDocument("text", text));
        }
        else
        {
            body.Add("queryVector", vector);
        }

        return new BsonDocument("$vectorSearch", body);
    }

    // The driver keeps the query's BSON in an internal property and has no public way to read it. The accessor is built once;
    // a driver without it fails loudly here rather than sending a search with no vector.
    private static readonly Func<QueryVector, BsonValue> GetVector = CreateVectorAccessor();

    private static Func<QueryVector, BsonValue> CreateVectorAccessor()
    {
        var getter = typeof(QueryVector)
            .GetProperty("Vector", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetMethod;

        if (getter == null || getter.ReturnType != typeof(BsonValue))
        {
            throw new InvalidOperationException(
                "This version of the MongoDB C# driver does not expose the BSON of a QueryVector, so the provider cannot build a $vectorSearch stage.");
        }

        return (Func<QueryVector, BsonValue>)Delegate.CreateDelegate(typeof(Func<QueryVector, BsonValue>), getter);
    }

    /// <summary>The outcome of <see cref="Resolve"/>; <c>Options.IndexName</c> is always set.</summary>
    internal readonly record struct ResolvedVectorSearch(IPropertyBase Member, VectorQueryOptions Options);
}
