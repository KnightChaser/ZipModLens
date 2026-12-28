# Input formats and parser contract (Phase 0 / T01)

This specification reconciles prior exploratory sample observations with the upstream sources pinned in [REFERENCES.md](REFERENCES.md). Exploratory sample numbers are regression targets only and must never be hardcoded in production parsers.

## 1. Zipmod archives

### 1.1 Archive container and discovery
- Zipmod files are standard ZIP archives inspected in place via `System.IO.Compression.ZipArchive` (read-only, never extracted to disk).
- **Upstream note**: HS2 Sideloader loads both `.zipmod` and `.zip` files recursively under `mods/`. In v0.1.0, `SPEC.md` scopes discovery to `.zipmod` (see [PHASE0_REVIEW.md](PHASE0_REVIEW.md) for the `.zip` open decision).
- Corrupt ZIP headers, unsupported compression methods, unreadable streams, or decompressed entries exceeding configured T06 limits produce `InvalidArchive` or `ParseError` and isolate the failing file without aborting the scan.

### 1.2 `manifest.xml`
- **Location**: Root archive entry matching `manifest.xml` case-insensitively (using normalized `/` separators, no leading path segment).
  - Missing `manifest.xml` -> `InvalidArchive` / `MissingManifest`.
  - Multiple root `manifest.xml` entries (e.g., case variants in one ZIP) -> `ParseError` (ambiguous manifest; never pick arbitrarily).
- **XML safety**: Parse with `XmlReader` using `DtdProcessing.Prohibit` and `XmlResolver = null`, bounded by T06 decompressed byte limits.
- **Schema and fields**:
  - Root element must exist and have attribute `schema-ver="1"` (exact match). Any other value or missing attribute -> `UnsupportedFormat`.
  - Child elements `<guid>`, `<name>`, `<version>`, `<author>`, `<website>`, `<description>`: read text content and `Trim()`.
  - `<guid>` is required. Null, empty, or whitespace-only `<guid>` -> `ParseError`. Preserve raw trimmed string; never coerce to UUID.
  - **GUID comparison**: Trim leading/trailing whitespace and compare with `StringComparer.Ordinal` (case-sensitive), matching HS2 Sideloader.
  - **Game compatibility (`<game>`)**: Collect all `<game>` child elements (preserve raw values; compare trimmed, lowercased via `ToLowerInvariant()`).
    - Zero non-empty `<game>` elements -> **Universal (Eligible for HS2)**.
    - One or more non-empty `<game>` elements -> **Eligible for HS2** iff at least one value matches `{ "hs2", "honeyselect2", "honey select 2" }`; otherwise **IncompatibleGame** (keep provider visible with its declared games).
  - **Unknown extensions**: Ignore unknown optional elements (e.g., `AI_HeelsData`, `headPresetInfo`, `faceSkinInfo`) without failing or inferring dependencies.

### 1.3 Migration metadata (`<migrationInfo>`)
- Optional `<migrationInfo>` child element containing zero or more `<info>` elements.
- Attributes per `<info>`:
  - `migrationType`: optional; omitted/whitespace defaults to `Migrate`. Supported values: `Migrate`, `MigrateAll`, `StripAll`. Unknown values record a non-fatal diagnostic and skip that `<info>` entry.
  - `guidOld`: required non-empty trimmed string.
  - `guidNew`: optional trimmed string; defaults to the enclosing manifest's `GUID` when omitted/whitespace. Required for `Migrate`.
  - For `Migrate` only: `category` (raw string: integer or `ChaListDefine.CategoryNo` enum name), `idOld` (`int`), `idNew` (`int`).
  - For `MigrateAll` and `StripAll`: `category`, `idOld`, `idNew` are not required.
- **v0.1.0 behavior**: Record parsed migration hints on the provider. Never execute or rewrite mappings. Because ZipModLens has no `Assembly-CSharp.dll` dependency, numeric `category` strings match directly, `MigrateAll`/`StripAll` match by `guidOld`, and symbolic `category` names (e.g., `fo_shoes`) that cannot be mapped to an integer must be recorded explicitly so they never cause silent false `MissingMod` results.

### 1.4 Character resource CSV lists
- **Supported entry paths**: `.csv` entries whose normalized archive path starts with `abdata/list/characustom/` (case-insensitive; upstream checks `StartsWith("abdata/list/characustom", OrdinalIgnoreCase)`). Studio (`abdata/studio/info/`) and map (`abdata/list/map/`) CSVs are ignored for character card resolution.
- **Structure** (UTF-8, BOM-aware):
  - Row 1: first comma-separated field is `categoryNo` (`int`, trimmed).
  - Row 2: first field is `distributionNo` (`int`, trimmed).
  - Row 3: first field is `filePath` (string, trimmed).
  - Row 4: header column names (`lstKey`, comma-separated, trimmed).
  - Rows 5+: item rows until EOF or a line containing no comma (matching upstream `Lists.LoadCSV` stop condition; empty trailing lines stop parsing).
- **ID extraction and coverage**:
  - Locate the `"ID"` column by header name in Row 4 (case-sensitive `"ID"`, matching upstream `lstKey.IndexOf("ID")`). In standard HS2 lists, `"ID"` is column `0` (upstream `GenerateResolutionInfo` reads `kv.Value[0]`).
  - If Row 4 lacks `"ID"`, if `"ID"` is not at column `0`, if a row is truncated before the `"ID"` column, or if an ID cell fails `int.TryParse`, mark the CSV / category coverage as **incomplete** with a diagnostic rather than silently claiming complete coverage.
  - **Quoting caveat**: Upstream `Lists.LoadCSV` uses naive `Split(',')` without RFC-4180 quote handling. ZipModLens should detect quoted fields containing commas and either parse RFC-4180 safely while emitting a compatibility warning or mark the row/file coverage incomplete if ambiguous; never misparse an ID cell.
  - **Zero slots**: `Slot == 0` is valid and must be indexed.
- **Exploratory regression oracle** (`[atoz] rozaliya_cherry.zipmod`, `guid = atoz.rozaliya.cherry`, `schema-ver = 1`, no `<game>`):

| CSV under `abdata/list/characustom/00/` | Category | ID |
|---|---:|---:|
| `rozaliya_hair.csv` | 300 | 1 |
| `rozaliya_shoes.csv` | 247 | 67 |
| `rozaliya_top.csv` | 240 | 1 |

---

## 2. HS2 / AI-Shoujo character card PNGs

### 2.1 PNG structural boundary
- Validate the 8-byte PNG signature: `89 50 4E 47 0D 0A 1A 0A`.
- Walk chunks sequentially from byte 8:
  1. `length`: big-endian unsigned 32-bit integer (`uint32`). Per W3C PNG-3, `length` must not exceed `2^31 - 1` (`0x7FFFFFFF`) and must fit within remaining stream length (checked arithmetic).
  2. `type`: 4 ASCII bytes.
  3. `data`: `length` bytes (skip or verify bounds without unbounded allocation).
  4. `crc`: 4-byte CRC-32 (big-endian). For `IEND`, require `length == 0` and CRC bytes `AE 42 60 82`.
- Stop immediately after the 4-byte CRC of `IEND`. Let `pngEnd` be this byte offset.
  - If `pngEnd == stream.Length`: valid image-only PNG with no game envelope (`UnsupportedFormat` / `NotACharacterCard`).
  - Truncated signature, invalid chunk length, missing `IEND`, non-zero `IEND` length, or bad `IEND` CRC -> `ParseError`.
  - **Prohibited**: Never scan arbitrary bytes for `IEND`, `lstInfo`, `KKEx`, or `ModID`.

### 2.2 Variable-length binary envelope
Starting at `pngEnd`, read fields sequentially using little-endian binary encoding and .NET `BinaryReader` 7-bit-encoded length-prefixed UTF-8 strings (LEB128 unsigned byte count <= T06 max string limit):

| Order | Field | Type | Signedness / Encoding | Validation & Failure Behavior |
|---:|---|---|---|---|
| 1 | `loadProductNo` | `Int32` | 4-byte LE signed | Must be readable; observed `100` for AI/HS2. Record value; reject negative values as `ParseError`. |
| 2 | `marker` | `String` | 7-bit-len UTF-8 | Must equal `"【AIS_Chara】"` (`U+3010 AIS_Chara U+3011`). `"【AIS_Clothes】"` and other game markers (`【KoiKatuChara】`, etc.) -> `UnsupportedFormat`. |
| 3 | `loadVersion` | `String` | 7-bit-len UTF-8 | Must parse as `System.Version` (e.g., `1.0.0`). Reject unparseable version strings as `ParseError`; reject unsupported major versions if outside `0.x`/`1.x` as `UnsupportedFormat` (observed: `1.0.0`). |
| 4 | `language` | `Int32` | 4-byte LE signed | Read and preserve as metadata (observed `0` or game language ID). |
| 5 | `userID` | `String` | 7-bit-len UTF-8 | Variable-length string (commonly 36-byte UUID, never assumed fixed). |
| 6 | `dataID` | `String` | 7-bit-len UTF-8 | Variable-length string (commonly 36-byte UUID, never assumed fixed). |
| 7 | `headerLength` | `Int32` | 4-byte LE signed | Must satisfy `0 < headerLength <= min(remainingBytes, T06MaxHeaderBytes)`. |
| 8 | `blockHeaderBytes` | `byte[]` | `headerLength` bytes | MessagePack `BlockHeader` map (Section 2.3). |
| 9 | `dataLength` | `Int64` | 8-byte LE signed | Must satisfy `0 <= dataLength <= remainingBytesAfterDataLength`. |
| 10 | `dataRegion` | `byte[]` | `dataLength` bytes | Starts at `dataBase = stream.Position` immediately after `dataLength`. |

- **Trailing-byte policy**: Standard HS2 cards end at `dataBase + dataLength == stream.Length`. If `dataBase + dataLength > stream.Length`, fail with `ParseError` (truncated payload). If `dataBase + dataLength < stream.Length`, emit a non-fatal warning diagnostic (`TrailingDataAfterPayload`) and still parse `dataRegion` within `[dataBase, dataBase + dataLength)`.
- **AI-Shoujo vs HS2 origin**: `"【AIS_Chara】"` is shared by AI-Shoujo and HS2. Presence of `Parameter2` or `GameInfo2` in `BlockHeader.lstInfo` indicates an HS2-saved card; absence indicates an AI-Shoujo-origin card (which HS2 can also load). Both are parsed structurally; origin evidence may be surfaced as card metadata.

#### Reconciliation with prior exploratory observation (`AI_002103.png`)

| Offset | Bytes | Verified interpretation |
|---:|---:|---|
| `0` | `126793` | PNG through `IEND` (`pngEnd = 126793`) |
| `126793` | `104` | `loadProductNo` (4, `100`) + `marker` (16, `"【AIS_Chara】"`) + `loadVersion` (6, `"1.0.0"`) + `language` (4) + `userID` (37, 1+36) + `dataID` (37, 1+36) = `104` bytes |
| `126897` | `4` | `headerLength = 352` (`Int32` LE) |
| `126901` | `352` | MessagePack `BlockHeader` (`lstInfo` with 8 descriptors) |
| `127253` | `8` | `dataLength = 1685067` (`Int64` LE) |
| `127261` | `20550` | Seven game blocks (`dataBase = 127261`) |
| `147811` | `1664517` | `KKEx` block (`pos = 20550`, `size = 1664517`, `version = "3"`) |
| `1812328` | `0` | EOF (`127261 + 1685067 = 1812328`) |

### 2.3 Block Directory (`BlockHeader`)
- Decoded with `MessagePackReader` (bounded by T06 depth, collection, and string limits; no typeless deserialization).
- Root value must be a MessagePack map containing `"lstInfo"` -> array of descriptor maps. Reject duplicate `"lstInfo"` keys.
- Each descriptor map must supply:
  - `"name"` (`string`)
  - `"version"` (`string`)
  - `"pos"` (`Int64`)
  - `"size"` (`Int64`)
- **Interval validation** (using checked `Int64` arithmetic):
  - Reject `pos < 0`, `size < 0`, `pos + size` overflow, or `pos + size > dataLength` (or `dataBase + pos + size > stream.Length`) -> `ParseError`.
  - Directory order may differ from physical byte order; sort nonempty intervals (`size > 0`) by `pos` and reject any overlap (`prev.pos + prev.size > curr.pos`) -> `ParseError`.
  - Reject multiple descriptors with `name == "KKEx"` -> `ParseError` (ambiguous `KKEx` block).

### 2.4 `ExtendedSave` (`KKEx`) and `UniversalAutoResolver`
- Locate the descriptor with `name == "KKEx"` (exact ordinal match).
  - If absent: card is valid with outcome `NoUarData`.
  - If `version != "3"`: fail with `UnsupportedFormat` (unknown `KKEx` version; legacy v1/v2 trailing format is KK-only and not used in HS2).
  - If `size == 0`: fail with `ParseError` (empty `KKEx` block is not valid MessagePack).
- Decode the `KKEx` slice `[dataBase + pos, dataBase + pos + size)` using `MessagePackReader`:
  - Root must be a MessagePack map of `string` (plugin ID) -> `PluginData` (or `nil`).
  - Reject duplicate target UAR plugin keys within the map (`ParseError`).
  - Skip unrelated plugin values using bounded structural skipping (never allocate full byte arrays or deserialize unrelated plugin payloads into the domain model).
- **Target UAR plugin key selection**:
  - Primary key: `"com.bepis.sideloader.universalautoresolver"`.
  - Legacy key: `"EC.Core.Sideloader.UniversalAutoResolver"`.
  - If neither key is present (or its value is `nil`): outcome `NoUarData`.
  - If both keys are present and non-null: emit a diagnostic and treat as `ParseError` / ambiguous (or document explicit precedence if ever observed in HS2).
- **`PluginData` decoding**:
  - Must be a 2-element MessagePack array `[version, data]`:
    - Element `0`: `int` (`version`, observed `0`; reject non-integer). If `version != 0`, emit `UnsupportedFormat` unless verified otherwise.
    - Element `1`: `nil` or a MessagePack map (`string` -> value). If `nil` or `"info"` key is absent -> `NoUarData`.
  - Inside `data`, locate `"info"` (reject duplicate `"info"` keys):
    - If `"info"` is `nil` -> `NoUarData`.
    - Must be a MessagePack array. If length is `0` -> valid card with **zero UAR references** (distinct from `NoUarData`).
    - Each element must be a MessagePack `bin` (`byte[]`) slice representing one nested `ResolveInfo`.
- **Nested `ResolveInfo` decoding**:
  - Each `bin` slice must decode as a single MessagePack map (reject trailing bytes inside the slice or duplicate critical keys).
  - Required fields:
    - `"ModID"` (`string`, trim for matching, preserve raw; empty/null/non-string -> malformed record)
    - `"Slot"` (`int`; `0` is valid)
    - `"CategoryNo"` (`int`)
  - Diagnostic / optional fields:
    - `"LocalSlot"` (`int`, optional/diagnostic only)
    - `"Property"` (`string`, optional/diagnostic; preserve exact casing)
    - `"Author"`, `"Website"`, `"Name"` (`string`, optional metadata)
  - Preserve original record order and source ordinal (`0..N-1`).
  - If any record in `"info"` is malformed or exceeds limits, mark the card **incomplete** (`ParseError`) while retaining diagnostics (never silently drop malformed records).

## 3. Verified vs. inferred vs. unverified boundary

| Category | Items |
|---|---|
| **Verified from pinned upstream code** | `manifest.xml` schema-ver `1`, trimmed ordinal GUID comparison, HS2 `GameNameList` (`hs2`, `honeyselect2`, `honey select 2`), duplicate GUID runtime tie-breaker, `abdata/list/characustom` CSV 4-row header + `Split(',')`, `【AIS_Chara】` envelope fields (`loadProductNo`, `marker`, `loadVersion`, `language`, `userID`, `dataID`, `headerLength`, `BlockHeader`, `dataLength`), `BlockHeader` MessagePack map, `KKEx` v3 `Dictionary<string, PluginData>`, `PluginData` `[version, data]`, UAR keys (`UARExtID`, `UARExtIDOld`), `ResolveInfo` map keys (`ModID`, `Slot`, `LocalSlot`, `Property`, `CategoryNo`, `Author`, `Website`, `Name`), `MigrationInfo` XML schema. |
| **Inferred / Defensive policy** | Exact byte breakdown of `AI_002103.png`'s 104-byte envelope (`4+16+6+4+37+37=104`, matches arithmetic but original binary was not re-read in Phase 0); rejecting duplicate root `manifest.xml` or duplicate `KKEx` descriptors; warning on trailing bytes after `dataBase + dataLength`; bounded `MessagePackReader` limits (concrete numbers to be finalized in T06). |
| **Unverified / Open** | Exact `AIChara.ChaListDefine.CategoryNo` enum-name-to-integer table (lives in game `Assembly-CSharp.dll`, needed only for symbolic `category` names in `<migrationInfo>` `Migrate` entries); whether any real HS2 cards use `loadVersion` other than `1.0.0` or `PluginData.version` other than `0`; whether `.zip` archives (not just `.zipmod`) should be scanned by default. |
