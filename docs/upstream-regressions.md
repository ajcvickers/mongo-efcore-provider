# Regressions to fix upstream

The fork has many more tests than upstream. This file records regressions that those tests find and that also affect
`mongodb/mongo-efcore-provider`, so they can be fixed there. Add to it after each upstream sync (`FORK-WORKFLOW.md` §4.2).

For each failure after a sync: check that `release` without the merge passes, find the cause, and then check whether
unmodified `upstream/main` has the same problem.

## Open

| Found | Regression | Fork issue | Upstream |
|---|---|---|---|
| 2026-11-27 (known on EF11 since 2026-11-06) | On .NET 11, `SaveChanges` throws for most `decimal` values mapped to `BsonType.Double` | #24 | no upstream report recorded |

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
