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
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Whippet;
using MongoDB.EntityFrameworkCore.Metadata;

namespace MongoDB.EntityFrameworkCore.Query.Visitors;

internal sealed partial class MongoEFToLinqTranslatingExpressionVisitor
{
    private static readonly MethodInfo VectorSearchPipelineStageMethodInfo =
        ((MethodCallExpression)((Expression<Func<Expression<Func<object, object>>, QueryVector, int,
            VectorSearchOptions<object>, PipelineStageDefinition<object, object>>>)
            ((field, queryVector, limit, options) =>
                PipelineStageDefinitionBuilder.VectorSearch<object, object>(field, queryVector, limit, options))).Body)
        .Method.GetGenericMethodDefinition();

    /// <summary>
    /// Builds the driver's <c>$vectorSearch</c> <c>PipelineStageDefinition&lt;T, T&gt;</c> via reflection with default
    /// <see cref="BindingFlags"/>, for the driver to render through <c>MongoQueryable.AppendStage</c>. The native path builds
    /// its stage document by hand (<c>VectorSearchStageBuilder.BuildStage</c>), a unit test holds this stage's rendering as the
    /// reference.
    /// </summary>
    /// <remarks>
    /// The driver rejects a non-positive <c>limit</c> inside the reflection call, so it surfaces as a
    /// <see cref="TargetInvocationException"/> wrapping <see cref="ArgumentOutOfRangeException"/>; shipped behavior, which
    /// <c>BuildStage</c> repeats. Don't add <see cref="BindingFlags.DoNotWrapExceptions"/>. <paramref name="filterDefinition"/>
    /// is an <c>ExpressionFilterDefinition&lt;T&gt;</c> built from the EF pre-filter.
    /// </remarks>
    internal static object CreateDriverVectorSearchStage(
        IEntityType entityType,
        LambdaExpression propertyLambda,
        IPropertyBase member,
        VectorQueryOptions options,
        object? filterDefinition,
        QueryVector queryVector,
        int limit)
    {
        var searchOptionsType = typeof(VectorSearchOptions<>).MakeGenericType(entityType.ClrType);
        var searchOptions = Activator.CreateInstance(searchOptionsType)!;

        searchOptionsType.GetProperty(nameof(VectorSearchOptions<object>.IndexName))!.SetValue(searchOptions, options.IndexName);
        searchOptionsType.GetProperty(nameof(VectorSearchOptions<object>.NumberOfCandidates))!.SetValue(searchOptions, options.NumberOfCandidates);
        searchOptionsType.GetProperty(nameof(VectorSearchOptions<object>.Exact))!.SetValue(searchOptions, options.Exact);

        if (filterDefinition != null)
        {
            searchOptionsType.GetProperty(nameof(VectorSearchOptions<object>.Filter))!.SetValue(searchOptions, filterDefinition);
        }

        return VectorSearchPipelineStageMethodInfo
            .MakeGenericMethod(entityType.ClrType, member.ClrType)
            .Invoke(null, [propertyLambda, queryVector, limit, searchOptions])!;
    }
}
