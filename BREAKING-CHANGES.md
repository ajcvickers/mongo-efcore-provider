# MongoDB EF Core Provider Breaking Changes

Please note that this provider **does not follow traditional semantic versioning** of limiting breaking changes to major version numbers. This is because the major version number is used to align with releases of Entity Framework Core.

In order to evolve the provider as we introduce new features, we will be using the minor version number for breaking and significant changes to our EF Core provider. Please bear this in mind when upgrading to newer versions of the MongoDB EF Core Provider and ensure you read the release notes and this document for the latest in breaking change information.

## Breaking changes since 8.5.0 / 9.2.0 / 10.1.0 / 11.0.0

These changes are not in a released version yet. They apply to every query provider, unless an entry says otherwise.

### A selected value that the server can't compute now has the result it has in C#

#### Old behavior

A final `Select` that computes a value (a conditional over constructed objects, `ToString()` of a `bool` or an enum, arithmetic over a count,
a method of your own) was translated to the server by the driver, which could give a result that differs from .NET: `ToString()` of `true` gave
`"true"`, and a computed value over a required property without a value in the document, such as `(byte)x.Value`, gave `0`.

#### New behavior

Such a selector is evaluated on the client over the whole documents, as in EF Core's other providers: `ToString()` of `true` gives `"True"`, and
a required property without a value throws, as loading the entity does. More data is read from the server than before.

This applies to the default and `NativeOnly` query providers, not to `MongoQueryProvider.DriverLinq`.

#### Why

A query has to answer as it would over objects.

#### Mitigations

To keep the computation on the server, use `UseQueryProvider(MongoQueryProvider.DriverLinq)`.

### An `Include` of a collection no longer ignores filters, ordering, paging and owned types

#### Old behavior

This applies to an `Include` of a collection of entities stored in another MongoDB collection.

**Saving an included entity could erase its stored owned data.** The owned types of an included entity, and of an entity referenced from it by a `ThenInclude`, were not loaded: the owned navigations were `null` or empty. When a tracked entity loaded this way was changed and saved, those empty values overwrote the ones in the database:

```csharp
// Order has OwnsOne(o => o.ShippingAddress) and OwnsMany(o => o.Lines)
var order = db.Customers.Include(c => c.Orders).First().Orders[0];
order.Status = "Shipped";
db.SaveChanges(); // also stored ShippingAddress: null and Lines: []
```

**Filters could be ignored.** A filter on an included collection could not be translated, and normally threw. In the following cases, parts of the query were silently ignored instead:

- The included entity type has an owned type, the `Include` is followed by a `ThenInclude`, or the included type has an auto-included reference. A `Where`, `OrderBy`, `Skip` or `Take` in the `Include` was ignored, and so was a `HasQueryFilter` on the included type.
- On EF Core 8 and 9, a `Where` in the `Include`, or a `HasQueryFilter`, uses a captured variable or a member of the context, for example `HasQueryFilter(o => o.Year == CurrentYear)`. The filter was ignored.
- A `Where` in the `Include`, or a `HasQueryFilter` on the included type, reads a navigation, for example `HasQueryFilter(o => o.Customer.IsActive)`. The filter was ignored.
- `Skip` or `Take` uses a captured variable. The paging was ignored.
- The target of a reference `ThenInclude` has a `HasQueryFilter`. That filter was ignored.

A `ThenInclude` from the included entity's owned type to another collection, a second `ThenInclude` past a referenced entity, and a `ThenInclude` of a many-to-many navigation left the navigation `null` or empty without an error. So did a navigation in one of these places that is configured with `AutoInclude()`.

An `OrderBy` on a property of the included entity's composite key was not applied, so `Skip` and `Take` after it returned arbitrary entities.

#### New behavior

- Included entities, and the entities referenced from them, are loaded with their owned types, so saving them keeps the stored data. As for any other query, a document without a value for a required owned navigation throws.
- `Where`, `HasQueryFilter`, `OrderBy`, and `Skip` and `Take` with a constant are applied. The filters can read a reference navigation of the included entity (`o => o.Customer.IsActive`), and the referenced type's own `HasQueryFilter` is applied to it.
- `null` is treated as it is by EF Core's in-memory provider, also when an optional navigation is missing: `o => o.Customer.Region != "North"` includes an order without a customer, and `o => !o.Customer.IsActive` does not. When the navigation is required, an order without a customer is not included.
- A filter that can't be translated throws `InvalidOperationException` ("could not be translated"), as do `Skip` and `Take` with a captured variable. So does every filter with `UseQueryProvider(MongoQueryProvider.DriverLinq)`, and where `MongoQueryProvider.Native` falls back to it. This includes a filter that would exclude nothing, so a query that returned the right entities can throw now.
- An `OrderBy` on a member of an owned type is applied, and one on a member of a referenced entity throws the same exception. It was ignored, or sorted by the included entity's own property of the same name.
- The forms of `ThenInclude` that were left `null` or empty throw the same exception. A navigation configured with `AutoInclude()` throws in the same places, so an `Include` with no `ThenInclude` can throw too.

#### Why

The previous results were wrong, and could destroy data. They contained entities that the query, or the model's own filter, excluded, and entities with data missing that is in the database.

#### Mitigations

If you selected `MongoQueryProvider.DriverLinq`, use the default provider, which applies the filters. If the query still throws, load the filtered or paged entities with a query of their own; in a tracking query, EF Core connects them to their principals. Do the same for a navigation whose `ThenInclude` now throws. If you do want the result without the filter, remove it from the query, use `IgnoreQueryFilters()` for a `HasQueryFilter`, or `IgnoreAutoIncludes()` for a navigation configured with `AutoInclude()`.

If your application saved entities loaded by such an `Include`, check their documents for owned data that was replaced by `null` or an empty array. It can only be restored from a backup.

### A selected collection of entities is loaded with its owned types

#### Old behavior

Selecting a whole collection of entities stored in another MongoDB collection loaded the entities without their owned types. The owned navigations were `null` or empty, and changing and saving one of the entities overwrote the stored owned data with those empty values:

```csharp
// Order has OwnsOne(o => o.ShippingAddress) and OwnsMany(o => o.Lines)
var customer = db.Customers.Select(c => new { c.Id, Orders = c.Orders.ToList() }).First();
customer.Orders[0].Status = "Shipped";
db.SaveChanges(); // also stored ShippingAddress: null and Lines: []
```

#### New behavior

The entities are loaded with their owned types, so saving them keeps the stored data. So are the entities of a further collection that is configured with `AutoInclude()`. As for any other query, a document without a value for a required owned navigation throws.

#### Why

The previous result was missing data that is in the database, and could destroy it.

#### Mitigations

None are needed to read the data. If your application saved entities loaded this way, check their documents for owned data that was replaced by `null` or an empty array. It can only be restored from a backup.

### Following a reference that is not there no longer returns unrelated entities

#### Old behavior

This applies to a query that goes through an optional reference to a second navigation whose foreign key is optional and on the other side. For an entity without the first reference, the query returned every entity whose foreign key was `null` or missing, and repeated the row for each of them:

```csharp
// Order 2 has no customer. Cards 2 and 3 belong to no customer.
db.Orders.Select(o => new { o.Id, o.Customer.Card }); // order 2 with card 2, and order 2 with card 3
db.Orders.Include(o => o.Customer.Card);              // order 2 twice
```

A filter was tested against those unrelated entities, so `Where(o => o.Customer.Card.Number == "x")` could return order 2 because of a card that is not the customer's, and `== null` could leave it out. An explicit left join on the key of an entity that an earlier left join did not find did the same. A `ThenInclude` of a collection returned the right rows, but read the unrelated entities from the database.

#### New behavior

The row is returned once, and what follows the missing reference is `null`, also in a filter. `Count`, `Skip` and `Take` after the join count each row once.

An explicit join on a property that is `null` in both entities still matches them. It only stops matching when the entity itself is missing.

#### Why

The previous results were wrong.

#### Mitigations

None are needed to read the data. Remove a `Distinct`, or any other workaround, that was only there to drop the repeated rows. If your application updated or deleted entities selected by such a filter, check that they were the right ones.

### A collection selected in a query that joins another entity is no longer empty

#### Old behavior

When a query selected a collection of entities stored in another MongoDB collection, and also joined one other entity, the collection was always empty if its entities have an owned type:

```csharp
db.Orders.Select(o => new { Lines = o.Lines.ToList(), o.Customer }).ToList(); // Lines was empty
```

If the entity itself was selected before its collection (`new { o, Lines = o.Lines.ToList() }`), the query threw `NullReferenceException`.

There were related problems in queries that join another entity:

- A value of a joined entity that is not there could be `0` instead of `null`, although it was cast to a nullable type: `(int?)o.Customer.Rank` beside a selected collection, or `(int?)o.Customer.Rank + 1` beside the order.
- A value could be read from the wrong document. `o.Address.City`, where `Address` is an owned type, was `null` (or `0` for a number) beside a selected reference. `e.Manager.Name`, where the manager is another employee, was the employee's own name beside a selected collection.
- When an `Include` of a reference and its collection was combined with an `Include` of another collection and a reference of its elements (`Include(o => o.Customer).ThenInclude(c => c.Notes).Include(o => o.Lines).ThenInclude(l => l.Product)`), the reference of every element was created from the first reference's document: `Product` had the customer's values.
- An entity reached through two references (`Select(o => o.Customer.Region)`) was always `null` if it has an owned type, or if the query also included a navigation (`Include(o => o.Customer.Region).Select(o => o.Customer)`).

#### New behavior

The collection is loaded, in either order. Values are read from the entity they belong to, and a value of an entity that is not there is `null` if its type in the query is nullable. If the entities of the collection have no owned type, a query that also joins another entity still throws `InvalidOperationException`, as before, and `NativeOnly` refuses both.

A query over two or more references that selects one of their entities and also includes a navigation now throws `InvalidOperationException`, because it cannot be translated.

#### Why

The previous results were missing entities that are in the database, or had values that are not.

#### Mitigations

For a query that now throws, include the navigations without the `Select`, and take the entity from the result: `Include(o => o.Customer.Region).ToList().Select(o => o.Customer)`.

### A query that reads the generated key of an owned entity throws, and so does reloading an owned entity

This applies to `MongoQueryProvider.Native`, the default. `UseQueryProvider(MongoQueryProvider.DriverLinq)` keeps the old behavior.

#### Old behavior

The key of an owned entity can be a value that EF Core generates and that is not stored in the document. This is the default for an owned reference, and for an element of an owned collection when its type has no `Id` property. It is also the case for an `int` key configured as `HasKey("OrderId", "Id")` with the foreign key of the owner. A query that read such a key ran as if the value were missing: a filter such as `Where(o => o.Lines.Any(l => l.Id == 2))` matched nothing, and `SelectMany(o => o.Lines, (o, l) => new { o.Number, l.Id })` returned `0` for every element.

EF Core uses the same key to look up an owned entity, so it took the entity for deleted: `Entry(order.Address).Reload()` detached the address and removed it from its order, and `GetDatabaseValues()` returned `null`.

#### New behavior

The query throws `InvalidOperationException`, because the server can't read the value. `Reload` and `GetDatabaseValues` of an owned entity with such a key throw it too, and the entity is not changed.

#### Why

The previous results were wrong.

#### Mitigations

Filter by a property that is stored in the document, or load the entities and read the key on the client. For the current values of an owned entity, query for its owner with `AsNoTracking()`.

### An array element that does not exist is `null` in a query

This applies to an index, `ElementAt`, `First`, `Last`, `Max`, `Min`, `Average`, `Contains(null)`, element predicates, `Where`, `Skip`, `Take`, sorting, `Reverse`, `Append`, `Prepend`, `Concat`, `Union`, `Intersect`, `Except`, `SequenceEqual` and comparisons of their results with a list, over a property that is an array in the document: a collection of simple values, or an owned collection. The same applies to a list in the query, if the query reads the entity inside it or combines it with an array: `list[x.Rank]`, `list.Count(i => i > x.Rank)`, `new[] { x.A, x.B }.Max()`, `list.Union(x.Nums)`. It applies to `MongoQueryProvider.Native`, the default, which now translates these queries itself. `UseQueryProvider(MongoQueryProvider.DriverLinq)` keeps the old behavior.

#### Old behavior

These queries were run by the driver's LINQ provider. When the array was missing, `null`, empty or too short, the result depended on the MQL that the driver chose, and some results were wrong for complete documents too:

- `x.Addresses[1].City`, where `Addresses` is an owned collection, skipped every address without a `City` in the document, and returned the city of a later address.
- `x.Addresses[1].Zip < 30` and `x.Nums[1] < x.Rank` were true if there was no such element. So was `x.Nums.Max() < 3` for an empty array.
- `list.Count(i => i > x.NullableRank)` counted every item if `NullableRank` was `null`, and `nullableList.Count(i => i < x.Rank)` counted an item that is `null`, because MongoDB orders `null` before numbers.
- `(x.Name + "z").Contains(x.Name + "")` was false if `Name` was `null`.
- `x.NullableNums[1] == null` was true for a missing array, but false for an array that was too short.
- `x.NullableNums.Contains(null)` and `x.NullableNums.Any(n => n == null)` were true for a document without the array.
- `x.Nums[x.Rank]` and `list[x.Rank]` counted from the end of the array if `Rank` was negative.
- `x.Nums.FirstOrDefault() == 0`, `x.Nums.Skip(1).Contains(2)`, `x.Nums.Where(n => n > 1).Count() == 0` and others failed with a `MongoCommandException` if any document did not have the array.
- `x.Nums.Concat(x.Arr).Count()`, `x.Nums.Union(x.Arr).Count()`, `x.Nums.Intersect(x.Arr).Any()`, `x.Nums.Append(9).Count()` and `x.Nums.TakeLast(1).Contains(3)` failed in the same way, also if a captured list in the query was `null`.
- `x.Nums.Skip(1) == null` was true for a missing or `null` array. `x.Nums.SequenceEqual(emptyList)` and `x.Nums.Where(n => n > 1) == emptyList` were false for one.
- Projecting a sequence computed from a missing or `null` array, for example `Select(x => x.Nums.Concat(x.Arr).ToList())` or `Select(x => x.Nums.OrderBy(n => n).ToList())`, returned `null`.
- Projecting an element that does not exist as a non-nullable type, for example `Select(x => x.Nums[1])` or `Select(x => x.Nums.First())`, returned the default value of the type (`0`) if the array was empty or too short, and threw `FormatException` if the document did not have the array. `Max`, `Min` and `Average` threw `FormatException` in both cases.

#### New behavior

A missing or `null` array is an empty array. An element that does not exist, and the `Max`, `Min` or `Average` of an empty array, is `null`, as in EF Core's relational providers:

- `== value` and the relational operators are false, `!= value` is true, `== null` is true, and `!= null` is false. `string.Compare` and `CompareTo` order it before every string, as .NET does with `null`.
- Inside a lambda over a list in the query, `<`, `<=`, `>` and `>=` are false if either side is `null`, as in .NET.
- A `null` in a string concatenation is an empty string, also in the argument of `StartsWith`, `EndsWith` and `Contains`, as in .NET. An argument that is itself `null` matches nothing.
- `FirstOrDefault`, `LastOrDefault` and `ElementAtOrDefault` return the default value of the element type.
- A negative index is not an element of the array.
- A sequence computed from an array is never `null`. If the array is missing or `null`, `x.Nums.Concat(x.Arr)` contains the elements of `x.Arr`, and `x.Nums.OrderBy(n => n)` is empty. A captured list that is `null` is an empty list in these operators, in `Count`, `Any` and `All`, and in an index.
- `x.Nums.SequenceEqual(emptyList)` is true for a missing or `null` array. Comparing the property itself has not changed: `x.Nums == emptyList` is false for one, and `x.Nums == null` is true.
- `Contains(null)` is true only if the array contains a `null`.
- Projecting such a value as a non-nullable type throws `InvalidOperationException` ("Nullable object must have a value."). Cast it to a nullable type, `Select(x => (int?)x.Nums[1])`, to get `null` instead.

#### Why

The old results depended on how the array was stored and on how the query was written, and could contain entities that do not match the filter.

#### Mitigations

To exclude entities whose array is too short from a `!=` or `== null` comparison, also test the length: `x.Nums.Count > 1 && x.Nums[1] != 2`.

### Selecting a non-nullable value of a reference that is not there now throws

#### Old behavior

Selecting a non-nullable value of an entity referenced from another MongoDB collection returned the default value of its type when there is no such entity, because the foreign key is `null` or refers to a document that doesn't exist:

```csharp
db.Orders.Select(o => o.Customer.Rank).ToList(); // 0 for an order without a customer
db.Orders.Select(o => new { o.Id, CustomerId = o.Customer.Id }).ToList(); // also 0
```

So did a value from the right-hand side of a left join, and a value selected by a conditional (`new { Rank = o.IsPaid ? 0 : o.Customer.Rank }`). `Select(o => o.Customer.Rank).Min()` could return `0` for the same reason.

#### New behavior

The query throws `InvalidOperationException` with the message of reading the `Value` of a `null` `Nullable<T>` ("Nullable object must have a value." up to .NET 10), as it does with EF Core's relational providers. `Select(o => o.Customer.Rank).Min()` and `.Max()` skip the entities that are not there, and throw if there are no others.

A value that is `null`, or not used, when the entity is not there is not affected: `(int?)o.Customer.Rank`, `o.Customer.Name`, `o.Customer == null ? -1 : o.Customer.Rank`, a comparison such as `o.Customer.Rank > 3`, or a condition in a `Where`. Neither is an entity that is there, but whose document has no element for the property.

A query that runs through the driver's LINQ provider still returns the default value in most cases. That is every query with `UseQueryProvider(MongoQueryProvider.DriverLinq)`, and with the default provider a query it cannot translate itself, such as one that selects a property with a value converter.

The exception is a value selected beside the entity and an `Include` of the reference, `Include(o => o.Customer).Select(o => new { o, o.Customer.Rank })`, which now throws with every query provider that runs it.

#### Why

The value could not be told from one that is stored in the database.

#### Mitigations

Cast the value to its nullable type, and supply a default if you want one: `(int?)o.Customer.Rank` or `(int?)o.Customer.Rank ?? 0`.

### An `Include` of a derived type's reference no longer drops rows

#### Old behavior

An `Include` of a reference that is declared on a derived type, starting from the base type, returned only the entities that have the referenced entity. The others were missing from the result, without an error. So was selecting the reference, `Select(a => ((Dog)a).Kennel)`.

```csharp
// Dog derives from Animal and has an optional Kennel
var animals = db.Animals.Include(a => ((Dog)a).Kennel).ToList(); // only the dogs that have a kennel
```

This applied to a cast, to `as`, and to the string form, `Include("Kennel")`. `OfType<Dog>().Include(d => d.Kennel)` was not affected.

#### New behavior

All the entities are returned, as on other EF Core providers. The reference is loaded where there is one.

#### Why

An `Include` only loads related data. It must not filter the entities the query returns.

#### Mitigations

If your application relied on the missing rows, add the filter to the query: `Where(a => ((Dog)a).Kennel != null)`.

### A query filter on a derived type is no longer ignored in a chain of references

#### Old behavior

A query that reads two or more references, where one of them is to a derived type and that type's hierarchy has a `HasQueryFilter`, ignored the filter. It returned entities that the filter hides, without an error.

```csharp
// Animal has HasQueryFilter(a => !a.Deleted), and Dog derives from Animal
db.Visits.Include(v => v.Guide.Kennel)                 // Guide is a Dog
db.Visits.Include(v => v.Guide).Include(v => v.Other)
db.Visits.Select(v => v.Guide.Kennel.Name)
```

#### New behavior

These queries throw, with a message that says the join filters its inner side.

#### Why

The filter was silently ignored, so the results contained entities that the model hides. A reference to a type that is not derived already threw or applied the filter.

#### Mitigations

Load the filtered entities with a query of their own, `db.Dogs.Where(d => ids.Contains(d.Id))`. In a tracking query, EF Core connects them to the entities that refer to them.

### A comparison with a value of a reference that is not there gives the result it has in C#

#### Old behavior

This applies to a query that uses a value of a referenced entity inside a larger expression, a sort or an aggregate. It ran through the driver's LINQ provider, which gives different results when the reference, or the value, is missing:

```csharp
// Order 2 has no customer, and no label.
db.Orders.Where(o => o.Customer.Name == o.Label);         // did not return order 2
db.Orders.Where(o => o.Customer.Rank < o.Total);          // returned order 2
db.Orders.Select(o => o.Label + "/" + o.Customer.Name);   // was null when either value is missing
db.Orders.Min(o => (int?)o.Customer.Rank);                // null when any order has no customer
db.Orders.OrderBy(o => o.Customer.Name.Length);           // threw when any order has no customer
```

#### New behavior

When the default query provider translates the query itself, a value of a missing reference is `null` in the whole expression. `null == null` is true, `<` and `>` with `null` are false, `+` treats `null` as an empty string, and `Min`, `Max`, `Sum` and `Average` ignore it.

A query that the default provider leaves to the driver's LINQ provider still gives the previous results, as does every query with `UseQueryProvider(MongoQueryProvider.DriverLinq)`. `UseQueryProvider(MongoQueryProvider.NativeOnly)` refuses such a query, which shows whether yours is one.

#### Why

The previous results differ from the ones that EF Core defines for these queries.

#### Mitigations

`UseQueryProvider(MongoQueryProvider.DriverLinq)` restores the previous results. A condition that is there to work around them, such as `o.Customer != null &&` before `<`, does no harm and can stay.

### An `Include` of a collection compares every property of a composite foreign key

#### Old behavior

An `Include` of a collection whose foreign key has two or more properties compared only the first one. In a no-tracking query, every entity got all the included entities that match on that property:

```csharp
// Item has HasForeignKey(i => new { i.CrateA, i.CrateB }); the crates are (1, 1) and (1, 2)
var crates = db.Crates.Include(c => c.Items).AsNoTracking().ToList(); // both crates had the items of both
```

A tracking query returned the right entities, but read the others too.

#### New behavior

All the properties are compared, so each entity gets its own included entities.

#### Why

The previous results were wrong.

#### Mitigations

None needed. Code that filtered the additional entities out keeps working.

### `Distinct` throws after selecting one of two joined entities

#### Old behavior

`Distinct` after a `Select` that chooses between joined entities with `??` or `?:` compared the joined documents together instead of the chosen entity, so it could return an entity more than once. The same went for a choice inside an object, such as `new { Node = p ?? n }`:

```csharp
var query = (from n in db.Nodes
             join p in db.Nodes on n.ParentId equals p.Id into parents
             from p in parents.DefaultIfEmpty()
             select p ?? n).Distinct(); // a node with two children was returned twice
```

#### New behavior

The query throws `InvalidOperationException` ("could not be translated"), with every query provider.

#### Why

The previous results were wrong.

#### Mitigations

After `AsEnumerable()`, call `Distinct` in a tracking query, or `DistinctBy` with the key in any query.

### The current date and time in a query comes from the server

#### Old behavior

`DateTime.UtcNow`, `DateTime.Now`, `DateTime.Today`, `DateTimeOffset.UtcNow` and `DateTimeOffset.Now` inside a query were read from the clock of the client, once for each execution.

#### New behavior

They are read from the clock of the server (`$$NOW`), in filters, sorts and projections, and in the value lambda of an `ExecuteUpdate`:

```csharp
db.Sessions.Where(s => s.Expires < DateTime.UtcNow);                           // the server's clock
db.Sessions.ExecuteUpdate(u => u.SetProperty(s => s.Seen, s => DateTime.UtcNow)); // the server's clock

var now = DateTime.UtcNow;
db.Sessions.Where(s => s.Expires < now);                                        // the client's clock, as before
```

`Now` and `Today` still use the time zone of the client. As in .NET, adding to them moves the time on the clock, also where daylight saving time begins or ends in between.

In a `Select`, `DateTime.Now` and `DateTime.Today` now have the kind `Local`, as in .NET. They were returned as UTC values.

`ExecuteUpdate` throws if the value lambda uses the current date and time for a property that is stored in another form than a date, for example with `HasConversion` or `HasBsonRepresentation`.

The server doesn't compute every form. These still run through the driver's LINQ provider, and **use the clock of the client**:

* a comparison with a property that is stored in another form than a date
* `ToString()` in a filter or an `ExecuteUpdate`, `TimeOnly.FromDateTime`, `TimeOfDay`, and `DateTimeOffset.UtcNow.DateTime` and `.Date`
* a method of your own in a `Select`, such as `Select(s => Format(DateTime.UtcNow))`
* a `Select` of nothing but the current time followed by `Max` or `Min`, such as `Select(s => DateTime.Today).Max()`
* a ternary between two objects where one holds the current time
* a `GroupBy` with a composite key that holds `Now` or `Today`, when the whole key is projected (`g.Key`)
* the filter of a vector search, where the server doesn't accept its own clock

#### Why

All clients of a database get the same time, whatever their own clocks say. EF Core's relational providers also use the time of the database.

#### Mitigations

To use the time of the client, read the date and time into a variable before the query. Do the same if an `ExecuteUpdate` throws.

## Breaking changes in 8.5.0 / 9.2.0 / 10.1.0

The default `MongoQueryProvider` is now `Native`: the provider's own query translator, which falls back to the driver's LINQ provider for a query it cannot translate. Earlier releases defaulted to `DriverLinq`, the driver's LINQ provider alone, and `UseQueryProvider(MongoQueryProvider.DriverLinq)` selects it again. The entries below apply by default. Each says which query providers it affects; where it says "every query provider", `DriverLinq` is affected too, so selecting it does not restore the previous behavior.

The first entry below is the change of default. Where the native translator answers a query differently from the driver's LINQ provider, the differences are listed in [Differences between the native translator and the driver's LINQ provider](#differences-between-the-native-translator-and-the-drivers-linq-provider) and now apply by default.

### Selecting an owned object by itself now returns the stored object

#### Old behavior

When the model uses an owned type only once, a query that selected the owned object by itself read it from the wrong place in the document. It returned `null` for every row, or threw `InvalidOperationException` if the navigation is required:

```csharp
// Customer has OwnsOne(c => c.Address)
var addresses = db.Customers.AsNoTracking().Select(c => c.Address).ToList(); // all null
```

Selecting an owned collection of an owned object by itself (`c => c.Address.Tags`) threw `InvalidOperationException` ("required but not present") when a document has no `Address`.

#### New behavior

The stored objects are returned, and `null` for a document that has none. The owned collection of an owned object that is not there is empty, as it already was in `new { c.Address.Tags }`. This includes an `Address` that is configured as required.

#### Why

The previous result was wrong.

#### Mitigations

None are needed. Remove any workaround for the `null` values.

### The default query provider is now `Native`

#### Old behavior

`MongoQueryProvider.DriverLinq`, the driver's LINQ provider, translated every query unless `UseQueryProvider` selected another provider.

#### New behavior

`MongoQueryProvider.Native` is the default. The provider's own translator handles every query it supports, and a query it declines runs through the driver's LINQ provider, so the queries that worked before still work. Where the two answer differently the native answer now applies; see [Differences between the native translator and the driver's LINQ provider](#differences-between-the-native-translator-and-the-drivers-linq-provider). The MQL that is sent also changes for many queries, which shows in logs and in anything that records the command text. A context whose options log `QueryProvider` now logs it only when it is not `Native`.

#### Why

One translator is easier to keep correct than two, and the native one avoids client-side evaluation and several driver-LINQ limits.

#### Mitigations

`UseQueryProvider(MongoQueryProvider.DriverLinq)` restores the previous behavior for the whole context. `MongoQueryProvider.NativeOnly` never falls back: a query the native translator cannot translate throws.

### `EnsureCreated` and `EnsureCreatedAsync` now run the `UseSeeding` and `UseAsyncSeeding` delegates (EF9 and later)
### Commands that write to the database throw `NotSupportedException` when an ambient `System.Transactions` transaction exists

#### Old behavior

Inside a `TransactionScope` (or any other ambient `Transaction.Current`) the provider ignored the scope:

- `SaveChanges` and `SaveChangesAsync` wrote in the provider's own implicit MongoDB transaction, or with no transaction (or in the explicit transaction, if one had been started with `Database.BeginTransaction()` before the scope).
- `ExecuteUpdate` and `ExecuteDelete` (and their async versions) that run as a single command wrote outside the scope, in the explicit transaction if one was open.
- `EnsureCreated` and `EnsureCreatedAsync` created the collections, indexes and seed data.
- `EnsureDeleted`, `EnsureDeletedAsync`, `CreateIndex`, `CreateMissingIndexes`, `CreateMissingVectorIndexes`, `CreateMissingSearchIndexes` and their async versions ran outside the scope.

Disposing the scope without calling `Complete()` did not undo any of it. `ExecuteUpdate` and `ExecuteDelete` queries that need two phases (for example with `Take`) already threw `InvalidOperationException` ("An ambient transaction has been detected...") when they had to start their own transaction. With `AutoTransactionBehavior.Never` they threw a different `InvalidOperationException`, and when an explicit transaction was already open they joined it and ran.

#### New behavior

`SaveChanges`, `SaveChangesAsync`, `ExecuteUpdate`, `ExecuteDelete`, `EnsureCreated`, `EnsureDeleted`, `IMongoDatabaseCreator.CreateIndex`, `IMongoDatabaseCreator.CreateMissingIndexes`, `IMongoDatabaseCreator.CreateMissingVectorIndexes`, `IMongoDatabaseCreator.CreateMissingSearchIndexes` and their async versions throw `NotSupportedException` ("The MongoDB EF Core Provider does not support ambient transactions...") when `Transaction.Current` is set, before anything is written or created, whatever the `AutoTransactionBehavior` and even if an explicit transaction is open. The async methods report this through the returned `Task`. `EnsureCreated` throws even when the database already exists and there is nothing to create. This includes the two-phase `ExecuteUpdate` and `ExecuteDelete`, which now throw `NotSupportedException` instead of `InvalidOperationException`.

Not changed:

- `Database.BeginTransaction()` under a scope still throws `InvalidOperationException`.
- A `SaveChanges` with nothing to save does not reach the provider, so it still succeeds under a scope.
- `WaitForVectorIndexes` and `WaitForSearchIndexes` (and their async versions) only poll the server and are not guarded.

#### Why

The MongoDB driver has no `System.Transactions` integration, so the scope can neither commit nor roll back the writes. Code that relied on the scope for atomicity got neither, and no error.

#### Mitigations

Use an explicit transaction (`context.Database.BeginTransaction()`) or the implicit transaction that `SaveChanges` creates, and remove the `TransactionScope`. If a scope has to stay in place for other resources, run the MongoDB calls inside `new TransactionScope(TransactionScopeOption.Suppress)`, accepting that they are not part of the scope. Call `EnsureCreated` outside any scope.

### A `byte[]` row version is now generated and stored as `_version`; a row version of any other unsupported type is rejected

#### Old behavior

A property configured with `IsRowVersion()` or `[Timestamp]` (or, equivalently, as a concurrency token with `ValueGeneratedOnAddOrUpdate()`, which EF cannot tell apart) was accepted whatever its type. The provider generated row versions only for a non-nullable `int`, `uint`, `long` or `ulong` (it increments the value on every write and stores it as `_version`). Any other type, such as the `byte[]` used with SQL Server `rowversion`, was treated as an ordinary property that nothing ever changed, stored under its own element name, so the concurrency check in the update filter always matched and a conflicting `SaveChanges` succeeded without a `DbUpdateConcurrencyException`.

#### New behavior

- A `byte[]` row version is generated by the provider. It holds an 8-byte big-endian unsigned counter, the same counter as a `ulong` row version: an empty or `null` value (a new entity) is stored as 1, and every write stores the previous value plus one. It is stored as binary (subtype 0) in the `_version` element, like the numeric row versions, instead of under the property's own element name. An element name configured for the property (`HasElementName`, `[BsonElement]`, `[Column]`, or `CamelCaseElementNameConvention`, which gives `version`) takes precedence over `_version`, as it already did for the numeric row versions.
- The value is generated by the provider, so do not assign it. A `byte[]` row version that is neither empty nor exactly 8 bytes (for example a `Guid.NewGuid().ToByteArray()` that an application assigned to work around the old behavior) is refused with `InvalidOperationException` when `SaveChanges` runs, and nothing is written. An 8-byte value is read as the counter and incremented. A counter that has reached the maximum (all bytes `0xFF`) throws `OverflowException`; the numeric row versions wrap instead.
- A `ulong` row version converted to `byte[]` in the database (`.IsRowVersion().HasConversion<byte[]>()`) works and stores the same 8 bytes.
- The model validator throws `NotSupportedException` for a row version of any other type (including a nullable `int?`, a `Guid`, an enum), naming the property and the supported types. EF represents a row version as a concurrency token that is generated on add or update, so this also rejects a concurrency token configured with `ValueGeneratedOnAddOrUpdate()` of an unsupported type, including one an application kept up to date itself (for example a `DateTime` or `Guid` that it sets on every update): that configuration worked before, because the provider writes current values and filters on original values. A plain concurrency token (`IsConcurrencyToken()`, `[ConcurrencyCheck]`) of any type, without `ValueGeneratedOnAddOrUpdate()`, is still accepted.

#### Why

A row version that never changed gave a false sense of optimistic-concurrency protection: it never detected a conflict. `byte[]` is the shape relational users expect, and it is only a 64-bit counter, so the provider can generate it. Failing at startup for the types it still cannot generate is safer than losing an update silently.

#### Mitigations

Existing documents are not migrated. A `byte[]` row version that was stored under the property's own element name is no longer read from it: the property now reads `_version`. If the property is non-nullable (nullable reference types enabled), a document without `_version` cannot be materialized ("Document element is missing for required non-nullable property"). If it is nullable, such a document loads with a `null` version and its first update stamps `_version` as 1, leaving the old element in the document. To keep using the old element, map the property to it (`HasElementName("Version")`, `[BsonElement]` or `[Column]`); the stored value must then be `null`, empty or exactly 8 bytes, and the counter continues from it. Or add a `_version` element holding an 8-byte big-endian binary value to the documents. A model that uses `CamelCaseElementNameConvention` already stored a row version under its camel-case name, so it is not affected by the element name change.

For a row version of an unsupported type, use a non-nullable `int`, `uint`, `long`, `ulong` or a `byte[]`. To keep a token that the application maintains itself, remove `IsRowVersion()`, `[Timestamp]` and `ValueGeneratedOnAddOrUpdate()` and use `IsConcurrencyToken()` (or `[ConcurrencyCheck]`), and assign a new value on every update: the update filter compares the token's original value, so a conflict is only detected if every writer changes the value. Remove any code that assigns a `byte[]` row version.

### Disposing a context now rolls back a transaction it started and did not end

#### Old behavior

A context disposed while an explicit transaction it had started with `Database.BeginTransaction()` was still open (not committed, rolled back or disposed) left the transaction open on the server, and its client session undisposed, until the server's transaction lifetime limit (60 seconds by default) aborted it.

#### New behavior

Disposing a non-pooled context disposes its transaction manager, which rolls back the transaction the context started and disposes its session, as with relational providers. A context that only joined a transaction with `UseTransaction` is detached and the transaction is left to its owner. A pooled context is reset, not disposed, when it returns to the pool; its handling of an open transaction is unchanged.

#### Why

An abandoned transaction held server resources, and contexts that had joined it kept writing into a transaction nobody would commit.

#### Mitigations

Commit or roll back the transaction explicitly before disposing the context that started it.

### Range, sort and aggregate queries over a numeric property stored as a string now fail on non-numeric stored values

#### Old behavior

For a `int`, `long`, `double` or `decimal` property (nullable or not) stored as a BSON string — through `HasBsonRepresentation(BsonType.String)` or `HasConversion<string>()` — range comparisons, sorting and aggregates ran against the stored string. `Sum` returned `0`, `Min`/`Max`/`OrderBy` compared lexicographically (`"10"` sorts before `"9"`), and `Where(e => e.Price > 50)` matched the wrong documents. A stored value that was not a number was silently ignored or misordered.

#### New behavior

These operations convert the stored string to the property's CLR type on the server (`$convert`), so results are numerically correct. A stored value that is not a valid number (for example `""`, `"abc"`, `"1,000"` or `" 5 "`) now causes the query to fail with a server error. Null and missing values are unaffected. Equality, inequality, `Equals` and `Contains` still compare the stored form and are unchanged.

#### Why

The previous results were silently wrong. Failing on malformed data is preferred to hiding it.

#### Mitigations

Documents written by EF Core always hold valid numbers and are unaffected. If other tools wrote non-numeric values to the property, clean them up first, or filter them out of the query. Range, sort and aggregate predicates over these properties can no longer use an index on the field.

### `ToUpper`, `ToLower`, `ToUpperInvariant`, `ToLowerInvariant` and `Substring` of a null or missing string now produce `null`

#### Old behavior

When a string property that was `null` (or absent from the document) was passed to `ToUpper()`, `ToLower()`, `ToUpperInvariant()`, `ToLowerInvariant()` or `Substring(...)` anywhere the result is returned as data — a `Select` projection, a grouping key, an aggregate selector, a join result selector — MongoDB's `$toUpper`, `$toLower` and `$substrCP` operators returned an empty string. A null value was indistinguishable from an empty string in the results, and `Distinct()` merged the two.

#### New behavior

These calls now return `null` for a null or missing operand, as other EF Core providers do. Stored documents are unchanged; only query results are affected. A chain such as `s.ToUpper().Substring(0, 2)` is guarded once, on its root.

Calls inside predicate lambdas (`Where`, `Any`, `All`, `Count`, `First`/`Single`/`Last` with a predicate, ...) are not rewritten: the empty string cannot surface as data there, and rewriting would defeat the index-friendly forms the driver renders for comparisons such as `ToUpper() == "X"`.

One consequence is visible through a predicate if you select `MongoQueryProvider.Native`: the native query translator treats a null or missing string as not equal to `""` (as SQL does), so `Where(x => x.S.Substring(0, 0) == "")` no longer keeps rows whose `S` is null or missing, where `MongoQueryProvider.DriverLinq` still does.

#### Why

The old behavior silently turned null data into an empty string.

#### Mitigations

Code that relied on receiving `""` should handle `null`, for example `(x.S ?? "").ToUpper()` or `x.S == null ? "" : x.S.ToUpper()` in the projection, or `?? ""` / `string.IsNullOrEmpty` on the client. In particular, a further operator applied to the result of one of these calls can now receive `null`: for example `Select(x => x.S.ToUpper().Length)` previously returned `0` for a null `S` and now fails with a server error (`$strLenCP requires a string argument`) instead of returning a wrong value. Also check `Distinct`/`GroupBy` counts over these projections.

### A correlated subquery count that is not the navigation's foreign key is no longer answered with the foreign-key count

#### Old behavior

A subquery such as `db.Orders.Where(o => o.CustomerId == c.Code).Count()` (or the one EF Core makes of a `GroupJoin` with `g.Count()`) inside a `Select`, projected over a type that has a single collection navigation to the subquery's entity type, was bound to that navigation **whatever the subquery's predicate compared**. It returned the count of orders joined by the navigation's foreign key (`CustomerId == Id`) instead of the count the query asked for: wrong rows, with no error. A `GroupJoin` keyed on `Name == Tag`, a subquery with an unrelated filter, and a correlation on a non-key outer member were all affected.

#### New behavior

Only a subquery whose predicate is exactly the navigation's foreign-key correlation (either operand order, with EF's null guard on the key) binds to the navigation. Any other shape throws `InvalidOperationException` ("The LINQ expression 'DbSet<...>()' could not be translated") in every query provider.

#### Why

The previous result was wrong, not merely different. Refusing is the safe behavior until such correlations are supported (see `docs/superpowers/specs/2026-10-08-native-referenced-collection-aggregates-design.md`).

#### Mitigations

Query through the navigation (`c.Orders.Count`) when the correlation is the foreign key. For another correlation, use an explicit `Join` and count after it, or evaluate on the client.

### Querying a derived entity type now returns only that type

#### Old behavior

In a table-per-hierarchy mapping, `db.Set<Dog>()` (or a join onto it) did not filter by discriminator, so it read every document in the shared collection. Materialization then failed for documents of a sibling type (`Unable to materialize entity instance of type 'Dog'. No discriminators matched the discriminator value 'Cat'`), or, when the query projected only scalar values, returned the sibling's values as if they were the derived type's.

#### New behavior

`Set<Dog>()` is treated as `Set<Animal>().OfType<Dog>()`: only documents of `Dog` and its subtypes are returned, in every query provider, as a root, a join side or a subquery.

#### Why

Querying a derived type returning only that type is what EF Core means by it, and what `OfType<Dog>()` already did.

The same scoping applies to `ExecuteUpdate` and `ExecuteDelete` on a derived `DbSet` (see the bulk operations entry below). `VectorSearch` cannot be scoped this way, because `$vectorSearch` must be the first stage and cannot filter on the discriminator, so `Set<Dog>().VectorSearch(...)` now throws `InvalidOperationException`; use `Set<Animal>().VectorSearch(...).OfType<Dog>()`.

#### Mitigations

A query that relied on reading sibling documents through the derived set must query the base type (`Set<Animal>()`) instead.

### `EndsWith` with a constant no longer matches a value that ends in a newline

#### Old behavior

`Where(x => x.Text.EndsWith(".pdf"))` matched a document whose `Text` was `"a.pdf\n"`, a value that ends in a newline after the term, as well as `"a.pdf"`. The query was rendered by the driver's LINQ provider as an end-anchored regular expression whose anchor also matches before a final newline.

#### New behavior

The term is matched as an exact suffix, so only values that really end with it match: `"a.pdf\n"` no longer does. Overloads that threw before now work: `EndsWith(term, StringComparison.Ordinal)` and `EndsWith(term, StringComparison.OrdinalIgnoreCase)` previously threw `ExpressionNotSupportedException`, and a term containing a NUL character previously threw `ArgumentException`.

#### Why

A suffix test that also matches a value with extra trailing characters answered a different question from the one the query asked.

#### Mitigations

If stored values can carry a trailing newline and the old match was intended, normalize them, or match the newline explicitly: `x.Text.EndsWith(".pdf") || x.Text.EndsWith(".pdf\n")`.

### A join with a filtered inner side now throws instead of returning unfiltered rows

#### Old behavior

On EF Core 10, a `Join` (or `GroupJoin`/`LeftJoin`) whose inner source had its own `Where` **and** an `Include` silently ignored that `Where`:

```csharp
from c in db.Customers
join o in db.Orders.Where(o => o.OrderID < 10500).Include(o => o.Customer) on c.CustomerID equals o.CustomerID
select new { c, o }
```

returned every order of each matching customer, including those with `OrderID >= 10500`. The same join **without** the `Include` failed with `ExpressionNotSupportedException`.

#### New behavior

The `DriverLinq` query provider (the default in earlier releases) cannot honor a filter on a join's inner source, so it now throws an exception whose message names the unsupported query shape instead of returning unfiltered rows. The same applies to a `Native`-mode query that falls back to driver-LINQ after the native translator declines for a different reason.

With the `Native` (default) or `NativeOnly` query provider the filter is honored: it is applied inside the join's `$lookup`, so only the filtered rows are joined, with or without an `Include`. Left joins keep the outer row with a `null` inner when no inner row passes the filter, and a parameter in the filter is read on each execution.

The same applies when the filtered entity is reached by following two or more reference navigations (for example `r.Mid.Secret.Canary`, or `Include(r => r.Mid).ThenInclude(m => m.Secret)`) and the joined entity has a `HasQueryFilter` (such as a tenant or soft-delete filter). The default provider previously dropped those filters and returned the other tenants' or deleted rows; it now throws, and `Native`/`NativeOnly` apply the filters.

#### Why

The previous result was wrong: the query returned rows that its own `Where` excluded. Throwing is safer than returning them, and the native translator returns what the LINQ query means, which is also what EF Core's in-memory provider returns.

#### Mitigations

If your application depended on the unfiltered result, remove the `Where` from the join's inner source and filter after the join, or apply the filter you actually want explicitly. Queries that already filtered the inner source correctly (for example by filtering after the join) are unaffected. To have the filter honored, select `MongoQueryProvider.Native`.

### A `null` or missing value for a required property of a composite-key entity now throws

#### Old behavior

An entity with a composite primary key whose stored document held `null` (or no element) for a required (non-nullable) property was materialized with the property left at its default.

#### New behavior

Such an entity is read like any other entity, so the read throws `InvalidOperationException` ("Document element is null for required non-nullable property ..."), as it already did for entities with a single-property key.

#### Why

The data contradicts the model, and reading it silently hid that.

#### Mitigations

Make the property nullable, or fix the stored documents.

### Complex properties are now stored, read and queried (EF-168)

#### Old behavior

Measured against the published packages 8.4.4 (EF Core 8.0.30), 9.1.4 (EF Core 9.0.19) and 10.0.4 (EF Core 10.0.11) on
MongoDB 8, with a model `C { Id, Name, Home: Addr { City } }` and `ComplexProperty(c => c.Home)`, identically on all three:

- `SaveChanges` silently did not write the complex property: the stored document was `{ _id, Name }` (`{ _id, name }` with
  `CamelCaseElementNameConvention`).
- Reading the entity back (`Find`, `ToList`) threw `InvalidOperationException: Document element is missing for required
  non-nullable property 'City'`. When **every** member of the complex type was nullable (for example
  `Addr { string? Street }`), reading the same kind of document did not throw: it returned a non-null `Home` with `null`
  members (measured on 10.0.4). In both cases `SaveChanges` silently dropped the value.
- Querying a complex member (`Where(c => c.Home.City == "Oslo")`) threw the driver's `ExpressionNotSupportedException`.
- The model built without validation errors for a complex property whose element name duplicated a scalar's, started with
  `$`, or contained `.`, and for an element name collision introduced by camel-casing (`Home` and a property `home`).
- `[Column("h")]` and `[BsonElement("h")]` on a complex property set no element name (measured on 10.0.4: the attributes
  were ignored and the element name stayed the CLR name); they are now honored (see Mitigations).

#### New behavior

- A complex property is stored as an embedded subdocument under its element name (`Home`, or `home` with
  `CamelCaseElementNameConvention`; `[BsonElement]`, `[Column]` and the `Mongo:ElementName` annotation are honored), a complex
  collection (EF10) as an array of subdocuments. Complex values are materialized, tracked and queryable. See
  [docs/complex-types.md](docs/complex-types.md).
- The model validator rejects duplicate, `$`-prefixed and `.`-containing element names on complex properties and on the
  members of complex types, including a duplicate produced by camel-casing.
- The model validator rejects encryption annotations (Queryable Encryption or client-side field level encryption) on a
  complex property or on any member of a complex type. They were previously ignored, so the value was written as plaintext
  (this could only be configured through the metadata API: the `IsEncrypted*` builder methods do not apply to complex types).
- The model validator rejects a concurrency token or row version on a member of a complex type. It was previously accepted
  and ignored, so a conflicting `SaveChanges` succeeded and overwrote the other change. A token on the entity itself guards
  the whole document, including its complex properties.
- New model-validation exceptions for complex types, each previously accepted and silently ignored or failing later:
  the BSON attributes the provider does not support (`[BsonDefaultValue]`, `[BsonIgnoreIfNull]`, `[BsonIgnoreIfDefault]`,
  `[BsonSerializer]`, `[BsonExtraElements]`, `[BsonGuidRepresentation]`, `[BsonTimeSpanOptions]`, `[BsonDictionaryOptions]`
  on a member; `[BsonDiscriminator]`, `[BsonKnownTypes]`, `[BsonNoId]`, `[BsonSerializer]`, `[BsonMemberMapAttributeUsage]`
  on the class; `[BsonConstructor]`, `[BsonFactoryMethod]`) throw `NotSupportedException` as they already did for owned
  types; an empty or whitespace element name on a complex property; a `ReadOnlyCollection<T>` or other complex collection type without a
  public parameterless constructor (EF10; EF Core could not read or save it); and `[Column(TypeName = ...)]` on a complex property raises the
  `ColumnAttributeWithTypeUsed` error, as on a property.

Additive, not breaking: `ExecuteUpdate`/`ExecuteDelete` over complex properties (EF9+), native translation of complex-type
queries, a public `ProcessComplexPropertyAdded` method (with `IComplexPropertyAddedConvention`) on
`CamelCaseElementNameConvention`, and overrides of EF's `ProcessComplexPropertyAdded` on `BsonElementAttributeConvention`
and `ColumnAttributeConvention`.

#### Why

Complex types are EF Core's mapping for value objects; the provider previously accepted them in the model but neither wrote
nor read them, so any model using them lost data on save.

#### Mitigations

- Documents written by an earlier version lack the complex property's element. Reading such a document now throws
  `Document element 'Home' is missing for required complex property 'C.Home'`. For a complex type with a required
  non-nullable member this is not new (it threw before, naming the member). For a complex type whose members are **all
  nullable** it is new: such a document read fine before (a non-null instance with `null` members) and now throws on every
  document that lacks the element. Mitigations:
  - EF10: make the complex property optional (a nullable CLR property, or `IsRequired(false)`) if that suits the model; a
    missing element then reads `null`.
  - EF8/EF9 (EF rejects optional complex properties there), or to keep it required: backfill the element before reading,
    using its stored element name, for example
    `db.cs.updateMany({ Home: { $exists: false } }, { $set: { Home: {} } })`; the nullable members of `{}` then read `null`
    (a required member would still throw). Or keep the previous behaviour by ignoring the property
    (`Ignore(c => c.Home)`) until the data is migrated.
- If a complex property has `[Column]`/`[BsonElement]`, the element it is read from is now the attribute's name: backfill
  using its stored element name (the attribute's, for example `db.cs.updateMany({ h: { $exists: false } }, { $set: { h: {} } })`),
  and move any data you stored yourself under the CLR name to it, or remove the attribute to keep the CLR name.
- Remove unsupported BSON attributes from complex types (they had no effect), give complex properties non-empty element
  names, and declare complex collections as `List<T>` or `IList<T>`.
- If you worked around the earlier behavior with `Ignore(c => c.Home)` nothing changes. If you kept a parallel property
  (for example a shadow property or a separately mapped owned type) under the same element name, the model validator now
  reports the collision; give one of them a different element name.
- Remove encryption annotations from complex types, or map the value as a property of an entity type or owned entity type
  to encrypt it. Move a concurrency token from a complex type to the entity.

For transparency (not breaking changes under this project's rules, since results on released query paths are unchanged or
corrected, and which internal path a query takes is not contract): to support complex types the native query translator
also (a) translates a bare projection of a dotted owned field natively; (b) reads a projected `Distinct` over a missing
required `string` as `null`, as the driver-LINQ path in released versions did; (c) reads a derived outer root's own members
in a join correctly; (d) resolves join and sort keys through owned hops structurally instead of by the member's simple name;
(e) applies the existing relational null guard to date-add, conditional and coalesce operands that may be null, so
`<`/`<=` no longer match rows whose operand is null; (f) reads an owned-hop `EF.Property` projection
(`new { C = EF.Property<string>(b.Home, "City") }`) correctly instead of as `null`; (g) declines `OfType<T>()` followed
by `SelectMany` projecting a derived outer member (falling back) instead of throwing `ArgumentException` in every mode;
(h) reads the members of a same-CLR-type joined row (self-join inner side, same-type reference navigation) projected
beside the whole outer entity off the joined document, not the outer one; (i) on EF8/EF9 declines (falling back) a compiled
query comparing a row member with a member of an entity argument, which the native path answered with every row;
(j) stores a `$`-prefixed constant set on a root scalar by a pipeline-form `ExecuteUpdate` literally; and (k) refuses a
relational comparison, ordering or aggregate over a converted root scalar read through a downcast
(`((Cat)a).Lives > 5`) with the EF-337 error instead of returning no rows. Bulk-operation failure messages now print `?` for
literals in the captured query. (a), (f), (g) and (k) correct the unreleased native path; (i) fixes an unreleased regression
(8.4.4, 9.1.4 and 10.0.4 answer correctly). Measured against 8.4.4, 9.1.4 and 10.0.4 on MongoDB 8, these change released
answers:
- (c): on 10.0.4 `People.OfType<Employee>().Where(e => e.ReferrerId != null).Select(e => new { e, e.Name,
  R = e.Referrer!.Name })` answered `Dev|Boss|Boss` (`e.Name` read off the joined referrer); it now answers `Dev|Dev|Boss`
  in the default and `DriverLinq` modes (`NativeOnly` declines the shape), also with the referrer typed as the hierarchy's
  base type (10.0.4 answered `Dev/Boss/Dev` there). 8.4.4 and 9.1.4 cannot translate that query (it throws).
- (d): only on 10.0.4, the method-syntax `LeftJoin` returning entities on a key read through an owned navigation
  (`People.LeftJoin(Cities, p => p.Home.CityId, ..., (p, ci) => new { p, ci })`) joined by the root's same-named property
  (`p1:TWENTY, p2:TEN`); it now joins by the owned field (`p1:TEN, p2:TWENTY`). 8.4.4 and 9.1.4 throw on that query; the
  query-syntax projected form was already correct. The filtered-`Include` sort through an owned navigation does not change:
  whenever the included entity has an owned navigation, every version (released and this one) drops the `Include`'s
  `$sort` and `Take` (a pre-existing bug, unfixed).
- (e): released versions returned rows whose nullable date-add AMOUNT was null for `x.D.AddDays(x.A!.Value) < c`
  (`$dateAdd`; 8.4.4, 9.1.4 and 10.0.4 answer `1,2`); the default and `NativeOnly` modes now answer `2`. The `??` and `?:`
  operand guards changed only unreleased code.
- (h): every released version read the outer row: `People.Join(People, p => p.ReferrerId, e => (ObjectId?)e.Id,
  (p, e) => new { p, e }).Select(x => new { x.p, x.e.Name })` answered the outer `Name` (`n2|n2`, now `n2|n1`) and an inner
  owned leaf `x.e.Main.Text` `null` (now `t1`); `Select(p => new { p, R = p.Referrer!.Name })` answered `n2|n2` on 10.0.4
  (now `n2|n1`; 8.4.4 and 9.1.4 throw).
- (j): on 10.0.4 such a constant was evaluated as a field path or variable (`"$Secret"` copied another field, `"$$ROOT"`
  stored the document).

(b) restores the released driver-LINQ answer; (e) follows EF's null semantics and the native path's existing guard policy
(`MongoQueryProvider.DriverLinq` still returns those null-operand rows, as it already did for the shapes the guard covered
before).

### A missing or `null` embedded array now materializes as an empty collection, not `null`

#### Old behavior

When a stored document had no field at all for an embedded (owned) collection, or had that field explicitly set to BSON `null`, the provider created no collection for the navigation. What you observed then depended on your own class: a navigation declared as a plain `public List<Post> Posts { get; set; }` read back as `null`, while one declared `public List<Post> Posts { get; set; } = []` read back as an empty collection, because the field initializer had already supplied one.

Projecting the collection directly made the `null` unambiguous and usable, since no field initializer was involved: `Select(b => b.Posts)` returned `null` for those documents, so `posts is null` was a reliable test for "the stored array was absent or `null`", as distinct from "the stored array was present but empty".

#### New behavior

A missing or explicitly-`null` embedded array now materializes as an **empty** collection on every read path — whole-entity queries, `Include`, and projections alike — regardless of how the navigation property is declared. The collection is created through the navigation's own collection accessor, so a `HashSet<T>` or custom collection navigation gets its declared type.

The distinction between "the stored array was absent or `null`" and "the stored array was present but empty" is therefore no longer observable through a materialized collection navigation.

Nullable primitive collection *properties* (for example `List<string>? Tags`) are unaffected and still read back as `null`, because they map through a property serializer with its own nullability semantics rather than as a collection navigation.

**This can change stored documents, through a read-modify-write cycle.** The write path itself is unchanged: assigning `null` to a collection navigation and saving still persists `null`. But if you load an entity, change anything about it, and call `SaveChanges`, what gets written back for the collection navigation is now the empty collection that materialization produced, where it used to be the `null` that materialization produced. Measured, for a tracked load of one document, an edit to an unrelated scalar property, and `SaveChanges` — identical in both query providers:

| Stored `Posts` before the cycle | Written back, previous versions | Written back, this version |
|---|---|---|
| field absent | `"Posts": null` | `"Posts": []` |
| `"Posts": null` | `"Posts": null` | `"Posts": []` |
| `"Posts": []` | `"Posts": []` | `"Posts": []` |

So loading, mutating and saving entities whose embedded arrays are ragged will normalize those arrays **in the database**. Note this is not new *document-rewriting* behavior — the previous versions already replaced an absent field with `"Posts": null` on the same cycle; what changed is the value written. It follows from the read change described above, and nothing about how a collection is serialized changed.

#### Why

Empty-not-null is Entity Framework Core's contract for a collection navigation, independent of the CLR type's nullability or its field initializer. The previous behavior made the materialized result depend on the application's field initializer, which meant two models over the same documents disagreed, and different read paths over the same document could disagree with each other. It also made a projected count of such a collection throw `ArgumentNullException` instead of returning `0`.

#### Mitigations

If you need to tell an absent or `null` stored array apart from a present-but-empty one, ask the database rather than the materialized collection. A LINQ predicate cannot express it (`!b.Posts.Any()` is true for all three states), so query the documents through the driver, where the stored shape is visible:

```c#
var collection = client.GetDatabase("mydb").GetCollection<BsonDocument>("Blogs");
var absentOrNull = collection.Find(
        Builders<BsonDocument>.Filter.Or(
            Builders<BsonDocument>.Filter.Exists("Posts", false),
            Builders<BsonDocument>.Filter.Eq("Posts", BsonNull.Value)))
    .ToList();
```

Use the same `IMongoClient` your `DbContext` is configured with, or a new `MongoClient` against the same connection string. If you were relying on `Select(b => b.Posts)` returning `null`, replace that test with the above.

Do that check **before** the documents pass through a read-modify-write cycle, because that cycle normalizes them (see *New behavior*). If you need the ragged stored shape preserved, avoid round-tripping those entities through the change tracker: update only the fields you actually want to change, either with `ExecuteUpdate` (whose setter API differs between EF Core versions — see the EF Core docs for the form your version takes) or with a driver update, which leaves the array field untouched:

```c#
collection.UpdateOne(
    Builders<BsonDocument>.Filter.Eq("_id", id),
    Builders<BsonDocument>.Update.Set("Title", "New title"));
```

Otherwise, treat the normalization as a one-time migration of the documents you save, and take whatever record of the distinction you need — a backup, or an audit query using the `Find` above — before saving.

### Entity types with their own `DbSet` are no longer embedded when reached by a navigation

#### Old behavior

When an entity type was reached by a reference or collection navigation, it was always configured as an *owned* (embedded) type — stored as a sub-document inside the principal document — even when that same type had its own `DbSet<T>` on the context. A navigation to such a type therefore produced a nested/embedded document rather than a relationship between two collections.

#### New behavior

When the navigated type is already registered in the model as an independent (non-owned) entity — typically because it has its own `DbSet<T>` — it is no longer auto-configured as owned. It is instead treated as a separate entity stored in its own collection, with a foreign key introduced on the dependent. This is what enables cross-collection `Include` / navigation support.

Types that do **not** have their own `DbSet`, and types you explicitly configure with `OwnsOne` / `OwnsMany`, continue to be embedded exactly as before.

The public helper `MongoRelationshipDiscoveryConvention.ShouldBeOwnedType(Type, IConventionModel)` reflects this change: it now returns `false` for a type that is already present in the model as a non-owned (root) entity.

#### Why

To support relationships that span MongoDB collections (the cross-collection `Include` feature). A type that has its own `DbSet` is, by the application's own configuration, a root collection; also embedding it is ambiguous and prevents querying it as a separate collection.

#### Mitigations

If you relied on the previous embed-by-default behavior for a type that *also* has a `DbSet`, configure the relationship explicitly as owned so it continues to be embedded:

```c#
modelBuilder.Entity<Order>().OwnsOne(o => o.ShippingAddress);
```

(or `OwnsMany` for collection navigations). If you want the new separate-collection behavior, no change is required. Models whose embedded types never had their own `DbSet` are unaffected, and the stored documents for those types are unchanged.

### A type that derives from an entity type is no longer embedded when reached by a navigation

#### Old behavior

When a navigation led to a type that derives from an entity type already in the model (for example `Blog.Featured` of type `FeaturedBlog : Blog`, with a `DbSet<Blog>` and no `DbSet<FeaturedBlog>`), the derived type was configured as an *owned* (embedded) type and stored as a sub-document of the principal document. It was a separate entity type from the one in the hierarchy: it had no base type, and a `FeaturedBlog` instance could not be added through `DbSet<Blog>` (`Add` threw "the two types are not in the same hierarchy"). With an inverse navigation or an explicit one-to-one between the two, model building could also fail ("the dependent side could not be determined").

#### New behavior

A type that derives from an entity type in the model is part of that entity type's hierarchy and is no longer auto-owned. It is stored in the base type's collection, with its discriminator, and the navigation becomes a reference between two documents (a foreign key), as it already did when the derived type had its own `DbSet` or was registered with `Entity<T>()`. A `FeaturedBlog` can now be added through `DbSet<Blog>`.

This does not depend on the order in which the types are registered: if the derived type was already embedded when the base type is added to the model (with a `DbSet<T>` or `Entity<T>()`), it moves into the base type's hierarchy.

A type that is explicitly configured as owned (`OwnsOne` or the `[Owned]` attribute) is still embedded.

#### Why

An entity type is either owned or part of a hierarchy; it cannot be both. A derived type of a root is by definition stored in the root's collection, and EF Core only links a discovered type into a hierarchy when it is not owned, so embedding it silently cut it off from its base type.

#### Mitigations

If you relied on the derived type being embedded, configure it as owned explicitly so it continues to be stored as a sub-document:

```c#
modelBuilder.Entity<Blog>().OwnsOne(b => b.Featured);
```

Documents already stored with the embedded form are not read back as the new reference form; migrate them, or keep the explicit `OwnsOne` above. Models in which the derived type has its own `DbSet`, is registered with `Entity<T>()`, or is never reached through a navigation are unaffected.

### A type that other entity types reference is no longer embedded by convention

#### Old behavior

A type reached through a navigation, with no `DbSet`, was always embedded in the principal document, even when something outside that document also referred to it. In most models this failed to build ("Unable to determine the relationship represented by navigation ..."). In the others the type could not be used as an entity: for example the join entity of a many-to-many relationship that another type also held a collection of was embedded in that type, and `Set<TJoin>()` threw.

#### New behavior

A type that is embedded by convention becomes an independent entity type, stored in its own collection and referenced by foreign key, when any of these applies:

- another entity type that is not its owner navigates to it, and it navigates back (an inverse pair, by reference or by collection);
- it holds a collection of its would-be owner, so the two are related documents rather than parent and embedded child;
- it holds a collection of an entity type that you registered or configured explicitly (`DbSet<T>`, `Entity<T>()`), so the documents of that type hold a foreign key to it;
- it is the join entity type of a skip navigation (`UsingEntity<T>()`), which both sides of the relationship depend on.

Only navigations that EF Core maps count: a collection that is marked `[NotMapped]` or is ignored in the model does not make a type independent.

A type that is only reached by one-way navigations from one or more owners is still embedded in each of them, as a separate owned entity type per owner. A reference back to the owner is part of the embedding and does not change that. A type configured with `OwnsOne`, `OwnsMany`, `[Owned]` or `Owned<T>()` is never changed, and neither is a type that is embedded from more than one place and that other types also reference (EF Core cannot make such a type independent, so the model is rejected as before).

A type that stops being embedded is a document of its own and needs a key like any other independent entity type: a property named `_id` or `Id`. It no longer keeps the shadow key it had as an embedded type. If it has none, building the model fails with "The entity type '...' requires a primary key to be defined".

The behavior is the same on EF Core 8 through 11 for the cases above. A few more models build on EF Core 9 and later than on EF Core 8; `docs/failing-spec-tests.md` lists the ones that are still pinned on EF Core 8.

#### Why

An owned type lives inside its owner's document, so nothing outside that document can refer to it. If something does, the type must be addressable on its own, which means it is not embedded.

#### Mitigations

A model that built before and embedded such a type will store it in its own collection from now on, so existing documents in the old embedded form need migrating. To keep a type embedded, remove the navigation that references it from outside the document, or mark that navigation `[NotMapped]`, or configure the type with `OwnsOne` or `OwnsMany`.

If a type that stopped being embedded needs a key, add an `Id` or `_id` property.

If you call `Set<T>()` for a type that is embedded, register it with `modelBuilder.Entity<T>()` so that it is an independent entity type.

### The connection string is no longer written to logs

#### Old behavior

`MongoOptionsExtension.Info.LogFragment`, logged at debug level on `DbContext` initialization, included the connection string with only the password redacted — leaking the username, hosts, and all query-string options.

#### New behavior

`LogFragment` no longer includes the connection string at all; it now reports only `MongoClient`, `ClientSettings`, and `DatabaseName` (and `QueryProvider` when it is not the default).

#### Why

A password-only redaction still discloses the account and deployment topology, and can miss other secrets a connection string may carry — such as an AWS secret access key passed via `authMechanismProperties` for `MONGODB-AWS` auth. Logs are also routinely shipped to third parties.

#### Mitigations

Use `DatabaseName` to distinguish contexts, or log non-sensitive parts of the connection string yourself if you need it. `PopulateDebugInfo`'s connection-string hash (`Mongo:ConnectionString`) is unchanged.

### `ToUpper`/`ToLower` in a projection are applied client-side

#### Old behavior

`Select(x => x.Text.ToUpper())` / `ToLower()` (including over a `Trim`, `Substring` or `Replace` receiver) ran on the server as `$toUpper`/`$toLower`: a `null` value yielded `""`, and only ASCII characters were mapped.

#### New behavior

The raw string is projected and the case mapping is applied client-side, in **every** query provider, including `DriverLinq`: `null` yields `null`, and non-ASCII characters map as in .NET (`"é"` → `"É"`). A value-reading operator after such a projection (for example `.Distinct()`) routes through the driver's LINQ provider and keeps the old server-side mapping (`null` → `""`, ASCII-only).

#### Mitigations

`UseQueryProvider(MongoQueryProvider.DriverLinq)` does **not** restore the old behavior. To keep the old `null` → `""` result, coalesce explicitly: `x.Text == null ? "" : x.Text.ToUpper()`.

### Server-side date parts and calendar adds over a `HasDateTimeKind(DateTimeKind.Local)` property now throw

#### Old behavior

For a `DateTime` property configured with `HasDateTimeKind(DateTimeKind.Local)`, any `DateTime` member other than `Kind` (`Hour`, `Date`, `Year`, `Month`, `Day`, `DayOfWeek`, ...) and `AddYears`/`AddMonths`/`AddDays` were evaluated by the server on the stored UTC instant:

```c#
context.Orders.Select(o => o.LocalDate.Hour);
context.Orders.Where(o => o.LocalDate.AddDays(1) > cutoff);
```

The entity materializes as local time, so the server-computed value matched the C# value only on a UTC host, and for `AddDays`/`AddMonths`/`AddYears` only away from DST changes and month/day boundaries. Otherwise the query silently returned a wrong value or wrong rows.

#### New behavior

These queries throw `InvalidOperationException` (default and `DriverLinq` query providers; `NativeOnly` also throws, with a message naming the property) naming the property. `AddHours`/`AddMinutes`/`AddSeconds`/`AddMilliseconds`, comparisons, and all of the above on `Utc`-kind or unconfigured `DateTime` properties are unchanged.

#### Mitigations

Use a `Utc`-kind (or default) property for the date arithmetic, or bring the rows to the client first: `context.Orders.AsEnumerable().Select(o => o.LocalDate.Hour)`.

### Ordering, relational comparisons and aggregates over a value-converted or string-represented property now throw

#### Old behavior

A relational comparison (`<`, `<=`, `>`, `>=`, `string.Compare`/`CompareTo`), an `OrderBy`/`ThenBy` key, or `Sum`/`Min`/`Max`/`Average`/`MinBy`/`MaxBy` over a property configured with a value converter or a non-default `BsonRepresentation` was evaluated by the server on the **stored** value:

```c#
modelBuilder.Entity<Order>().Property(o => o.Status).HasConversion<string>(); // an enum stored by name

context.Orders.OrderBy(o => o.Status);                    // sorted by name: Cancelled < Pending < Shipped
context.Orders.Where(o => o.Status > OrderStatus.Pending); // compared names, not values
context.Orders.Max(o => o.Status);                        // the greatest name
```

The same applied wherever such a comparison, key or aggregate appeared: inside an element predicate (`o.Lines.Any(l => l.Price > 50)`, a filtered `Count`), in a projection, in an `ExecuteUpdate`/`ExecuteDelete` filter, and when the property is reached through a computed expression (`p.Price ?? 0`, `cond ? p.Price : 0`, `-p.Price`, a projected member, `g.Key` of a `GroupBy` on the property, an element of a `Concat`/`Union`). The result silently differed from the .NET answer whenever the stored form does not order like the .NET value. Some such queries happened to return the right answer: an enum stored as its name sorted alphabetically (right only if the names are in value order), an order-preserving custom converter such as `v => v * 2` compared correctly (but `Sum` did not), and single-digit numbers stored as strings sorted correctly.

#### New behavior

These queries throw `NotSupportedException` naming the property (default and `DriverLinq` query providers; `NativeOnly` also throws, with a message naming the property). This includes computed shapes over the property (a member or method computed from its stored value, such as `p.Name.Length`, `p.When.Year` or `p.Price.ToString()`; a converted `bool` used for its truth in a key, such as `OrderBy(p => !p.Flag)`), and a key or operand the provider cannot trace back to its properties when such a property flows into it. Filters, equality comparisons and projections elsewhere in the query don't count, and a default-stored primitive collection (`p.Scores.Any(s => s > 5)`) is unaffected. It applies to **every custom value converter** not declared order-preserving (see Mitigations), whether or not it happens to preserve order, so the following now throw for comparisons, sorting and aggregates:

* strongly-typed ID value objects stored through a converter (`OrderBy(x => x.Id)` over `HasConversion(id => id.Value, v => new OrderId(v))`);
* enums stored as their names (`HasConversion<string>()` or `HasBsonRepresentation(BsonType.String)`);
* `DateTime` with `HasConversion<long>()` (EF's `DateTimeToBinaryConverter`, which is not order-exact);
* `Guid`, `DateTime` or `decimal` stored as strings, and any other `BsonRepresentation` not listed below;
* a fractional property stored as an integral type (`decimal`/`double` with `HasConversion<int>()`), which truncates;
* a relational comparison against a value on an integral **narrowing** converter (`HasConversion<int>()` on a `long`): `x.Big > 3_000_000_000L` would wrap the constant. Sorting and aggregates over such a property keep working.

Unchanged:

* An `int`, `long`, `double` or `decimal` property stored as a string (`HasBsonRepresentation(BsonType.String)`, `HasConversion<string>()`, or a numeric cast with a string representation). The server converts the stored string to the number, so comparisons, sorting and aggregates return numerically correct results (see the entry on numeric properties stored as strings).
* Equality (`==`, `!=`, `Contains`) over any such property.
* A property the model declares order-preserving (see Mitigations), and EF Core's stateless `DateTimeToTicksConverter`, `TimeSpanToTicksConverter` and `BoolToZeroOneConverter`, whose stored order is the .NET order.
* Properties whose stored value is exactly the .NET value in a BSON type the server orders the same way:
    * a `BsonRepresentation` equal to the type's default (for example `[BsonRepresentation(BsonType.String)]` on a `string`);
    * a numeric (or enum) property stored as a numeric `BsonRepresentation` that holds every value exactly (for example `int` as `Int64`, `Double` or `Decimal128`; `decimal` as `Decimal128`);
    * a `string` stored as `ObjectId`, and an `ObjectId` stored as `String`;
    * EF Core's built-in numeric casting converter and enum-to-number converter to a type that holds every value exactly (for example `HasConversion<long>()` or `HasConversion<double>()` on an `int`, `HasConversion<long>()` on an enum), for comparisons, sorting and aggregates;
    * the integral narrowing converters above (`HasConversion<int>()` on a `long`), for sorting and aggregates only.

#### Mitigations

If the stored form does order like the .NET value (a strongly-typed id over a number, a scaling converter), declare it and the comparison, sort and `Min`/`Max` run on the server again:

```c#
modelBuilder.Entity<Order>().Property(o => o.Id).HasOrderPreservingStorage();

// or for every property of a type:
configurationBuilder.Properties<OrderId>().HaveConversion<OrderIdConverter>().HaveOrderPreservingStorage();
```

The declaration is a promise the provider cannot check: `a < b` must imply `Convert(a) < Convert(b)` in BSON order, or the results are wrong. It covers the bare property compared with a value, used as an `OrderBy`/`ThenBy` key, or passed to `Min`/`Max`. It does not cover `Sum`/`Average`, a function of the property, or a key that mixes the property with another value (`p.Id > p.Other`, `cond ? p.Id : 0`, `(long)p.Id`); those still throw.

Otherwise store the property in a form that orders like the .NET value (for example remove `HasConversion<string>()` from an enum or number, or use a numeric `BsonRepresentation`), or sort, compare or aggregate on the client: `context.Products.AsEnumerable().OrderBy(p => p.Price)`.

### String, member and arithmetic functions over a value-converted or represented property now throw

#### Old behavior

A server-side function computed from a property configured with a value converter or a non-default `BsonRepresentation` ran on the **stored** value, not the .NET value, in a filter, a projection or a group key:

```c#
// Name has HasConversion(v => "pfx-" + v, v => v.Substring(4)): "abcdef", "ab", "abc" are stored as "pfx-abcdef", "pfx-ab", "pfx-abc"
// Num has HasConversion(v => v * 2, v => v / 2)
context.Items.Where(x => x.Name.Contains("x"));       // matched every row ("pfx-" contains an x)
context.Items.Where(x => x.Name.StartsWith("ab"));    // matched no row
context.Items.Where(x => x.Name.Length == 2);         // matched no row
context.Items.Select(x => x.Name.Length);             // 10, 6, 7 instead of 6, 2, 3
context.Items.GroupBy(x => x.Name.Length);            // keys 6, 7, 10 instead of 2, 3, 6
context.Items.Where(x => x.Num % 2 == 1);             // matched no row
```

#### New behavior

These queries throw `NotSupportedException` naming the property (default and `DriverLinq` query providers; `NativeOnly` also throws, with a message naming the property). It covers a string method (`Contains`, `StartsWith`, `EndsWith`, `ToUpper`, `Substring`, `IndexOf`, ...), a member of a value (`Length`, a date part, `TotalMinutes`), arithmetic (`+`, `%`, unary `-`, ...) and `Math` functions computed from the property, including through a projected member or `g.Key`.

Unchanged:

* Reading the property (`Select(x => x.Name)`, an anonymous projection of it), equality (`==`, `!=`, `Contains` on a list of values) and `??`/`?:` over it.
* Properties stored as themselves, including a `BsonRepresentation` equal to the type's default, and numbers the server holds exactly: EF Core's numeric casting and enum-to-number converters, and a numeric `BsonRepresentation` that represents every value (for example `int` as `Int64`, `Double` or `Decimal128`).
* A string stored as `ObjectId` and an `ObjectId` stored as `String` still compare, sort and test for equality, but a string function over them now throws.
* `ToString()` of a property stored as that very string (EF Core's built-in enum, Guid or number to-string converters on a non-nullable property), and string functions of it (`x.Color.ToString().StartsWith("R")`). A nullable such property, or an enum with `BsonRepresentation(String)`, is not exempt and now throws.
* An `int`, `long`, `double` or `decimal` property stored as a string: the server converts the stored string to the number, so arithmetic and member access over it return numerically correct results (see the entry on numeric properties stored as strings).
* Arithmetic over EF Core's numeric casting converters, including integral narrowing (`long` stored as `int`).
* A string function applied to a top-level projected value (`Select(x => x.Name.ToUpper())`), which is evaluated on the client after the value is read.

#### Mitigations

Store the property in a form the function can run over, or bring the rows to the client first: `context.Items.AsEnumerable().Where(x => x.Name.Contains("x"))`. `HasOrderPreservingStorage()` does not apply to these functions: a converter that preserves order still changes the value the function would compute from.

### A value-converted `bool` tested by truthiness in a conditional now throws

#### Old behavior

A `bool` property with a value converter (for example `HasConversion<string>()`, which stores `"1"` and `"0"`) used as the test of a conditional inside a filter or a count predicate was evaluated by the server against the stored value. A stored string such as `"1"` or `"0"` is always truthy, so the first branch was always taken:

```c#
context.Items.Where(x => x.Flag ? x.Seq > 1 : x.Seq > 2);   // behaved as x.Seq > 1
context.Items.Where(x => (x.Flag ? 1 : 0) == 0);            // matched no row
context.Items.Count(x => (x.Flag ? 1 : 0) == 1);            // counted every row
```

#### New behavior

These queries throw `NotSupportedException` naming the property (default and `DriverLinq` query providers; `NativeOnly` also throws, with a message naming the property). Unchanged: `Where(x => x.Flag)`, `Where(x => !x.Flag)`, `Where(x => x.Flag == false)`, and conditionals over a default-stored `bool`.

#### Mitigations

Evaluate the conditional on the client after `AsEnumerable()`, or keep the `bool` default-stored. Any converted `bool` is refused, including one whose stored values would happen to test correctly (for example a `0`/`1` converter), as for `!x.Flag` operands elsewhere.

### Equality and `Contains` between two operands stored differently now throw

#### Old behavior

When both sides of an equality, or the list and the item of a `Contains`, were stored properties (not a constant or a parameter) whose converter or `BsonRepresentation` differed, the server compared the stored forms. The answer was wrong unless the two encodings happened to coincide:

```c#
// Scores is a default-stored List<int>; Num has HasConversion(v => v * 2, v => v / 2)
context.Items.Where(x => x.Scores.Contains(x.Num));          // matched where Scores held the doubled value
context.Items.Where(x => x.Scores.Any(s => s == x.Num));     // the same
```

#### New behavior

These throw `NotSupportedException` naming both properties. Operands stored alike (same converter and representation), and operands that both store the .NET value itself (for example `int` and a `long`-casting converter), are unchanged, as are comparisons against a constant, a parameter or a captured list, which go through the property's own serializer.

#### Mitigations

Store both operands the same way (sharing one converter instance), or compare on the client after `AsEnumerable()`. Operands that happened to encode alike but are configured differently, such as an enum stored as its name against a plain string property, are refused too.

### A case mapping under a retained projection now throws; owned references and scalars beside it read correctly

#### Old behavior

When `Distinct` or a set operation composes over a `Select` that mixes an owned reference with other leaves, the server returns the projected documents and the reader mis-read them:

```c#
context.Rows.Select(x => new { R = x.O }).Distinct();                      // R.W read null for every row
context.Rows.Select(x => new { R = x.O, V = x.S }).Distinct();             // V read null for every row
context.Rows.Select(x => new { R = x.O, V = x.S.ToUpper() }).Distinct();   // V read "" for a null S
```

#### New behavior

The owned reference and the plain scalar are read from the projected document under their member names and return the right values. The case mapping (`ToUpper`, `ToLower`) in the last query now throws `InvalidOperationException` for every row, including when no `S` is null (non-null values read correctly before): the server's `$toUpper` answers an empty string for a null source where .NET answers null, and the projected document no longer holds the raw value to apply it to. The guard matches a projected member that is directly a `ToUpper/ToLower` call, by member name in the query's `Select`s; `ToUpper().Length` and similar are not detected. It applies only when an entity reference (such as an owned reference) is in the projection, so the projection takes the mixed reader.

#### Mitigations

Apply the case mapping after `AsEnumerable()`, and deduplicate again if rows that differ only by case should merge: `context.Rows.Select(x => new { R = x.O, x.S }).Distinct().AsEnumerable().Select(a => new { a.R, V = a.S?.ToUpper() }).Distinct()`.

### `Random` and `Guid.NewGuid`/`Guid.CreateVersion7` calls inside a query now throw

#### Old behavior

A call to `Random.Next(...)`, `NextDouble()`, `NextSingle()` or `NextInt64(...)` (on any `Random` instance, including `Random.Shared` and a seeded `new Random(seed)`) or to `Guid.NewGuid()` or `Guid.CreateVersion7()` inside a predicate, ordering or projection was evaluated **once**, while the query was translated, and the single value was used for every row:

```c#
context.Orders.Where(o => o.Priority > Random.Shared.Next(0, 10));   // one random threshold for all rows
context.Orders.OrderBy(o => Random.Shared.Next());                   // not shuffled: every row got the same key
context.Orders.Select(o => new { o.Id, R = Random.Shared.Next() });  // the same number on every row
```

Some such queries happened to return the right answer because a per-row evaluation would have produced the same value anyway, for example a seeded `new Random(15).Next(...)` compared against a column, or `Guid.NewGuid() != Guid.Empty`, which is always true.

#### New behavior

These queries throw `InvalidOperationException` in the default and `DriverLinq` query providers (`NativeOnly` may instead throw a different exception type) with the message:

> The LINQ expression contains a call to 'Random.Next', which cannot be evaluated once per row on the server. Evaluate it before the query and pass the result in as a variable, or apply it client-side after AsEnumerable().

Unchanged:

* `DateTime.Now` and `DateTime.UtcNow`: every execution of the query reads the clock again.

#### Mitigations

Evaluate the value before the query and use the variable, which the query receives as a parameter:

```c#
var threshold = Random.Shared.Next(0, 10);
context.Orders.Where(o => o.Priority > threshold);
```

For a genuinely per-row value, bring the rows to the client first: `context.Orders.AsEnumerable().Select(o => new { o.Id, R = Random.Shared.Next() })`.

### `Random` and `Guid.NewGuid`/`Guid.CreateVersion7` calls inside an `ExecuteUpdate` setter value lambda now throw

#### Old behavior

A call to `Random.Next(...)`, `NextDouble()`, `NextSingle()` or `NextInt64(...)` (on any `Random` instance), to `Guid.NewGuid()` or
`Guid.CreateVersion7()`, or to `EF.Functions.Random()` inside a **value lambda** of an `ExecuteUpdate` `SetProperty` was evaluated **once** per
execution, and the single result was written to every matched document, whether or not the lambda also read the row:

```c#
context.Orders.ExecuteUpdate(s => s.SetProperty(o => o.Status, o => Guid.NewGuid().ToString()));   // one Guid for every document
context.Orders.ExecuteUpdate(s => s.SetProperty(o => o.Priority, o => o.Priority + Random.Shared.Next(0, 10)));   // one offset for every document
```

#### New behavior

These calls throw `InvalidOperationException`, before anything is written. The text below is the translation-failure detail: it follows EF's
"could not be translated" message, and on EF11 it is the inner exception:

> The setter for 'Order.Status' calls 'Guid.NewGuid', which returns a different value on each call. A bulk update evaluates the setter value once per execution, not once per document, so every matched document would receive the same value. Evaluate the call before the update and pass the result in as a variable if one value for all documents is intended; a distinct value per document needs SaveChanges or one update per document.

Unchanged:

* A value that is not a lambda, `SetProperty(o => o.Status, Guid.NewGuid().ToString())`: it reads as one value for every document, and on EF10 and later
  the C# compiler evaluates it inside your delegate, so the provider only sees the result. It behaves like a variable computed first.
* `DateTime.Now` and `DateTime.UtcNow`: every execution of the update reads the clock again.

#### Why

A value lambda reads as a per-document value, and relational providers evaluate such a function per row, so the same code there writes a
different value to each row. Writing one value to every document without a diagnostic is almost never what the caller meant.

#### Mitigations

If one value for every matched document is intended, evaluate it before the update and use the variable, or pass it as a plain argument:

```c#
var status = Guid.NewGuid().ToString();
context.Orders.ExecuteUpdate(s => s.SetProperty(o => o.Status, status));
```

For a value that differs per document, load the entities and set the property in `SaveChanges`, or issue one `ExecuteUpdate` per document.

### Bulk `ExecuteUpdate`/`ExecuteDelete`: diagnostics payloads, execution strategy and rejected setters changed

#### Old behavior

- `Where` with `OrderBy`/`ThenBy`/`Distinct` was executed as a transactional two-phase operation.
- A setter could target the primary key or the type discriminator.
- `OfType<TDerived>()` was rejected, and a bulk operation on a derived-type `DbSet` was not scoped by the discriminator.
- `MongoBulkDeleteEventData`/`MongoBulkUpdateEventData` carried no strategy, command or matched count, one `Executing` event was raised per
  operation, and the log message did not include the strategy or command.

#### New behavior

- `Where` with `OrderBy`/`ThenBy`/`Distinct` runs as a single `deleteMany`/`updateMany`. It no longer needs a transaction and is atomic per
  document only. `Skip`/`Take` and `OfType<TDerived>()` still use the two-phase operation, which writes in batches of up to 50,000 ids inside
  one transaction.
- A setter on the primary key or the discriminator is rejected before anything is written (`InvalidOperationException`).
- `OfType<TDerived>()` is supported and scoped by the discriminator. A bulk operation on a derived-type `DbSet` is treated as the same
  operation on the root type narrowed with `OfType<TDerived>()`, so it affects only documents of the derived type and its subtypes (it uses
  the two-phase operation, like `OfType<TDerived>()`). A setter on a property declared only on the derived type is valid.
- The event data types gained `Strategy`, `Phase`, `Command` (redacted to `?` unless sensitive-data logging is on), `LogSensitiveData` and, for
  updates, `MatchedCount`. The `Executing` log message now reads `Strategy=..., Phase=..., Targets=..., Command=...` and the `Executed` message
  `Phase=..., Targets=..., Deleted=...` (`Matched=..., Modified=...` for an update). The old event data constructors are kept.
- Every database round trip now raises its own `Executing` event followed by exactly one `Executed` event, or a failure event if it throws
  (`MongoEventId.BulkDeleteFailed` / `BulkUpdateFailed`, payload `MongoBulkOperationErrorEventData` with the exception, strategy, phase,
  collection, elapsed time and, for a batch, its id count). `Phase` says which round trip an event describes: `Command` for a
  single-command operation; for a two-phase operation `ReadTargets` (the read that collects the `_id` of every target; its `Executed` event
  reports the ids found in `TargetCount`) and then `WriteTargets` once per batch of up to 50,000 ids. A two-phase operation that finds no
  targets raises only the `ReadTargets` pair. `Elapsed`, `DeleteCount`, `MatchedCount`, `ModifyCount` and `TargetCount` describe that one
  round trip, not the whole operation: sum the `WriteTargets` `Executed` events for the totals. Previously a two-phase operation raised one
  `Executing` event per batch and a single `Executed` event with the totals, `Elapsed` spanned both phases, and nothing was raised when an
  operation failed or found no targets. A failure to commit the transaction of a two-phase operation is not a bulk round trip; it is reported
  by `MongoEventId.TransactionError`.
- Each round trip is reported as it completes, so the `Executed` events of batches that succeeded before a later round trip failed have
  already been raised when the failure event arrives, and their writes are rolled back with the transaction: do not total the counts of an
  operation that ended in a failure event. A query shape the driver only rejects when the `ReadTargets` read is first enumerated is reported
  as a `ReadTargets` failure whose exception is EF's "could not be translated" error. The failure log message carries the exception's
  message only with sensitive-data logging; the exception itself is always on the event payload (the log record has no exception object
  attached).

The `MongoQueryContext` and `MongoQueryContextFactory` constructors gained an overload that takes the `Update`-category logger; the old
constructors remain and resolve the logger themselves.

#### Why

A transaction for an ordering or `Distinct` that does not change which documents match was unnecessary cost and made those operations fail on
standalone deployments. Writing the primary key or discriminator corrupted documents. The diagnostics changes make the operation observable.

#### Mitigations

If you depended on ordering or `Distinct` running in a transaction, open an explicit transaction around the call. A bulk operation on a derived-type `DbSet` now affects only that type; to affect the whole hierarchy, run it on the root type. If you subscribe to the
events, expect more than one `Executing`/`Executed` pair for a two-phase operation (one for `ReadTargets`, one per `WriteTargets` batch), filter
on `Phase`, and sum the counts of the `WriteTargets` `Executed` events for the totals. Subscribe to `BulkDeleteFailed`/`BulkUpdateFailed` to
see an operation that throws.

### A non-nullable value read through a null or missing optional complex property now throws instead of reading `default`

#### Old behavior

In EF10, projecting a non-nullable value-type leaf through an optional complex property, for example
`Select(c => c.Address!.Location.Lat)` or `Select(c => new { c.Name, c.Address!.Location.Lat })`, read `default(T)` (`0`) for a
document whose `Address` element was null or absent.

#### New behavior

The query throws `InvalidOperationException` ("Nullable object must have a value."), as EF Core does for the same query over a
null optional complex property. The same applies to a projected `Distinct` over such a leaf and to the `EF.Property` spelling.
Rows whose `Address` is present are unaffected, and a nullable read of the leaf (`(double?)c.Address!.Location.Lat`) still
returns `null` for the absent parent.

A group key over such a leaf (`GroupBy(c => c.Address!.Location.Lat)`) throws the same exception when a parent is null or absent,
instead of reading `0` for that group. `Min`, `Max` and `Average` of such a leaf skip the rows with no parent, as SQL's aggregates
do, and throw the same exception when no row has a parent; `Min` used to answer `0` whenever a parent was absent. `Sum` skips
those rows too and is `0` when none has a parent. A grouped `Min`/`Max`/`Average` over such a leaf stays native and is read
strictly: a group with a parent answers its value, and a group in which no row has a parent throws the same exception instead
of reading `0`. Where that strict read is not possible (the aggregate is compared, used as a sort key or nested in a
construction) it is not translated natively (it falls back to the driver, or is refused under `MongoQueryProvider.NativeOnly`). A leaf read only where a test proves the parent present (`c.Address != null ? c.Address.Location.Lat : -1`) is unaffected.

This applies to the native translator. Explicit `MongoQueryProvider.DriverLinq`, and a query the native translator declines, still
read `default` because the driver deserializes the projection.

Optional complex properties and their query support are not in the latest release (`v10.0.5.0`), so this changes only
behavior of the unreleased complex type support.

#### Why

Reading `0` for data that is not there is a silently wrong answer, and it differs from EF Core's own contract (the
`Select_value_type_property_on_null_associate_throws` conformance test).

#### Mitigations

Read the leaf as nullable, `(double?)c.Address!.Location.Lat`, or filter out rows with no parent first:
`Where(c => c.Address != null)`.

### A nullable struct complex value reached through an absent optional navigation now reads `null`

#### Old behavior

In EF10 and EF11, a projection of a nullable struct complex value through an optional navigation, for example
`Select(g => g.OptionalCustomer != null ? g.OptionalCustomer.ShippingAddress : (AddressStruct?)null)`, returned an all-zero struct
for a row that has no related entity. The projection reads the struct through the navigation, which reads the default struct for
a missing document, and the conversion to `Nullable<AddressStruct>` kept it.

#### New behavior

The row reads `null`. A row whose navigation is present is unaffected, and a non-nullable struct projection through an optional
navigation (`Select(g => g.OptionalCustomer.ShippingAddress)`) is unchanged.

This applies to the native translator. Explicit `MongoQueryProvider.DriverLinq` and a query the native translator declines are
served by the driver, which returned different rows for this query.

Optional complex properties and their query support are not in the latest release (`v10.0.5.0`), so this changes only
behavior of the unreleased complex type support.

#### Why

An all-zero struct for a missing related entity is a silently wrong answer, and `null` is what the query asks for in the
other branch of the conditional.

#### Mitigations

None needed. To keep the old shape, project the struct without the null branch and test the navigation on the client.

### A null check on an optional complex property with a discriminator now agrees with how the property is read

#### Old behavior

In EF10 and EF11 an optional complex property whose members are all nullable has a discriminator (`HasDiscriminator()`), and a stored
subdocument whose discriminator is null or missing reads as a null property whatever its other members hold. A filter on the
property (`Where(e => e.Prop == null)`, `!= null`, `.Equals(null)`, or the property compared with another value) tested only the
stored element, so `Prop == null` missed such a row and `Prop != null` returned it, although the entity materialized with a null
`Prop`.

#### New behavior

The filter also tests the discriminator: the property is null when its element or its discriminator is null or missing, which is
`{ "$or" : [{ "Prop" : null }, { "Prop.Discriminator" : null }] }`. The rows a `Prop == null` filter returns are the rows whose
`Prop` materializes as null, and `Prop != null` returns the others. A property without a discriminator is unchanged.

This applies to the native translator. Explicit `MongoQueryProvider.DriverLinq` still tests only the stored element.

Optional complex properties and their query support are not in the latest release (`v10.0.5.0`), so this changes only
behavior of the unreleased complex type support.

#### Why

A filter and a materializer that disagree about whether a row has a value return rows the caller then sees as null, or hide rows
that are.

#### Mitigations

None needed. Documents written by SaveChanges always carry the discriminator, so the change only shows for documents written
another way or whose discriminator was set to null on a tracked entry.

### `IMongoTransactionManager` has two new members

#### Old behavior

`IMongoTransactionManager` declared `BeginTransaction(TransactionOptions)` and
`BeginTransactionAsync(TransactionOptions, CancellationToken)` on top of `IDbContextTransactionManager`.

#### New behavior

The interface also declares `UseTransaction(IClientSessionHandle)` and `UseTransaction(IDbContextTransaction)`, which back the new
`Database.UseTransaction(...)` extension methods that let a context take part in a transaction it did not start (see the README).
A type that implements `IMongoTransactionManager` no longer compiles until it adds both members.

#### Why

Sharing a transaction between contexts needs the transaction manager to enlist a context in an existing transaction, and the manager
is resolved from the context's service provider.

#### Mitigations

The interface is documented as internal and users are warned not to implement it, so most code is unaffected. If you have your own
implementation, add the two methods, or derive from `MongoTransactionManager` instead.

### Removing an entity and adding another with the same key in one `SaveChanges` now replaces the stored document

#### Old behavior

When one `SaveChanges` removed an entity and added another with the same primary key, EF Core tracks the two entries as a pair and
passes only the added one to the provider. The provider inserted it, so the insert collided with the document still in the
collection and failed with `MongoBulkWriteException` (`E11000`, duplicate key on `_id`). The one case that worked was removing an
entity that was not stored: for example `Attach` a stub, `Remove` it and `Add` an entity with the same key for a document that did not
exist inserted that document.

#### New behavior

The pair is saved as one `ReplaceOne`, as the relational providers save it as one `UPDATE`. The filter is the key and the
original concurrency token values of the removed entity, and the replacement is the whole document of the added entity: properties
and owned entities that only the old document had are gone. A row version continues from the one it replaces. The write counts as a
modification: it is logged as one modified document, and a document that was changed or deleted since it was loaded fails the
concurrency check with `DbUpdateConcurrencyException` (reporting the added entity), never an insert. The code that used to throw
`MongoBulkWriteException` now succeeds, and the stub case above now throws `DbUpdateConcurrencyException`.

#### Why

Saving a replacement of an entity under the same key is valid in EF Core and worked with the relational providers, but could not be
expressed at all with this provider.

#### Mitigations

Code that removed a stub and added an entity to write a document whether or not it exists should check for the document first
(`AnyAsync`), or catch `DbUpdateConcurrencyException` and add the entity. Code that caught the duplicate key error from a remove and
add of the same key can drop the handler.

### `SaveChanges` now counts updates by the documents they matched, not the documents they changed

#### Old behavior

The number `SaveChanges` returned counted an update only if the server reported the document as modified. An entity whose update
wrote the values the document already held, such as one set to `EntityState.Modified` without a change, matched its document but
was reported as modified by MongoDB as `0`, so `SaveChanges` returned 0 for it.

#### New behavior

An update counts when it matches its document, whether or not the stored values change, so such a `SaveChanges` returns 1. This is
what the relational providers return (the matched row of an `UPDATE`) and what the concurrency check already treated as applied.
Inserts and deletes are counted as before.

#### Why

EF Core documents the result as the number of state entries written to the database, and the same save reported different numbers
depending on whether the stored values happened to be the same. The replace of a document with an identical one (see above) would
also have returned 0.

#### Mitigations

Code that relied on a return value of 0 to tell that nothing changed should compare the entity's values, or check for modified
properties, before saving.

## Differences between the native translator and the driver's LINQ provider

`MongoQueryProvider.Native` (the default) and `NativeOnly` use the provider's own query translator. The following describe where it answers a query differently from the driver's LINQ provider, which earlier releases used by default. They are breaking changes if you upgrade without choosing a provider; `UseQueryProvider(MongoQueryProvider.DriverLinq)` keeps the driver's behavior.

### Query results can differ for a numeric cast in a `Where` clause

#### With the driver's LINQ provider (the default in earlier releases)

A numeric cast applied to a mapped property inside a `Where` clause — `(int)x.D`, `(double)x.Weight` — was translated by the MongoDB C# driver's LINQ provider, which for many shapes **silently dropped the cast** and filtered on the raw stored value instead:

```c#
context.Blogs.Where(x => (int)x.Score > 0);   // ran as though it were: x.Score > 0
```

#### With the `Native` query provider

The provider's own MQL translator now renders the cast explicitly, as `$toInt` / `$toLong` / `$toDouble` / `$toDecimal`, instead of handing the query to the driver's LINQ provider. Two observable consequences, compared with the driver's LINQ provider, for a query that ran successfully in the latest released `10.0.x` / `9.1.x` / `8.4.x`:

* **A narrowing cast compared against a constant now returns the C#-correct rows.** `Where(x => (int)x.D > 0)` over a document with `D = 0.5` previously matched (the cast was dropped, so `0.5 > 0` was evaluated); it no longer does, because `(int)0.5` is `0`. This is a deliberate correctness fix — the new result is the one C# itself produces for the same expression.

* **A value outside the target type's range now raises a server error** where rows were previously returned. `Where(x => (int)x.D > 0)` over a document storing `D = 1e30` fails with `MongoDB.Driver.MongoCommandException: … Conversion would overflow target type in $convert with no onError value: 1e+30`. **The failure aborts the whole query, not just the offending document** — the conversion is evaluated for every document the query scans, including documents that would never have matched the predicate — so no rows are returned at all. Unchecked C# would instead have produced an unspecified truncated value for that document.

#### Why

Dropping a cast answers a different question from the one the query asked, and does so silently. Rendering it explicitly makes a filtered query agree with what the same expression means in C#.

The overflow case is a deliberate choice between three answers that all differ: the previous behavior (rows, from a comparison the query did not ask for), unchecked C# (an unspecified value), and suppressing the error (a converted-to-`null` operand, which then participates in a BSON-ordering comparison and quietly moves the document into or out of the result depending on the operator). A loud failure is the only one of the three that cannot be mistaken for an answer, and a value that does not fit the cast's target type indicates a defect in the query or in the stored data.

#### Choosing

In preference order:

1. **Fix the expression or the data.** If the cast was incidental, remove it (`Where(x => x.D > 0)`) — that is the query the old behavior actually ran. If a stored value genuinely cannot fit the cast's target type, either widen the target (`(long)`, `(double)`) or correct the document.

2. **Use the driver's LINQ provider for the whole context**, which was the default in earlier releases and gives the previous behavior:

    ```c#
    optionsBuilder.UseMongoDB(connectionString, databaseName)
        .UseQueryProvider(MongoQueryProvider.DriverLinq);
    ```

    This routes every query through the driver's LINQ provider, as in earlier versions, and gives the old result for both consequences above.

Queries with no numeric cast in their filter are unaffected, as are casts whose stored values all fit the target type and whose truncation does not change the comparison's outcome. A relational comparison (`<`, `<=`, `>`, `>=`) whose cast is applied to a **nullable** property is also unaffected: that shape still routes through the driver's LINQ provider, so it keeps the old behavior described above rather than either new consequence.

### A document missing a field now compares equal to `null` in a projection or ordering

#### With the driver's LINQ provider (the default in earlier releases)

A null comparison used as a projected value or an ordering key — `Select(x => x.Text == null)`, `Select(x => x.NullableInt == null)`, `Select(x => string.IsNullOrEmpty(x.Text))`, `OrderBy(x => x.Text == null)` — answered `false` (and sorted as non-null) for a document with no element for that property at all, because the driver's aggregation `$eq` distinguishes a missing element from `null`.

#### With the `Native` query provider

A missing element is treated as `null`: those expressions answer `true` and sort as null for such documents. This matches LINQ-to-objects over the materialized entities, and the same comparison in a `Where`, which already matched missing elements.

#### Choosing

`UseQueryProvider(MongoQueryProvider.DriverLinq)` keeps the driver's behavior.

### A `!=` bit test of an integer in a `Where` now matches `null`

#### With the driver's LINQ provider (the default in earlier releases)

`Where(x => (x.NullableInt & 1) != 0)` and `Where(x => (x.NullableInt & 1) != 1)` left out documents where the property was `null` or missing, and the negated form `Where(x => !((x.NullableInt & 1) != 0))` included them. The same `!=` tests on a nullable enum already included them.

#### With the `Native` query provider

The `!=` tests include those documents and the negated form leaves them out, as in C#: `null & 1` is `null`, which is not equal to `0` or `1`. A document with no element for a non-nullable property is treated the same way.

#### Choosing

Add `&& x.NullableInt != null` to leave those documents out, or `|| x.NullableInt == null` to include them. `UseQueryProvider(MongoQueryProvider.DriverLinq)` keeps the driver's behavior.

### `Equals(…, StringComparison.OrdinalIgnoreCase)` in a `Where` is Unicode-aware

#### With the driver's LINQ provider (the default in earlier releases)

`Where(x => x.Text.Equals("seattle", StringComparison.OrdinalIgnoreCase))` (and the static `string.Equals` form) ran as `$strcasecmp`, which folds ASCII characters only, so `"ÉCOLE"` did not match `"école"`.

`Where(x => x.Text.ToLower() == "seattle")` / `ToUpper() == "SEATTLE"` already ran as an anchored case-insensitive regex (`/^seattle$/is`), which also matched a value with a trailing newline (`"seattle\n"`).

#### With the `Native` query provider

A case-insensitive comparison against a constant is an anchored case-insensitive regex that folds non-ASCII characters too, so `"ÉCOLE"` now matches `"école"`. The regex is anchored with `\z`, so neither form matches a trailing newline any more: `"seattle\n"` no longer matches `ToLower() == "seattle"`.

#### Choosing

`UseQueryProvider(MongoQueryProvider.DriverLinq)` keeps the driver's behavior.

### A property read through a cast is empty on entities of another type

#### With the driver's LINQ provider (the default in earlier releases)

Two types derived from the same base can each have a property stored under the same element name, for example `Cat.Mood` and `Fox.Mood`. `Select(a => ((Fox)a).Mood)` and `Where(a => ((Fox)a).Mood == "calm")` also read the value a `Cat` stored.

A comparison of two fields, or a projected comparison, treated a property that the entity does not have as less than any number: `Select(a => ((Dog)a).Bark < 3)` answered `true` for a `Cat`.

#### With the `Native` query provider

A property read through a cast is `null` for an entity that is not of that type, and `<`, `<=`, `>` and `>=` answer `false` for it. Where the property is not nullable and another type stores a value under its element name, `Select(a => ((Fox)a).Lives)` throws `InvalidOperationException` for such an entity; use `(int?)((Fox)a).Lives`, or filter with `a is Fox`. So does a non-nullable `Min`, `Max` or `Average` in a `GroupBy`, for a group that has no value.

`(a as Dog) == null` is `true` for an entity that is not a `Dog`. It was `false` for every entity.

Selecting a whole owned object, `Select(a => ((Fox)a).Home)`, is not changed: where `Cat` stores its own `Home` under the same element name, the cat's object is still returned. Add `Where(a => a is Fox)`.

#### Choosing

`UseQueryProvider(MongoQueryProvider.DriverLinq)` keeps the driver's behavior.

## Breaking changes in 8.4.0 / 9.1.0 / 10.0.0

### The element name for discriminators may have changed

#### Old behavior

Discriminator properties not explicitly configured with an element name may not be mapped to `_t`. For example, `modelBuilder.Entity<Foo>().HasDiscriminator<string>("_t")` when used with `CamelCaseElementNameConvention` would result in an a discriminator field called `T` in BSON documents. This means that you may get exceptions because EF Core assumes the discriminator is mapped to `_t`.

#### New behavior

Discriminator properties are always mapped to `_t` unless an explicit element name is provided.

#### Why

By convention, discriminators in MongoDB document should be called `_t` to ensure interoperability between different tools, etc. This is similar to how the document ID is always in `_id`.

#### Mitigations

Consider updating discriminators in all documents to `_t` to conform with convention. If this is not possible, then the element name for a discriminator property can be explicitly configured. For example:

```c#
modelBuilder.Entity<Foo>().Property<string>("_t").HasElementName("T");
```

Note that, by default, discriminator properties in shadow state are called "Discriminator", so you may need to do this:

```c#
modelBuilder.Entity<Foo>().Property<string>("Discriminator").HasElementName("discriminator");
```

## Breaking changes in 8.3.0 / 9.0.0

Nullable properties configured with an alternative BSON representation either by the `[BsonRepresentation]` attribute or `HasBsonRepresentation()` fluent API were not being applied in previous versions. This has been fixed but you will remedy the discrepancy one of two ways:

### Continue to use the default representation

If it is not critical you use the alternative BSON representation you can do this by simply removing the configuration from your application before it starts.

or

### Update affected elements to new representation

As part of your upgrade process you can use the [updateMany](https://www.mongodb.com/docs/manual/reference/method/db.collection.updateMany/) method per affected MongoDB collection to rewrite any affected nullable properties/elements into the desired BSON representation using the `$convert`  operation.

An example of converting a `dateOfBirth` element in a collection named `people` from a BSON `date` into a BSON `int` representation would look like this:

```js
db.people.updateMany(
   { dateOfBirth: { $type: "date" } },
   [
      {
         $set: {
            dateOfBirth: {
               $convert: {
                  input: "$dateOfBirth",
                  to: "int",
                  onNull: null
               }
            }
         }
      }
   ]
)
```

## Breaking changes in 8.2.0

No explicit breaking changes are intended in this EF Core Provider release but the underlying [MongoDB.Driver has many breaking changes in the 3.0 release](https://www.mongodb.com/docs/drivers/csharp/v3.0/upgrade/v3/#version-3.0-breaking-changes). If you are using the MongoDB C# Driver explicitly you will likely be affected there and even if not you should ensure compatibilty with your application and data.

## Breaking changes in 8.1.0

This release sees a number of breaking changes deemed necessary to implement the new features and provide for a robust provider experience. They are:

- MongoDB transactions are now required by default
- Guid binary format is changing
- CreateDatabase recommended at start-up
- IMongoClientWrapper interface changes
- Convention tweaks

Please see the following sections for more details.

### MongoDB transactions are now required by default

The MongoDB EF Core Provider 8.1.0 introduces optimistic concurrency support and automatic transactions inside `SaveChanges` and `SaveChangesAsync` to ensure all changes commit together or rollback together as part of the "unit of work" philosophy of Entity Framework Core.

To ensure data integrity transactions are enabled by default in 8.1.0 which means a MongoDB server configuration that supports transactions is required.

If you are already running MongoDB 5.0 or above in load balanced, sharded, or replica set configurations you should be unaffected by this change.

If, however, you are running MongoDB Server:

- With a version prior to 5.0 you will need to upgrade, this provider is not supported with MongoDB versions prior to 5.0
- In standalone mode (perhaps for local development) you can reconfigure your standalone server to a single-instance replica set
- In a container environment switch to a single-instance replica set container if one is available

To reconfigure a standalone server please follow the [Convert a Standalone MongoDB to a Replica Set guide](https://www.mongodb.com/docs/manual/tutorial/convert-standalone-to-replica-set/).

Alternatively, if you are absolutely sure you do not wish to use transactions, (and therefore not use optimistic concurrency) then you can disable automatic transactions inside `SaveChanges` and `SaveChangesAsync` by setting `Database.AutoTransactionBehavior = AutoTransactionBehavior.Never` on your `DbContext` subclass as part of the setup.

### Guid binary format is changing

The default version for Guid storage in the MongoDB .NET/C# Driver and in prior versions of EF Core Provider is the `CSharpLegacy` binary format which has a number of issues when being read by different drivers. To alleviate this problem we are switching to the `Standard` format which does not suffer from these problems.

If your database exists specifically for your EF Core provider application and has data already in use we recommend you write a script to convert the Guids from the `CSharpLegacy` to `Standard` format. If your database is already using Guids and is shared with other non-EF Core Provider applications we recommend you switch them all to the `Standard` Guid format and not rely on any other kind of binary serialization format to avoid such incompatibilities.

Please also note that because the EF Core Provider relies on the MongoDB .NET/C# Driver to perform the low-level operations that the `BsonDefaults.GuidRepresentationMode` will be set to `GuidRepresentationMode.V3` when using the new 8.1.0 or later versions of this provider. Using the MongoDB C# Driver in your application at the same time must also use this mode.

### CreateDatabase recommended at start-up

Previous versions of this provider did not actually create either the database or collections inside `CreateDatabase` or `CreateDatabaseAsync` and instead left them to be implicitly created as documents were written.

With the move to transactional `SaveChanges` this is no longer recommended as it may cause snapshot issues in some server configurations.

Instead it is recommended you call `EnsureCreated` or `EnsureCreatedAsync` during your application start-up. This will call `CreateDatabase` (even if it already exists) which will create any missing expected collections based on the configured metadata for your `DbContext` subclass. This will not affect any existing collections or data and is recommended to avoid a `SaveChanges` or `SaveChangesAsync` operation from causing schema changes during a transaction which can result in snapshot exceptions on some configurations.

### IMongoClientWrapper interface changes

Transactions and database creation work has meant that the `IMongoClientWrapper` interface has changed. It is not recommended you implement this interface yourself as it exists solely to provide EF service registration for the concrete implementation `MongoClientWrapper` class.

### Convention tweaks

- The previously undocumented `CamelCaseElementNameConvention` was incorrectly using the class name and not the property name
- Some other conventions were not sealed and had virtual methods that made no sense, these have been corrected
- Some conventions took unnecessary constructor arguments for unneeded dependencies, these have been removed


