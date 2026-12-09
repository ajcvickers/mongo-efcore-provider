```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.9974)
AMD Ryzen Threadripper PRO 5975WX 32-Cores 3.60GHz, 1 CPU, 64 logical and 32 physical cores
.NET SDK 11.0.100-rc.3.26522.148
  [Host] : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v3

Toolchain=InProcessEmitToolchain  IterationCount=10  WarmupCount=3  

```
| Method                          | Mean      | Error     | StdDev    | Gen0       | Gen1       | Gen2      | Allocated |
|-------------------------------- |----------:|----------:|----------:|-----------:|-----------:|----------:|----------:|
| ComplexQuery_DriverOnly         |  52.68 ms |  0.475 ms |  0.314 ms |   300.0000 |   100.0000 |         - |   5.97 MB |
| ComplexQuery_EF_DriverLinq      |  75.56 ms |  1.279 ms |  0.761 ms |  1000.0000 |   857.1429 |         - |  17.59 MB |
| ComplexQuery_EF_Native          |  39.52 ms |  0.743 ms |  0.442 ms |   153.8462 |    76.9231 |         - |   3.43 MB |
| WideWholeEntity_DriverOnly      | 479.17 ms | 19.718 ms | 13.042 ms |  3000.0000 |  2000.0000 |         - |  63.81 MB |
| WideWholeEntity_EF_DriverLinq   | 881.03 ms | 67.349 ms | 44.547 ms | 22000.0000 | 21000.0000 | 1000.0000 | 347.57 MB |
| WideWholeEntity_EF_Native       | 420.64 ms | 17.971 ms | 11.887 ms |  1000.0000 |          - |         - |  26.89 MB |
| NestedWholeEntity_DriverOnly    | 182.90 ms |  3.782 ms |  2.501 ms |  2333.3333 |  2000.0000 |         - |  37.88 MB |
| NestedWholeEntity_EF_DriverLinq | 360.93 ms | 10.679 ms |  7.064 ms |  7000.0000 |  5000.0000 |  500.0000 | 111.52 MB |
| NestedWholeEntity_EF_Native     | 138.07 ms |  1.194 ms |  0.710 ms |  1250.0000 |  1000.0000 |         - |  21.33 MB |
| MediumWholeEntity_DriverOnly    | 122.62 ms | 15.164 ms | 10.030 ms |   750.0000 |   500.0000 |         - |  14.07 MB |
| MediumWholeEntity_EF_DriverLinq | 249.46 ms | 17.151 ms | 11.344 ms |  5000.0000 |  4500.0000 |  500.0000 |  73.94 MB |
| MediumWholeEntity_EF_Native     |  94.43 ms |  6.841 ms |  4.525 ms |   333.3333 |   166.6667 |         - |   6.14 MB |
