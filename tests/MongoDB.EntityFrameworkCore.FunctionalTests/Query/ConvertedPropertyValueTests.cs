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
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Comparisons of a property that has a value converter with a value built inside the query, and with a value of the type it is stored as.
/// </summary>
[XUnitCollection("QueryTests")]
public class ConvertedPropertyValueTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public struct Key(int value)
    {
        public int Value { get; set; } = value;

        public static explicit operator int(Key key) => key.Value;
        public static bool operator ==(Key left, Key right) => left.Value == right.Value;
        public static bool operator !=(Key left, Key right) => left.Value != right.Value;
        public override bool Equals(object? obj) => obj is Key key && key.Value == Value;
        public override int GetHashCode() => Value;
    }

    // Its value depends on when it is constructed.
    public struct CurrentKey()
    {
        public static int Current;

        public int Value { get; set; } = Current;
        public int Offset { get; set; }

        public override bool Equals(object? obj) => obj is CurrentKey key && key.Value + key.Offset == Value + Offset;
        public override int GetHashCode() => Value + Offset;
    }

    public class Code
    {
        public string Text { get; set; } = "";

        public static implicit operator string(Code code) => code.Text;
        public override bool Equals(object? obj) => obj is Code code && code.Text == Text;
        public override int GetHashCode() => Text.GetHashCode();
    }

    public struct Token
    {
        public Guid Value { get; set; }

        public static explicit operator Guid(Token token) => token.Value;
    }

    public class Tag
    {
        public Key Key { get; set; }
    }

    public class Box
    {
        public Key Key { get; set; }
        public int Size { get; set; }
    }

    public class Item
    {
        public Key Id { get; set; }
        public Code Code { get; set; } = null!;
        public Key? Optional { get; set; }
        public Token Token { get; set; }
        public Key Text { get; set; }
        public CurrentKey Number { get; set; }
        public Box Box { get; set; } = new();
        public int Quantity { get; set; }
        public int? OptionalQuantity { get; set; }
        public decimal Price { get; set; }
        public DateTime When { get; set; }
        public List<Tag> Tags { get; set; } = [];
    }

    private static readonly Guid TokenValue = new("11111111-2222-3333-4444-555555555555");

    public static readonly Dictionary<string, (Func<IQueryable<Item>, IQueryable<Item>> Query, string Ids)> Cases = CreateCases();

    private static Dictionary<string, (Func<IQueryable<Item>, IQueryable<Item>> Query, string Ids)> CreateCases()
    {
        var one = 1;
        int? five = 5;
        int? none = null;
        var a = "a";
        var token = TokenValue;
        var price = 5m;
        var ids = new List<int> { 1, 3 };
        int?[] optionals = [5, null];
        string[] codes = ["a", "$a"];
        var two = 2L;

        return new()
        {
            ["Equals an object initializer"] = (q => q.Where(x => x.Id.Equals(new Key { Value = 1 })), "1"),
            ["== an object initializer"] = (q => q.Where(x => x.Id == new Key { Value = 1 }), "1"),
            ["object initializer on the left"] = (q => q.Where(x => new Key { Value = 1 } == x.Id), "1"),
            ["!= an object initializer"] = (q => q.Where(x => x.Id != new Key { Value = 1 }), "2,3"),
            ["not Equals"] = (q => q.Where(x => !x.Id.Equals(new Key { Value = 1 })), "2,3"),
            ["object.Equals"] = (q => q.Where(x => Equals(x.Id, new Key { Value = 1 })), "1"),
            ["nullable Equals"] = (q => q.Where(x => x.Optional.Equals(new Key { Value = 5 })), "1"),
            ["class object initializer"] = (q => q.Where(x => x.Code.Equals(new Code { Text = "a" })), "1"),
            ["initializer with a captured value"] = (q => q.Where(x => x.Id.Equals(new Key { Value = one })), "1"),
            ["initializer inside Any"] = (q => q.Where(x => x.Tags.Any(t => t.Key == new Key { Value = 7 })), "2"),

            ["initializer inside a complex value"] = (q => q.Where(x => x.Box == new Box { Key = new Key { Value = 2 }, Size = 0 }), "2"),
            ["complex member == an object initializer"] = (q => q.Where(x => x.Box.Key == new Key { Value = 2 }), "2"),
            ["complex member cast"] = (q => q.Where(x => (int)x.Box.Key == 2), "2"),

            ["cast == constant"] = (q => q.Where(x => (int)x.Id == 1), "1"),
            ["cast == captured"] = (q => q.Where(x => (int)x.Id == one), "1"),
            ["constant == cast"] = (q => q.Where(x => 1 == (int)x.Id), "1"),
            ["cast != constant"] = (q => q.Where(x => (int)x.Id != 1), "2,3"),
            ["not cast =="] = (q => q.Where(x => !((int)x.Id == 1)), "2,3"),
            ["cast Equals"] = (q => q.Where(x => ((int)x.Id).Equals(1)), "1"),
            ["implicit cast == constant"] = (q => q.Where(x => x.Code == "a"), "1"),
            ["implicit cast == captured"] = (q => q.Where(x => x.Code == a), "1"),
            ["implicit cast == a dollar string"] = (q => q.Where(x => x.Code == "$a"), "3"),
            ["nullable cast == constant"] = (q => q.Where(x => (int?)x.Optional == 5), "1"),
            ["nullable cast == captured"] = (q => q.Where(x => (int?)x.Optional == five), "1"),
            ["nullable cast == null"] = (q => q.Where(x => (int?)x.Optional == null), "2"),
            ["nullable cast == captured null"] = (q => q.Where(x => (int?)x.Optional == none), "2"),
            ["nullable cast != constant"] = (q => q.Where(x => (int?)x.Optional != 5), "2,3"),
            ["cast to a Guid"] = (q => q.Where(x => (Guid)x.Token == token), "2"),
            ["cast with a BSON representation"] = (q => q.Where(x => (int)x.Text == 20), "2"),
            ["captured cast with a BSON representation"] = (q => q.Where(x => (int)x.Text == one * 20), "2"),
            // Quantity is stored times 100, as a decimal.
            ["framework conversion == constant"] = (q => q.Where(x => x.Quantity == 5m), "1"),
            ["framework conversion == captured"] = (q => q.Where(x => x.Quantity == price), "1"),
            ["constant == framework conversion"] = (q => q.Where(x => 5m == x.Quantity), "1"),
            ["framework conversion != constant"] = (q => q.Where(x => x.Quantity != 5m), "2,3"),
            ["framework conversion == another row's stored value"] = (q => q.Where(x => x.Quantity == 500m), "2"),
            ["nullable framework conversion == constant"] = (q => q.Where(x => x.OptionalQuantity == 5m), "1"),
            ["list Contains cast"] = (q => q.Where(x => ids.Contains((int)x.Id)), "1,3"),
            ["not list Contains cast"] = (q => q.Where(x => !ids.Contains((int)x.Id)), "2"),
            ["constant list Contains cast"] = (q => q.Where(x => new[] { 1, 2 }.Contains((int)x.Id)), "1,2"),
            ["list Contains nullable cast"] = (q => q.Where(x => optionals.Contains((int?)x.Optional)), "1,2"),
            ["list Contains implicit cast"] = (q => q.Where(x => codes.Contains((string)x.Code)), "1,3"),
            ["inline list Contains cast"] = (q => q.Where(x => new[] { 1, x.Box.Size + 2 }.Contains((int)x.Id)), "1,2"),
            ["inline list with a cast Contains"] = (q => q.Where(x => new[] { 7, (int)x.Id }.Contains(2)), "2"),
            ["inline list with a cast Max"] = (q => q.Where(x => new[] { 2, (int)x.Id }.Max() == 2), "1,2"),
            ["list Union Contains cast"] = (q => q.Where(x => ids.Union(new[] { 7 }).Contains((int)x.Id)), "1,3"),
            ["list Any == cast"] = (q => q.Where(x => ids.Any(i => i == (int)x.Id)), "1,3"),
            ["list Contains cast of a complex member"] = (q => q.Where(x => ids.Contains((int)x.Box.Key)), "1,3"),
            ["widened cast == constant"] = (q => q.Where(x => (long)x.Id == 1L), "1"),
            ["widened cast == captured"] = (q => q.Where(x => (long)x.Id == two), "2"),
            ["widened cast != constant"] = (q => q.Where(x => (long)x.Id != 1L), "2,3"),
            ["cast == cast"] = (q => q.Where(x => (int)x.Id == (int)x.Box.Key), "1,2,3"),
            ["cast != cast"] = (q => q.Where(x => (int)x.Id != (int)x.Box.Key), ""),
            ["cast == cast of a nullable"] = (q => q.Where(x => (int?)x.Id == (int?)x.Optional), ""),
            ["cast == a plain property"] = (q => q.Where(x => (int)x.Id == x.Box.Size), ""),
            ["cast in arithmetic"] = (q => q.Where(x => (int)x.Id + 1 == 3), "2"),
            ["property == another with the same converter"] = (q => q.Where(x => x.Id == x.Box.Key), "1,2,3"),
            ["property != another with the same converter"] = (q => q.Where(x => x.Id != x.Box.Key), ""),
            ["property Equals another with the same converter"] = (q => q.Where(x => x.Id.Equals(x.Box.Key)), "1,2,3"),
            ["property == another inside or"] = (q => q.Where(x => x.Id == x.Box.Key && x.Quantity == 7), "3"),
            ["cast inside Any"] = (q => q.Where(x => x.Tags.Any(t => (int)t.Key == 7)), "2"),
        };
    }

    public static TheoryData<string> CaseNames => new(Cases.Keys);

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Compares_with_the_stored_value(string name)
    {
        var (query, expected) = Cases[name];
        var collection = "Items" + Cases.Keys.ToList().IndexOf(name);

        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
        {
            using var context = CreateContext(collection, mode);
            if (mode == MongoQueryProvider.NativeOnly)
            {
                Seed(context);
            }

            Assert.Equal(expected, string.Join(",", query(context.Items.AsNoTracking()).AsEnumerable().Select(x => x.Id.Value).Order()));
        }
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void A_cast_to_the_stored_type_is_projected(MongoQueryProvider mode)
    {
        using var context = CreateContext("CastProjection" + mode, mode);
        Seed(context);
        var items = context.Items.AsNoTracking();

        Assert.Equal([1, 2, 3], items.Select(x => (int)x.Id).ToList().Order());
        Assert.Equal([1, 2, 3], items.Select(x => new { V = (int)x.Id }).ToList().Select(x => x.V).Order());
        Assert.Equal([1L, 2L, 3L], items.Select(x => (long)x.Id).ToList().Order());
        Assert.Equal([null, 5, 6], items.Select(x => (int?)x.Optional).ToList().Order());
        Assert.Equal(["$a", "a", "b"], items.Select(x => (string)x.Code).ToList().Order(StringComparer.Ordinal));
        Assert.Equal([2, 3, 4], items.Select(x => (int)x.Id + 1).ToList().Order());
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void A_cast_to_the_stored_type_is_sorted_and_aggregated(MongoQueryProvider mode)
    {
        using var context = CreateContext("CastSort" + mode, mode);
        Seed(context);
        var items = context.Items.AsNoTracking();

        Assert.Equal([1, 2, 3], Ids(items.OrderBy(x => (int)x.Id)));
        Assert.Equal([3, 2, 1], Ids(items.OrderBy(x => x.Box.Size).ThenByDescending(x => (int)x.Id)));
        Assert.Equal([3, 1, 2], Ids(items.OrderByDescending(x => (int?)x.Optional)));
        Assert.Equal([3, 1, 2], Ids(items.OrderBy(x => (string)x.Code)));
        Assert.Equal([3, 2, 1], items.Select(x => (int)x.Id).OrderByDescending(x => x).ToList());

        Assert.Equal(6, items.Sum(x => (int)x.Id));
        Assert.Equal(3, items.Max(x => (int)x.Id));
        Assert.Equal(5, items.Min(x => (int?)x.Optional));
        Assert.Equal(2, items.Average(x => (int)x.Id));
        Assert.Equal(6, items.Select(x => (int)x.Id).Sum());
        Assert.Equal([6], items.GroupBy(x => x.Box.Size).Select(g => g.Sum(x => (int)x.Id)).ToList());

        static IEnumerable<int> Ids(IQueryable<Item> query)
            => query.AsEnumerable().Select(x => x.Id.Value);
    }

    // Text is stored as a string, which doesn't sort like the number.
    [Fact]
    public void An_ordered_comparison_of_a_cast_is_refused()
    {
        using var context = CreateContext("CastOrder", MongoQueryProvider.NativeOnly);
        var ids = new List<int> { 1, 3 };

        Assert.Throws<NativeTranslationNotSupportedException>(() => context.Items.Where(x => (int)x.Id < 3).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => context.Items.OrderBy(x => (int)x.Text).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => context.Items.Where(x => ids.Any(i => i > (int)x.Id)).ToList());
    }

    // Two properties with different converters don't store equal values alike.
    [Fact]
    public void Properties_that_are_stored_differently_are_not_compared()
    {
        using var context = CreateContext("StoredDifferently", MongoQueryProvider.NativeOnly);

        Assert.Throws<NativeTranslationNotSupportedException>(() => context.Items.Where(x => x.Id == x.Text).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => context.Items.Where(x => x.Quantity == x.Box.Size).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => context.Items.Where(x => (int)x.Id == (int)x.Text).ToList());
    }

    [Fact]
    public void A_list_that_contains_a_cast_uses_the_query_operator()
    {
        var log = new List<string>();
        using var context = CreateContext("CastInMql", MongoQueryProvider.NativeOnly, log.Add);
        Seed(context);
        var ids = new List<int> { 1, 3 };

        Assert.Equal(2, context.Items.Where(x => ids.Contains((int)x.Id)).ToList().Count);

        Assert.Contains(log, l => l.Contains("""{ "$match" : { "_id" : { "$in" : [1, 3] } } }"""));
    }

    [Fact]
    public void A_cast_to_the_stored_type_compares_the_field()
    {
        var log = new List<string>();
        using var context = CreateContext("CastMql", MongoQueryProvider.NativeOnly, log.Add);
        Seed(context);

        Assert.Single(context.Items.Where(x => (int)x.Text == 20).ToList());

        Assert.Contains(log, l => l.Contains("""{ "$match" : { "Text" : { "$eq" : "20" } } }"""));
    }

    // Price is stored as a long, times 100, and When as a DateTimeOffset.
    [Fact]
    public void A_framework_conversion_to_the_stored_type_is_refused()
    {
        using var context = CreateContext("Framework", MongoQueryProvider.NativeOnly);
        var when = new DateTimeOffset(2020, 1, 1, 1, 0, 0, TimeSpan.FromHours(1));

        Assert.Throws<NativeTranslationNotSupportedException>(() => context.Items.Where(x => (long)x.Price == 5L).ToList());
        Assert.Throws<NativeTranslationNotSupportedException>(() => context.Items.Where(x => x.When == when).ToList());
    }

    [Fact]
    public void Compiled_queries_compare_with_the_stored_value()
    {
        var byValue = EF.CompileQuery((ItemContext context, int value) => context.Items.Where(x => (int)x.Text == value).Select(x => x.Quantity));
        var byArray = EF.CompileQuery((ItemContext context, Key[] keys) => context.Items.Where(x => x.Id == keys[0]).Select(x => x.Quantity));
        using var context = CreateContext("Compiled", MongoQueryProvider.NativeOnly);
        Seed(context);

        Assert.Equal([5], byValue(context, 10).ToList());
        Assert.Equal([500], byValue(context, 20).ToList());
        Assert.Equal([5], byArray(context, [new(1)]).ToList());
        Assert.Equal([500], byArray(context, [new(2)]).ToList());
    }

#if !EF8
    [Fact]
    public void ExecuteDelete_deletes_only_the_matching_rows()
    {
        using var context = CreateContext("Delete", MongoQueryProvider.NativeOnly);
        Seed(context);

        Assert.Equal(1, context.Items.Where(x => x.Quantity == 500m).ExecuteDelete());
        Assert.Equal(1, context.Items.Where(x => (int)x.Text == 10).ExecuteDelete());
        Assert.Equal(3, context.Items.AsNoTracking().Single().Id.Value);
    }
#endif

    [Fact]
    public void A_value_built_in_the_query_is_evaluated_for_each_execution()
    {
        using var context = CreateContext("PerExecution", MongoQueryProvider.NativeOnly);
        Seed(context);

        foreach (var number in new[] { 1, 2 })
        {
            CurrentKey.Current = number;
            Assert.Equal(number, context.Items.AsNoTracking().Single(x => x.Number.Equals(new CurrentKey())).Id.Value);
            Assert.Equal(number + 1, context.Items.AsNoTracking().Single(x => x.Number.Equals(new CurrentKey { Offset = 1 })).Id.Value);
        }
    }

    // The driver's LINQ provider can't build a serializer for these.
    [Fact]
    public void An_object_initializer_that_reads_the_row_is_refused()
    {
        using var context = CreateContext("FromRow", MongoQueryProvider.NativeOnly);

        Assert.Throws<NativeTranslationNotSupportedException>(
            () => context.Items.Where(x => x.Text.Equals(new Key { Value = x.Id.Value })).ToList());
    }

    private static void Seed(ItemContext context)
    {
        context.AddRange(
            new Item { Id = new(1), Number = new() { Value = 1 }, Box = new() { Key = new(1) }, Quantity = 5, OptionalQuantity = 5, Code = new() { Text = "a" }, Optional = new(5), Text = new(10) },
            new Item { Id = new(2), Number = new() { Value = 2 }, Box = new() { Key = new(2) }, Quantity = 500, OptionalQuantity = 500, Code = new() { Text = "b" }, Token = new() { Value = TokenValue }, Text = new(20), Tags = [new() { Key = new(7) }] },
            new Item { Id = new(3), Number = new() { Value = 3 }, Box = new() { Key = new(3) }, Quantity = 7, OptionalQuantity = null, Code = new() { Text = "$a" }, Optional = new(6), Text = new(30), Tags = [new() { Key = new(8) }] });
        context.SaveChanges();
    }

    private ItemContext CreateContext(string collection, MongoQueryProvider mode, Action<string>? log = null)
        => new(
            new DbContextOptionsBuilder<ItemContext>()
                .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, o => o.UseQueryProvider(mode))
                .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
                .EnableSensitiveDataLogging()
                .LogTo(log ?? (_ => { }))
                .Options,
            collection);

    private class ItemContext(DbContextOptions options, string collection) : DbContext(options)
    {
        public DbSet<Item> Items => Set<Item>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var keyConverter = new ValueConverter<Key, int>(k => k.Value, v => new Key { Value = v });
            modelBuilder.Entity<Item>(b =>
            {
                b.ToCollection(collection);
                b.Property(x => x.Id).HasConversion(keyConverter);
                b.Property(x => x.Number).HasConversion(new ValueConverter<CurrentKey, int>(k => k.Value + k.Offset, v => new CurrentKey { Value = v }));
                b.Property(x => x.Quantity).HasConversion(new ValueConverter<int, decimal>(v => v * 100m, v => (int)(v / 100m)));
                b.Property(x => x.OptionalQuantity).HasConversion(new ValueConverter<int, decimal>(v => v * 100m, v => (int)(v / 100m)));
                b.Property(x => x.Price).HasConversion(new ValueConverter<decimal, long>(v => (long)(v * 100m), v => v / 100m));
                b.Property(x => x.When).HasConversion(new ValueConverter<DateTime, DateTimeOffset>(v => new DateTimeOffset(v, TimeSpan.Zero), v => v.UtcDateTime));
                b.Property(x => x.Optional).HasConversion(keyConverter);
                b.Property(x => x.Text).HasConversion(keyConverter).HasBsonRepresentation(BsonType.String);
                b.Property(x => x.Code).HasConversion(new ValueConverter<Code, string>(c => c.Text, v => new Code { Text = v }));
                b.Property(x => x.Token).HasConversion(new ValueConverter<Token, Guid>(t => t.Value, v => new Token { Value = v }));
                b.ComplexProperty(x => x.Box).Property(x => x.Key).HasConversion(keyConverter);
                b.OwnsMany(x => x.Tags).Property(t => t.Key).HasConversion(keyConverter);
            });
        }
    }
}
