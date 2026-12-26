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
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Metadata;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Selecting an owned object or list, or a whole complex value, of a referenced or joined entity (#285), or of the root beside one (#287). Every query is compared with LINQ over the same
/// objects in memory: where the reference is missing the object is <see langword="null"/>, or <c>default</c> for a struct, as in EF Core's
/// relational providers.
/// </summary>
[XUnitCollection("QueryTests")]
public class ObjectsOfReferencesTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Place
    {
        public string City { get; set; } = "";
        public Spot Spot { get; set; }
    }

    public struct Spot
    {
        public int X { get; set; }
        public int Y { get; set; }
    }

    public class Home
    {
        public string Street { get; set; } = "";
        public Garden? Garden { get; set; }
        public List<Room> Rooms { get; set; } = [];
    }

    public class Garden
    {
        public int Trees { get; set; }
    }

    public class Badge
    {
        public string Code { get; set; } = "";
    }

    public class Room
    {
        public string Name { get; set; } = "";
    }

    public class Region
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public Place Seat { get; set; } = new();
        public Garden? Park { get; set; }
    }

    public class Customer
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public Place Place { get; set; } = new();
        public Spot Desk { get; set; }
        public Home? Home { get; set; }
        public Badge Badge { get; set; } = new();
        public List<Room> Offices { get; set; } = [];
        public int? RegionId { get; set; }
        public Region? Region { get; set; }
#if !EF8 && !EF9
        public Place? Spare { get; set; }
        public List<Place> Stops { get; set; } = [];
#endif
    }

    public class Order
    {
        public int Id { get; set; }
        public string Label { get; set; } = "";
        public Place Place { get; set; } = new();
        public Home? Depot { get; set; }
        public List<Room> Offices { get; set; } = [];
        public int? CustomerId { get; set; }
        public Customer? Customer { get; set; }
        public int? BackupId { get; set; }
        public Customer? Backup { get; set; }
    }

    private sealed class Db(DbContextOptions options, string suffix) : DbContext(options)
    {
        public DbSet<Order> Orders => Set<Order>();
        public DbSet<Customer> Customers => Set<Customer>();
        public DbSet<Region> Regions => Set<Region>();

        protected override void OnModelCreating(ModelBuilder mb)
        {
            mb.Entity<Region>(b =>
            {
                b.ToCollection("regions" + suffix);
                b.Property(r => r.Id).ValueGeneratedNever();
                b.ComplexProperty(r => r.Seat, p => p.ComplexProperty(s => s.Spot));
                b.OwnsOne(r => r.Park);
            });
            mb.Entity<Customer>(b =>
            {
                b.ToCollection("customers" + suffix);
                b.Property(c => c.Id).ValueGeneratedNever();
                b.ComplexProperty(c => c.Place, p => p.ComplexProperty(s => s.Spot));
                b.ComplexProperty(c => c.Desk).HasPropertyAnnotation(MongoAnnotationNames.ElementName, "desk_at");
                b.OwnsOne(c => c.Home, h =>
                {
                    h.HasElementName("house");
                    h.OwnsOne(x => x.Garden);
                    h.OwnsMany(x => x.Rooms);
                });
                b.OwnsOne(c => c.Badge);
                b.Navigation(c => c.Badge).IsRequired();
                b.OwnsMany(c => c.Offices);
                b.HasOne(c => c.Region).WithMany().HasForeignKey(c => c.RegionId);
#if !EF8 && !EF9
                b.ComplexProperty(c => c.Spare, p => p.ComplexProperty(s => s.Spot));
                b.ComplexCollection(c => c.Stops, p => p.ComplexProperty(s => s.Spot));
#endif
            });
            mb.Entity<Order>(b =>
            {
                b.ToCollection("orders" + suffix);
                b.Property(o => o.Id).ValueGeneratedNever();
                b.ComplexProperty(o => o.Place, p => p.ComplexProperty(s => s.Spot));
                b.OwnsOne(o => o.Depot, h =>
                {
                    h.OwnsOne(x => x.Garden);
                    h.OwnsMany(x => x.Rooms);
                });
                b.OwnsMany(o => o.Offices);
                b.HasOne(o => o.Customer).WithMany().HasForeignKey(o => o.CustomerId);
                b.HasOne(o => o.Backup).WithMany().HasForeignKey(o => o.BackupId);
            });
        }
    }

    private static List<Room> Rooms(params string[] names) => names.Select(n => new Room { Name = n }).ToList();

    private static Place At(string city, int x) => new() { City = city, Spot = new Spot { X = x, Y = x + 1 } };

    // Region 2 has no park. Customer 2 has no home and no region, customer 3 a home without a garden and without rooms. Order 3 has no customer,
    // order 4 one that is not there, and orders 1 and 2 have the same two customers the other way round. Orders have offices like customers, and a
    // depot of the type of their home.
    private static (Order[] Orders, Customer[] Customers, Region[] Regions) Data(bool linked)
    {
        Region[] regions =
        [
            new() { Id = 1, Name = "north", Seat = At("Oslo", 10), Park = new Garden { Trees = 100 } },
            new() { Id = 2, Name = "south", Seat = At("Rome", 20) }
        ];
        Customer[] customers =
        [
            new()
            {
                Id = 1, Name = "ann", Badge = new Badge { Code = "A1" }, Offices = Rooms("a1", "a2"), Place = At("Bergen", 1), Desk = new Spot { X = 5, Y = 6 }, RegionId = 1,
                Home = new Home { Street = "Main", Garden = new Garden { Trees = 3 }, Rooms = [new() { Name = "hall" }, new() { Name = "attic" }] }
            },
            new() { Id = 2, Name = "bob", Badge = new Badge { Code = "B2" }, Place = At("Turin", 2), Desk = new Spot { X = 7, Y = 8 } },
            new()
            {
                Id = 3, Name = "cat", Badge = new Badge { Code = "C3" }, Offices = Rooms("c1"), Place = At("Milan", 3), Desk = new Spot { X = 9, Y = 9 }, RegionId = 2, Home = new Home { Street = "Side" }
            }
        ];
#if !EF8 && !EF9
        customers[0].Spare = At("Spare", 50);
        customers[0].Stops = [At("s1", 1), At("s2", 2)];
        customers[2].Stops = [At("s3", 3)];
#endif
        Order[] orders =
        [
            new() { Id = 1, Label = "one", Place = At("o1", 11), Offices = Rooms("x1"), Depot = new Home { Street = "Dock", Rooms = Rooms("bay") }, CustomerId = 1, BackupId = 2 },
            new() { Id = 2, Label = "two", Place = At("o2", 12), CustomerId = 2, BackupId = 1 },
            new() { Id = 3, Label = "three", Place = At("o3", 13), Offices = Rooms("x3", "y3"), Depot = new Home { Street = "Pier", Garden = new Garden { Trees = 1 } }, BackupId = 3 },
            new() { Id = 4, Label = "four", Place = At("o4", 14), CustomerId = 99, BackupId = 3 },
            new() { Id = 5, Label = "five", Place = At("o5", 15), CustomerId = 3 }
        ];
        if (linked)
        {
            foreach (var customer in customers)
            {
                customer.Region = regions.SingleOrDefault(r => r.Id == customer.RegionId);
            }

            foreach (var order in orders)
            {
                order.Customer = customers.SingleOrDefault(c => c.Id == order.CustomerId);
                order.Backup = customers.SingleOrDefault(c => c.Id == order.BackupId);
            }
        }

        return (orders, customers, regions);
    }

    private static string Show(Place? p) => p is null ? "null" : $"{p.City}@{Show(p.Spot)}";
    private static string Show(Spot s) => $"{s.X}/{s.Y}";
    private static string Show(Spot? s) => s is { } value ? Show(value) : "null";
    private static string Show(Garden? g) => g is null ? "null" : $"{g.Trees} trees";
    private static string Show(Home? h) => h is null ? "null" : $"{h.Street}[{Show(h.Garden)}|{string.Join(",", h.Rooms.Select(r => r.Name))}]";
    private static string Show(IEnumerable<Room>? rs) => rs is null ? "null" : $"[{string.Join(",", rs.Select(r => r.Name))}]";
    private static string Show(IEnumerable<Place>? ps) => ps is null ? "null" : string.Join(",", ps.Select(Show));

    private sealed record Shape(Func<Db, IEnumerable<string>> Query, Func<Order[], Customer[], IEnumerable<string>> Expected);

    private static readonly Dictionary<string, Shape> Shapes = new()
    {
        ["Complex_class"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => o.Customer!.Place).AsEnumerable().Select(Show),
            (os, _) => os.Select(o => Show(o.Customer?.Place))),
        ["Complex_class_beside_a_value"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Label, o.Customer!.Place }).AsEnumerable().Select(x => x.Label + Show(x.Place)),
            (os, _) => os.Select(o => o.Label + Show(o.Customer?.Place))),
        ["Complex_class_of_every_document"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { A = o.Place, B = o.Customer!.Place, C = o.Backup!.Place }).AsEnumerable()
                .Select(x => Show(x.A) + Show(x.B) + Show(x.C)),
            (os, _) => os.Select(o => Show(o.Place) + Show(o.Customer?.Place) + Show(o.Backup?.Place))),
        ["Complex_struct"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => o.Customer!.Desk).AsEnumerable().Select(Show),
            (os, _) => os.Select(o => Show(o.Customer?.Desk ?? default))),
        ["Complex_struct_lifted"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => o.Customer != null ? o.Customer.Desk : (Spot?)null).AsEnumerable().Select(Show),
            (os, _) => os.Select(o => Show(o.Customer?.Desk))),
        ["Complex_struct_lifted_beside_a_value"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Label, D = o.Customer != null ? o.Customer.Desk : (Spot?)null }).AsEnumerable()
                .Select(x => x.Label + Show(x.D)),
            (os, _) => os.Select(o => o.Label + Show(o.Customer?.Desk))),
        ["Complex_nested"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, S = o.Customer!.Place.Spot }).AsEnumerable().Select(x => x.Id + Show(x.S)),
            (os, _) => os.Select(o => o.Id + Show(o.Customer?.Place.Spot ?? default))),
        ["Complex_of_a_reference_of_a_reference"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => o.Customer!.Region!.Seat).AsEnumerable().Select(Show),
            (os, _) => os.Select(o => Show(o.Customer?.Region?.Seat))),
        ["Complex_of_a_chain_beside_values"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Label, o.Customer!.Region!.Seat, C = o.Customer.Place }).AsEnumerable()
                .Select(x => x.Label + Show(x.Seat) + Show(x.C)),
            (os, _) => os.Select(o => o.Label + Show(o.Customer?.Region?.Seat) + Show(o.Customer?.Place))),
        ["Complex_beside_its_entity"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Customer, o.Customer!.Place }).AsEnumerable()
                .Select(x => x.Customer?.Name + Show(x.Customer?.Home) + Show(x.Place)),
            (os, _) => os.Select(o => o.Customer?.Name + Show(o.Customer?.Home) + Show(o.Customer?.Place))),
        ["Complex_beside_the_root"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o, o.Backup!.Place }).AsEnumerable().Select(x => x.o.Label + Show(x.o.Place) + Show(x.Place)),
            (os, _) => os.Select(o => o.Label + Show(o.Place) + Show(o.Backup?.Place))),
        ["Complex_EF_Property"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => EF.Property<Place>(o.Customer!, "Place")).AsEnumerable().Select(Show),
            (os, _) => os.Select(o => Show(o.Customer?.Place))),
        ["Complex_paged"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => o.Customer!.Place).Skip(1).Take(2).AsEnumerable().Select(Show),
            (os, _) => os.Skip(1).Take(2).Select(o => Show(o.Customer?.Place))),
        ["Complex_first"] = new(
            db => [Show(db.Orders.OrderBy(o => o.Id).Select(o => o.Customer!.Place).First())],
            (os, _) => [Show(os.First().Customer?.Place)]),
        ["Complex_filtered_by_the_reference"] = new(
            db => db.Orders.Where(o => o.Customer!.Place.City != "Turin").OrderBy(o => o.Customer!.Name).ThenBy(o => o.Id)
                .Select(o => o.Customer!.Place).AsEnumerable().Select(Show),
            (os, _) => os.Where(o => o.Customer?.Place.City != "Turin").OrderBy(o => o.Customer?.Name, StringComparer.Ordinal).ThenBy(o => o.Id)
                .Select(o => Show(o.Customer?.Place))),
        ["Complex_of_a_join"] = new(
            db => db.Orders.Join(db.Customers, o => o.CustomerId, c => (int?)c.Id, (o, c) => new { o.Label, O = o.Place, C = c.Place, c.Desk })
                .OrderBy(x => x.Label).AsEnumerable().Select(x => x.Label + Show(x.O) + Show(x.C) + Show(x.Desk)),
            (os, cs) => os.Join(cs, o => o.CustomerId, c => (int?)c.Id, (o, c) => o.Label + Show(o.Place) + Show(c.Place) + Show(c.Desk))
                .Order(StringComparer.Ordinal)),
        ["Complex_of_the_outer_side_of_a_join"] = new(
            db => db.Orders.Join(db.Customers, o => o.CustomerId, c => (int?)c.Id, (o, c) => o.Place).AsEnumerable().Select(Show).Order(StringComparer.Ordinal),
            (os, cs) => os.Join(cs, o => o.CustomerId, c => (int?)c.Id, (o, c) => Show(o.Place)).Order(StringComparer.Ordinal)),
        ["Complex_class_or_null"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Label, P = o.Customer != null ? o.Customer.Place : null }).AsEnumerable()
                .Select(x => x.Label + Show(x.P)),
            (os, _) => os.Select(o => o.Label + Show(o.Customer?.Place))),
        ["Complex_after_an_Include"] = new(
            db => db.Orders.Include(o => o.Customer).OrderBy(o => o.Id).Select(o => o.Customer!.Place).AsEnumerable().Select(Show),
            (os, _) => os.Select(o => Show(o.Customer?.Place))),
        ["Complex_of_a_left_join"] = new(
            db => (from o in db.Orders
                   join c in db.Customers on o.CustomerId equals (int?)c.Id into g
                   from c in g.DefaultIfEmpty()
                   orderby o.Id
                   select new { o.Label, c.Desk, c.Home, c.Place }).AsEnumerable().Select(x => x.Label + Show(x.Desk) + Show(x.Home) + Show(x.Place)),
            (os, _) => os.Select(o => o.Label + Show(o.Customer?.Desk ?? default) + Show(o.Customer?.Home) + Show(o.Customer?.Place))),
        ["Complex_in_an_array"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new object?[] { o.Label, o.Customer!.Place }).AsEnumerable()
                .Select(x => x[0] + Show((Place?)x[1])),
            (os, _) => os.Select(o => o.Label + Show(o.Customer?.Place))),
        ["Objects_of_three_joined_entities"] = new(
            db => (from o in db.Orders
                   join c in db.Customers on o.CustomerId equals (int?)c.Id
                   join r in db.Regions on c.RegionId equals (int?)r.Id
                   orderby o.Id
                   select new { o.Place, c.Home, r.Seat, r.Park }).AsEnumerable()
                .Select(x => Show(x.Place) + Show(x.Home) + Show(x.Seat) + Show(x.Park)),
            (os, _) => os.Where(o => o.Customer?.Region != null)
                .Select(o => Show(o.Place) + Show(o.Customer!.Home) + Show(o.Customer.Region!.Seat) + Show(o.Customer.Region.Park))),
#if !EF8 && !EF9
        ["Complex_optional"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Label, o.Customer!.Spare }).AsEnumerable().Select(x => x.Label + Show(x.Spare)),
            (os, _) => os.Select(o => o.Label + Show(o.Customer?.Spare))),
        // Of a reference that isn't there it is empty, like a collection navigation.
        ["Complex_collection"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Label, o.Customer!.Stops }).AsEnumerable().Select(x => x.Label + Show(x.Stops)),
            (os, _) => os.Select(o => o.Label + Show(o.Customer?.Stops ?? []))),
#endif
        ["Owned"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => o.Customer!.Home).AsEnumerable().Select(Show),
            (os, _) => os.Select(o => Show(o.Customer?.Home))),
        ["Owned_required"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => o.Customer!.Badge).AsEnumerable().Select(b => b?.Code ?? "none"),
            (os, _) => os.Select(o => o.Customer?.Badge.Code ?? "none")),
        ["Owned_required_beside_values"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Label, o.Customer!.Badge, Other = o.Backup!.Badge }).AsEnumerable()
                .Select(x => x.Label + x.Badge?.Code + "/" + x.Other?.Code),
            (os, _) => os.Select(o => o.Label + o.Customer?.Badge.Code + "/" + o.Backup?.Badge.Code)),
        ["Owned_beside_values"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Label, o.Customer!.Name, o.Customer.Home }).AsEnumerable()
                .Select(x => x.Label + x.Name + Show(x.Home)),
            (os, _) => os.Select(o => o.Label + o.Customer?.Name + Show(o.Customer?.Home))),
        ["Owned_of_two_references_of_one_type"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { A = o.Customer!.Home, B = o.Backup!.Home }).AsEnumerable()
                .Select(x => Show(x.A) + Show(x.B)),
            (os, _) => os.Select(o => Show(o.Customer?.Home) + Show(o.Backup?.Home))),
        ["Owned_nested"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => o.Customer!.Home!.Garden).AsEnumerable().Select(Show),
            (os, _) => os.Select(o => Show(o.Customer?.Home?.Garden))),
        ["Owned_nested_beside_its_owner"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Customer!.Home, o.Customer.Home!.Garden }).AsEnumerable()
                .Select(x => Show(x.Home) + Show(x.Garden)),
            (os, _) => os.Select(o => Show(o.Customer?.Home) + Show(o.Customer?.Home?.Garden))),
        ["Owned_of_a_reference_of_a_reference"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Label, o.Customer!.Region!.Park }).AsEnumerable().Select(x => x.Label + Show(x.Park)),
            (os, _) => os.Select(o => o.Label + Show(o.Customer?.Region?.Park))),
        ["Owned_beside_a_complex_value"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Customer!.Home, o.Customer.Place }).AsEnumerable()
                .Select(x => Show(x.Home) + Show(x.Place)),
            (os, _) => os.Select(o => Show(o.Customer?.Home) + Show(o.Customer?.Place))),
        ["Owned_beside_its_entity"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Customer, o.Customer!.Home }).AsEnumerable()
                .Select(x => x.Customer?.Name + Show(x.Customer?.Home) + Show(x.Home)),
            (os, _) => os.Select(o => o.Customer?.Name + Show(o.Customer?.Home) + Show(o.Customer?.Home))),
        ["Owned_of_a_join"] = new(
            db => db.Orders.Join(db.Customers, o => o.CustomerId, c => (int?)c.Id, (o, c) => new { o.Label, c.Home }).OrderBy(x => x.Label)
                .AsEnumerable().Select(x => x.Label + Show(x.Home)),
            (os, cs) => os.Join(cs, o => o.CustomerId, c => (int?)c.Id, (o, c) => o.Label + Show(c.Home)).Order(StringComparer.Ordinal)),
        ["Owned_or_null"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => o.Customer != null ? o.Customer.Home : null).AsEnumerable().Select(Show),
            (os, _) => os.Select(o => Show(o.Customer?.Home))),
        ["Owned_filtered_after_the_Select"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => o.Customer!.Home).Where(h => h!.Street == "Main").AsEnumerable().Select(Show),
            (os, _) => os.Select(o => o.Customer?.Home).Where(h => h?.Street == "Main").Select(Show)),
        ["Owned_last"] = new(
            db => [Show(db.Orders.OrderBy(o => o.Id).Select(o => o.Customer!.Home).Last())],
            (os, _) => [Show(os.Last().Customer?.Home)]),
        ["Owned_paged"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Label, o.Customer!.Home }).Skip(1).Take(3).AsEnumerable().Select(x => x.Label + Show(x.Home)),
            (os, _) => os.Skip(1).Take(3).Select(o => o.Label + Show(o.Customer?.Home))),
        ["Owned_of_the_root"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Depot, o.Customer!.Name, Other = o.Customer.Home }).AsEnumerable()
                .Select(x => Show(x.Depot) + x.Name + Show(x.Other)),
            (os, _) => os.Select(o => Show(o.Depot) + o.Customer?.Name + Show(o.Customer?.Home))),
        ["Owned_of_the_root_alone"] = new(
            db => db.Orders.Where(o => o.Customer!.Name != "bob").OrderBy(o => o.Id).Select(o => o.Depot).AsEnumerable().Select(Show),
            (os, _) => os.Where(o => o.Customer?.Name != "bob").Select(o => Show(o.Depot))),
        ["Owned_nested_of_the_root"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Depot!.Garden, o.Customer!.Name }).AsEnumerable().Select(x => Show(x.Garden) + x.Name),
            (os, _) => os.Select(o => Show(o.Depot?.Garden) + o.Customer?.Name)),
        ["Owned_of_the_root_beside_the_root"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o, o.Depot, o.Offices, o.Customer!.Name }).AsEnumerable()
                .Select(x => x.o.Label + Show(x.o.Depot) + Show(x.o.Offices) + Show(x.Depot) + Show(x.Offices) + x.Name),
            (os, _) => os.Select(o => o.Label + Show(o.Depot) + Show(o.Offices) + Show(o.Depot) + Show(o.Offices) + o.Customer?.Name)),
        // Like a collection navigation, an owned list is empty where there is no object that has one.
        ["Owned_list"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => o.Customer!.Offices).AsEnumerable().Select(Show),
            (os, _) => os.Select(o => Show(o.Customer?.Offices ?? []))),
        ["Owned_list_ToList"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Label, Rooms = o.Customer!.Offices.ToList() }).AsEnumerable().Select(x => x.Label + Show(x.Rooms)),
            (os, _) => os.Select(o => o.Label + Show(o.Customer?.Offices ?? []))),
        ["Owned_list_beside_its_entity"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Customer, o.Customer!.Offices }).AsEnumerable()
                .Select(x => x.Customer?.Name + Show(x.Customer?.Offices) + Show(x.Offices)),
            (os, _) => os.Select(o => o.Customer?.Name + Show(o.Customer?.Offices) + Show(o.Customer?.Offices ?? []))),
        ["Owned_list_of_an_owned_object"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => o.Customer!.Home!.Rooms).AsEnumerable().Select(Show),
            (os, _) => os.Select(o => Show(o.Customer?.Home?.Rooms ?? []))),
        ["Owned_list_of_an_owned_object_beside_it"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Customer!.Home!.Rooms, o.Customer.Home }).AsEnumerable().Select(x => Show(x.Rooms) + Show(x.Home)),
            (os, _) => os.Select(o => Show(o.Customer?.Home?.Rooms ?? []) + Show(o.Customer?.Home))),
        ["Owned_list_of_the_root"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Offices, o.Customer!.Name }).AsEnumerable().Select(x => Show(x.Offices) + x.Name),
            (os, _) => os.Select(o => Show(o.Offices) + o.Customer?.Name)),
        ["Owned_list_of_the_root_alone"] = new(
            db => db.Orders.Where(o => o.Customer!.Name != "bob").OrderBy(o => o.Id).Select(o => o.Offices).AsEnumerable().Select(Show),
            (os, _) => os.Where(o => o.Customer?.Name != "bob").Select(o => Show(o.Offices))),
        ["Owned_list_of_an_owned_object_of_the_root"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Depot!.Rooms, o.Customer!.Name }).AsEnumerable().Select(x => Show(x.Rooms) + x.Name),
            (os, _) => os.Select(o => Show(o.Depot?.Rooms ?? []) + o.Customer?.Name)),
        ["Owned_list_of_every_document"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { A = o.Offices, B = o.Customer!.Offices, C = o.Backup!.Offices }).AsEnumerable()
                .Select(x => Show(x.A) + Show(x.B) + Show(x.C)),
            (os, _) => os.Select(o => Show(o.Offices) + Show(o.Customer?.Offices ?? []) + Show(o.Backup?.Offices ?? []))),
        ["Owned_list_of_a_join"] = new(
            db => db.Orders.Join(db.Customers, o => o.CustomerId, c => (int?)c.Id, (o, c) => new { o.Label, A = o.Offices, B = c.Offices, C = c.Home!.Rooms })
                .OrderBy(x => x.Label).AsEnumerable().Select(x => x.Label + Show(x.A) + Show(x.B) + Show(x.C)),
            (os, cs) => os.Join(cs, o => o.CustomerId, c => (int?)c.Id, (o, c) => o.Label + Show(o.Offices) + Show(c.Offices) + Show(c.Home?.Rooms ?? []))
                .Order(StringComparer.Ordinal)),
        ["Owned_list_paged"] = new(
            db => db.Orders.OrderBy(o => o.Id).Select(o => new { o.Label, o.Customer!.Offices }).Skip(1).Take(4).AsEnumerable().Select(x => x.Label + Show(x.Offices)),
            (os, _) => os.Skip(1).Take(4).Select(o => o.Label + Show(o.Customer?.Offices ?? [])))
    };

    public static TheoryData<string> ShapeNames => new(Shapes.Keys);

    [Theory]
    [MemberData(nameof(ShapeNames))]
    public void Returns_the_rows_of_LINQ_to_objects(string shape)
    {
        var (query, expected) = Shapes[shape];
        var (orders, customers, _) = Data(linked: true);
        var suffix = Seed();

        Assert.Multiple(
            new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native, MongoQueryProvider.DriverLinq }.Select(mode => (Action)(() =>
            {
                using var db = Create(mode, suffix);
                Assert.Equal([mode.ToString(), .. expected(orders, customers)], [mode.ToString(), .. query(db)]);
            })).ToArray());
    }

    [Fact]
    public void Tracks_an_owned_object_only_with_its_owner()
    {
        using var db = Create(MongoQueryProvider.NativeOnly, Seed());

        var rows = db.Orders.AsTracking().OrderBy(o => o.Id).Select(o => new { o.Customer, o.Customer!.Home }).ToList();
        Assert.Equal(["Main", null, null, null, "Side"], rows.Select(r => r.Home?.Street));
        Assert.All(rows, r => Assert.Same(r.Customer?.Home, r.Home));

        var exception = Assert.Throws<InvalidOperationException>(() => db.Orders.AsTracking().Select(o => o.Customer!.Home).ToList());
        Assert.Contains("without a corresponding owner", exception.Message);
    }

    private Db Create(MongoQueryProvider mode, string suffix)
    {
        var options = new DbContextOptionsBuilder<Db>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .ReplaceService<IModelCacheKeyFactory, PerInstanceModelCacheKeyFactory>()
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
        new MongoDbContextOptionsBuilder(options).UseQueryProvider(mode);
        return new Db(options.Options, suffix);
    }

    private string Seed()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (orders, customers, regions) = Data(linked: false);
        using var db = Create(MongoQueryProvider.NativeOnly, suffix);
        db.AddRange(regions);
        db.AddRange(customers);
        db.SaveChanges();
        // Without the change tracker: order 4 refers to a customer that is not there.
        db.ChangeTracker.Clear();
        db.AddRange(orders);
        db.SaveChanges();
        return suffix;
    }

    private sealed class PerInstanceModelCacheKeyFactory : IModelCacheKeyFactory
    {
        private static int __count;

        public object Create(DbContext context, bool designTime)
            => (Interlocked.Increment(ref __count), designTime);
    }
}
