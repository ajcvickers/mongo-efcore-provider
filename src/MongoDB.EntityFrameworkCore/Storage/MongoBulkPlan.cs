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
using System.Linq;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MongoDB.EntityFrameworkCore.Storage;

/// <summary>
/// Whether a bulk operation deletes or updates documents.
/// </summary>
internal enum MongoBulkOperationKind
{
    Delete,
    Update
}

/// <summary>
/// How a bulk operation is executed: a single server command (atomic per document only, not across documents), or the
/// transactional two-phase (collect target <c>_id</c>s, then act by <c>$in</c>) strategy.
/// </summary>
internal enum MongoBulkStrategy
{
    SingleCommand,
    TwoPhase
}

/// <summary>
/// The values of <c>Phase</c> on the bulk operation event data: the database round trip an event describes.
/// </summary>
internal static class MongoBulkPhase
{
    /// <summary>The one server command of a <see cref="MongoBulkStrategy.SingleCommand"/> operation.</summary>
    public const string Command = "Command";

    /// <summary>The read that collects the target <c>_id</c>s of a <see cref="MongoBulkStrategy.TwoPhase"/> operation.</summary>
    public const string ReadTargets = "ReadTargets";

    /// <summary>One batch of writes by <c>_id</c> of a <see cref="MongoBulkStrategy.TwoPhase"/> operation.</summary>
    public const string WriteTargets = "WriteTargets";
}

/// <summary>
/// The update an <c>ExecuteUpdate</c> sends: a plain update document (<c>{ $set: { ... } }</c>), or an update pipeline (a list
/// of stages, when a value reads the document). Plain data: the driver's update types are only made at the call, by <see cref="ToDefinition"/>.
/// </summary>
internal sealed class MongoBulkUpdate
{
    private readonly BsonDocument? _document;
    private readonly BsonDocument[]? _pipeline;

    private MongoBulkUpdate(BsonDocument? document, BsonDocument[]? pipeline)
    {
        _document = document;
        _pipeline = pipeline;
    }

    /// <summary>An update document with update operators, such as <c>{ $set: { A: 1 } }</c>.</summary>
    public static MongoBulkUpdate FromDocument(BsonDocument document) => new(document, null);

    /// <summary>An update pipeline, whose stages can use aggregation expressions that read the document.</summary>
    public static MongoBulkUpdate FromPipeline(BsonDocument[] pipeline) => new(null, pipeline);

    /// <summary>The update as the driver's <c>UpdateMany</c> takes it.</summary>
    public UpdateDefinition<BsonDocument> ToDefinition()
        => _pipeline is { } pipeline ? (PipelineDefinition<BsonDocument, BsonDocument>)pipeline : _document!;

    /// <summary>The update as BSON, for the command logged with sensitive-data logging on.</summary>
    public BsonValue ToBson() => _pipeline is { } pipeline ? new BsonArray(pipeline) : _document!;
}

/// <summary>
/// The phase-1 query of a two-phase operation, yielding each target's <c>_id</c>: a native aggregation pipeline the executor runs with
/// <c>Aggregate</c>, or (for <c>MongoQueryProvider.DriverLinq</c>, and a native query that cannot be lowered) the driver's LINQ query.
/// </summary>
internal sealed class MongoBulkTargetQuery
{
    /// <summary>The native pipeline, or <see langword="null"/> when <see cref="Linq"/> is used.</summary>
    public BsonDocument[]? Pipeline { get; init; }

    /// <summary>The driver-LINQ query over the raw stored documents, or <see langword="null"/> when <see cref="Pipeline"/> is used.</summary>
    public IQueryable<BsonDocument>? Linq { get; init; }
}

/// <summary>
/// Compile-time plan describing a bulk <c>ExecuteDelete</c>/<c>ExecuteUpdate</c> operation, produced by the query
/// pipeline and consumed by <see cref="MongoBulkOperationExecutor"/> at execution time. The delegates defer the
/// (runtime, parameter-dependent) translation of the filter / update / target-id query to the Query area while the
/// executor owns the driver writes, transaction orchestration, and diagnostics.
/// <para>
/// Exactly one delegate set is populated per (<see cref="Strategy"/>, <see cref="Kind"/>) combination:
/// <list type="bullet">
/// <item>(<see cref="MongoBulkStrategy.SingleCommand"/>, <see cref="MongoBulkOperationKind.Delete"/>) → <see cref="BuildFilter"/></item>
/// <item>(<see cref="MongoBulkStrategy.SingleCommand"/>, <see cref="MongoBulkOperationKind.Update"/>) → <see cref="BuildFilter"/> + <see cref="BuildUpdate"/></item>
/// <item>(<see cref="MongoBulkStrategy.TwoPhase"/>, <see cref="MongoBulkOperationKind.Delete"/>) → <see cref="BuildTargetIdQuery"/></item>
/// <item>(<see cref="MongoBulkStrategy.TwoPhase"/>, <see cref="MongoBulkOperationKind.Update"/>) → <see cref="BuildTargetIdQuery"/> + <see cref="BuildUpdate"/></item>
/// </list>
/// </para>
/// </summary>
internal sealed class MongoBulkPlan
{
    /// <summary>Whether this operation deletes or updates documents.</summary>
    public required MongoBulkOperationKind Kind { get; init; }

    /// <summary>The execution strategy: a single server command (atomic per document only), or the transactional two-phase strategy.</summary>
    public required MongoBulkStrategy Strategy { get; init; }

    /// <summary>The MongoDB collection the operation targets.</summary>
    public required string CollectionName { get; init; }

    /// <summary>
    /// Whether the filter, the update and the target-id query are rendered by the provider's own translator (<see langword="true"/>), or
    /// by the driver-LINQ bridge (<c>MongoQueryProvider.DriverLinq</c>, or a shape the translator declined under <c>Native</c>).
    /// </summary>
    public bool IsNative { get; init; }

    /// <summary>Builds the server-side filter for a single-command operation. <see langword="null"/> for two-phase.</summary>
    public Func<QueryContext, BsonDocument>? BuildFilter { get; init; }

    /// <summary>Builds the server-side update. <see langword="null"/> for deletes.</summary>
    public Func<QueryContext, MongoBulkUpdate>? BuildUpdate { get; init; }

    /// <summary>Builds the phase-1 read query yielding the target documents. <see langword="null"/> for single-command.</summary>
    public Func<QueryContext, MongoBulkTargetQuery>? BuildTargetIdQuery { get; init; }

    /// <summary>
    /// Wraps a driver translation failure raised while the phase-1 query is first enumerated (the driver translates a LINQ query lazily,
    /// when it runs) as EF's canonical non-query translation failure, so it reads like a failure from <see cref="BuildFilter"/> or
    /// <see cref="BuildUpdate"/> rather than a raw driver exception. <see langword="null"/> for single-command.
    /// </summary>
    public Func<Exception, QueryContext, InvalidOperationException>? TranslationFailed { get; init; }
}

#endif
