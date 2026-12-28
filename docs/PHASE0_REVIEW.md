# Phase 0 Specification Review and Gate 0 Assessment (T03)

## 1. Review summary

`SPEC.md` and `docs/ARCHITECTURE.md` were reviewed against the pinned upstream evidence in [REFERENCES.md](REFERENCES.md), the reconciled format contract in [FILE_FORMATS.md](FILE_FORMATS.md), and the fixture plan in [TESTING.md](TESTING.md). No irreconcilable architectural contradictions were found. All implementation-critical format rules required for Phases 1–3 are now verified and traceable.

## 2. Corrections and clarifications applied to baseline docs

| Document | Original baseline | Verified correction / clarification | Evidence |
|---|---|---|---|
| `SPEC.md` | Left GUID comparison and HS2 game aliases as TBD for T00. | Pinned GUID normalization (`Trim()` only), comparison (`StringComparer.Ordinal`, case-sensitive), and HS2 game aliases (`hs2`, `honeyselect2`, `honey select 2`, or absent `<game>`). | `BepisPlugins@0be3f196` `Core.Sideloader.cs`, `HS2.Sideloader.cs`, `Core.Sideloader.Manifest.cs`, `Core.UAR.cs`. |
| `docs/FILE_FORMATS.md` | Left the 104-byte card envelope between PNG `IEND` and `BlockHeader` length unverified. | Documented the exact variable-length field layout (`loadProductNo`, `marker`, `loadVersion`, `language`, `userID`, `dataID`, `headerLength`, `BlockHeader`, `dataLength`) and reconciled `4 + 16 + 6 + 4 + 37 + 37 = 104` bytes. | `KKManager@71d7c851` `CardLoader.cs`, `AiCard.cs`. |
| `docs/FILE_FORMATS.md` & `docs/ARCHITECTURE.md` | Mentioned only `com.bepis.sideloader.universalautoresolver` as the UAR key in `KKEx`. | Added legacy key `EC.Core.Sideloader.UniversalAutoResolver` (`UARExtIDOld`) and explicit ambiguity handling if both keys appear. | `BepisPlugins@0be3f196` `Core.UAR.cs`, `Core.UAR.Hooks.cs`. |
| `docs/FILE_FORMATS.md` | Implied CSV ID parsing by header name without noting upstream column-0 and quoting behavior. | Documented that upstream `Lists.LoadCSV` uses naive `Split(',')` without RFC-4180 quoting and `GenerateResolutionInfo` reads column `0` (`ID`). ZipModLens validates the `"ID"` header and flags unexpected layouts or quoted-comma ambiguity as incomplete coverage. | `BepisPlugins@0be3f196` `Core.Sideloader.ListLoader.cs`, `Core.Sideloader.ZipmodInfo.cs`, `Core.UAR.cs`. |
| `docs/TESTING.md` | Listed high-level synthetic test areas without concrete byte/schema recipes. | Expanded into concrete positive and negative fixture recipes (`ZM-*`, `CSV-*`, `PNG-*`, `ENV-*`, `UAR-*`, Resolver, Reverse Lookup, WPF) and a formal local private-sample verification procedure. | Reconciled with `FILE_FORMATS.md`. |

## 3. Open owner decisions (non-blocking for Phase 1)

1. **`.zip` archive discovery in `mods/`**: Upstream HS2 Sideloader loads both `.zipmod` and `.zip` files (`Core.Sideloader.cs`), whereas `SPEC.md` R2 currently specifies `.zipmod` files only. Owner should confirm before T14 whether v0.1.0 scans `.zipmod` only or both `.zipmod` and `.zip`.
2. **Symbolic `category` names in `<migrationInfo>` `Migrate` entries**: Upstream `Manifest.LoadMigrationInfo` parses symbolic `AIChara.ChaListDefine.CategoryNo` enum names using `Assembly-CSharp.dll`. Without referencing game assemblies, `MigrateAll`, `StripAll`, and numeric `category` values work directly; for symbolic names (e.g., `fo_shoes`), owner should confirm before T08/T16 whether to maintain a verified static HS2 `CategoryNo` name-to-int table or treat unresolved symbolic-category `Migrate` hints as GUID-level `MigrationCandidate` / `Indeterminate` with a diagnostic.
3. **Project license**: `BepisPlugins` (LGPL-3.0) and `KKManager` (GPL-3.0) were used strictly for clean-room format verification without copying code; planned NuGet packages are MIT / Apache-2.0. ZipModLens's own license remains undecided until owner direction (before T23).

## 4. Remaining technical risks

- **Private sample live verification not yet executed**: Real HS2 `.zipmod` and `.png` samples are kept outside the repository and were not re-parsed in Phase 0. Live verification against private samples will run locally after Phase 2 parsers exist and will be reported separately from CI.
- **Unobserved envelope/plugin versions**: Real-world HS2 cards may occasionally carry `loadVersion` values other than `1.0.0` or non-zero UAR `PluginData.version`. Parsers will reject unknown versions explicitly as `UnsupportedFormat` rather than silently misparsing, and can be expanded if verified evidence appears.
- **CSV edge cases in community mods**: Community-authored zipmods may contain malformed CSV rows, trailing whitespace, BOMs, or quoted fields containing commas that diverge from upstream `Split(',')`. Incomplete-coverage diagnostics prevent false `MissingResource` claims.

## 5. Gate 0 Assessment: **PASS**

- **T00**: Passed — upstream sources pinned to immutable commits, all 12 technical topics and licenses verified.
- **T01**: Passed — complete structural format contract reconciled with upstream sources; zero hardcoded offsets or signature scanning.
- **T02**: Passed — reproducible synthetic fixture catalog and private-sample procedure documented.
- **T03**: Passed — `SPEC.md` and `docs/ARCHITECTURE.md` reviewed and aligned; open owner decisions recorded without expanding scope.
- **Readiness**: Phase 1 (`T04`–`T06`) may begin upon explicit user authorization.
