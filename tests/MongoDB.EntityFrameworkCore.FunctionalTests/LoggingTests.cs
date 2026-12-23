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

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Whippet;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Entities.Guides;
using MongoDB.EntityFrameworkCore.Storage;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;

namespace MongoDB.EntityFrameworkCore.FunctionalTests;

[XUnitCollection(nameof(SampleGuidesFixture))]
public class LoggingTests(SampleGuidesFixture fixture, ITestOutputHelper testOutputHelper)
{
    private readonly string _dbName = fixture.MongoDatabase.DatabaseNamespace.DatabaseName;

    [Fact]
    public void Query_writes_log_via_LogTo_with_mql_when_sensitive_logging()
    {
        List<string> logs = [];
        using var db = GuidesDbContext.Create(fixture.MongoDatabase, s =>
        {
            logs.Add(s);
            testOutputHelper.WriteLine(s);
        });

        var year = 1900;
        var items = db.Moons.Where(m => m.yearOfDiscovery > year && m.yearOfDiscovery < 2099).ToArray();

        Assert.NotEmpty(items);
        Assert.Contains(logs, l => l.Contains("Executed MQL query"));
        Assert.Contains(logs, l => l.Contains(".moons.aggregate([{ \"$match\" : { \"yearOfDiscovery\" : { \"$gt\" : 1900, \"$lt\" : 2099 } } }]"));
    }

    [Fact]
    public void First_writes_log_via_LogTo_with_mql_when_sensitive_logging()
    {
        List<string> logs = [];
        using var db = GuidesDbContext.Create(fixture.MongoDatabase, s =>
        {
            logs.Add(s);
            testOutputHelper.WriteLine(s);
        });

        var year = 1900;
        var item = db.Moons.FirstOrDefault(m => m.yearOfDiscovery > year && m.yearOfDiscovery != 1202);

        Assert.NotNull(item);
        Assert.Contains(logs, l => l.Contains("Executed MQL query"));
        Assert.Contains(logs, l =>
            l.Contains(_dbName +
                       ".moons.aggregate([{ \"$match\" : { \"yearOfDiscovery\" : { \"$gt\" : 1900, \"$ne\" : 1202 } } }, { \"$limit\" : 1 }])"));
    }

    [Fact]
    public void Single_writes_log_via_LogTo_with_mql_when_sensitive_logging()
    {
        List<string> logs = [];
        using var db = GuidesDbContext.Create(fixture.MongoDatabase, s =>
        {
            logs.Add(s);
            testOutputHelper.WriteLine(s);
        });

        var year = 1949;
        var item = db.Moons.SingleOrDefault(m => m.yearOfDiscovery == year && m.yearOfDiscovery != 1202);

        Assert.NotNull(item);
        Assert.Contains(logs, l => l.Contains("Executed MQL query"));
        var expected = TestQueryProvider.IsDriverLinq
            ? ".moons.aggregate([{ \"$match\" : { \"$and\" : [{ \"yearOfDiscovery\" : 1949 }, { \"yearOfDiscovery\" : { \"$ne\" : 1202 } }] } }, "
              + "{ \"$limit\" : 2 }]"
            : ".moons.aggregate([{ \"$match\" : { \"yearOfDiscovery\" : { \"$eq\" : 1949, \"$ne\" : 1202 } } }, { \"$limit\" : 2 }]";
        Assert.Contains(logs, l => l.Contains(_dbName + expected));
    }

    [Fact]
    public void Query_writes_log_via_LogTo_without_mql_when_no_sensitive_logging()
    {
        List<string> logs = [];
        using var db = GuidesDbContext.Create(fixture.MongoDatabase, s =>
        {
            logs.Add(s);
            testOutputHelper.WriteLine(s);
        }, sensitiveDataLogging: false);

        var year = 1900;
        var items = db.Moons.Where(m => m.yearOfDiscovery > year).ToArray();

        Assert.NotEmpty(items);
        Assert.Contains(logs, l => l.Contains("Executed MQL query"));
        Assert.Contains(logs, l => l.Contains($"{_dbName}.moons.aggregate([?])"));
        Assert.DoesNotContain(ExcludingContextInitialized(logs), l => l.Contains(year.ToString()));
    }

    [Fact]
    public void First_writes_log_via_LogTo_without_mql_when_no_sensitive_logging()
    {
        List<string> logs = [];
        using var db = GuidesDbContext.Create(fixture.MongoDatabase, s =>
        {
            logs.Add(s);
            testOutputHelper.WriteLine(s);
        }, sensitiveDataLogging: false);

        var year = 1901;
        var item = db.Moons.First(m => m.yearOfDiscovery > year);

        Assert.NotNull(item);
        Assert.Contains(logs, l => l.Contains("Executed MQL query"));
        Assert.Contains(logs, l => l.Contains($"{_dbName}.moons.aggregate([?])"));
        Assert.DoesNotContain(ExcludingContextInitialized(logs), l => l.Contains("1901"));
    }

    [Fact]
    public void Single_writes_log_via_LogTo_without_mql_when_no_sensitive_logging()
    {
        List<string> logs = [];
        using var db = GuidesDbContext.Create(fixture.MongoDatabase, s =>
        {
            logs.Add(s);
            testOutputHelper.WriteLine(s);
        }, sensitiveDataLogging: false);

        var year = 1949;
        var item = db.Moons.Single(m => m.yearOfDiscovery == year);

        Assert.NotNull(item);
        Assert.Contains(logs, l => l.Contains("Executed MQL query"));
        Assert.Contains(logs, l => l.Contains($"{_dbName}.moons.aggregate([?])"));
        Assert.DoesNotContain(ExcludingContextInitialized(logs), l => l.Contains("1949"));
    }

    [Fact]
    public void Query_writes_event_via_LoggerFactory_with_mql_when_sensitive_logging()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = GuidesDbContext.Create(fixture.MongoDatabase, null, loggerFactory);

        var year = 1900;
        var items = db.Moons.Where(m => m.yearOfDiscovery > year).ToArray();

        Assert.NotEmpty(items);

        var message = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("Executed MQL query", message);
        Assert.Contains(_dbName + ".moons.aggregate([{ \"$match\" : { \"yearOfDiscovery\" : { \"$gt\" : 1900 } } }])",
            message);
    }

    [Fact]
    public void First_writes_event_via_LoggerFactory_with_mql_when_sensitive_logging()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = GuidesDbContext.Create(fixture.MongoDatabase, null, loggerFactory);

        var year = 1900;
        var item = db.Moons.First(m => m.yearOfDiscovery > year);

        Assert.NotNull(item);

        var message = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("Executed MQL query", message);
        Assert.Contains(
            _dbName
            + ".moons.aggregate([{ \"$match\" : { \"yearOfDiscovery\" : { \"$gt\" : 1900 } } }, { \"$limit\" : 1 }])",
            message);
    }

    [Fact]
    public void Single_writes_event_via_LoggerFactory_with_mql_when_sensitive_logging()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = GuidesDbContext.Create(fixture.MongoDatabase, null, loggerFactory);

        var year = 1949;
        var item = db.Moons.Single(m => m.yearOfDiscovery == year);

        Assert.NotNull(item);

        var message = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("Executed MQL query", message);
        Assert.Contains(
            _dbName + ".moons.aggregate([{ \"$match\" : { \"yearOfDiscovery\" : " + Eq1949 + " } }, { \"$limit\" : 2 }])",
            message);
    }

    [Fact]
    public void Query_writes_event_via_LoggerFactory_without_mql_when_no_sensitive_logging()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = GuidesDbContext.Create(fixture.MongoDatabase, null, loggerFactory, sensitiveDataLogging: false);

        var year = 1901;
        var items = db.Moons.Where(m => m.yearOfDiscovery > year).ToArray();

        Assert.NotEmpty(items);

        var message = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("Executed MQL query", message);
        Assert.Contains($"{_dbName}.moons.aggregate([?])", message);
        Assert.DoesNotContain("1901", message);
    }

    [Fact]
    public void First_writes_event_via_LoggerFactory_without_mql_when_no_sensitive_logging()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = GuidesDbContext.Create(fixture.MongoDatabase, null, loggerFactory, sensitiveDataLogging: false);

        var year = 1901;
        var item = db.Moons.FirstOrDefault(m => m.yearOfDiscovery > year);

        Assert.NotNull(item);

        var message = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("Executed MQL query", message);
        Assert.Contains($"{_dbName}.moons.aggregate([?])", message);
        Assert.DoesNotContain("1901", message);
    }

    [Fact]
    public void Single_writes_event_via_LoggerFactory_without_mql_when_no_sensitive_logging()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = GuidesDbContext.Create(fixture.MongoDatabase, null, loggerFactory, sensitiveDataLogging: false);

        var year = 1901;
        var item = db.Moons.SingleOrDefault(m => m.yearOfDiscovery > year);

        Assert.NotNull(item);

        var message = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("Executed MQL query", message);
        Assert.Contains($"{_dbName}.moons.aggregate([?])", message);
        Assert.DoesNotContain("1901", message);
    }

    [Fact]
    public void Single_writes_event_via_LoggerFactory_with_mql_even_when_linq_driver_throws()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        var brokenDatabase = TestServer.BrokenClient.GetDatabase("na");
        using var db = GuidesDbContext.Create(brokenDatabase, null, loggerFactory, sensitiveDataLogging: true);

        var year = 1949;
        Assert.Throws<TimeoutException>(() => db.Moons.SingleOrDefault(m => m.yearOfDiscovery == year));

        var message = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("Executed MQL query", message);
        Assert.Contains("na.moons.aggregate([{ \"$match\" : { \"yearOfDiscovery\" : " + Eq1949 + " } }, { \"$limit\" : 2 }])",
            message);
    }

    [Fact]
    public void Where_writes_event_via_LoggerFactory_with_mql_even_when_linq_driver_throws()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        var brokenDatabase = TestServer.BrokenClient.GetDatabase("na");
        using var db = GuidesDbContext.Create(brokenDatabase, null, loggerFactory, sensitiveDataLogging: true);

        var year = 1949;
        Assert.Throws<TimeoutException>(() => db.Moons.Where(m => m.yearOfDiscovery == year).ToList());

        var message = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("Executed MQL query", message);
        Assert.Contains("na.moons.aggregate([{ \"$match\" : { \"yearOfDiscovery\" : " + Eq1949 + " } }])",
            message);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task SaveChanges_writes_events_to_log_via_LogTo_with_counts(bool fail, bool async)
    {
        List<string> logs = [];

        var guidesFixture = new SampleGuidesFixture();
        await guidesFixture.InitializeAsync();

        await using var db = GuidesDbContext.Create(guidesFixture.MongoDatabase, s =>
        {
            logs.Add(s);
            testOutputHelper.WriteLine(s);
        });

        db.Planets.RemoveRange(db.Planets.Where(m => m.name.StartsWith("M")));
        foreach (var planet in db.Planets.Where(m => m.hasRings))
        {
            planet.hasRings = false;
        }

        var newPlanetId = fail
            ? ObjectId.Parse("621ff30d2a3e781873fcb661")
            : ObjectId.GenerateNewId();
        db.Planets.Add(new Planet { _id = newPlanetId, name = "Proxima Centauri d", hasRings = false, orderFromSun = -1 });

        if (!fail)
        {
            var result = async ? await db.SaveChangesAsync() : db.SaveChanges();
            Assert.Equal(7, result);
        }
        else
        {
            if (async)
            {
                await Assert.ThrowsAsync<MongoBulkWriteException<BsonDocument>>(() => db.SaveChangesAsync());
            }
            else
            {
                Assert.Throws<MongoBulkWriteException<BsonDocument>>(() => db.SaveChanges());
            }
        }

        var usingTransactions = db.Database.AutoTransactionBehavior != AutoTransactionBehavior.Never;
        if (usingTransactions)
        {
            Assert.Contains("Beginning transaction", AssertSingleLogEntry(logs, MongoEventId.TransactionStarting));
            Assert.Contains("Began transaction", AssertSingleLogEntry(logs, MongoEventId.TransactionStarted));
        }

        var executingBulkLog = Assert.Single(logs, l => l.Contains("MongoEventId.ExecutingBulkWrite"));
        Assert.Contains("Executing Bulk Write", executingBulkLog);
        Assert.Contains($"Collection='{guidesFixture.MongoDatabase.DatabaseNamespace.DatabaseName}.planets'", executingBulkLog);
        Assert.Contains("Insertions=1, Deletions=2, Modifications=4", executingBulkLog);

        if (!fail)
        {
            var executedBulkLog = Assert.Single(logs, l => l.Contains("MongoEventId.ExecutedBulkWrite"));
            Assert.Contains("Executed Bulk Write", executedBulkLog);
            Assert.Contains($"Collection='{guidesFixture.MongoDatabase.DatabaseNamespace.DatabaseName}.planets'", executedBulkLog);
            Assert.Contains("Inserted=1, Deleted=2, Modified=4", executedBulkLog);
        }
        else
        {
            Assert.DoesNotContain(logs, l => l.Contains("MongoEventId.ExecutedBulkWrite"));
        }

        if (usingTransactions)
        {
            if (fail)
            {
                Assert.Contains("Rolling back transaction.", AssertSingleLogEntry(logs, MongoEventId.TransactionRollingBack));
                Assert.Contains("Rolled back transaction.", AssertSingleLogEntry(logs, MongoEventId.TransactionRolledBack));
            }
            else
            {
                Assert.Contains("Committing transaction.", AssertSingleLogEntry(logs, MongoEventId.TransactionCommitting));
                Assert.Contains("Committed transaction.", AssertSingleLogEntry(logs, MongoEventId.TransactionCommitted));
            }
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task SaveChanges_writes_events_via_LoggerFactory_with_counts(bool fail, bool async)
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();

        var guidesFixture = new SampleGuidesFixture();
        await guidesFixture.InitializeAsync();

        await using var db = GuidesDbContext.Create(guidesFixture.MongoDatabase, null, loggerFactory, sensitiveDataLogging: false);

        db.Planets.RemoveRange(db.Planets.Where(m => m.name.StartsWith("M")));
        foreach (var planet in db.Planets.Where(m => m.hasRings))
        {
            planet.hasRings = false;
        }

        var newPlanetId = fail
            ? ObjectId.Parse("621ff30d2a3e781873fcb661")
            : ObjectId.GenerateNewId();
        db.Planets.Add(new Planet { _id = newPlanetId, name = "Proxima Centauri d", hasRings = false, orderFromSun = -1 });

        if (!fail)
        {
            var result = async ? await db.SaveChangesAsync() : db.SaveChanges();
            Assert.Equal(7, result);
        }
        else
        {
            if (async)
            {
                await Assert.ThrowsAsync<MongoBulkWriteException<BsonDocument>>(() => db.SaveChangesAsync());
            }
            else
            {
                Assert.Throws<MongoBulkWriteException<BsonDocument>>(() => db.SaveChanges());
            }
        }

        var usingTransactions = db.Database.AutoTransactionBehavior != AutoTransactionBehavior.Never;
        if (usingTransactions)
        {
            Assert.Contains("Beginning transaction", spyLogger.GetLogMessageByEventId(MongoEventId.TransactionStarting));
            Assert.Contains("Began transaction", spyLogger.GetLogMessageByEventId(MongoEventId.TransactionStarted));
        }

        var executingBulkEvent = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutingBulkWrite);
        Assert.Contains("Executing Bulk Write", executingBulkEvent);
        Assert.Contains($"Collection='{guidesFixture.MongoDatabase.DatabaseNamespace.DatabaseName}.planets'", executingBulkEvent);
        Assert.Contains("Insertions=1, Deletions=2, Modifications=4", executingBulkEvent);

        if (!fail)
        {
            var executedBulkEvent = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedBulkWrite);
            Assert.Contains("Executed Bulk Write", executedBulkEvent);
            Assert.Contains($"Collection='{guidesFixture.MongoDatabase.DatabaseNamespace.DatabaseName}.planets'",
                executedBulkEvent);
            Assert.Contains("Inserted=1, Deleted=2, Modified=4", executedBulkEvent);
        }
        else
        {
            AssertNoLogMessageForEventId(spyLogger, MongoEventId.ExecutedBulkWrite);
        }

        if (usingTransactions)
        {
            if (fail)
            {
                Assert.Contains("Rolling back transaction.", spyLogger.GetLogMessageByEventId(MongoEventId.TransactionRollingBack));
                Assert.Contains("Rolled back transaction.", spyLogger.GetLogMessageByEventId(MongoEventId.TransactionRolledBack));
            }
            else
            {
                Assert.Contains("Committing transaction.", spyLogger.GetLogMessageByEventId(MongoEventId.TransactionCommitting));
                Assert.Contains("Committed transaction.", spyLogger.GetLogMessageByEventId(MongoEventId.TransactionCommitted));
            }
        }
    }

    [Fact]
    public void UseTransaction_logs_TransactionEnlisted_and_no_commit_events()
    {
        List<string> logs = [];
        using var session = fixture.MongoDatabase.Client.StartSession();
        session.StartTransaction();

        Guid transactionId;
        using (var db = GuidesDbContext.Create(fixture.MongoDatabase, s =>
               {
                   logs.Add(s);
                   testOutputHelper.WriteLine(s);
               }))
        {
            var transaction = db.Database.UseTransaction(session);
            transactionId = transaction.TransactionId;

            var enlisted = AssertSingleLogEntry(logs, MongoEventId.TransactionEnlisted);
            Assert.Contains(
                $"Enlisted in transaction {transactionId}, which is owned by the code that supplied the session.", enlisted);
        }

        // The context only participates in the transaction, so detaching it must not log that it was committed or rolled back.
        Assert.Single(logs, l => l.Contains("MongoEventId.TransactionEnlisted"));
        var detached = AssertSingleLogEntry(logs, MongoEventId.TransactionDetached);
        Assert.Contains(
            $"Detached from transaction {transactionId}, which is owned by the code that supplied the session", detached);
        Assert.DoesNotContain(logs, l => l.Contains("MongoEventId.TransactionRollbackSkipped"));
        Assert.DoesNotContain(logs, l => l.Contains("MongoEventId.TransactionCommitting"));
        Assert.DoesNotContain(logs, l => l.Contains("MongoEventId.TransactionCommitted"));
        Assert.DoesNotContain(logs, l => l.Contains("MongoEventId.TransactionRollingBack"));
        Assert.DoesNotContain(logs, l => l.Contains("MongoEventId.TransactionRolledBack"));
        // The session id must not leak into the log; compare its GUID text, the form that would appear in a log line.
        var sessionId = session.ServerSession.Id["id"].AsGuid.ToString();
        Assert.DoesNotContain(logs, l => l.Contains(sessionId, StringComparison.OrdinalIgnoreCase));

        Assert.True(session.IsInTransaction);
        session.AbortTransaction();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Enlisting_and_detaching_from_a_context_owned_transaction_name_the_owner(bool async)
    {
        using var owner = GuidesDbContext.Create(fixture.MongoDatabase);
        var ownerTransaction = async
            ? await owner.Database.BeginTransactionAsync()
            : owner.Database.BeginTransaction();

        List<string> logs = [];
        var participant = GuidesDbContext.Create(fixture.MongoDatabase, s =>
        {
            logs.Add(s);
            testOutputHelper.WriteLine(s);
        });

        var participantTransaction = participant.Database.UseTransaction(ownerTransaction);
        var expectedOwner = $"{nameof(GuidesDbContext)} (transaction {ownerTransaction.TransactionId})";

        // The enlisted event names the owner's context and transaction id, and it is the participant's own id that is logged first.
        var enlisted = AssertSingleLogEntry(logs, MongoEventId.TransactionEnlisted);
        Assert.Contains($"Enlisted in transaction {participantTransaction.TransactionId}, which is owned by {expectedOwner}.", enlisted);
        Assert.NotEqual(ownerTransaction.TransactionId, participantTransaction.TransactionId);
        Assert.DoesNotContain(logs, l => l.Contains("MongoEventId.TransactionDetached"));

        if (async)
        {
            await participant.DisposeAsync();
        }
        else
        {
            participant.Dispose();
        }

        var detached = AssertSingleLogEntry(logs, MongoEventId.TransactionDetached);
        Assert.Contains($"Detached from transaction {participantTransaction.TransactionId}, which is owned by {expectedOwner}", detached);

        // Disposing the participant's transaction again (the manager calls back into it) must not log a second detach.
        if (async)
        {
            await participantTransaction.DisposeAsync();
        }
        else
        {
            participantTransaction.Dispose();
        }

        Assert.Single(logs, l => l.Contains("MongoEventId.TransactionDetached"));

        // The owner's transaction is untouched by the participant's detach.
        if (async)
        {
            await owner.Database.RollbackTransactionAsync();
        }
        else
        {
            owner.Database.RollbackTransaction();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Disposing_an_owned_transaction_whose_session_transaction_already_ended_logs_that_rollback_was_skipped(bool async)
    {
        List<string> logs = [];
        var db = GuidesDbContext.Create(fixture.MongoDatabase, s =>
        {
            logs.Add(s);
            testOutputHelper.WriteLine(s);
        });

        var transaction = async
            ? await db.Database.BeginTransactionAsync()
            : db.Database.BeginTransaction();

        // Something else holding the session ends the transaction, so there is nothing for Dispose to roll back.
        ((MongoTransaction)transaction).ActiveSession.AbortTransaction();
        Assert.DoesNotContain(logs, l => l.Contains("MongoEventId.TransactionRollbackSkipped"));

        if (async)
        {
            await db.DisposeAsync();
        }
        else
        {
            db.Dispose();
        }

        var skipped = AssertSingleLogEntry(logs, MongoEventId.TransactionRollbackSkipped);
        Assert.Contains($"Disposing transaction {transaction.TransactionId} without rolling it back", skipped);
        Assert.DoesNotContain(logs, l => l.Contains("MongoEventId.TransactionRollingBack"));
        Assert.DoesNotContain(logs, l => l.Contains("MongoEventId.TransactionRolledBack"));
    }

    [Fact]
    public void Disposing_an_owned_transaction_that_was_rolled_back_does_not_log_a_skipped_rollback()
    {
        List<string> logs = [];
        using (var db = GuidesDbContext.Create(fixture.MongoDatabase, s => logs.Add(s)))
        {
            db.Database.BeginTransaction();
            db.Database.RollbackTransaction();
        }

        Assert.Single(logs, l => l.Contains("MongoEventId.TransactionRolledBack"));
        Assert.DoesNotContain(logs, l => l.Contains("MongoEventId.TransactionRollbackSkipped"));
    }

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Vector_query_warning_logged_with_sensitive_data(bool async)
    {
        var atlasFixture = new AtlasSampleGuidesFixture();
        await atlasFixture.InitializeAsync();

        List<string> logs = [];
        using var db = GuidesDbContext.Create(atlasFixture.MongoDatabase, s =>
        {
            logs.Add(s);
            testOutputHelper.WriteLine(s);
        });

        var queryable = db.Moons.VectorSearch(e => e.embedding, new[] { 0.2f, 0.3f }, 10);

        _ = async ? await queryable.ToListAsync() : queryable.ToList();

        var logLine = logs.Single(l => l.Contains("returned zero results"));
        Assert.Contains(
            """
            The vector query against 'Moon.embedding' using index 'embeddingVectorIndex' returned zero results.
            """,
            logLine);
    }

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)] // Ticket EF-270
    public async Task Vector_query_warning_logged_without_sensitive_data(bool async)
    {
        var atlasFixture = new AtlasSampleGuidesFixture();
        await atlasFixture.InitializeAsync();

        List<string> logs = [];
        using var db = GuidesDbContext.Create(atlasFixture.MongoDatabase, s =>
        {
            logs.Add(s);
            testOutputHelper.WriteLine(s);
        }, sensitiveDataLogging: false);

        var queryable = db.Moons.VectorSearch(e => e.embedding, new[] { 0.2f, 0.3f }, 10);

        _ = async ? await queryable.ToListAsync() : queryable.ToList();

        var logLine = logs.Single(l => l.Contains("returned zero results"));
        Assert.Contains(
            """
            The vector query against 'Moon.embedding' using index 'embeddingVectorIndex' returned zero results.
            """,
            logLine);
    }

    private static void AssertNoLogMessageForEventId(SpyLoggerProvider spyLogger, EventId eventId)
    {
        var key = eventId.Name!.Substring(0, eventId.Name.LastIndexOf('.'));
        var logger = spyLogger.Loggers.First(s => s.Key == key).Value;
        Assert.DoesNotContain(logger.Records, log => log.EventId == eventId);
    }

    private static string AssertSingleLogEntry(List<string> logs, EventId eventId)
        => Assert.Single(logs, l => l.Contains(nameof(MongoEventId) + "." + eventId.Name!.Split('.').Last()));

    // ContextInitialized logs the provider's informational version, which embeds the commit SHA, so a digit
    // sequence like "1901" can appear there regardless of what the query logs.
    private static IEnumerable<string> ExcludingContextInitialized(List<string> logs)
        => logs.Where(l => !l.Contains("CoreEventId.ContextInitialized"));

    // The native translator renders an equality as { "$eq" : v }; the driver's LINQ provider as the bare value.
    private static string Eq1949 => TestQueryProvider.IsDriverLinq ? "1949" : "{ \"$eq\" : 1949 }";
}
