---
area: Serialization & ChangeTracking
scope: ["src/MongoDB.EntityFrameworkCore/Serializers/**", "src/MongoDB.EntityFrameworkCore/ChangeTracking/**"]
reviewer-agent: serialization-reviewer
adjacent-areas: [Storage (ValueConversion), Metadata, Query, "C# driver BSON serializer registry"]
---

# Serialization & ChangeTracking — AGENTS.md

`Serializers/` bridges EF metadata to the driver's `IBsonSerializer<T>` (`BsonSerializerFactory` is the entry
point; `EntitySerializer<T>`, `ValueConverterSerializer<,>`, `MongoEFDiscriminator`). `ChangeTracking/` holds
`ValueComparer<T>`s for collections and string-keyed dictionaries where BCL defaults don't work. Value converters
themselves live in Storage/ValueConversion.

## Invariants

- **Query and others get serializers only from `BsonSerializerFactory`** (never instantiate). It composes driver
  serializers: never call `BsonSerializer.RegisterSerializer(...)` (no mutating global driver state).
  Don't invent serializers the driver already covers.
- **Class-map fallthrough** (`CreateTypeSerializer` for concrete classes/non-primitive structs: DTOs, anonymous
  types): builds an independent, cached `BsonClassMap` unless the application already registered one. Never use
  `BsonClassMap.LookupClassMap` for an unregistered type: it freezes a map in the driver's global registry and a
  later application `RegisterClassMap<T>` would throw. The factory has no model, so it can't reject EF entity types:
  callers must use `GetEntitySerializer` for those. Tuples (`ITuple`) throw `NotSupportedException`.
  **A class map's members that are POCOs get the factory's serializer too** (`UseOwnSerializersForClassMapMembers`, also
  through `Nullable<>`, arrays, `List<>`-like collections and string-keyed dictionary values), not the driver registry's, whose
  last-resort fallback registers a global class map. A member keeps the driver's own serializer when it has `[BsonSerializer]`,
  is `object`/`BsonValue`/an enum/an interface, or is a type under construction (a recursive POCO is left to the registry).
  Known limit: a serializer an application registered with `BsonSerializer.RegisterSerializer` for such a nested POCO is no
  longer consulted there (a registered class map and the attribute still are). `CreateTupleSerializer` builds tuple
  serializers from factory item serializers for a needle of tuples; the registry is never asked for one.
- **Converter vs comparer vs serializer**: a `ValueConverter` is a pure model↔provider transform, a `ValueComparer`
  is equality/snapshot semantics, `ValueConverterSerializer` runs the converter at BSON time. Don't mix them.
- **`ValueConverterSerializer` rejects `TActual = Nullable<>`** — wrap the storage type in `NullableSerializer<>`
  outside the converter.
- **`Mongo:BsonRepresentation` is applied via `ApplyBsonRepresentation`**, recursing through `INullableSerializer`.
- **Only string dictionary keys and rank-1 arrays** are supported (the factory throws otherwise).
- **Entity serializers are cached per `IReadOnlyEntityType`**; mutating annotations after one is built leaves it
  stale (a trap for tests that build models on the fly).
- **Complex type serializers (`ComplexTypeSerializer<T>`) are cached per `IReadOnlyComplexType`, not CLR type**: one
  CLR type used at two paths is two complex types with their own element names. They exist for member lookup
  (`TryGetMemberSerializationInfo`, so driver-LINQ and the native renderer agree on paths); `Serialize` writes null but
  THROWS for a non-null value (never match a complex value by example) and `Deserialize` is not implemented.
  Writing is `Storage/ComplexValueWriter`; reading is the Query materialization builder.
- **Comparer signatures differ between EF8/EF9 and EF10** (`StringDictionaryComparer` has `#if` variants); new
  comparer work must compile on all three.
