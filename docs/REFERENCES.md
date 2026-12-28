# Reference research ledger (Phase 0 / T00)

All upstream technical findings in this document were verified directly against pinned repository commits and public specifications. Clean-room boundary: ZipModLens documents interoperability rules from upstream sources and implements its own standalone parsers from scratch without copying GPL/LGPL source code or referencing game assemblies. Product licensing for ZipModLens remains undecided by the owner.

## Pinned upstream sources and licenses

| Source | Immutable revision / edition | License | Permalink | Relevance to HS2 DX |
|---|---|---|---|---|
| [IllusionMods/BepisPlugins](https://github.com/IllusionMods/BepisPlugins) | `0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a` | LGPL-3.0 ([LICENSE](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/LICENSE)) | [Tree](https://github.com/IllusionMods/BepisPlugins/tree/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a) | Authoritative runtime implementation for HS2 Sideloader, `manifest.xml`, CSV list loading, migrations, `ExtendedSave` (`KKEx`), and `UniversalAutoResolver`. |
| [IllusionMods/KKManager](https://github.com/IllusionMods/KKManager) | `71d7c85178e427d59343e83579c28bdc2e6d6aab` | GPL-3.0 ([LICENSE](https://github.com/IllusionMods/KKManager/blob/71d7c85178e427d59343e83579c28bdc2e6d6aab/LICENSE)) | [Tree](https://github.com/IllusionMods/KKManager/tree/71d7c85178e427d59343e83579c28bdc2e6d6aab) | Standalone C# reader for `【AIS_Chara】` (AI/HS2) card envelopes, `BlockHeader`, `PluginData`, and offline zipmod manifests. No external card-parsing library is used; `KKManager.Core` implements `CardLoader` and `AiCard` directly using `MessagePack`. |
| [W3C PNG Specification](https://www.w3.org/TR/png-3/) | Third Edition (W3C Recommendation) | W3C Document License | [PNG-3](https://www.w3.org/TR/png-3/) | Authoritative PNG signature, chunk layout (big-endian `uint32` length `<= 2^31 - 1`, 4-byte type, data, 4-byte CRC-32), and zero-length `IEND` (`00 00 00 00 49 45 4E 44 AE 42 60 82`). |
| [msgpack/msgpack](https://github.com/msgpack/msgpack) | `8aa09e2a6a9180a49fc62ecfefe149f063cc5e4b` | CC0 / Public spec | [spec.md](https://github.com/msgpack/msgpack/blob/8aa09e2a6a9180a49fc62ecfefe149f063cc5e4b/spec.md) | Wire encoding for maps, arrays, binary (`bin`), strings (`str`), and integers. |
| [MessagePack-CSharp](https://github.com/MessagePack-CSharp/MessagePack-CSharp) | `v3.2.0` (`67ecc6e9f91c17d7561b5f52f2740889b8e03464`) | MIT | [Tag v3.2.0](https://github.com/MessagePack-CSharp/MessagePack-CSharp/tree/67ecc6e9f91c17d7561b5f52f2740889b8e03464) | Planned NuGet dependency (`MessagePack`). Provides low-level `MessagePackReader` and `MessagePackSecurity.UntrustedData` (depth and hash-collision protections; security fixes included in `v3.1.7+` and `v3.2.0`). |
| [CommunityToolkit/dotnet](https://github.com/CommunityToolkit/dotnet) | NuGet `CommunityToolkit.Mvvm` (pin in T04) | MIT | [Repo](https://github.com/CommunityToolkit/dotnet) | Planned WPF MVVM toolkit. |
| [xunit/xunit](https://github.com/xunit/xunit) | NuGet `xunit` (pin in T04) | Apache-2.0 | [Repo](https://github.com/xunit/xunit) | Planned unit test framework. |

## Verified technical findings

### 1. Sideloader `manifest.xml` parsing rules
- **Source**: `IllusionMods/BepisPlugins` @ `0be3f196` — [`src/Core_Sideloader/Core.Sideloader.Manifest.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/Core.Sideloader.Manifest.cs) (`Manifest(Stream)`, `Manifest.LoadFromZip`, `Manifest.LoadMigrationInfo`).
- **Secondary**: `IllusionMods/KKManager` @ `71d7c851` — [`src/KKManager.Core/Data/Zipmods/Manifest.cs`](https://github.com/IllusionMods/KKManager/blob/71d7c85178e427d59343e83579c28bdc2e6d6aab/src/KKManager.Core/Data/Zipmods/Manifest.cs) (`Manifest.LoadFromZip`).
- **Observed rules**:
  - Root entry name is `manifest.xml` (case-insensitive lookup in SharpZipLib and KKManager). Missing `manifest.xml` rejects the archive.
  - Root element must exist and carry attribute `schema-ver="1"` (exact string comparison against `"1"`).
  - Scalar fields `<guid>`, `<name>`, `<version>`, `<author>`, `<website>`, `<description>` are read via `.Element(...)?.Value.Trim()`.
  - Missing `<guid>` (`manifest.GUID == null`) causes `LoadFromZip` to reject the archive. Note: `Manifest.LoadFromZip` checks `== null`, whereas `Sideloader.GetManifest` rejects empty/whitespace GUIDs (`guid.Trim().Length == 0`). ZipModLens treats null, empty, and whitespace-only GUIDs as invalid.
  - `<game>` elements: `BepisPlugins` reads `Root.Elements("game")` (case-sensitive element name), trims each value, and drops empty entries. `KKManager` matches element name `game` case-insensitively.
  - Unknown optional child elements (such as `AI_HeelsData` or game-specific extensions like `headPresetInfo` / `faceSkinInfo`) are ignored by the core manifest metadata parser and do not invalidate the manifest.

### 2. GUID comparison and normalization
- **Source**: `IllusionMods/BepisPlugins` @ `0be3f196`:
  - [`src/Core_Sideloader/Core.Sideloader.Manifest.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/Core.Sideloader.Manifest.cs) (`GUID = ...?.Value.Trim()`)
  - [`src/Core_Sideloader/Core.Sideloader.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/Core.Sideloader.cs) (`Manifests`, `groupedZipmodsToLoad`, `GetManifest`)
  - [`src/Core_Sideloader/UniversalAutoResolver/Core.UAR.ResolveInfo.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/UniversalAutoResolver/Core.UAR.ResolveInfo.cs) (`ResolveInfo.GUID` setter trims)
  - [`src/Core_Sideloader/UniversalAutoResolver/Core.UAR.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/UniversalAutoResolver/Core.UAR.cs) (`TryGetResolutionInfo`, `GetMigrationInfo`)
- **Observed rules**:
  - Normalization is **leading/trailing whitespace trimming (`Trim()`) only**.
  - Comparison is **case-sensitive ordinal (`StringComparer.Ordinal`)** across `Manifests`, `groupedZipmodsToLoad`, `ResolveInfo` lookups, and `MigrationInfo` lookups.
  - GUIDs are arbitrary strings (e.g., `com.hooh.pogskin`, `eyelashesx9ml`), never UUIDs (`System.Guid`).

### 3. Game compatibility rules (HS2)
- **Source**: `IllusionMods/BepisPlugins` @ `0be3f196`:
  - [`src/HS2_Sideloader/HS2.Sideloader.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/HS2_Sideloader/HS2.Sideloader.cs) (`Sideloader.GameNameList`)
  - [`src/Core_Sideloader/Core.Sideloader.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/Core.Sideloader.cs) (`LoadModsFromDirectories` / `LoadingThread`)
  - Contrast: [`src/AI_Sideloader/AI.Sideloader.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/AI_Sideloader/AI.Sideloader.cs) (`{ "aigirl", "ai girl" }`)
- **Observed rules**:
  - HS2 `GameNameList` is `{ "hs2", "honeyselect2", "honey select 2" }`.
  - If `Manifest.Games.Count == 0` (no `<game>` element, or only empty/whitespace `<game>` elements), the archive is eligible for **any** game (including HS2).
  - If `Manifest.Games.Count > 0`, the archive is eligible for HS2 if and only if at least one trimmed `<game>` value lowercased matches `GameNameList`. Otherwise, Sideloader skips it as incompatible (`PlatformNotSupportedException`).

### 4. Duplicate GUID handling and archive discovery
- **Source**: `IllusionMods/BepisPlugins` @ `0be3f196`:
  - [`src/Core_Sideloader/Core.Sideloader.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/Core.Sideloader.cs) (`LoadModsFromDirectories`)
  - [`src/Core_Sideloader/Core.Sideloader.ManifestVersionComparer.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/Core.Sideloader.ManifestVersionComparer.cs) (`ManifestVersionComparer`)
- **Observed rules**:
  - Sideloader discovers both `.zip` and `.zipmod` files recursively under `mods` (and optional `AdditionalModsDirectory`).
  - When multiple eligible archives share the same trimmed `GUID`, runtime Sideloader selects a single winner: if all have non-empty `Version`, it orders descending by `ManifestVersionComparer` then descending by full `FileName.Length`; otherwise it orders descending by `LastWriteTime`.
  - **ZipModLens v0.1.0 policy**: Per `SPEC.md` Rule 2, static analysis does **not** guess a runtime winner; multiple eligible providers with the same GUID are marked `DuplicateGuid`, and affected references return `Indeterminate`.

### 5. CSV resource list structure
- **Source**: `IllusionMods/BepisPlugins` @ `0be3f196`:
  - [`src/Core_Sideloader/Core.Sideloader.ZipmodInfo.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/Core.Sideloader.ZipmodInfo.cs) (`ZipmodInfo.LoadAllLists`)
  - [`src/Core_Sideloader/Core.Sideloader.ListLoader.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/Core.Sideloader.ListLoader.cs) (`Lists.LoadCSV`)
- **Observed rules**:
  - Character custom list files are `.csv` entries whose normalized archive path starts with `abdata/list/characustom` (case-insensitive). Studio (`abdata/studio/info`) and map (`abdata/list/map/`) CSVs use different formats and are out of scope for character cards.
  - `Lists.LoadCSV` reads UTF-8 text:
    - Row 1: `categoryNo` = `int.Parse(line.Split(',')[0].Trim())`
    - Row 2: `distributionNo` = `int.Parse(line.Split(',')[0].Trim())`
    - Row 3: `filePath` = `line.Split(',')[0].Trim()`
    - Row 4: `lstKey` = `line.Trim().Split(',')` (column names)
    - Rows 5+: stops (`break`) on the first line without `,`; otherwise splits by `,`.
  - Upstream `Lists.LoadCSV` uses naive `Split(',')` with no RFC-4180 quote handling.

### 6. Category and Slot identification
- **Source**: `IllusionMods/BepisPlugins` @ `0be3f196`:
  - [`src/Core_Sideloader/UniversalAutoResolver/Core.UAR.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/UniversalAutoResolver/Core.UAR.cs) (`GenerateResolutionInfo`, `TryGetResolutionInfo`, `ResolveStructure`, `BaseSlotID`)
  - [`src/Core_Sideloader/UniversalAutoResolver/Core.UAR.StructReference.AI.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/UniversalAutoResolver/Core.UAR.StructReference.AI.cs) (`StructReference`)
- **Observed rules**:
  - `GenerateResolutionInfo` parses original `Slot` from `int.Parse(kv.Value[0])` (column 0 of each CSV data row, which corresponds to header `"ID"` in standard HS2 character lists).
  - `CategoryNo` is an integer backing `AIChara.ChaListDefine.CategoryNo` (defined in the game's `Assembly-CSharp.dll`, not in `BepisPlugins`).
  - Original `Slot == 0` is valid in CSVs and `ResolveInfo` records (e.g., skin/detail categories `231`, `232`).
  - `LocalSlot` is an ephemeral runtime ID assigned `>= BaseSlotID` (`100000000`, randomized when `RandomizeSlotIds` is enabled) and is diagnostic only.

### 7. HS2 character card binary header
- **Source**: `IllusionMods/KKManager` @ `71d7c851`:
  - [`src/KKManager.Core/Data/Cards/CardLoader.cs`](https://github.com/IllusionMods/KKManager/blob/71d7c85178e427d59343e83579c28bdc2e6d6aab/src/KKManager.Core/Data/Cards/CardLoader.cs) (`ParseCard`, `GetGameType`)
  - [`src/KKManager.Core/Data/Cards/AI/AiCard.cs`](https://github.com/IllusionMods/KKManager/blob/71d7c85178e427d59343e83579c28bdc2e6d6aab/src/KKManager.Core/Data/Cards/AI/AiCard.cs) (`ParseAiChara`)
  - [`src/KKManager.Core/Data/Cards/AI/ChaFileParameter.cs`](https://github.com/IllusionMods/KKManager/blob/71d7c85178e427d59343e83579c28bdc2e6d6aab/src/KKManager.Core/Data/Cards/AI/ChaFileParameter.cs) (`ChaFileParameter`, `ChaFileParameter2`, `ChaFileGameInfo`, `ChaFileGameInfo2`)
- **Observed rules**:
  - Immediately after the PNG `IEND` chunk, `BinaryReader` reads in order:
    1. `loadProductNo`: `Int32` (little-endian, 4 bytes; `100` in standard cards)
    2. `marker`: .NET `BinaryReader.ReadString()` (7-bit unsigned LEB128 byte length + UTF-8; `"【AIS_Chara】"` for AI-Shoujo and HS2 character cards)
    3. `loadVersion`: .NET `BinaryReader.ReadString()` (e.g. `"1.0.0"`, parsed as `System.Version`)
    4. `language`: `Int32` (little-endian, 4 bytes)
    5. `userID`: .NET `BinaryReader.ReadString()`
    6. `dataID`: .NET `BinaryReader.ReadString()`
    7. `headerLength` (`count`): `Int32` (little-endian, 4 bytes)
    8. `blockHeaderBytes`: `headerLength` bytes (MessagePack `BlockHeader`)
    9. `dataLength` (`num`): `Int64` (little-endian, 8 bytes)
    10. `dataRegion`: `dataLength` bytes starting at `dataBase`
  - **Reconciliation with prior sample observation**: `AI_002103.png` had a 104-byte envelope before `headerLength`: `4 (loadProductNo) + 16 (【AIS_Chara】) + 6 ("1.0.0") + 4 (language) + 37 (36-char userID) + 37 (36-char dataID) = 104` bytes.
  - **Game origin note**: Both AI-Shoujo and HS2 use marker `"【AIS_Chara】"`. HS2 cards additionally contain `Parameter2` and `GameInfo2` blocks in `BlockHeader`, while HS2 natively loads AI-Shoujo cards too. Coordinate cards use `"【AIS_Clothes】"` and are out of scope in v0.1.0.
  - **Caution**: `KKManager`'s `Utility.SearchForPngEnd` scans raw bytes for `IEND` + CRC. ZipModLens MUST NOT copy this; it walks PNG chunks structurally per W3C PNG-3.

### 8. Block Directory serialization
- **Source**: `IllusionMods/KKManager` @ `71d7c851` — [`src/KKManager.Core/Data/Cards/BlockHeader.cs`](https://github.com/IllusionMods/KKManager/blob/71d7c85178e427d59343e83579c28bdc2e6d6aab/src/KKManager.Core/Data/Cards/BlockHeader.cs) (`BlockHeader`, `BlockHeader.Info`).
- **Observed rules**:
  - Decorated with `[MessagePackObject(true)]`: serialized as a string-keyed MessagePack map `{ "lstInfo": [ { "name": string, "version": string, "pos": int64, "size": int64 }, ... ] }`.
  - Block payload interval is `[dataBase + pos, dataBase + pos + size)`.

### 9. ExtendedSave and `KKEx` serialization
- **Source**: `IllusionMods/BepisPlugins` @ `0be3f196`:
  - [`src/Core_ExtensibleSaveFormat/Core.ExtendedSave.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_ExtensibleSaveFormat/Core.ExtendedSave.cs) (`Marker = "KKEx"`, `DataVersion = 3`)
  - [`src/Core_ExtensibleSaveFormat/Core.ExtendedSave.PluginData.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_ExtensibleSaveFormat/Core.ExtendedSave.PluginData.cs) (`PluginData`)
  - [`src/Core_ExtensibleSaveFormat/Core.ExtendedSave.Hooks.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_ExtensibleSaveFormat/Core.ExtendedSave.Hooks.cs) (`ChaFileLoadFileHook`, `ChaFileSaveFileHook`)
- **Observed rules**:
  - HS2 character cards store `ExtendedSave` exclusively as a `BlockHeader` entry with `name == "KKEx"` and `version == "3"`. (Legacy trailing `KKEx` v1/v2 fallback in `ChaFileLoadFilePostHook` is `#if KK` only.)
  - The `KKEx` block payload is a MessagePack map `Dictionary<string, PluginData>` (plugin ID string -> `PluginData` or `nil`).
  - `PluginData` uses integer keys `[Key(0)] int version` and `[Key(1)] Dictionary<string, object> data`, serialized as a 2-element MessagePack array `[version, data]`.

### 10. UniversalAutoResolver resolution records
- **Source**: `IllusionMods/BepisPlugins` @ `0be3f196`:
  - [`src/Core_Sideloader/UniversalAutoResolver/Core.UAR.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/UniversalAutoResolver/Core.UAR.cs) (`UARExtID`, `UARExtIDOld`)
  - [`src/Core_Sideloader/UniversalAutoResolver/Core.UAR.Hooks.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/UniversalAutoResolver/Core.UAR.Hooks.cs) (`ExtendedCardLoad`, `ExtendedCardSave`)
  - [`src/Core_Sideloader/UniversalAutoResolver/Core.UAR.ResolveInfo.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/UniversalAutoResolver/Core.UAR.ResolveInfo.cs) (`ResolveInfo`)
- **Secondary**: `IllusionMods/KKManager` @ `71d7c851` — [`src/KKManager.Core/Data/ExtData/Deserializers/SideloaderExtDataDeserializer.cs`](https://github.com/IllusionMods/KKManager/blob/71d7c85178e427d59343e83579c28bdc2e6d6aab/src/KKManager.Core/Data/ExtData/Deserializers/SideloaderExtDataDeserializer.cs).
- **Observed rules**:
  - Target `KKEx` plugin keys: `"com.bepis.sideloader.universalautoresolver"` (`UARExtID`) and legacy `"EC.Core.Sideloader.UniversalAutoResolver"` (`UARExtIDOld`). Runtime checks `UARExtIDOld ?? UARExtID`.
  - `PluginData.version` is `0` by default (never explicitly set in `ExtendedCardSave`).
  - `PluginData.data["info"]` is a MessagePack array of `bin` (`byte[]`) blobs. Each blob decodes to a string-keyed MessagePack map `ResolveInfo`:
    - Required for resolution: `"ModID"` (`string`, trimmed), `"Slot"` (`int`), `"CategoryNo"` (`int`).
    - Diagnostic / metadata: `"LocalSlot"` (`int`), `"Property"` (`string`), and optional `"Author"`, `"Website"`, `"Name"` (`string`, present in `BepisPlugins` but absent in older cards or `KKManager`'s subset class).

### 11. Migration metadata
- **Source**: `IllusionMods/BepisPlugins` @ `0be3f196`:
  - [`src/Core_Sideloader/Core.Sideloader.Manifest.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/Core.Sideloader.Manifest.cs) (`LoadMigrationInfo`)
  - [`src/Core_Sideloader/UniversalAutoResolver/Core.UAR.MigrationInfo.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/UniversalAutoResolver/Core.UAR.MigrationInfo.cs)
  - [`src/Core_Sideloader/UniversalAutoResolver/Core.UAR.MigrationType.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/UniversalAutoResolver/Core.UAR.MigrationType.cs)
  - [`src/Core_Sideloader/UniversalAutoResolver/Core.UAR.cs`](https://github.com/IllusionMods/BepisPlugins/blob/0be3f196fd5ad9fa1e50ed2ae0485bcc8948a58a/src/Core_Sideloader/UniversalAutoResolver/Core.UAR.cs) (`MigrateData`)
- **Observed rules**:
  - XML path: `<manifest><migrationInfo><info ... /></migrationInfo></manifest>`.
  - `migrationType`: `Migrate` (default when omitted/whitespace), `MigrateAll`, or `StripAll`.
  - `guidOld`: required non-empty string (trimmed).
  - `guidNew`: optional; defaults to the enclosing manifest's `GUID` when omitted/whitespace (trimmed). Required for `Migrate`.
  - For `Migrate` only: `category` (`AIChara.ChaListDefine.CategoryNo` enum name or integer), `idOld` (`int`), and `idNew` (`int`) are required.
  - **Offline limitation**: `BepisPlugins` resolves symbolic `category` names against `Assembly-CSharp.dll`'s `AIChara.ChaListDefine.CategoryNo` enum; `KKManager` stores `category` as a raw `string` because it does not reference `Assembly-CSharp.dll`. ZipModLens has no game assembly reference and therefore cannot resolve unknown symbolic `category` names without a verified static table.

### 12. Licensing considerations
- `IllusionMods/BepisPlugins` is **LGPL-3.0** and `IllusionMods/KKManager` is **GPL-3.0**. ZipModLens must **not** copy source code from either repository so that the project owner retains full freedom to choose ZipModLens's license.
- Planned runtime and test packages (`MessagePack` MIT, `CommunityToolkit.Mvvm` MIT, `xUnit` Apache-2.0, .NET 10 BCL MIT) are all permissive licenses.
