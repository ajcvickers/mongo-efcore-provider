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
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Whippet;
using MongoDB.EntityFrameworkCore.Extensions;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

public class JoinClassMapTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    // Used by no other test: the driver's class map registry is process-wide, so sharing a type could make this order-dependent.
    class JoinParent
    {
        public ObjectId _id { get; set; }
        public string Name { get; set; } = "";
    }

    class JoinChild
    {
        public ObjectId _id { get; set; }
        public ObjectId ParentId { get; set; }
        public int Value { get; set; }
    }

    class JoinContext(IMongoDatabase mongoDatabase) : DbContext(
        new DbContextOptionsBuilder<JoinContext>()
            .UseMongoDB(mongoDatabase.Client, mongoDatabase.DatabaseNamespace.DatabaseName)
            .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options)
    {
        public DbSet<JoinParent> Parents { get; set; } = null!;
        public DbSet<JoinChild> Children { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<JoinParent>().ToCollection("join_parents");
            modelBuilder.Entity<JoinChild>().ToCollection("join_children");
        }
    }

    [Fact]
    public void Joining_an_entity_does_not_create_a_driver_class_map_for_it()
    {
        var parentId = ObjectId.GenerateNewId();

        using (var db = new JoinContext(database.MongoDatabase))
        {
            db.Database.AutoTransactionBehavior = AutoTransactionBehavior.Never;
            db.Parents.Add(new JoinParent { _id = parentId, Name = "p" });
            db.Children.Add(new JoinChild { ParentId = parentId, Value = 7 });
            db.Children.Add(new JoinChild { ParentId = ObjectId.GenerateNewId(), Value = 8 });
            db.SaveChanges();
        }

        using (var db = new JoinContext(database.MongoDatabase))
        {
            var result = db.Parents
                .Join(db.Children, p => p._id, c => c.ParentId, (p, c) => new { p.Name, c.Value })
                .ToList();

            var row = Assert.Single(result);
            Assert.Equal("p", row.Name);
            Assert.Equal(7, row.Value);
        }

        // EF supplies its own serializer for the joined entity. A class map here is wasted startup work, and it freezes and registers a
        // global class map on the application's type, so a later RegisterClassMap<T> for it would throw.
        Assert.False(BsonClassMap.IsClassMapRegistered(typeof(JoinChild)));
    }
}
