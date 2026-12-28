# ZipModLens — Concurrency Benchmarks & Equivalence Report

## 1. Environment & Hardware

- **OS**: Windows 11 x64 (`Microsoft Windows NT 10.0.26300.0`)
- **CPU**: 12th Gen Intel(R) Core(TM) i9-12900H (`14` physical cores, `20` logical processors)
- **RAM**: `63.67 GiB` (`68,363,415,552` bytes)
- **.NET SDK / Runtime**: `.NET SDK 10.0.405` / `Microsoft.NETCore.App 10.0.16` (`win-x64`)
- **Build configuration**: `Release` (`Optimize=true`, no debugger attached)
- **Dataset**: Real read-only Honey Select 2 DX corpus — `6,729` `.zipmod` archives + `1,338` `.png` files (`12,049` UAR references, `1,681` distinct GUIDs)

## 2. Measurement Methodology

- Executed via an isolated Release console harness outside the repository and outside the game directory, invoking `ZipModLens.Core` directly (isolating Core scanner cost from WPF UI rendering).
- All 8 configurations (`A`–`H`) ran against the exact same unmodified corpus.
- Each configuration recorded a **first-run** measurement (OS file cache not forcibly cleared) followed by **2–3 warm-cache** runs (`3` total runs for `A`, `4` total runs for `B`–`H`), with `GC.Collect()` between runs.
- Cancellation latency was measured once per configuration after 50 processed items via `CancellationTokenSource.CancelAsync()`.
- **Canonical Result Equivalence**: After every run, a SHA-256 digest was computed over the deterministic canonical serialization of mod counts, per-mod status/GUID/compatibility/duplicate/coverage/key count/diagnostics, card counts, per-card status/origin/UAR presence/reference count/completeness/diagnostics, every `ReferenceDecision`, and every `ReverseLookupEntry` (excluding non-deterministic `ScanId` and timestamps).

## 3. Benchmark Results

| Config | Mod/Card DOP | Scheduling | Global Cap | Run | Total (ms) | Mod (ms) | Card (ms) | Resolve (ms) | Peak WS (MiB) | Heap (MiB) | Alloc (MiB) | Gen0 | Gen1 | Gen2 | CPU (ms) | Cancel (ms) | Eff. Conc. | Equiv |
|---|---|---|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|
| **A** | 1 / 1 | Sequential | 1 | first | 6441 | 4362 | 1932 | 146 | 209.3 | 22.7 | 2565.9 | 147 | 79 | 66 | 7422 | — | 1 | OK |
| **A** | 1 / 1 | Sequential | 1 | warm1 | 4955 | 3180 | 1726 | 49 | 223.6 | 51.2 | 2565.8 | 117 | 43 | 35 | 6625 | — | 1 | OK |
| **A** | 1 / 1 | Sequential | 1 | warm2 | 4687 | 2930 | 1705 | 51 | 243.4 | 50.9 | 2565.6 | 116 | 42 | 34 | 4516 | 1 | 1 | OK |
| **B** | 4 / 4 | Sequential | 4 | first | 2170 | 1441 | 704 | 24 | 329.5 | 60.3 | 2565.4 | 110 | 37 | 22 | 5109 | — | 4 | OK |
| **B** | 4 / 4 | Sequential | 4 | warm1 | 1947 | 1294 | 595 | 57 | 383.5 | 46.6 | 2565.2 | 102 | 24 | 13 | 5031 | — | 4 | OK |
| **B** | 4 / 4 | Sequential | 4 | warm2 | 1917 | 1277 | 594 | 45 | 383.5 | 60.7 | 2565.1 | 103 | 26 | 14 | 4422 | — | 4 | OK |
| **B** | 4 / 4 | Sequential | 4 | warm3 | 1916 | 1302 | 564 | 49 | 476.2 | 45.0 | 2565.1 | 101 | 24 | 12 | 4547 | 0 | 4 | OK |
| **C** | 8 / 8 | Sequential | 8 | first | 1773 | 1296 | 431 | 44 | 489.3 | 68.8 | 2565.1 | 101 | 33 | 11 | 5188 | — | 8 | OK |
| **C** | 8 / 8 | Sequential | 8 | warm1 | 1879 | 1294 | 537 | 47 | 557.2 | 73.9 | 2565.2 | 99 | 27 | 9 | 5281 | — | 8 | OK |
| **C** | 8 / 8 | Sequential | 8 | warm2 | 1770 | 1178 | 557 | 34 | 564.8 | 133.4 | 2565.2 | 98 | 27 | 8 | 5438 | — | 8 | OK |
| **C** | 8 / 8 | Sequential | 8 | warm3 | 1921 | 1334 | 555 | 31 | 628.6 | 82.1 | 2565.2 | 98 | 26 | 8 | 5172 | 0 | 8 | OK |
| **D** | 4 / 4 | Concurrent | 8 | first | 1598 | 1562 | 614 | 35 | 628.6* | 20.5 | 2565.2 | 120 | 40 | 31 | 4375 | — | 8 | OK |
| **D** | 4 / 4 | Concurrent | 8 | warm1 | 1561 | 1533 | 634 | 27 | 628.6* | 27.2 | 2565.4 | 116 | 40 | 28 | 4938 | — | 8 | OK |
| **D** | 4 / 4 | Concurrent | 8 | warm2 | 1715 | 1685 | 639 | 29 | 628.6* | 25.9 | 2565.2 | 109 | 34 | 22 | 4781 | — | 8 | OK |
| **D** | 4 / 4 | Concurrent | 8 | warm3 | 1575 | 1547 | 616 | 28 | 628.6* | 25.2 | 2565.3 | 116 | 39 | 28 | 4641 | 13 | 8 | OK |
| **E** | 8 / 4 | Concurrent | 12 | first | 1534 | 1498 | 684 | 36 | 628.6* | 24.2 | 2565.5 | 124 | 52 | 34 | 5203 | — | 12 | OK |
| **E** | 8 / 4 | Concurrent | 12 | warm1 | 1760 | 1729 | 908 | 30 | 628.6* | 23.4 | 2565.5 | 121 | 54 | 32 | 5203 | — | 12 | OK |
| **E** | 8 / 4 | Concurrent | 12 | warm2 | 1705 | 1662 | 768 | 42 | 628.6* | 20.8 | 2565.4 | 118 | 45 | 28 | 4828 | — | 12 | OK |
| **E** | 8 / 4 | Concurrent | 12 | warm3 | 1512 | 1476 | 647 | 35 | 628.6* | 21.7 | 2565.2 | 114 | 41 | 24 | 4797 | 6 | 12 | OK |
| **F** | 8 / 8 | Concurrent | 16 | first | 1465 | 1434 | 479 | 31 | 628.6* | 25.7 | 2565.4 | 110 | 41 | 20 | 5156 | — | 16 | OK |
| **F** | 8 / 8 | Concurrent | 16 | warm1 | 1498 | 1465 | 500 | 33 | 628.6* | 23.5 | 2565.3 | 106 | 34 | 17 | 5484 | — | 16 | OK |
| **F** | 8 / 8 | Concurrent | 16 | warm2 | 1592 | 1558 | 484 | 33 | 628.6* | 24.4 | 2565.2 | 104 | 35 | 15 | 5031 | — | 16 | OK |
| **F** | 8 / 8 | Concurrent | 16 | warm3 | 1548 | 1529 | 523 | 19 | 628.6* | 27.6 | 2565.3 | 105 | 36 | 16 | 5109 | 13 | 16 | OK |
| **G** | 16 / 8 | Concurrent | 24 | first | 1452 | 1423 | 547 | 28 | 628.6* | 23.5 | 2565.4 | 110 | 51 | 19 | 5797 | — | 24 | OK |
| **G** | 16 / 8 | Concurrent | 24 | warm1 | 1418 | 1387 | 502 | 30 | 628.6* | 25.3 | 2565.2 | 108 | 51 | 18 | 5953 | — | 24 | OK |
| **G** | 16 / 8 | Concurrent | 24 | warm2 | 1500 | 1469 | 493 | 30 | 628.6* | 22.6 | 2565.1 | 108 | 49 | 17 | 6141 | — | 24 | OK |
| **G** | 16 / 8 | Concurrent | 24 | warm3 | 1358 | 1328 | 464 | 29 | 628.6* | 24.7 | 2565.3 | 109 | 49 | 19 | 5562 | 1 | 24 | OK |
| **H** | 16 / 16 | Concurrent | 32 | first | 1447 | 1421 | 460 | 25 | 633.2 | 22.7 | 2565.3 | 106 | 51 | 15 | 5719 | — | 32 | OK |
| **H** | 16 / 16 | Concurrent | 32 | warm1 | 1433 | 1395 | 441 | 38 | 762.8 | 22.1 | 2565.4 | 105 | 49 | 14 | 5672 | — | 32 | OK |
| **H** | 16 / 16 | Concurrent | 32 | warm2 | 1458 | 1430 | 482 | 26 | 762.8 | 25.3 | 2565.4 | 100 | 43 | 10 | 5688 | — | 32 | OK |
| **H** | 16 / 16 | Concurrent | 32 | warm3 | 1561 | 1524 | 571 | 36 | 777.3 | 25.8 | 2565.2 | 99 | 42 | 8 | 6094 | 3 | 32 | OK |

*\* `Process.PeakWorkingSet64` is monotonic over a process lifetime; `D`–`G` never exceeded `C`'s `628.6 MiB` watermark, whereas `H` (32 workers) spiked to `777.3 MiB` (+148.7 MiB).*

### Warm-Run Median Summary

| Config | Eff. Conc. | Warm Median (ms) | Speedup vs A | Median CPU (ms) | Cancel (ms) |
|---|---:|---:|---:|---:|---:|
| **A** (1/1 Seq) | 1 | 4,821 | 1.00x | 5,571 | 1 |
| **B** (4/4 Seq) | 4 | 1,917 | 2.51x | 4,547 | 0 |
| **C** (8/8 Seq) | 8 | 1,879 | 2.57x | 5,281 | 0 |
| **D** (4/4 Con) | 8 | **1,575** | **3.06x** | **4,781** | 13 |
| **E** (8/4 Con) | 12 | 1,705 | 2.83x | 4,828 | 6 |
| **F** (8/8 Con) | 16 | 1,548 | 3.11x | 5,109 | 13 |
| **G** (16/8 Con) | 24 | 1,418 | 3.40x | 5,953 | 1 |
| **H** (16/16 Con) | 32 | 1,458 | 3.31x | 5,688 | 3 |

## 4. Result Equivalence Verification

- **Canonical SHA-256 across all 31 runs (`A`–`H`)**: `21D4095688F8F17AF628249E51E131DFF71DA6D0046893AE18FCA5566804575A`
- **`AllConfigurationsEquivalent`**: **`True`** (`31 / 31` identical).

## 5. Selected Default Concurrency Configuration

- **Selected default**: **Configuration D** — `MaxModConcurrency = Math.Clamp(ProcessorCount, 1, 4)`, `MaxCardConcurrency = Math.Clamp(ProcessorCount, 1, 4)`, `MaxTotalConcurrency = Math.Clamp(ProcessorCount, 2, 8)`, `ScanSchedulingMode.Concurrent` (`4 / 4 / 8 Concurrent` on multi-core hosts).
- **Rationale**:
  - Delivers **3.06x** speedup over sequential `1/1` (`1,575 ms` vs `4,821 ms`) on 6,729 zipmods + 1,338 cards.
  - Increasing concurrency from `8` (`D`) to `16` (`F`) saves only `27 ms` (`1.7%`) while doubling active workers; increasing to `32` (`H`) increases CPU usage by ~19% and spikes peak working set to `777.3 MiB` for negligible wall-clock gain.
  - Maintains low variance, lowest concurrent CPU time (`4,781 ms`), and fast cancellation (`13 ms`).

## 6. Limitations

- `PeakWorkingSet64` was measured in a single process across configurations, so `D`–`G` report an upper bound of `<= 628.6 MiB` rather than per-configuration isolated process peaks.
- Total managed allocations (~`2,565 MiB` per full scan of 6,729 ZIP archives + 1,338 cards) are dominated by ZIP central-directory/decompression buffers and PNG/MessagePack buffers; no `ArrayPool`/unsafe optimizations were introduced because `Gen2` stayed low and retained managed heap settled at `~25 MiB`.
