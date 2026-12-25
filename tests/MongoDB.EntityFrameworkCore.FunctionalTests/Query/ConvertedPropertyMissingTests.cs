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
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Queries over converted properties whose element, or whose parent, isn't in the document, and values that no property can serialize.
/// </summary>
public class ConvertedPropertyMissingTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public struct Key
    {
        public int Value { get; set; }

        public static explicit operator int(Key key) => key.Value;
    }

    public class Home
    {
        public string Code { get; set; } = "";
        public bool Flag { get; set; }
    }

    public class Box
    {
        public Key Key { get; set; }
        public int Size { get; set; }
    }

    public class Blog
    {
        public int Id { get; set; }
        public string Code { get; set; } = "";
        public bool Flag { get; set; }
        public int Number { get; set; }
        public Home? Home { get; set; }
        public Box? Box { get; set; }
        public Guid First { get; set; }
        public Guid Second { get; set; }
        public TimeSpan Duration { get; set; }
    }

    private const string Code = "aaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly Guid First = new("11111111-2222-3333-4444-555555555555");

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void Distinct_reads_a_missing_element_as_a_plain_Select_does(MongoQueryProvider mode)
    {
        using var db = CreateSeeded("Distinct" + mode, mode);

        Assert.Equal([null, Code], db.Blogs.Select(b => b.Code).Distinct().ToList().Order());
        Assert.Equal([null, Code], db.Blogs.Select(b => new { b.Code }).Distinct().ToList().Select(x => x.Code).Order());
        Assert.Equal([null, Code], db.Blogs.Select(b => b.Home!.Code).Distinct().ToList().Order());
        Assert.Equal([null, Code], db.Blogs.Select(b => new { b.Home!.Code }).Distinct().ToList().Select(x => x.Code).Order());
        Assert.Equal([false, true], db.Blogs.Select(b => b.Flag).Distinct().ToList().Order());
        Assert.Equal([false, true], db.Blogs.Select(b => new { b.Flag }).Distinct().ToList().Select(x => x.Flag).Order());
        Assert.Equal([false, true], db.Blogs.Select(b => b.Home!.Flag).Distinct().ToList().Order());
    }

    // BsonValue.Create doesn't accept them, which would only show when the query is executed.
    [Fact]
    public void A_value_that_has_no_serializer_is_not_compared_with_a_computed_one()
    {
        var first = First;
        var duration = TimeSpan.FromHours(1);
        using (var db = CreateSeeded("Unmapped", MongoQueryProvider.NativeOnly))
        {
            Assert.Throws<NativeTranslationNotSupportedException>(() => db.Blogs.Where(b => (b.Id > 0 ? b.First : b.Second) == first).ToList());
            Assert.Throws<NativeTranslationNotSupportedException>(() => db.Blogs.Select(b => b.Id > 0 ? b.First : b.Second).Distinct().Contains(first));
            Assert.Throws<NativeTranslationNotSupportedException>(() => db.Blogs.Select(b => b.Id > 0 ? b.First : b.Second).Distinct().Where(g => g == first).ToList());
            Assert.Throws<NativeTranslationNotSupportedException>(() => db.Blogs.Select(b => b.Id > 0 ? b.Duration : b.Duration).Distinct().Contains(duration));
        }

        using var fallback = CreateContext("Unmapped", MongoQueryProvider.Native);
        Assert.Equal(3, fallback.Blogs.Where(b => (b.Id > 0 ? b.First : b.Second) == first).Select(b => b.Id).ToList().Count);
        Assert.Equal([First], fallback.Blogs.Select(b => b.Id > 0 ? b.First : b.Second).Distinct().Where(g => g == first).ToList());
    }

#if EF10 || EF11
    // A missing value sorts below every number in $expr, so row 2 would match.
    [Fact]
    public void A_cast_under_an_optional_parent_never_reads_a_missing_value_as_a_number()
    {
        using var db = CreateSeeded("OptionalParent", MongoQueryProvider.NativeOnly);
        var keys = new List<int> { 3 };

        Assert.Equal([1, 3], db.Blogs.Where(b => b.Box!.Size < b.Number).Select(b => b.Id).ToList().Order());
        Assert.Equal([1, 3], db.Blogs.Where(b => (int?)b.Box!.Key < b.Number).Select(b => b.Id).ToList().Order());
        Assert.Equal([1, 3], db.Blogs.Where(b => (int)b.Box!.Key == 3).Select(b => b.Id).ToList().Order());
        Assert.Equal([1, 3], db.Blogs.Where(b => keys.Contains((int)b.Box!.Key)).Select(b => b.Id).ToList().Order());

        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Blogs.Where(b => (int)b.Box!.Key < b.Number).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Blogs.Where(b => (int)b.Box!.Key + 0 < 5).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Blogs.Min(b => (int)b.Box!.Key));
        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Blogs.OrderBy(b => (int)b.Box!.Key).ToList());
    }
#endif

    // Row 2 has no parents, and row 3 lacks its own elements.
    private BlogContext CreateSeeded(string collection, MongoQueryProvider mode)
    {
        var db = CreateContext(collection, mode);
        db.AddRange(
            Enumerable.Range(1, 3).Select(i => new Blog
            {
                Id = i, Code = Code, Flag = true, Number = 5, First = First, Second = Guid.NewGuid(), Duration = TimeSpan.FromHours(i),
                Home = new() { Code = Code, Flag = true }, Box = new() { Key = new() { Value = 3 }, Size = 3 }
            }));
        db.SaveChanges();
        db.ChangeTracker.Clear();

        var documents = database.MongoDatabase.GetCollection<BsonDocument>(collection);
        documents.UpdateOne("{ _id: 2 }", "{ $unset: { Home: 1, Box: 1 } }");
        documents.UpdateOne("{ _id: 3 }", "{ $unset: { Code: 1, Flag: 1 } }");
        return db;
    }

    private BlogContext CreateContext(string collection, MongoQueryProvider mode)
        => new(new DbContextOptionsBuilder<BlogContext>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, o => o.UseQueryProvider(mode))
            .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning)).Options, collection);

    private class BlogContext(DbContextOptions options, string collection) : DbContext(options)
    {
        public DbSet<Blog> Blogs => Set<Blog>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Blog>(b =>
            {
                b.ToCollection(collection);
                b.Property(x => x.Id).ValueGeneratedNever();
                b.Property(x => x.Code).HasBsonRepresentation(BsonType.ObjectId);
                b.Property(x => x.Flag).HasConversion<string>();
                b.OwnsOne(x => x.Home, h =>
                {
                    h.Property(x => x.Code).HasBsonRepresentation(BsonType.ObjectId);
                    h.Property(x => x.Flag).HasConversion<string>();
                });
#if EF10 || EF11
                b.ComplexProperty(x => x.Box, c => c.Property(x => x.Key).HasConversion(
                    new ValueConverter<Key, int>(k => k.Value, v => new Key { Value = v })));
#else
                b.Ignore(x => x.Box);
#endif
            });
    }
}
