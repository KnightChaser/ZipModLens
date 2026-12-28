# ZipModLens contributor instructions

Read SPEC.md, docs/ARCHITECTURE.md, docs/ROADMAP.md, docs/FILE_FORMATS.md, docs/TESTING.md and docs/REFERENCES.md before editing. SPEC.md governs product behavior. Report conflicting requirements before changing scope.

Use English for every repository artifact, including identifiers, comments, XML documentation, UI, logs, tests, reports, commit messages and generated prose. Preserve external data verbatim. Conversational instructions and replies may be Korean.

Work on the requested phase only. Inspect the working tree first. Preserve user edits. Follow task dependencies and record evidence in docs/PROGRESS.md. Fix failures within scope and rerun checks. Stop on unresolved blockers, uncertain format semantics that affect the task, or the requested phase boundary. Do not mark skipped checks as passed. Make one focused local commit per completed task when Git is initialized and commits are authorized. Never push, publish, tag or change release versions without explicit direction.

Avoid unrelated refactors. Document public contracts, non-obvious format rules and failure behavior. Keep real samples outside the repository. Never execute game files, load mod assemblies, upload samples or modify game data.
