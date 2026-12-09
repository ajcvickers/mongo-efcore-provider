# 2026-12-09 — full run: DriverOnly vs EF_DriverLinq vs EF_Native, EF Core 10 on .NET 10

All four suites (headline, single-result, extended, query shapes), 237 benchmark cases, in one sitting. **This is an EF10 /
.NET 10 run.** It is not an EF11 run: the benchmark project has only `Debug EF10` / `Release EF10` configurations and targets
`net10.0`.

## What was compared

Three configurations, over the same documents and the same driver client in every case:

| Config | What it is |
|---|---|
| `DriverOnly` | The same query written directly against the MongoDB C# driver. The floor; no EF Core. |
| `EF_DriverLinq` | The provider with `UseQueryProvider(MongoQueryProvider.DriverLinq)`, the default query path of released versions. |
| `EF_Native` | The provider with `UseQueryProvider(MongoQueryProvider.Native)`. |

EF contexts come from a context pool (`BenchmarkContexts.Pool`), as with `AddDbContextPool`. Every shape in the shapes suite is
checked at setup to return the same number from all three configs before anything is timed.

## Exactly what ran

| | |
|---|---|
| Code | Provider `main` at `a7be50f7`, plus one benchmark-only commit (`a6b87807`, seed the shapes suite once per process). The measured binary was built from the same change as local commit `ce95bf97`. The provider source is untouched by it. |
| Configuration | `Release EF10` |
| Runtime | .NET 10.0.15 (X64 RyuJIT x86-64-v3) |
| Build SDK | 11.0.100-rc.3.26522.148. This is the newest SDK installed, so it compiled the code, but the code ran on the .NET 10 runtime. |
| Packages | Microsoft.EntityFrameworkCore 10.0.15, MongoDB.Driver 3.14.1, BenchmarkDotNet 0.15.8 |
| BenchmarkDotNet | `InProcessEmitToolchain`, 3 warmup / 10 iterations, `MemoryDiagnoser` |
| Hardware / OS | AMD Ryzen Threadripper PRO 5975WX (32 cores, 64 threads), Windows 11 10.0.26300.9974 |
| Server | `mongodb/mongodb-atlas-local:8` in Docker on the same machine: MongoDB 8.3.11, mongot 1.77.0, single-node replica set. Image `sha256:b43fdb7ebdeebb883fd856f06908654c72c175df6d43eda8cf1c8d0fb92dba37`, built 2026-10-13. A fresh container for this run, removed afterwards. |
| Connection | `MONGODB_URI=mongodb://localhost:27099/?directConnection=true` |
| Machine state | Left idle for the run by request. Background load was not measured. |
| Run time | headline 4m49s, single 3m43s, extended 4m48s, shapes 41m39s (about 55 minutes) |

Data sizes are the ones in the benchmark classes: N = 10,000 for headline, single and shapes; ACCOUNT_N = 200, ORDER_N = 10,000,
WIDE_N = 5,000 for extended.

## How it was run

From an empty working directory (BenchmarkDotNet writes `BenchmarkDotNet.Artifacts/` into it), with the container up and
`MONGODB_URI` set:

```
dotnet build benchmarks/MongoDB.EntityFrameworkCore.Benchmarks -c "Release EF10"
docker run -d --name <your own container name> -p 27099:27017 mongodb/mongodb-atlas-local:8
DLL="<repo>/benchmarks/MongoDB.EntityFrameworkCore.Benchmarks/bin/Release EF10/net10.0/MongoDB.EntityFrameworkCore.Benchmarks.dll"
dotnet "$DLL"             --filter "*"     # headline
dotnet "$DLL" --single    --filter "*"
dotnet "$DLL" --extended  --filter "*"
dotnet "$DLL" --shapes    --filter "*"
```

Run the suites one at a time. `raw/` holds the `-report.csv` and `-report-github.md` files from each suite's
`BenchmarkDotNet.Artifacts/results/`. `tables.md` is generated from the CSVs with `../make-tables.py`.

## Results

Full tables are in [tables.md](tables.md). Within one run the ratios are meaningful; compare absolute times across runs only
when the machine and server image match.

**Shapes (64 shapes), EF_Native against EF_DriverLinq.** Median time ratio 0.80 (min 0.13, max 1.08). Native is faster by more
than 5% in 54 shapes, within 5% in 9 and slower in 1 (`CountAll`, 3.46 ms against 3.19 ms). Allocation ratio median 0.32;
native allocates less in every shape. Largest time gains: two projection shapes (0.13x, 0.17x), `OwnedFilter` (0.37x),
`IncludeFiltered` (0.38x).

**Headline.**

| Shape | DriverOnly | EF_DriverLinq | EF_Native |
|---|---:|---:|---:|
| WhereToList | 11.10 ms | 13.41 ms | 11.26 ms |
| WholeEntityToList (no tracking) | 21.12 ms | 30.71 ms | 17.27 ms |
| OrderByTake | 4.79 ms | 4.96 ms | 5.02 ms |
| ReferenceInclude | 65.05 ms | 140.25 ms | 54.68 ms |

**Extended.** Native is faster than driver LINQ on all four shapes, and its mean is also below the DriverOnly mean in this run
(`ComplexQuery` 39.5 ms against 52.7 ms, `WideWholeEntity` 420.6 ms against 479.2 ms). DriverOnly has a wide spread here (`MediumWholeEntity` has a
standard deviation of 10 ms on a 123 ms mean, and its DriverOnly time moved up to 14% between runs, see below), so read that as "at the floor", not "faster than the driver".

**Single result.** All 14 cases are between 0.71 and 0.87 ms. EF_Native is within about 3% of DriverOnly in every pair
(`FirstById` 710 against 719 µs). EF_DriverLinq is 8-15% slower than DriverOnly, and its errors are large (the `SingleById`
error is 115 µs).

## Against earlier results

- `../2026-10-14-benchmark-gaps-fixed.md` was measured on the **same CPU** (extended suite only), so its "After" column is
  comparable in time as well as allocation. DriverOnly time differs by up to 14% between the two runs (`NestedWholeEntity` 161.0
  against 182.9 ms), so read time differences smaller than that as noise.

  | Shape | Config | 2026-10-14 | This run |
  |---|---|---:|---:|
  | ComplexQuery | EF_DriverLinq | 107.05 ms / 56.47 MB | 75.56 ms / 17.59 MB |
  | ComplexQuery | EF_Native | 52.52 ms / 11.28 MB | 39.52 ms / 3.43 MB |
  | ComplexQuery | DriverOnly | 49.15 ms / 5.97 MB | 52.68 ms / 5.97 MB |
  | WideWholeEntity | EF_DriverLinq | 1362.64 ms / 1342.17 MB | 881.03 ms / 347.57 MB |
  | WideWholeEntity | EF_Native | 450.84 ms / 104.28 MB | 420.64 ms / 26.89 MB |
  | WideWholeEntity | DriverOnly | 423.48 ms / 63.81 MB | 479.17 ms / 63.81 MB |
  | NestedWholeEntity | EF_DriverLinq | 435.29 ms / 347.68 MB | 360.93 ms / 111.52 MB |
  | NestedWholeEntity | EF_Native | 179.19 ms / 68.50 MB | 138.07 ms / 21.33 MB |
  | NestedWholeEntity | DriverOnly | 160.98 ms / 37.88 MB | 182.90 ms / 37.88 MB |

  DriverOnly allocations are identical, so the allocation drops in both EF configs are real. **The cause was not
  investigated**, and the EF_DriverLinq drop (for example 1342 MB to 348 MB) shows it is not specific to the native path. The
  benchmark classes were not diffed between the two dates.
- `../2026-10-14-driverlinq-vs-native.md` was measured on an Apple M4 Max, so its times are not comparable with this run.

## Caveats

- One run, 10 iterations per case. The per-case error and standard deviation are in `raw/*.csv`.
- Before `a6b87807` the shapes suite rebuilt its data for every case. It now builds it once per process, which does not change
  what is timed.
- BenchmarkDotNet prints an `Exceptions: 1` line for many cases. All 237 cases produced results, and every process exited 0.
