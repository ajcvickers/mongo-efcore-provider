```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.9974)
AMD Ryzen Threadripper PRO 5975WX 32-Cores 3.60GHz, 1 CPU, 64 logical and 32 physical cores
.NET SDK 11.0.100-rc.3.26522.148
  [Host] : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v3

Toolchain=InProcessEmitToolchain  IterationCount=10  WarmupCount=3  

```
| Method                                       | Mean       | Error     | StdDev    | Gen0     | Gen1     | Gen2     | Allocated   |
|--------------------------------------------- |-----------:|----------:|----------:|---------:|---------:|---------:|------------:|
| WhereToList_DriverOnly                       |  11.104 ms | 0.2317 ms | 0.1532 ms |  93.7500 |  31.2500 |        - |  1589.92 KB |
| WhereToList_EF_DriverLinq                    |  13.406 ms | 0.2860 ms | 0.1892 ms | 234.3750 | 187.5000 |        - |  3944.95 KB |
| WhereToList_EF_Native                        |  11.255 ms | 0.1768 ms | 0.1169 ms |  46.8750 |  15.6250 |        - |   813.86 KB |
| WholeEntityToList_DriverOnly                 |  21.120 ms | 0.4603 ms | 0.3045 ms | 187.5000 | 125.0000 |  31.2500 |  3132.32 KB |
| WholeEntityToList_EF_DriverLinq_NoTracking   |  30.714 ms | 0.7942 ms | 0.4726 ms | 593.7500 | 562.5000 | 156.2500 |  7827.21 KB |
| WholeEntityToList_EF_DriverLinq_Tracked      |  46.252 ms | 2.0317 ms | 1.3439 ms | 833.3333 | 750.0000 | 166.6667 | 12730.96 KB |
| WholeEntityToList_EF_Native_NoTracking       |  17.271 ms | 0.5293 ms | 0.3501 ms |  62.5000 |  31.2500 |        - |  1576.12 KB |
| WholeEntityToList_EF_Native_Tracked          |  32.757 ms | 1.0184 ms | 0.6060 ms | 437.5000 | 375.0000 |  62.5000 |  7364.15 KB |
| OrderByTake_DriverOnly                       |   4.789 ms | 0.2518 ms | 0.1665 ms |        - |        - |        - |    62.93 KB |
| OrderByTake_EF_DriverLinq                    |   4.958 ms | 0.1237 ms | 0.0818 ms |        - |        - |        - |   121.42 KB |
| OrderByTake_EF_Native                        |   5.019 ms | 0.1307 ms | 0.0778 ms |        - |        - |        - |    46.94 KB |
| ReferenceInclude_DriverOnly                  |  65.053 ms | 1.3274 ms | 0.8780 ms | 375.0000 | 125.0000 |        - |  7331.39 KB |
| ReferenceInclude_EF_DriverLinq               | 140.248 ms | 3.8447 ms | 2.5430 ms | 500.0000 | 250.0000 |        - |  8470.36 KB |
| ReferenceInclude_EF_Native                   |  54.680 ms | 1.1522 ms | 0.6856 ms |        - |        - |        - |  1963.99 KB |
| WhereToList_DriverOnly_Async                 |  12.225 ms | 0.3537 ms | 0.2105 ms |  78.1250 |  31.2500 |        - |  1509.61 KB |
| WhereToList_EF_Native_Async                  |  11.343 ms | 0.4547 ms | 0.3007 ms |  46.8750 |  15.6250 |        - |      814 KB |
| WholeEntityToList_DriverOnly_Async           |  20.708 ms | 0.8076 ms | 0.5342 ms | 156.2500 |  62.5000 |        - |   2963.7 KB |
| WholeEntityToList_EF_Native_NoTracking_Async |  16.639 ms | 0.5438 ms | 0.3597 ms |  62.5000 |  31.2500 |        - |  1576.26 KB |
| ReferenceInclude_EF_Native_Async             |  54.704 ms | 0.6653 ms | 0.3480 ms |        - |        - |        - |  1964.16 KB |
