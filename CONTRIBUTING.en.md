<p align="right">
  <a href="./CONTRIBUTING.md">日本語</a> | <b>English</b>
</p>

# Contributing to DevDX

Bug reports, feature proposals, Japanese/English documentation, tests and pull requests are welcome. DevDX is MIT-licensed software for coordinating AI development, review, repair and verification of the resulting source artifacts.

## Development environment

- .NET 10 SDK
- Git
- Python 3.11 or later for packaging/release script tests; CI uses Python 3.12
- Windows 11 x64 is the desktop distribution target. Core and packaging CI runs on Windows and Ubuntu.

Automated tests use fake agents, fake GitHub responses and dedicated test subprocesses. They need neither paid Antigravity/Codex accounts nor write access to a live GitHub repository. Use dedicated environments and explicitly authorized repositories/authentication for live CLI and GitHub testing.

## Local build and tests

```text
git clone https://github.com/salessystem-inc/devdx.git
cd devdx
dotnet build src/DevDX.Desktop/DevDX.Desktop.csproj -c Release
dotnet run --project tests/DevDX.Smoke/DevDX.Smoke.csproj -c Release
python scripts/test_package.py
python scripts/test_release.py
```

On Windows, `BUILD_AND_SETUP.bat` builds, runs the C# suite and opens the app. Install the SDK separately. `BUILD_USER_RELEASE.bat` runs the C# suite and publishes the self-contained Windows x64 executable to `publish`.

## Bug reports and feature proposals

Include the following in an [issue](https://github.com/salessystem-inc/devdx/issues):

- DevDX version, OS, affected stage and status code
- Minimal reproduction steps, expected behavior and actual behavior
- CLI names/versions when the issue involves a real CLI
- Sanitized diagnostics or a small reproduction with no credentials, personal information or customer source

Do not post private information in public issues or pull requests. Avoid attaching entire databases, job directories, CLI configuration or logs that may contain sensitive information.

## Pull request workflow

1. Fork the repository and create a branch from `main`, for example `fix/recovery-checkpoint`.
2. Read [AGENTS.md](./AGENTS.md) and the [implementation scope](./docs/IMPLEMENTATION.md), and keep changes focused.
3. Include meaningful regression tests for bug fixes; preserve existing tests and quality gates.
4. Run the build and tests above. Run the Python tests for all ZIP or publication changes.
5. Keep relevant Japanese/English README and contribution-guide content aligned.
6. Open a pull request explaining the problem, changes, verification results and remaining unverified behavior.

Do not delete assertions, disable gates, alter licenses or modify user data to make CI pass. Distinguish automated evidence from physical-device and authenticated-account verification.

## Translation and documentation

The GitHub entry page is Japanese `README.md`, with English in `README.en.md`. Maintain the language links at the top of both pages. `README.ja.md` remains a compatibility pointer for older links. Contribution guides form the matching `CONTRIBUTING.md` / `CONTRIBUTING.en.md` pair.

App Japanese/English strings currently live in `src/DevDX.Desktop/Program.cs`. Update both languages when changing the UI, and check wrapping and button layout for long text. External language packs are not supported.

## Credentials and execution environments

- Never commit API keys, browser cookies, CLI login state or real customer data.
- Do not add browser-chat automation, credential extraction, quota circumvention or silent paid-API fallback.
- Treat source and AI responses as untrusted input; preserve path, ZIP, JSON and recovery validation.
- Run real project code in dedicated VMs or non-admin accounts. A working directory or prompt does not provide OS isolation.

## Distribution and publication

Pull requests build and test on Windows/Ubuntu. Main-push prereleases proceed only after both OS jobs and artifact-integrity checks pass. Do not introduce overwriting of existing tags or published assets. Maintainers handle version updates and publication.

Submit only code/documentation that can be distributed under the project's [MIT License](./LICENSE).
