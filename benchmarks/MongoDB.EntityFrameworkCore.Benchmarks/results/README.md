# Benchmark results

Each run of the benchmark suites is recorded here so a later run knows exactly what it is being compared with.

## Convention

One folder per run, named `YYYY-MM-DD-<ef>-<runtime>-<what>` (for example `2026-12-09-ef10-dotnet10-full-run`):

- `README.md` — what was compared and exactly what ran. It must give: the provider commit (and any local change on top of it);
  the configuration, runtime and **build SDK**; EF Core, MongoDB.Driver and BenchmarkDotNet versions; hardware and OS; the
  MongoDB server image **digest** and server version; the BenchmarkDotNet job settings; which suites ran, the commands, and the
  run time; whether the machine was idle. State the EF version and runtime from what was actually loaded (the `[Host]` line
  in the log), not from what was intended.
- `raw/` — the `-report.csv` and `-report-github.md` files BenchmarkDotNet wrote, unedited.
- `tables.md` — generated from `raw/` with `make-tables.py` (usage in its header).

Reading results:

- Compare configs **within** a run. Compare times **across** runs only when the CPU and server image match; allocations are
  deterministic and compare across machines.
- A time difference smaller than the run-to-run spread of the `DriverOnly` floor is noise. Say what that spread was.
- If something about a run differs from the previous one (runtime, EF version, server image, benchmark code), say so in the
  README rather than leaving the reader to find it.

## Runs

- `2026-12-09-ef10-dotnet10-full-run/` — all four suites, EF10 / .NET 10, Threadripper PRO 5975WX, `mongodb-atlas-local:8`
  (MongoDB 8.3.11).

Earlier results, from before this convention, are single files. Their machine and setup are in each file's header:
`2026-06-23-query-conformance-baseline.md`, `perf-baseline.md`, `2026-10-14-driverlinq-vs-native.md` (Apple M4 Max),
`2026-10-14-native-perf-profile.md`, `2026-10-14-benchmark-gaps-fixed.md` (Threadripper PRO 5975WX, extended suite only).
