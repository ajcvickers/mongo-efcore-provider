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

#if !EF8

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.Expressions;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation.Stages;
using MongoDB.EntityFrameworkCore.Query.Visitors;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// The native rendering of an <c>ExecuteUpdate</c>/<c>ExecuteDelete</c>: the bulk source's predicate as a filter document (single
/// command), its whole pipeline (two-phase target ids), and the value of each self-referencing <c>SetProperty</c> as an aggregation
/// expression. Built once at compile time from the same native IR a read query is lowered from; only <c>Build*</c> runs per
/// execution, with that execution's parameter values. No driver LINQ, builder or <c>RenderArgs</c> is involved.
/// </summary>
/// <remarks>
/// All or nothing: <see cref="TryCreate"/> returns <see langword="null"/> when any part (the source, or one value) is not natively
/// representable, so a plan is never half native. Under <see cref="MongoQueryProvider.Native"/> the caller then falls back to the
/// driver-LINQ bridge; under <see cref="MongoQueryProvider.NativeOnly"/> it fails the translation.
/// </remarks>
internal sealed class NativeBulkTranslation
{
    private static readonly MongoQueryLanguageRenderer Renderer = new();

    private readonly MongoPipelineFactory? _filter;
    private readonly MongoPipelineFactory? _targets;
    private readonly MongoPipelineFactory? _values;

    private NativeBulkTranslation(MongoPipelineFactory? filter, MongoPipelineFactory? targets, MongoPipelineFactory? values)
    {
        _filter = filter;
        _targets = targets;
        _values = values;
    }

    /// <summary>
    /// Renders the bulk operation natively, or returns <see langword="null"/> and says why in <paramref name="declined"/>.
    /// </summary>
    internal static NativeBulkTranslation? TryCreate(
        MongoNonQueryExpression nonQuery, MongoQueryProvider mode, out string? declined)
    {
        declined = null;
        var query = nonQuery.SourceQuery;
        var entityType = query.CollectionExpression.EntityType;

        if (MongoShapedQueryCompilingExpressionVisitor.ClassifyNativeDisposition(query, mode) != NativeDisposition.Native)
        {
            declined = "the source query is not natively representable";
            return null;
        }

        IReadOnlyList<MongoPipelineStage> stages;
        try
        {
            stages = new MongoSelectLowerer().Lower(query);
        }
        catch (NativeTranslationNotSupportedException exception)
        {
            declined = exception.Message;
            return null;
        }

        MongoPipelineFactory? filter = null;
        MongoPipelineFactory? targets = null;
        if (nonQuery.Strategy == MongoNonQueryExpression.BulkStrategy.TwoPhase)
        {
            targets = MongoPipelineFactory.Create(stages, Renderer);
        }
        else if (!TryBuildFilter(stages, out filter, out declined))
        {
            return null;
        }

        MongoPipelineFactory? values = null;
        var selfReferencing = nonQuery.Setters.Where(s => s.IsSelfReferencing).ToList();
        if (selfReferencing.Count > 0)
        {
            // A path set twice keeps the last value (the update document does the same), and a $set stage cannot repeat a field.
            var fields = new Dictionary<string, MongoProjection>(StringComparer.Ordinal);
            foreach (var setter in selfReferencing)
            {
                // The server computes the CLR value, which is not what a converted property stores ("9" for 9).
                if (setter.Property is IProperty property && !StoredOrdering.PreservesClrValueForComputation(property))
                {
                    declined = $"the property '{setter.Property.Name}' is stored in another form than the value the server computes for it";
                    return null;
                }

                var entityParameter = Expression.Parameter(entityType.ClrType, "e");
                var body = MongoBulkPlanBuilder.RebindSetterValueParameters(setter.ValueExpression, entityParameter, setter.Property);
                var translator = new MongoExpressionTranslator(entityType, entityParameter);
                if (!translator.TryTranslateClockOffset(body, out var value) && !translator.TryTranslateValue(body, out value))
                {
                    declined = $"the value of the setter for '{setter.Property.Name}' ({ExpressionShapePrinter.Print(body)}) is not natively representable";
                    return null;
                }

                fields[setter.StoredPath] = new MongoProjection(setter.StoredPath, value);
            }

            values = MongoPipelineFactory.Create([new MongoAddFieldsStage(fields.Values.ToList())], Renderer);
        }

        return new NativeBulkTranslation(filter, targets, values);
    }

    // The single-command filter is the AND of every Where's predicate. The stages left out change no document's membership in the
    // affected set: ordering and whole-entity Distinct (a $group by the whole document, then back to the document), and a lookup (and
    // its left $unwind) that only loads related data or is only sorted by. A predicate that reads a lookup's field declines: one command
    // cannot join, and no stored document has the field, so `!c.Orders.Any()` would match every document. Any other stage (paging, an
    // inner unwind, a projection) could change which documents match, so it declines rather than being silently left out.
    private static bool TryBuildFilter(
        IReadOnlyList<MongoPipelineStage> stages, out MongoPipelineFactory? filter, out string? declined)
    {
        filter = null;
        declined = null;
        MongoExpression? predicate = null;
        var lookupAliases = new List<string>();
        foreach (var stage in stages)
        {
            switch (stage)
            {
                case MongoMatchStage match:
                    predicate = predicate is null
                        ? match.Predicate
                        : new MongoBinaryExpression(MongoBinaryOperator.AndAlso, predicate, match.Predicate);
                    break;

                case MongoLookupStage lookup:
                    lookupAliases.Add(lookup.Lookup.As);
                    break;

                case MongoSortStage or MongoAddFieldsStage or MongoUnsetStage or MongoGroupByRootStage:
                case MongoReplaceRootStage { MergeOwnerKeySentinels: false }:
                case MongoUnwindStage { PreserveNullAndEmptyArrays: true }:
                    break;

                default:
                    declined = $"the source query lowers to a '{stage.GetType().Name}' stage, which a single-command filter cannot carry";
                    return false;
            }
        }

        if (predicate is not null)
        {
            var match = MongoPipelineFactory.Create([new MongoMatchStage(predicate)], Renderer);
            if (lookupAliases.FirstOrDefault(match.MayReadField) is { } alias)
            {
                declined = $"the filter reads '{alias}', which is joined from another collection, and a single command cannot join";
                return false;
            }

            filter = match;
        }

        return true;
    }

    /// <summary>The filter of a single-command operation (an empty document matches every document).</summary>
    internal BsonDocument BuildFilter(in MongoNativeBuildContext context)
    {
        if (_filter is null)
        {
            return new BsonDocument();
        }

        var pipeline = _filter.Build(context);
        return pipeline[0]["$match"].AsBsonDocument;
    }

    /// <summary>The phase-1 pipeline of a two-phase operation: the source query's, ending in a projection of just each document's <c>_id</c>.</summary>
    internal BsonDocument[] BuildTargetPipeline(in MongoNativeBuildContext context)
    {
        var pipeline = _targets!.Build(context);

        // Last, after any ordering, paging or Distinct, so it cannot change which documents are selected; fewer bytes on the wire.
        // A fresh document per call, so no execution's output aliases another's.
        return [.. pipeline, new BsonDocument("$project", new BsonDocument("_id", 1))];
    }

    /// <summary>
    /// The aggregation expression of each self-referencing setter, keyed by stored path (the <c>$set</c> document the update pipeline
    /// needs). Empty when there is none.
    /// </summary>
    internal BsonDocument BuildSetValues(in MongoNativeBuildContext context)
        => _values is null ? new BsonDocument() : _values.Build(context)[0]["$set"].AsBsonDocument;
}

#endif
