"""Package exact Git blobs, or verify and repackage an unchanged source delivery.

A source ZIP without .git can be repackaged only while its manifest still matches.
Commit local edits in Git before publishing them as a different source revision.
"""
from __future__ import annotations

import argparse
import hashlib
import os
import pathlib
import re
import stat
import subprocess
import sys
import tempfile
import zipfile

RESERVED = {"SOURCE_MANIFEST.sha256", "SOURCE_TREE.txt", "SOURCE_COMMIT.txt"}
MAX_SOURCE_BYTES = 2 * 1024 * 1024 * 1024
MAX_ENTRIES = 100000


class PackageError(Exception):
    """A package could not be verified against its declared source revision."""


def digest(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def safe_name(name: str) -> str:
    parts = name.split("/")
    if (not name or len(name) > 500 or "\\" in name or any(
        not part or part in {".", ".."} or len(part) > 200 or part.endswith((".", " ")) or
        any(ord(c) < 32 or c in '<>:"|?*' for c in part) or
        re.fullmatch(r"CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9]", part.split(".")[0], re.I)
        for part in parts
    )):
        raise PackageError(f"Unsafe source path: {name!r}")
    return name


def git(root: pathlib.Path, *args: str) -> bytes:
    result = subprocess.run(["git", "-C", str(root), *args], capture_output=True, check=False)
    if result.returncode:
        raise PackageError(f"Git {' '.join(args[:2])} failed: {result.stderr.decode('utf-8', errors='replace').strip()}")
    return result.stdout


def read_git(root: pathlib.Path) -> tuple[str, dict[str, bytes], dict[str, int]]:
    top = pathlib.Path(git(root, "rev-parse", "--show-toplevel").decode().strip()).resolve()
    if top != root:
        raise PackageError("The packaging script must be at the repository root")
    commit = git(root, "rev-parse", "HEAD").decode().strip()
    if not re.fullmatch(r"[0-9a-f]{40}|[0-9a-f]{64}", commit):
        raise PackageError("Invalid Git commit identity")
    if git(root, "status", "--porcelain", "--untracked-files=no"):
        raise PackageError("Tracked source changes are not committed; commit them before packaging")
    untracked = git(root, "ls-files", "--others", "--exclude-standard", "-z")
    extra = [name.decode("utf-8") for name in untracked.split(b"\0") if name]
    extra = [name for name in extra if name not in RESERVED and not name.startswith("dist/")]
    if extra:
        raise PackageError(f"Untracked source files must be committed or explicitly ignored: {extra[0]}")
    tree = git(root, "ls-tree", "-r", "-z", "--full-tree", commit)
    entries = []
    names = set()
    for row in tree.split(b"\0"):
        if not row:
            continue
        header, raw_name = row.split(b"\t", 1)
        mode, kind, oid = header.decode("ascii").split(" ")
        name = safe_name(raw_name.decode("utf-8"))
        if name in RESERVED:
            continue  # Rebuild metadata exactly once, including ZIP-imported Git repos.
        if mode not in {"100644", "100755"} or kind != "blob":
            raise PackageError(f"Links, submodules and special Git entries are unsupported: {name}")
        if name.casefold() in names:
            raise PackageError("Case-insensitive source path collision")
        names.add(name.casefold())
        entries.append((name, oid, int(mode, 8)))
    if len(entries) > MAX_ENTRIES:
        raise PackageError("Source entry limit exceeded")
    # cat-file reads committed bytes without checkout conversion, attributes,
    # export-subst, filters or core.autocrlf affecting the ZIP.
    process = subprocess.run(
        ["git", "-C", str(root), "cat-file", "--batch"],
        input=("\n".join(oid for _, oid, _ in entries) + "\n").encode("ascii"),
        capture_output=True, check=False,
    )
    if process.returncode:
        raise PackageError("Could not read committed Git blobs")
    payload = process.stdout
    position = 0
    files: dict[str, bytes] = {}
    modes: dict[str, int] = {}
    total = 0
    for name, oid, mode in entries:
        end = payload.find(b"\n", position)
        if end < 0:
            raise PackageError("Truncated Git blob response")
        header = payload[position:end].decode("ascii").split(" ")
        if len(header) != 3 or header[:2] != [oid, "blob"]:
            raise PackageError("Unexpected Git blob response")
        size = int(header[2])
        total += size
        if total > MAX_SOURCE_BYTES:
            raise PackageError("Source size limit exceeded")
        position = end + 1
        content = payload[position:position + size]
        if len(content) != size or payload[position + size:position + size + 1] != b"\n":
            raise PackageError("Truncated Git blob content")
        position += size + 1
        files[name] = content
        modes[name] = mode
    return commit, files, modes


def generated_extra(root: pathlib.Path, relative: pathlib.PurePosixPath) -> bool:
    if relative.parts[0] in {"dist", "publish"} or "__pycache__" in relative.parts:
        return True
    # These are DevDX's .NET build outputs, not a generic source import policy.
    # Existing manifest entries are always checked, even under these directories.
    for index, part in enumerate(relative.parts[:-1]):
        if part in {"bin", "obj"}:
            parent = root.joinpath(*relative.parts[:index])
            if any(parent.glob("*.csproj")):
                return True
    return False


def plain_path(root: pathlib.Path, name: str) -> pathlib.Path:
    path = root
    for part in safe_name(name).split("/"):
        path = path / part
        if path.is_symlink():
            raise PackageError(f"Symlink in delivered source: {name}")
    return path


def read_delivery(root: pathlib.Path) -> tuple[str, dict[str, bytes], dict[str, int]]:
    for name in RESERVED:
        if not plain_path(root, name).is_file():
            raise PackageError("No Git checkout or complete source metadata found; clone the repo or extract the full source ZIP")
    commit = (root / "SOURCE_COMMIT.txt").read_text(encoding="ascii").strip()
    if not re.fullmatch(r"[0-9a-f]{40}|[0-9a-f]{64}", commit):
        raise PackageError("Invalid source delivery commit identity")
    manifest: dict[str, str] = {}
    names = set()
    for line in (root / "SOURCE_MANIFEST.sha256").read_text(encoding="utf-8").splitlines():
        match = re.fullmatch(r"([0-9a-f]{64})  (.+)", line)
        if not match:
            raise PackageError("Invalid source manifest line")
        expected, name = match.groups()
        safe_name(name)
        if name in RESERVED or name.casefold() in names:
            raise PackageError("Duplicate or reserved source manifest entry")
        names.add(name.casefold())
        manifest[name] = expected
    tree = (root / "SOURCE_TREE.txt").read_text(encoding="utf-8").splitlines()
    if not manifest or tree != sorted(manifest) or len(tree) > MAX_ENTRIES:
        raise PackageError("Source tree and manifest do not match")
    files: dict[str, bytes] = {}
    modes: dict[str, int] = {}
    total = 0
    for name, expected in manifest.items():
        path = plain_path(root, name)
        if not path.is_file():
            raise PackageError(f"Delivered source file is missing: {name}")
        total += path.stat().st_size
        if total > MAX_SOURCE_BYTES:
            raise PackageError("Source size limit exceeded")
        content = path.read_bytes()
        if digest(content) != expected:
            raise PackageError(f"Delivered source was modified: {name}. Commit local edits in Git before packaging")
        files[name] = content
        modes[name] = 0o100755 if path.stat().st_mode & 0o111 else 0o100644
    for directory, subdirs, filenames in os.walk(root, followlinks=False):
        parent = pathlib.Path(directory)
        for name in list(subdirs):
            path = parent / name
            relative = pathlib.PurePosixPath(path.relative_to(root).as_posix())
            if generated_extra(root, relative / "_"):
                subdirs.remove(name)
            elif path.is_symlink():
                raise PackageError(f"Symlink in delivered source: {relative}")
        for name in filenames:
            path = parent / name
            relative = path.relative_to(root).as_posix()
            if relative not in files and relative not in RESERVED and not generated_extra(root, pathlib.PurePosixPath(relative)):
                raise PackageError(f"Source file not covered by delivery manifest: {relative}. Commit local edits in Git before packaging")
    return commit, files, modes


def zip_entry(name: str, mode: int = 0o100644, compression: int = zipfile.ZIP_DEFLATED) -> zipfile.ZipInfo:
    entry = zipfile.ZipInfo(name, (1980, 1, 1, 0, 0, 0))
    entry.compress_type = compression
    entry.create_system = 3
    entry.external_attr = mode << 16
    return entry


def verify_zip(path: pathlib.Path, expected: dict[str, bytes]) -> None:
    with zipfile.ZipFile(path) as archive:
        names = archive.namelist()
        if len(set(names)) != len(names) or set(names) != set(expected) or archive.testzip() is not None:
            raise PackageError("ZIP entry or CRC validation failed")
        for name, content in expected.items():
            if digest(archive.read(name)) != digest(content):
                raise PackageError(f"ZIP content validation failed: {name}")


def build_packages(root: pathlib.Path, binary: pathlib.Path | None = None) -> list[pathlib.Path]:
    root = root.resolve()
    commit, files, modes = read_git(root) if (root / ".git").exists() else read_delivery(root)
    version = files.get("VERSION", b"").decode("ascii").strip()
    if not re.fullmatch(r"(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)", version):
        raise PackageError("VERSION must contain a numeric semantic version")
    names = sorted(files)
    files["SOURCE_MANIFEST.sha256"] = ("\n".join(digest(files[name]) + "  " + name for name in names) + "\n").encode("utf-8")
    files["SOURCE_TREE.txt"] = ("\n".join(names) + "\n").encode("utf-8")
    files["SOURCE_COMMIT.txt"] = (commit + "\n").encode("ascii")
    dist = root / "dist"
    dist.mkdir(exist_ok=True)
    outputs = []
    with tempfile.TemporaryDirectory(prefix=".devdx-package-", dir=dist) as temp:
        stage = pathlib.Path(temp)
        source = stage / f"DevDX_v{version}_COMPLETE_SOURCE.zip"
        with zipfile.ZipFile(source, "w") as archive:
            for name, data in sorted(files.items()):
                # Stored entries make source ZIP bytes independent of zlib versions.
                archive.writestr(zip_entry(name, modes.get(name, 0o100644), zipfile.ZIP_STORED), data)
        verify_zip(source, files)
        outputs.append(source)
        if binary is not None:
            binary = binary.resolve()
            if not (binary / "DevDX.exe").is_file() or binary.is_symlink():
                raise PackageError("Windows publish folder must contain DevDX.exe")
            output = stage / f"DevDX_v{version}_Windows_x64.zip"
            binary_files = {}
            for path in sorted(binary.rglob("*")):
                if path.is_symlink():
                    raise PackageError("Symlinks are not accepted in a binary package")
                if path.is_file():
                    name = safe_name(path.relative_to(binary).as_posix())
                    binary_files[name] = path.read_bytes()
            documents = {"LICENSE", "NOTICE", "README.md", "README.en.md", "README.ja.md", "CONTRIBUTING.md", "CONTRIBUTING.en.md"}
            if not documents.issubset(files):
                raise PackageError("Required binary distribution documents are missing from source")
            documents.update(name for name in files if name in {"CHANGELOG.md", "AGENTS.md"} or name.startswith("docs/"))
            for name in sorted(documents):
                if name in binary_files and binary_files[name] != files[name]:
                    raise PackageError(f"Binary publish folder contains a conflicting document: {name}")
                binary_files[name] = files[name]
            with zipfile.ZipFile(output, "w") as archive:
                for name, data in binary_files.items():
                    archive.writestr(zip_entry(name), data)
            verify_zip(output, binary_files)
            outputs.append(output)
        sums = stage / "SHA256SUMS.txt"
        sums.write_text("".join(digest(path.read_bytes()) + "  " + path.name + "\n" for path in outputs), encoding="ascii")
        outputs.append(sums)
        targets = [dist / path.name for path in outputs]
        for path, target in zip(outputs, targets):
            os.replace(path, target)
    print("Packaged", commit, *[path.name for path in targets])
    return targets


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=pathlib.Path, help="Windows publish folder containing DevDX.exe")
    args = parser.parse_args()
    try:
        build_packages(pathlib.Path(__file__).resolve().parents[1], args.binary)
    except (PackageError, OSError, ValueError, UnicodeError, zipfile.BadZipFile) as error:
        print(f"Packaging failed: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
