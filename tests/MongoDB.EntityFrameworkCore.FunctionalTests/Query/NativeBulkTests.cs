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
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;
using Xunit;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// ExecuteUpdate/ExecuteDelete rendered by the provider's own translator (<see cref="MongoQueryProvider.Native"/> and
/// <see cref="MongoQueryProvider.NativeOnly"/>): the filter, the self-referencing values and the phase-1 id query are BSON built from
/// the native IR, with each execution's parameter values, and never from the driver's LINQ.
/// </summary>
public class NativeBulkTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    private class Item
    {
        public ObjectId _id { get; set; }
        public string Status { get; set; } = null!; // stored as "state"
        public int Quantity { get; set; }
        public string Label { get; set; } = "";
    }

    private static readonly Action<ModelBuilder> ConfigureModel
        = mb => mb.Entity<Item>().Property(e => e.Status).HasElementName("state");

    private (IMongoCollection<Item> Collection, IMongoCollection<BsonDocument> Raw) Seed(string name)
    {
        var collection = database.CreateCollection<Item>(name);
        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seedDb.AddRange(
                new Item { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10, Label = "a" },
                new Item { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20, Label = "b" },
                new Item { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 30, Label = "c" },
                new Item { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 40, Label = "d" });
            seedDb.SaveChanges();
        }

        return (collection, collection.Database.GetCollection<BsonDocument>(collection.CollectionNamespace.CollectionName));
    }

    private static SingleEntityDbContext<Item> Context(IMongoCollection<Item> collection, MongoQueryProvider mode)
        => SingleEntityDbContext.Create(collection, ConfigureModel, null, b =>
        {
            b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
            new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
        });

    private static Dictionary<string, int> Quantities(IMongoCollection<BsonDocument> raw)
        => raw.Find(FilterDefinition<BsonDocument>.Empty).ToList().ToDictionary(d => d["Label"].AsString, d => d["Quantity"].AsInt32);

    public static TheoryData<MongoQueryProvider> NativeModes => new() { MongoQueryProvider.Native, MongoQueryProvider.NativeOnly };

    // One compiled query, run twice with different captured values: the filter and the value are read per execution, not baked into the
    // template built when the query was compiled.
    [Theory]
    [MemberData(nameof(NativeModes))]
    public void Filter_and_self_referencing_value_are_read_per_execution(MongoQueryProvider mode)
    {
        var (collection, raw) = Seed(nameof(Filter_and_self_referencing_value_are_read_per_execution) + mode);
        using var db = Context(collection, mode);

        int Run(string status, int add)
            => db.Entities.Where(i => i.Status == status).ExecuteUpdate(s => s.SetProperty(i => i.Quantity, i => i.Quantity + add));

        Assert.Equal(2, Run("open", 1));
        Assert.Equal(2, Run("closed", 100));

        Assert.Equal(
            new Dictionary<string, int> { ["a"] = 11, ["b"] = 21, ["c"] = 130, ["d"] = 140 },
            Quantities(raw));
    }

    [Theory]
    [MemberData(nameof(NativeModes))]
    public async Task A_string_value_that_looks_like_a_field_path_is_stored_as_data(MongoQueryProvider mode)
    {
        var (collection, raw) = Seed(nameof(A_string_value_that_looks_like_a_field_path_is_stored_as_data) + mode);
        using var db = Context(collection, mode);
        var label = "$Quantity";

        // One self-referencing setter makes the update a pipeline, where a "$"-prefixed string would be read as a field path.
        var updated = await db.Entities.Where(i => i.Status == "open").ExecuteUpdateAsync(
            s => s.SetProperty(i => i.Quantity, i => i.Quantity * 2).SetProperty(i => i.Label, label));

        Assert.Equal(2, updated);
        var docs = raw.Find(new BsonDocument("state", "open")).ToList().OrderBy(d => d["Quantity"].AsInt32).ToList();
        Assert.Equal([20, 40], docs.Select(d => d["Quantity"].AsInt32));
        Assert.All(docs, d => Assert.Equal("$Quantity", d["Label"].AsString));
    }

    [Theory]
    [MemberData(nameof(NativeModes))]
    public void Delete_filters_on_the_stored_element_name_and_ignores_ordering_and_Distinct(MongoQueryProvider mode)
    {
        var (collection, raw) = Seed(nameof(Delete_filters_on_the_stored_element_name_and_ignores_ordering_and_Distinct) + mode);
        using var db = Context(collection, mode);

        var deleted = db.Entities.Where(i => i.Status == "closed").OrderBy(i => i.Quantity).Distinct().Where(i => i.Quantity > 30).ExecuteDelete();

        Assert.Equal(1, deleted);
        Assert.Equal(["a", "b", "c"], Quantities(raw).Keys.Order());
    }

    // Two-phase (ordering and paging): the target ids come from the native pipeline, then the write is by _id in one transaction.
    [Theory]
    [MemberData(nameof(NativeModes))]
    public async Task Two_phase_update_and_delete_use_the_paged_native_pipeline(MongoQueryProvider mode)
    {
        var (collection, raw) = Seed(nameof(Two_phase_update_and_delete_use_the_paged_native_pipeline) + mode);
        using var db = Context(collection, mode);
        var skip = 1;
        var take = 2;

        var updated = await db.Entities.OrderByDescending(i => i.Quantity).Skip(skip).Take(take)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Quantity, i => i.Quantity + 1));
        Assert.Equal(2, updated);
        Assert.Equal(new Dictionary<string, int> { ["a"] = 10, ["b"] = 21, ["c"] = 31, ["d"] = 40 }, Quantities(raw));

        skip = 0;
        take = 1;
        var deleted = await db.Entities.OrderBy(i => i.Quantity).Skip(skip).Take(take).ExecuteDeleteAsync();
        Assert.Equal(1, deleted);
        Assert.Equal(["b", "c", "d"], Quantities(raw).Keys.Order());
    }
}

#endif
