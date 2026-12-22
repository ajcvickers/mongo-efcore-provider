# Regressions to fix upstream

The fork has many more tests than upstream. This file records regressions that those tests find and that also affect
`mongodb/mongo-efcore-provider`, so they can be fixed there. Add to it after each upstream sync (`FORK-WORKFLOW.md` §4.2).

For each failure after a sync: check that `release` without the merge passes, find the cause, and then check whether
unmodified `upstream/main` has the same problem.

## Open

| Found | Regression | Fork issue | Upstream |
|---|---|---|---|
| 2026-11-27 (known on EF11 since 2026-11-06) | On .NET 11, `SaveChanges` throws for most `decimal` values mapped to `BsonType.Double` | #24 | no upstream report recorded |
| 2026-12-09 | Native translator: a `Convert.ChangeType` round-trip check in `BsonValueSerializer.Coerce` refuses every enum value coerced to a number (`Value of type 'Taste' cannot be converted to 'Int32' without loss`) | #139 (fixed in the sync branch) | not reported upstream yet; `upstream/main` @ `a7be50f7` has the same code, not run there |

### `decimal` stored as `Double` on .NET 11

- **Symptom:** a `decimal` property with `HasBsonRepresentation(BsonType.Double)` throws `MongoDB.Bson.TruncationException`
  on `SaveChanges` unless a `double` holds the value exactly. `456.78m` fails and `456.75m` saves. The same values save on
  .NET 10.
- **Cause:** .NET 11 made the `double` to `decimal` conversion exact, so the driver's lossless check in
  `RepresentationConverter.ToDouble` fails. It happens with the driver alone, on 3.13.0 and 3.14.1.
- **Who is affected:** anything running on a .NET 11 runtime, including the `net8.0` and `net10.0` provider assemblies.
- **Confirmed on upstream:** the test below passes (that is, the save throws) on `upstream/main` at `99c881ab`, on EF8 and
  EF10, checked with the .NET 11 RC 3 runtime. EF9 was not run there.
- **Why upstream's tests don't show it:** when its test projects moved to .NET 11 (EF-486, `8c6eff0f`), the shared
  encryption sample value changed from `456.78m` to `456.75m`.
- **Test:** `Decimal_with_Double_storage_rejects_a_value_a_double_cannot_hold_exactly` in
  `tests/MongoDB.EntityFrameworkCore.FunctionalTests/Mapping/BsonRepresentationTests.cs`. It asserts today's failure, so
  it fails once the problem is fixed.
- **Fix:** not decided; the options are in #24 (a driver change, or a provider serializer that rounds).

## Checked and not upstream regressions

- **2026-11-27, sync to `99c881ab`:** `Non_nullable_property_through_optional_navigation` failed on EF8-EF10. Only the
  fork was affected. Its override runs EF's base test, which expects .NET 10's wording of the nullable-value exception,
  and the test projects now run on .NET 11. Upstream's override of that test expects a `MongoCommandException` instead.

### Enum parameter coerced to its underlying number (native translator)

- **Symptom:** `AdHocMiscellaneousQueryMongoTest.Comparing_enum_casted_to_byte_with_int_parameter` threw `InvalidCastException`:
  "Value of type 'Taste' cannot be converted to 'Int32' without loss".
- **Cause:** upstream's `BsonValueSerializer.Coerce` now checks that a numeric conversion round-trips. `RoundTrips` converts the
  result back with `Convert.ChangeType(converted, original.GetType())`, which cannot convert a number to an enum type, so every enum
  original reported a loss.
- **Fix in the fork:** an enum original is compared as its underlying number (#139). `upstream/main` has the pre-fix code.

## Sync to `a7be50f7` (2026-12-09): fork tests that changed, and why

- **`GraphUpdatesMongoTest` / `ProxyGraphUpdatesMongoTest` alternate-key graphs (EF-X901):** upstream's join-strip guard in the bridge's
  `LeftJoin` visitor now throws "could not be translated" when a join chain has more joins than join-replacing lookups. Before, those joins
  were dropped silently and the tests passed, or failed later with a `NullReferenceException`. Not an upstream regression: the guard is a fix.
  The fork's tests now assert the translation failure.
- **Driver 3.14.1:** filters render as `{ "f" : { "$eq" : v } }` instead of `{ "f" : v }`, which changed MQL baselines across the spec and
  functional suites (rewritten with `EF_TEST_REWRITE_BASELINES=1`; some EF9/EF8 arms differ and carry `#if` arms). The driver also stopped
  rendering `EndsWith` with `$strLenCP`, so `Any_with_string_operators_on_element_leaves` no longer expects a server error.
- **EF-495:** `SaveChanges` under an ambient `TransactionScope` is refused even with an explicit transaction open, so the fork's test that
  expected the write to be silently kept out of the scope now expects `NotSupportedException`.
- **`DriverLinq` is no longer the default query provider:** the unpinned Northwind and ComplexType suites ran under it (they now run under `NativeOnly`, and `IsDriverLinq` is true only in a diagnostic `DriverLinq` run). Tests it cannot run expect the failure
  only under `IsDriverLinq` (inventory: `docs/failing-spec-tests.md`, EF-X902-EF-X916), so the `NativeOnly` runs still run the base tests.
