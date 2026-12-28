"""Verify a downloaded CI artifact against the exact Git commit before publishing."""
from __future__ import annotations

import argparse
import hashlib
import pathlib
import re
import subprocess
import zipfile

from package import PackageError, safe_name

ROOT = pathlib.Path(__file__).resolve().parents[1]
METADATA = {"SOURCE_MANIFEST.sha256", "SOURCE_TREE.txt", "SOURCE_COMMIT.txt"}


def ordinary_entries(archive: zipfile.ZipFile) -> dict[str, zipfile.ZipInfo]:
    """Delivery archives contain portable ordinary files, never links or aliases."""
    entries: dict[str, zipfile.ZipInfo] = {}
    paths: dict[str, tuple[str, bool]] = {}
    for info in archive.infolist():
        try:
            name = safe_name(info.orig_filename)
        except PackageError as error:
            raise ValueError(str(error)) from error
        if (name != info.filename or name in entries or info.is_dir() or info.create_system != 3 or
                info.external_attr not in {0o100644 << 16, 0o100755 << 16}):
            raise ValueError(f"Invalid ZIP file type or attributes: {name}")
        parts = name.split("/")
        for index in range(1, len(parts) + 1):
            path = "/".join(parts[:index])
            directory = index < len(parts)
            key = path.casefold()
            if key in paths and paths[key] != (path, directory):
                raise ValueError(f"Conflicting ZIP paths: {name}")
            paths[key] = (path, directory)
        entries[name] = info
    return entries


def git(*arguments: str) -> bytes:
    return subprocess.check_output(["git", *arguments], cwd=ROOT)


def sha256(path: pathlib.Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def verify(dist: pathlib.Path, commit: str, require_binary: bool = False,
           compare_source: pathlib.Path | None = None) -> str:
    if not re.fullmatch(r"[0-9a-f]{40}", commit):
        raise ValueError("Expected a full commit SHA")
    version = git("show", f"{commit}:VERSION").decode("ascii").strip()
    if not re.fullmatch(r"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)", version):
        raise ValueError("Invalid release VERSION")
    source_name = f"DevDX_v{version}_COMPLETE_SOURCE.zip"
    binary_name = f"DevDX_v{version}_Windows_x64.zip"
    expected_archives = {source_name, binary_name} if require_binary else {source_name}
    recorded: dict[str, str] = {}
    for line in (dist / "SHA256SUMS.txt").read_text(encoding="ascii").splitlines():
        match = re.fullmatch(r"([0-9a-f]{64})  ([A-Za-z0-9_.-]+)", line)
        if match is None or match[2] in recorded:
            raise ValueError("Invalid or duplicate release checksum entry")
        recorded[match[2]] = match[1]
    if set(recorded) != expected_archives:
        raise ValueError("Unexpected release asset set")
    for name, digest in recorded.items():
        if sha256(dist / name) != digest:
            raise ValueError(f"Asset checksum mismatch: {name}")

    tracked: dict[str, str] = {}
    modes: dict[str, int] = {}
    for record in git("ls-tree", "-rz", "--full-tree", commit).split(b"\0"):
        if not record:
            continue
        attributes, path_bytes = record.split(b"\t", 1)
        mode, kind, blob = attributes.decode("ascii").split()
        path = path_bytes.decode("utf-8")
        if mode not in {"100644", "100755"} or kind != "blob":
            raise ValueError("Only ordinary committed source files are supported")
        if path not in METADATA:
            tracked[path] = blob
            modes[path] = int(mode, 8)

    source = dist / source_name
    with zipfile.ZipFile(source) as archive:
        entries = ordinary_entries(archive)
        if set(entries) != set(tracked) | METADATA:
            raise ValueError("Source ZIP file set differs from the commit")
        for name, info in entries.items():
            if info.external_attr >> 16 != modes.get(name, 0o100644):
                raise ValueError(f"Source ZIP file mode differs from the commit: {name}")
        if archive.testzip() is not None:
            raise ValueError("Source ZIP CRC verification failed")
        if archive.read("SOURCE_COMMIT.txt").decode("ascii").strip() != commit:
            raise ValueError("Source ZIP is for a different commit")
        manifest = []
        for name, blob in sorted(tracked.items()):
            data = archive.read(name)
            if data != git("cat-file", "blob", blob):
                raise ValueError(f"Source file differs from the Git blob: {name}")
            manifest.append(f"{hashlib.sha256(data).hexdigest()}  {name}")
        if archive.read("SOURCE_MANIFEST.sha256").decode("utf-8").splitlines() != manifest:
            raise ValueError("Source manifest mismatch")
        if archive.read("SOURCE_TREE.txt").decode("utf-8").splitlines() != sorted(tracked):
            raise ValueError("Source tree mismatch")

    if compare_source is not None and sha256(compare_source) != sha256(source):
        raise ValueError("Windows and Linux generated different source ZIP bytes")
    if require_binary:
        with zipfile.ZipFile(dist / binary_name) as archive:
            entries = ordinary_entries(archive)
            required = {"DevDX.exe", "LICENSE", "NOTICE", "README.md", "README.en.md", "README.ja.md", "CONTRIBUTING.md", "CONTRIBUTING.en.md"}
            documents = (required - {"DevDX.exe"}) | {name for name in tracked if name in {"CHANGELOG.md", "AGENTS.md"} or name.startswith("docs/")}
            if not required.issubset(entries) or not documents.issubset(entries) or archive.testzip() is not None:
                raise ValueError("Windows binary ZIP verification failed")
            for name in documents:
                if name not in tracked or archive.read(name) != git("cat-file", "blob", tracked[name]):
                    raise ValueError(f"Windows distribution document differs from the commit: {name}")
    print(f"PASS: v{version}, exact Git blobs for {len(tracked)} source files, commit {commit}")
    return version


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dist", type=pathlib.Path, default=ROOT / "dist")
    parser.add_argument("--commit", required=True)
    parser.add_argument("--require-binary", action="store_true")
    parser.add_argument("--compare-source", type=pathlib.Path)
    arguments = parser.parse_args()
    verify(arguments.dist, arguments.commit, arguments.require_binary, arguments.compare_source)
