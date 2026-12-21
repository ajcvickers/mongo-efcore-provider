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
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.FunctionalTests.ComplexTypes;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Storage;
using Xunit;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

public class ExecuteDeleteTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    private class Order
    {
        public ObjectId _id { get; set; }
        public string Status { get; set; } = null!; // mapped to "state" via HasElementName
        public int Quantity { get; set; }
    }

    private static readonly Action<ModelBuilder> ConfigureModel = mb =>
    {
        mb.Entity<Order>().Property(e => e.Status).HasElementName("state");
    };

    // Runs the sync or the genuinely async operation, so each theory case exercises its own implementation.
    private static async Task<int> Delete<T>(IQueryable<T> source, bool async) where T : class
        => async ? await source.ExecuteDeleteAsync() : source.ExecuteDelete();

    // loggerFactory comes FIRST so the existing [CallerMemberName] collection name still applies when it is omitted or passed alone.
    // `async` is part of the collection name: both cases of a theory share one [CallerMemberName], and CreateCollection reuses an existing
    // collection, so without it the second case would run against the first case's leftovers.
    private SingleEntityDbContext<Order> CreateSeededContext(
        Microsoft.Extensions.Logging.LoggerFactory? loggerFactory = null, bool async = false, [CallerMemberName] string? collectionName = null)
    {
        var collection = database.CreateCollection<Order>(collectionName, async);

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seedDb.AddRange(
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 30 });
            seedDb.SaveChanges();
        }

        return loggerFactory == null
            ? SingleEntityDbContext.Create(collection, ConfigureModel)
            : SingleEntityDbContext.Create(collection, loggerFactory, ConfigureModel);
    }

    [Fact]
    public void ExecuteDelete_with_predicate_deletes_matching_and_returns_count()
    {
        using var db = CreateSeededContext();

        var deleted = db.Entities.Where(o => o.Status == "open").ExecuteDelete();

        Assert.Equal(2, deleted);
        Assert.Equal(1, db.Entities.Count());
        Assert.Equal("closed", db.Entities.Single().Status);
    }

    [Fact]
    public async Task ExecuteDeleteAsync_with_predicate_deletes_matching_and_returns_count()
    {
        using var db = CreateSeededContext();

        var deleted = await db.Entities.Where(o => o.Quantity >= 20).ExecuteDeleteAsync();

        Assert.Equal(2, deleted);
        Assert.Equal(1, db.Entities.Count());
        Assert.Equal(10, db.Entities.Single().Quantity);
    }

    [Fact]
    public void ExecuteDelete_without_predicate_deletes_everything()
    {
        using var db = CreateSeededContext();

        var deleted = db.Entities.ExecuteDelete();

        Assert.Equal(3, deleted);
        Assert.Equal(0, db.Entities.Count());
    }

    [Fact]
    public void ExecuteDelete_with_OrderBy_and_no_Take_deletes_everything()
    {
        // OrderBy alone (without Skip/Take) triggers the two-phase path but deletes all documents —
        // semantically equivalent to the single-command path.
        using var db = CreateSeededContext();

        var deleted = db.Entities.OrderBy(o => o.Quantity).ExecuteDelete();

        Assert.Equal(3, deleted);
        Assert.Equal(0, db.Entities.Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_logs_ExecutedBulkDelete_event_with_count(bool async)
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        var collection = database.CreateCollection<Order>(nameof(ExecuteDelete_logs_ExecutedBulkDelete_event_with_count), async);

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seedDb.AddRange(
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 30 });
            seedDb.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection, loggerFactory, ConfigureModel);

        var deleted = async
            ? await db.Entities.Where(o => o.Status == "open").ExecuteDeleteAsync()
            : db.Entities.Where(o => o.Status == "open").ExecuteDelete();

        Assert.Equal(2, deleted);

        var executingMessage = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutingBulkDelete);
        Assert.Contains("Executing Bulk Delete", executingMessage);
        Assert.Contains($"Collection='{collection.CollectionNamespace}'", executingMessage);

        var executedMessage = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedBulkDelete);
        Assert.Contains("Executed Bulk Delete", executedMessage);
        Assert.Contains($"Collection='{collection.CollectionNamespace}'", executedMessage);
        Assert.Contains("Deleted=2", executedMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_with_two_Where_clauses_deletes_matching_both_and_returns_count(bool async)
    {
        using var db = CreateSeededContext(async: async);

        var deleted = await Delete(
            db.Entities
                .Where(o => o.Status == "open")
                .Where(o => o.Quantity >= 20),
            async);

        Assert.Equal(1, deleted);
        Assert.Equal(2, db.Entities.Count());
        Assert.DoesNotContain(db.Entities.ToList(), o => o.Status == "open" && o.Quantity >= 20);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_with_OrderBy_Take_deletes_lowest_quantities(bool async)
    {
        using var db = CreateSeededContext(async: async);

        var deleted = await Delete(db.Entities.OrderBy(o => o.Quantity).Take(2), async);

        Assert.Equal(2, deleted);
        var remaining = db.Entities.OrderBy(o => o.Quantity).ToList();
        Assert.Single(remaining);
        Assert.Equal(30, remaining[0].Quantity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_with_Where_and_Skip_Take_scopes_to_window(bool async)
    {
        using var db = CreateSeededContext(async: async);

        var deleted = await Delete(db.Entities.Where(o => o.Status == "open").OrderBy(o => o.Quantity).Skip(1).Take(1), async);

        Assert.Equal(1, deleted);
        Assert.Equal(2, db.Entities.Count());
        Assert.DoesNotContain(db.Entities.ToList(), o => o.Quantity == 20);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_empty_target_returns_zero(bool async)
    {
        using var db = CreateSeededContext(async: async);

        var deleted = await Delete(db.Entities.Where(o => o.Status == "nonexistent").OrderBy(o => o.Quantity).Take(5), async);

        Assert.Equal(0, deleted);
        Assert.Equal(3, db.Entities.Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_rolls_back_inside_user_transaction(bool async)
    {
        using var db = CreateSeededContext(async: async);
        await using (var tx = async ? await db.Database.BeginTransactionAsync() : db.Database.BeginTransaction())
        {
            var deleted = await Delete(db.Entities.OrderBy(o => o.Quantity).Take(2), async);
            Assert.Equal(2, deleted);
            if (async)
            {
                await tx.RollbackAsync();
            }
            else
            {
                tx.Rollback();
            }
        }

        Assert.Equal(3, db.Entities.Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_with_AutoTransactionBehavior_Never_throws_and_changes_nothing(bool async)
    {
        using var db = CreateSeededContext(async: async);
        db.Database.AutoTransactionBehavior = AutoTransactionBehavior.Never;

        // The async case throws before its first await; ThrowsAsync pins that the failure still surfaces through the returned task.
        var ex = async
            ? await Assert.ThrowsAsync<InvalidOperationException>(() => db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDeleteAsync())
            : Assert.Throws<InvalidOperationException>(() => db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDelete());

        Assert.Contains("AutoTransactionBehavior", ex.Message);
        Assert.Equal(3, db.Entities.Count()); // nothing deleted
    }

    [Fact]
    public void ExecuteDelete_single_command_with_AutoTransactionBehavior_Never_still_works()
    {
        using var db = CreateSeededContext();
        db.Database.AutoTransactionBehavior = AutoTransactionBehavior.Never;

        // Where-only path is single-command and needs no transaction — Never must not affect it.
        var deleted = db.Entities.Where(o => o.Status == "open").ExecuteDelete();

        Assert.Equal(2, deleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_with_Distinct_deletes_matching(bool async)
    {
        // Distinct on a root entity triggers the two-phase execution path: phase 1 reads the
        // distinct matching _ids, phase 2 deletes by { _id: { $in: [...] } }.
        using var db = CreateSeededContext(async: async);

        var deleted = await Delete(db.Entities.Where(o => o.Status == "open").Distinct(), async);

        Assert.Equal(2, deleted);
        Assert.Equal(1, db.Entities.Count());
        Assert.Equal("closed", db.Entities.Single().Status);
    }

    // There is deliberately no end-to-end test for a two-phase operation on a standalone (non-transactional) deployment: CI and local runs use a
    // replica set, and an always-skipped empty test only looks like coverage. The error classification that maps the two standalone failure
    // shapes to the actionable message is unit-tested server-free in UnitTests/Storage/BulkTransactionErrorClassificationTests.cs.

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_logs_ExecutingBulkDelete_with_target_count(bool async)
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        var collection = database.CreateCollection<Order>(
            nameof(ExecuteDelete_two_phase_logs_ExecutingBulkDelete_with_target_count), async);

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seedDb.AddRange(
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 30 });
            seedDb.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection, loggerFactory, ConfigureModel);

        // Two-phase path: OrderBy + Take triggers phase-1 id selection then phase-2 DeleteByIds.
        var deleted = async
            ? await db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDeleteAsync()
            : db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDelete();

        Assert.Equal(2, deleted);

        // Each phase is its own round trip with its own pair of events: the read of the target ids, then the write by _id.
        var readingMessage = spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutingBulkDelete, "ReadTargets");
        Assert.Contains("Targets=-", readingMessage);
        var readMessage = spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutedBulkDelete, "ReadTargets");
        Assert.Contains("Targets=2,", readMessage);
        Assert.Contains("Deleted=0", readMessage);

        var executingMessage = spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutingBulkDelete, "WriteTargets");
        Assert.Contains("Executing Bulk Delete", executingMessage);
        Assert.Contains($"Collection='{collection.CollectionNamespace}'", executingMessage);
        Assert.Contains("Strategy=TwoPhase", executingMessage);
        Assert.Contains("Targets=2,", executingMessage);
        var executedMessage = spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutedBulkDelete, "WriteTargets");
        Assert.Contains("Deleted=2", executedMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_commits_inside_user_transaction(bool async)
    {
        using var db = CreateSeededContext(async: async);
        await using (var tx = async ? await db.Database.BeginTransactionAsync() : db.Database.BeginTransaction())
        {
            // Two-phase runs on the ambient session; the provider must NOT commit the user's transaction.
            var deleted = await Delete(db.Entities.OrderBy(o => o.Quantity).Take(2), async);
            Assert.Equal(2, deleted);
            if (async)
            {
                await tx.CommitAsync();
            }
            else
            {
                tx.Commit();
            }
        }

        Assert.Equal(1, db.Entities.Count());
        Assert.Equal(30, db.Entities.Single().Quantity);
    }

    private class LineItem
    {
        public int OrderId { get; set; }
        public int ProductId { get; set; }
        public string Status { get; set; } = null!;
        public int Quantity { get; set; }
    }

    private static readonly Action<ModelBuilder> ConfigureCompositeKeyModel = mb =>
    {
        // Composite primary key maps to a composite _id sub-document in MongoDB.
        mb.Entity<LineItem>().HasKey(e => new { e.OrderId, e.ProductId });
    };

    private SingleEntityDbContext<LineItem> CreateSeededCompositeKeyContext(bool async = false, [CallerMemberName] string? collectionName = null)
    {
        var collection = database.CreateCollection<LineItem>(collectionName, async);

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureCompositeKeyModel))
        {
            seedDb.AddRange(
                new LineItem { OrderId = 1, ProductId = 1, Status = "open", Quantity = 10 },
                new LineItem { OrderId = 1, ProductId = 2, Status = "open", Quantity = 20 },
                new LineItem { OrderId = 2, ProductId = 1, Status = "closed", Quantity = 30 });
            seedDb.SaveChanges();
        }

        return SingleEntityDbContext.Create(collection, ConfigureCompositeKeyModel);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_with_composite_key_deletes_targeted_rows(bool async)
    {
        using var db = CreateSeededCompositeKeyContext(async);

        // Two-phase on a composite-key entity: phase 1 must collect composite _id sub-documents,
        // phase 2 deletes by { _id: { $in: [ { OrderId, ProductId }, ... ] } }.
        var deleted = await Delete(db.Entities.OrderBy(o => o.Quantity).Take(2), async);

        Assert.Equal(2, deleted);
        var remaining = db.Entities.Single();
        Assert.Equal(30, remaining.Quantity);
    }

    // Not a MongoTransaction, so it carries no session: joined as-is, both phases would run outside any transaction.
    private sealed class NotAMongoTransaction : IDbContextTransaction
    {
        public Guid TransactionId { get; } = Guid.NewGuid();
        public void Commit() { }
        public void Rollback() { }
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_with_a_foreign_ambient_transaction_throws_rather_than_running_unprotected(bool async)
    {
        // One collection per row: the helper names it from the method, and both rows share a method.
        using var db = CreateSeededContext(
            collectionName: $"{nameof(ExecuteDelete_two_phase_with_a_foreign_ambient_transaction_throws_rather_than_running_unprotected)}_{async}");
        ((MongoTransactionManager)db.Database.GetService<IDbContextTransactionManager>()).CurrentTransaction = new NotAMongoTransaction();

        var ex = async
            ? await Assert.ThrowsAsync<InvalidOperationException>(() => db.Entities.OrderBy(o => o.Quantity).Take(1).ExecuteDeleteAsync())
            : Assert.Throws<InvalidOperationException>(() => db.Entities.OrderBy(o => o.Quantity).Take(1).ExecuteDelete());

        Assert.Contains("MongoDB transaction", ex.Message);

        // Nothing was deleted: the guard fires before either phase runs.
        ((MongoTransactionManager)db.Database.GetService<IDbContextTransactionManager>()).CurrentTransaction = null;
        Assert.Equal(3, db.Entities.Count());
    }

    // Phase 1 is translated by the driver when its query is first enumerated, so a source that only fails there (a GroupBy subquery
    // inside the Where) used to surface as a raw driver ExpressionNotSupportedException instead of EF's canonical translation failure.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_with_a_source_the_driver_cannot_translate_reports_a_translation_failure(bool async)
    {
        using var db = CreateSeededContext(collectionName: $"{nameof(ExecuteDelete_two_phase_with_a_source_the_driver_cannot_translate_reports_a_translation_failure)}_{async}");
        var source = db.Entities.Where(o => db.Entities.GroupBy(x => x.Status).Count() > 1).OrderBy(o => o.Quantity).Take(1);

        var ex = async
            ? await Assert.ThrowsAsync<InvalidOperationException>(() => source.ExecuteDeleteAsync())
            : Assert.Throws<InvalidOperationException>(() => source.ExecuteDelete());

        Assert.Contains("could not be translated", ex.Message);
        Assert.Equal(3, db.Entities.Count());
    }

    // The driver's own translation failure prints the failing expression with its constants and captured values inlined. An exception message
    // is often logged or shown, so none of that may reach the exception (message or inner exception).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_translation_failure_does_not_echo_predicate_values(bool async)
    {
        using var db = CreateSeededContext(async: async);
        var captured = "SECRET-CAPTURED-VALUE";
        var source = db.Entities
            .Where(o => db.Entities.Where(x => x.Status == "SECRET-LITERAL-VALUE" && x.Status == captured).GroupBy(x => x.Status).Count() > 1)
            .OrderBy(o => o.Quantity).Take(1);

        var ex = async
            ? await Assert.ThrowsAsync<InvalidOperationException>(() => source.ExecuteDeleteAsync())
            : Assert.Throws<InvalidOperationException>(() => source.ExecuteDelete());

        Assert.Contains("could not be translated", ex.Message);
        for (Exception? e = ex; e != null; e = e.InnerException)
        {
            Assert.DoesNotContain("SECRET-LITERAL-VALUE", e.Message);
            Assert.DoesNotContain("SECRET-CAPTURED-VALUE", e.Message);
        }
    }

    // With sensitive-data logging on the driver's description is kept, as it is in the bulk Command.
    [Fact]
    public void ExecuteDelete_two_phase_translation_failure_keeps_the_driver_detail_with_sensitive_logging()
    {
        var collection = database.CreateCollection<Order>();
        using var db = SingleEntityDbContext.Create(collection, ConfigureModel, optionsBuilderAction: o => o.EnableSensitiveDataLogging());
        var source = db.Entities
            .Where(o => db.Entities.Where(x => x.Status == "VISIBLE-LITERAL").GroupBy(x => x.Status).Count() > 1)
            .OrderBy(o => o.Quantity).Take(1);

        var ex = Assert.Throws<InvalidOperationException>(() => source.ExecuteDelete());

        var all = new System.Text.StringBuilder();
        for (Exception? e = ex; e != null; e = e.InnerException)
        {
            all.AppendLine(e.Message);
        }

        if (MongoDB.EntityFrameworkCore.FunctionalTests.Utilities.TestQueryProvider.IsNativeOnly)
        {
            // No driver is involved, so there is no driver description to keep: the refusal is the provider's own, which prints the
            // shape with its constants masked.
            Assert.Contains("could not be translated", all.ToString());
            Assert.Contains("NativeOnly forbids the driver-LINQ fallback", all.ToString());
            Assert.DoesNotContain("VISIBLE-LITERAL", all.ToString());
            return;
        }

        Assert.Contains("VISIBLE-LITERAL", all.ToString());
    }

    // The mapping is narrow on purpose: phase 1 is an I/O site, so cancellation must propagate as itself, not be relabelled as a
    // translation failure.
    [Fact]
    public async Task ExecuteDelete_two_phase_cancellation_is_not_reported_as_a_translation_failure()
    {
        using var db = CreateSeededContext();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var ex = await Record.ExceptionAsync(
            () => db.Entities.OrderBy(o => o.Quantity).Take(1).ExecuteDeleteAsync(cancelled.Token));

        Assert.IsAssignableFrom<OperationCanceledException>(ex);
        Assert.Equal(3, db.Entities.Count());
    }

    // Cancelling AFTER phase 1 has succeeded: a token cancelled before the first command means no transaction is ever started
    // server-side, so there would be nothing to abort. The cancel fires from the aggregate's CommandSucceededEvent, which the driver raises
    // synchronously on the receive path before phase 1's result unwinds, so phase 2 then observes a cancelled token and the operation fails
    // with the transaction open. Cleanup must still send abortTransaction, and the server must acknowledge it; with the caller's cancelled
    // token passed to the rollback the driver drops the command before it reaches the wire and the transaction lingers.
    [Fact]
    public async Task ExecuteDeleteAsync_two_phase_cancelled_after_phase_1_still_aborts_the_transaction_on_the_wire()
    {
        var collection = database.CreateCollection<Order>();
        using (var seed = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seed.AddRange(
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 30 });
            seed.SaveChanges();
        }

        using var cts = new CancellationTokenSource();
        var cancelled = 0;
        using var capture = new CommandCapture(
            database,
            e =>
            {
                if (e.CommandName == "aggregate" && Interlocked.Exchange(ref cancelled, 1) == 0)
                {
                    cts.Cancel();
                }
            });

        using (var db = SingleEntityDbContext.Create(capture.Collection(collection), ConfigureModel))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDeleteAsync(cts.Token));
        }

        Assert.True(capture.Named("abortTransaction").Count == 1, $"Commands sent: {string.Join(", ", capture.Names())}");
        Assert.Equal(1, capture.SucceededCount("abortTransaction"));

        // And nothing was deleted.
        using var check = SingleEntityDbContext.Create(collection, ConfigureModel);
        Assert.Equal(3, check.Entities.Count());
    }

    // Phase 2 filters on _id alone and never re-evaluates the predicate, so isolation is what keeps it from acting on a document that no
    // longer matches. That only holds if phase 1 reads INSIDE the transaction: the phase-1 query binds the transaction's session when it
    // is built, so building it before the transaction starts (it was, briefly, hoisted there) silently reads outside it. Counts and
    // results cannot tell the difference, so this checks the command itself.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_reads_its_target_ids_inside_the_transaction(bool async)
    {
        var collection = database.CreateCollection<Order>($"{nameof(ExecuteDelete_two_phase_reads_its_target_ids_inside_the_transaction)}_{async}");
        using (var seed = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seed.AddRange(
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20 });
            seed.SaveChanges();
        }

        using var capture = new CommandCapture(database);
        using var db = SingleEntityDbContext.Create(capture.Collection(collection), ConfigureModel);

        var deleted = async
            ? await db.Entities.OrderBy(o => o.Quantity).Take(1).ExecuteDeleteAsync()
            : db.Entities.OrderBy(o => o.Quantity).Take(1).ExecuteDelete();

        Assert.Equal(1, deleted);
        var phase1 = Assert.Single(capture.Named("aggregate"));
        Assert.True(phase1.Contains("txnNumber"), $"The phase-1 read ran outside the transaction. Its fields: {string.Join(", ", phase1.Names)}");
        Assert.True(Assert.Single(capture.Named("delete")).Contains("txnNumber"), "The phase-2 delete ran outside the transaction.");
    }

    // Ordering and Distinct do not change which documents are affected, so they must not demand a transaction, read every match to the
    // client, or make the server sort for nothing (an unindexed blocking sort over 100 MB fails outright).
    [Fact]
    public void ExecuteDelete_with_OrderBy_and_no_paging_uses_the_single_command_path()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = CreateSeededContext(loggerFactory);

        var deleted = db.Entities.Where(o => o.Status == "open").OrderBy(o => o.Quantity).ExecuteDelete();

        Assert.Equal(2, deleted);
        Assert.Contains("Strategy=SingleCommand", spyLogger.GetLogMessageByEventId(MongoEventId.ExecutingBulkDelete));
    }

    [Fact]
    public void ExecuteDelete_with_ThenBy_mid_chain_and_no_paging_uses_the_single_command_path()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = CreateSeededContext(loggerFactory);

        var deleted = db.Entities.OrderBy(o => o.Quantity).ThenByDescending(o => o.Status).Where(o => o.Status == "open").ExecuteDelete();

        Assert.Equal(2, deleted);
        Assert.Contains("Strategy=SingleCommand", spyLogger.GetLogMessageByEventId(MongoEventId.ExecutingBulkDelete));
    }

    [Fact]
    public void ExecuteDelete_with_Distinct_and_no_paging_uses_the_single_command_path()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = CreateSeededContext(loggerFactory);

        var deleted = db.Entities.Where(o => o.Status == "open").Distinct().ExecuteDelete();

        Assert.Equal(2, deleted);
        Assert.Contains("Strategy=SingleCommand", spyLogger.GetLogMessageByEventId(MongoEventId.ExecutingBulkDelete));
    }

    [Fact]
    public void ExecuteDelete_with_OrderBy_and_no_paging_works_under_AutoTransactionBehavior_Never()
    {
        using var db = CreateSeededContext();
        db.Database.AutoTransactionBehavior = AutoTransactionBehavior.Never;

        var deleted = db.Entities.Where(o => o.Status == "open").OrderBy(o => o.Quantity).ExecuteDelete();

        Assert.Equal(2, deleted);
    }

    [Fact]
    public void ExecuteDelete_with_Skip_and_no_Take_still_uses_the_two_phase_path()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = CreateSeededContext(loggerFactory);

        var deleted = db.Entities.OrderBy(o => o.Quantity).Skip(1).ExecuteDelete();

        Assert.Equal(2, deleted);
        Assert.Contains(
            "Strategy=TwoPhase", spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutingBulkDelete, "WriteTargets"));
        Assert.Equal("open", db.Entities.Single().Status);
    }

    // The filter builder steps over OrderBy rather than stopping at it; stopping would drop the inner Where and delete too much. The
    // predicates are chosen so that dropping EITHER one changes the result: Status == "open" matches {10, 20} and Quantity > 15 matches
    // {20, 30}, so only the conjunction deletes exactly one document.
    [Fact]
    public void ExecuteDelete_with_Where_either_side_of_OrderBy_applies_both_predicates()
    {
        using var db = CreateSeededContext();

        var deleted = db.Entities
            .Where(o => o.Status == "open")
            .OrderBy(o => o.Quantity)
            .Where(o => o.Quantity > 15)
            .ExecuteDelete();

        Assert.Equal(1, deleted);
        Assert.Equal(2, db.Entities.Count());
    }

    // The async phase-1 read drains the cursor by hand (rather than ToListAsync), so it must drain EVERY batch: 250 documents exceed the
    // default first batch (101), forcing getMore round trips. A drain loop that stopped after the first batch would delete far too few.
    [Fact]
    public async Task ExecuteDeleteAsync_two_phase_streams_every_id_across_multiple_getMore_batches()
    {
        var collection = database.CreateCollection<Order>();
        using (var seed = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            for (var i = 0; i < 250; i++)
            {
                seed.Add(new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = i });
            }

            seed.SaveChanges();
        }

        using var capture = new CommandCapture(database);
        int deleted;
        using (var db = SingleEntityDbContext.Create(capture.Collection(collection), ConfigureModel))
        {
            deleted = await db.Entities.OrderBy(o => o.Quantity).Skip(1).ExecuteDeleteAsync();
        }

        Assert.Equal(249, deleted);
        Assert.True(capture.Named("getMore").Count > 0, "the test must span more than one cursor batch to mean anything");

        using var check = SingleEntityDbContext.Create(collection, ConfigureModel);
        Assert.Equal(1, check.Entities.Count());
    }

    // The ceiling is shrunk to 2 so 7 documents span 4 batches. Observed on the wire: four delete commands, but ONE commitTransaction,
    // so the batches commit together; and the total counts every batch.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_splits_phase_2_across_batches_inside_one_transaction(bool async)
    {
        var collection = database.CreateCollection<Order>(nameof(ExecuteDelete_two_phase_splits_phase_2_across_batches_inside_one_transaction), async);
        using (var seed = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            for (var i = 0; i < 7; i++)
            {
                seed.Add(new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = i });
            }

            seed.SaveChanges();
        }

        using var capture = new CommandCapture(database);
        int deleted;
        using (MongoBulkOperationExecutor.OverrideMaxIdsPerBulkCommand(2))
        using (var db = SingleEntityDbContext.Create(capture.Collection(collection), ConfigureModel))
        {
            deleted = async
                ? await db.Entities.OrderBy(o => o.Quantity).Take(7).ExecuteDeleteAsync()
                : db.Entities.OrderBy(o => o.Quantity).Take(7).ExecuteDelete();
        }

        Assert.Equal(7, deleted);
        Assert.Equal(4, capture.Named("delete").Count);
        Assert.Single(capture.Named("commitTransaction"));

        using var check = SingleEntityDbContext.Create(collection, ConfigureModel);
        Assert.Equal(0, check.Entities.Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteUpdate_two_phase_splits_phase_2_across_batches_inside_one_transaction(bool async)
    {
        var collection = database.CreateCollection<Order>(nameof(ExecuteUpdate_two_phase_splits_phase_2_across_batches_inside_one_transaction), async);
        using (var seed = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            for (var i = 0; i < 7; i++)
            {
                seed.Add(new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = i });
            }

            seed.SaveChanges();
        }

        using var capture = new CommandCapture(database);
        int updated;
        using (MongoBulkOperationExecutor.OverrideMaxIdsPerBulkCommand(2))
        using (var db = SingleEntityDbContext.Create(capture.Collection(collection), ConfigureModel))
        {
            updated = async
                ? await db.Entities.OrderBy(o => o.Quantity).Take(7).ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "archived"))
                : db.Entities.OrderBy(o => o.Quantity).Take(7).ExecuteUpdate(s => s.SetProperty(o => o.Status, "archived"));
        }

        Assert.Equal(7, updated);
        Assert.Equal(4, capture.Named("update").Count);
        Assert.Single(capture.Named("commitTransaction"));

        using var check = SingleEntityDbContext.Create(collection, ConfigureModel);
        Assert.Equal(7, check.Entities.Count(o => o.Status == "archived"));
    }
}

#endif
