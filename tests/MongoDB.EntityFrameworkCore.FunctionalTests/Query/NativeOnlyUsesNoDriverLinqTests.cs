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

using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Whippet;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query;
using MongoDB.EntityFrameworkCore.Storage;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Under <c>NativeOnly</c> every query runs as a native pipeline through <c>Aggregate</c> (#160): a <see cref="MongoExecutableQuery"/> carries
/// no driver LINQ provider, so nothing can reach the driver's LINQ for it.
/// </summary>
public class NativeOnlyUsesNoDriverLinqTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    private class Item
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public int Qty { get; set; }
        public string Group { get; set; } = "";
    }

    // The spy records the queries it is handed. The recorder flows with the test's async context, so parallel tests keep their own.
    private static readonly AsyncLocal<List<MongoExecutableQuery>?> Recorder = new();

    private sealed class SpyClientWrapper(IServiceProvider serviceProvider) : IMongoClientWrapper
    {
        private readonly IMongoClientWrapper _inner = ActivatorUtilities.CreateInstance<MongoClientWrapper>(serviceProvider);

        public IMongoClient Client => _inner.Client;
        public IMongoDatabase Database => _inner.Database;
        public string DatabaseName => _inner.DatabaseName;

        public IMongoCollection<T> GetCollection<T>(string collectionName) => _inner.GetCollection<T>(collectionName);

        public IEnumerable<T> Execute<T>(MongoExecutableQuery executableQuery, out Action log)
        {
            Recorder.Value?.Add(executableQuery);
            return _inner.Execute<T>(executableQuery, out log);
        }

        public IClientSessionHandle StartSession() => _inner.StartSession();

        public Task<IClientSessionHandle> StartSessionAsync(CancellationToken cancellationToken = default)
            => _inner.StartSessionAsync(cancellationToken);
    }

    private SingleEntityDbContext<Item> CreateContext([CallerMemberName] string? name = null)
    {
        var collection = database.NewCollection(name);
        return SingleEntityDbContext.Create<Item>(
            collection,
            optionsBuilderAction: o =>
            {
                o.UseMongoDB(
                    database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName,
                    m => m.UseQueryProvider(MongoQueryProvider.NativeOnly));
                o.ReplaceService<IMongoClientWrapper, SpyClientWrapper>();
            });
    }

    [Fact]
    public async Task NativeOnly_queries_are_native_pipelines_that_carry_no_driver_provider()
    {
        using var db = CreateContext();
        db.Entities.AddRange(
            new Item { Name = "a", Qty = 1, Group = "x" },
            new Item { Name = "b", Qty = 2, Group = "x" },
            new Item { Name = "c", Qty = 3, Group = "y" });
        db.SaveChanges();
        db.ChangeTracker.Clear();

        var recorded = new List<MongoExecutableQuery>();
        Recorder.Value = recorded;

        var queries = new Dictionary<string, Func<Task>>
        {
            ["ToList"] = () => Task.FromResult(db.Entities.AsNoTracking().ToList()),
            ["Tracked ToList"] = () => Task.FromResult(db.Entities.ToList()),
            ["Where/OrderBy/Skip/Take"] = () => Task.FromResult(db.Entities.Where(i => i.Qty > 0).OrderBy(i => i.Name).Skip(1).Take(1).ToList()),
            ["First"] = () => Task.FromResult(db.Entities.OrderBy(i => i.Qty).First()),
            ["FirstOrDefault predicate"] = () => Task.FromResult(db.Entities.FirstOrDefault(i => i.Name == "b")),
            ["Single"] = () => Task.FromResult(db.Entities.Single(i => i.Name == "c")),
            ["Count"] = () => Task.FromResult(db.Entities.Count()),
            ["LongCount predicate"] = () => Task.FromResult(db.Entities.LongCount(i => i.Qty > 1)),
            ["Any"] = () => Task.FromResult(db.Entities.Any(i => i.Qty > 2)),
            ["All"] = () => Task.FromResult(db.Entities.All(i => i.Qty > 0)),
            ["Sum"] = () => Task.FromResult(db.Entities.Sum(i => i.Qty)),
            ["Min"] = () => Task.FromResult(db.Entities.Min(i => i.Qty)),
            ["Max"] = () => Task.FromResult(db.Entities.Max(i => i.Qty)),
            ["Average"] = () => Task.FromResult(db.Entities.Average(i => i.Qty)),
            ["Scalar Select"] = () => Task.FromResult(db.Entities.OrderBy(i => i.Name).Select(i => i.Name).ToList()),
            ["Anonymous Select"] = () => Task.FromResult(db.Entities.Select(i => new { i.Name, Double = i.Qty * 2 }).ToList()),
            ["Distinct"] = () => Task.FromResult(db.Entities.Select(i => i.Group).Distinct().ToList()),
            ["GroupBy"] = () => Task.FromResult(db.Entities.GroupBy(i => i.Group).Select(g => new { g.Key, N = g.Count() }).ToList()),
            ["Find"] = () => Task.FromResult(db.Entities.Find(db.Entities.AsNoTracking().First().Id)),
            ["ToListAsync"] = async () => await db.Entities.AsNoTracking().ToListAsync(),
            ["CountAsync"] = async () => await db.Entities.CountAsync(i => i.Qty > 1),
            ["SingleAsync"] = async () => await db.Entities.SingleAsync(i => i.Name == "a"),
        };

        foreach (var (name, run) in queries)
        {
            var before = recorded.Count;
            await run();
            var executed = recorded.Skip(before).ToList();

            Assert.True(executed.Count > 0, $"{name}: no query reached the client wrapper");
            foreach (var executable in executed)
            {
                Assert.True(executable.NativePipeline is not null, $"{name}: ran without a native pipeline");
                Assert.True(executable.Provider is null, $"{name}: carried a driver LINQ provider");
            }
        }
    }
}
