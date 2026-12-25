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
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Comparisons of two enum properties that are stored as strings, in the same document, in a joined document and in an element. Every query must
/// give what the same query over objects gives, or be refused.
/// </summary>
public class ConvertedPropertyPairTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    // In the order of the names, Cancelled comes first.
    public enum Status { New, Shipped, Cancelled }

    public enum Storage { Converter, Representation }

    public class Customer
    {
        public int Id { get; set; }
        public Status Preferred { get; set; }
        public Status? Last { get; set; }
        public List<Order> Orders { get; set; } = [];
    }

    public class Line
    {
        public Status Status { get; set; }
        public Status? Maybe { get; set; }
        public int First { get; set; }
        public int Second { get; set; }
    }

    public class Box
    {
        public Status Status { get; set; }
    }

    public class Order
    {
        public int Id { get; set; }
        public Status Status { get; set; }
        public Status Other { get; set; }
        public Status? Maybe { get; set; }
        public Status? Perhaps { get; set; }
        public Status Plain { get; set; }
        public Box Box { get; set; } = new();
        public int CustomerId { get; set; }
        public Customer Customer { get; set; } = null!;
        public List<Line> Lines { get; set; } = [];
    }

    private static readonly Dictionary<string, Func<IQueryable<Order>, IQueryable<Customer>, object>> Queries = new()
    {
        ["=="] = (o, _) => o.Where(x => x.Status == x.Other).Select(x => x.Id),
        ["!="] = (o, _) => o.Where(x => x.Status != x.Other).Select(x => x.Id),
        ["not =="] = (o, _) => o.Where(x => !(x.Status == x.Other)).Select(x => x.Id),
        ["Equals"] = (o, _) => o.Where(x => x.Status.Equals(x.Other)).Select(x => x.Id),
        ["== and another"] = (o, _) => o.Where(x => x.Status == x.Other && x.Id > 1).Select(x => x.Id),
        ["nullable == nullable"] = (o, _) => o.Where(x => x.Maybe == x.Perhaps).Select(x => x.Id),
        ["nullable != nullable"] = (o, _) => o.Where(x => x.Maybe != x.Perhaps).Select(x => x.Id),
        ["nullable == value"] = (o, _) => o.Where(x => x.Maybe == x.Status).Select(x => x.Id),
        ["value == nullable"] = (o, _) => o.Where(x => x.Status == x.Maybe).Select(x => x.Id),
        ["nullable != value"] = (o, _) => o.Where(x => x.Maybe != x.Status).Select(x => x.Id),
        ["Value =="] = (o, _) => o.Where(x => x.Maybe != null && x.Maybe!.Value == x.Status).Select(x => x.Id),
        ["complex =="] = (o, _) => o.Where(x => x.Box.Status == x.Status).Select(x => x.Id),
        ["complex !="] = (o, _) => o.Where(x => x.Status != x.Box.Status).Select(x => x.Id),
        ["joined =="] = (o, _) => o.Where(x => x.Customer.Preferred == x.Status).Select(x => x.Id),
        ["joined !="] = (o, _) => o.Where(x => x.Status != x.Customer.Preferred).Select(x => x.Id),
        ["joined nullable =="] = (o, _) => o.Where(x => x.Customer.Last == x.Maybe).Select(x => x.Id),
        ["joined nullable == value"] = (o, _) => o.Where(x => x.Customer.Last == x.Status).Select(x => x.Id),
        ["both joined"] = (o, _) => o.Where(x => x.Customer.Preferred == x.Customer.Last).Select(x => x.Id),
        ["element =="] = (o, _) => o.Where(x => x.Lines.Any(l => l.Status == x.Status)).Select(x => x.Id),
        ["element !="] = (o, _) => o.Where(x => x.Lines.Any(l => l.Status != x.Status)).Select(x => x.Id),
        ["element nullable =="] = (o, _) => o.Where(x => x.Lines.Any(l => l.Maybe == x.Maybe)).Select(x => x.Id),
        ["element == element"] = (o, _) => o.Where(x => x.Lines.Any(l => l.Status == l.Maybe)).Select(x => x.Id),
        ["element All"] = (o, _) => o.Where(x => x.Lines.All(l => l.Status == x.Status)).Select(x => x.Id),
        ["element Count"] = (o, _) => o.Where(x => x.Lines.Count(l => l.Status == x.Status) == 1).Select(x => x.Id),
        ["navigation Any"] = (_, c) => c.Where(y => y.Orders.Any(x => x.Status == y.Preferred)).Select(y => y.Id),
        ["SelectMany =="] = (_, c) => c.SelectMany(y => y.Orders, (y, x) => new { x.Id, x.Status, y.Preferred }).Where(r => r.Status == r.Preferred),
        ["SelectMany nullable =="] = (_, c) => c.SelectMany(y => y.Orders, (y, x) => new { x.Id, x.Maybe, y.Last }).Where(r => r.Maybe == r.Last),
        ["owned SelectMany =="] = (o, _) => o.SelectMany(x => x.Lines, (x, l) => new { x.Id, x.Status, Line = l.Status }).Where(r => r.Status == r.Line),
        ["SelectMany Distinct"] = (_, c) => c.SelectMany(y => y.Orders, (y, x) => new { x.Status }).Distinct(),
        ["owned SelectMany bare"] = (o, _) => o.SelectMany(x => x.Lines).Select(l => l.Status),
        ["join key"] = (o, c) => o.Join(c, x => x.Status, y => y.Preferred, (x, y) => new { x.Id, C = y.Id }),
        ["projected"] = (o, _) => o.Select(x => new { x.Id, Same = x.Status == x.Other }),
        ["projected bare"] = (o, _) => o.Select(x => x.Status == x.Other),
        ["projected conditional"] = (o, _) => o.Select(x => new { x.Id, V = x.Status == x.Other ? 1 : 2 }),
        ["projected nullable"] = (o, _) => o.Select(x => new { x.Id, Same = x.Maybe == x.Perhaps, Other = x.Maybe != x.Status }),
        ["projected joined"] = (o, _) => o.Select(x => new { x.Id, Same = x.Customer.Preferred == x.Status }),
        ["projected joined nullable"] = (o, _) => o.Select(x => new { x.Id, Same = x.Customer.Last == x.Maybe }),
        ["projected <"] = (o, _) => o.Select(x => new { x.Id, Less = x.Status < x.Other }),
        ["GroupBy"] = (o, _) => o.GroupBy(x => x.Status == x.Other).Select(g => new { g.Key, N = g.Count() }),
        ["GroupBy Count"] = (o, _) => o.GroupBy(x => x.CustomerId).Select(g => new { g.Key, N = g.Count(x => x.Status == x.Other) }),
        ["Sum"] = (o, _) => new[] { o.Sum(x => x.Status == x.Other ? x.Id : 0) },
        ["Distinct"] = (o, _) => o.Select(x => new { Same = x.Status == x.Other }).Distinct(),
        ["OrderBy joined"] = (o, _) => o.OrderBy(x => x.Customer.Preferred == x.Status).ThenBy(x => x.Id).Take(2).Select(x => x.Id),
        ["plain element == element"] = (o, _) => o.Where(x => x.Lines.Any(l => l.First == l.Second)).Select(x => x.Id),
        ["OrderBy"] = (o, _) => o.OrderBy(x => x.Status == x.Other).ThenBy(x => x.Id).Take(2).Select(x => x.Id),
        ["Count"] = (o, _) => new[] { o.Count(x => x.Status == x.Other) },
        ["<"] = (o, _) => o.Where(x => x.Status < x.Other).Select(x => x.Id),
        [">= nullable"] = (o, _) => o.Where(x => x.Maybe >= x.Status).Select(x => x.Id),
        ["joined <"] = (o, _) => o.Where(x => x.Customer.Preferred < x.Status).Select(x => x.Id),
        ["== a plain enum"] = (o, _) => o.Where(x => x.Status == x.Plain).Select(x => x.Id),
        ["!= a plain enum"] = (o, _) => o.Where(x => x.Plain != x.Status).Select(x => x.Id),
    };

    // The server would compare the names, or a name with a number.
    private static readonly HashSet<string> Refused = ["<", "projected <", ">= nullable", "joined <", "== a plain enum", "!= a plain enum"];

    // Two members of the same element can't be compared, however they are stored (#282).
    private static readonly HashSet<string> NotTranslated = ["element == element", "plain element == element"];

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

    [Theory, MemberData(nameof(Names))]
    public void Compares_two_properties(Storage storage, string name)
    {
        var query = Queries[name];
        var prefix = $"Pair{storage}{Queries.Keys.ToList().IndexOf(name)}";
        var (orders, customers) = Data();
        using (var seed = Create())
        {
            seed.AddRange(customers);
            seed.AddRange(orders);
            seed.SaveChanges();
        }

        using var db = Create();
        if (Refused.Contains(name) || NotTranslated.Contains(name))
            Assert.Throws<NativeTranslationNotSupportedException>(() => Text(query(db.Set<Order>(), db.Set<Customer>())));
        else
            Assert.Equal(Text(query(orders.AsQueryable(), customers.AsQueryable())), Text(query(db.Set<Order>(), db.Set<Customer>())));

        static string Text(object rows)
            => string.Join(" ", ((System.Collections.IEnumerable)rows).Cast<object?>().Select(r => JsonSerializer.Serialize(r)).Order(StringComparer.Ordinal));

        PairContext Create()
            => new(new DbContextOptionsBuilder<PairContext>()
                .UseMongoDB(
                    database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, o => o.UseQueryProvider(MongoQueryProvider.NativeOnly))
                .ReplaceService<IModelCacheKeyFactory, PrefixCacheKeyFactory>()
                .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning)).Options, storage, prefix);
    }

    private static (List<Order>, List<Customer>) Data()
    {
        Customer[] customers =
        [
            new() { Id = 1, Preferred = Status.New, Last = Status.New },
            new() { Id = 2, Preferred = Status.Shipped }
        ];
        Order[] orders =
        [
            new() { Id = 1, Status = Status.New, Other = Status.New, Maybe = Status.New, Perhaps = Status.New, Customer = customers[0],
                Lines = [new() { Status = Status.New, Maybe = Status.New }, new() { Status = Status.Shipped }] },
            new() { Id = 2, Status = Status.Shipped, Other = Status.New, Perhaps = Status.New, Plain = Status.Shipped, Box = new() { Status = Status.Shipped }, Customer = customers[1],
                Lines = [new() { Status = Status.Shipped }, new() { Status = Status.Shipped, Maybe = Status.New }] },
            new() { Id = 3, Status = Status.Cancelled, Other = Status.Shipped, Maybe = Status.Shipped, Plain = Status.New, Customer = customers[1],
                Lines = [new() { Status = Status.New, Maybe = Status.Shipped, First = 1 }] },
            new() { Id = 4, Status = Status.Cancelled, Other = Status.Cancelled, Customer = customers[0], Plain = Status.Cancelled }
        ];

        foreach (var order in orders)
        {
            order.CustomerId = order.Customer.Id;
            order.Customer.Orders.Add(order);
        }

        return ([.. orders], [.. customers]);
    }

    private class PairContext(DbContextOptions options, Storage storage, string prefix) : DbContext(options)
    {
        public string Prefix { get; } = prefix;
        public DbSet<Order> Orders => Set<Order>();
        public DbSet<Customer> Customers => Set<Customer>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Customer>(b =>
            {
                b.ToCollection(Prefix + "Customers");
                b.Property(c => c.Id).ValueGeneratedNever();
                Store(b.Property(c => c.Preferred));
                Store(b.Property(c => c.Last));
            });
            modelBuilder.Entity<Order>(b =>
            {
                b.ToCollection(Prefix + "Orders");
                b.Property(o => o.Id).ValueGeneratedNever();
                b.HasOne(o => o.Customer).WithMany(c => c.Orders).HasForeignKey(o => o.CustomerId);
                Store(b.Property(o => o.Status));
                Store(b.Property(o => o.Other));
                Store(b.Property(o => o.Maybe));
                Store(b.Property(o => o.Perhaps));
                var boxStatus = b.ComplexProperty(o => o.Box).Property(x => x.Status);
                if (storage == Storage.Converter)
                    boxStatus.HasConversion<string>();
                else
                    boxStatus.Metadata.SetBsonRepresentation(BsonType.String, null, null);
                b.OwnsMany(o => o.Lines, l =>
                {
                    Store(l.Property(x => x.Status));
                    Store(l.Property(x => x.Maybe));
                });
            });
        }

        private void Store<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.PropertyBuilder<T> property)
        {
            if (storage == Storage.Converter)
                property.HasConversion<string>();
            else
                property.HasBsonRepresentation(BsonType.String);
        }
    }

    private sealed class PrefixCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime)
            => (((PairContext)context).Prefix, designTime);
    }
}
