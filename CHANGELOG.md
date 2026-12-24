# Changelog

## 0.1.0 — Preview
- Local single-job Antigravity development and independent Codex review/repair loop.
- SQLite persistence, per-job lease, cancellation and baseline retry.
- Source import, candidate ZIP and SHA-256 verification, protected source checks, local test and final review gates.
- Avalonia Windows desktop, bilingual labels and theme toggle.
- Main push CI and gated prerelease packaging. Authenticated real-provider smoke and physical GUI verification remain outside CI.

- Before publication, upgraded Avalonia to 11.3.18 and SQLitePCLRaw bundle to 3.0.3 / Microsoft.Data.Sqlite 10.0.12 to address high-severity transitive dependency warnings; NuGet high/critical audit warnings now fail CI.
- Fixed Windows SQLite file handle retention by disabling connection pooling for short-lived job-store connections. Original smoke assertions and cleanup retained.
