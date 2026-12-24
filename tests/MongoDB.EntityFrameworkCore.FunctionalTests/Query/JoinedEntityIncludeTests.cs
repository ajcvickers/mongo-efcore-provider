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
/// An entity reached through more than one join: read from the document it is in, never silently null.
/// </summary>
[XUnitCollection("QueryTests")]
public class JoinedEntityIncludeTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public static TheoryData<MongoQueryProvider> FallbackModes => [MongoQueryProvider.Native, MongoQueryProvider.DriverLinq];

    [Theory]
    [MemberData(nameof(FallbackModes))]
    public void Reference_of_an_included_element_is_loaded_beside_an_included_reference_with_a_collection(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode);

        var orders = db.Orders
            .Include(o => o.Customer).ThenInclude(c => c!.Notes)
            .Include(o => o.Lines).ThenInclude(l => l.Product)
            .ToList().OrderBy(o => o.Id).ToList();

        Assert.Equal([1, 2, 3], orders.Select(o => o.Id));
        Assert.Equal(["pen", null], orders[0].Lines.OrderBy(l => l.Id).Select(l => l.Product?.Name));
        Assert.Equal([1], orders[0].Customer!.Notes.Select(n => n.Id));
        Assert.Null(orders[2].Customer);
        Assert.Equal(["ink"], orders[2].Lines.Select(l => l.Product?.Name));
    }

    [Theory]
    [MemberData(nameof(FallbackModes))]
    public void Entity_reached_through_two_references_is_loaded_with_its_owned_type(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode);

        Assert.Equal(["north@N", "south@", null], db.Orders.OrderBy(o => o.Id).Select(o => o.Customer!.Region).ToList().Select(Describe));

        // Two joins with an operator between them.
        Assert.Equal(["north@N", "south@"], db.Orders.OrderBy(o => o.Id).Take(2).Select(o => o.Customer).Where(c => c!.Id > 0).Select(c => c!.Region).ToList().Select(Describe));

        Assert.Equal([null, "north@N", "south@"], db.Orders.Select(o => o.Customer!.Region).Distinct().ToList().Select(Describe).Order());
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Selecting_an_entity_reached_through_two_references_with_its_own_include(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode);
        var orders = db.Orders.AsNoTracking();

        Assert.Equal([null, "north@N:1", "south@:"],
            orders.Include(o => o.Customer!.Region!.Offices).Select(o => o.Customer!.Region).ToList().Select(DescribeOffices).Order());
        Assert.Equal([null, "1:north@N", "2:south@"],
            orders.Include(o => o.Customer!.Region).Select(o => o.Customer).ToList()
                .Select(c => c is null ? null : $"{c.Id}:{Describe(c.Region)}").Order());

        // Two joins with an operator between them.
        Assert.Equal(["north@N:1", "south@:"],
            orders.Include(o => o.Customer!.Region!.Offices)
                .Select(o => o.Customer).Where(c => c!.Id > 0).Select(c => c!.Region).ToList().Select(DescribeOffices).Order());

        // Nothing is read from the entity.
        Assert.Equal(3, orders.Include(o => o.Customer!.Region).Select(o => o.Customer).Count());

        static string? DescribeOffices(Region? region)
            => region is null ? null : $"{Describe(region)}:{string.Join(",", region.Offices.Select(o => o.Id))}";
    }

    private static string? Describe(Region? region)
        => region is null ? null : $"{region.Name}@{region.Code?.Value}";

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
                    new Region { Id = 1, Name = "north", Code = new() { Value = "N" } }, new Region { Id = 2, Name = "south" },
                    new Office { Id = 1, RegionId = 1 }, new Office { Id = 2 },
                    new Customer { Id = 1, RegionId = 1 }, new Customer { Id = 2, RegionId = 2 },
                    new Note { Id = 1, CustomerId = 1 }, new Note { Id = 2 },
                    new Product { Id = 1, Name = "pen" }, new Product { Id = 2, Name = "ink" },
                    new Order { Id = 1, CustomerId = 1 }, new Order { Id = 2, CustomerId = 2 }, new Order { Id = 3 },
                    new Line { Id = 1, OrderId = 1, ProductId = 1 }, new Line { Id = 2, OrderId = 1 }, new Line { Id = 3, OrderId = 3, ProductId = 2 });
                db.SaveChanges();
                _seeded = true;
            }
        }

        return new Context(options);
    }

    private class Context(DbContextOptions<Context> options) : DbContext(options)
    {
        public DbSet<Order> Orders => Set<Order>();
        public DbSet<Line> Lines => Set<Line>();
        public DbSet<Product> Products => Set<Product>();
        public DbSet<Customer> Customers => Set<Customer>();
        public DbSet<Note> Notes => Set<Note>();
        public DbSet<Region> Regions => Set<Region>();
        public DbSet<Office> Offices => Set<Office>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Order>().ToCollection("joinedOrders");
            modelBuilder.Entity<Line>().ToCollection("joinedLines");
            modelBuilder.Entity<Product>().ToCollection("joinedProducts");
            modelBuilder.Entity<Customer>().ToCollection("joinedCustomers");
            modelBuilder.Entity<Note>().ToCollection("joinedNotes");
            modelBuilder.Entity<Region>(b => { b.ToCollection("joinedRegions"); b.OwnsOne(r => r.Code); });
            modelBuilder.Entity<Office>().ToCollection("joinedOffices");
        }
    }

    public class Order
    {
        public int Id { get; set; }
        public int? CustomerId { get; set; }
        public Customer? Customer { get; set; }
        public List<Line> Lines { get; set; } = [];
    }

    public class Line
    {
        public int Id { get; set; }
        public int? OrderId { get; set; }
        public int? ProductId { get; set; }
        public Product? Product { get; set; }
    }

    public class Product
    {
        public int Id { get; set; }
        public string Name { get; set; } = null!;
    }

    public class Customer
    {
        public int Id { get; set; }
        public int? RegionId { get; set; }
        public Region? Region { get; set; }
        public List<Note> Notes { get; set; } = [];
    }

    public class Note
    {
        public int Id { get; set; }
        public int? CustomerId { get; set; }
    }

    public class Region
    {
        public int Id { get; set; }
        public string Name { get; set; } = null!;
        public RegionCode? Code { get; set; }
        public List<Office> Offices { get; set; } = [];
    }

    public class RegionCode
    {
        public string? Value { get; set; }
    }

    public class Office
    {
        public int Id { get; set; }
        public int? RegionId { get; set; }
    }
}
