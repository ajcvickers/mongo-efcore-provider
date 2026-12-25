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
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// EF Core reloads an owned entity with a query that filters by its key. The key is not stored in the document, so the query found nothing and
/// EF Core took the entity for deleted: <c>Reload</c> removed it from its owner.
/// </summary>
public class UnstoredOwnedKeyTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    private class Order
    {
        public int Id { get; set; }
        public Place? Origin { get; set; }
        public List<Place> Stops { get; set; } = [];
    }

    private class Place
    {
        public string City { get; set; } = null!;
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Reloading_an_owned_entity_is_refused_and_keeps_it(bool reference, bool async)
    {
        using var db = Seed(nameof(Reloading_an_owned_entity_is_refused_and_keeps_it) + reference + async);
        var order = db.Entities.Single();
        var entry = OwnedEntry(db, order, reference);

        var exception = async
            ? await Assert.ThrowsAsync<InvalidOperationException>(() => entry.ReloadAsync())
            : Assert.Throws<InvalidOperationException>(entry.Reload);

        Assert.Contains("the key property 'OrderId' of the owned type 'Place'", exception.Message);
        Assert.Equal(EntityState.Unchanged, entry.State);
        Assert.Equal("Oslo", order.Origin?.City);
        Assert.Equal(["Rome", "Bern"], order.Stops.Select(s => s.City));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Reading_the_database_values_of_an_owned_entity_is_refused(bool reference, bool async)
    {
        using var db = Seed(nameof(Reading_the_database_values_of_an_owned_entity_is_refused) + reference + async);
        var entry = OwnedEntry(db, db.Entities.Single(), reference);

        var exception = async
            ? await Assert.ThrowsAsync<InvalidOperationException>(() => entry.GetDatabaseValuesAsync())
            : Assert.Throws<InvalidOperationException>(() => entry.GetDatabaseValues());

        Assert.Contains("the key property 'OrderId' of the owned type 'Place'", exception.Message);
    }

    private static EntityEntry OwnedEntry(DbContext db, Order order, bool reference)
        => reference ? db.Entry(order).Reference(o => o.Origin).TargetEntry! : db.Entry(order.Stops[1]);

    private SingleEntityDbContext<Order> Seed(string name)
    {
        var collection = database.NewCollection<Order>(TemporaryDatabaseFixtureBase.CreateCollectionName(name));
        using (var db = Create(collection))
        {
            db.Add(new Order { Id = 1, Origin = new Place { City = "Oslo" }, Stops = [new Place { City = "Rome" }, new Place { City = "Bern" }] });
            db.SaveChanges();
        }

        return Create(collection);
    }

    private static SingleEntityDbContext<Order> Create(TestCollection<Order> collection)
        => SingleEntityDbContext.Create(
            collection,
            mb => mb.Entity<Order>(b =>
            {
                b.OwnsOne(o => o.Origin);
                b.OwnsMany(o => o.Stops);
            }),
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(MongoQueryProvider.Native);
            });
}
