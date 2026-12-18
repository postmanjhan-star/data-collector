import base64
import hashlib
import json
import os
import unittest
import zipfile
from unittest.mock import patch
from urllib.error import HTTPError
from pathlib import Path
from tempfile import TemporaryDirectory

from tools.gitea_updates import ASSET, PKI_ASSET, Gitea, Http, local_build, validate
from tools import publish_collector as gui

SERVER = "https://git.example.test:8443/git"
REPO = "smt/collector"
ATTACHMENT = SERVER + "/attachments/11111111-1111-1111-1111-111111111111"
SETUP = b"MZtest"
PKI = b"test public CA kit"
PKI_ATTACHMENT = SERVER + "/attachments/22222222-2222-2222-2222-222222222222"
BUILD = dict(schema=1, version="2.5.1", source="a" * 40, size=len(SETUP),
             sha256=hashlib.sha256(SETUP).hexdigest(), build=123)


class FakeGitea:
    def __init__(self, test):
        self.test = test
        self.files = {}
        self.release = None
        self.download = SETUP
        self.pki = PKI
        self.previous = {}
        self.writes = []

    def request(self, url, method="GET", body=None, auth=None, **kwargs):
        if url == PKI_ATTACHMENT:
            self.test.assertTrue(auth.startswith("Basic "))
            self.test.assertFalse(kwargs["redirect"]("https://evil.example/file"))
            return self.pki
        if url == ATTACHMENT:
            self.test.assertTrue(auth.startswith("Basic "))
            self.test.assertFalse(kwargs["redirect"]("https://evil.example/file"))
            return self.download
        api = f"{SERVER}/api/v1/repos/{REPO}"
        self.test.assertTrue(url.startswith(api + "/"))
        self.test.assertEqual(auth, "token fake")
        path = url[len(api):]
        if method != "GET":
            self.writes.append((method, path))
        if path == "/releases":
            self.test.assertEqual(body["target_commitish"], "test-updates")
            self.release = dict(id=7, draft=False, prerelease=body["prerelease"], tag_name=body["tag_name"], assets=[])
            return json.dumps(self.release)
        if path == "/releases/7" and method == "PATCH":
            self.test.assertIn("stable", self.files)
            self.release.update(body)
            return json.dumps(self.release)
        if self.release and path == "/releases/tags/" + self.release["tag_name"]:
            return json.dumps(self.release)
        if path in self.previous:
            return json.dumps(self.previous[path])
        if path == f"/releases/7/assets?name={PKI_ASSET}":
            self.test.assertEqual(kwargs["filename"], PKI_ASSET)
            self.test.assertEqual(body, PKI)
            self.release["assets"].append(dict(name=PKI_ASSET, size=len(body), browser_download_url=PKI_ATTACHMENT))
            return b"{}"
        if path == f"/releases/7/assets?name={ASSET}":
            self.test.assertEqual(kwargs["filename"], ASSET)
            self.test.assertEqual(body, SETUP)
            self.release["assets"].append(dict(name=ASSET, size=len(body), browser_download_url=ATTACHMENT))
            return b"{}"
        for name in ("test", "stable"):
            file = f"updates/{name}.json"
            if path == f"/contents/{file}?ref={name}-updates" and name in self.files:
                return json.dumps(dict(path=file, sha="blob", encoding="base64", content=self.files[name]))
            if path == "/contents/" + file:
                self.test.assertEqual(body["branch"], name + "-updates")
                if name in self.files:
                    self.test.assertEqual((method, body["sha"]), ("PUT", "blob"))
                else:
                    self.test.assertEqual(method, "POST")
                self.files[name] = body["content"]
                return b"{}"
        raise HTTPError(url, 404, "missing", {}, None)


class UpdateTests(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.kit = Path(tmp.name) / PKI_ASSET
        self.kit.write_bytes(PKI)
        for override in (patch.dict(os.environ, GITEA_PKI_ZIP=str(self.kit)),
                         patch("tools.gitea_updates.PKI_SHA256", hashlib.sha256(PKI).hexdigest())):
            override.start()
            self.addCleanup(override.stop)
        self.http = FakeGitea(self)
        self.target = Gitea(SERVER, REPO, "fake", self.http)

    def promote(self):
        self.target.promote(BUILD["version"], BUILD["sha256"])

    def test_sync_retry_and_promote_same_bytes(self):
        self.target.sync(BUILD, SETUP)
        self.target.sync(BUILD, SETUP)
        self.assertEqual(set(self.http.files), {"test"})
        self.assertEqual(len(self.http.writes), 4)
        self.assertEqual([a["name"] for a in self.http.release["assets"]], [ASSET, PKI_ASSET])
        self.assertTrue(self.http.release["prerelease"])
        self.promote()
        self.promote()
        self.assertEqual(self.http.files["stable"], self.http.files["test"])
        self.assertEqual(len(self.http.writes), 6)
        self.assertFalse(self.http.release["prerelease"])

    def test_automatically_reuse_verified_kit_without_local_files(self):
        self.target.sync(BUILD, SETUP)
        self.promote()
        del os.environ["GITEA_PKI_ZIP"]
        self.kit.unlink()
        self.http.previous["/releases/tags/v2.5.1"] = self.http.release
        following = dict(BUILD, version="2.6.0")
        self.target.sync(following, SETUP)
        self.assertEqual(self.target.read_pki(self.http.release), PKI)
        self.target.promote(following["version"], following["sha256"])
        self.assertEqual(self.http.files["stable"], self.http.files["test"])

    def test_no_source_or_wrong_local_kit_blocks_test(self):
        with patch.dict(os.environ, GITEA_PKI_ZIP=""), self.assertRaisesRegex(ValueError, "GITEA_PKI_ZIP"):
            self.target.sync(BUILD, SETUP)
        self.kit.write_bytes(b"unexpected zip")
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            self.target.sync(BUILD, SETUP)
        self.assertFalse(self.http.files)
        self.assertEqual(len(self.http.release["assets"]), 1)

    def test_recover_from_stable_when_test_has_no_kit(self):
        self.target.sync(BUILD, SETUP)
        self.promote()
        del os.environ["GITEA_PKI_ZIP"]
        self.http.previous["/releases/tags/v2.5.1"] = self.http.release
        self.http.previous["/releases/tags/v2.5.2"] = dict(self.http.release, tag_name="v2.5.2", assets=[])
        self.http.files["test"] = base64.b64encode(json.dumps(dict(BUILD, version="2.5.2")).encode()).decode()
        self.target.sync(dict(BUILD, version="2.5.3"), SETUP)
        self.assertEqual(self.target.read_pki(self.http.release), PKI)

    def test_multipart_names_match_uploads(self):
        with patch("tools.gitea_updates.build_opener") as opener:
            http = Http()
            opener.return_value.open.return_value.__enter__.return_value.read.return_value = b"{}"
            for name, data in ((PKI_ASSET, PKI), (ASSET, SETUP)):
                http.request(SERVER, method="POST", body=data, filename=name)
                request = opener.return_value.open.call_args.args[0]
                self.assertIn(f'filename="{name}"'.encode(), request.data)
                self.assertIn(b"\r\n\r\n" + data + b"\r\n", request.data)

    def test_bad_pki_readback_or_missing_kit_blocks_promotion(self):
        self.http.pki = b"x" * len(PKI)
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            self.target.sync(BUILD, SETUP)
        self.assertFalse(self.http.files)
        self.http.pki = PKI
        self.target.sync(BUILD, SETUP)
        self.http.pki = b"x" * len(PKI)
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            self.promote()
        self.http.release["assets"].pop()
        with self.assertRaisesRegex(ValueError, "install-pki"):
            self.promote()
        self.assertNotIn("stable", self.http.files)
        self.assertTrue(self.http.release["prerelease"])

    def test_duplicate_or_untrusted_pki_blocks_channel_changes(self):
        self.target.sync(BUILD, SETUP)
        assets = self.http.release["assets"]
        assets.append(assets[-1])
        with self.assertRaisesRegex(ValueError, "install-pki"):
            self.promote()
        assets.pop()
        assets[-1]["browser_download_url"] = "https://evil.example/" + PKI_ASSET
        with self.assertRaisesRegex(ValueError, "Untrusted"):
            self.promote()
        self.assertNotIn("stable", self.http.files)

    def test_proxy_download_uses_verified_origin_and_uuid(self):
        self.target.sync(BUILD, SETUP)
        asset = self.http.release["assets"][0]
        asset.update(uuid=ATTACHMENT.rsplit("/", 1)[1], browser_download_url="http://internal:3000/attachments/ignored")
        self.target.release(BUILD)
        asset["uuid"] = "../unsafe"
        with self.assertRaises(ValueError):
            self.target.release(BUILD)

    def test_corrupt_upload_and_retry(self):
        self.http.download = b"broken"
        with self.assertRaises(ValueError):
            self.target.sync(BUILD, SETUP)
        self.assertFalse(self.http.files)
        self.http.download = SETUP
        self.target.sync(BUILD, SETUP)
        self.http.download = b"broken"
        with self.assertRaises(ValueError):
            self.promote()
        self.assertNotIn("stable", self.http.files)

    def test_pinned_approval(self):
        self.target.sync(BUILD, SETUP)
        for version, digest in [("2.5.2", BUILD["sha256"]), ("2.5.1", "0" * 64)]:
            with self.assertRaises(ValueError):
                self.target.promote(version, digest)
        self.assertNotIn("stable", self.http.files)

    def test_reject_unsafe_assets_before_request(self):
        self.target.sync(BUILD, SETUP)
        asset = self.http.release["assets"][0]
        for url in [ATTACHMENT.replace(":8443", ""), ATTACHMENT.replace("/git/", "/"),
                    ATTACHMENT + "?x", ATTACHMENT.replace("https:", "http:")]:
            asset["browser_download_url"] = url
            with self.assertRaisesRegex(ValueError, "Untrusted"):
                self.promote()
        self.assertNotIn("stable", self.http.files)

    def test_block_rollback_and_overwrite(self):
        self.target.sync(BUILD, SETUP)
        for version in ["2.5.2", "2.5.1", "2.10.0"]:
            self.http.files["stable"] = base64.b64encode(json.dumps(
                dict(BUILD, version=version, sha256="1" * 64)).encode()).decode()
            with self.assertRaises(ValueError):
                self.promote()
        self.http.files["stable"] = base64.b64encode(json.dumps(dict(BUILD, version="2.5.0")).encode()).decode()
        self.promote()
        self.assertEqual(self.http.writes[-2:], [("PUT", "/contents/updates/stable.json"), ("PATCH", "/releases/7")])

    def test_local_build(self):
        with TemporaryDirectory() as tmp:
            path = Path(tmp)
            (path / "SOURCE.txt").write_text("Source commit: " + BUILD["source"] +
                                            "\nBuild ID: 123\nVersion: 2.5.1.0\n", encoding="utf-8")
            (path / "SHA256SUMS.txt").write_text(f"SHA256 {BUILD['sha256']}  {ASSET}", encoding="ascii")
            (path / ASSET).write_bytes(SETUP)
            self.assertEqual(local_build(tmp, "2.5.1", BUILD["source"], 123), (BUILD, SETUP))
            for version, source, build in [("2.5.0", BUILD["source"], 123), ("2.5.1", "0" * 40, 123),
                                           ("2.5.1", BUILD["source"], 124)]:
                with self.assertRaises(ValueError):
                    local_build(tmp, version, source, build)
            (path / ASSET).write_bytes(b"broken")
            with self.assertRaises(ValueError):
                local_build(tmp, "2.5.1", BUILD["source"], 123)

    def test_invalid_config_and_manifest(self):
        for server in ["http://git.test", SERVER + "/..", "https://user@git.test", SERVER + "#test"]:
            with self.assertRaises(ValueError):
                Gitea(server, REPO, "fake", self.http)
        for changes in [dict(version="2.05.0"), dict(version="2.5"), dict(size=0),
                        dict(size=268435457), dict(source="bad"), dict(sha256="bad"), dict(build=False)]:
            with self.assertRaises(ValueError):
                validate(dict(BUILD, **changes))

    def test_auto_detect_and_publish_other_versions(self):
        settings = dict.fromkeys(gui.FIELDS, "")
        settings.update(Server=SERVER, Repository=REPO)
        with TemporaryDirectory() as tmp, patch.object(gui, "Http", return_value=self.http):
            path = Path(tmp) / "different-name.zip"
            with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as archive:
                archive.writestr("SOURCE.txt", ("\ufeffSource commit: " + "b" * 40 +
                                                "\r\nBuild ID: 4528\r\nVersion: 3.12.7.0\r\n").encode())
                archive.writestr("SHA256SUMS.txt", f"SHA256 {BUILD['sha256'].upper()}  {ASSET}")
                archive.writestr(ASSET, SETUP)
            package = gui.inspect_artifact(path)
            self.assertEqual(package[0], dict(BUILD, version="3.12.7", build=4528, source="b" * 40))
            self.assertEqual(package[2], hashlib.sha256(path.read_bytes()).hexdigest())
            self.assertFalse(self.http.writes)
            with self.assertRaises(ValueError):
                local_build(path, "2.5.1", "b" * 40, 4528)
            gui.publish(settings, "fake", package, False)
            self.assertEqual(set(self.http.files), {"test"})
            self.assertEqual(self.http.release["tag_name"], "v3.12.7")
            gui.publish(settings, "fake", package, True)
            self.assertEqual(self.http.files["stable"], self.http.files["test"])

    def test_reject_bad_archive_and_unsafe_members(self):
        with TemporaryDirectory() as tmp:
            path = Path(tmp) / "test.zip"
            for problem in ("commit", "checksum", "extra", "missing"):
                with zipfile.ZipFile(path, "w") as archive:
                    commit = "x" if problem == "commit" else BUILD["source"]
                    archive.writestr("SOURCE.txt", f"Source commit: {commit}\nBuild ID: 123\nVersion: 2.5.1.0")
                    archive.writestr("SHA256SUMS.txt", f"SHA256 {BUILD['sha256']}  {ASSET}")
                    if problem == "extra":
                        archive.writestr("../outside", "bad")
                    if problem != "missing":
                        archive.writestr(ASSET, SETUP if problem != "checksum" else b"different")
                with self.assertRaises(ValueError):
                    gui.inspect_artifact(path)
            self.assertFalse(self.http.writes)

    def test_isolated_publisher_settings(self):
        with TemporaryDirectory() as tmp:
            home = Path(tmp)
            (home / "updates").mkdir()
            source = home / "updates" / "source.json"
            original = json.dumps(dict(Server=SERVER, Repository=REPO, ProtectedToken="reader"))
            source.write_text(original)
            settings = gui.load_settings(home)
            self.assertEqual(set(settings), set(gui.FIELDS))
            self.assertEqual(settings["Server"], SERVER)
            settings.update(Repository="new/project", token="transient")
            gui.save_settings(home, settings)
            self.assertEqual(gui.load_settings(home)["Repository"], "new/project")
            self.assertNotIn("transient", (home / "publisher.json").read_text())
            self.assertEqual(source.read_text(), original)
            for bad in (dict(Server="http://untrusted"), dict(CaFile="missing"), dict(Fingerprint="bad")):
                with self.assertRaises(ValueError):
                    gui.validate_settings(dict(settings, **bad))


if __name__ == "__main__":
    unittest.main()
