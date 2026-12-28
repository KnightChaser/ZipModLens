# Architecture

## Boundaries

| Project | Target | Responsibility |
|---|---|---|
| src/ZipModLens.Core | net10.0 | Stream readers, immutable domain records, indexing, resolution and report projection |
| src/ZipModLens.Wpf | net10.0-windows | WPF views, CommunityToolkit.Mvvm view models, pickers, settings and scan lifecycle |
| tests/ZipModLens.Core.Tests | net10.0 | xUnit tests, synthetic builders and optional local integration checks |

Wpf and Tests reference Core. Core has no UI, dispatcher, game or plugin dependency. Use System.IO.Compression, a restricted XmlReader and MessagePack-CSharp. Pin reviewed package versions during scaffolding. No runtime adapter framework is needed.

## Data flow

1. ScanCoordinator captures immutable roots and options. Assign a scan ID and cancellation token. Use bounded file concurrency and a bounded queue. Each worker owns and disposes its streams.
2. ZipModReader reads metadata and selected entry streams. ManifestReader returns ModManifest and compatibility evidence. ResourceListReader records ResourceKey values and category coverage. ModInventory maps each GUID to all provider records.
3. PngReader returns the first byte after IEND. HS2CardReader owns envelope rules. ExtendedSaveReader locates the UAR plugin (`com.bepis.sideloader.universalautoresolver` or legacy `EC.Core.Sideloader.UniversalAutoResolver`). UarReader yields ResourceReference records. Keep unrelated plugin blobs out of the domain model.
4. DependencyResolver consumes immutable indexes. Return a decision, evidence paths and diagnostic codes for each reference. Build the reverse index from all decoded references, including unresolved ones. Sort results deterministically by relative path and record index.
5. Publish immutable ScanSnapshot objects. Throttle UI updates, discard stale scan IDs and await worker shutdown on cancellation. Export from one captured snapshot.

## Contracts

- ResourceReference carries ModId, CategoryNo, Slot, optional LocalSlot, Property and source ordinal.
- Provider carries source path, manifest, compatibility, resource keys and list coverage. Keep unknown coverage distinct from an empty list.
- FileResult carries status, optional value and diagnostics. Diagnostic carries code, severity, source, stage, optional offset and English explanation.
- ScanSnapshot carries scan ID, scope, completion state, counts, file results, decisions and reverse index. Never retain open streams.

## Input limits

Validate offsets using checked arithmetic and remaining lengths before allocation or seeks. Bound actual decompressed reads as well as declared sizes. Prohibit DTDs, external XML resolution, unsafe object activation and typeless deserialization. Bound MessagePack depth, strings, binary fields and collection counts even when skipping values. Reject ambiguous duplicate critical keys. Treat limit violations as explicit incomplete results. T06 must document concrete limits and test both sides of each boundary.

## Export

JSON preserves nested records, diagnostics and completeness under schemaVersion 1. CSV uses UTF-8, quoted fields and one row per reference plus diagnostic-only rows for failed files. Include scanState, cardPath, modId, categoryNo, slot, property, outcome, providerPath and diagnosticCode. Neutralize spreadsheet formula prefixes in CSV while retaining raw values in JSON. Use stable ordering and temporary output files outside the game tree.
