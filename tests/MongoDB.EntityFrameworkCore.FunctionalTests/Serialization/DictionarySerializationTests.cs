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

using System.Collections.ObjectModel;
using MongoDB.Bson;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Serialization;

public class DictionarySerializationTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    class DictionaryEntityBase<T>
    {
        public ObjectId _id { get; set; }
        public Dictionary<string, T>? aDictionary { get; set; } = new();
    }

    class IDictionaryEntityBase<T>
    {
        public ObjectId _id { get; set; }
        public IDictionary<string, T>? aDictionary { get; set; } = new Dictionary<string, T>();
    }

    class IReadOnlyDictionaryEntityBase<T>
    {
        public ObjectId _id { get; set; }
        public IReadOnlyDictionary<string, T>? aDictionary { get; set; } = ReadOnlyDictionary<string, T>.Empty;
    }

    class DictionaryStringValuesEntity : DictionaryEntityBase<string>;

    class IDictionaryStringValuesEntity : IDictionaryEntityBase<string>;

    class IReadOnlyDictionaryStringValuesEntity : IReadOnlyDictionaryEntityBase<string>;

    class DictionaryIntValuesEntity : DictionaryEntityBase<int>;

    class IDictionaryIntValuesEntity : IDictionaryEntityBase<int>;

    class DictionaryStringArrayValuesEntity : DictionaryEntityBase<string[]>;

    [Fact]
    public void Dictionary_string_values_read_empty()
    {
        var collection = database.NewCollection();
        collection.Insert(new BsonDocument {{"_id", ObjectId.GenerateNewId()}, {"aDictionary", new BsonDocument()}});

        using var db = SingleEntityDbContext.Create<DictionaryStringValuesEntity>(collection);
        var actual = db.Entities.FirstOrDefault();

        Assert.NotNull(actual);
        Assert.NotNull(actual.aDictionary);
        Assert.Empty(actual.aDictionary);
    }

    [Fact]
    public void Dictionary_string_values_read_null()
    {
        var collection = database.NewCollection();
        collection.Insert(new BsonDocument {{"_id", ObjectId.GenerateNewId()}, {"aDictionary", BsonNull.Value}});

        using var db = SingleEntityDbContext.Create<DictionaryStringValuesEntity>(collection);
        var actual = db.Entities.FirstOrDefault();

        Assert.NotNull(actual);
        Assert.Null(actual.aDictionary);
    }

    [Fact]
    public void Dictionary_string_values_write_read_with_items()
    {
        var collection = database.NewCollection();
        var expected = new Dictionary<string, string>
        {
            {"Season", "Summer"}, {"Temperature", "35'"}, {"Clouds", "None"}, {"Wind", "Breeze"}
        };
        var item = new DictionaryStringValuesEntity {_id = ObjectId.GenerateNewId(), aDictionary = expected};

        {
            using var db = SingleEntityDbContext.Create<DictionaryStringValuesEntity>(collection);
            db.Entities.Add(item);
            db.SaveChanges();
        }

        {
            using var db = SingleEntityDbContext.Create<DictionaryStringValuesEntity>(collection);
            var actual = db.Entities.FirstOrDefault();
            Assert.NotNull(actual);
            Assert.Equal(expected, actual.aDictionary);
        }
    }

    [Fact]
    public void Dictionary_int_values_read_empty()
    {
        var collection = database.NewCollection();
        collection.Insert(new BsonDocument {{"_id", ObjectId.GenerateNewId()}, {"aDictionary", new BsonDocument()}});

        using var db = SingleEntityDbContext.Create<DictionaryIntValuesEntity>(collection);
        var actual = db.Entities.FirstOrDefault();

        Assert.NotNull(actual);
        Assert.NotNull(actual.aDictionary);
        Assert.Empty(actual.aDictionary);
    }

    [Fact]
    public void Dictionary_int_values_write_read_with_items()
    {
        var collection = database.NewCollection();
        var expected = new Dictionary<string, int> {{"Season", 2}, {"Temperature", 35}, {"Clouds", 0}, {"Wind", 11}};
        var item = new DictionaryIntValuesEntity {_id = ObjectId.GenerateNewId(), aDictionary = expected};

        {
            using var db = SingleEntityDbContext.Create<DictionaryIntValuesEntity>(collection);
            db.Entities.Add(item);
            db.SaveChanges();
        }

        {
            using var db = SingleEntityDbContext.Create<DictionaryIntValuesEntity>(collection);
            var actual = db.Entities.FirstOrDefault();
            Assert.NotNull(actual);
            Assert.Equal(expected, actual.aDictionary);
        }
    }

    [Fact]
    public void IDictionary_string_values_read_empty()
    {
        var collection = database.NewCollection();
        collection.Insert(new BsonDocument {{"_id", ObjectId.GenerateNewId()}, {"aDictionary", new BsonDocument()}});

        using var db = SingleEntityDbContext.Create<IDictionaryStringValuesEntity>(collection);
        var actual = db.Entities.FirstOrDefault();

        Assert.NotNull(actual);
        Assert.NotNull(actual.aDictionary);
        Assert.Empty(actual.aDictionary);
    }

    [Fact]
    public void IDictionary_string_values_read_null()
    {
        var collection = database.NewCollection();
        collection.Insert(new BsonDocument {{"_id", ObjectId.GenerateNewId()}, {"aDictionary", BsonNull.Value}});

        using var db = SingleEntityDbContext.Create<IDictionaryStringValuesEntity>(collection);
        var actual = db.Entities.FirstOrDefault();

        Assert.NotNull(actual);
        Assert.Null(actual.aDictionary);
    }

    [Fact]
    public void IDictionary_string_values_write_read_with_items()
    {
        var collection = database.NewCollection();
        var expected = new Dictionary<string, string>
        {
            {"Season", "Summer"}, {"Temperature", "35'"}, {"Clouds", "None"}, {"Wind", "Breeze"}
        };
        var item = new IDictionaryStringValuesEntity {_id = ObjectId.GenerateNewId(), aDictionary = expected};

        {
            using var db = SingleEntityDbContext.Create<IDictionaryStringValuesEntity>(collection);
            db.Entities.Add(item);
            db.SaveChanges();
        }

        {
            using var db = SingleEntityDbContext.Create<IDictionaryStringValuesEntity>(collection);
            var actual = db.Entities.FirstOrDefault();
            Assert.NotNull(actual);
            Assert.Equal(expected, actual.aDictionary);
        }
    }

    [Fact]
    public void IDictionary_int_values_read_empty()
    {
        var collection = database.NewCollection();
        collection.Insert(new BsonDocument {{"_id", ObjectId.GenerateNewId()}, {"aDictionary", new BsonDocument()}});

        using var db = SingleEntityDbContext.Create<IDictionaryIntValuesEntity>(collection);
        var actual = db.Entities.FirstOrDefault();

        Assert.NotNull(actual);
        Assert.NotNull(actual.aDictionary);
        Assert.Empty(actual.aDictionary);
    }

    [Fact]
    public void IDictionary_int_values_write_read_with_items()
    {
        var collection = database.NewCollection();
        var expected = new Dictionary<string, int> {{"Season", 2}, {"Temperature", 35}, {"Clouds", 0}, {"Wind", 11}};
        var item = new IDictionaryIntValuesEntity {_id = ObjectId.GenerateNewId(), aDictionary = expected};

        {
            using var db = SingleEntityDbContext.Create<IDictionaryIntValuesEntity>(collection);
            db.Entities.Add(item);
            db.SaveChanges();
        }

        {
            using var db = SingleEntityDbContext.Create<IDictionaryIntValuesEntity>(collection);
            var actual = db.Entities.FirstOrDefault();
            Assert.NotNull(actual);
            Assert.Equal(expected, actual.aDictionary);
        }
    }

    [Fact(Skip = "Dictionary with collection value types is currently broken")]
    public void Dictionary_string_array_values_write_read_with_items()
    {
        var collection = database.NewCollection();
        var expected = new Dictionary<string, string[]>
        {
            {"Seasons", ["Summer", "Autumn", "Winter", "Spring"]},
            {"Temperature", ["35'", "42'"]},
            {"Clouds", ["None", "Light", "Many"]},
            {"Wind", ["Breeze", "Gale", "Storm"]}
        };
        var item = new DictionaryStringArrayValuesEntity {_id = ObjectId.GenerateNewId(), aDictionary = expected};

        {
            using var db = SingleEntityDbContext.Create<DictionaryStringArrayValuesEntity>(collection);
            db.Entities.Add(item);
            db.SaveChanges();
        }

        {
            using var db = SingleEntityDbContext.Create<DictionaryStringArrayValuesEntity>(collection);
            var actual = db.Entities.FirstOrDefault();
            Assert.NotNull(actual);
            Assert.Equal(expected, actual.aDictionary);
        }
    }

    [Fact]
    public void IReadOnlyDictionary_string_values_read_empty()
    {
        var collection = database.NewCollection();
        collection.Insert(new BsonDocument {{"_id", ObjectId.GenerateNewId()}, {"aDictionary", new BsonDocument()}});

        using var db = SingleEntityDbContext.Create<IReadOnlyDictionaryStringValuesEntity>(collection);
        var actual = db.Entities.FirstOrDefault();

        Assert.NotNull(actual);
        Assert.NotNull(actual.aDictionary);
        Assert.Empty(actual.aDictionary);
    }

    [Fact]
    public void IReadOnlyDictionary_string_values_read_null()
    {
        var collection = database.NewCollection();
        collection.Insert(new BsonDocument {{"_id", ObjectId.GenerateNewId()}, {"aDictionary", BsonNull.Value}});

        using var db = SingleEntityDbContext.Create<IReadOnlyDictionaryStringValuesEntity>(collection);
        var actual = db.Entities.FirstOrDefault();

        Assert.NotNull(actual);
        Assert.Null(actual.aDictionary);
    }

    [Fact]
    public void IReadOnlyDictionary_string_values_write_read_with_items()
    {
        var collection = database.NewCollection();
        var expected = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>
        {
            {"Season", "Summer"}, {"Temperature", "35'"}, {"Clouds", "None"}, {"Wind", "Breeze"}
        });
        var item = new IReadOnlyDictionaryStringValuesEntity {_id = ObjectId.GenerateNewId(), aDictionary = expected};

        {
            using var db = SingleEntityDbContext.Create<IReadOnlyDictionaryStringValuesEntity>(collection);
            db.Entities.Add(item);
            db.SaveChanges();
        }

        {
            using var db = SingleEntityDbContext.Create<IReadOnlyDictionaryStringValuesEntity>(collection);
            var actual = db.Entities.FirstOrDefault();
            Assert.NotNull(actual);
            Assert.Equal(expected, actual.aDictionary);
        }
    }
}
