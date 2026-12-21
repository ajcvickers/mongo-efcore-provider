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

#if !EF8

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.Expressions;
using MongoDB.EntityFrameworkCore.Query.Visitors;
using MongoDB.EntityFrameworkCore.Serializers;
using MongoDB.EntityFrameworkCore.Storage;

namespace MongoDB.EntityFrameworkCore.UnitTests.Query.Visitors;

/// <summary>
/// Unit tests for <see cref="MongoBulkPlanBuilder"/>'s plan shape (what crosses to the executor) and key guard. The translation delegates
/// themselves need a live query context and are covered by the ExecuteUpdate/ExecuteDelete functional tests.
/// </summary>
public class MongoBulkPlanBuilderTests
{
    private class Product
    {
        public ObjectId Id { get; set; }
        public decimal Price { get; set; }
    }

    private class Keyless
    {
        public string? Name { get; set; }
    }

    private class BulkDbContext : DbContext
    {
        public DbSet<Product> Products { get; set; } = null!;
        public DbSet<Keyless> Keyless { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Keyless>().HasNoKey();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder
                .UseMongoDB("mongodb://localhost:27017", "UnitTests")
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
    }

    private static MongoBulkPlan Plan(
        BulkDbContext db, bool update, MongoNonQueryExpression.BulkStrategy strategy,
        MongoQueryProvider mode = MongoQueryProvider.Native)
    {
        var entityType = db.Model.FindEntityType(typeof(Product))!;
        var source = new MongoQueryExpression(entityType);
        var nonQuery = update
            ? new MongoNonQueryExpression(
                source,
                [new MongoNonQueryExpression.Setter(
                    entityType.FindProperty(nameof(Product.Price))!, Expression.Constant(5m), isSelfReferencing: false)],
                strategy)
            : new MongoNonQueryExpression(source, strategy);

        return MongoBulkPlanBuilder.Create(entityType, new BsonSerializerFactory(), nonQuery, mode);
    }

    [Theory]
    [InlineData(MongoQueryProvider.Native, false, true, true)]
    [InlineData(MongoQueryProvider.Native, false, false, true)]
    [InlineData(MongoQueryProvider.NativeOnly, false, true, true)]
    [InlineData(MongoQueryProvider.NativeOnly, false, false, true)]
    [InlineData(MongoQueryProvider.Native, true, true, true)]
    [InlineData(MongoQueryProvider.NativeOnly, true, false, true)]
    [InlineData(MongoQueryProvider.DriverLinq, false, true, false)]
    [InlineData(MongoQueryProvider.DriverLinq, false, false, false)]
    [InlineData(MongoQueryProvider.DriverLinq, true, true, false)]
    public void The_plan_is_rendered_natively_except_under_DriverLinq(
        MongoQueryProvider mode, bool twoPhase, bool update, bool native)
    {
        using var db = new BulkDbContext();

        var plan = Plan(
            db, update,
            twoPhase ? MongoNonQueryExpression.BulkStrategy.TwoPhase : MongoNonQueryExpression.BulkStrategy.SingleCommand,
            mode);

        Assert.Equal(native, plan.IsNative);
    }

    [Fact]
    public void A_source_the_translator_declines_falls_back_under_Native_and_is_refused_under_NativeOnly()
    {
        using var db = new BulkDbContext();
        var entityType = db.Model.FindEntityType(typeof(Product))!;

        MongoNonQueryExpression Declined()
        {
            var source = new MongoQueryExpression(entityType);
            source.Select.MarkNotNativelyRepresentable();
            return new MongoNonQueryExpression(source, MongoNonQueryExpression.BulkStrategy.SingleCommand);
        }

        var native = MongoBulkPlanBuilder.Create(entityType, new BsonSerializerFactory(), Declined(), MongoQueryProvider.Native);
        Assert.False(native.IsNative);
        Assert.NotNull(native.BuildFilter);

        var refused = Assert.Throws<InvalidOperationException>(
            () => MongoBulkPlanBuilder.Create(entityType, new BsonSerializerFactory(), Declined(), MongoQueryProvider.NativeOnly));
        // EF11 carries the details as the inner exception rather than in the message.
        var all = refused.Message + " " + refused.InnerException?.Message;
        Assert.Contains("could not be translated", all);
        Assert.Contains("NativeOnly forbids the driver-LINQ fallback", all);
    }

    [Fact]
    public void Single_command_delete_plan_carries_only_a_filter_builder()
    {
        using var db = new BulkDbContext();

        var plan = Plan(db, update: false, MongoNonQueryExpression.BulkStrategy.SingleCommand);

        Assert.Equal(MongoBulkOperationKind.Delete, plan.Kind);
        Assert.Equal(MongoBulkStrategy.SingleCommand, plan.Strategy);
        Assert.Equal(db.Model.FindEntityType(typeof(Product))!.GetCollectionName(), plan.CollectionName);
        Assert.NotNull(plan.BuildFilter);
        Assert.Null(plan.BuildUpdate);
        Assert.Null(plan.BuildTargetIdQuery);
    }

    [Fact]
    public void Two_phase_delete_plan_carries_only_a_target_id_query_builder()
    {
        using var db = new BulkDbContext();

        var plan = Plan(db, update: false, MongoNonQueryExpression.BulkStrategy.TwoPhase);

        Assert.Equal(MongoBulkOperationKind.Delete, plan.Kind);
        Assert.Equal(MongoBulkStrategy.TwoPhase, plan.Strategy);
        Assert.Null(plan.BuildFilter);
        Assert.Null(plan.BuildUpdate);
        Assert.NotNull(plan.BuildTargetIdQuery);
    }

    [Fact]
    public void Single_command_update_plan_carries_filter_and_update_builders()
    {
        using var db = new BulkDbContext();

        var plan = Plan(db, update: true, MongoNonQueryExpression.BulkStrategy.SingleCommand);

        Assert.Equal(MongoBulkOperationKind.Update, plan.Kind);
        Assert.Equal(MongoBulkStrategy.SingleCommand, plan.Strategy);
        Assert.NotNull(plan.BuildFilter);
        Assert.NotNull(plan.BuildUpdate);
        Assert.Null(plan.BuildTargetIdQuery);
    }

    [Fact]
    public void Two_phase_update_plan_carries_update_and_target_id_query_builders()
    {
        using var db = new BulkDbContext();

        var plan = Plan(db, update: true, MongoNonQueryExpression.BulkStrategy.TwoPhase);

        Assert.Equal(MongoBulkOperationKind.Update, plan.Kind);
        Assert.Equal(MongoBulkStrategy.TwoPhase, plan.Strategy);
        Assert.Null(plan.BuildFilter);
        Assert.NotNull(plan.BuildUpdate);
        Assert.NotNull(plan.BuildTargetIdQuery);
    }

    [Fact]
    public void EnsureKeyOrThrow_accepts_an_entity_with_a_primary_key()
    {
        using var db = new BulkDbContext();
        var entityType = db.Model.FindEntityType(typeof(Product))!;

        MongoBulkPlanBuilder.EnsureKeyOrThrow(entityType, new MongoNonQueryExpression(new MongoQueryExpression(entityType)));
    }

    [Fact]
    public void EnsureKeyOrThrow_rejects_a_keyless_entity_naming_the_requirement()
    {
        using var db = new BulkDbContext();
        var entityType = db.Model.FindEntityType(typeof(Keyless))!;

        var ex = Assert.Throws<InvalidOperationException>(
            () => MongoBulkPlanBuilder.EnsureKeyOrThrow(
                entityType, new MongoNonQueryExpression(new MongoQueryExpression(entityType))));

#if EF11
        // EF11 reports the translation failure details as the inner exception.
        Assert.Contains("primary key", ex.InnerException!.Message);
#else
        Assert.Contains("primary key", ex.Message);
#endif
    }

    [Fact]
    public static void MaskLiterals_hides_string_and_numeric_constants_but_keeps_identifiers()
    {
        var masked = MongoBulkPlanBuilder.MaskLiterals(
            "Expression not supported: c.Aggregate([]).Where(o2 => ((o2.Status == \"SECRET \\\"x\\\" 1\") AndAlso (o2.Age > 42)) OrElse (o2.Price == 1.5E+3M)).Foo(7)");

        Assert.DoesNotContain("SECRET", masked);
        Assert.DoesNotContain("42", masked);
        Assert.DoesNotContain("1.5", masked);
        Assert.DoesNotContain("7)", masked);
        Assert.Contains("o2.Status", masked);
        Assert.Contains("Foo(?)", masked);
    }
}

#endif
