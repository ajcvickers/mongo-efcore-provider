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
using MongoDB.Bson;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Serialization;

public abstract class BaseSerializationTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    protected readonly TemporaryDatabaseFixture Database = database;

    protected class BaseIdEntity
    {
        public ObjectId id { get; set; }
    }

    // A document holding only its _id (the default ObjectId, as a default BaseIdEntity was stored), for the tests that read a document
    // missing every other member. T is only the entity the caller will read it as.
    protected TestCollection SetupIdOnlyCollection<T>([CallerMemberName] string? methodName = null)
    {
        var collection = Database.NewCollection(methodName);
        collection.Insert(new BsonDocument("_id", ObjectId.Empty));
        return collection;
    }
}
