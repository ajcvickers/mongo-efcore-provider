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
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Query.Expressions;
using Xunit;

namespace MongoDB.EntityFrameworkCore.UnitTests.Query.Expressions;

/// <summary>
/// Unit tests for <see cref="LookupExpression"/>, including the <see cref="LookupPipelineKind"/> discriminator.
/// </summary>
public class LookupExpressionTests
{
    [Fact]
    public void New_lookup_defaults_to_PipelineKind_None()
    {
        var navigation = GetCustomerOrdersNavigation();
        var lookup = new LookupExpression(navigation);

        Assert.Equal(LookupPipelineKind.None, lookup.PipelineKind);
    }

    [Fact]
    public void Lookup_for_navigation_targeting_collection_in_separate_entity_is_marked_DiscriminatorNarrowed()
    {
        // A collection navigation to a TPH-derived type is DiscriminatorNarrowed: the lookup sub-pipeline narrows the
        // collection scope to the derived type's discriminator values.
        var dogsNavigation = GetOwnerDogsNavigation();
        var lookup = new LookupExpression(dogsNavigation);

        Assert.Equal(LookupPipelineKind.DiscriminatorNarrowed, lookup.PipelineKind);
        Assert.True(lookup.HasPipeline);
        var stage = Assert.IsType<LookupDocumentStage>(Assert.Single(lookup.PipelineStages));
        Assert.True(stage.Document.Contains("$match"));
    }

    [Fact]
    public void A_key_with_a_foreign_field_that_is_never_null_needs_no_parent_guard()
        => Assert.Null(LookupParentGuard.Create("_lookup_A", [(true, "X", true), (true, "Y", false)]));

    [Fact]
    public void A_key_that_is_never_null_in_a_document_guards_on_the_foreign_field()
    {
        var guard = LookupParentGuard.Create("_lookup_A", [(true, "X", true), (false, "Y", true)])!;
        var let = new BsonDocument();
        guard.AddLet(let);

        Assert.Empty(let);
        Assert.Equal(BsonDocument.Parse("{ $match: { Y: { $ne: null } } }"), guard.ToMatchStage());
    }

    [Fact]
    public void A_key_that_can_be_null_in_a_document_guards_on_the_document()
    {
        var guard = LookupParentGuard.Create("_lookup_A", [(true, "X", true)])!;
        var let = new BsonDocument();
        guard.AddLet(let);

        Assert.Equal(BsonDocument.Parse("{ parent: { $ifNull: ['$_lookup_A._id', null] } }"), let);
        Assert.Equal(BsonDocument.Parse("{ $match: { $expr: { $ne: ['$$parent', null] } } }"), guard.ToMatchStage());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_navigation_read_through_a_joined_document_is_guarded_only_if_that_can_be_missing(bool mayBeMissing)
    {
        // Dog's foreign key is nullable. The lookup also narrows to the discriminator of Dog.
        var lookup = new LookupExpression(GetOwnerDogsNavigation());
        var guard = BsonDocument.Parse("{ $match: { OwnerId: { $ne: null } } }");
        Assert.Null(lookup.ParentGuard);

        lookup.ReadLocalFieldThrough("_lookup_A", mayBeMissing);

        Assert.Equal("_lookup_A._id", lookup.LocalField);
        Assert.Equal(mayBeMissing, lookup.ParentGuard is not null);
        var pipeline = lookup.ToLookupStageDocument()["$lookup"]["pipeline"].AsBsonArray;
        Assert.Equal(mayBeMissing ? 1 : 0, pipeline.Count(stage => stage == guard));
    }

    [Fact]
    public void A_navigation_with_a_required_foreign_key_is_not_guarded()
    {
        var lookup = new LookupExpression(GetCustomerOrdersNavigation());

        lookup.ReadLocalFieldThrough("_lookup_A", mayBeMissing: true);

        Assert.Null(lookup.ParentGuard);
        Assert.False(lookup.ToLookupStageDocument()["$lookup"].AsBsonDocument.Contains("pipeline"));
    }

    private static Microsoft.EntityFrameworkCore.Metadata.INavigation GetCustomerOrdersNavigation()
    {
        using var db = new SimpleDbContext();
        var customerType = db.Model.FindEntityType(typeof(Customer))!;
        return customerType.GetNavigations().Single(n => n.IsCollection && n.Name == nameof(Customer.Orders));
    }

    private static Microsoft.EntityFrameworkCore.Metadata.INavigation GetOwnerDogsNavigation()
    {
        using var db = new TphDbContext();
        var ownerType = db.Model.FindEntityType(typeof(Owner))!;
        return ownerType.GetNavigations().Single(n => n.IsCollection && n.Name == nameof(Owner.Dogs));
    }


    private class Customer
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public ICollection<Order> Orders { get; set; } = [];
    }

    private class Order
    {
        public ObjectId Id { get; set; }
        public ObjectId CustomerId { get; set; }
        public string Product { get; set; } = "";
    }

    private class Owner
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public List<Dog> Dogs { get; set; } = [];
    }

    private abstract class AnimalBase
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public ObjectId? OwnerId { get; set; }
    }

    private class Dog : AnimalBase
    {
        public string Breed { get; set; } = "";
    }

    private class Cat : AnimalBase
    {
        public string Color { get; set; } = "";
    }

    private class SimpleDbContext : DbContext
    {
        public DbSet<Customer> Customers => Set<Customer>();
        public DbSet<Order> Orders => Set<Order>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder
                .UseMongoDB("mongodb://localhost:27017", "UnitTests")
                .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<Customer>()
                .HasMany(c => c.Orders)
                .WithOne()
                .HasForeignKey(o => o.CustomerId);
        }
    }

    private class TphDbContext : DbContext
    {
        public DbSet<Owner> Owners => Set<Owner>();
        public DbSet<AnimalBase> Animals => Set<AnimalBase>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder
                .UseMongoDB("mongodb://localhost:27017", "UnitTests")
                .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<Owner>(b =>
            {
                b.HasMany(o => o.Dogs).WithOne().HasForeignKey(d => d.OwnerId);
            });

            modelBuilder.Entity<AnimalBase>(b =>
            {
                b.HasDiscriminator<string>("AnimalType")
                    .HasValue<Dog>("Dog")
                    .HasValue<Cat>("Cat");
            });
            modelBuilder.Entity<Dog>();
            modelBuilder.Entity<Cat>();
        }
    }

    private sealed class IgnoreCacheKeyFactory : IModelCacheKeyFactory
    {
        private static int _count;
        public object Create(DbContext context, bool designTime) => Interlocked.Increment(ref _count);
    }
}
