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
/// A member of a complex or owned object that has a value converter or a <c>BsonRepresentation</c>, selected on its own, and the operators after it.
/// Every query must give what the same query over objects gives, or be refused.
/// </summary>
public class ConvertedNestedPropertyTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    // In the order of the names, Cancelled comes first.
    public enum Status { New, Shipped, Cancelled }

    public enum Storage { Converter, Representation }

    public class Box
    {
        public Status Status { get; set; }
        public Status? Maybe { get; set; }
        public int Year { get; set; }
        public int Scaled { get; set; }
        public int Plain { get; set; }
    }

    public class Order
    {
        public int Id { get; set; }
        public Box Complex { get; set; } = new();
        public Box Owned { get; set; } = new();
    }

    private static readonly Dictionary<string, Func<IQueryable<Order>, object>> Queries = new()
    {
        ["complex"] = q => q.Select(o => o.Complex.Status),
        ["complex nullable"] = q => q.Select(o => o.Complex.Maybe),
        ["complex number"] = q => q.Select(o => o.Complex.Year),
        ["complex plain"] = q => q.Select(o => o.Complex.Plain),
        ["complex plain wrapped"] = q => q.Select(o => new { o.Complex.Plain, o.Id }),
        ["complex plain Where"] = q => q.Select(o => o.Complex.Plain).Where(p => p > 1),
        ["complex beside owned"] = q => q.Select(o => new { C = o.Complex.Status, O = o.Owned.Status }),
        ["complex whole"] = q => q.Select(o => o.Complex),
        ["complex scaled"] = q => q.Select(o => o.Complex.Scaled),
        ["owned"] = q => q.Select(o => o.Owned.Status),
        ["owned nullable"] = q => q.Select(o => o.Owned.Maybe),
        ["owned number"] = q => q.Select(o => o.Owned.Year),
        ["owned scaled"] = q => q.Select(o => o.Owned.Scaled),
        ["EF.Property"] = q => q.Select(o => EF.Property<Status>(o.Complex, "Status")),
        ["after OrderBy and Take"] = q => q.OrderByDescending(o => o.Id).Take(2).Select(o => o.Complex.Status),
        ["Take"] = q => q.OrderBy(o => o.Id).Select(o => o.Complex.Status).Skip(1).Take(2),
        ["First"] = q => new[] { q.OrderBy(o => o.Id).Select(o => o.Complex.Status).First() },
        ["Last"] = q => new[] { q.OrderBy(o => o.Id).Select(o => o.Owned.Status).Last() },
        ["Where =="] = q => q.Select(o => o.Complex.Status).Where(s => s == Status.Shipped),
        ["Where !="] = q => q.Select(o => o.Owned.Status).Where(s => s != Status.Shipped),
        ["Where null"] = q => q.Select(o => o.Complex.Maybe).Where(s => s == null),
        ["Where list"] = q => q.Select(o => o.Complex.Status).Where(s => new[] { Status.New, Status.Shipped }.Contains(s)),
        ["Where number"] = q => q.Select(o => o.Complex.Year).Where(y => y > 999),
        ["Where scaled"] = q => q.Select(o => o.Complex.Scaled).Where(y => y > 5),
        ["OrderBy"] = q => q.Select(o => o.Complex.Status).OrderBy(s => s).Take(2),
        ["OrderBy number"] = q => q.Select(o => o.Owned.Year).OrderBy(y => y).Take(2),
        ["OrderBy scaled"] = q => q.Select(o => o.Owned.Scaled).OrderBy(y => y).Take(2),
        ["Distinct"] = q => q.Select(o => o.Complex.Status).Distinct(),
        ["Distinct owned"] = q => q.Select(o => o.Owned.Scaled).Distinct(),
        ["Distinct Count"] = q => new[] { q.Select(o => o.Complex.Status).Distinct().Count() },
        ["Count"] = q => new[] { q.Select(o => o.Complex.Status).Count(s => s == Status.Shipped) },
        ["Any"] = q => new[] { q.Select(o => o.Complex.Status).Any(s => s == Status.Shipped) },
        ["All"] = q => new[] { q.Select(o => o.Complex.Status).All(s => s == Status.Shipped) },
        ["Contains"] = q => new[] { q.Select(o => o.Complex.Status).Contains(Status.Shipped) },
        ["Contains missing"] = q => new[] { q.Where(o => o.Id == 1).Select(o => o.Owned.Status).Contains(Status.Shipped) },
        ["Max"] = q => new[] { q.Select(o => o.Complex.Status).Max() },
        ["Max number"] = q => new[] { q.Select(o => o.Complex.Year).Max() },
        ["Min number"] = q => new[] { q.Select(o => o.Owned.Year).Min() },
        ["Sum number"] = q => new[] { q.Select(o => o.Complex.Year).Sum() },
        ["Average number"] = q => new[] { q.Select(o => o.Owned.Year).Average() },
        ["Max scaled"] = q => new[] { q.Select(o => o.Complex.Scaled).Max() },
        ["Sum scaled"] = q => new[] { q.Select(o => o.Owned.Scaled).Sum() },
        ["second Select"] = q => q.Select(o => o.Complex.Status).Select(s => new { S = s }),
        ["second Select computed"] = q => q.Select(o => o.Complex.Scaled).Select(y => y + 1),
        ["GroupBy"] = q => q.Select(o => o.Complex.Status).GroupBy(s => s).Select(g => new { g.Key, N = g.Count() }),
        ["Concat same"] = q => q.Select(o => o.Complex.Status).Concat(q.Select(o => o.Owned.Status)),
        ["Union same"] = q => q.Select(o => o.Complex.Status).Union(q.Select(o => o.Complex.Status)),
        ["Concat plain"] = q => q.Select(o => o.Complex.Year).Concat(q.Select(o => o.Id)),
        ["computed"] = q => q.Select(o => o.Complex.Scaled + 1),
        ["conditional"] = q => q.Select(o => o.Id > 2 ? o.Complex.Status : Status.New),
        ["widened"] = q => q.Select(o => (long)o.Complex.Year),
        ["enum as number"] = q => q.Select(o => (int)o.Complex.Status),
    };

    // The server would sort, compare or compute with the stored values, or combine two kinds of them. GroupBy over a converted key is #290.
    private static readonly HashSet<string> Refused =
    [
        "Where scaled",
        "OrderBy",
        "OrderBy scaled",
        "Max",
        "Max scaled",
        "Sum scaled",
        "second Select computed",
        "GroupBy",
        "Concat plain",
        "computed",
        "conditional",
        "enum as number",
    ];

    public static TheoryData<Storage, string> Names
    {
        get
        {
            var data = new TheoryData<Storage, string>();
            foreach (var name in Queries.Keys)
            {
                data.Add(Storage.Converter, name);
                data.Add(Storage.Representation, name);
            }

            return data;
        }
    }

    private static readonly List<Order> Orders =
    [
        Create(1, Status.New, Status.New, 999, 5),
        Create(2, Status.Shipped, null, 2020, 5),
        Create(3, Status.Shipped, Status.Shipped, 10000, 50),
        Create(4, Status.Cancelled, null, 2020, 7),
    ];

    private static Order Create(int id, Status status, Status? maybe, int year, int scaled)
        => new()
        {
            Id = id,
            Complex = new() { Status = status, Maybe = maybe, Year = year, Scaled = scaled, Plain = id },
            Owned = new() { Status = status, Maybe = maybe, Year = year, Scaled = scaled, Plain = id }
        };

    [Theory, MemberData(nameof(Names))]
    public void Selects_a_nested_member(Storage storage, string name)
    {
        var query = Queries[name];
        var collection = $"Nested{storage}{Queries.Keys.ToList().IndexOf(name)}";
        using (var seed = CreateContext())
        {
            seed.AddRange(Orders.Select(o => Create(o.Id, o.Complex.Status, o.Complex.Maybe, o.Complex.Year, o.Complex.Scaled)));
            seed.SaveChanges();
        }

        using var db = CreateContext();
        if (Refused.Contains(name))
            Assert.Throws<NativeTranslationNotSupportedException>(() => Text(query(db.Orders)));
        else
            Assert.Equal(name == "EF.Property" ? Text(Orders.Select(o => o.Complex.Status)) : Text(query(Orders.AsQueryable())), Text(query(db.Orders)));

        static string Text(object rows)
            => string.Join(" ", ((System.Collections.IEnumerable)rows).Cast<object?>().Select(r => JsonSerializer.Serialize(r)).Order(StringComparer.Ordinal));

        NestedContext CreateContext()
            => new(new DbContextOptionsBuilder<NestedContext>()
                .UseMongoDB(
                    database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, o => o.UseQueryProvider(MongoQueryProvider.NativeOnly))
                .ReplaceService<IModelCacheKeyFactory, CollectionCacheKeyFactory>()
                .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning)).Options, storage, collection);
    }

    private class NestedContext(DbContextOptions options, Storage storage, string collection) : DbContext(options)
    {
        public string Collection { get; } = collection;
        public DbSet<Order> Orders => Set<Order>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Order>(b =>
            {
                b.ToCollection(Collection);
                b.Property(o => o.Id).ValueGeneratedNever();
                var scale = new ValueConverter<int, int>(v => 1000 - v, v => 1000 - v);
                b.ComplexProperty(o => o.Complex, c =>
                {
                    c.Property(x => x.Scaled).HasConversion(scale);
                    if (storage == Storage.Converter)
                    {
                        c.Property(x => x.Status).HasConversion<string>();
                        c.Property(x => x.Maybe).HasConversion<string>();
                        c.Property(x => x.Year).HasConversion<string>();
                    }
                    else
                    {
                        c.Property(x => x.Status).Metadata.SetBsonRepresentation(BsonType.String, null, null);
                        c.Property(x => x.Maybe).Metadata.SetBsonRepresentation(BsonType.String, null, null);
                        c.Property(x => x.Year).Metadata.SetBsonRepresentation(BsonType.String, null, null);
                    }
                });
                b.OwnsOne(o => o.Owned, c =>
                {
                    c.Property(x => x.Scaled).HasConversion(scale);
                    if (storage == Storage.Converter)
                    {
                        c.Property(x => x.Status).HasConversion<string>();
                        c.Property(x => x.Maybe).HasConversion<string>();
                        c.Property(x => x.Year).HasConversion<string>();
                    }
                    else
                    {
                        c.Property(x => x.Status).HasBsonRepresentation(BsonType.String);
                        c.Property(x => x.Maybe).HasBsonRepresentation(BsonType.String);
                        c.Property(x => x.Year).HasBsonRepresentation(BsonType.String);
                    }
                });
            });
    }

    private sealed class CollectionCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime)
            => (((NestedContext)context).Collection, designTime);
    }
}
