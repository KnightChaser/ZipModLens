# Implementation ledger

Phase 0 (T00–T03) is complete and Gate 0 is assessed as **PASS**. Phases 1–5 (T04–T23) are pending explicit user authorization.

Append one row per attempt. Use Pending, In progress, Blocked or Passed. Record skipped checks explicitly.

| Task | Status | Changes | Verification and result | Remaining risk | Next action |
|---|---|---|---|---|---|
| T00 | Passed | Updated `docs/REFERENCES.md` with pinned commits (`BepisPlugins@0be3f196`, `KKManager@71d7c851`, `MessagePack-CSharp@v3.2.0`, `msgpack@8aa09e2a`, W3C PNG-3) and license audit | Inspected upstream C# source files and LICENSE texts directly; verified all 12 research items | `ChaListDefine.CategoryNo` symbolic enum table lives in game `Assembly-CSharp.dll` | Proceed to T01 |
| T01 | Passed | Reconciled `docs/FILE_FORMATS.md` with verified variable-length HS2 envelope, `BlockHeader`, `KKEx` v3, UAR (`UARExtID`/`UARExtIDOld`), `manifest.xml`, and characustom CSV rules | Reconciled prior 104-byte sample header arithmetic (`4+16+6+4+37+37=104`); live re-parse of private binaries skipped (not in repo) | Unobserved `loadVersion` or CSV quoting edge cases in third-party mods | Proceed to T02 |
| T02 | Passed | Expanded `docs/TESTING.md` with reproducible synthetic fixture catalog (`ZM-*`, `CSV-*`, `PNG-*`, `ENV-*`, `UAR-*`, Resolver, Reverse Lookup, WPF) and private-sample procedure | Verified coverage against every SPEC decision rule and negative parser case; no executable tests run in Phase 0 (scaffolding out of scope) | Private sample integration checks deferred until Phase 2 parsers exist | Proceed to T03 |
| T03 | Passed | Updated `SPEC.md` and `docs/ARCHITECTURE.md` with verified Phase 0 rules; created `docs/PHASE0_REVIEW.md` | Checked SPEC, ARCHITECTURE, FILE_FORMATS, and TESTING for contradictions; Gate 0 = **PASS** | Open owner decisions on `.zip` discovery, symbolic migration categories, and product license | Stop at Phase 0 boundary and await user authorization for Phase 1 |
| T04 | Passed | Created `.gitignore`, `Directory.Build.props`, `ZipModLens.sln`, `src/ZipModLens.Core`, `src/ZipModLens.Wpf`, `tests/ZipModLens.Core.Tests`, and smoke tests; pinned `MessagePack 3.1.13`, `CommunityToolkit.Mvvm 8.4.0`, `xunit 2.9.3` | `dotnet build -c Release` (0 warnings, 0 errors) and `dotnet test -c Release` (2 passed, 0 failed, 0 skipped) on Windows x64 / .NET 10.0.405 | None | Proceed to T05 |
