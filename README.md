# DevDX — v0.1.0 Preview

[日本語](README.ja.md)

DevDX is an MIT-licensed local AI development orchestrator by Sales System Inc. This preview implements a single-job Gemini/Antigravity developer + Codex independent reviewer loop, a user-approved local test, a fresh final review, and candidate source ZIPs with SHA-256 evidence. No browser automation or paid API fallback.

## Run on Windows 11 x64
Download and extract the Windows release ZIP and run DevDX.exe, or install .NET 10 SDK and run BUILD_AND_SETUP.bat. Install the official Antigravity and Codex CLI native executables separately; authenticate using agy login and codex login (ChatGPT account), and specify their absolute .exe paths. Choose a trusted test executable and arguments as a JSON string array, e.g. dotnet.exe and ["test","My.sln"]. Use a dedicated non-admin test VM/account; both AI and test execution can process untrusted source. CLI sandboxing is not a substitute for OS isolation. Remove secrets and customer data before import; do not paste secrets in instructions. The original source is copied; the app never pushes a project or deploys it in this preview.

## Workflow
Enter a source directory or ZIP, or leave blank for new work. Supply requirements, test profile, version and loop limit. Approve the isolation and data transfer checkbox. Start, or select a prior paused/failed job and retry from its preserved baseline. Each retry creates a new attempt; it does not resume a live process. Artifacts are in LocalAppData/SalesSystem/DevDX/jobs/<id>. Candidate JSON, ZIP, file manifest and SHA-256 are per iteration. APPROVAL_REQUIRED is a candidate state, not a release or a guarantee of correctness. A new final Codex run is required. Existing tests/CI/AGENTS.md/LICENSE are protected by hash comparison, not a comprehensive policy engine.

## Verification
CI builds on Windows and Ubuntu, runs the deterministic fake-provider smoke test suite, packages the Windows x64 self-contained app and source from the same commit. GitHub release job is gated on both matrix jobs. Authenticated AI calls and physical GUI testing are not part of CI. No automatic account switching or quota bypass. Actual model availability and usage are governed by provider contracts. API-key environment variables are removed from child processes as a precaution; provider settings and cached login may still affect billing. Check your provider settings first.

## Preview limitations
- Initial roles fixed: Antigravity developer / Codex reviewer. Provider versions and real authentication not yet validated on a user PC.
- One active job per UI instance, per-job lock, retry from baseline, local SQLite. No daemon, exact-step crash resume, local project Git commits, GitHub project integration, Drive/MCP, TestDX or deployment yet.
- Test results use an explicitly configured process exit code, not test coverage inference. Test stdout/stderr not retained; investigate separately. Review coverage is model-reported, not a proof of exhaustive verification.
- ZIP import filters common build/cache directories and rejects common secret filenames, links and unsafe paths. It is not a full secret scanner; inspect source yourself.
- English/Japanese labels and theme toggle; status/error codes intentionally shared. Preview has no signed installer.
- CLI auth, quota and output handling can vary across versions. No API pricing guarantee.

Official CLI references: https://antigravity.google/docs/cli/headless/ and https://developers.openai.com/codex/noninteractive/

License: MIT.
