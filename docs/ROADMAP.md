# Execution plan

Each row defines a completion check. Meet all prerequisites before starting. Stop at the requested phase boundary.

| Task | Requires | Deliverable and acceptance |
|---|---|---|
| T00 | — | Pin reference sources, check licenses and document identifier, compatibility and serialization rules. |
| T01 | T00 | Reconcile format notes with sources. Document envelope fields, supported variants, offsets and failure behavior. |
| T02 | T01 | Define reproducible positive and negative fixtures, expected values and a private sample procedure. |
| T03 | T01, T02 | Review SPEC and architecture against evidence. Resolve contradictions and record open decisions. |
| T04 | T03 | Scaffold solution, Core, Wpf, xUnit, ignore rules and a smoke test. Build and test on Windows. |
| T05 | T04 | Implement domain contracts and test identity, immutability and coverage states. |
| T06 | T05 | Implement bounded reads, diagnostics and cancellation. Exercise limits and overflow. |
| T07 | T06 | Read selected ZIP entries without extraction. Test corrupt and ambiguous archives. |
| T08 | T07 | Parse metadata, game rules and migration hints. Test unknown extensions. |
| T09 | T07 | Parse supported character lists. Verify three observed keys and coverage failures. |
| T10 | T06 | Validate PNG chunks and locate IEND without searching for signatures. |
| T11 | T10 | Read the verified envelope and directory. Reject invalid intervals and unknown versions. |
| T12 | T11 | Decode bounded KKEx data and isolate the UAR plugin. Test unrelated entries. |
| T13 | T12 | Decode nested records. Assert seven records and six GUIDs on the reference case. |
| T14 | T08, T09 | Scan mod roots. Preserve duplicates and inaccessible paths. |
| T15 | T13 | Scan cards. Distinguish failed, empty and partial results. |
| T16 | T14, T15 | Apply SPEC rules. Test every decision without WPF. |
| T17 | T16 | Implement reverse lookup. Confirm distinct card and raw reference counts. |
| T18 | T04 | Build MVVM shell, navigation, root selection and settings. |
| T19 | T17, T18 | Wire async scans. Test cancellation, progress and immediate restart. |
| T20 | T19 | Render all required views with consistent counts and evidence. |
| T21 | T20 | Implement search, sorting, filters and deterministic JSON and CSV export. |
| T22 | T21 | Run Windows integration, scale, malformed input and read-only tests. Record measurements. |
| T23 | T22 | Prepare README, CI and packaging. Verify clean launch. Await owner decisions on license and release actions. |

| Phase | Tasks | Exit gate |
|---|---|---|
| 0 | T00–T03 | Traceable format contract and test oracles. Unresolved implementation-critical rules block approval. |
| 1 | T04–T06 | Clean build and tests. Core has no WPF references. |
| 2 | T07–T13 | Parser oracles and malformed cases pass. Report private checks separately. |
| 3 | T14–T17 | End-to-end resolution works in tests without GUI. |
| 4 | T18–T21 | Windows user can scan, cancel, inspect and export. |
| 5 | T22–T23 | Verification evidence and known defects reviewed before release. |
