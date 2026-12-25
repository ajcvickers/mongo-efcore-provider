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

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// <c>Distinct</c> over properties with a value converter or a <c>BsonRepresentation</c>, and the operators after it. Every query must give what the same
/// query over objects gives, or be refused.
/// </summary>
public class ConvertedPropertyDistinctTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public enum Status { New, Shipped, Cancelled }

    public enum Storage { Converter, Representation }

    public class Order
    {
        public int Id { get; set; }
        public Status Status { get; set; }
        public Status Other { get; set; }
        public Status? Maybe { get; set; }
        public int Year { get; set; }
        public int Scaled { get; set; }
        public string City { get; set; } = "";
    }

    private static readonly Dictionary<string, Func<IQueryable<Order>, object>> Queries = new()
    {
        ["bare"] = q => q.Select(o => o.Status).Distinct(),
        ["bare nullable"] = q => q.Select(o => o.Maybe).Distinct(),
        ["bare number"] = q => q.Select(o => o.Year).Distinct(),
        ["bare scaled"] = q => q.Select(o => o.Scaled).Distinct(),
        ["wrapped"] = q => q.Select(o => new { o.Status }).Distinct(),
        ["wrapped renamed"] = q => q.Select(o => new { S = o.Status, T = o.Maybe }).Distinct(),
        ["wrapped with others"] = q => q.Select(o => new { o.Status, o.City, o.Year, o.Scaled }).Distinct(),
        ["bare Where =="] = q => q.Select(o => o.Status).Distinct().Where(s => s == Status.Shipped),
        ["bare Where !="] = q => q.Select(o => o.Status).Distinct().Where(s => s != Status.Shipped),
        ["bare Where list"] = q => q.Select(o => o.Status).Distinct().Where(s => new[] { Status.New, Status.Shipped }.Contains(s)),
        ["bare OrderBy"] = q => q.Select(o => o.Status).Distinct().OrderBy(s => s).Take(2),
        ["bare Count"] = q => new[] { q.Select(o => o.Status).Distinct().Count() },
        ["bare Contains"] = q => new[] { q.Select(o => o.Status).Distinct().Contains(Status.Shipped) },
        ["bare Contains missing"] = q => new[] { q.Where(o => o.Id == 1).Select(o => o.Status).Distinct().Contains(Status.Shipped) },
        ["bare Contains null"] = q => new[] { q.Select(o => o.Maybe).Distinct().Contains(null) },
        ["bare number Contains"] = q => new[] { q.Select(o => o.Year).Distinct().Contains(2021) },
        ["bare plain Contains"] = q => new[] { q.Select(o => o.City).Distinct().Contains("b") },
        ["bare Any"] = q => new[] { q.Select(o => o.Status).Distinct().Any(s => s == Status.Shipped) },
        ["bare Max"] = q => new[] { q.Select(o => o.Status).Distinct().Max() },
        ["bare number Where"] = q => q.Select(o => o.Year).Distinct().Where(y => y > 999),
        ["bare number OrderBy"] = q => q.Select(o => o.Year).Distinct().OrderByDescending(y => y).Take(1),
        ["bare number Sum"] = q => new[] { q.Select(o => o.Year).Distinct().Sum() },
        ["bare number Max"] = q => new[] { q.Select(o => o.Year).Distinct().Max() },
        ["bare number Average"] = q => new[] { q.Select(o => o.Year).Distinct().Average() },
        ["bare number arithmetic"] = q => q.Select(o => o.Year).Distinct().Where(y => y + 1 == 2021),
        ["bare scaled Where"] = q => q.Select(o => o.Scaled).Distinct().Where(y => y > 5),
        ["bare scaled Sum"] = q => new[] { q.Select(o => o.Scaled).Distinct().Sum() },
        ["bare scaled Max"] = q => new[] { q.Select(o => o.Scaled).Distinct().Max() },
        ["bare scaled Select"] = q => q.Select(o => o.Scaled).Distinct().Select(y => y + 1),
        ["wrapped Where =="] = q => q.Select(o => new { o.Status, o.City }).Distinct().Where(x => x.Status == Status.Shipped),
        ["wrapped Where null"] = q => q.Select(o => new { o.Maybe, o.City }).Distinct().Where(x => x.Maybe == null),
        ["wrapped Where members"] = q => q.Select(o => new { o.Status, o.Other }).Distinct().Where(x => x.Status == x.Other),
        ["wrapped Where list"] = q => q.Select(o => new { o.Status, o.City }).Distinct().Where(x => new[] { Status.New }.Contains(x.Status)),
        ["wrapped Where number"] = q => q.Select(o => new { o.Year, o.City }).Distinct().Where(x => x.Year > 999),
        ["wrapped Where scaled"] = q => q.Select(o => new { o.Scaled, o.City }).Distinct().Where(x => x.Scaled == 5),
        ["wrapped Where scaled plus"] = q => q.Select(o => new { o.Scaled, o.City }).Distinct().Where(x => x.Scaled + 1 == 6),
        ["wrapped OrderBy"] = q => q.Select(o => new { o.Status, o.City }).Distinct().OrderBy(x => x.Status).ThenBy(x => x.City).Take(2),
        ["wrapped OrderBy number"] = q => q.Select(o => new { o.Year, o.City }).Distinct().OrderBy(x => x.Year).ThenBy(x => x.City).Take(2),
        ["wrapped Select"] = q => q.Select(o => new { o.Status, o.City }).Distinct().Select(x => x.Status),
        ["wrapped Select wrapped"] = q => q.Select(o => new { o.Status, o.City }).Distinct().Select(x => new { Z = x.Status }),
        ["wrapped Select Distinct"] = q => q.Select(o => new { o.Status, o.City }).Distinct().Select(x => x.Status).Distinct(),
        ["wrapped Select conditional"] = q => q.Select(o => new { o.Status, o.City }).Distinct().Select(x => x.City == "a" ? x.Status : Status.New),
        ["wrapped Select scaled plus"] = q => q.Select(o => new { o.Scaled, o.City }).Distinct().Select(x => x.Scaled + 1),
        ["wrapped Count"] = q => new[] { q.Select(o => new { o.Status, o.City }).Distinct().Count(x => x.Status == Status.New) },
        ["wrapped Sum"] = q => new[] { q.Select(o => new { o.Year, o.City }).Distinct().Sum(x => x.Year) },
        ["wrapped Sum scaled"] = q => new[] { q.Select(o => new { o.Scaled, o.City }).Distinct().Sum(x => x.Scaled) },
        ["wrapped Max scaled"] = q => new[] { q.Select(o => new { o.Scaled, o.City }).Distinct().Max(x => x.Scaled) },
        ["wrapped Max"] = q => new[] { q.Select(o => new { o.Status, o.City }).Distinct().Max(x => x.Status) },
        ["wrapped GroupBy"] = q => q.Select(o => new { o.Status, o.City }).Distinct().GroupBy(x => x.Status).Select(g => new { g.Key, N = g.Count() }),
        ["wrapped GroupBy other"] = q => q.Select(o => new { o.Status, o.City }).Distinct().GroupBy(x => x.City).Select(g => new { g.Key, M = g.Max(x => x.Status) }),
        ["wrapped GroupBy number"] = q => q.Select(o => new { o.Year, o.City }).Distinct().GroupBy(x => x.City).Select(g => new { g.Key, M = g.Max(x => x.Year) }),
        ["wrapped GroupBy scaled"] = q => q.Select(o => new { o.Scaled, o.City }).Distinct().GroupBy(x => x.City).Select(g => new { g.Key, M = g.Sum(x => x.Scaled) }),
        ["wrapped Contains"] = q => new[] { q.Select(o => new { o.Status, o.City }).Distinct().Contains(new { Status = Status.New, City = "a" }) },
        ["wrapped First"] = q => new[] { q.Select(o => new { o.Status, o.City }).Distinct().First(x => x.Status == Status.Cancelled) },
        ["Concat"] = q => q.Select(o => new { o.Status }).Distinct().Concat(q.Select(o => new { o.Status })),
        ["Union"] = q => q.Select(o => new { o.Status }).Distinct().Union(q.Select(o => new { Status = o.Other }).Distinct()),
        ["Union mixed"] = q => q.Select(o => new { V = o.Year }).Distinct().Union(q.Select(o => new { V = o.Id })),
    };

    // The server would sort, compare or compute with the stored values.
    private static readonly HashSet<string> Refused =
    [
        "bare OrderBy",
        "bare Max",
        "bare scaled Where",
        "bare scaled Sum",
        "bare scaled Max",
        "wrapped Where scaled plus",
        "wrapped OrderBy",
        "wrapped Sum scaled",
        "wrapped Max scaled",
        "wrapped Max",
        "wrapped GroupBy",
        "wrapped GroupBy other",
        "wrapped GroupBy scaled",
        "wrapped Contains",
        "Union mixed",
    ];

    // A Select after a Distinct isn't translated for any property.
    private static readonly HashSet<string> NotTranslated =
    [
        "bare scaled Select",
        "wrapped Select",
        "wrapped Select wrapped",
        "wrapped Select Distinct",
        "wrapped Select conditional",
        "wrapped Select scaled plus",
    ];

    public static TheoryData<string> Names => new(Queries.Keys);

    private static readonly List<Order> Orders =
    [
        new() { Id = 1, Status = Status.New, Other = Status.New, Maybe = Status.New, Year = 999, Scaled = 5, City = "a" },
        new() { Id = 2, Status = Status.Shipped, Other = Status.New, Year = 2020, Scaled = 5, City = "a" },
        new() { Id = 3, Status = Status.Shipped, Other = Status.Shipped, Maybe = Status.Shipped, Year = 2021, Scaled = 50, City = "b" },
        new() { Id = 4, Status = Status.Cancelled, Other = Status.New, Year = 2020, Scaled = 7, City = "b" },
        new() { Id = 5, Status = Status.New, Other = Status.New, Maybe = Status.New, Year = 999, Scaled = 5, City = "a" },
    ];

    [Theory, MemberData(nameof(Names))]
    public void Property_with_a_converter(string name)
        => Check(name, Storage.Converter);

    [Theory, MemberData(nameof(Names))]
    public void Property_with_a_representation(string name)
        => Check(name, Storage.Representation);

    private void Check(string name, Storage storage)
    {
        var query = Queries[name];
        var collection = $"Distinct{storage}{Queries.Keys.ToList().IndexOf(name)}";
        using (var seed = Create())
        {
            seed.AddRange(Orders.Select(o => new Order { Id = o.Id, Status = o.Status, Other = o.Other, Maybe = o.Maybe, Year = o.Year, Scaled = o.Scaled, City = o.City }));
            seed.SaveChanges();
        }

        using var db = Create();
        if (Refused.Contains(name))
            Assert.Throws<NativeTranslationNotSupportedException>(() => Text(query(db.Set<Order>())));
        else if (NotTranslated.Contains(name))
            Assert.Throws<InvalidOperationException>(() => Text(query(db.Set<Order>())));
        else
            Assert.Equal(Text(query(Orders.AsQueryable())), Text(query(db.Set<Order>())));

        static string Text(object rows)
            => string.Join(" ", ((System.Collections.IEnumerable)rows).Cast<object?>().Select(r => JsonSerializer.Serialize(r)).Order(StringComparer.Ordinal));

        DistinctContext Create()
            => new(new DbContextOptionsBuilder<DistinctContext>()
                .UseMongoDB(
                    database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, o => o.UseQueryProvider(MongoQueryProvider.NativeOnly))
                .ReplaceService<IModelCacheKeyFactory, StorageCacheKeyFactory>()
                .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning)).Options, storage, collection);
    }

    private class DistinctContext(DbContextOptions options, Storage storage, string collection) : DbContext(options)
    {
        public string Collection { get; } = collection;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Order>(b =>
            {
                b.ToCollection(Collection);
                b.Property(o => o.Id).ValueGeneratedNever();
                b.Property(o => o.Scaled).HasConversion(new ValueConverter<int, int>(v => 1000 - v, v => 1000 - v));
                if (storage == Storage.Converter)
                {
                    b.Property(o => o.Status).HasConversion<string>();
                    b.Property(o => o.Other).HasConversion<string>();
                    b.Property(o => o.Maybe).HasConversion<string>();
                    b.Property(o => o.Year).HasConversion<string>();
                }
                else
                {
                    b.Property(o => o.Status).HasBsonRepresentation(BsonType.String);
                    b.Property(o => o.Other).HasBsonRepresentation(BsonType.String);
                    b.Property(o => o.Maybe).HasBsonRepresentation(BsonType.String);
                    b.Property(o => o.Year).HasBsonRepresentation(BsonType.String);
                }
            });
    }

    private sealed class StorageCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime)
            => (((DistinctContext)context).Collection, designTime);
    }
}
