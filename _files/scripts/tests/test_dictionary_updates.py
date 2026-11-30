"""Dictionary preview, progress, and cancellation with local release fixtures."""
import hashlib
import io
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import dictionary_updater as updater


class Response(io.BytesIO):
    def __init__(self, data):
        super().__init__(data)
        self.headers = {"Content-Length": str(len(data))}


class DictionaryUpdatesTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp(prefix="mason-dictionary-update-")).resolve()
        self.dictionary = self.root / "rime_frost.dict.yaml"
        self.dictionary.write_text("---\nname: rime_frost\n...\n旧词\tjiu ci\n", encoding="utf-8")
        self.original = self.dictionary.read_bytes()
        self.new_file = self.root / "cn_dicts/online.dict.yaml"
        self.personal = self.root / "mason-learning.tsv"
        self.personal.write_bytes(b"personal fixture")
        package = io.BytesIO()
        with zipfile.ZipFile(package, "w") as archive:
            archive.writestr("rime_frost.schema.yaml", "schema: rime_frost")
            archive.writestr("rime_frost.dict.yaml", "---\nname: rime_frost\n...\n新词\txin ci\n")
            archive.writestr("cn_dicts/online.dict.yaml", "网络用语\twang luo yong yu\n")
        self.payload = package.getvalue()
        digest = "sha256:" + hashlib.sha256(self.payload).hexdigest()
        self.release = dict(id=12, asset_id=34, tag="1.0.7", asset_name=updater.ASSET_NAME,
                            url=updater.REPOSITORY+"/releases/download/1.0.7/"+updater.ASSET_NAME,
                            digest=digest, size=0, source="release-page", notes="")

    def check(self):
        return updater.check_update(self.root, details=True, release_provider=lambda: self.release)

    def update(self, deploy, **options):
        return updater.update_dictionary(self.root, "private engine", deploy_fn=deploy,
                                         release_provider=lambda: self.release, **options)

    def test_preview_uses_upstream_notes_without_installing(self):
        page = ('<div class="markdown-body my-3"><ul><li>新增网络用语：例词</li>'
                '<li>补充常用词</li></ul></div><div>Not release content</div>').encode()
        with patch.object(updater.github_updates, "open_retry", return_value=Response(page)) as get:
            data = self.check()
        self.assertTrue(data["has_update"])
        self.assertEqual(data["notes"], ["新增网络用语：例词", "补充常用词"])
        self.assertTrue(get.call_args.args[0].full_url.endswith("/releases/tag/1.0.7"))
        self.assertEqual(self.dictionary.read_bytes(), self.original)
        self.assertFalse(self.new_file.exists())

    def test_installed_digest_matches_both_metadata_sources(self):
        updater._write_state(self.root, dict(release_tag="v1.0.7",
            asset_id=updater.ASSET_NAME+":"+self.release["digest"],
            file_hashes={"rime_frost.dict.yaml": updater._hash(self.dictionary)}))
        with patch.object(updater.github_updates, "open_retry") as request:
            data = self.check()
        self.assertFalse(data["has_update"])
        self.assertEqual(updater.read_update_state(self.root)["status"], "latest")
        request.assert_not_called()

    def test_progress_uses_download_size_when_release_has_no_asset_size(self):
        events = []
        with patch.object(updater.github_updates, "open_retry", return_value=Response(self.payload)):
            result = self.update(lambda unused: (True, ""), progress=events.append)
        transfer = next(event for event in events if event.get("bytes_per_second", 0) > 0)
        self.assertEqual(transfer["total"], len(self.payload))
        self.assertEqual(transfer["percent"], 100)
        self.assertIn("deploy", {event["phase"] for event in events})
        self.assertTrue(result.changed)
        self.assertTrue(self.new_file.exists())
        self.assertEqual(self.personal.read_bytes(), b"personal fixture")

    def test_cancellation_during_deploy_restores_the_original_package(self):
        canceled = False
        phases, deployed, lifecycle = [], [], []

        def check_cancel():
            if canceled:
                raise updater.UpdateCanceled("已取消词库更新。")

        def deploy(unused):
            nonlocal canceled
            deployed.append(self.dictionary.read_bytes())
            canceled = True
            return True, ""

        with patch.object(updater.github_updates, "open_retry", return_value=Response(self.payload)):
            with self.assertRaises(updater.UpdateCanceled):
                self.update(deploy, check_cancel=check_cancel, progress=lambda event: phases.append(event["phase"]),
                            before_apply=lambda: lifecycle.append("stop"), after_apply=lambda: lifecycle.append("resume"))
        self.assertEqual(self.dictionary.read_bytes(), self.original)
        self.assertFalse(self.new_file.exists())
        self.assertEqual(deployed[-1], self.original)
        self.assertIn("rollback", phases)
        self.assertEqual(lifecycle, ["stop", "resume"])
        self.assertEqual(updater.read_update_state(self.root), {})
