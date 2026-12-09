```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.9974)
AMD Ryzen Threadripper PRO 5975WX 32-Cores 3.60GHz, 1 CPU, 64 logical and 32 physical cores
.NET SDK 11.0.100-rc.3.26522.148
  [Host] : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v3

Toolchain=InProcessEmitToolchain  IterationCount=10  WarmupCount=3  

```
| Method                            | Mean     | Error     | StdDev   | Gen0   | Allocated |
|---------------------------------- |---------:|----------:|---------:|-------:|----------:|
| FirstById_DriverOnly              | 718.7 μs |  22.67 μs | 13.49 μs | 0.9766 |  29.26 KB |
| FirstById_EF_DriverLinq           | 806.1 μs |  45.06 μs | 29.80 μs | 1.9531 |  46.43 KB |
| FirstById_EF_Native               | 710.2 μs |  16.77 μs | 11.09 μs | 1.9531 |  32.48 KB |
| FirstById_EF_DriverLinq_Tracked   | 784.0 μs |   8.47 μs |  5.04 μs | 1.9531 |  45.96 KB |
| FirstById_EF_Native_Tracked       | 713.5 μs |  25.46 μs | 13.32 μs | 1.9531 |  32.45 KB |
| SingleById_DriverOnly             | 753.2 μs |  64.42 μs | 38.34 μs | 0.9766 |  29.39 KB |
| SingleById_EF_DriverLinq          | 865.2 μs | 115.26 μs | 76.24 μs | 1.9531 |  46.55 KB |
| SingleById_EF_Native              | 717.7 μs |  15.94 μs |  8.34 μs | 1.9531 |  32.48 KB |
| FirstOrDefaultWhere_DriverOnly    | 728.9 μs |  43.14 μs | 28.53 μs | 0.9766 |  27.99 KB |
| FirstOrDefaultWhere_EF_DriverLinq | 792.1 μs |  48.38 μs | 32.00 μs | 1.9531 |  44.21 KB |
| FirstOrDefaultWhere_EF_Native     | 741.7 μs |  46.63 μs | 30.84 μs | 0.9766 |  31.73 KB |
| Take1ToList_DriverOnly            | 717.3 μs |  14.34 μs |  9.49 μs | 0.9766 |  29.56 KB |
| Take1ToList_EF_DriverLinq         | 802.8 μs |  61.06 μs | 40.39 μs | 1.9531 |  44.73 KB |
| Take1ToList_EF_Native             | 729.9 μs |  24.99 μs | 16.53 μs | 1.9531 |  32.68 KB |
