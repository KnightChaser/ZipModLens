# ZipModLens — Core Stabilization & Correctness Report

Baseline commit: `f713331f58e8a2cc79b5f0afdbc37f397f8e35df`  
Target runtime: `.NET 10` (`SDK 10.0.405`, `Runtime 10.0.16`, `win-x64`)  
Build configuration: `Release` (`TreatWarningsAsErrors=true`, `Nullable=enable`)

---

## 1. Issue Stabilization Summary

### FIX-01 — Migration-aware diagnostic precedence
- **Original behavior**: `DependencyResolver.ResolveSingle` checked `eligible.Length == 1` and returned `MissingResource` or `Indeterminate` immediately when `(CategoryNo, Slot)` was absent, without inspecting applicable migration hints. In addition, `IsMigrationApplicable` returned `true` whenever `HasUnresolvedCategory` was set even if `IdOld != reference.Slot`.
- **Root cause**: Migration hint evaluation was positioned strictly after the unique-provider branch, and symbolic-category matching bypassed the known integer `IdOld` check.
- **Verification method**: Unit tests covering exact-match precedence, same-GUID slot migration, missing-GUID migration, unrelated slot/category rejection (numeric and symbolic), complete vs. incomplete coverage, ambiguous multi-provider migrations, and `StripAll` vs. replacement semantics.
- **Implemented changes**: Extracted `TryCreateMigrationDecision` and evaluated applicable migration hints inside the unique-provider branch (after exact resource match and before negative outcomes) as well as the missing-GUID branch. Tightened `IsMigrationApplicable` so `MigrationType.Migrate` always requires `hint.IdOld == reference.Slot`. Preserved ambiguous multi-rule evidence and distinguished `StripAll` removal semantics in diagnostic explanations.
- **Regression tests**: `DependencyResolverTests` (`ResolveSingle_ExactMatchTakesPrecedenceOverMigration`, `ResolveSingle_SameGuidSlotMigration_ReturnsMigrationCandidate`, `ResolveSingle_MissingGuidWithMigration_ReturnsMigrationCandidate`, `ResolveSingle_UnrelatedSlotMigration_DoesNotMatch`, `ResolveSingle_UnrelatedCategoryMigration_DoesNotMatch`, `ResolveSingle_NoMigrationWithCompleteCoverage_ReturnsMissingResource`, `ResolveSingle_IncompleteCoverage_DoesNotAssertMissingResource`, `ResolveSingle_AmbiguousMigration_PreservesDiagnosticEvidence`, `ResolveSingle_StripAllMigration_DistinguishesStrippingFromReplacement`).
- **Remaining limitations**: Upstream BepisPlugins `MigrationInfo` defines a single `category` attribute without a separate `categoryNew` target; category-to-category migration is not representable in upstream metadata and was intentionally not speculated. Symbolic category names still require an optional verified static mapping table (deferred).
- **Final status**: **RESOLVED** (`2c6f960`).

### FIX-02 — Scan cancellation and snapshot consistency
- **Original behavior**: On `Completed A -> Partial B -> Cancelled C`, `ScanSessionController.CurrentSnapshot` remained `B` while `MainViewModel` updated the status banner to claim it was showing `PreviousCompletedSnapshot` (`A`), leaving UI tables and export pointing to `B`. Concurrent `StartScanAsync` calls could also race before `_activeTask` was recorded, and `Dispose()` could dispose `_activeCts` while a worker was still unwinding.
- **Root cause**: Absence of a single `DisplayedSnapshot` source of truth shared across controller, ViewModel, status banner, and export; non-serialized concurrent restart orchestration.
- **Verification method**: Deterministic controller state-transition tests covering every transition row, export-snapshot identity verification, stale-callback suppression, and 5-way concurrent restart serialization.
- **Implemented changes**: Introduced `DisplayedSnapshot` as the single source of truth on `ScanSessionController` (with `CurrentSnapshot` as a compatibility alias) and `MainViewModel`. Applied `DisplayedSnapshot = PreviousCompletedSnapshot ?? DisplayedSnapshot` on cancellation without mutating the restored snapshot's original `CompletionState`. Serialized restart teardown via `sessionDone` `TaskCompletionSource`, replaced internal `Progress<T>` double-posting with synchronous `GuardedProgress`, and ensured `CancellationTokenSource` disposal occurs strictly after worker completion.
- **Regression tests**: `ScanSessionControllerTests` (`CompletedThenCancelled_RestoresCompletedSnapshot`, `CompletedPartialCancelled_RestoresLastCompletedSnapshot`, `PartialThenCancelled_PreservesExplicitPartialResult`, `CancelledWithoutPreviousSnapshot_DisplaysNoResult`, `FailedScan_DoesNotDiscardPreviousValidSnapshot`, `DisplayedSnapshot_MatchesExportSnapshot`, `ImmediateRestart_DiscardsStaleCallbacks`, `ConcurrentRestarts_OnlyLatestSessionPublishesResults`).
- **Remaining limitations**: None within Core session lifecycle. WPF visual binding tests remain manual/compile-verified because `ZipModLens.Core.Tests` targets `net10.0`.
- **Final status**: **RESOLVED** (`21cd740`).

### FIX-03 — Binary parser exception isolation
- **Original behavior**: `MessagePackReader.ReadInt32()` / `ReadInt64()` (`MessagePack` `3.1.13`) throw `OverflowException` on out-of-range integer tokens, and `ZipArchiveEntry.Open()` throws `NotSupportedException` on unsupported ZIP compression/encryption methods. Neither exception type was caught by the reader catch filters, allowing a single malformed file to abort an entire parallel directory scan.
- **Root cause**: Incomplete exception boundary filters in `BoundedMessagePackGuard`, `ExtendedSaveReader`, `UarReader`, `HS2CardReader`, `ZipModReader`, and `ManifestReader`.
- **Verification method**: Parser unit tests and 100-valid + 1-invalid scanner integration tests for overflowing MessagePack integers, unsupported versions, truncated payloads, invalid block ranges, cancellation propagation, and failed-card isolation.
- **Implemented changes**: Added `OverflowException` and `DecoderFallbackException` isolation (`ParseError`) to MessagePack readers and `BoundedMessagePackGuard`, `NotSupportedException` isolation (`UnsupportedFormat`) to `ZipModReader`, and `IOException`/`DecoderFallbackException` isolation to `HS2CardReader.ReadStream` and `ManifestReader.Read`. `OperationCanceledException` is always rethrown untouched; process-level fatal exceptions are never suppressed.
- **Regression tests**: `ParserExceptionIsolationTests` (9 tests covering all required scenarios including 100 valid + 1 overflowing card -> 100 succeeded, 1 failed, `Partial`, 0 unhandled exceptions).
- **Remaining limitations**: None.
- **Final status**: **RESOLVED** (`0659cb0`).

### FIX-04 — Bounded concurrency and memory efficiency
- **Original behavior**: `ModScanner` and `CardScanner` ran concurrently with hardcoded `Math.Clamp(Environment.ProcessorCount, 2, 16)` each (up to 32 simultaneous file parsers) and no configurable global cap or sequential scheduling option.
- **Root cause**: Hardcoded per-scanner DOP without a shared concurrency budget or configuration model.
- **Verification method**: Concurrency limit enforcement tests (global, mod, card), cancellation resource release test, repeated-scan heap retention check, canonical equivalence test across DOP 1/4/8/16, and TASK-11 real-world benchmarks (A–H).
- **Implemented changes**: Added `ScanConcurrencyOptions` (`MaxTotalConcurrency`, `MaxModConcurrency`, `MaxCardConcurrency`, `ScanSchedulingMode`) and shared `SemaphoreSlim` global gating across `ScanCoordinator`, `ModScanner`, and `CardScanner` while preserving deterministic array-indexed result storage. Tuned `ScanConcurrencyOptions.Default` to `4/4/8 Concurrent` based on TASK-11 measurements.
- **Regression tests**: `ConcurrencyBoundsTests` (7 tests).
- **Remaining limitations**: Peak working set still scales with concurrent decompression of large archives/cards; bounded 4/4/8 concurrency keeps working set well below the 32-worker spike observed in Config H (`777.3 MiB`).
- **Final status**: **RESOLVED** (`8b1e00c`, `7fec02c`).

### FIX-05 — Thread-safe and monotonic progress reporting
- **Original behavior**: Worker threads invoked `IProgress.Report` directly after CAS throttling, allowing preempted threads to publish older counts (progress regression). `ScanCoordinator` read 4 independent `Volatile.Read` counters without synchronization, empty directories emitted no scanning progress, and nested `Progress<T>` wrappers double-posted to the WPF Dispatcher.
- **Root cause**: Unserialized multi-worker progress publication without a single stage publisher.
- **Verification method**: Unit tests verifying monotonic progress within stages, consistent combined totals/percentages, final progress delivery, empty-directory progress, and suppression of late events on cancellation and restart.
- **Implemented changes**: Added `ScanProgressPublisher` serializing throttled (50 ms) and boundary-forced progress reports under a dedicated publish gate while workers update lock-free counters. Added monotonic guards to `ModScanner`/`CardScanner` and UI generation guarding to `MainViewModel`.
- **Regression tests**: `ProgressReportingTests` (6 tests).
- **Remaining limitations**: None.
- **Final status**: **RESOLVED** (`5f34309`).

### FIX-06 — Asynchronous and streaming export
- **Original behavior**: `SnapshotExporter.ExportJson` serialized the entire snapshot into a single managed string before synchronous file I/O; `ExportCsv` accumulated the entire CSV in a single `StringBuilder`. WPF export commands executed synchronously on the UI thread with no cancellation support.
- **Root cause**: Synchronous string-based export implementation and synchronous WPF commands.
- **Verification method**: Async JSON/CSV export tests, cancellation destination preservation, failed-export preservation, temporary file cleanup, concurrent rescan snapshot isolation, repeated export isolation, and 5,000-row streaming export test.
- **Implemented changes**: Implemented `ExportJsonAsync` (`JsonSerializer.SerializeAsync`) and `ExportCsvAsync` (buffered `StreamWriter` row streaming) with cancellation-aware atomic temp-file writes and reliable cleanup. Converted `MainViewModel` export commands to async with `IsExporting` re-entrancy protection.
- **Regression tests**: `SnapshotExporterTests` (8 new async/streaming tests, 10 total).
- **Remaining limitations**: `MainViewModel` does not expose a dedicated Cancel Export button (UI redesign out of scope), though `ExportJsonAsync`/`ExportCsvAsync` fully honor `CancellationToken`.
- **Final status**: **RESOLVED** (`72eb153`).

### FIX-07 — Export schema and local path privacy
- **Original behavior**: `SnapshotExporter.ExportJson` serialized `ScanSnapshot` internal domain records directly, exposing local absolute paths (`GameRoot`, `ModsRoot`, `CardsRoot`, `FileResult.FullPath`, `ModProvider.FullPath`, `CardDocument.FullPath`, and absolute paths embedded in diagnostic messages).
- **Root cause**: Direct serialization of internal domain models without an export DTO projection or path redaction policy.
- **Verification method**: Privacy tests asserting absence of absolute paths in default JSON, default CSV, and nested diagnostics while preserving relative paths, provider evidence, and original path-like mod GUIDs.
- **Implemented changes**: Introduced `ExportOptions(IncludeAbsolutePaths = false)` and explicit DTOs in `ExportModels.cs` (`JsonExportDocument` and nested DTOs). Default exports omit `FullPath`/`GameRoot`, replace scope roots with `<mods>`/`<cards>`, and sanitize rooted paths in diagnostic `SourcePath` and `Message` without altering mod identifiers.
- **Regression tests**: `ExportPrivacyTests` (6 tests).
- **Remaining limitations**: None. JSON `schemaVersion` remains `1` with compatible field names while omitting `fullPath` when `IncludeAbsolutePaths == false`.
- **Final status**: **RESOLVED** (`3abdea8`).

### FIX-08 — Resource coverage and completeness semantics
- **Original behavior**: Archives with a valid `manifest.xml` and malformed CSVs returned `FileResultStatus.Succeeded`, leaving `ModFileCounts.Failed == 0` and allowing `ScanSnapshot.CompletionState` to report `Completed` despite incomplete resource coverage. Additionally, `ListCoverage.GetCategoryCoverage` allowed a verified category entry to override `OverallState == Incomplete` even when an unreadable CSV had an unknown category.
- **Root cause**: Conflation of provider discovery completeness with resource coverage completeness, and lack of tracking for unknown-category CSV failures.
- **Verification method**: Unit and integration tests verifying provider identity preservation, absence of false `MissingResource`, verified-category isolation, conservative unknown-category invalidation, distinction between 0-CSV archives and failed CSVs, snapshot visibility, and JSON/CSV export visibility.
- **Implemented changes**: Added `ScanCompleteness` (`IsProviderDiscoveryComplete`, `IsResourceCoverageComplete`, `IsCardDiscoveryComplete`, `IncompleteResourceCoverageArchiveCount`) on `ScanSnapshot`, extended `ListCoverage` with `HasUnknownCategoryFailure`/`ApplicableCsvCount`/`FailedCsvCount`, updated `ScanCoordinator` so incomplete resource coverage marks the scan `Partial`, and added `completeness` to JSON export and `ModIncompleteCoverage` rows to CSV export.
- **Regression tests**: `ResourceCoverageSemanticsTests` (8 tests).
- **Remaining limitations**: None.
- **Final status**: **RESOLVED** (`4f13d11`).

### FIX-09 — Deterministic concurrency tests
- **Original behavior**: `ScanSessionControllerTests` mutated a non-thread-safe `List<ScanProgress>` from `Progress<T>` ThreadPool callbacks, and `WindowsIntegrationAndScaleTests.CancellationLatency_StopsWorkerPromptly` relied on `Task.Delay(500)` and `new Progress<ScanProgress>`.
- **Root cause**: Reliance on asynchronous ThreadPool `Progress<T>` and sleep-based synchronization in tests.
- **Verification method**: 30 consecutive runs of all 25 concurrency tests (`ScanSessionControllerTests|ProgressReportingTests|ConcurrencyBoundsTests|CancellationLatency`) in Release configuration with zero retries (`30/30` passed, 750/750 test executions passed, 0 failures, 0 timeouts, 0 deadlocks).
- **Implemented changes**: Replaced `List<ScanProgress>` with `ConcurrentQueue<ScanProgress>`, replaced `new Progress<ScanProgress>` + `Task.Delay(500)` with synchronous `DirectProgress<ScanProgress>` + explicit `.WaitAsync(TimeSpan.FromSeconds(5))` guards.
- **Regression tests**: `ScanSessionControllerTests`, `ProgressReportingTests`, `ConcurrencyBoundsTests`, `WindowsIntegrationAndScaleTests.CancellationLatency_StopsWorkerPromptly`.
- **Remaining limitations**: None.
- **Final status**: **RESOLVED** (`bb207a9`).

---

## 2. TASK-10 Real-World Diagnostics Investigation (Read-Only, Anonymized)

- **Target corpus**: Honey Select 2 DX installation (`6,729` `.zipmod` archives, `1,338` `.png` files under `UserData/chara`). No files were created, modified, moved, or deleted.
- **Observed aggregate results**:
  - Mod archives: `6,729` attempted, `6,729` succeeded, `0` skipped, `0` failed (`1` succeeded archive had incomplete CSV resource coverage: `CsvList | MalformedCsvRow | Malformed quoted CSV row at line 5`).
  - Character cards: `1,338` attempted, `1,273` succeeded (`1,240` `Present`, `23` `NoUarData`, `10` `EmptyInfoArray`), `0` skipped, `65` failed.
  - Distinct required GUIDs: `1,681`; total raw UAR references: `12,049`.
  - Outcomes: `11,509` `Resolved`, `499` `MissingMod` (`109` unique missing GUIDs across `116` cards), `10` `MissingResource` (categories: `352`: 4, `241`: 1, `247`: 1, `301`: 1, `316`: 1, `322`: 1, `348`: 1), `0` `IncompatibleGame`, `1` `MigrationCandidate` (non-provisional, 2 evidence providers), `30` `Indeterminate` (`28` `DuplicateGuid`, `2` `IncompleteListCoverage`).
  - Duplicate eligible GUIDs: `61` distinct GUIDs across `125` archives.
  - Reverse lookup consistency: `12,049 == 12,049` references, `1,681 == 1,681` distinct GUIDs, per-entry card/reference counts 100% consistent.
- **Classification of all 65 failed cards (0 internal parser defects)**:
  - **52 — Unsupported card format**: `【AIS_Clothes】` coordinate cards (explicitly out of scope for v0.1.0).
  - **13 — Input limit exceeded**:
    - `12` cards triggered `ExtendedSave | SizeLimitExceeded` while `BoundedMessagePackGuard.SkipBounded` skipped an unrelated plugin binary blob (`16.8 MiB`–`30.8 MiB` exceeding `MaxMessagePackBinaryBytes = 16 MiB`).
    - `1` card triggered `Png | SizeLimitExceeded` (`151,678,682` bytes / `144.6 MiB` exceeding `MaxCardFileBytes = 128 MiB`).
  - **0 — Internal parser defects**: Every single failure is an expected out-of-scope format or configured `InputLimits` boundary. Per specification, input limits were not weakened during stabilization. (Future option for owner consideration: allow `SkipBounded` to skip already-bounded `KKEx` slices up to `MaxKkexBlockBytes` without enforcing the smaller `MaxMessagePackBinaryBytes` allocation limit on skipped unrelated blobs.)
