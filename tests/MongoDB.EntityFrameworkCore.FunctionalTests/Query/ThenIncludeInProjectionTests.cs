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
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// An entity with Includes selected beside another value. The queries don't track, so EF Core can't connect the entities by itself.
/// </summary>
public class ThenIncludeInProjectionTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    [Theory]
    [InlineData("Reference")]
    [InlineData("Reference, reference")]
    [InlineData("Reference, reference, reference")]
    [InlineData("Reference, two references")]
    [InlineData("Reference, collection")]
    [InlineData("Reference, reference, collection")]
    [InlineData("Reference, reference and collection")]
    [InlineData("Beside the included entity")]
    [InlineData("Beside the included entity twice, references and collection")]
    [InlineData("Beside a joined value")]
    [InlineData("Joined outer entity")]
    [InlineData("Joined inner entity")]
    [InlineData("In an array")]
    [InlineData("Filtered and paged")]
    [InlineData("First")]
    [InlineData("Reference below an owned object")]
    [InlineData("Reference below an owned object of the root")]
    [InlineData("Reference below an owned object of the root, reference")]
    [InlineData("Both references below owned objects")]
    public void Entity_beside_another_value_has_everything_it_includes(string shape)
    {
        using var db = CreateContext(MongoQueryProvider.NativeOnly);
        var expected = Run(LinkedOrders(db), db.Customers.AsNoTracking().ToList().AsQueryable(), shape);

        Assert.NotEmpty(expected);
        Assert.Equal(expected, Run(db.Orders.AsNoTracking(), db.Customers.AsNoTracking(), shape));
    }

    // One entry per order: what is loaded of it is shown, and the rest is shown as "-".
    private static List<string> Run(IQueryable<Order> orders, IQueryable<Customer> customers, string shape)
    {
        IQueryable<Order> included = shape switch
        {
            "Reference, reference" or "Beside the included entity" or "Beside a joined value" or "Joined outer entity" or "In an array"
                or "Filtered and paged" or "First" => orders.Include(o => o.Customer!.Region),
            "Reference, reference, reference" => orders.Include(o => o.Customer!.Region!.Country),
            "Reference, two references" => orders.Include(o => o.Customer!.Region).Include(o => o.Customer!.Agent),
            "Reference, collection" => orders.Include(o => o.Customer!.Notes),
            "Reference, reference, collection" => orders.Include(o => o.Customer!.Region!.Offices),
            "Reference, reference and collection" => orders.Include(o => o.Customer!.Region).Include(o => o.Customer!.Notes),
            "Beside the included entity twice, references and collection"
                => orders.Include(o => o.Customer!.Region!.Country).Include(o => o.Customer!.Agent).Include(o => o.Customer!.Notes),
            "Reference below an owned object" => orders.Include(o => o.Customer!.Home!.Country),
            "Reference below an owned object of the root" => orders.Include(o => o.Place!.Country),
            "Reference below an owned object of the root, reference" => orders.Include(o => o.Place!.Country).Include(o => o.Customer),
            "Both references below owned objects" => orders.Include(o => o.Place!.Country).Include(o => o.Customer!.Home!.Country),
            _ => orders.Include(o => o.Customer)
        };

        return (shape switch
        {
            "Beside the included entity" => included.OrderBy(o => o.Id).Select(o => new { o, o.Customer }).AsEnumerable()
                .Select(x => Show(x.o, shape) + "|" + Show(new Order { Customer = x.Customer }, shape)),
            // Each is an instance of its own, and has to be loaded as completely as the others.
            "Beside the included entity twice, references and collection"
                => included.OrderBy(o => o.Id).Select(o => new { First = o.Customer, o, Second = o.Customer }).AsEnumerable()
                    .Select(x => Show(x.o, shape) + "|" + Show(new Order { Customer = x.First }, shape) + "|" + Show(new Order { Customer = x.Second }, shape)),
            "Beside a joined value" => included.OrderBy(o => o.Id).Select(o => new { o, Name = o.Customer == null ? null : o.Customer.Name }).AsEnumerable()
                .Select(x => Show(x.o, shape) + "|" + x.Name),
            "Joined outer entity" => included.Join(customers, o => o.CustomerId, c => (int?)c.Id, (o, c) => new { o, c.Name }).OrderBy(x => x.o.Id)
                .AsEnumerable().Select(x => Show(x.o, shape) + "|" + x.Name),
            "Joined inner entity" => customers.Join(orders.Include(o => o.Customer!.Region), c => (int?)c.Id, o => o.CustomerId, (c, o) => new { c.Name, o })
                .OrderBy(x => x.o.Id).AsEnumerable().Select(x => Show(x.o, "Reference, reference") + "|" + x.Name),
            "In an array" => included.OrderBy(o => o.Id).Select(o => new object[] { o, o.Id }).AsEnumerable()
                .Select(x => Show((Order)x[0], shape) + "|" + x[1]),
            "Filtered and paged" => included.Where(o => o.Customer == null || o.Customer.Region == null || o.Id < 3).OrderByDescending(o => o.Id).Skip(1).Take(3)
                .Select(o => new { o, o.Id }).AsEnumerable().Select(x => Show(x.o, shape) + "|" + x.Id),
            "First" => new[] { included.OrderBy(o => o.Id).Select(o => new { o, o.Id }).First() }.Select(x => Show(x.o, shape) + "|" + x.Id),
            _ => included.OrderBy(o => o.Id).Select(o => new { o, o.Id }).AsEnumerable().Select(x => Show(x.o, shape) + "|" + x.Id)
        }).ToList();
    }

    private static string Show(Order order, string shape)
    {
        var customer = order.Customer;
        var region = customer?.Region;
        return shape switch
        {
            "Reference" => $"{order.Id} {customer?.Name ?? "-"}",
            "Reference, reference, reference" => $"{order.Id} {customer?.Name ?? "-"} {region?.Name ?? "-"} {region?.Country?.Name ?? "-"}",
            "Reference, two references" => $"{order.Id} {customer?.Name ?? "-"} {region?.Name ?? "-"} {customer?.Agent?.Name ?? "-"}",
            "Reference, collection" => $"{order.Id} {customer?.Name ?? "-"} {Ids(customer?.Notes.Select(n => n.Id))}",
            "Reference, reference, collection" => $"{order.Id} {customer?.Name ?? "-"} {region?.Name ?? "-"} {Ids(region?.Offices.Select(n => n.Id))}",
            "Reference, reference and collection" => $"{order.Id} {customer?.Name ?? "-"} {region?.Name ?? "-"} {Ids(customer?.Notes.Select(n => n.Id))}",
            "Beside the included entity twice, references and collection"
                => Show(order, "Reference, reference, reference") + Show(order, "Reference, two references") + Show(order, "Reference, collection"),
            "Reference below an owned object" => $"{order.Id} {customer?.Name ?? "-"} {customer?.Home?.City ?? "-"} {customer?.Home?.Country?.Name ?? "-"}",
            "Reference below an owned object of the root" => $"{order.Id} {order.Place?.City ?? "-"} {order.Place?.Country?.Name ?? "-"}",
            "Reference below an owned object of the root, reference" => Show(order, "Reference") + Show(order, "Reference below an owned object of the root"),
            "Both references below owned objects" => Show(order, "Reference below an owned object") + Show(order, "Reference below an owned object of the root"),
            _ => $"{order.Id} {customer?.Name ?? "-"} {region?.Name ?? "-"}"
        };

        static string Ids(IEnumerable<int>? ids)
            => ids is null ? "-" : "[" + string.Join(",", ids.Order()) + "]";
    }

    // The orders with every navigation set, from separate queries.
    private static IQueryable<Order> LinkedOrders(Context db)
    {
        var countries = db.Countries.AsNoTracking().ToList();
        var offices = db.Offices.AsNoTracking().ToList();
        var regions = db.Regions.AsNoTracking().ToList();
        regions.ForEach(r => (r.Country, r.Offices) = (countries.Find(c => c.Id == r.CountryId), offices.Where(o => o.RegionId == r.Id).ToList()));
        var notes = db.Notes.AsNoTracking().ToList();
        var agents = db.Agents.AsNoTracking().ToList();
        var customers = db.Customers.AsNoTracking().ToList();
        foreach (var customer in customers)
        {
            customer.Region = regions.Find(r => r.Id == customer.RegionId);
            customer.Agent = agents.Find(a => a.Id == customer.AgentId);
            customer.Notes = notes.Where(n => n.CustomerId == customer.Id).ToList();
            if (customer.Home is { } home)
            {
                home.Country = countries.Find(c => c.Id == home.CountryId);
            }
        }

        var orders = db.Orders.AsNoTracking().ToList();
        foreach (var order in orders)
        {
            order.Customer = customers.Find(c => c.Id == order.CustomerId);
            if (order.Place is { } place)
            {
                place.Country = countries.Find(c => c.Id == place.CountryId);
            }
        }

        return orders.AsQueryable();
    }

    private static readonly Lock SeedLock = new();
    private static bool _seeded;

    private Context CreateContext(MongoQueryProvider mode)
    {
        var options = new DbContextOptionsBuilder<Context>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, b => b.UseQueryProvider(mode))
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options;

        lock (SeedLock)
        {
            if (!_seeded)
            {
                using var db = new Context(options);
                db.AddRange(
                    new Country { Id = 1, Name = "UK" }, new Country { Id = 2, Name = "Peru" },
                    new Region { Id = 1, Name = "north", CountryId = 1 }, new Region { Id = 2, Name = "south" },
                    new Office { Id = 1, RegionId = 1 }, new Office { Id = 2, RegionId = 1 }, new Office { Id = 3 },
                    new Agent { Id = 1, Name = "Kim" },
                    new Customer { Id = 1, Name = "Ann", RegionId = 1, AgentId = 1, Home = new Home { City = "Lima", CountryId = 2 } },
                    new Customer { Id = 2, Name = "Bob", RegionId = 2, Home = new Home { City = "Rome" } },
                    // Without a region, and with one that isn't there.
                    new Customer { Id = 3, Name = "Cid", AgentId = 1 },
                    new Customer { Id = 4, Name = "Dan", RegionId = 9 },
                    new Note { Id = 1, CustomerId = 1 }, new Note { Id = 2, CustomerId = 1 }, new Note { Id = 3, CustomerId = 3 }, new Note { Id = 4 },
                    new Order { Id = 1, CustomerId = 1, Place = new Home { City = "Bath", CountryId = 1 } },
                    new Order { Id = 2, CustomerId = 2, Place = new Home { City = "Oslo" } }, new Order { Id = 3, CustomerId = 3 },
                    new Order { Id = 4, CustomerId = 4 }, new Order { Id = 5 }, new Order { Id = 6, CustomerId = 9 }, new Order { Id = 7, CustomerId = 1 });
                db.SaveChanges();
                _seeded = true;
            }
        }

        return new Context(options);
    }

    private class Context(DbContextOptions<Context> options) : DbContext(options)
    {
        public DbSet<Order> Orders => Set<Order>();
        public DbSet<Customer> Customers => Set<Customer>();
        public DbSet<Agent> Agents => Set<Agent>();
        public DbSet<Note> Notes => Set<Note>();
        public DbSet<Region> Regions => Set<Region>();
        public DbSet<Office> Offices => Set<Office>();
        public DbSet<Country> Countries => Set<Country>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Order>(b =>
            {
                b.ToCollection("thenOrders");
                b.OwnsOne(o => o.Place, h => h.HasOne(x => x.Country).WithMany().HasForeignKey(x => x.CountryId));
            });
            modelBuilder.Entity<Customer>(b =>
            {
                b.ToCollection("thenCustomers");
                b.OwnsOne(c => c.Home, h => h.HasOne(x => x.Country).WithMany().HasForeignKey(x => x.CountryId));
            });
            modelBuilder.Entity<Agent>().ToCollection("thenAgents");
            modelBuilder.Entity<Note>().ToCollection("thenNotes");
            modelBuilder.Entity<Region>().ToCollection("thenRegions");
            modelBuilder.Entity<Office>().ToCollection("thenOffices");
            modelBuilder.Entity<Country>().ToCollection("thenCountries");
        }
    }

    public class Order
    {
        public int Id { get; set; }
        public int? CustomerId { get; set; }
        public Customer? Customer { get; set; }
        public Home? Place { get; set; }
    }

    public class Customer
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int? RegionId { get; set; }
        public Region? Region { get; set; }
        public int? AgentId { get; set; }
        public Agent? Agent { get; set; }
        public Home? Home { get; set; }
        public List<Note> Notes { get; set; } = [];
    }

    public class Home
    {
        public string City { get; set; } = "";
        public int? CountryId { get; set; }
        public Country? Country { get; set; }
    }

    public class Agent
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    public class Note
    {
        public int Id { get; set; }
        public int? CustomerId { get; set; }
    }

    public class Region
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int? CountryId { get; set; }
        public Country? Country { get; set; }
        public List<Office> Offices { get; set; } = [];
    }

    public class Office
    {
        public int Id { get; set; }
        public int? RegionId { get; set; }
    }

    public class Country
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }
}
