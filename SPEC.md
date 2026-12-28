# ZipModLens | v0.1.0 specification

Status: Phase 0 reviewed baseline (T00–T03 verified against pinned upstream sources). No implementation or release is implied.

## Product contract

Given a local HS2 DX mod collection and character cards, show which UAR references have matching providers, what evidence is missing and which cards reference each mod. Target Windows 11 x64, C# and .NET 10. The application operates offline without Unity, game assemblies, BepInEx or a running game. Results describe static evidence only.

| ID | Required behavior | Tasks |
|---|---|---|
| R1 | Select a game root or separate mod and card roots. Suggest mods and UserData/chara. Validate paths and enumerate recursively without following reparse points. | T14–15, T18 |
| R2 | Inspect .zipmod files in place. Preserve manifest metadata, game declarations, migration hints, duplicate providers and list coverage. Index supported character CSV rows by category and original slot. | T07–09, T14 |
| R3 | Parse .png character cards structurally. Preserve every UAR record and derive a distinct required GUID set per card and across cards. | T10–13, T15 |
| R4 | Explain every reference decision. Provide a reverse lookup from GUID to distinct cards with drill-down to original properties. | T16–17 |
| R5 | Show overview, mod inventory, card details, dependencies, reverse lookup and diagnostics. Support progress, cancellation, sorting, filtering, search and explicit export. | T18–21 |
| R6 | Isolate file errors, bound resource use, preserve original files and verify clean deployment. | T06–23 |

## Decision rules

Let I contain eligible manifest GUIDs and R contain distinct ModID values from successfully decoded references. R minus I gives candidate missing GUIDs. Preserve all records before deduplication. Use (ModID, CategoryNo, Slot) for resource lookup. LocalSlot is diagnostic only. Keep empty strings invalid and zero slots valid. Normalize GUIDs by trimming leading and trailing whitespace only, and compare using case-sensitive ordinal matching (`StringComparer.Ordinal`). For HS2 game compatibility, treat absent `<game>` elements as universal (eligible) and match declared `<game>` values case-insensitively against `hs2`, `honeyselect2`, and `honey select 2`. Preserve raw identifiers and never coerce them to UUIDs.

Track file diagnostics, scan completeness and reference outcomes separately. Apply these rules in order.

1. Invalid archives, inconsistent blocks, unsupported versions and unreadable inputs receive InvalidArchive, ParseError or UnsupportedFormat with path and stage. Never count failed cards as dependency-free.
2. Keep incompatible providers visible with IncompatibleGame. When only excluded providers exist, surface that reason. Mark multiple eligible providers DuplicateGuid and return Indeterminate for affected references until selection is justified.
3. A unique eligible provider with an exact verified tuple yields Resolved. Record evidence even during a partial scan and label it provisional if provider discovery is incomplete.
4. For unmatched references with applicable migration hints, return MigrationCandidate. Never follow or rewrite mappings in this release.
5. Return Indeterminate wherever incomplete enumeration, failed manifest reads, unknown compatibility or insufficient list coverage could change a negative conclusion. MissingMod requires complete relevant provider discovery. MissingResource requires a unique eligible provider and complete coverage of the requested category.
6. A valid card with no UAR data reports NoUarData. An explicitly empty supported info array reports zero UAR references. Neither proves absence of other plugin dependencies. A malformed record makes the card incomplete.

## User-visible guarantees

Show files attempted, succeeded, skipped and failed separately from distinct GUIDs and reference counts. Show partial or cancelled status on every affected view and export. Keep the previous completed snapshot distinguishable. Report paths relative to their selected roots by default. Export only on request outside input trees. Confirm replacement before overwriting an export.

## Exclusions

No coordinate cards, Studio scenes, other games, generic plugin inference, runtime load guarantees, AssetBundle decoding, migration execution, persistent index, remote search, downloads, installation, removal or repair. License remains undecided.
