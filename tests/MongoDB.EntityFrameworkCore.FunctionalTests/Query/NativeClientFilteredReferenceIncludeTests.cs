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
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A document database has no referential constraint, so a <em>required</em> reference means "not null if present", and a document can
/// point at one that is not there. An <c>Include</c> of it returns only the documents whose reference resolved. The cursor does that
/// filtering itself, reading the <c>$lookup</c>'s array as it is, rather than have the server <c>$match</c> on it (which costs about as much
/// as the lookup): the pipeline has neither the <c>$match</c> nor the <c>$set</c> then, unless a stage after the lookups depends on the rows
/// that would have been dropped (paging, a count), in which case the server keeps filtering. The rows returned are the same either way.
/// </summary>
public class NativeClientFilteredReferenceIncludeTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    private class Article
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public int CategoryId { get; set; }
        public Category Category { get; set; } = null!;
        public int AuthorId { get; set; }
        public Author Author { get; set; } = null!;
    }

    private class Category
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    private class Author
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    private sealed class ArticleContext(DbContextOptions options, string suffix) : DbContext(options)
    {
        public DbSet<Article> Articles => Set<Article>();

        protected override void OnModelCreating(ModelBuilder mb)
        {
            mb.Entity<Article>(b =>
            {
                b.ToCollection("ClientFilterArticles" + suffix);
                b.HasOne(a => a.Category).WithMany().HasForeignKey(a => a.CategoryId);
                b.HasOne(a => a.Author).WithMany().HasForeignKey(a => a.AuthorId);
            });
            mb.Entity<Category>().ToCollection("ClientFilterCategories" + suffix);
            mb.Entity<Author>().ToCollection("ClientFilterAuthors" + suffix);
        }
    }

    private ArticleContext Db(MongoQueryProvider mode, string suffix, ILoggerFactory? loggerFactory = null)
    {
        var builder = new DbContextOptionsBuilder<ArticleContext>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, o => o.UseQueryProvider(mode))
            .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
        if (loggerFactory != null)
        {
            builder.UseLoggerFactory(loggerFactory).EnableSensitiveDataLogging();
        }

        return new ArticleContext(builder.Options, suffix);
    }

    // Articles 3, 4, 5 and 7 point at a category or an author that does not exist; category 3 is used only by article 7, which is dropped.
    private string Seed()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var categories = database.MongoDatabase.GetCollection<BsonDocument>("ClientFilterCategories" + suffix);
        var authors = database.MongoDatabase.GetCollection<BsonDocument>("ClientFilterAuthors" + suffix);
        var articles = database.MongoDatabase.GetCollection<BsonDocument>("ClientFilterArticles" + suffix);

        categories.InsertMany(
        [
            new BsonDocument { { "_id", 1 }, { "Name", "c1" } },
            new BsonDocument { { "_id", 2 }, { "Name", "c2" } },
            new BsonDocument { { "_id", 3 }, { "Name", "c3" } }
        ]);
        authors.InsertMany(
        [
            new BsonDocument { { "_id", 1 }, { "Name", "a1" } },
            new BsonDocument { { "_id", 2 }, { "Name", "a2" } }
        ]);
        articles.InsertMany(
        [
            Article(1, 1, 1), Article(2, 2, 2), Article(3, 99, 1), Article(4, 1, 99), Article(5, 99, 99), Article(6, 1, 2), Article(7, 3, 99)
        ]);
        return suffix;

        static BsonDocument Article(int id, int categoryId, int authorId)
            => new() { { "_id", id }, { "Title", "t" + id }, { "CategoryId", categoryId }, { "AuthorId", authorId } };
    }


    private static string Describe(Article a) => $"{a.Id}:{a.Category.Name}:{a.Author.Name}";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Documents_whose_required_reference_is_missing_are_not_returned(bool tracked)
    {
        var suffix = Seed();

        var results = NativeModeAssert.NativeAndParity(mode =>
        {
            using var db = Db(mode, suffix);
            var query = tracked ? db.Articles.AsTracking() : db.Articles.AsNoTracking();
            return query.OrderBy(a => a.Id).Include(a => a.Category).Include(a => a.Author).ToList().Select(Describe).ToList();
        });

        Assert.Equal(["1:c1:a1", "2:c2:a2", "6:c1:a2"], results);
    }

    [Fact]
    public async Task The_async_query_drops_them_too()
    {
        var suffix = Seed();
        await using var db = Db(MongoQueryProvider.NativeOnly, suffix);

        var results = await db.Articles.AsNoTracking().OrderBy(a => a.Id).Include(a => a.Category).Include(a => a.Author).ToListAsync();

        Assert.Equal(["1:c1:a1", "2:c2:a2", "6:c1:a2"], results.Select(Describe));
    }

    [Fact]
    public void A_tracked_query_tracks_nothing_of_a_dropped_document()
    {
        var suffix = Seed();
        using var db = Db(MongoQueryProvider.NativeOnly, suffix);

        var results = db.Articles.AsTracking().OrderBy(a => a.Id).Include(a => a.Category).Include(a => a.Author).ToList();

        Assert.Equal(3, results.Count);
        Assert.Same(results[0].Category, results[2].Category);

        // Three articles, categories 1 and 2, authors 1 and 2: category 3 belongs to a dropped article and is not tracked.
        Assert.Equal(7, db.ChangeTracker.Entries().Count());
        Assert.DoesNotContain(db.ChangeTracker.Entries<Category>(), e => e.Entity.Id == 3);
    }

    [Fact]
    public void The_pipeline_leaves_the_filtering_to_the_cursor()
    {
        var suffix = Seed();
        var (loggerFactory, spy) = SpyLoggerProvider.Create();
        using var db = Db(MongoQueryProvider.NativeOnly, suffix, loggerFactory);

        var results = db.Articles.AsNoTracking().OrderBy(a => a.Id).Include(a => a.Category).Include(a => a.Author).ToList();

        Assert.Equal(3, results.Count);
        var mql = spy.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("$lookup", mql);
        Assert.DoesNotContain("$match", mql);
        Assert.DoesNotContain("$arrayElemAt", mql);
    }

    [Fact]
    public void Paging_runs_before_the_lookups_and_so_does_not_count_a_dropped_document()
    {
        var suffix = Seed();

        // Skip(1).Take(2) pages over all seven documents (2 and 3), and document 3 then has no category.
        var results = NativeModeAssert.NativeAndParity(mode =>
        {
            using var db = Db(mode, suffix);
            return db.Articles.AsNoTracking().Include(a => a.Category).Include(a => a.Author).OrderBy(a => a.Id).Skip(1).Take(2)
                .ToList().Select(Describe).ToList();
        });

        Assert.Equal(["2:c2:a2"], results);
    }

    [Fact]
    public void A_stage_that_reads_the_lookup_keeps_the_filtering_on_the_server()
    {
        var suffix = Seed();
        var (loggerFactory, spy) = SpyLoggerProvider.Create();

        var results = NativeModeAssert.NativeAndParity(mode =>
        {
            using var db = Db(mode, suffix, mode == MongoQueryProvider.NativeOnly ? loggerFactory : null);
            return db.Articles.AsNoTracking().Include(a => a.Category).OrderBy(a => a.Category.Name).ThenBy(a => a.Id)
                .ToList().Select(a => $"{a.Id}:{a.Category.Name}").ToList();
        });

        Assert.Equal(["1:c1", "4:c1", "6:c1", "2:c2", "7:c3"], results);
        Assert.Contains("$exists", spy.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery));
    }

    [Fact]
    public void A_first_that_would_be_a_dropped_document_finds_none()
    {
        var suffix = Seed();
        using var db = Db(MongoQueryProvider.NativeOnly, suffix);

        Assert.Null(db.Articles.AsNoTracking().Include(a => a.Category).Include(a => a.Author).FirstOrDefault(a => a.Id == 3));
        Assert.Throws<InvalidOperationException>(
            () => db.Articles.AsNoTracking().Include(a => a.Category).Include(a => a.Author).First(a => a.Id == 4));
        Assert.Equal(
            "6:c1:a2",
            Describe(db.Articles.AsNoTracking().Include(a => a.Category).Include(a => a.Author).Single(a => a.Id == 6)));
    }

    /// <summary>
    /// EF applies the join of an <c>Include</c> before <c>First</c>, so the first document whose references resolve is the answer (#266), as in
    /// a relational database, where the <c>TOP(1)</c> is over the <c>INNER JOIN</c>. Paging written in the query is under the join and stays ahead of it.
    /// </summary>
    public static TheoryData<string, int?> ReducersOverDroppedDocuments => new()
    {
        { "First", 6 },
        { "FirstOrDefault", 6 },
        { "First with a predicate", 6 },
        { "First of the page after a skip", 6 },
        { "FirstOrDefault of a page of dropped documents", null },
        { "Last", 2 },
        { "Last without a sort", 2 },
        { "LastOrDefault of a page", 2 },
        { "Single", 6 },
        { "SingleOrDefault", 6 },
        { "SingleOrDefault that matches dropped documents only", null },
        { "First after a filter on the reference", 6 },
        { "FirstOrDefault of a page after a filter on the reference", 6 },
        { "FirstOrDefault of a dropped document after a filter on the reference", null },
    };

    [Theory]
    [MemberData(nameof(ReducersOverDroppedDocuments))]
    public void A_reducer_looks_past_dropped_documents(string name, int? expected)
    {
        var suffix = Seed();
        int[] twoDroppedAndOneNot = [3, 4, 6];

        foreach (var tracked in new[] { false, true })
        {
            foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native, MongoQueryProvider.DriverLinq })
            {
                using var db = Db(mode, suffix);
                var articles = (tracked ? db.Articles.AsTracking() : db.Articles.AsNoTracking()).Include(a => a.Category).Include(a => a.Author);

                var article = name switch
                {
                    "First" => articles.OrderByDescending(a => a.Id).First(),
                    "FirstOrDefault" => articles.OrderByDescending(a => a.Id).FirstOrDefault(),
                    "First with a predicate" => articles.OrderBy(a => a.Id).First(a => a.Id > 2),
                    "First of the page after a skip" => articles.OrderBy(a => a.Id).Skip(2).First(),
                    "FirstOrDefault of a page of dropped documents" => articles.OrderBy(a => a.Id).Skip(2).Take(3).FirstOrDefault(),
                    "Last" => articles.Where(a => a.Id < 6).OrderBy(a => a.Id).Last(),
                    "Last without a sort" => articles.Where(a => a.Id < 6).Last(),
                    "LastOrDefault of a page" => articles.OrderBy(a => a.Id).Take(4).LastOrDefault(),
                    "Single" => articles.Single(a => twoDroppedAndOneNot.Contains(a.Id)),
                    "SingleOrDefault" => articles.SingleOrDefault(a => twoDroppedAndOneNot.Contains(a.Id)),
                    "SingleOrDefault that matches dropped documents only" => articles.SingleOrDefault(a => a.Id > 2 && a.Id < 6),
                    "First after a filter on the reference" => articles.Where(a => a.Category.Name == "c1").OrderByDescending(a => a.AuthorId)
                        .ThenBy(a => a.Id).First(),
                    // Articles 4, 6 and 1, in this order; the author of article 4 is missing.
                    "FirstOrDefault of a page after a filter on the reference" => articles.Where(a => a.Category.Name == "c1")
                        .OrderByDescending(a => a.AuthorId).ThenBy(a => a.Id).Take(2).FirstOrDefault(),
                    "FirstOrDefault of a dropped document after a filter on the reference" => articles.Where(a => a.Category.Name == "c1")
                        .OrderByDescending(a => a.AuthorId).ThenBy(a => a.Id).Take(1).FirstOrDefault(),
                    _ => throw new ArgumentOutOfRangeException(nameof(name))
                };

                Assert.Equal(expected, article?.Id);
                Assert.Equal(tracked && article != null ? 3 : 0, db.ChangeTracker.Entries().Count());
                if (article != null)
                {
                    Assert.NotNull(article.Category);
                    Assert.NotNull(article.Author);
                }
            }
        }
    }

    /// <summary>
    /// Paging on both sides of a join of the query, and then the join of the Include. The first page has the articles 1 to 6, of which 3 and 5 have no
    /// category. The second page is over 1, 2, 4 and 6, and the author of article 4 is missing.
    /// </summary>
    [Theory]
    [InlineData("First", 2)]
    [InlineData("FirstOrDefault of a page of one dropped document", null)]
    [InlineData("Last", 2)]
    [InlineData("LastOrDefault of a page of one dropped document", null)]
    [InlineData("Single", 2)]
    public void A_reducer_looks_past_dropped_documents_of_a_page_on_both_sides_of_a_join(string name, int? expected)
    {
        var suffix = Seed();
        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
        {
            using var db = Db(mode, suffix);
            var joined = db.Articles.AsNoTracking().OrderBy(a => a.Id).Take(6)
                .Join(db.Set<Category>(), a => a.CategoryId, c => c.Id, (a, c) => a);

            var article = name switch
            {
                "First" => joined.OrderByDescending(a => a.Id).Skip(1).Take(2).Include(a => a.Author).First(),
                "FirstOrDefault of a page of one dropped document"
                    => joined.OrderByDescending(a => a.Id).Skip(1).Take(1).Include(a => a.Author).FirstOrDefault(),
                "Last" => joined.OrderBy(a => a.Id).Skip(1).Take(2).Include(a => a.Author).Last(),
                "LastOrDefault of a page of one dropped document"
                    => joined.OrderBy(a => a.Id).Skip(2).Take(1).Include(a => a.Author).LastOrDefault(),
                "Single" => joined.OrderBy(a => a.Id).Skip(1).Take(2).Include(a => a.Author).Single(),
                _ => throw new ArgumentOutOfRangeException(nameof(name))
            };

            Assert.Equal(expected, article?.Id);
            if (article != null)
            {
                Assert.NotNull(article.Author);
            }
        }
    }

    [Fact]
    public void Single_still_finds_a_second_document()
    {
        var suffix = Seed();
        using var db = Db(MongoQueryProvider.NativeOnly, suffix);

        Assert.Throws<InvalidOperationException>(
            () => db.Articles.Include(a => a.Category).Include(a => a.Author).OrderByDescending(a => a.Id).Single(a => a.Id > 1));
    }

    [Fact]
    public void One_reference_include_drops_only_what_that_reference_misses()
    {
        var suffix = Seed();

        var results = NativeModeAssert.NativeAndParity(mode =>
        {
            using var db = Db(mode, suffix);
            return db.Articles.AsNoTracking().OrderBy(a => a.Id).Include(a => a.Category).ToList()
                .Select(a => $"{a.Id}:{a.Category.Name}").ToList();
        });

        Assert.Equal(["1:c1", "2:c2", "4:c1", "6:c1", "7:c3"], results);
    }
}
