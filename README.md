# DevDX — v0.1.1 Preview

[日本語](README.ja.md) · [Review and fixes](docs/REVIEW_v0.1.1.md) · [Implementation scope](docs/IMPLEMENTATION.md)

DevDX is an MIT-licensed local AI development orchestrator by Sales System Inc. It runs an Antigravity developer, a user-configured local test, an independent Codex review, repair iterations and a fresh final review, then saves a candidate source ZIP with integrity evidence.

v0.1.1 improves the existing preview: source preservation, candidate/test consistency, long Japanese prompts, strict review JSON, cancellation, concurrency and distribution packaging. The application does not yet implement project GitHub, Google Drive/MCP, TestDX or deployment integrations.

## Run on Windows 11 x64

1. Extract the Windows x64 release ZIP and run `DevDX.exe`. The portable build includes the .NET runtime; an SDK is needed only to build from source.
2. Install the official native Antigravity and Codex CLIs separately. Sign in using `agy login` and `codex login`; the Codex role requires ChatGPT sign-in. Specify absolute executable paths, ending in `.exe` on Windows.
3. Select a trusted test executable and arguments as a JSON string array. Example: the absolute path to `dotnet.exe` and `["test","My.sln"]`.
4. Use a dedicated test VM or non-admin account. Review the source, remove credentials/customer data, and confirm the environment and AI-transfer checkbox.

Antigravity must support the documented `stream-json` input/output mode. Availability, authentication and usage depend on the installed CLI and account. DevDX does not automate browser chats, switch accounts, bypass quotas or silently fall back to a paid API. API-key environment variables and GitHub tokens are removed from child processes; cached credentials and provider configuration still need review.

### Update from v0.1.0

Close the old app and extract v0.1.1 into a separate application folder. Existing SQLite history and jobs in `%LOCALAPPDATA%\SalesSystem\DevDX` remain usable; this release does not reset the data or change the database schema.

Retry uses the job's **saved configuration and preserved baseline**, not current form fields or newly edited original source. Saved settings are displayed read-only. Create a new job to change them or to re-import the original source with v0.1.1's improved policy. Old baselines are not silently rebuilt, and upgrading does not revalidate an existing `APPROVAL_REQUIRED` result.

## Workflow and evidence

Enter a name, source folder/ZIP (empty for a new project), requirements, numeric target version, CLI/test paths and limits. Start copies the source into job workspaces without changing the original folder. Only one job runs per shared job store, including separate application instances.

Each iteration creates a candidate ZIP and independently extracts it for tests, review and final review. Approval requires successful test exit, unchanged tested source, two complete reviews with no P0/P1/P2 findings, and a matching candidate ZIP checksum. P3 findings may remain. `APPROVAL_REQUIRED` is a candidate for human assessment, not automatic publication or proof of completeness.

Artifacts are under `%LOCALAPPDATA%\SalesSystem\DevDX\jobs\<id>`, separated by attempt and iteration: ZIP, SHA-256 sidecars, per-file manifest, review answers and `candidate.json`. Stop requests cancellation; retry starts a new attempt from the preserved baseline. Quota/authentication errors, execution limits and repeated blocking evidence stop the loop.

### Source import policy

- Generic `bin`, `obj` and `dist` paths are retained because they can contain source. `.git`, `node_modules`, `.venv`, `__pycache__` and `.vs` are excluded.
- Standard .NET `Debug`/`Release` output trees and matching NuGet-generated files are excluded only under a detected .NET project with both `obj/project.assets.json` and `obj/project.nuget.cache` markers. Other source under these names is retained. Import a clean tree when using other build layouts.
- `.env.example`, `.env.sample` and `.env.template` are allowed; actual `.env` variants and common credential/key filenames are rejected. This is a **filename policy, not a content secret scanner**. Allowed templates must not contain real secrets.
- Unsafe paths, links/reparse points, conflicting ZIP entries and CRC mismatches are rejected. Existing test trees, CI, root `AGENTS.md` and `LICENSE` are protected against baseline changes. This does not cover every test framework/configuration.

## Build and verify

Use .NET 10 SDK. Packaging/release regression scripts additionally require Git and **Python 3.11+**; CI uses Python 3.12. Python is not required by the Windows build/launch batch.

```text
dotnet build src/DevDX.Desktop/DevDX.Desktop.csproj -c Release
dotnet run --project tests/DevDX.Smoke/DevDX.Smoke.csproj -c Release
python scripts/test_package.py
python scripts/test_release.py
```

On Windows, `BUILD_AND_SETUP.bat` builds, runs the C# suite and starts the app. `BUILD_USER_RELEASE.bat` runs the C# suite and publishes the self-contained executable into `publish`. Create distribution ZIPs with:

```text
python scripts/package.py
python scripts/package.py --binary publish
```

The packager reads `VERSION` and writes to `dist`. In Git, commit edits and new source first: the ZIP uses **exact committed Git blob bytes**, not checkout-converted files. An unchanged complete source ZIP can also be repackaged without `.git`, after its manifest/tree/commit metadata are verified. Modified source must first be put under Git and committed.

Source ZIPs contain `SOURCE_COMMIT.txt`, `SOURCE_TREE.txt` and `SOURCE_MANIFEST.sha256`. Fixed ZIP metadata and `ZIP_STORED` entries make source archives from the same Git commit/modes independent of OS checkout and compression-library differences. This concerns the DevDX source distribution; reproducible Windows binaries and arbitrary project candidate ZIPs are not claimed. Windows binary ZIPs remain compressed and include `LICENSE`, `NOTICE` and both READMEs.

## Repository CI and prerelease publication

Main pushes and pull requests build and test on Windows and Ubuntu using fake agents and native test subprocesses. NuGet high/critical vulnerability warnings fail the build. Before a main-push release, both OS jobs must succeed; artifact contents must match the tested Git blobs, manifests and expected files; Windows/Linux source ZIPs must be identical; and main/tag must identify the tested commit.

Publication uses a draft and verifies the remote assets before publishing. A compatible partial draft can upload only missing assets; existing files/tags are not overwritten. Existing published prereleases and publication results are verified against expected asset names, sizes and SHA-256 values. See [Actions](https://github.com/salessystem-inc/devdx/actions) for a particular commit's outcome and [Releases](https://github.com/salessystem-inc/devdx/releases) for published assets.

This workflow releases **DevDX itself**. It does not add GitHub/Actions or Drive operations to the application's development-project loop.

## Verification boundaries

- Authenticated paid-provider calls and physical Windows GUI operation are not covered by the automated suite. Protocol/flag checks and fake CLI tests do not establish real-account compatibility.
- Local tests pass by process exit code. DevDX does not independently count tests, detect every skip or infer coverage. Raw stdout/stderr are neither saved nor forwarded to another AI; a failed exit code is retained, so separate diagnosis may be needed.
- Cancellation terminates the running process tree where possible and bounds pipe cleanup. Detached/orphan processes are not guaranteed to terminate. Use OS isolation; prompts and CLI sandbox flags are not a complete isolation boundary.
- Roles remain Antigravity developer/Codex reviewer. SQLite history and baseline retry are implemented; an independent runner daemon, exact-step crash recovery and full MVVM UI are deferred.
- Project GitHub/Actions, Google Drive/MCP, TestDX real-machine testing, FTPDX deployment, SSHDX operations and RemoDX/CRM integrations are future work. No signed installer is included.

Official references: [Antigravity headless mode](https://antigravity.google/docs/cli/headless/) · [Codex noninteractive mode](https://developers.openai.com/codex/noninteractive/).

License: [MIT](LICENSE).
