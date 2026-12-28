"""Publish tested assets through a verified draft; never replace a tag or asset."""
from __future__ import annotations

import argparse
from dataclasses import dataclass
import json
import os
import pathlib
import re
import subprocess

from verify_release import ROOT, sha256, verify


@dataclass(frozen=True)
class Asset:
    path: pathlib.Path
    size: int
    digest: str


def api(path: str, *, missing_ok: bool = False, fields: dict[str, str | bool] | None = None,
        method: str | None = None):
    arguments = ["gh", "api", "--method", method or ("POST" if fields is not None else "GET"), path]
    for name, value in (fields or {}).items():
        if isinstance(value, bool):
            arguments.extend(["--field", f"{name}={str(value).lower()}"])
        else:
            arguments.extend(["--raw-field", f"{name}={value}"])
    result = subprocess.run(arguments, capture_output=True, text=True, check=False)
    if result.returncode:
        if missing_ok and "HTTP 404" in result.stderr:
            return None
        raise RuntimeError("GitHub request failed; stopped without overwriting a release")
    return json.loads(result.stdout)


def release_for_tag(prefix: str, tag: str):
    found = api(f"{prefix}/releases/tags/{tag}", missing_ok=True)
    if found is not None:
        return found
    # Drafts may not be returned by the tag endpoint. A contents-write token can
    # list them. Find exactly one matching draft before attempting a new create.
    matches = []
    for page in range(1, 101):
        releases = api(f"{prefix}/releases?per_page=100&page={page}")
        if not isinstance(releases, list):
            raise ValueError("Invalid release listing")
        matches.extend(item for item in releases if item.get("tag_name") == tag)
        if len(releases) < 100:
            if len(matches) > 1:
                raise ValueError("Multiple releases use this tag; resolve them before retrying")
            return matches[0] if matches else None
    raise ValueError("Release listing exceeded the safe lookup limit")


def verify_tag(prefix: str, tag: str, commit: str, *, missing_ok: bool = False):
    reference = api(f"{prefix}/git/ref/tags/{tag}", missing_ok=missing_ok)
    if reference is None:
        return None
    obj = reference.get("object", {})
    visited = set()
    for _ in range(16):
        oid = obj.get("sha", "")
        if not re.fullmatch(r"[0-9a-f]{40}", oid) or oid in visited:
            raise ValueError("Invalid or cyclic version tag")
        visited.add(oid)
        if obj.get("type") == "commit":
            if oid != commit:
                raise ValueError("Version tag belongs to a different commit; bump VERSION")
            return reference
        if obj.get("type") != "tag":
            raise ValueError("Version tag does not identify a commit")
        obj = api(f"{prefix}/git/tags/{oid}").get("object", {})
    raise ValueError("Version tag nesting exceeded the safe lookup limit")


def verify_assets(release, tag: str, expected: dict[str, Asset], *, draft: bool,
                  allow_missing: bool = False) -> list[str]:
    if release.get("tag_name") != tag or release.get("draft") is not draft or release.get("prerelease") is not True:
        raise ValueError("Existing release has an unexpected tag, draft or prerelease state")
    if not isinstance(release.get("id"), int) or release["id"] <= 0:
        raise ValueError("Invalid release identity")
    assets = release.get("assets")
    if not isinstance(assets, list):
        raise ValueError("Release assets are missing from the GitHub response")
    names = set()
    for remote in assets:
        name = remote.get("name")
        if name not in expected or name in names:
            raise ValueError("Existing release has extra or duplicate assets; refusing to replace them")
        names.add(name)
        local = expected[name]
        if (remote.get("state") != "uploaded" or remote.get("size") != local.size or
                remote.get("digest") != "sha256:" + local.digest):
            raise ValueError(f"Existing asset cannot be verified against tested bytes: {name}. No asset was overwritten")
    missing = [name for name in expected if name not in names]
    if missing and not allow_missing:
        raise ValueError("Published or completed release is missing assets: " + ", ".join(missing))
    return missing


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--commit", required=True)
    arguments = parser.parse_args()
    repository = os.environ.get("GH_REPO", "")
    if not re.fullmatch(r"[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+", repository):
        raise ValueError("GH_REPO is required")
    version = verify(ROOT / "dist", arguments.commit, require_binary=True)
    source_name = f"DevDX_v{version}_COMPLETE_SOURCE.zip"
    verify(ROOT / "linux-dist", arguments.commit, compare_source=ROOT / "dist" / source_name)
    notes = ROOT / "docs" / "releases" / f"v{version}.md"
    if not notes.is_file():
        raise ValueError("Release notes are required")
    expected = {}
    for name in (source_name, f"DevDX_v{version}_Windows_x64.zip", "SHA256SUMS.txt"):
        path = ROOT / "dist" / name
        expected[name] = Asset(path, path.stat().st_size, sha256(path))
    prefix = f"repos/{repository}"
    if api(f"{prefix}/git/ref/heads/main")["object"]["sha"] != arguments.commit:
        print("Skipped release: main advanced after this run")
        return
    tag = f"v{version}"
    existing_tag = verify_tag(prefix, tag, arguments.commit, missing_ok=True)
    existing = release_for_tag(prefix, tag)
    if existing is not None:
        if existing_tag is None:
            raise ValueError("Release exists but its tag could not be verified")
        if existing.get("draft") is False:
            verify_assets(existing, tag, expected, draft=False)
            verify_tag(prefix, tag, arguments.commit)
            print(f"Verified existing prerelease {tag}: exact tag and all three tested assets")
            return
        missing = verify_assets(existing, tag, expected, draft=True, allow_missing=True)
        if missing:
            # gh upload refuses duplicate names by default. Never use --clobber.
            subprocess.run(["gh", "release", "upload", tag, *(str(expected[name].path) for name in missing),
                            "--repo", repository], check=True)
    else:
        if existing_tag is None:
            api(f"{prefix}/git/refs", fields={"ref": f"refs/tags/{tag}", "sha": arguments.commit})
            verify_tag(prefix, tag, arguments.commit)
        # A failed upload leaves a nonpublic draft. A retry can only add missing
        # assets after verifying every existing one; published releases are immutable here.
        subprocess.run(["gh", "release", "create", tag, *(str(asset.path) for asset in expected.values()),
                        "--repo", repository, "--verify-tag", "--target", arguments.commit,
                        "--draft", "--prerelease", "--title", f"DevDX {tag} Preview",
                        "--notes-file", str(notes)], check=True)
    ready = release_for_tag(prefix, tag)
    if ready is None:
        raise ValueError("Created release could not be read back; draft was not published")
    verify_assets(ready, tag, expected, draft=True)
    verify_tag(prefix, tag, arguments.commit)
    if api(f"{prefix}/git/ref/heads/main")["object"]["sha"] != arguments.commit:
        print("Skipped publication: main advanced; verified draft retained")
        return
    api(f"{prefix}/releases/{ready['id']}", fields={"draft": False}, method="PATCH")
    published = api(f"{prefix}/releases/{ready['id']}")
    verify_assets(published, tag, expected, draft=False)
    verify_tag(prefix, tag, arguments.commit)
    print(f"Published and verified {tag} for tested commit {arguments.commit}")


if __name__ == "__main__":
    main()
