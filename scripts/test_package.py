"""Regression tests for source provenance, ZIP-only repackaging and distribution files."""
import contextlib
import importlib.util
import io
import pathlib
import shutil
import subprocess
import tempfile
import unittest
import zipfile
from unittest.mock import patch

import verify_release

spec = importlib.util.spec_from_file_location("devdx_package", pathlib.Path(__file__).with_name("package.py"))
package = importlib.util.module_from_spec(spec)
spec.loader.exec_module(package)


class PackagingRegression(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="devdx-package-test-")
        self.addCleanup(self.temp.cleanup)
        self.parent = pathlib.Path(self.temp.name)
        self.root = self.parent / "repo"
        self.root.mkdir()
        self.git("init", "-q")
        self.git("config", "user.name", "DevDX regression")
        self.git("config", "user.email", "devdx-regression@example.invalid")
        self.write(".gitignore", "dist/\npublish/\n__pycache__/\n/SOURCE_MANIFEST.sha256\n/SOURCE_TREE.txt\n/SOURCE_COMMIT.txt\n")
        self.write("VERSION", "0.1.23\n")
        self.write("app.txt", "line one\nline two\n")
        for name in ("LICENSE", "NOTICE", "README.md", "README.en.md", "README.ja.md", "CONTRIBUTING.md", "CONTRIBUTING.en.md", "AGENTS.md"):
            self.write(name, "Document " + name + "\n")
        self.commit()

    def git(self, *args):
        result = subprocess.run(["git", "-C", str(self.root), *args], capture_output=True, check=True)
        return result.stdout

    def write(self, name, text):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(text.encode("utf-8"))

    def commit(self):
        self.git("add", ".")
        self.git("commit", "-qm", "fixture")

    def build(self, root=None, binary=None):
        with contextlib.redirect_stdout(io.StringIO()):
            return package.build_packages(root or self.root, binary)

    def delivery(self):
        output = self.build()[0]
        directory = self.parent / "delivery"
        with zipfile.ZipFile(output) as archive:
            archive.extractall(directory)
        return directory

    def verify(self, require_binary=False):
        with patch.object(verify_release, "ROOT", self.root), contextlib.redirect_stdout(io.StringIO()):
            return verify_release.verify(self.root / "dist", self.git("rev-parse", "HEAD").decode().strip(), require_binary)

    def rewrite(self, path, edit):
        with zipfile.ZipFile(path) as archive:
            entries = [(entry, archive.read(entry)) for entry in archive.infolist()]
        with zipfile.ZipFile(path, "w") as archive:
            for entry, data in edit(entries):
                archive.writestr(entry, data)
        # Repair the outer digest deliberately: the inner provenance gate must
        # still reject changed metadata/content even with consistent checksums.
        sums = path.parent / "SHA256SUMS.txt"
        lines = sums.read_text(encoding="ascii").splitlines()
        sums.write_text("".join(package.digest(path.read_bytes()) + "  " + path.name + "\n"
                               if line.split("  ", 1)[1] == path.name else line + "\n" for line in lines), encoding="ascii")

    def test_exact_blobs_with_autocrlf_and_export_substitution(self):
        self.git("config", "core.autocrlf", "true")
        self.write(".gitattributes", "app.txt export-subst\n")
        self.write("app.txt", "line one\n$Format:%H$\n")
        self.commit()
        (self.root / "app.txt").unlink()
        self.git("checkout", "HEAD", "--", "app.txt")
        self.assertIn(b"\r\n", (self.root / "app.txt").read_bytes())
        committed = self.git("show", "HEAD:app.txt")
        output = self.build()[0]
        with zipfile.ZipFile(output) as archive:
            self.assertEqual(archive.read("app.txt"), committed)
            self.assertIn(b"$Format:%H$", archive.read("app.txt"))
            self.assertEqual(archive.read("SOURCE_COMMIT.txt"), self.git("rev-parse", "HEAD"))
        self.assertEqual(output.name, "DevDX_v0.1.23_COMPLETE_SOURCE.zip")

    def test_reproducible_source_archive(self):
        first = self.build()[0].read_bytes()
        second = self.build()[0].read_bytes()
        self.assertEqual(first, second)
        with zipfile.ZipFile(io.BytesIO(first)) as archive:
            self.assertTrue(all(info.date_time == (1980, 1, 1, 0, 0, 0) for info in archive.infolist()))
            self.assertTrue(all(info.create_system == 3 for info in archive.infolist()))
            self.assertTrue(all(info.compress_type == zipfile.ZIP_STORED for info in archive.infolist()))

    def test_valid_delivery_repackages_without_git(self):
        directory = self.delivery()
        source = self.build()[0]
        copy = self.build(directory)[0]
        with zipfile.ZipFile(source) as original, zipfile.ZipFile(copy) as repacked:
            self.assertEqual(original.namelist(), repacked.namelist())
            for name in original.namelist():
                self.assertEqual(original.read(name), repacked.read(name))

    def test_modified_missing_or_added_source_is_not_attributed_to_old_commit(self):
        directory = self.delivery()
        app = directory / "app.txt"
        original = app.read_bytes()
        app.write_bytes(b"changed")
        with self.assertRaises(package.PackageError):
            self.build(directory)
        app.unlink()
        with self.assertRaises(package.PackageError):
            self.build(directory)
        app.write_bytes(original)
        (directory / "new-source.cs").write_text("new source")
        with self.assertRaises(package.PackageError):
            self.build(directory)

    def test_corrupt_delivery_manifest_tree_and_commit_rejected(self):
        directory = self.delivery()
        for name, bad in (("SOURCE_MANIFEST.sha256", "not a manifest"), ("SOURCE_TREE.txt", "missing-file"), ("SOURCE_COMMIT.txt", "modified")):
            with self.subTest(name=name):
                path = directory / name
                original = path.read_bytes()
                path.write_text(bad)
                with self.assertRaises(package.PackageError):
                    self.build(directory)
                path.write_bytes(original)

    def test_reserved_metadata_tracked_after_zip_import_is_generated_once(self):
        for name in package.RESERVED:
            self.write(name, "old data")
            self.git("add", "-f", name)
        self.git("commit", "-qm", "import source delivery metadata")
        output = self.build()[0]
        with zipfile.ZipFile(output) as archive:
            self.assertEqual(len(archive.namelist()), len(set(archive.namelist())))
            for name in package.RESERVED:
                self.assertEqual(archive.namelist().count(name), 1)
            self.assertNotIn("SOURCE_MANIFEST.sha256", archive.read("SOURCE_TREE.txt").decode().splitlines())
            self.assertEqual(archive.read("SOURCE_COMMIT.txt"), self.git("rev-parse", "HEAD"))

    def test_uncommitted_and_untracked_source_rejected(self):
        self.write("app.txt", "changed\n")
        with self.assertRaises(package.PackageError):
            self.build()
        self.git("checkout", "--", "app.txt")
        self.write("new-source.cs", "source\n")
        with self.assertRaises(package.PackageError):
            self.build()

    def test_binary_contains_exact_snapshot_distribution_documents(self):
        binary = self.root / "publish"
        binary.mkdir()
        (binary / "DevDX.exe").write_bytes(b"test executable fixture")
        outputs = self.build(binary=binary)
        self.assertEqual([p.name for p in outputs], ["DevDX_v0.1.23_COMPLETE_SOURCE.zip", "DevDX_v0.1.23_Windows_x64.zip", "SHA256SUMS.txt"])
        with zipfile.ZipFile(outputs[1]) as archive:
            self.assertTrue(all(info.compress_type == zipfile.ZIP_DEFLATED for info in archive.infolist()))
            for name in ("LICENSE", "NOTICE", "README.md", "README.en.md", "README.ja.md", "CONTRIBUTING.md", "CONTRIBUTING.en.md", "AGENTS.md"):
                self.assertEqual(archive.read(name), self.git("show", "HEAD:" + name))
        for line in outputs[2].read_text().splitlines():
            expected, name = line.split("  ", 1)
            self.assertEqual(package.digest((self.root / "dist" / name).read_bytes()), expected)

    def test_failed_binary_package_does_not_publish_partial_outputs(self):
        binary = self.root / "publish"
        binary.mkdir()
        with self.assertRaises(package.PackageError):
            self.build(binary=binary)
        self.assertFalse(list((self.root / "dist").glob("*.zip")))
        self.assertFalse((self.root / "dist" / "SHA256SUMS.txt").exists())

    def test_source_delivery_can_repackage_after_dotnet_build(self):
        self.write("src/App/App.csproj", "<Project/>\n")
        self.commit()
        directory = self.delivery()
        for name in ("src/App/bin/Release/App.dll", "src/App/obj/project.assets.json", "publish/DevDX.exe", "scripts/__pycache__/package.pyc"):
            path = directory / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"generated output")
        output = self.build(directory)[0]
        with zipfile.ZipFile(output) as archive:
            self.assertNotIn("src/App/bin/Release/App.dll", archive.namelist())
            self.assertIn("src/App/App.csproj", archive.namelist())

    def test_release_verifier_rejects_source_link_metadata(self):
        source = self.build()[0]
        self.assertEqual(self.verify(), "0.1.23")
        def edit(entries):
            for entry, data in entries:
                if entry.filename == "app.txt":
                    entry.external_attr = 0o120777 << 16
                yield entry, data
        self.rewrite(source, edit)
        with self.assertRaisesRegex(ValueError, "file type or attributes"):
            self.verify()

    def test_release_verifier_checks_git_executable_mode(self):
        self.git("update-index", "--chmod=+x", "app.txt")
        self.git("commit", "-qm", "executable fixture")
        self.git("config", "core.filemode", "false")
        source = self.build()[0]
        self.assertEqual(self.verify(), "0.1.23")
        def edit(entries):
            for entry, data in entries:
                if entry.filename == "app.txt":
                    entry.external_attr = 0o100644 << 16
                yield entry, data
        self.rewrite(source, edit)
        with self.assertRaisesRegex(ValueError, "mode differs from the commit"):
            self.verify()

    def test_release_verifier_rejects_nul_truncated_raw_zip_names(self):
        source = self.build()[0]
        def edit(entries):
            for entry, data in entries:
                if entry.filename == "app.txt":
                    entry = package.zip_entry("app.txtXhidden", compression=zipfile.ZIP_STORED)
                yield entry, data
        self.rewrite(source, edit)
        raw = source.read_bytes()
        self.assertEqual(raw.count(b"app.txtXhidden"), 2)  # Local and central headers.
        source.write_bytes(raw.replace(b"app.txtXhidden", b"app.txt\x00hidden"))
        sums = source.parent / "SHA256SUMS.txt"
        sums.write_text(package.digest(source.read_bytes()) + "  " + source.name + "\n", encoding="ascii")
        with zipfile.ZipFile(source) as archive:
            self.assertEqual(archive.getinfo("app.txt").orig_filename, "app.txt\x00hidden")
            self.assertEqual(archive.read("app.txt"), self.git("show", "HEAD:app.txt"))
        with self.assertRaisesRegex(ValueError, "Unsafe source path"):
            self.verify()

    def test_release_verifier_rejects_missing_or_changed_binary_docs(self):
        binary = self.root / "publish"
        binary.mkdir()
        (binary / "DevDX.exe").write_bytes(b"test executable fixture")
        self.write("docs/current.md", "Current distribution instructions\n")
        self.commit()
        for document, missing in (("LICENSE", False), ("README.en.md", False), ("AGENTS.md", True), ("docs/current.md", True)):
            with self.subTest(document=document, missing=missing):
                output = self.build(binary=binary)[1]
                self.assertEqual(self.verify(True), "0.1.23")
                def edit(entries):
                    for entry, data in entries:
                        if entry.filename == document:
                            if missing:
                                continue
                            data = b"stale or modified document"
                        yield entry, data
                self.rewrite(output, edit)
                with self.assertRaises(ValueError):
                    self.verify(True)

    def test_release_verifier_rejects_binary_links_and_path_aliases(self):
        binary = self.root / "publish"
        binary.mkdir()
        (binary / "DevDX.exe").write_bytes(b"test executable fixture")
        for name, mode in (("../outside", 0o100644), ("license", 0o100644),
                           ("LICENSE/child.txt", 0o100644), ("link", 0o120777)):
            with self.subTest(name=name, mode=mode):
                output = self.build(binary=binary)[1]
                self.rewrite(output, lambda entries: [*entries, (package.zip_entry(name, mode), b"fixture")])
                with self.assertRaises((ValueError, package.PackageError)):
                    self.verify(True)


if __name__ == "__main__":
    if not shutil.which("git"):
        raise SystemExit("Git is required for packaging regression tests")
    unittest.main(verbosity=2)
