# Changelog

## 0.1.1 — Preview maintenance (2026-12-28)

- Preserve generic source under `bin`, `obj` and `dist`; exclude only recognized .NET build outputs under detected project roots. Permit named `.env` templates while retaining credential filename checks.
- Reject conflicting archives and CRC corruption; preserve Unix executable permissions, support archive cancellation, and use unique verification directories without deleting existing user paths.
- Reject changed/deleted candidate source after tests. Broaden existing test-root guards and reject injected files in protected test directories.
- Check cancellation after external operations and before approval; prevent concurrent runs across application instances sharing a store; validate configuration without changing the DB schema.
- Send long developer prompts through stream-json stdin; use UTF-8; validate review/result JSON; preflight all executables; preserve early quota/auth errors despite broken input pipes.
- Bound process/pipe cleanup and distinguish cancellation, timeout, output overflow and inherited-pipe failure. Detached-process termination is not guaranteed.
- Show saved retry settings read-only, select the active job's artifacts, handle UI history/startup errors, and derive the window version from the assembly.
- Read distribution names from `VERSION`; package exact Git blobs with deterministic source ZIP metadata and `ZIP_STORED`; support verified unchanged ZIP-only repackaging; include license/NOTICE/READMEs in compressed Windows binary ZIPs.
- Verify source against the tested commit and compare Windows/Linux source ZIP bytes. Publish through a verified draft, verify remote assets by name/state/size/SHA-256, resume only missing draft assets, and never replace existing tags/assets.
- Expand C# engine/archive/fake-agent/native-process regressions, a real .NET build/test pipeline regression, and Python packaging/release regressions. Retain Windows/Ubuntu CI and NuGet high/critical audit gates.
- Authenticated paid-provider runs, physical GUI operation and product GitHub/Drive/TestDX/deployment integrations remain outside this preview's verified scope.

## 0.1.0 — Preview
- Local single-job Antigravity development and independent Codex review/repair loop.
- SQLite persistence, per-job lease, cancellation and baseline retry.
- Source import, candidate ZIP and SHA-256 verification, protected source checks, local test and final review gates.
- Avalonia Windows desktop, bilingual labels and theme toggle.
- Main push CI and gated prerelease packaging. Authenticated real-provider smoke and physical GUI verification remain outside CI.

- Before publication, upgraded Avalonia to 11.3.18 and SQLitePCLRaw bundle to 3.0.3 / Microsoft.Data.Sqlite 10.0.12 to address high-severity transitive dependency warnings; NuGet high/critical audit warnings now fail CI.
- Fixed Windows SQLite file handle retention by disabling connection pooling for short-lived job-store connections. Original smoke assertions and cleanup retained.
