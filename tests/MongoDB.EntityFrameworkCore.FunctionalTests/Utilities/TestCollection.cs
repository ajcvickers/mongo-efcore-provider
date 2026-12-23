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
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Bson;
using MongoDB.Whippet;
using MongoDB.Whippet.Search;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;

/// <summary>
/// A collection a test seeds and reads as <see cref="BsonDocument"/>, and hands to <see cref="SingleEntityDbContext"/> by name.
/// </summary>
/// <remarks>
/// Tests use this instead of the driver's typed <c>IMongoCollection&lt;T&gt;</c> (and the class maps that make it work):
/// the driver is dropping its typed-collection fallback, so a test must say what it stores, not have a CLR class say it.
/// To store through the provider, use a <see cref="SingleEntityDbContext{T}"/> over this collection; to store or read a
/// specific shape, use <see cref="Insert"/> and <see cref="FindAll"/>.
/// </remarks>
public class TestCollection
{
    private readonly IMongoCollection<BsonDocument> _collection;

    internal TestCollection(IMongoDatabase database, string name)
    {
        Database = database;
        _collection = database.GetCollection<BsonDocument>(name);
    }

    public IMongoDatabase Database { get; }

    /// <summary>The same collection, as one a test opens a context over for entity type <typeparamref name="T"/>.</summary>
    public TestCollection<T> As<T>()
        => new(Database, Name);

    public CollectionNamespace CollectionNamespace => _collection.CollectionNamespace;

    public string Name => _collection.CollectionNamespace.CollectionName;

    /// <summary>The raw driver collection, for the operations below that do not cover a test's need.</summary>
    public IMongoCollection<BsonDocument> Raw => _collection;

    public IMongoIndexManager<BsonDocument> Indexes => _collection.Indexes;

    public IMongoSearchIndexManager SearchIndexes => _collection.SearchIndexes;

    public void Insert(params BsonDocument[] documents)
        => _collection.InsertMany(documents);

    /// <summary>Inserts inside the transaction of <paramref name="session"/>.</summary>
    public void Insert(IClientSessionHandle session, params BsonDocument[] documents)
        => _collection.InsertMany(session, documents);

    public Task InsertAsync(params BsonDocument[] documents)
        => _collection.InsertManyAsync(documents);

    public Task InsertAsync(IClientSessionHandle session, params BsonDocument[] documents)
        => _collection.InsertManyAsync(session, documents);

    public Task<BsonDocument> SingleAsync()
        => _collection.Find(FilterDefinition<BsonDocument>.Empty).SingleAsync();

    public Task<long> CountAsync()
        => _collection.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty);

    public List<BsonDocument> FindAll()
        => _collection.Find(FilterDefinition<BsonDocument>.Empty).ToList();

    public BsonDocument Single()
        => _collection.Find(FilterDefinition<BsonDocument>.Empty).Single();

    public BsonDocument First()
        => _collection.Find(FilterDefinition<BsonDocument>.Empty).First();

    public long Count()
        => _collection.CountDocuments(FilterDefinition<BsonDocument>.Empty);
}

/// <summary>
/// A <see cref="TestCollection"/> that remembers the entity type a test uses it for, so a helper or
/// <see cref="SingleEntityDbContext"/> can infer it. It only names the type: nothing about the stored shape comes from the class.
/// </summary>
public sealed class TestCollection<T> : TestCollection
{
    internal TestCollection(IMongoDatabase database, string name) : base(database, name)
    {
    }
}

/// <summary>Stores entities in a <see cref="TestCollection{T}"/> through the provider, for a test that only needs the rows.</summary>
internal static class TestCollectionSeeding
{
    /// <summary>
    /// Saves <paramref name="entities"/> with a context over the collection whose model is the conventions' one for
    /// <typeparamref name="T"/>. A test that is about a stored shape writes it with <see cref="TestCollection.Insert(BsonDocument[])"/>.
    /// </summary>
    public static void Seed<T>(this TestCollection<T> collection, params IEnumerable<T> entities) where T : class
        => collection.Seed(null, entities);

    /// <summary>Like <see cref="Seed{T}(TestCollection{T}, IEnumerable{T})"/>, with the model the test's own contexts use.</summary>
    public static void Seed<T>(
        this TestCollection<T> collection, Action<ModelBuilder>? modelBuilderAction, params IEnumerable<T> entities) where T : class
    {
        // Replacing the service with a type of our own gives these contexts their own EF service provider. Sharing the tests' one would
        // fill its size-limited cache with the models built here, and evict the compiled queries that tests assert are reused.
        using var db = SingleEntityDbContext.Create(
            collection, modelBuilderAction,
            optionsBuilderAction: b => b.ReplaceService<IModelCacheKeyFactory, SeedModelCacheKeyFactory>());
        db.Entities.AddRange(entities);
        db.SaveChanges();
    }

    private sealed class SeedModelCacheKeyFactory : IModelCacheKeyFactory
    {
        // A new key each time, as IgnoreCacheKeyFactory: the model depends on the collection and the model builder action.
        public object Create(DbContext context, bool designTime)
            => new();
    }
}
