# Verification plan and fixture specification (Phase 0 / T02)

Keep real game assets outside Git and CI. All Phase 2–5 automated tests rely on deterministic synthetic fixtures generated independently from [FILE_FORMATS.md](FILE_FORMATS.md), never by running the reader under test to produce expected values.

## 1. Regression oracle (prior external observations)

The values below were transcribed from earlier exploratory parsing of two independent private samples (`[atoz] rozaliya_cherry.zipmod` and `AI_002103.png`). They are retained as regression targets for optional local private checks and synthetic mirror fixtures. **Phase 0 status**: These private binary files are not present in this repository and were not re-executed during Phase 0.

### Archive oracle (`[atoz] rozaliya_cherry.zipmod`)
- `manifest.xml`: `schema-ver="1"`, `guid="atoz.rozaliya.cherry"`, `name="rozaliya"`, `version="2.1"`, `author="atoz"`, no `<game>` element (eligible for HS2), unknown optional extension `<AI_HeelsData>` ignored.
- Supported CSVs under `abdata/list/characustom/00/`:
  - `rozaliya_hair.csv` -> `(CategoryNo = 300, Slot = 1)`
  - `rozaliya_shoes.csv` -> `(CategoryNo = 247, Slot = 67)`
  - `rozaliya_top.csv` -> `(CategoryNo = 240, Slot = 1)`

### Card oracle (`AI_002103.png`)

| Ordinal | ModID | CategoryNo | Slot | LocalSlot | Property |
|---:|---|---:|---:|---:|---|
| 0 | `higeo.FaceMod` | 314 | 706 | 100002686 | `ChaFileFace.eyebrowId` |
| 1 | `eyelashesx9ml` | 315 | 154 | 100002567 | `ChaFileFace.eyelashesId` |
| 2 | `com.hooh.pogskin` | 231 | 0 | 100001641 | `ChaFileBody.skinId` |
| 3 | `com.hooh.pogskin` | 232 | 0 | 100001638 | `ChaFileBody.detailId` |
| 4 | `facepaintml997` | 313 | 1421 | 100002592 | `MakeupInfo.PaintID1` |
| 5 | `com.Boy2239.heels8` | 247 | 109 | 100001129 | `outfit.ChaFileClothes.ClothesShoes` |
| 6 | `Lesbianon.morepatterns` | 348 | 1253 | 100003503 | `outfit.ChaFileClothes.ClothesSocksPattern0` |

- Expected summary: 7 records, 6 distinct trimmed `ModID` values, 0 intersection with `atoz.rozaliya.cherry`.

---

## 2. Reproducible synthetic fixture catalog

In Phase 1–2 (`ZipModLens.Core.Tests`), implement independent builder helpers (`SyntheticZipmodBuilder`, `SyntheticCardBuilder`) that emit raw ZIP, XML, CSV, PNG, binary envelope, and MessagePack bytes directly from the wire format in [FILE_FORMATS.md](FILE_FORMATS.md).

### 2.1 Zipmod & `manifest.xml` fixtures

| Fixture ID | Construction | Expected outcome |
|---|---|---|
| `ZM-POS-01` | Valid ZIP with `manifest.xml` (`schema-ver="1"`, `guid="  com.hooh.pogskin  "`, no `<game>`, unknown `<AI_HeelsData/>`) + two characustom CSVs for categories `231` (slot `0`) and `232` (slot `0`). | Valid eligible provider; trimmed GUID `com.hooh.pogskin`; raw GUID preserved; universal compatibility; complete coverage for categories `231` and `232` with slot `0` indexed. |
| `ZM-POS-02` | Valid ZIP with `<game>Honey Select 2</game>` and `<game>AI Girl</game>`. | Eligible for HS2 (case-insensitive alias match on `"honey select 2"`). |
| `ZM-POS-03` | Valid ZIP mirroring `atoz.rozaliya.cherry` (`300/1`, `247/67`, `240/1`) plus an unrelated `abdata/studio/info/item.csv` and `abdata/list/map/map.csv`. | Eligible provider with exactly 3 character keys; Studio and map CSVs ignored without error. |
| `ZM-POS-04` | Valid ZIP with `<migrationInfo>` containing one `Migrate` (`guidOld`, numeric `category="247"`, `idOld="109"`, `idNew="200"`), one `MigrateAll`, one `StripAll`, and one `Migrate` with symbolic `category="fo_shoes"`. | All valid migration hints preserved; symbolic category flagged as unresolved-category hint rather than silently dropped. |
| `ZM-NEG-01` | Valid ZIP with `<game>Koikatsu</game>` only. | Provider parsed and visible with status `IncompatibleGame`. |
| `ZM-NEG-02` | Valid ZIP with missing `<guid>` or whitespace-only `<guid>   </guid>`. | `ParseError` (`MissingGuid`); provider excluded from eligible index. |
| `ZM-NEG-03` | Valid ZIP with `schema-ver="2"` or missing `schema-ver`. | `UnsupportedFormat`. |
| `ZM-NEG-04` | Valid ZIP with two root entries `manifest.xml` and `MANIFEST.XML` (crafted via raw ZIP central directory). | `ParseError` (`AmbiguousManifest`). |
| `ZM-NEG-05` | ZIP with `manifest.xml` containing `<!DOCTYPE foo ...>` (DTD / XXE attempt). | `ParseError` (`ProhibitedXmlDtd`); no external resolution attempted. |
| `ZM-NEG-06` | Truncated / corrupt ZIP bytes (invalid EOCD). | `InvalidArchive`. |
| `ZM-NEG-07` | Valid ZIP whose `manifest.xml` or CSV decompresses past T06 byte limit (zip-bomb guard). | `ParseError` (`SizeLimitExceeded`); read stops at limit without OOM. |

### 2.2 Character CSV fixtures

| Fixture ID | Construction | Expected outcome |
|---|---|---|
| `CSV-POS-01` | Two CSVs under `abdata/list/characustom/00/` with categories `231` and `232`, both containing `ID = 0`. | Two distinct keys `(231, 0)` and `(232, 0)`; complete coverage on both categories. |
| `CSV-POS-02` | UTF-8 with BOM (`EF BB BF`), CRLF line endings, trailing blank line after valid rows. | BOM stripped cleanly; parsing stops at blank line without error; complete coverage. |
| `CSV-NEG-01` | Row 4 header lacks `"ID"` column, or `"ID"` is not column 0. | Explicit incomplete coverage diagnostic (`UnexpectedCsvLayout`). |
| `CSV-NEG-02` | Row 5 contains non-integer ID (`abc`) or truncated row with missing ID field. | Explicit incomplete coverage diagnostic (`MalformedCsvRow`). |
| `CSV-NEG-03` | Data row contains RFC-4180 quoted field with embedded comma (e.g., `10,"Top, Red",...`). | Explicit compatibility warning or incomplete-coverage flag per T09 rule; ID never misparsed. |

### 2.3 PNG boundary fixtures

| Fixture ID | Construction | Expected outcome |
|---|---|---|
| `PNG-POS-01` | Minimal valid 1×1 PNG (`IHDR`, `IDAT`, `IEND` with length `0` and CRC `AE 42 60 82`) followed by valid HS2 envelope. | `PngReader` returns exact byte offset after `IEND` CRC. |
| `PNG-POS-02` | Valid PNG containing a `tEXt` chunk whose payload literally contains the 12-byte sequence `00 00 00 00 49 45 4E 44 AE 42 60 82` before the real `IEND`. | Structural chunk walker skips `tEXt` payload and stops ONLY at the real `IEND`. |
| `PNG-NEG-01` | Valid PNG ending immediately at `IEND` (no trailing bytes). | `UnsupportedFormat` (`ImageOnlyPng`, not a character card). |
| `PNG-NEG-02` | Truncated PNG chunk (declared chunk length exceeds remaining bytes) or missing `IEND`. | `ParseError`. |
| `PNG-NEG-03` | `IEND` chunk with non-zero length (`4`) or corrupted CRC (`00 00 00 00`). | `ParseError`. |

### 2.4 HS2 binary envelope & `BlockHeader` fixtures

| Fixture ID | Construction | Expected outcome |
|---|---|---|
| `ENV-POS-01` | Valid PNG + envelope with non-standard `userID` length (`12` bytes) and `dataID` length (`50` bytes), `loadProductNo = 100`, `marker = "【AIS_Chara】"`, `loadVersion = "1.0.0"`, `BlockHeader` with blocks stored out of directory order (`KKEx` at `pos = 0`, `Parameter2` after it). | Envelope parsed structurally without assuming 104 bytes; `KKEx` located via `dataBase + info.pos`; HS2 origin noted via `Parameter2`. |
| `ENV-POS-02` | Valid `【AIS_Chara】` envelope with `Parameter` only (no `Parameter2`/`GameInfo2`) and valid `KKEx` v3. | Parsed successfully; origin metadata reflects AI-Shoujo / no HS2-specific block. |
| `ENV-POS-03` | Valid `【AIS_Chara】` envelope with 16 trailing bytes after `dataBase + dataLength`. | Parsed with non-fatal warning `TrailingDataAfterPayload`. |
| `ENV-NEG-01` | Envelope with `marker = "【AIS_Clothes】"` or `"【KoiKatuChara】"`. | `UnsupportedFormat`. |
| `ENV-NEG-02` | Envelope with `loadVersion = "99.0.0"` or unparseable `"not-a-version"`. | `UnsupportedFormat` / `ParseError`. |
| `ENV-NEG-03` | `BlockHeader` with `pos < 0`, `size < 0`, `pos + size` `Int64` overflow, or `pos + size > dataLength`. | `ParseError` (`InvalidBlockInterval`). |
| `ENV-NEG-04` | `BlockHeader` with two nonempty blocks overlapping in byte range. | `ParseError` (`OverlappingBlocks`). |
| `ENV-NEG-05` | `BlockHeader` with two descriptors named `"KKEx"`. | `ParseError` (`DuplicateKkexDescriptor`). |
| `ENV-NEG-06` | `BlockHeader` with `"KKEx"` version `"2"` or `"4"`. | `UnsupportedFormat` (`UnsupportedKkexVersion`). |

### 2.5 `KKEx` & `UniversalAutoResolver` fixtures

| Fixture ID | Construction | Expected outcome |
|---|---|---|
| `UAR-POS-01` | Valid `KKEx` v3 containing 11 unrelated plugin keys (including nested binary blobs) plus `"com.bepis.sideloader.universalautoresolver"` with `[0, { "info": [7 nested ResolveInfo bins matching AI_002103 oracle] }]`. | 7 `ResourceReference` records in exact order, 6 distinct `ModID`s, unrelated plugin blobs skipped without allocation into domain model. |
| `UAR-POS-02` | Valid `KKEx` v3 using legacy key `"EC.Core.Sideloader.UniversalAutoResolver"` with 1 valid `ResolveInfo`. | 1 `ResourceReference` decoded; diagnostic note recording legacy UAR key. |
| `UAR-POS-03` | Valid card with no `KKEx` block, or `KKEx` map without UAR key, or UAR `PluginData` without `"info"` key. | Valid card with outcome `NoUarData`. |
| `UAR-POS-04` | Valid `KKEx` v3 with UAR `[0, { "info": [] }]` (explicitly empty array). | Valid card with 0 UAR references (distinct from `NoUarData`). |
| `UAR-NEG-01` | UAR `"info"` has 2 valid records and 1 malformed record (missing `ModID`, empty `ModID`, or non-map payload). | Card marked incomplete (`ParseError`); never silently drops the malformed record. |
| `UAR-NEG-02` | `KKEx` map contains deeply nested arrays exceeding T06 max depth inside an unrelated plugin value. | Bounded skip fails with `ParseError` (`DepthLimitExceeded`). |
| `UAR-NEG-03` | `KKEx` map contains duplicate `"com.bepis.sideloader.universalautoresolver"` keys or both primary and legacy UAR keys non-null. | `ParseError` (`AmbiguousUarPluginData`). |

### 2.6 Resolver, reverse lookup, and WPF checks

| Area | Synthetic scenario | Expected result |
|---|---|---|
| **Resolver: Exact match** | Card referencing `com.hooh.pogskin` `(231, 0)` and `(232, 0)` against `ZM-POS-01`. | Both references `Resolved` with provider path evidence. |
| **Resolver: MissingResource vs Indeterminate** | Remove category `232` from `ZM-POS-01` under complete coverage -> `(232, 0)` is `MissingResource`. Repeat when provider has incomplete CSV coverage -> `(232, 0)` is `Indeterminate`. | Distinct `MissingResource` vs `Indeterminate` outcomes. |
| **Resolver: MissingMod vs Indeterminate** | Complete mod scan with absent GUID -> `MissingMod`. Partial/cancelled scan or failed manifest read -> `Indeterminate`. | Negative conclusion gated by complete provider discovery. |
| **Resolver: IncompatibleGame** | Only provider for GUID has `<game>Koikatsu</game>`. | Surface `IncompatibleGame` reason instead of bare `MissingMod`. |
| **Resolver: DuplicateGuid** | Two eligible archives declare the same trimmed GUID. | Providers marked `DuplicateGuid`; affected references return `Indeterminate`. |
| **Resolver: MigrationCandidate** | Absent GUID matches an eligible provider's `<migrationInfo>` (`Migrate`, `MigrateAll`, or `StripAll`). | `MigrationCandidate` with migration hint evidence; never rewritten. |
| **Resolver: Case sensitivity** | Provider GUID `com.Example.Mod` vs card `ModID` `com.example.mod`. | No match (ordinal case-sensitive), matching HS2 Sideloader. |
| **Reverse lookup** | Card A references `com.hooh.pogskin` twice (`231/0`, `232/0`); Card B references `com.hooh.pogskin` once (`231/0`). | Distinct card count = `2`; raw reference count = `3`; drill-down preserves all 3 properties. |
| **WPF & Export** | Cancel mid-scan and immediately restart; scan directory with unreadable folder; export CSV containing `=cmd|...` formula prefix in mod name. | No stale rows from cancelled scan; inaccessible folder reported in diagnostics; CSV neutralizes formula prefix while JSON retains raw value; input files unmodified. |

---

## 3. Private sample verification procedure (local only)

Real HS2 DX archives and character cards must never be committed to Git or uploaded to CI.

1. Place private samples in an external directory outside the repository (e.g., `D:\Samples\HS2\`) and point local integration tests to it via environment variable `ZIPMODLENS_PRIVATE_SAMPLES_DIR`.
2. When `ZIPMODLENS_PRIVATE_SAMPLES_DIR` is unset or missing, xUnit private integration tests must report **Skipped** (never Passed).
3. Before running private integration tests, compute and record SHA-256 hashes of all files under `ZIPMODLENS_PRIVATE_SAMPLES_DIR`; re-verify identical hashes after the scan to confirm strict read-only behavior.
4. For the `AI_002103.png` + `[atoz] rozaliya_cherry.zipmod` oracle pair, assert exact match against Section 1 tables and record the local run separately from CI in [PROGRESS.md](PROGRESS.md).

## 4. Build and test execution policy (Phase 1+)

- After T04, run `dotnet build -c Release` and `dotnet test -c Release` from the solution root after each task.
- Record command, OS/runtime, pass/fail/skip counts, and any failures in [PROGRESS.md](PROGRESS.md).
- For T22 (Windows verification), record corpus counts, wall time, peak working set, cancellation latency, pre/post input SHA-256 hashes, and clean Windows x64 launch behavior.
