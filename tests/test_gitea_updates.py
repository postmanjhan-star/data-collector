import base64
import hashlib
import json
import unittest
from urllib.error import HTTPError
from pathlib import Path
from tempfile import TemporaryDirectory

from tools.gitea_updates import ASSET, Gitea, local_build, validate

SERVER = "https://git.example.test:8443/git"
REPO = "smt/collector"
ATTACHMENT = SERVER + "/attachments/11111111-1111-1111-1111-111111111111"
SETUP = b"MZtest"
BUILD = dict(schema=1, version="2.5.1", source="a" * 40, size=len(SETUP),
             sha256=hashlib.sha256(SETUP).hexdigest(), build=123)


class FakeGitea:
    def __init__(self, test):
        self.test = test
        self.files = {}
        self.release = None
        self.download = SETUP
        self.writes = []

    def request(self, url, method="GET", body=None, auth=None, **kwargs):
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
        if path == "/releases/tags/v2.5.1" and self.release:
            return json.dumps(self.release)
        if path == f"/releases/7/assets?name={ASSET}":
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
        self.http = FakeGitea(self)
        self.target = Gitea(SERVER, REPO, "fake", self.http)

    def promote(self):
        self.target.promote(BUILD["version"], BUILD["sha256"])

    def test_sync_retry_and_promote_same_bytes(self):
        self.target.sync(BUILD, SETUP)
        self.target.sync(BUILD, SETUP)
        self.assertEqual(set(self.http.files), {"test"})
        self.assertEqual(len(self.http.writes), 3)
        self.assertTrue(self.http.release["prerelease"])
        self.promote()
        self.promote()
        self.assertEqual(self.http.files["stable"], self.http.files["test"])
        self.assertEqual(len(self.http.writes), 5)
        self.assertFalse(self.http.release["prerelease"])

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


if __name__ == "__main__":
    unittest.main()
