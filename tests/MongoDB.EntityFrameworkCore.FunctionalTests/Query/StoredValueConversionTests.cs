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

using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

public class StoredValueConversionTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    public class Item
    {
        public ObjectId Id { get; set; }
        public int Seq { get; set; }
        public int Group { get; set; }
        public int Price { get; set; }
        public long Big { get; set; }
        public double Dbl { get; set; }
        public decimal Dec { get; set; }
        public int? NPrice { get; set; }
    }

    public enum Storage
    {
        Representation,
        Converter
    }

    private SingleEntityDbContext<Item> CreateDb(Storage storage, string name)
    {
        var db = SingleEntityDbContext.Create(
            database.NewCollection<Item>($"{name}_{storage}"),
            mb =>
            {
                var e = mb.Entity<Item>();
                if (storage == Storage.Representation)
                {
                    e.Property(i => i.Price).HasBsonRepresentation(BsonType.String);
                    e.Property(i => i.Big).HasBsonRepresentation(BsonType.String);
                    e.Property(i => i.Dbl).HasBsonRepresentation(BsonType.String);
                    e.Property(i => i.Dec).HasBsonRepresentation(BsonType.String);
                    e.Property(i => i.NPrice).HasBsonRepresentation(BsonType.String);
                }
                else
                {
                    e.Property(i => i.Price).HasConversion<string>();
                    e.Property(i => i.Big).HasConversion<string>();
                    e.Property(i => i.Dbl).HasConversion<string>();
                    e.Property(i => i.Dec).HasConversion<string>();
                    e.Property(i => i.NPrice).HasConversion<string>();
                }
            });
        db.Entities.AddRange(
            new Item { Seq = 1, Group = 1, Price = 9, Big = 9, Dbl = 9, Dec = 9, NPrice = 9 },
            new Item { Seq = 2, Group = 1, Price = 10, Big = 10, Dbl = 10, Dec = 10, NPrice = null },
            new Item { Seq = 3, Group = 2, Price = 100, Big = 100, Dbl = 100, Dec = 100, NPrice = 100 });
        db.SaveChanges();
        return db;
    }

    private IMongoCollection<BsonDocument> RawCollection(Storage storage, string name)
        => database.OpenCollection(TemporaryDatabaseFixtureBase.CreateCollectionName($"{name}_{storage}")).Raw;

    public static TheoryData<Storage> Storages => new() { Storage.Representation, Storage.Converter };

    [Theory, MemberData(nameof(Storages))]
    public void Sum(Storage s)
    {
        var db = CreateDb(s, nameof(Sum));
        Assert.Equal(119, db.Entities.Sum(e => e.Price));
        Assert.Equal(119L, db.Entities.Sum(e => e.Big));
        Assert.Equal(119.0, db.Entities.Sum(e => e.Dbl));
        Assert.Equal(119m, db.Entities.Sum(e => e.Dec));
        Assert.Equal(109, db.Entities.Sum(e => e.NPrice));
    }

    [Theory, MemberData(nameof(Storages))]
    public void Min_Max(Storage s)
    {
        var db = CreateDb(s, nameof(Min_Max));
        Assert.Equal(100, db.Entities.Max(e => e.Price));
        Assert.Equal(9, db.Entities.Min(e => e.Price));
        Assert.Equal(100L, db.Entities.Max(e => e.Big));
        Assert.Equal(9.0, db.Entities.Min(e => e.Dbl));
        Assert.Equal(100m, db.Entities.Max(e => e.Dec));
        Assert.Equal(100, db.Entities.Max(e => e.NPrice));
    }

    [Theory, MemberData(nameof(Storages))]
    public void Average(Storage s)
    {
        var db = CreateDb(s, nameof(Average));
        Assert.Equal(119.0 / 3, db.Entities.Average(e => e.Price), 6);
        Assert.Equal(54.5, db.Entities.Average(e => e.NPrice)!.Value, 6);
    }

    [Theory, MemberData(nameof(Storages))]
    public void Where_relational(Storage s)
    {
        var db = CreateDb(s, nameof(Where_relational));
        Assert.Equal([3], db.Entities.Where(e => e.Price > 50).Select(e => e.Seq).ToList());
        Assert.Equal([3], db.Entities.Where(e => e.Big > 50).Select(e => e.Seq).ToList());
        Assert.Equal([3], db.Entities.Where(e => e.Dbl >= 50).Select(e => e.Seq).ToList());
        Assert.Equal([3], db.Entities.Where(e => e.Dec > 50).Select(e => e.Seq).ToList());
        Assert.Equal([3], db.Entities.Where(e => e.NPrice > 50).Select(e => e.Seq).ToList());
        var limit = 50;
        Assert.Equal([1, 2], db.Entities.Where(e => e.Price < limit).OrderBy(e => e.Seq).Select(e => e.Seq).ToList());
    }

    [Theory, MemberData(nameof(Storages))]
    public void OrderBy(Storage s)
    {
        var db = CreateDb(s, nameof(OrderBy));
        Assert.Equal([1, 2, 3], db.Entities.OrderBy(e => e.Price).Select(e => e.Seq).ToList());
        Assert.Equal([3, 2, 1], db.Entities.OrderByDescending(e => e.Dec).Select(e => e.Seq).ToList());
        Assert.Equal([1, 2, 3], db.Entities.OrderBy(e => e.Group).ThenBy(e => e.Price).Select(e => e.Seq).ToList());
    }

    // A list in the query that is searched for, compared with, or built from the stored numbers.
    [Theory, MemberData(nameof(Storages))]
    public void Lists(Storage s)
    {
        var db = CreateDb(s, nameof(Lists));
        var rows = db.Entities.AsNoTracking().ToList();
        var list = new List<int> { 9, 50, 100 };
        var longs = new List<long> { 9, 50 };
        var failures = new List<string>();

        Check("list Contains", q => q.Where(e => list.Contains(e.Price)));
        Check("list Contains nullable", q => q.Where(e => list.Contains(e.NPrice ?? 0)));
        Check("list Contains computed", q => q.Where(e => list.Contains(e.Price + 40)));
        Check("list Contains widened", q => q.Where(e => longs.Contains(e.Price)));
        Check("list Union Contains", q => q.Where(e => list.Union(new[] { 10 }).Contains(e.Price)));
        Check("list Where Contains", q => q.Where(e => list.Where(i => i > 9).Contains(e.Price)));
        Check("inline Contains", q => q.Where(e => new[] { 1, e.Price }.Contains(9)));
        Check("inline Contains a property", q => q.Where(e => new[] { e.Group * 100, e.Price }.Contains(e.Seq * 5)));
        Check("inline of a plain property", q => q.Where(e => new[] { 10, e.Seq + 97 }.Contains(e.Price)));
        Check("list Any >", q => q.Where(e => list.Any(i => i > e.Price)));
        Check("list Any ==", q => q.Where(e => list.Any(i => i == e.Price)));
        Check("list All", q => q.Where(e => list.All(i => i >= e.Price)));
        Check("list Count", q => q.Where(e => list.Count(i => i > e.Price) == 2));
        Check("inline Max", q => q.Where(e => new[] { 20, e.Price }.Max() == 20));
        Check("inline Sum", q => q.Where(e => new[] { 1, e.Price }.Sum() == 11));

        Assert.True(failures.Count == 0, string.Join("\n", failures));

        void Check(string name, Func<IQueryable<Item>, IQueryable<Item>> query)
        {
            var expected = string.Join(",", query(rows.AsQueryable()).Select(e => e.Seq).Order());
            string actual;
            try
            {
                actual = string.Join(",", query(db.Entities).Select(e => e.Seq).ToList().Order());
            }
            catch (Exception exception)
            {
                actual = $"{exception.GetType().Name}: {exception.Message}";
            }

            if (actual != expected)
                failures.Add($"{name}: expected {expected}, actual {actual}");
        }
    }

    [Theory, MemberData(nameof(Storages))]
    public void Equality_and_projection_still_work(Storage s)
    {
        var db = CreateDb(s, nameof(Equality_and_projection_still_work));
        Assert.Equal([2], db.Entities.Where(e => e.Price == 10).Select(e => e.Seq).ToList());
        var captured = 10m;
        Assert.Equal([2], db.Entities.Where(e => e.Dec == captured).Select(e => e.Seq).ToList());
        Assert.Equal([2], db.Entities.Where(e => e.Dec.Equals(captured)).Select(e => e.Seq).ToList());
        Assert.Equal(2, db.Entities.First(e => e.Dec.Equals(captured)).Seq);
        object boxed = 10m;
        Assert.Equal([2], db.Entities.Where(e => e.Dec.Equals(boxed)).Select(e => e.Seq).ToList());
        boxed = 10;
        Assert.False(10m.Equals(boxed));
        Assert.Empty(db.Entities.Where(e => e.Dec.Equals(boxed)).Select(e => e.Seq).ToList());
        boxed = null!;
        Assert.Empty(db.Entities.Where(e => e.Dec.Equals(boxed)).Select(e => e.Seq).ToList());
        Assert.Equal([2], db.Entities.Where(e => e.Dec == 10m).Select(e => e.Seq).ToList());
        Assert.Equal([2], db.Entities.Where(e => e.Dec.Equals(10m)).Select(e => e.Seq).ToList());
        Assert.Equal(2, db.Entities.First(e => e.Dec.Equals(10m)).Seq);
        Assert.Equal([2], db.Entities.Where(e => e.Big == 10L).Select(e => e.Seq).ToList());
        Assert.Equal([2], db.Entities.Where(e => e.Dbl == 10.0).Select(e => e.Seq).ToList());
        Assert.Equal([1, 3], db.Entities.Where(e => e.Price != 10).OrderBy(e => e.Seq).Select(e => e.Seq).ToList());
        Assert.Equal([2], db.Entities.Where(e => e.NPrice == null).Select(e => e.Seq).ToList());
        Assert.Equal([9, 10, 100], db.Entities.OrderBy(e => e.Seq).Select(e => e.Price).ToList());
        Assert.Equal([9, null, 100], db.Entities.OrderBy(e => e.Seq).Select(e => e.NPrice).ToList());
        Assert.Equal(3, db.Entities.Count());
        Assert.Equal(9, db.Entities.OrderBy(e => e.Seq).First().Price);
    }

    [Theory, MemberData(nameof(Storages))]
    public void Equality_and_range_mixed_in_one_predicate(Storage s)
    {
        var db = CreateDb(s, nameof(Equality_and_range_mixed_in_one_predicate));
        Assert.Equal([3], db.Entities.Where(e => e.Price != 10 && e.Price > 50).Select(e => e.Seq).ToList());
        Assert.Equal([2], db.Entities.Where(e => e.Price == 10 && e.Price < 50).Select(e => e.Seq).ToList());
    }

    [Theory, MemberData(nameof(Storages))]
    public void Decimal_extremes_equality(Storage s)
    {
        var db = CreateDb(s, nameof(Decimal_extremes_equality));
        db.Entities.Add(new Item { Seq = 4, Group = 3, Dec = decimal.MaxValue });
        db.SaveChanges();
        var max = decimal.MaxValue;
        Assert.Equal([4], db.Entities.Where(e => e.Dec == max).Select(e => e.Seq).ToList());
        Assert.Equal([4], db.Entities.Where(e => e.Dec.Equals(max)).Select(e => e.Seq).ToList());
    }

    [Theory, MemberData(nameof(Storages))]
    public void Contains_keeps_working(Storage s)
    {
        var db = CreateDb(s, nameof(Contains_keeps_working));
        var wanted = new[] { 10, 100 };
        Assert.Equal([2, 3], db.Entities.Where(e => wanted.Contains(e.Price)).OrderBy(e => e.Seq).Select(e => e.Seq).ToList());
    }

    [Theory, MemberData(nameof(Storages))]
    public void Join_on_converted_key_keeps_working(Storage s)
    {
        var db = CreateDb(s, nameof(Join_on_converted_key_keeps_working));
        var pairs = db.Entities.Join(db.Entities, a => a.Price, b => b.Price, (a, b) => new { A = a.Seq, B = b.Seq })
            .OrderBy(p => p.A).ToList();
        Assert.Equal([1, 2, 3], pairs.Select(p => p.A));
        Assert.Equal([1, 2, 3], pairs.Select(p => p.B));
    }

    [Theory, MemberData(nameof(Storages))]
    public void Equality_and_aggregate_over_the_same_property(Storage s)
    {
        var db = CreateDb(s, nameof(Equality_and_aggregate_over_the_same_property));
        Assert.Equal(10, db.Entities.Where(e => e.Price == 10).Sum(e => e.Price));
        Assert.Equal(100, db.Entities.Where(e => e.Price != 9).OrderBy(e => e.Price).Select(e => e.Price).Last());
        Assert.Equal(2, db.Entities.Where(e => e.Price > 5 && e.Price != 100).Count());
    }

    [Theory, MemberData(nameof(Storages))]
    public void Key_free_Find_by_value_and_FirstOrDefault(Storage s)
    {
        var db = CreateDb(s, nameof(Key_free_Find_by_value_and_FirstOrDefault));
        Assert.Equal(3, db.Entities.FirstOrDefault(e => e.Price > 50)!.Seq);
        Assert.Equal(1, db.Entities.OrderBy(e => e.Price).First().Seq);
    }

    [Theory, MemberData(nameof(Storages))]
    public void Computed_from_the_number(Storage s)
    {
        var db = CreateDb(s, nameof(Computed_from_the_number));
        Assert.Equal([10, 11, 101], db.Entities.OrderBy(e => e.Seq).Select(e => e.Price + 1).ToList());
        Assert.Equal([2, 3], db.Entities.Where(e => e.Price * 2 > 18).OrderBy(e => e.Seq).Select(e => e.Seq).ToList());
        Assert.Equal([3, 2, 1], db.Entities.OrderBy(e => -e.Dbl).Select(e => e.Seq).ToList());
        Assert.Equal(238m, db.Entities.Sum(e => e.Dec * 2));
        Assert.Equal([1, 2, 3], db.Entities.Where(e => e.Price > e.Seq).OrderBy(e => e.Seq).Select(e => e.Seq).ToList());
        Assert.Equal([1, 2, 3], db.Entities.Where(e => e.Big == e.Price).OrderBy(e => e.Seq).Select(e => e.Seq).ToList());
        Assert.Equal([1, 2, 3], db.Entities.Where(e => (double)e.Price >= 8.5).OrderBy(e => e.Seq).Select(e => e.Seq).ToList());
    }

    // The server sorts null below every number, where C# answers false.
    [Theory, MemberData(nameof(Storages))]
    public void Null_is_neither_less_nor_greater(Storage s)
    {
        var db = CreateDb(s, nameof(Null_is_neither_less_nor_greater));
        Assert.Equal([1], db.Entities.Where(e => e.NPrice < 50).Select(e => e.Seq).ToList());
        Assert.Equal([1, 3], db.Entities.Where(e => e.NPrice <= 100).OrderBy(e => e.Seq).Select(e => e.Seq).ToList());
        Assert.Equal([2, 3], db.Entities.Where(e => !(e.NPrice < 50)).OrderBy(e => e.Seq).Select(e => e.Seq).ToList());
        Assert.Equal([1], db.Entities.Where(e => 50 > e.NPrice).Select(e => e.Seq).ToList());
        int? none = null;
        Assert.Empty(db.Entities.Where(e => e.NPrice > none).Select(e => e.Seq).ToList());
        Assert.Equal([2, 1, 3], db.Entities.OrderBy(e => e.NPrice).Select(e => e.Seq).ToList());
    }

    public class Basket
    {
        public ObjectId Id { get; set; }
        public int Seq { get; set; }
        public List<Line> Lines { get; set; } = [];
    }

    public class Line
    {
        public string Name { get; set; } = "";
        public int Price { get; set; }
        public List<Part> Parts { get; set; } = [];
    }

    public class Part
    {
        public decimal Weight { get; set; }
    }

    [Fact]
    public void Elements_of_owned_collections()
    {
        using var db = SingleEntityDbContext.Create(
            database.NewCollection<Basket>(),
            mb => mb.Entity<Basket>().OwnsMany(b => b.Lines, l =>
            {
                l.Property(x => x.Price).HasConversion<string>();
                l.OwnsMany(x => x.Parts, p => p.Property(x => x.Weight).HasConversion<string>());
            }));
        Basket[] baskets =
        [
            new() { Seq = 1, Lines = [new Line { Name = "a", Price = 9, Parts = [new Part { Weight = 9 }] }, new Line { Name = "b", Price = 100 }] },
            new() { Seq = 2, Lines = [new Line { Name = "a", Price = 10, Parts = [new Part { Weight = 100 }, new Part { Weight = 10 }] }] },
            new() { Seq = 3 }
        ];
        db.Entities.AddRange(baskets);
        db.SaveChanges();

        void Check(Expression<Func<Basket, bool>> predicate)
            => Assert.Equal(
                baskets.Where(predicate.Compile()).Select(b => b.Seq),
                db.Entities.Where(predicate).OrderBy(b => b.Seq).Select(b => b.Seq).ToList());

        Check(b => b.Lines.Any(l => l.Price > 50));
        Check(b => !b.Lines.Any(l => l.Price > 50));
        Check(b => b.Lines.All(l => l.Price < 50));
        Check(b => !b.Lines.All(l => l.Price < 50));
        Check(b => b.Lines.Any(l => l.Name == "a" && l.Price >= 10));
        Check(b => b.Lines.Any(l => l.Price == 10));
        Check(b => b.Lines.Count(l => l.Price > 9) == 1);
        Check(b => b.Lines.Any(l => l.Parts.Any(p => p.Weight > 50)));
        Check(b => b.Lines.Any(l => l.Name == "a" && l.Parts.All(p => p.Weight < 50)));
    }

    [Fact]
    public void After_Distinct()
    {
        var collection = database.NewCollection<Item>();
        collection.Raw.InsertMany(new[] { "9", "10", "100", "10" }.Select(price => new BsonDocument("Price", price)));
        using var db = SingleEntityDbContext.Create(collection, mb => mb.Entity<Item>().Property(e => e.Price).HasConversion<string>());
        var prices = db.Entities.Select(e => e.Price).Distinct();

        Assert.Equal([9, 10, 100], prices.OrderBy(p => p).ToList());
        Assert.Equal([100, 10, 9], prices.OrderByDescending(p => p).ToList());
        Assert.Equal([9, 10], prices.OrderBy(p => p).Take(2).ToList());
        Assert.Equal([10, 100], prices.Where(p => p > 9).OrderBy(p => p).ToList());
        Assert.Equal(119, prices.Sum());
        Assert.Equal(100, prices.Max());
    }

    // As for a number stored as a number: `{ $lt: 50 }` doesn't match a document without the element.
    [Fact]
    public void A_missing_element_is_neither_less_nor_greater()
    {
        var collection = database.NewCollection<Item>();
        collection.Raw.InsertMany(
        [
            new BsonDocument { { "Seq", 1 }, { "Price", "9" } },
            new BsonDocument { { "Seq", 2 } }
        ]);
        using var db = SingleEntityDbContext.Create(collection, mb => mb.Entity<Item>().Property(e => e.Price).HasConversion<string>());

        Assert.Equal([1], db.Entities.Where(e => e.Price < 50).Select(e => e.Seq).ToList());
        Assert.Equal([1], db.Entities.Where(e => 50 >= e.Price).Select(e => e.Seq).ToList());
        Assert.Equal([1], db.Entities.Where(e => e.Price > 5).Select(e => e.Seq).ToList());
    }

    [Fact]
    public void Non_numeric_stored_string_fails_the_query_loudly()
    {
        var collection = database.NewCollection<Item>();
        collection.Seed(
        [
            new Item { Seq = 1, Price = 9 },
        ]);
        var raw = collection.Raw;
        raw.InsertOne(new BsonDocument { { "Seq", 2 }, { "Group", 1 }, { "Price", "abc" } });

        using var db = SingleEntityDbContext.Create(
            collection, mb => mb.Entity<Item>().Property(e => e.Price).HasBsonRepresentation(BsonType.String));

        // Documented behaviour (BREAKING-CHANGES.md): a stored value that is not a number fails range/sort/aggregate
        // queries rather than being silently misordered or ignored. Equality compares the stored form and is unaffected.
        Assert.ThrowsAny<Exception>(() => db.Entities.Where(e => e.Price > 5).ToList());
        Assert.ThrowsAny<Exception>(() => db.Entities.Max(e => e.Price));
        Assert.Equal([2], db.Entities.Where(e => e.Price == 9 || e.Seq == 2).Select(e => e.Seq).OrderBy(x => x).Skip(0).Take(1).ToList());
    }

    [Fact]
    public void Converter_with_string_representation_is_converted()
    {
        var db = SingleEntityDbContext.Create(
            database.NewCollection<Item>(),
            mb => mb.Entity<Item>().Property(e => e.Price).HasConversion<long>().HasBsonRepresentation(BsonType.String));
        db.Entities.AddRange(
            new Item { Seq = 1, Price = 9 }, new Item { Seq = 2, Price = 10 }, new Item { Seq = 3, Price = 100 });
        db.SaveChanges();

        Assert.Equal(100, db.Entities.Max(e => e.Price));
        Assert.Equal(119, db.Entities.Sum(e => e.Price));
        Assert.Equal([3], db.Entities.Where(e => e.Price > 50).Select(e => e.Seq).ToList());
        Assert.Equal([1, 2, 3], db.Entities.OrderBy(e => e.Price).Select(e => e.Seq).ToList());
    }

#if !EF8
    [Theory, MemberData(nameof(Storages))]
    public void ExecuteUpdate_with_computed_value_fails_rather_than_corrupt_the_stored_form(Storage s)
    {
        var db = CreateDb(s, nameof(ExecuteUpdate_with_computed_value_fails_rather_than_corrupt_the_stored_form));
        var raw = RawCollection(s, nameof(ExecuteUpdate_with_computed_value_fails_rather_than_corrupt_the_stored_form));

        // Not translatable (as before EF-337). It must not write a number into a field stored as a string.
        Assert.Throws<InvalidOperationException>(
            () => db.Entities.Where(e => e.Seq == 3).ExecuteUpdate(u => u.SetProperty(e => e.Price, e => e.Price + 1)));

        Assert.Equal(BsonType.String, raw.Find(new BsonDocument("Seq", 3)).First()["Price"].BsonType);
    }

    [Theory, MemberData(nameof(Storages))]
    public void ExecuteUpdate_with_the_value_of_another_property_never_changes_the_stored_form(Storage s)
    {
        var db = CreateDb(s, nameof(ExecuteUpdate_with_the_value_of_another_property_never_changes_the_stored_form));
        var raw = RawCollection(s, nameof(ExecuteUpdate_with_the_value_of_another_property_never_changes_the_stored_form));

        Assert.ThrowsAny<Exception>(
            () => db.Entities.Where(e => e.Seq == 3).ExecuteUpdate(u => u.SetProperty(e => e.Price, e => e.Seq)));

        Assert.Equal("100", raw.Find(new BsonDocument("Seq", 3)).First()["Price"].AsString);
    }

    [Theory, MemberData(nameof(Storages))]
    public void ExecuteUpdate_can_read_the_number(Storage s)
    {
        var db = CreateDb(s, nameof(ExecuteUpdate_can_read_the_number));

        db.Entities.Where(e => e.Seq == 3).ExecuteUpdate(u => u.SetProperty(e => e.Group, e => e.Price + 1));

        Assert.Equal(101, db.Entities.AsNoTracking().Single(e => e.Seq == 3).Group);
    }

    [Theory, MemberData(nameof(Storages))]
    public void ExecuteUpdate_with_constant_value_keeps_the_stored_form(Storage s)
    {
        var db = CreateDb(s, nameof(ExecuteUpdate_with_constant_value_keeps_the_stored_form));
        var raw = RawCollection(s, nameof(ExecuteUpdate_with_constant_value_keeps_the_stored_form));

        db.Entities.Where(e => e.Price > 50).ExecuteUpdate(u => u.SetProperty(e => e.Price, 7));

        Assert.Equal("7", raw.Find(new BsonDocument("Seq", 3)).First()["Price"].AsString);
    }

    [Theory, MemberData(nameof(Storages))]
    public void ExecuteDelete_with_range_filter(Storage s)
    {
        var db = CreateDb(s, nameof(ExecuteDelete_with_range_filter));
        Assert.Equal(1, db.Entities.Where(e => e.Price > 50).ExecuteDelete());
        Assert.Equal(2, db.Entities.Count());
    }
#endif
}
