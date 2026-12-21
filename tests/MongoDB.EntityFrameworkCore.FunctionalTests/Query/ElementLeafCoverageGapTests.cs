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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>Coverage gaps found by mutation testing the element-leaf stack (#119, #121, #122): each test kills a surviving mutant.</summary>
public class ElementLeafCoverageGapTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public static readonly TheoryData<MongoQueryProvider> Modes
        = [MongoQueryProvider.NativeOnly, MongoQueryProvider.Native, MongoQueryProvider.DriverLinq];

    // ---- Owned array: stored-value Select on a client-shaped (whole-document) projection ----------------------------------------------------------

    public class Kid
    {
        public int W { get; set; }
    }

    public class Owner
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public List<Kid> Kids { get; set; } = [];
    }

    private static SingleEntityDbContext<Owner> CreateOwners(
        IMongoCollection<Owner> collection, MongoQueryProvider mode, QueryTrackingBehavior tracking)
        => SingleEntityDbContext.Create(
            collection,
            mb => mb.Entity<Owner>().OwnsMany(e => e.Kids, o => o.HasElementName("Kids")),
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                b.UseQueryTrackingBehavior(tracking);
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });

    private static string Describe(Owner owner) => owner.Name + "!";

    public class Wrapper(Owner owner)
    {
        public Owner Owner { get; } = owner;
        public List<int> Ws { get; set; } = [];
    }

    /// <summary>
    /// A projection the native binder leaves to the client (a method over the whole entity, a constructor over it) is shaped from whole documents,
    /// not from <c>$project</c> aliases: the stored-value Select binds the owned array of the owner's own document there
    /// (<c>TryBindOwnedElementStoredSelect</c>, whole-document route).
    /// </summary>
    [Theory]
    [InlineData(MongoQueryProvider.Native, "Method", QueryTrackingBehavior.NoTracking)]
    [InlineData(MongoQueryProvider.Native, "Method", QueryTrackingBehavior.TrackAll)]
    [InlineData(MongoQueryProvider.DriverLinq, "Method", QueryTrackingBehavior.NoTracking)]
    [InlineData(MongoQueryProvider.DriverLinq, "Method", QueryTrackingBehavior.TrackAll)]
    [InlineData(MongoQueryProvider.Native, "Init", QueryTrackingBehavior.TrackAll)]
    [InlineData(MongoQueryProvider.DriverLinq, "Init", QueryTrackingBehavior.TrackAll)]
    public void A_client_shaped_projection_reads_the_stored_values_of_an_owned_Select(
        MongoQueryProvider mode, string form, QueryTrackingBehavior tracking)
    {
        var name = TemporaryDatabaseFixtureBase.CreateCollectionName("gapWholeDoc") + Guid.NewGuid().ToString("N")[..8];
        var collection = database.MongoDatabase.GetCollection<Owner>(name);
        using (var seed = CreateOwners(collection, MongoQueryProvider.DriverLinq, QueryTrackingBehavior.TrackAll))
        {
            seed.Entities.Add(new Owner { Id = 1, Name = "x", Kids = [new Kid { W = 1 }, new Kid { W = 2 }] });
            seed.SaveChanges();
        }

        using var db = CreateOwners(collection, mode, tracking);
        if (tracking == QueryTrackingBehavior.TrackAll)
            db.Entities.Single(e => e.Id == 1).Kids[1].W = 99; // unsaved: a stored-value Select must not see it

        if (form == "Method")
        {
            var row = db.Entities.Select(e => new { Text = Describe(e), Ws = e.Kids.Select(k => k.W).ToList() }).Single();
            Assert.Equal("x!", row.Text);
            Assert.Equal([1, 2], row.Ws);
        }
        else
        {
            var row = db.Entities.Select(e => new Wrapper(e) { Ws = e.Kids.Select(k => k.W).ToList() }).Single();
            Assert.Equal("x", row.Owner.Name);
            Assert.Equal([1, 2], row.Ws);
        }
    }

    // ---- Referenced element leaves as operands ------------------------------------------------------------------------------------------

    private enum AnimalKind
    {
        Cat,
        Dog
    }

    private class Animal
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public int Age { get; set; }
        public AnimalKind Kind { get; set; }
        public List<Method> Methods { get; set; } = null!;
    }

    private class Method
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public int Rank { get; set; }
        public bool Active { get; set; }
        public ObjectId AnimalId { get; set; }
        public Animal Animal { get; set; } = null!;
    }

    private AnimalDbContext CreateAnimals(MongoQueryProvider mode, string name, out ObjectId rex, out ObjectId fido)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var animals = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "A" + suffix;
        var methods = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "M" + suffix;
        rex = ObjectId.GenerateNewId();
        fido = ObjectId.GenerateNewId();
        database.MongoDatabase.GetCollection<Animal>(animals).InsertMany(
        [
            new Animal { Id = rex, Name = "Rex", Age = 3, Kind = AnimalKind.Dog },
            new Animal { Id = fido, Name = "Fido", Age = 5 }
        ]);
        database.MongoDatabase.GetCollection<Method>(methods).InsertMany(
        [
            new Method { Id = ObjectId.GenerateNewId(), Name = "Chip", Rank = 1, Active = true, AnimalId = rex },
            new Method { Id = ObjectId.GenerateNewId(), Name = "Tattoo", Rank = 2, Active = false, AnimalId = rex }
        ]);
        return new AnimalDbContext(database, animals, methods, mode);
    }

    /// <summary>A negated element leaf is an operator the shaper evaluates over what the leaf read (<c>IsClientOperator</c>: Not).</summary>
    [Theory]
    [MemberData(nameof(Modes))]
    public void Not_over_an_element_leaf_is_evaluated_by_the_shaper(MongoQueryProvider mode)
    {
        using var db = CreateAnimals(mode, nameof(Not_over_an_element_leaf_is_evaluated_by_the_shaper), out var rex, out _);

        var first = db.Animals.Where(a => a.Id == rex)
            .Select(a => new { a.Name, Inactive = !a.Methods.OrderBy(m => m.Rank).First().Active }).Single();
        var last = db.Animals.Where(a => a.Id == rex)
            .Select(a => new { a.Name, Inactive = !a.Methods.OrderBy(m => m.Rank).Last().Active }).Single();

        Assert.False(first.Inactive);
        Assert.True(last.Inactive);
    }

    /// <summary>A numeric cast over an element leaf is an operator the shaper evaluates (<c>IsClientOperator</c>: Convert).</summary>
    [Theory]
    [MemberData(nameof(Modes))]
    public void A_numeric_cast_over_an_element_leaf_is_evaluated_by_the_shaper(MongoQueryProvider mode)
    {
        using var db = CreateAnimals(mode, nameof(A_numeric_cast_over_an_element_leaf_is_evaluated_by_the_shaper), out var rex, out _);

        var row = db.Animals.Where(a => a.Id == rex)
            .Select(a => new { Half = (double)a.Methods.OrderBy(m => m.Rank).Last().Rank / 4 }).Single();

        Assert.Equal(0.5, row.Half);
    }

    /// <summary>
    /// <c>Admitted_terminals_as_operands</c> runs only in NativeOnly; the other modes (DriverLinq is the product default) must read the same values.
    /// </summary>
    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Admitted_terminals_as_operands_read_the_same_values_in_the_other_modes(MongoQueryProvider mode)
    {
        using var db = CreateAnimals(mode, nameof(Admitted_terminals_as_operands_read_the_same_values_in_the_other_modes), out var rex, out _);

        var row = db.Animals.Where(a => a.Id == rex)
            .Select(a => new
            {
                Last = a.Methods.OrderBy(m => m.Rank).Last().Rank * 10,
                Single = a.Methods.Where(m => m.Rank == 2).Single().Rank - 1,
                ElementAt = -a.Methods.OrderBy(m => m.Rank).ElementAt(1).Rank,
                Beside = a.Name + ":" + a.Methods.OrderBy(m => m.Rank).First().Name
            })
            .Single();

        Assert.Equal(20, row.Last);
        Assert.Equal(1, row.Single);
        Assert.Equal(-2, row.ElementAt);
        Assert.Equal("Rex:Chip", row.Beside);
    }

    /// <summary>
    /// A short-circuit operator whose other operand reads the row (<c>Any()</c>) over an element leaf works in Native and NativeOnly
    /// (<c>Short_circuit_operators_over_an_element_leaf</c>) but, under the DriverLinq default, fails at compile time because the operand's
    /// <c>_cr&lt;N&gt;</c> alias is not in the driver's output. Nothing pins that outcome; this asserts only that it fails with an
    /// <see cref="InvalidOperationException"/> rather than returning a wrong result. Tracked as #131; if the default ever supports it, flip the assertion.
    /// </summary>
    [Fact]
    public void A_short_circuit_with_a_row_read_operand_over_an_element_leaf_fails_under_DriverLinq()
    {
        using var db = CreateAnimals(
            MongoQueryProvider.DriverLinq, nameof(A_short_circuit_with_a_row_read_operand_over_an_element_leaf_fails_under_DriverLinq), out _, out _);

        Assert.Throws<InvalidOperationException>(
            () => db.Animals
                .Select(a => new { a.Name, B = a.Methods.Any() && a.Methods.OrderBy(m => m.Rank).First().Rank > 0 })
                .ToList());
    }

    /// <summary>Every <c>OrDefault</c> terminal under an operator is refused with the named reason, not just First/LastOrDefault.</summary>
    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly, "SingleOrDefault")]
    [InlineData(MongoQueryProvider.Native, "SingleOrDefault")]
    [InlineData(MongoQueryProvider.DriverLinq, "SingleOrDefault")]
    [InlineData(MongoQueryProvider.NativeOnly, "ElementAtOrDefault")]
    [InlineData(MongoQueryProvider.Native, "ElementAtOrDefault")]
    [InlineData(MongoQueryProvider.DriverLinq, "ElementAtOrDefault")]
    public void Every_OrDefault_terminal_under_an_operator_is_refused(MongoQueryProvider mode, string terminal)
    {
        using var db = CreateAnimals(mode, nameof(Every_OrDefault_terminal_under_an_operator_is_refused) + terminal, out var rex, out _);
        var query = db.Animals.Where(a => a.Id == rex);

        var exception = Assert.Throws<InvalidOperationException>(
            () => terminal == "SingleOrDefault"
                ? query.Select(a => new { R = a.Methods.Where(m => m.Rank == 2).SingleOrDefault()!.Rank + 1 }).Single().R
                : query.Select(a => new { R = a.Methods.OrderBy(m => m.Rank).ElementAtOrDefault(1)!.Rank + 1 }).Single().R);

        Assert.Contains(ElementLeafDeclineReasons.OrDefaultMemberUnderOperator, exception.Message);
    }

    /// <summary>
    /// A condition on the outer entity in the element leaf's correlation that is not a default-stored property compared with a constant or query
    /// parameter is refused with <see cref="ElementLeafDeclineReasons.OuterCondition"/>.
    /// </summary>
    [Theory]
    [MemberData(nameof(Modes))]
    public void An_outer_condition_that_is_not_a_stored_comparison_is_named(MongoQueryProvider mode)
    {
        using var db = CreateAnimals(mode, nameof(An_outer_condition_that_is_not_a_stored_comparison_is_named), out _, out _);

        // The outer property is stored as a string (a converter), so it is not a default-stored property the lookup can gate on.
        var exception = Assert.Throws<InvalidOperationException>(
            () => db.Animals
                .Select(a => db.Methods.Where(m => m.AnimalId == a.Id && a.Kind == AnimalKind.Dog).ToList())
                .ToList());

        Assert.Contains(ElementLeafDeclineReasons.OuterCondition, exception.Message);
    }

    private class AnimalDbContext : DbContext
    {
        private readonly string _animals;
        private readonly string _methods;

        public AnimalDbContext(TemporaryDatabaseFixture database, string animals, string methods, MongoQueryProvider mode)
            : base(
                new DbContextOptionsBuilder<AnimalDbContext>()
                    .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, b => b.UseQueryProvider(mode))
                    .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                    .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
                    .Options)
        {
            _animals = animals;
            _methods = methods;
        }

        public DbSet<Animal> Animals { get; set; } = null!;
        public DbSet<Method> Methods { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Animal>().ToCollection(_animals);
            modelBuilder.Entity<Animal>().Property(a => a.Kind).HasConversion<string>();
            modelBuilder.Entity<Animal>().HasMany(a => a.Methods).WithOne(m => m.Animal).HasForeignKey(m => m.AnimalId);
            modelBuilder.Entity<Method>().ToCollection(_methods);
        }

        private sealed class IgnoreCacheKeyFactory : IModelCacheKeyFactory
        {
            private static int _count;
            public object Create(DbContext context, bool designTime) => Interlocked.Increment(ref _count);
        }
    }
}
