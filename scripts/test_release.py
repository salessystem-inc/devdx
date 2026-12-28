"""Offline regression tests for release identity, draft recovery and asset gates."""
from __future__ import annotations

import contextlib
import copy
import io
import json
import os
import pathlib
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import release


class ReleaseRegression(unittest.TestCase):
    commit = "1" * 40
    other_commit = "2" * 40
    tag = "v0.1.1"

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="devdx-release-test-")
        self.addCleanup(self.temporary.cleanup)
        self.root = pathlib.Path(self.temporary.name)
        (self.root / "dist").mkdir()
        notes = self.root / "docs" / "releases"
        notes.mkdir(parents=True)
        (notes / "v0.1.1.md").write_text("Verified release fixture\n", encoding="utf-8")
        self.expected = {}
        for name in ("DevDX_v0.1.1_COMPLETE_SOURCE.zip", "DevDX_v0.1.1_Windows_x64.zip", "SHA256SUMS.txt"):
            path = self.root / "dist" / name
            path.write_bytes(("Fixture bytes for " + name).encode("ascii"))
            self.expected[name] = release.Asset(path, path.stat().st_size, release.sha256(path))
        self.head = self.commit
        self.remote_tag = None
        self.remote_release = None
        self.annotated_objects = {}
        self.commands = []
        self.requests = []
        self.fail_create_after_one_asset = False
        self.move_tag_after_create = False
        self.move_main_after_create = False
        self.hide_draft_at_tag_endpoint = False
        self.corrupt_published_result = False

    def remote_assets(self, names=None):
        return [{"name": name, "state": "uploaded", "size": asset.size, "digest": "sha256:" + asset.digest}
                for name, asset in self.expected.items() if names is None or name in names]

    def existing(self, *, draft=False, names=None):
        self.remote_tag = {"object": {"type": "commit", "sha": self.commit}}
        self.remote_release = {"id": 123, "tag_name": self.tag, "draft": draft,
                               "prerelease": True, "assets": self.remote_assets(names)}

    def fake_api(self, path, *, missing_ok=False, fields=None, method=None):
        self.requests.append((path, copy.deepcopy(fields), method))
        if path.endswith("/git/ref/heads/main"):
            return {"object": {"sha": self.head}}
        if path.endswith("/git/ref/tags/" + self.tag):
            if self.remote_tag is None and not missing_ok:
                raise RuntimeError("Missing tag")
            return copy.deepcopy(self.remote_tag)
        if "/git/tags/" in path:
            return copy.deepcopy(self.annotated_objects[path.rsplit("/", 1)[1]])
        if path.endswith("/git/refs"):
            self.assertEqual(fields, {"ref": "refs/tags/" + self.tag, "sha": self.commit})
            self.assertIsNone(self.remote_tag, "A tag must not be replaced")
            self.remote_tag = {"object": {"type": "commit", "sha": fields["sha"]}}
            return copy.deepcopy(self.remote_tag)
        if path.endswith("/releases/tags/" + self.tag):
            if self.hide_draft_at_tag_endpoint and self.remote_release and self.remote_release["draft"]:
                return None
            return copy.deepcopy(self.remote_release)
        if path.endswith("/releases?per_page=100&page=1"):
            return [copy.deepcopy(self.remote_release)] if self.remote_release else []
        if path.endswith("/releases/123"):
            if fields is not None:
                self.assertEqual(method, "PATCH")
                self.assertEqual(fields, {"draft": False})
                self.assertEqual(self.remote_release["draft"], True)
                self.assertEqual({a["name"] for a in self.remote_release["assets"]}, set(self.expected))
                self.remote_release["draft"] = False
                if self.corrupt_published_result:
                    self.remote_release["assets"][0]["digest"] = "sha256:" + "0" * 64
            return copy.deepcopy(self.remote_release)
        raise AssertionError("Unexpected network operation: " + path)

    def fake_command(self, arguments, *, check):
        self.commands.append(list(arguments))
        self.assertTrue(check)
        self.assertNotIn("--clobber", arguments)
        self.assertEqual(arguments[:2], ["gh", "release"])
        names = [name for name, asset in self.expected.items() if str(asset.path) in arguments]
        if arguments[2] == "create":
            self.assertIsNone(self.remote_release, "Existing releases must not be recreated")
            self.assertIn("--draft", arguments)
            self.assertIn("--prerelease", arguments)
            self.assertIn("--verify-tag", arguments)
            self.assertEqual(arguments[arguments.index("--target") + 1], self.commit)
            self.assertEqual(set(names), set(self.expected))
            self.remote_release = {"id": 123, "tag_name": self.tag, "draft": True,
                                   "prerelease": True, "assets": self.remote_assets(names)}
            if self.fail_create_after_one_asset:
                self.remote_release["assets"] = self.remote_assets([next(iter(self.expected))])
                raise subprocess.CalledProcessError(1, arguments)
            if self.move_tag_after_create:
                self.remote_tag["object"]["sha"] = self.other_commit
            if self.move_main_after_create:
                self.head = self.other_commit
        elif arguments[2] == "upload":
            self.assertTrue(self.remote_release["draft"])
            existing = {asset["name"] for asset in self.remote_release["assets"]}
            self.assertFalse(existing & set(names), "Existing assets must not be uploaded again")
            self.remote_release["assets"].extend(self.remote_assets(names))
        else:
            raise AssertionError("Unexpected command: " + repr(arguments))
        return subprocess.CompletedProcess(arguments, 0)

    def run_release(self):
        output = io.StringIO()
        with (patch.object(release, "ROOT", self.root),
              patch.object(release, "verify", return_value="0.1.1"),
              patch.object(release, "api", side_effect=self.fake_api),
              patch.object(release.subprocess, "run", side_effect=self.fake_command),
              patch.dict(os.environ, {"GH_REPO": "example/devdx"}),
              patch.object(sys, "argv", ["release.py", "--commit", self.commit]),
              contextlib.redirect_stdout(output)):
            release.main()
        return output.getvalue()

    def test_new_release_is_verified_as_draft_before_publication(self):
        output = self.run_release()
        self.assertFalse(self.remote_release["draft"])
        self.assertIn("Published and verified", output)
        self.assertEqual([c[2] for c in self.commands], ["create"])
        self.assertEqual(sum(method == "PATCH" for _, _, method in self.requests), 1)

    def test_complete_existing_prerelease_is_idempotent(self):
        self.existing()
        output = self.run_release()
        self.assertIn("Verified existing prerelease", output)
        self.assertEqual(self.commands, [])
        self.assertFalse(any(fields is not None for _, fields, _ in self.requests))

    def test_partial_published_release_is_not_success(self):
        self.existing(names=[next(iter(self.expected))])
        with self.assertRaisesRegex(ValueError, "missing assets"):
            self.run_release()
        self.assertEqual(self.commands, [])
        self.assertFalse(any(method == "PATCH" for _, _, method in self.requests))

    def test_existing_asset_mismatch_is_never_overwritten(self):
        changes = ({"digest": None}, {"digest": "sha256:" + "0" * 64}, {"size": 1}, {"state": "starter"})
        for draft in (False, True):
            for change in changes:
                with self.subTest(draft=draft, change=change):
                    self.existing(draft=draft)
                    self.remote_release["assets"][0].update(change)
                    with self.assertRaisesRegex(ValueError, "cannot be verified"):
                        self.run_release()
                    self.assertEqual(self.commands, [])
                    self.assertEqual(self.remote_release["draft"], draft)

    def test_extra_or_duplicate_assets_fail(self):
        for extra in ({"name": "unexpected.zip"}, None):
            with self.subTest(extra=extra):
                self.existing(draft=True)
                self.remote_release["assets"].append(extra or copy.deepcopy(self.remote_release["assets"][0]))
                with self.assertRaisesRegex(ValueError, "extra or duplicate"):
                    self.run_release()
                self.assertEqual(self.commands, [])

    def test_draft_can_resume_only_missing_assets(self):
        first = next(iter(self.expected))
        self.existing(draft=True, names=[first])
        original = copy.deepcopy(self.remote_release["assets"][0])
        self.run_release()
        self.assertEqual([c[2] for c in self.commands], ["upload"])
        self.assertNotIn(str(self.expected[first].path), self.commands[0])
        self.assertEqual(self.remote_release["assets"][0], original)
        self.assertFalse(self.remote_release["draft"])

    def test_partial_upload_failure_stays_draft_and_can_retry_safely(self):
        self.fail_create_after_one_asset = True
        with self.assertRaises(subprocess.CalledProcessError):
            self.run_release()
        self.assertTrue(self.remote_release["draft"])
        self.assertEqual(len(self.remote_release["assets"]), 1)
        self.assertFalse(any(method == "PATCH" for _, _, method in self.requests))
        self.fail_create_after_one_asset = False
        self.run_release()
        self.assertEqual([c[2] for c in self.commands], ["create", "upload"])
        self.assertFalse(self.remote_release["draft"])

    def test_draft_hidden_from_tag_endpoint_is_found_without_duplicate_create(self):
        self.existing(draft=True)
        self.hide_draft_at_tag_endpoint = True
        self.run_release()
        self.assertEqual(self.commands, [])
        self.assertFalse(self.remote_release["draft"])

    def test_non_prerelease_and_unverified_tag_are_rejected(self):
        self.existing()
        self.remote_release["prerelease"] = False
        with self.assertRaisesRegex(ValueError, "unexpected tag, draft or prerelease"):
            self.run_release()
        self.existing(draft=True)
        self.remote_tag = None
        with self.assertRaisesRegex(ValueError, "tag could not be verified"):
            self.run_release()
        self.assertEqual(self.commands, [])

    def test_wrong_tag_commit_is_rejected_without_changes(self):
        self.existing()
        self.remote_tag["object"]["sha"] = self.other_commit
        with self.assertRaisesRegex(ValueError, "different commit"):
            self.run_release()
        self.assertEqual(self.commands, [])

    def test_annotated_tag_resolves_to_the_exact_commit(self):
        self.existing()
        annotation = "a" * 40
        self.remote_tag = {"object": {"type": "tag", "sha": annotation}}
        self.annotated_objects[annotation] = {"object": {"type": "commit", "sha": self.commit}}
        self.assertIn("Verified existing prerelease", self.run_release())

    def test_main_advanced_before_start_has_no_remote_mutation(self):
        self.head = self.other_commit
        self.assertIn("main advanced", self.run_release())
        self.assertEqual(self.commands, [])
        self.assertFalse(any(fields is not None for _, fields, _ in self.requests))

    def test_tag_move_after_upload_blocks_publication(self):
        self.move_tag_after_create = True
        with self.assertRaisesRegex(ValueError, "different commit"):
            self.run_release()
        self.assertTrue(self.remote_release["draft"])
        self.assertFalse(any(method == "PATCH" for _, _, method in self.requests))

    def test_main_move_after_upload_retains_draft(self):
        self.move_main_after_create = True
        self.assertIn("verified draft retained", self.run_release())
        self.assertTrue(self.remote_release["draft"])
        self.assertFalse(any(method == "PATCH" for _, _, method in self.requests))

    def test_published_result_is_read_back_and_verified(self):
        self.corrupt_published_result = True
        with self.assertRaisesRegex(ValueError, "cannot be verified"):
            self.run_release()

    def test_api_sends_boolean_draft_state_as_json_boolean(self):
        result = subprocess.CompletedProcess([], 0, json.dumps({"id": 123}), "")
        with patch.object(release.subprocess, "run", return_value=result) as runner:
            release.api("repos/example/devdx/releases/123", fields={"draft": False}, method="PATCH")
        self.assertEqual(runner.call_args.args[0], ["gh", "api", "--method", "PATCH",
                         "repos/example/devdx/releases/123", "--field", "draft=false"])


if __name__ == "__main__":
    unittest.main(verbosity=2)
