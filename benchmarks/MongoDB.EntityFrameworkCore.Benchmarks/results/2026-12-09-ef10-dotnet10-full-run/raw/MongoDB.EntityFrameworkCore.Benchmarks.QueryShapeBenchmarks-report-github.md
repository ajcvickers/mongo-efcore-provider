```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.9974)
AMD Ryzen Threadripper PRO 5975WX 32-Cores 3.60GHz, 1 CPU, 64 logical and 32 physical cores
.NET SDK 11.0.100-rc.3.26522.148
  [Host] : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v3

Toolchain=InProcessEmitToolchain  IterationCount=10  WarmupCount=3  

```
| Method        | shape                | Mean       | Error      | StdDev     | Gen0      | Gen1      | Gen2      | Allocated    |
|-------------- |--------------------- |-----------:|-----------:|-----------:|----------:|----------:|----------:|-------------:|
| **DriverOnly**    | **AnyMatch**             |   **3.929 ms** |  **0.1330 ms** |  **0.0880 ms** |         **-** |         **-** |         **-** |     **27.48 KB** |
| EF_DriverLinq | AnyMatch             |   4.999 ms |  0.5920 ms |  0.3916 ms |         - |         - |         - |     42.52 KB |
| EF_Native     | AnyMatch             |   4.537 ms |  0.7513 ms |  0.4969 ms |         - |         - |         - |     31.26 KB |
| **DriverOnly**    | **AverageWhere**         |   **5.013 ms** |  **0.4065 ms** |  **0.2689 ms** |         **-** |         **-** |         **-** |     **32.82 KB** |
| EF_DriverLinq | AverageWhere         |   4.854 ms |  0.2624 ms |  0.1561 ms |         - |         - |         - |     45.37 KB |
| EF_Native     | AverageWhere         |   4.634 ms |  0.3217 ms |  0.1914 ms |         - |         - |         - |     32.41 KB |
| **DriverOnly**    | **CollectionAny**        |  **25.292 ms** |  **1.7278 ms** |  **1.1428 ms** |  **218.7500** |   **93.7500** |         **-** |   **3906.64 KB** |
| EF_DriverLinq | CollectionAny        |  39.621 ms |  1.0002 ms |  0.6615 ms |  642.8571 |  500.0000 |         - |  11491.33 KB |
| EF_Native     | CollectionAny        |  21.585 ms |  0.9496 ms |  0.6281 ms |  125.0000 |   62.5000 |         - |   2209.33 KB |
| **DriverOnly**    | **CollectionCount**      |  **33.313 ms** |  **3.7955 ms** |  **2.5105 ms** |  **375.0000** |   **62.5000** |         **-** |   **6594.49 KB** |
| EF_DriverLinq | CollectionCount      |  33.946 ms |  2.1465 ms |  1.2773 ms |  375.0000 |   62.5000 |         - |   6634.16 KB |
| EF_Native     | CollectionCount      |  19.392 ms |  0.3787 ms |  0.2505 ms |   93.7500 |   62.5000 |   31.2500 |   1857.96 KB |
| **DriverOnly**    | **Colle(...)oject [22]** |  **20.001 ms** |  **0.9047 ms** |  **0.5984 ms** |         **-** |         **-** |         **-** |     **46.05 KB** |
| EF_DriverLinq | Colle(...)oject [22] |  22.462 ms |  0.5324 ms |  0.3521 ms |         - |         - |         - |    165.03 KB |
| EF_Native     | Colle(...)oject [22] |  20.430 ms |  0.5922 ms |  0.3917 ms |         - |         - |         - |     53.97 KB |
| **DriverOnly**    | **CollectionInclude**    |  **33.254 ms** |  **1.1376 ms** |  **0.7524 ms** |  **187.5000** |   **62.5000** |         **-** |   **3106.98 KB** |
| EF_DriverLinq | CollectionInclude    |  38.617 ms |  1.3957 ms |  0.9231 ms |  500.0000 |  428.5714 |         - |   8277.68 KB |
| EF_Native     | CollectionInclude    |  29.839 ms |  0.9968 ms |  0.6593 ms |   93.7500 |   62.5000 |         - |   1729.75 KB |
| **DriverOnly**    | **Colle(...)tered [25]** |  **17.202 ms** |  **0.5893 ms** |  **0.3898 ms** |   **93.7500** |   **31.2500** |         **-** |   **1570.95 KB** |
| EF_DriverLinq | Colle(...)tered [25] |  20.265 ms |  0.4614 ms |  0.3052 ms |  250.0000 |  218.7500 |         - |   4170.74 KB |
| EF_Native     | Colle(...)tered [25] |  16.451 ms |  0.5207 ms |  0.3444 ms |   31.2500 |         - |         - |    883.29 KB |
| **DriverOnly**    | **Colle(...)acked [24]** |  **31.624 ms** |  **0.4959 ms** |  **0.2594 ms** |  **187.5000** |   **93.7500** |         **-** |   **3106.69 KB** |
| EF_DriverLinq | Colle(...)acked [24] |  85.422 ms |  3.5889 ms |  2.3738 ms | 1000.0000 |  714.2857 |  142.8571 |  17457.33 KB |
| EF_Native     | Colle(...)acked [24] |  67.255 ms |  3.2723 ms |  2.1644 ms |  750.0000 |  625.0000 |  125.0000 |  12580.72 KB |
| **DriverOnly**    | **ConcatFilters**        |  **10.244 ms** |  **0.1455 ms** |  **0.0866 ms** |         **-** |         **-** |         **-** |     **99.79 KB** |
| EF_DriverLinq | ConcatFilters        |  10.001 ms |  0.2329 ms |  0.1540 ms |         - |         - |         - |    121.86 KB |
| EF_Native     | ConcatFilters        |   9.757 ms |  0.9280 ms |  0.6138 ms |         - |         - |         - |     82.38 KB |
| **DriverOnly**    | **CountAll**             |   **3.319 ms** |  **0.4868 ms** |  **0.3220 ms** |         **-** |         **-** |         **-** |     **23.56 KB** |
| EF_DriverLinq | CountAll             |   3.195 ms |  0.3620 ms |  0.2394 ms |         - |         - |         - |     33.33 KB |
| EF_Native     | CountAll             |   3.460 ms |  0.2797 ms |  0.1850 ms |         - |         - |         - |     28.52 KB |
| **DriverOnly**    | **CountWhere**           |   **5.460 ms** |  **0.1154 ms** |  **0.0687 ms** |         **-** |         **-** |         **-** |     **29.07 KB** |
| EF_DriverLinq | CountWhere           |   5.219 ms |  0.4390 ms |  0.2904 ms |         - |         - |         - |     44.03 KB |
| EF_Native     | CountWhere           |   4.685 ms |  0.1684 ms |  0.1002 ms |         - |         - |         - |     31.44 KB |
| **DriverOnly**    | **DeepPage**             |   **5.590 ms** |  **0.2128 ms** |  **0.1408 ms** |         **-** |         **-** |         **-** |     **49.88 KB** |
| EF_DriverLinq | DeepPage             |   5.797 ms |  0.3517 ms |  0.2326 ms |         - |         - |         - |     78.06 KB |
| EF_Native     | DeepPage             |   5.558 ms |  0.1381 ms |  0.0914 ms |         - |         - |         - |     41.71 KB |
| **DriverOnly**    | **Distinct**             |   **7.472 ms** |  **0.4107 ms** |  **0.2444 ms** |         **-** |         **-** |         **-** |     **38.53 KB** |
| EF_DriverLinq | Distinct             |   7.677 ms |  0.4365 ms |  0.2887 ms |         - |         - |         - |     52.53 KB |
| EF_Native     | Distinct             |   4.828 ms |  0.2821 ms |  0.1866 ms |         - |         - |         - |     39.51 KB |
| **DriverOnly**    | **ExplicitJoin**         | **161.899 ms** |  **6.3139 ms** |  **4.1763 ms** |  **250.0000** |         **-** |         **-** |   **6886.06 KB** |
| EF_DriverLinq | ExplicitJoin         | 149.381 ms |  2.5536 ms |  1.5196 ms |  250.0000 |         - |         - |   6867.65 KB |
| EF_Native     | ExplicitJoin         |  74.719 ms |  0.7631 ms |  0.4541 ms |         - |         - |         - |   2326.14 KB |
| **DriverOnly**    | **FilterContains**       |   **7.056 ms** |  **0.1944 ms** |  **0.1286 ms** |         **-** |         **-** |         **-** |    **127.23 KB** |
| EF_DriverLinq | FilterContains       |   7.408 ms |  0.3106 ms |  0.2054 ms |   15.6250 |         - |         - |    274.72 KB |
| EF_Native     | FilterContains       |   7.263 ms |  0.5644 ms |  0.3733 ms |         - |         - |         - |     88.71 KB |
| **DriverOnly**    | **FilterEquals**         |   **4.185 ms** |  **0.3980 ms** |  **0.2632 ms** |         **-** |         **-** |         **-** |     **26.14 KB** |
| EF_DriverLinq | FilterEquals         |   4.272 ms |  0.2074 ms |  0.1372 ms |         - |         - |         - |     41.58 KB |
| EF_Native     | FilterEquals         |   4.027 ms |  0.2532 ms |  0.1507 ms |         - |         - |         - |     31.29 KB |
| **DriverOnly**    | **FilterInList**         |   **6.667 ms** |  **0.2672 ms** |  **0.1767 ms** |    **7.8125** |         **-** |         **-** |    **129.25 KB** |
| EF_DriverLinq | FilterInList         |   7.296 ms |  0.2091 ms |  0.1383 ms |    7.8125 |         - |         - |     236.7 KB |
| EF_Native     | FilterInList         |   6.531 ms |  0.2291 ms |  0.1515 ms |         - |         - |         - |     78.11 KB |
| **DriverOnly**    | **FilterPrefix**         |   **7.414 ms** |  **0.3579 ms** |  **0.2368 ms** |         **-** |         **-** |         **-** |     **74.85 KB** |
| EF_DriverLinq | FilterPrefix         |   7.434 ms |  0.2230 ms |  0.1475 ms |         - |         - |         - |    141.54 KB |
| EF_Native     | FilterPrefix         |   6.897 ms |  0.1346 ms |  0.0890 ms |         - |         - |         - |     62.74 KB |
| **DriverOnly**    | **FilterRange**          |   **6.491 ms** |  **0.2256 ms** |  **0.1492 ms** |    **7.8125** |         **-** |         **-** |    **191.73 KB** |
| EF_DriverLinq | FilterRange          |   6.964 ms |  0.1235 ms |  0.0735 ms |   23.4375 |    7.8125 |         - |    443.67 KB |
| EF_Native     | FilterRange          |   6.445 ms |  0.1977 ms |  0.1308 ms |         - |         - |         - |    115.67 KB |
| **DriverOnly**    | **Filte(...)oject [21]** |  **11.482 ms** |  **0.1322 ms** |  **0.0787 ms** |         **-** |         **-** |         **-** |    **166.99 KB** |
| EF_DriverLinq | Filte(...)oject [21] |  11.707 ms |  0.3155 ms |  0.2087 ms |         - |         - |         - |    188.39 KB |
| EF_Native     | Filte(...)oject [21] |  10.717 ms |  0.3120 ms |  0.2064 ms |         - |         - |         - |     68.03 KB |
| **DriverOnly**    | **GroupByCompositeKey**  |   **8.983 ms** |  **0.1444 ms** |  **0.0955 ms** |         **-** |         **-** |         **-** |    **213.74 KB** |
| EF_DriverLinq | GroupByCompositeKey  |   9.422 ms |  0.1824 ms |  0.1207 ms |   15.6250 |         - |         - |    276.45 KB |
| EF_Native     | GroupByCompositeKey  |   7.295 ms |  0.1895 ms |  0.1253 ms |         - |         - |         - |     55.84 KB |
| **DriverOnly**    | **GroupByCount**         |   **7.163 ms** |  **0.4312 ms** |  **0.2852 ms** |         **-** |         **-** |         **-** |     **96.73 KB** |
| EF_DriverLinq | GroupByCount         |   7.136 ms |  0.1437 ms |  0.0855 ms |         - |         - |         - |    118.34 KB |
| EF_Native     | GroupByCount         |   5.695 ms |  0.1939 ms |  0.1154 ms |         - |         - |         - |      38.7 KB |
| **DriverOnly**    | **GroupByFiltered**      |   **6.404 ms** |  **0.6268 ms** |  **0.3730 ms** |         **-** |         **-** |         **-** |    **115.28 KB** |
| EF_DriverLinq | GroupByFiltered      |   7.079 ms |  0.4226 ms |  0.2795 ms |    7.8125 |         - |         - |    134.31 KB |
| EF_Native     | GroupByFiltered      |   5.924 ms |  0.9108 ms |  0.6024 ms |         - |         - |         - |      43.6 KB |
| **DriverOnly**    | **GroupByHaving**        |  **12.126 ms** |  **0.2595 ms** |  **0.1544 ms** |   **15.6250** |         **-** |         **-** |    **417.67 KB** |
| EF_DriverLinq | GroupByHaving        |  12.545 ms |  0.3064 ms |  0.2027 ms |   15.6250 |         - |         - |    428.03 KB |
| EF_Native     | GroupByHaving        |  12.651 ms |  0.5028 ms |  0.3326 ms |         - |         - |         - |    113.55 KB |
| **DriverOnly**    | **GroupByJoinedKey**     | **153.841 ms** |  **4.4822 ms** |  **2.9647 ms** |         **-** |         **-** |         **-** |    **330.22 KB** |
| EF_DriverLinq | GroupByJoinedKey     | 157.755 ms |  3.7384 ms |  2.2247 ms |         - |         - |         - |    370.45 KB |
| EF_Native     | GroupByJoinedKey     |  67.892 ms |  1.9012 ms |  1.2575 ms |         - |         - |         - |     56.96 KB |
| **DriverOnly**    | **Group(...)ators [23]** |  **11.323 ms** |  **0.1569 ms** |  **0.1038 ms** |         **-** |         **-** |         **-** |    **138.49 KB** |
| EF_DriverLinq | Group(...)ators [23] |  11.434 ms |  0.2724 ms |  0.1802 ms |         - |         - |         - |     175.7 KB |
| EF_Native     | Group(...)ators [23] |   9.704 ms |  0.2577 ms |  0.1704 ms |         - |         - |         - |     46.03 KB |
| **DriverOnly**    | **GroupByOwned**         |  **11.493 ms** |  **0.3543 ms** |  **0.2343 ms** |         **-** |         **-** |         **-** |    **127.43 KB** |
| EF_DriverLinq | GroupByOwned         |  11.561 ms |  0.2051 ms |  0.1220 ms |         - |         - |         - |    156.61 KB |
| EF_Native     | GroupByOwned         |  10.149 ms |  0.1938 ms |  0.1282 ms |         - |         - |         - |     48.32 KB |
| **DriverOnly**    | **Group(...)ality [27]** |  **17.663 ms** |  **0.2995 ms** |  **0.1567 ms** |   **62.5000** |         **-** |         **-** |   **1302.77 KB** |
| EF_DriverLinq | Group(...)ality [27] |  17.552 ms |  0.8088 ms |  0.5349 ms |   62.5000 |         - |         - |   1323.43 KB |
| EF_Native     | Group(...)ality [27] |  14.905 ms |  0.3301 ms |  0.2183 ms |         - |         - |         - |    200.27 KB |
| **DriverOnly**    | **GroupByThenOrderPage** |  **11.772 ms** |  **0.3076 ms** |  **0.2035 ms** |         **-** |         **-** |         **-** |    **181.13 KB** |
| EF_DriverLinq | GroupByThenOrderPage |  12.048 ms |  0.7704 ms |  0.5096 ms |         - |         - |         - |    218.95 KB |
| EF_Native     | GroupByThenOrderPage |  10.496 ms |  0.6100 ms |  0.4035 ms |         - |         - |         - |      58.3 KB |
| **DriverOnly**    | **GroupByThousandKeys**  |  **11.696 ms** |  **0.1616 ms** |  **0.1069 ms** |   **31.2500** |         **-** |         **-** |    **700.42 KB** |
| EF_DriverLinq | GroupByThousandKeys  |  11.496 ms |  0.2903 ms |  0.1920 ms |   31.2500 |         - |         - |    718.72 KB |
| EF_Native     | GroupByThousandKeys  |   8.891 ms |  0.3197 ms |  0.2115 ms |         - |         - |         - |    129.14 KB |
| **DriverOnly**    | **GroupByTopThree**      |   **9.629 ms** |  **0.1581 ms** |  **0.0941 ms** |         **-** |         **-** |         **-** |    **100.79 KB** |
| EF_DriverLinq | GroupByTopThree      |  10.098 ms |  0.1393 ms |  0.0728 ms |         - |         - |         - |    134.92 KB |
| EF_Native     | GroupByTopThree      |   8.761 ms |  0.1971 ms |  0.1303 ms |         - |         - |         - |     41.22 KB |
| **DriverOnly**    | **GroupByUniqueKey**     |  **46.304 ms** |  **1.4819 ms** |  **0.8819 ms** |  **363.6364** |   **90.9091** |         **-** |   **6398.26 KB** |
| EF_DriverLinq | GroupByUniqueKey     |  47.687 ms |  1.8486 ms |  1.2227 ms |  363.6364 |   90.9091 |         - |   6437.18 KB |
| EF_Native     | GroupByUniqueKey     |  33.817 ms |  1.4181 ms |  0.9380 ms |         - |         - |         - |   1399.77 KB |
| **DriverOnly**    | **Group(...)tList [22]** |   **7.884 ms** |  **0.2344 ms** |  **0.1551 ms** |         **-** |         **-** |         **-** |    **224.68 KB** |
| EF_DriverLinq | Group(...)tList [22] |   8.514 ms |  0.4157 ms |  0.2749 ms |   15.6250 |         - |         - |     265.5 KB |
| EF_Native     | Group(...)tList [22] |   6.706 ms |  0.2679 ms |  0.1772 ms |    7.8125 |         - |         - |    184.45 KB |
| **DriverOnly**    | **IncludeFiltered**      |  **67.410 ms** |  **4.6949 ms** |  **2.7939 ms** |  **625.0000** |  **500.0000** |         **-** |  **11106.16 KB** |
| EF_DriverLinq | IncludeFiltered      | 149.773 ms | 19.0736 ms | 12.6160 ms | 2000.0000 | 1750.0000 |  250.0000 |  29899.26 KB |
| EF_Native     | IncludeFiltered      |  57.247 ms |  2.0839 ms |  1.3784 ms |  333.3333 |  222.2222 |         - |    5817.7 KB |
| **DriverOnly**    | **IncludePaged**         |  **13.345 ms** |  **1.1839 ms** |  **0.7831 ms** |         **-** |         **-** |         **-** |    **120.68 KB** |
| EF_DriverLinq | IncludePaged         |  13.505 ms |  0.3317 ms |  0.2194 ms |         - |         - |         - |    199.35 KB |
| EF_Native     | IncludePaged         |  12.551 ms |  0.4128 ms |  0.2731 ms |         - |         - |         - |      63.4 KB |
| **DriverOnly**    | **MaxCount**             |   **8.448 ms** |  **0.2146 ms** |  **0.1420 ms** |         **-** |         **-** |         **-** |     **27.75 KB** |
| EF_DriverLinq | MaxCount             |   8.618 ms |  0.1695 ms |  0.1121 ms |         - |         - |         - |     39.88 KB |
| EF_Native     | MaxCount             |   8.347 ms |  0.0787 ms |  0.0520 ms |         - |         - |         - |     31.35 KB |
| **DriverOnly**    | **MediumFilterProject**  |  **15.567 ms** |  **0.3734 ms** |  **0.2470 ms** |   **93.7500** |   **31.2500** |         **-** |   **1848.27 KB** |
| EF_DriverLinq | MediumFilterProject  |  15.740 ms |  0.4017 ms |  0.2657 ms |   93.7500 |   31.2500 |         - |   1845.11 KB |
| EF_Native     | MediumFilterProject  |  12.114 ms |  0.7054 ms |  0.4198 ms |   15.6250 |         - |         - |    664.31 KB |
| **DriverOnly**    | **MediumProjectFew**     |  **38.333 ms** |  **1.4832 ms** |  **0.9810 ms** |  **384.6154** |   **76.9231** |         **-** |   **6994.65 KB** |
| EF_DriverLinq | MediumProjectFew     |  37.883 ms |  1.3183 ms |  0.8720 ms |  357.1429 |   71.4286 |         - |   7025.94 KB |
| EF_Native     | MediumProjectFew     |  23.035 ms |  0.7443 ms |  0.4429 ms |   93.7500 |   62.5000 |   31.2500 |   2122.33 KB |
| **DriverOnly**    | **Multi(...)ludes [25]** | **157.318 ms** |  **5.2745 ms** |  **3.4887 ms** |  **666.6667** |  **333.3333** |         **-** |  **14215.83 KB** |
| EF_DriverLinq | Multi(...)ludes [25] | 315.242 ms | 12.0398 ms |  7.1647 ms | 1000.0000 |  500.0000 |         - |  17624.19 KB |
| EF_Native     | Multi(...)ludes [25] | 136.249 ms |  4.9980 ms |  3.3058 ms |  250.0000 |         - |         - |   4464.05 KB |
| **DriverOnly**    | **NavigationProject**    |  **76.823 ms** |  **2.4113 ms** |  **1.5949 ms** |  **428.5714** |  **142.8571** |         **-** |   **7332.42 KB** |
| EF_DriverLinq | NavigationProject    | 162.004 ms |  4.4347 ms |  2.9333 ms |  250.0000 |         - |         - |   6631.05 KB |
| EF_Native     | NavigationProject    |  76.519 ms |  1.7166 ms |  1.0215 ms |         - |         - |         - |    1856.1 KB |
| **DriverOnly**    | **NestedCollectionAny**  |  **19.661 ms** |  **0.6084 ms** |  **0.4024 ms** |   **93.7500** |   **31.2500** |         **-** |   **1980.03 KB** |
| EF_DriverLinq | NestedCollectionAny  |  24.226 ms |  1.0137 ms |  0.6705 ms |  343.7500 |  250.0000 |         - |   5807.16 KB |
| EF_Native     | NestedCollectionAny  |  17.831 ms |  0.6569 ms |  0.4345 ms |   62.5000 |   31.2500 |         - |   1130.74 KB |
| **DriverOnly**    | **OwnedFilter**          |  **52.808 ms** |  **1.7385 ms** |  **1.1499 ms** |  **500.0000** |  **300.0000** |         **-** |   **9717.06 KB** |
| EF_DriverLinq | OwnedFilter          | 115.795 ms | 13.0779 ms |  8.6502 ms | 2000.0000 | 1750.0000 |  250.0000 |  28556.46 KB |
| EF_Native     | OwnedFilter          |  42.968 ms |  2.2463 ms |  1.3368 ms |  333.3333 |  250.0000 |         - |   5489.07 KB |
| **DriverOnly**    | **OwnedProject**         |  **42.089 ms** |  **2.9137 ms** |  **1.9273 ms** |  **416.6667** |   **83.3333** |         **-** |   **7144.31 KB** |
| EF_DriverLinq | OwnedProject         |  44.699 ms |  2.8435 ms |  1.8808 ms |  416.6667 |   83.3333 |         - |   7182.01 KB |
| EF_Native     | OwnedProject         |  27.034 ms |  0.6933 ms |  0.4585 ms |  125.0000 |   93.7500 |   31.2500 |   2582.95 KB |
| **DriverOnly**    | **ProjectComputed**      |  **34.037 ms** |  **1.4331 ms** |  **0.9479 ms** |  **375.0000** |   **62.5000** |         **-** |    **6844.2 KB** |
| EF_DriverLinq | ProjectComputed      |  34.707 ms |  1.4343 ms |  0.9487 ms |  375.0000 |   62.5000 |         - |   6879.82 KB |
| EF_Native     | ProjectComputed      |  22.031 ms |  0.3626 ms |  0.1897 ms |   93.7500 |   62.5000 |   62.5000 |   2252.06 KB |
| **DriverOnly**    | **ProjectCorrelatedMax** |  **21.956 ms** |  **0.6716 ms** |  **0.4442 ms** |         **-** |         **-** |         **-** |     **46.79 KB** |
| EF_DriverLinq | ProjectCorrelatedMax |  23.355 ms |  0.4877 ms |  0.2902 ms |         - |         - |         - |       178 KB |
| EF_Native     | ProjectCorrelatedMax |  21.448 ms |  0.5490 ms |  0.3267 ms |         - |         - |         - |     55.26 KB |
| **DriverOnly**    | **Proje(...)ntity [24]** |  **22.802 ms** |  **0.6858 ms** |  **0.4536 ms** |  **218.7500** |  **125.0000** |   **31.2500** |   **3444.78 KB** |
| EF_DriverLinq | Proje(...)ntity [24] |  33.011 ms |  0.9501 ms |  0.5654 ms |  562.5000 |  500.0000 |  125.0000 |   8064.12 KB |
| EF_Native     | Proje(...)ntity [24] |  19.067 ms |  2.0734 ms |  1.3714 ms |  125.0000 |   93.7500 |   31.2500 |   1812.53 KB |
| **DriverOnly**    | **Proje(...)acked [31]** |  **23.345 ms** |  **2.0311 ms** |  **1.3434 ms** |  **218.7500** |  **125.0000** |   **31.2500** |   **3444.74 KB** |
| EF_DriverLinq | Proje(...)acked [31] |  49.647 ms |  2.4629 ms |  1.6290 ms |  875.0000 |  812.5000 |  187.5000 |  12968.51 KB |
| EF_Native     | Proje(...)acked [31] |  34.587 ms |  1.2477 ms |  0.8253 ms |  437.5000 |  375.0000 |   62.5000 |   7600.69 KB |
| **DriverOnly**    | **ProjectDto**           |  **30.294 ms** |  **0.8266 ms** |  **0.5467 ms** |  **312.5000** |   **93.7500** |         **-** |   **5689.14 KB** |
| EF_DriverLinq | ProjectDto           |  30.511 ms |  0.7353 ms |  0.4863 ms |  312.5000 |   93.7500 |         - |   5715.39 KB |
| EF_Native     | ProjectDto           |  19.433 ms |  0.5548 ms |  0.3670 ms |  125.0000 |   93.7500 |   62.5000 |   2458.71 KB |
| **DriverOnly**    | **ProjectJoinedEntity**  |  **72.826 ms** |  **3.0902 ms** |  **1.6162 ms** |  **428.5714** |  **142.8571** |         **-** |   **7332.42 KB** |
| EF_DriverLinq | ProjectJoinedEntity  | 148.021 ms |  3.6865 ms |  2.4384 ms |  250.0000 |         - |         - |   8237.48 KB |
| EF_Native     | ProjectJoinedEntity  |  84.202 ms |  5.9987 ms |  3.9678 ms |         - |         - |         - |   2248.21 KB |
| **DriverOnly**    | **Proje(...)acked [26]** |  **80.140 ms** |  **4.8304 ms** |  **3.1950 ms** |  **428.5714** |  **142.8571** |         **-** |   **7332.42 KB** |
| EF_DriverLinq | Proje(...)acked [26] | 152.299 ms |  5.8953 ms |  3.8994 ms |  500.0000 |  250.0000 |         - |   8539.98 KB |
| EF_Native     | Proje(...)acked [26] |  83.200 ms |  2.7081 ms |  1.7913 ms |  142.8571 |         - |         - |   3586.47 KB |
| **DriverOnly**    | **Proje(...)ction [25]** |  **55.989 ms** |  **2.4749 ms** |  **1.6370 ms** |  **700.0000** |  **200.0000** |         **-** |   **12325.9 KB** |
| EF_DriverLinq | Proje(...)ction [25] |  56.732 ms |  2.8859 ms |  1.9088 ms |  666.6667 |  222.2222 |         - |  12362.69 KB |
| EF_Native     | Proje(...)ction [25] |  26.862 ms |  0.5975 ms |  0.3556 ms |  125.0000 |   93.7500 |   31.2500 |   2817.99 KB |
| **DriverOnly**    | **Proje(...)ction [22]** | **219.755 ms** | **19.2582 ms** | **12.7381 ms** | **2666.6667** | **1333.3333** |  **333.3333** |  **38318.26 KB** |
| EF_DriverLinq | Proje(...)ction [22] | 442.590 ms | 11.9908 ms |  7.9312 ms | 7000.0000 | 5000.0000 | 1000.0000 |  110222.8 KB |
| EF_Native     | Proje(...)ction [22] | 175.129 ms | 13.2669 ms |  8.7752 ms | 1250.0000 | 1000.0000 |  250.0000 |  19280.57 KB |
| **DriverOnly**    | **Proje(...)elect [28]** |  **52.413 ms** |  **1.1799 ms** |  **0.7804 ms** |  **500.0000** |  **200.0000** |         **-** |   **8629.47 KB** |
| EF_DriverLinq | Proje(...)elect [28] | 407.794 ms | 16.4991 ms | 10.9131 ms | 7000.0000 | 5000.0000 | 1000.0000 | 112334.43 KB |
| EF_Native     | Proje(...)elect [28] |  53.074 ms |  1.5679 ms |  0.9330 ms |  200.0000 |  100.0000 |         - |   4419.25 KB |
| **DriverOnly**    | **Proje(...)rence [21]** |  **64.247 ms** |  **3.8295 ms** |  **2.5330 ms** |  **555.5556** |  **222.2222** |         **-** |   **9525.44 KB** |
| EF_DriverLinq | Proje(...)rence [21] | 251.574 ms |  6.9318 ms |  4.1250 ms | 4500.0000 | 4000.0000 | 1000.0000 |  58418.05 KB |
| EF_Native     | Proje(...)rence [21] |  42.125 ms |  0.5543 ms |  0.3299 ms |  166.6667 |   83.3333 |         - |   4474.24 KB |
| **DriverOnly**    | **ProjectPair**          |  **32.191 ms** |  **1.3147 ms** |  **0.8696 ms** |  **375.0000** |   **62.5000** |         **-** |    **6676.2 KB** |
| EF_DriverLinq | ProjectPair          |  33.490 ms |  1.2544 ms |  0.8297 ms |  375.0000 |   62.5000 |         - |   6703.88 KB |
| EF_Native     | ProjectPair          |  18.203 ms |  0.4332 ms |  0.2865 ms |   93.7500 |   62.5000 |   31.2500 |   2120.31 KB |
| **DriverOnly**    | **ProjectScalar**        |  **12.237 ms** |  **0.4963 ms** |  **0.3282 ms** |   **31.2500** |         **-** |         **-** |    **613.77 KB** |
| EF_DriverLinq | ProjectScalar        |  12.942 ms |  0.4023 ms |  0.2661 ms |   31.2500 |         - |         - |       625 KB |
| EF_Native     | ProjectScalar        |  12.388 ms |  0.2819 ms |  0.1864 ms |   15.6250 |         - |         - |    434.75 KB |
| **DriverOnly**    | **Proje(...)calar [27]** |  **53.008 ms** |  **1.8625 ms** |  **1.2319 ms** |  **500.0000** |  **100.0000** |         **-** |   **8713.08 KB** |
| EF_DriverLinq | Proje(...)calar [27] |  39.384 ms |  2.2878 ms |  1.5132 ms |  562.5000 |  500.0000 |  125.0000 |   8143.63 KB |
| EF_Native     | Proje(...)calar [27] |  32.039 ms |  0.6574 ms |  0.4348 ms |  125.0000 |   93.7500 |   31.2500 |   2413.73 KB |
| **DriverOnly**    | **Proje(...)acked [34]** |  **51.387 ms** |  **2.4060 ms** |  **1.5914 ms** |  **500.0000** |  **100.0000** |         **-** |    **8713.1 KB** |
| EF_DriverLinq | Proje(...)acked [34] |  56.478 ms |  2.2022 ms |  1.4566 ms |  777.7778 |  666.6667 |  111.1111 |  13047.41 KB |
| EF_Native     | Proje(...)acked [34] |  49.525 ms |  2.3323 ms |  1.5427 ms |  454.5455 |  363.6364 |   90.9091 |   7967.44 KB |
| **DriverOnly**    | **Refer(...)acked [23]** |  **86.398 ms** |  **1.1784 ms** |  **0.7013 ms** |  **428.5714** |  **142.8571** |         **-** |   **8653.48 KB** |
| EF_DriverLinq | Refer(...)acked [23] | 207.121 ms |  9.1268 ms |  5.4312 ms | 1333.3333 | 1000.0000 |  333.3333 |  21330.43 KB |
| EF_Native     | Refer(...)acked [23] | 128.193 ms |  5.5716 ms |  3.6852 ms | 1000.0000 |  800.0000 |  200.0000 |  15546.57 KB |
| **DriverOnly**    | **SelectiveTracked**     |   **8.032 ms** |  **0.4270 ms** |  **0.2824 ms** |   **15.6250** |         **-** |         **-** |    **334.69 KB** |
| EF_DriverLinq | SelectiveTracked     |   9.316 ms |  0.5380 ms |  0.3558 ms |   78.1250 |   31.2500 |         - |    1310.2 KB |
| EF_Native     | SelectiveTracked     |   8.373 ms |  0.2412 ms |  0.1596 ms |   31.2500 |         - |         - |    761.24 KB |
| **DriverOnly**    | **SelectiveUntracked**   |   **6.844 ms** |  **0.2563 ms** |  **0.1696 ms** |   **15.6250** |         **-** |         **-** |    **334.43 KB** |
| EF_DriverLinq | SelectiveUntracked   |   7.254 ms |  0.2236 ms |  0.1479 ms |   46.8750 |   15.6250 |         - |    812.79 KB |
| EF_Native     | SelectiveUntracked   |   6.543 ms |  0.2979 ms |  0.1970 ms |    7.8125 |         - |         - |    182.59 KB |
| **DriverOnly**    | **SumRate**              |   **3.861 ms** |  **0.1968 ms** |  **0.1171 ms** |         **-** |         **-** |         **-** |     **27.05 KB** |
| EF_DriverLinq | SumRate              |   3.956 ms |  0.2335 ms |  0.1545 ms |         - |         - |         - |      39.2 KB |
| EF_Native     | SumRate              |   3.819 ms |  0.2591 ms |  0.1714 ms |         - |         - |         - |     30.05 KB |
| **DriverOnly**    | **ThenInclude**          | **165.978 ms** |  **4.1724 ms** |  **2.7598 ms** |  **500.0000** |  **250.0000** |         **-** |   **8641.47 KB** |
| EF_DriverLinq | ThenInclude          | 172.551 ms |  3.3019 ms |  2.1840 ms |  666.6667 |  333.3333 |         - |  12417.14 KB |
| EF_Native     | ThenInclude          | 163.223 ms |  2.3956 ms |  1.5845 ms |         - |         - |         - |   2585.97 KB |
| **DriverOnly**    | **TopTen**               |   **5.621 ms** |  **0.1008 ms** |  **0.0600 ms** |         **-** |         **-** |         **-** |     **36.54 KB** |
| EF_DriverLinq | TopTen               |   6.304 ms |  0.4402 ms |  0.2912 ms |         - |         - |         - |     56.42 KB |
| EF_Native     | TopTen               |   6.164 ms |  0.4975 ms |  0.3290 ms |         - |         - |         - |     34.53 KB |
