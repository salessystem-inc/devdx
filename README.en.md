<p align="right">
  <a href="./README.md">日本語</a> | <b>English</b>
</p>

# DevDX

[![CI and gated preview release](https://github.com/salessystem-inc/devdx/actions/workflows/ci.yml/badge.svg)](https://github.com/salessystem-inc/devdx/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/salessystem-inc/devdx?include_prereleases)](https://github.com/salessystem-inc/devdx/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](./LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)

**Connect AI development, review and repair, and preserve source you can verify.**

DevDX is a local AI development orchestrator by Sales System Inc. It coordinates an Antigravity developer, a user-configured local test, independent Codex review, repair iterations and a fresh final review, then saves a complete source ZIP with evidence for human assessment.

- **Version**: `v0.3.0` prerelease
- **Distribution target**: Windows 11 x64; core/packaging CI runs on Windows and Ubuntu
- **Author**: [Sales System Inc.](https://salessystem.co.jp/)
- **Repository**: [salessystem-inc/devdx](https://github.com/salessystem-inc/devdx)
- **License**: [MIT License](./LICENSE)

## New in v0.3.0

Connect development projects to **dedicated GitHub branches, pull requests and GitHub Actions**. DevDX freezes each candidate as a Git commit, requires matching CI and reviews, and saves a complete source ZIP with commit provenance for human assessment. Failed CI returns to the repair loop. GitHub integration is optional; existing local-only jobs remain available.

See the [v0.3.0 release notes](./docs/releases/v0.3.0.md) and [implementation scope](./docs/IMPLEMENTATION.md).

## Key features — Auto-Loop

| Feature | Behavior |
|---|---|
| **Development, tests and independent review** | Sends requirements and prior verification evidence to the developer, then tests and reviews each candidate. Loop and repeated-blocker limits stop unattended execution. |
| **Development-project GitHub and CI** | Uses official GitHub CLI authentication to create candidate branches/PRs and check the configured workflow and required jobs against the same commit. |
| **P0–P3 finding management** | Persists finding identifiers, severity, evidence, status and history. A developer's claim alone does not close a finding. |
| **Fresh final review** | Runs a separate review after local tests and independent review pass. Blocking final findings return the candidate to the repair loop. |
| **Standard complete source ZIPs** | Records the file list, hashes and candidate metadata, and verifies an extracted copy. Existing project licenses and documents are not silently replaced. |
| **Interruption and crash recovery** | Checks persisted checkpoints and artifacts before resuming. An uncertain interrupted AI operation is not treated as completed. |
| **Japanese/English, light/dark UI** | Displays settings, job progress, findings/history and artifact access in a desktop window. |

## Download and run

Get the Windows build or complete source from [Releases](https://github.com/salessystem-inc/devdx/releases).

| File | Purpose |
|---|---|
| `DevDX_v0.3.0_Windows_x64.zip` | Portable Windows executable with the .NET runtime |
| `DevDX_v0.3.0_COMPLETE_SOURCE.zip` | Source, tests, CI, distribution scripts and bilingual documentation |
| `SHA256SUMS.txt` | ZIP integrity checksums |

Extract the Windows ZIP and run `DevDX.exe`. The app does not require the .NET SDK to start. Install the SDKs/tools required by your development project's build and tests separately. No signed installer is included.

### Your first job

1. Install the official native Antigravity and Codex CLIs and sign in using their official procedures. Enter absolute executable paths in DevDX; Windows paths must end in `.exe`.
2. Enter a project name, source folder/ZIP, numeric target version, requirements and acceptance criteria. Leave source empty for a new project.
3. Configure a trusted test executable and arguments as a JSON string array, for example the absolute path to `dotnet.exe` and `["test","My.sln"]`.
4. Set execution limits, confirm the dedicated environment/tests/AI source transfer, then select **Start**.
5. Review findings and evidence, and inspect the artifact folder when a candidate reaches `APPROVAL_REQUIRED`.

Antigravity must support its official `stream-json` input/output mode. The Codex role uses ChatGPT sign-in. Authentication, models and quotas depend on the installed CLI and account. DevDX does not automate browser chats, switch accounts, circumvent quotas or silently fall back to a paid API.

## Development-project GitHub and Actions

Open **GitHub and Actions integration** on the **New job** tab to configure a project. Enabling it authorizes candidate source uploads, dedicated branches and pull requests, and CI triggering in the selected repository. Leave it unchecked for local-only development.

1. Install the official [GitHub CLI](https://cli.github.com/) and sign in to `github.com` with `gh auth login`. Enter the absolute path to `gh.exe` in DevDX. No token needs to be entered into DevDX or stored in project source.
2. Set the `owner/repository` and base branch. The imported folder/ZIP must match all Git-tracked base files byte for byte and by file mode. Line-ending conversion, missing files or uncommitted changes prevent initialization.
3. Enter a workflow path such as `.github/workflows/ci.yml` and choose `push` or `workflow_dispatch`. For `push`, the workflow must accept dedicated `devdx/**` branches. For `workflow_dispatch`, the existing workflow must support that event.
4. Enter one required CI job name per line. Matrix jobs require their **complete expanded names**, such as `build (windows-latest)`. At least one job is required.
5. After starting, inspect **GitHub candidate and CI evidence** under **Jobs and quality** for the candidate commit, branch, PR, CI run and job outcomes.

A [setup guide and .NET workflow example](./docs/GITHUB_SETUP.md) are included. For example, a trusted workflow can use the following triggers. A maintainer must review CI changes before starting development. The developer AI cannot weaken existing tests or workflows to make checks pass.

```yaml
on:
  push:
    branches: ["devdx/**"]
  workflow_dispatch:
```

Each candidate gets a new `devdx/<job-id>/a<attempt>/i<iteration>` branch and pull request. Earlier candidates, including failures, remain available for inspection. Pull requests support human change review and merging; the quality gate uses the selected `push`/`workflow_dispatch` run. A successful `pull_request` merge-commit run alone does not prove the candidate commit passed.

Integration supports existing repositories made of ordinary Git blobs. Git LFS, submodules and symlinks are unsupported. Windows source import does not preserve Unix executable bits, so a base containing executable files cannot satisfy the mode-match gate. Unsupported source is blocked rather than silently rewritten.

The target is GitHub.com. A candidate supports up to 5,000 files and 16,000,000 bytes per file. Each API listing is bounded to 1,000 items; truncated trees or exceeded limits cannot pass. Earlier candidate branches/PRs are not automatically deleted or closed.

The **same-commit gate** matches repository, branch, commit SHA, workflow, trigger event, run attempt and required job outcomes. Skipped, missing, cancelled or unfinished checks do not pass. CI failures supply job/step evidence to the repair loop. Raw CI logs are not automatically downloaded or forwarded to AI.

Recovery reconciles persisted branch, PR and CI operations with remote state. An uncertain `workflow_dispatch` is not blindly sent again. Inspect authentication, rate-limit, connectivity or wait-timeout pauses before resuming.

This version stops at a **candidate awaiting approval**. It does not merge PRs, publish development-project releases or deploy. If a merge changes the commit, revalidate the resulting source.

## Quality gates and findings

P0 covers data loss or serious security issues, P1 major feature failure, P2 important practical defects, and P3 minor issues or improvements. The normal passing gate requires **no unresolved P0, P1 or P2 findings**. P3 findings can remain in the history.

Each candidate has a separate ZIP and separate extraction directories for tests, independent review and final review. Verification checks successful test exit, unchanged original candidate content/permission attributes and original directory/root permissions after testing, unchanged review files/directory inventory and consistent ZIP/evidence. An invalid response or a review reporting important uncovered areas cannot pass. Finding summary severity, status and counts are also checked against persisted transitions and review receipts.

`APPROVAL_REQUIRED` means a candidate is ready for human assessment. It does not guarantee defect-free software or indicate that publication/deployment has completed.

### Storage and updates

Windows history and jobs are stored in `%LOCALAPPDATA%\SalesSystem\DevDX`. Close the previous app and extract the new version into a separate application folder. Do not delete existing user data. Upgrading does not automatically turn old job states/artifacts into results verified by the new release.

Job settings and the imported baseline are saved. Form edits do not change existing jobs. Create a new job to change requirements, test commands or original source. Only one job runs per shared store, including multiple app instances.

See the [implementation scope](./docs/IMPLEMENTATION.md) for recovery validation, replay behavior and legacy-job handling.

### Resume, restart and package templates

The **Jobs and quality** tab shows unresolved P0–P3 counts, finding evidence/history and saved settings.

- **Resume checkpoint** checks saved state/source and continues the same attempt. An operation with no committed result reruns in a fresh workspace. Opening the app never starts AI calls automatically. Resume checks CLIs needed by remaining stages; returning to development requires a fresh complete preflight.
- **Restart from baseline** starts a new attempt from the preserved baseline. Finding history is retained and prior fix verification must be repeated. Use this for v0.1 jobs without checkpoints.
- The **standard** template adds `.devdx-package/` metadata to source. The **OSS** template requires `README.md`, `LICENSE`, `VERSION` and `CHANGELOG.md`, with optional additional required paths. Existing licenses/documents are not overwritten.

A standard ZIP includes a file list, SHA-256 manifest, file modes and job/candidate information. Re-import validates the envelope and passes only source payload to development/tests. A stale manifest from an externally edited package cannot certify the edited contents.

### Source import policy

- Generic `bin`, `obj` and `dist` paths are retained because they can contain source. `.git`, `node_modules`, `.venv`, `__pycache__` and `.vs` are excluded.
- A .NET project plus both `obj/project.assets.json` and `obj/project.nuget.cache` enables exclusion of corresponding standard `Debug`/`Release` outputs and NuGet-generated files. Clean unwanted build outputs before importing other layouts.
- `.env.example`, `.env.sample` and `.env.template` are allowed. Actual `.env` variants and common credential/key filenames are rejected. This is **a filename policy, not a content secret scanner**. Allowed templates must contain no real secrets.
- Unsafe paths, links/reparse points, conflicting ZIP entries and CRC mismatches are rejected. Unix FIFOs are rejected without waiting for a writer. Existing tests, CI, root `AGENTS.md` and `LICENSE` are compared to the baseline and prior candidate for content and Unix executable-mode changes; protection does not cover every test framework/configuration.

## Build and verify from source

Use .NET 10 SDK. Packaging/release tests additionally require Git and Python 3.11 or later; CI uses Python 3.12.

```text
git clone https://github.com/salessystem-inc/devdx.git
cd devdx
dotnet build src/DevDX.Desktop/DevDX.Desktop.csproj -c Release
dotnet run --project tests/DevDX.Smoke/DevDX.Smoke.csproj -c Release
python scripts/test_package.py
python scripts/test_release.py
```

On Windows, `BUILD_AND_SETUP.bat` builds, runs the C# suite and starts the app. `BUILD_USER_RELEASE.bat` runs the C# suite and publishes self-contained executables to `publish`. Install the SDK separately.

```text
python scripts/package.py
python scripts/package.py --binary publish
```

The DevDX distribution packager reads `VERSION` and writes to `dist`. In Git, commit changed/new source first. ZIP contents use **exact committed Git blob bytes**. An unchanged complete source ZIP can also be repackaged without `.git`, after its manifest/tree/commit metadata are verified. Put modified source under Git and commit it before distribution.

Source distribution ZIPs contain `SOURCE_COMMIT.txt`, `SOURCE_TREE.txt` and `SOURCE_MANIFEST.sha256`. Fixed ZIP metadata and `ZIP_STORED` entries make the DevDX source archive for the same commit/modes independent of checkout line-ending conversion and compression-library differences. Reproducible Windows binaries are not claimed.

## GitHub Actions and prerelease publication

Main pushes and pull requests build and test on Windows/Ubuntu. High/critical NuGet vulnerability warnings fail the build. A main-push release proceeds only after both OS jobs succeed, artifacts match committed Git blobs and the source distribution ZIPs generated on both operating systems are identical.

Before publication, source ZIP file types/modes are checked against Git; Windows ZIP paths/types/collisions and bundled document bytes are also verified. Publication uses a draft, verifies remote asset names/sizes/SHA-256 values and then publishes. A compatible partial draft can upload only missing assets; existing tags/assets are not overwritten. See [Actions](https://github.com/salessystem-inc/devdx/actions) for outcomes and [Releases](https://github.com/salessystem-inc/devdx/releases) for published files.

This CI supports **development and distribution of DevDX itself**, separately from the development-project GitHub/Actions integration described above. Google Drive/MCP, TestDX and FTPDX/SSHDX/RemoDX remain future work.

## Verification boundaries

- Automated tests use fake agents and test subprocesses. Live authenticated paid-provider calls and physical Windows GUI operation require separate validation.
- Local tests pass by process exit code. DevDX does not independently count tests, detect every skip or infer coverage. Raw output is not forwarded to another AI; a failed exit code is recorded.
- Cancellation attempts to terminate the process tree and bounds cleanup time. Detached/orphan processes are not guaranteed to terminate. Use dedicated VMs/non-admin accounts.
- API-key environment variables and GitHub tokens are removed from AI/test child processes. The GitHub transport uses official gh authentication. Cached credentials and CLI settings still need review. Prompts and working directories do not provide full OS isolation.

## Documentation and contributions

| Document | English | 日本語 |
|---|---|---|
| README | This page | [README.md](./README.md) |
| Contributing guide | [CONTRIBUTING.en.md](./CONTRIBUTING.en.md) | [CONTRIBUTING.md](./CONTRIBUTING.md) |
| Implementation and recovery scope | [IMPLEMENTATION.md](./docs/IMPLEMENTATION.md) | [IMPLEMENTATION.md](./docs/IMPLEMENTATION.md) |
| Changelog | [CHANGELOG.md](./CHANGELOG.md) | [CHANGELOG.md](./CHANGELOG.md) |

Bug reports, feature proposals, translations and PRs are welcome. Read the [contributing guide](./CONTRIBUTING.en.md).

Official references: [Antigravity headless mode](https://antigravity.google/docs/cli/headless/) · [Codex noninteractive mode](https://developers.openai.com/codex/noninteractive/).

## Author & License

Copyright (c) 2026 **salessystem-inc**

Released under the [MIT License](./LICENSE).
