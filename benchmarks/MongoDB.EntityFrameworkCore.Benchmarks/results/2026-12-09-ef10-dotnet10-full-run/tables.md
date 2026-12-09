# Tables

Generated from the BenchmarkDotNet CSVs in `raw/` (Mean and Allocated only; the CSVs have the error, deviation and GC columns).

## Headline (N = 10,000)

| Shape | Config | Mean | Allocated |
|---|---|---:|---:|
| WhereToList | DriverOnly | 11.10 ms | 1,590 KB |
| WhereToList | EF_DriverLinq | 13.41 ms | 3,945 KB |
| WhereToList | EF_Native | 11.26 ms | 814 KB |
| WholeEntityToList | DriverOnly | 21.12 ms | 3,132 KB |
| WholeEntityToList | EF_DriverLinq_NoTracking | 30.71 ms | 7,827 KB |
| WholeEntityToList | EF_DriverLinq_Tracked | 46.25 ms | 12.4 MB |
| WholeEntityToList | EF_Native_NoTracking | 17.27 ms | 1,576 KB |
| WholeEntityToList | EF_Native_Tracked | 32.76 ms | 7,364 KB |
| OrderByTake | DriverOnly | 4.79 ms | 63 KB |
| OrderByTake | EF_DriverLinq | 4.96 ms | 121 KB |
| OrderByTake | EF_Native | 5.02 ms | 47 KB |
| ReferenceInclude | DriverOnly | 65.05 ms | 7,331 KB |
| ReferenceInclude | EF_DriverLinq | 140.25 ms | 8,470 KB |
| ReferenceInclude | EF_Native | 54.68 ms | 1,964 KB |
| WhereToList | DriverOnly_Async | 12.22 ms | 1,510 KB |
| WhereToList | EF_Native_Async | 11.34 ms | 814 KB |
| WholeEntityToList | DriverOnly_Async | 20.71 ms | 2,964 KB |
| WholeEntityToList | EF_Native_NoTracking_Async | 16.64 ms | 1,576 KB |
| ReferenceInclude | EF_Native_Async | 54.70 ms | 1,964 KB |

## Single result

| Shape | Config | Mean | Allocated |
|---|---|---:|---:|
| FirstById | DriverOnly | 719 µs | 29 KB |
| FirstById | EF_DriverLinq | 806 µs | 46 KB |
| FirstById | EF_Native | 710 µs | 32 KB |
| FirstById | EF_DriverLinq_Tracked | 784 µs | 46 KB |
| FirstById | EF_Native_Tracked | 714 µs | 32 KB |
| SingleById | DriverOnly | 753 µs | 29 KB |
| SingleById | EF_DriverLinq | 865 µs | 47 KB |
| SingleById | EF_Native | 718 µs | 32 KB |
| FirstOrDefaultWhere | DriverOnly | 729 µs | 28 KB |
| FirstOrDefaultWhere | EF_DriverLinq | 792 µs | 44 KB |
| FirstOrDefaultWhere | EF_Native | 742 µs | 32 KB |
| Take1ToList | DriverOnly | 717 µs | 30 KB |
| Take1ToList | EF_DriverLinq | 803 µs | 45 KB |
| Take1ToList | EF_Native | 730 µs | 33 KB |

## Extended (ACCOUNT_N=200, ORDER_N=10,000, WIDE_N=5,000)

| Shape | Config | Mean | Allocated |
|---|---|---:|---:|
| ComplexQuery | DriverOnly | 52.68 ms | 6,113 KB |
| ComplexQuery | EF_DriverLinq | 75.56 ms | 17.6 MB |
| ComplexQuery | EF_Native | 39.52 ms | 3,512 KB |
| WideWholeEntity | DriverOnly | 479.17 ms | 63.8 MB |
| WideWholeEntity | EF_DriverLinq | 881.03 ms | 347.6 MB |
| WideWholeEntity | EF_Native | 420.64 ms | 26.9 MB |
| NestedWholeEntity | DriverOnly | 182.90 ms | 37.9 MB |
| NestedWholeEntity | EF_DriverLinq | 360.93 ms | 111.5 MB |
| NestedWholeEntity | EF_Native | 138.07 ms | 21.3 MB |
| MediumWholeEntity | DriverOnly | 122.62 ms | 14.1 MB |
| MediumWholeEntity | EF_DriverLinq | 249.46 ms | 73.9 MB |
| MediumWholeEntity | EF_Native | 94.43 ms | 6,287 KB |

## Query shapes (64 shapes x 3 configs, N = 10,000)

"Native/DL" is EF_Native divided by EF_DriverLinq (below 1 means native is faster or smaller). Shapes are in the order of the catalogue in `QueryShapeBenchmarks.cs`.

| Tier | Shape | DriverOnly | EF_DriverLinq | EF_Native | Native/DL time | Native/DL alloc |
|---|---|---:|---:|---:|---:|---:|
| scalar | CountAll | 3.32 ms / 24 KB | 3.19 ms / 33 KB | 3.46 ms / 29 KB | 1.08 | 0.86 |
| scalar | CountWhere | 5.46 ms / 29 KB | 5.22 ms / 44 KB | 4.68 ms / 31 KB | 0.90 | 0.71 |
| scalar | AnyMatch | 3.93 ms / 27 KB | 5.00 ms / 43 KB | 4.54 ms / 31 KB | 0.91 | 0.74 |
| scalar | SumRate | 3.86 ms / 27 KB | 3.96 ms / 39 KB | 3.82 ms / 30 KB | 0.97 | 0.77 |
| scalar | MaxCount | 8.45 ms / 28 KB | 8.62 ms / 40 KB | 8.35 ms / 31 KB | 0.97 | 0.79 |
| scalar | AverageWhere | 5.01 ms / 33 KB | 4.85 ms / 45 KB | 4.63 ms / 32 KB | 0.95 | 0.71 |
| filter | FilterEquals | 4.18 ms / 26 KB | 4.27 ms / 42 KB | 4.03 ms / 31 KB | 0.94 | 0.75 |
| filter | FilterRange | 6.49 ms / 192 KB | 6.96 ms / 444 KB | 6.45 ms / 116 KB | 0.93 | 0.26 |
| filter | FilterPrefix | 7.41 ms / 75 KB | 7.43 ms / 142 KB | 6.90 ms / 63 KB | 0.93 | 0.44 |
| filter | FilterContains | 7.06 ms / 127 KB | 7.41 ms / 275 KB | 7.26 ms / 89 KB | 0.98 | 0.32 |
| filter | FilterInList | 6.67 ms / 129 KB | 7.30 ms / 237 KB | 6.53 ms / 78 KB | 0.90 | 0.33 |
| projection | ProjectScalar | 12.24 ms / 614 KB | 12.94 ms / 625 KB | 12.39 ms / 435 KB | 0.96 | 0.70 |
| projection | ProjectPair | 32.19 ms / 6,676 KB | 33.49 ms / 6,704 KB | 18.20 ms / 2,120 KB | 0.54 | 0.32 |
| projection | ProjectComputed | 34.04 ms / 6,844 KB | 34.71 ms / 6,880 KB | 22.03 ms / 2,252 KB | 0.63 | 0.33 |
| projection | ProjectDto | 30.29 ms / 5,689 KB | 30.51 ms / 5,715 KB | 19.43 ms / 2,459 KB | 0.64 | 0.43 |
| projection | MediumProjectFew | 38.33 ms / 6,995 KB | 37.88 ms / 7,026 KB | 23.04 ms / 2,122 KB | 0.61 | 0.30 |
| projection | MediumFilterProject | 15.57 ms / 1,848 KB | 15.74 ms / 1,845 KB | 12.11 ms / 664 KB | 0.77 | 0.36 |
| shaping | TopTen | 5.62 ms / 37 KB | 6.30 ms / 56 KB | 6.16 ms / 35 KB | 0.98 | 0.61 |
| shaping | DeepPage | 5.59 ms / 50 KB | 5.80 ms / 78 KB | 5.56 ms / 42 KB | 0.96 | 0.53 |
| shaping | Distinct | 7.47 ms / 39 KB | 7.68 ms / 53 KB | 4.83 ms / 40 KB | 0.63 | 0.75 |
| shaping | ConcatFilters | 10.24 ms / 100 KB | 10.00 ms / 122 KB | 9.76 ms / 82 KB | 0.98 | 0.68 |
| grouping | GroupByCount | 7.16 ms / 97 KB | 7.14 ms / 118 KB | 5.70 ms / 39 KB | 0.80 | 0.33 |
| grouping | GroupByOwned | 11.49 ms / 127 KB | 11.56 ms / 157 KB | 10.15 ms / 48 KB | 0.88 | 0.31 |
| grouping | GroupByTopThree | 9.63 ms / 101 KB | 10.10 ms / 135 KB | 8.76 ms / 41 KB | 0.87 | 0.31 |
| grouping | GroupByThousandKeys | 11.70 ms / 700 KB | 11.50 ms / 719 KB | 8.89 ms / 129 KB | 0.77 | 0.18 |
| grouping | GroupByUniqueKey | 46.30 ms / 6,398 KB | 47.69 ms / 6,437 KB | 33.82 ms / 1,400 KB | 0.71 | 0.22 |
| grouping | GroupByCompositeKey | 8.98 ms / 214 KB | 9.42 ms / 276 KB | 7.29 ms / 56 KB | 0.77 | 0.20 |
| grouping | GroupByManyAccumulators | 11.32 ms / 138 KB | 11.43 ms / 176 KB | 9.70 ms / 46 KB | 0.85 | 0.26 |
| grouping | GroupByFiltered | 6.40 ms / 115 KB | 7.08 ms / 134 KB | 5.92 ms / 44 KB | 0.84 | 0.32 |
| grouping | GroupByHaving | 12.13 ms / 418 KB | 12.54 ms / 428 KB | 12.65 ms / 114 KB | 1.01 | 0.27 |
| grouping | GroupByOwnedHighCardinality | 17.66 ms / 1,303 KB | 17.55 ms / 1,323 KB | 14.90 ms / 200 KB | 0.85 | 0.15 |
| grouping | GroupByJoinedKey | 153.84 ms / 330 KB | 157.75 ms / 370 KB | 67.89 ms / 57 KB | 0.43 | 0.15 |
| grouping | GroupByThenOrderPage | 11.77 ms / 181 KB | 12.05 ms / 219 KB | 10.50 ms / 58 KB | 0.87 | 0.27 |
| grouping | GroupByWithElementList | 7.88 ms / 225 KB | 8.51 ms / 266 KB | 6.71 ms / 184 KB | 0.79 | 0.69 |
| owned | OwnedFilter | 52.81 ms / 9,717 KB | 115.80 ms / 27.9 MB | 42.97 ms / 5,489 KB | 0.37 | 0.19 |
| owned | OwnedProject | 42.09 ms / 7,144 KB | 44.70 ms / 7,182 KB | 27.03 ms / 2,583 KB | 0.60 | 0.36 |
| owned | CollectionAny | 25.29 ms / 3,907 KB | 39.62 ms / 11.2 MB | 21.59 ms / 2,209 KB | 0.54 | 0.19 |
| owned | CollectionCount | 33.31 ms / 6,594 KB | 33.95 ms / 6,634 KB | 19.39 ms / 1,858 KB | 0.57 | 0.28 |
| owned | NestedCollectionAny | 19.66 ms / 1,980 KB | 24.23 ms / 5,807 KB | 17.83 ms / 1,131 KB | 0.74 | 0.19 |
| owned | FilterSortPageProject | 11.48 ms / 167 KB | 11.71 ms / 188 KB | 10.72 ms / 68 KB | 0.92 | 0.36 |
| nonscalar | ProjectOwnedReference | 64.25 ms / 9,525 KB | 251.57 ms / 57.0 MB | 42.12 ms / 4,474 KB | 0.17 | 0.08 |
| nonscalar | ProjectOwnedCollection | 219.75 ms / 37.4 MB | 442.59 ms / 107.6 MB | 175.13 ms / 18.8 MB | 0.40 | 0.17 |
| nonscalar | ProjectOwnedCollectionSelect | 52.41 ms / 8,629 KB | 407.79 ms / 109.7 MB | 53.07 ms / 4,419 KB | 0.13 | 0.04 |
| nonscalar | ProjectNestedConstruction | 55.99 ms / 12.0 MB | 56.73 ms / 12.1 MB | 26.86 ms / 2,818 KB | 0.47 | 0.23 |
| nonscalar | ProjectWholeEntityAndScalar | 53.01 ms / 8,713 KB | 39.38 ms / 8,144 KB | 32.04 ms / 2,414 KB | 0.81 | 0.30 |
| nonscalar | ProjectWholeEntityAndScalarTracked | 51.39 ms / 8,713 KB | 56.48 ms / 12.7 MB | 49.52 ms / 7,967 KB | 0.88 | 0.61 |
| nonscalar | ProjectJoinedEntityTracked | 80.14 ms / 7,332 KB | 152.30 ms / 8,540 KB | 83.20 ms / 3,586 KB | 0.55 | 0.42 |
| nonscalar | ProjectCtorWrappedEntity | 22.80 ms / 3,445 KB | 33.01 ms / 8,064 KB | 19.07 ms / 1,813 KB | 0.58 | 0.22 |
| nonscalar | ProjectCtorWrappedEntityTracked | 23.34 ms / 3,445 KB | 49.65 ms / 12.7 MB | 34.59 ms / 7,601 KB | 0.70 | 0.59 |
| nonscalar | ProjectJoinedEntity | 72.83 ms / 7,332 KB | 148.02 ms / 8,237 KB | 84.20 ms / 2,248 KB | 0.57 | 0.27 |
| nonscalar | ProjectCorrelatedMax | 21.96 ms / 47 KB | 23.36 ms / 178 KB | 21.45 ms / 55 KB | 0.92 | 0.31 |
| relations | IncludeFiltered | 67.41 ms / 10.8 MB | 149.77 ms / 29.2 MB | 57.25 ms / 5,818 KB | 0.38 | 0.19 |
| relations | NavigationProject | 76.82 ms / 7,332 KB | 162.00 ms / 6,631 KB | 76.52 ms / 1,856 KB | 0.47 | 0.28 |
| relations | ExplicitJoin | 161.90 ms / 6,886 KB | 149.38 ms / 6,868 KB | 74.72 ms / 2,326 KB | 0.50 | 0.34 |
| includes | CollectionInclude | 33.25 ms / 3,107 KB | 38.62 ms / 8,278 KB | 29.84 ms / 1,730 KB | 0.77 | 0.21 |
| includes | CollectionIncludeTracked | 31.62 ms / 3,107 KB | 85.42 ms / 17.0 MB | 67.25 ms / 12.3 MB | 0.79 | 0.72 |
| includes | CollectionIncludeFiltered | 17.20 ms / 1,571 KB | 20.27 ms / 4,171 KB | 16.45 ms / 883 KB | 0.81 | 0.21 |
| includes | ThenInclude | 165.98 ms / 8,641 KB | 172.55 ms / 12.1 MB | 163.22 ms / 2,586 KB | 0.95 | 0.21 |
| includes | MultipleReferenceIncludes | 157.32 ms / 13.9 MB | 315.24 ms / 17.2 MB | 136.25 ms / 4,464 KB | 0.43 | 0.25 |
| includes | ReferenceIncludeTracked | 86.40 ms / 8,653 KB | 207.12 ms / 20.8 MB | 128.19 ms / 15.2 MB | 0.62 | 0.73 |
| includes | IncludePaged | 13.35 ms / 121 KB | 13.51 ms / 199 KB | 12.55 ms / 63 KB | 0.93 | 0.32 |
| includes | CollectionCountProject | 20.00 ms / 46 KB | 22.46 ms / 165 KB | 20.43 ms / 54 KB | 0.91 | 0.33 |
| tracking | SelectiveUntracked | 6.84 ms / 334 KB | 7.25 ms / 813 KB | 6.54 ms / 183 KB | 0.90 | 0.22 |
| tracking | SelectiveTracked | 8.03 ms / 335 KB | 9.32 ms / 1,310 KB | 8.37 ms / 761 KB | 0.90 | 0.58 |

Cells are `Mean / Allocated`.

### Shapes summary

- Time, EF_Native / EF_DriverLinq: median 0.80, min 0.13, max 1.08. Faster by more than 5% in 54 shapes, within +/-5% in 9, slower by more than 5% in 1.
- Allocated, EF_Native / EF_DriverLinq: median 0.32; native allocates more in 0 shapes.
