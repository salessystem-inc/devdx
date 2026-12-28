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
        for name in ("LICENSE", "NOTICE", "README.md", "README.en.md", "README.ja.md", "CONTRIBUTING.md", "CONTRIBUTING.en.md"):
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
            for name in ("LICENSE", "NOTICE", "README.md", "README.en.md", "README.ja.md", "CONTRIBUTING.md", "CONTRIBUTING.en.md"):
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


if __name__ == "__main__":
    if not shutil.which("git"):
        raise SystemExit("Git is required for packaging regression tests")
    unittest.main(verbosity=2)
