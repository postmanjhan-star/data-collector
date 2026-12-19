"""Manually import a verified Actions artifact to Gitea test, then promote its exact bytes."""
import argparse
import base64
import hashlib
import json
import os
import re
import ssl
import sys
import uuid
import zipfile
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import urljoin, urlsplit
from urllib.request import HTTPRedirectHandler, HTTPSHandler, Request, build_opener

ASSET = "HF811Collector-win-x64-Setup.exe"
PKI_ASSET = "SODA-P3-install-pki.zip"
# Pin both scripts and public CAs. Only the digest belongs in the GitHub repo.
PKI_SHA256 = "6689567b3feebe4a04b6d5ea7f87f6d75b61e5b3af9545767e653f837bbdef04"
PKI_LIMIT = 1024 * 1024
MAX_SIZE = 268435456


def require(condition, message):
    if not condition:
        raise ValueError(message)


def version_key(version):
    require(re.fullmatch(r"(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){2}", version), "Invalid version")
    parts = tuple(map(int, version.split(".")))
    require(max(parts) <= 2147483647, "Invalid version")
    return parts


def validate(manifest):
    version_key(manifest["version"])
    require(type(manifest["schema"]) is int and manifest["schema"] == 1, "Unsupported schema")
    require(type(manifest["size"]) is int and 0 < manifest["size"] <= MAX_SIZE, "Invalid size")
    require(re.fullmatch("[0-9a-f]{64}", manifest["sha256"]), "Invalid SHA-256")
    require(re.fullmatch("[0-9a-f]{40}", manifest["source"]), "Invalid source commit")
    require(type(manifest["build"]) is int and manifest["build"] > 0, "Invalid build ID")
    return {key: manifest[key] for key in ("schema", "version", "sha256", "size", "source", "build")}


def verify(data, manifest):
    require(len(data) == manifest["size"] and hashlib.sha256(data).hexdigest() == manifest["sha256"],
            "Installer size or SHA-256 mismatch")


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


class Http:
    def __init__(self, ca=None, *, pinned_ca=None):
        context = ssl.create_default_context(cafile=ca, cadata=pinned_ca)
        self.opener = build_opener(NoRedirect(), HTTPSHandler(context=context))

    def request(self, url, *, method="GET", body=None, auth=None, limit=1024 * 1024, redirect=None, filename=ASSET):
        headers = {"User-Agent": "Collector-Release-Sync"}
        if auth:
            headers["Authorization"] = auth
        if isinstance(body, dict):
            headers["Content-Type"] = "application/json"
            body = json.dumps(body).encode()
        elif body is not None:
            require(filename in (ASSET, PKI_ASSET), "Invalid attachment name")
            boundary = uuid.uuid4().hex
            headers["Content-Type"] = "multipart/form-data; boundary=" + boundary
            body = (f'--{boundary}\r\nContent-Disposition: form-data; name="attachment"; filename="{filename}"\r\n'
                    'Content-Type: application/octet-stream\r\n\r\n').encode() + body + f"\r\n--{boundary}--\r\n".encode()

        for _ in range(4):
            try:
                with self.opener.open(Request(url, data=body, headers=headers, method=method), timeout=120) as response:
                    data = response.read(limit + 1)
                    require(len(data) <= limit, "Response exceeds size limit")
                    return data
            except HTTPError as error:
                error.close()
                if not redirect or error.code not in (301, 302, 303, 307, 308) or not error.headers.get("Location"):
                    raise
                url = urljoin(url, error.headers["Location"])
                require(redirect(url), "Untrusted download redirect")
        raise ValueError("Too many redirects")


def _read_build(open_file, version, source, build):
    def read(name, limit):
        with open_file(name) as stream:
            data = stream.read(limit + 1)
        require(0 < len(data) <= limit, f"{name} 檔案大小不符")
        return data

    lines = read("SOURCE.txt", 4096).decode("utf-8-sig").splitlines()
    metadata = re.fullmatch(r"Source commit: ([0-9a-f]{40})\nBuild ID: ([1-9][0-9]*)\nVersion: ([0-9.]+)\.0",
                            "\n".join(lines))
    require(metadata, "SOURCE.txt 格式不符，請選擇原始 Actions 安裝包")
    commit, run, release = metadata.groups()
    require((version is None or release == version) and (source is None or source == commit)
            and (build is None or build == int(run)), "Unexpected commit, CI build or version")
    checksum = read("SHA256SUMS.txt", 4096).decode("ascii").strip()
    match = re.fullmatch(r"SHA256 ([a-fA-F0-9]{64})  " + re.escape(ASSET), checksum)
    require(match, "Invalid installer checksum file")
    data = read(ASSET, MAX_SIZE)
    manifest = validate(dict(schema=1, version=release, source=commit, build=int(run),
                             sha256=match[1].lower(), size=len(data)))
    verify(data, manifest)
    return manifest, data


def read_archive(stream, version=None, source=None, build=None):
    require(os.fstat(stream.fileno()).st_size <= MAX_SIZE + 1024 * 1024, "ZIP 超過安裝包上限")
    try:
        with zipfile.ZipFile(stream) as archive:
            names = {ASSET, "SOURCE.txt", "SHA256SUMS.txt"}
            require(sorted(archive.namelist()) == sorted(names), "請選擇 Actions 的 Setup ZIP，需包含安裝檔與兩份核對檔")
            for item in archive.infolist():
                require(item.file_size <= (MAX_SIZE if item.filename == ASSET else 4096)
                        and not item.flag_bits & 1, "ZIP 內含過大或加密的檔案")
            return _read_build(archive.open, version, source, build)
    except zipfile.BadZipFile as error:
        raise ValueError("ZIP 已損壞，請重新下載 Actions 安裝包") from error


def local_build(folder, version=None, source=None, build=None):
    """Read an Actions ZIP in memory or an unpacked directory. Never extract or run files."""
    path = Path(folder)
    if path.is_dir():
        return _read_build(lambda name: (path / name).open("rb"), version, source, build)
    with path.open("rb") as stream:
        return read_archive(stream, version, source, build)


class Gitea:
    @staticmethod
    def validate_target(server, repo):
        server = server.rstrip("/")
        require(re.fullmatch(r"https://[a-zA-Z0-9.-]+(:[0-9]+)?(/[a-zA-Z0-9._~-]+)*", server)
                and not set(server.split("/")) & {".", ".."} and urlsplit(server).port != 0, "Invalid Gitea URL")
        require(re.fullmatch(r"[\w-][\w.-]*/[\w-][\w.-]*", repo, re.ASCII), "Invalid Gitea repository")
        return server

    def __init__(self, server, repo, token, http):
        server = self.validate_target(server, repo)
        require(token and re.fullmatch(r"[\w.~-]+", token, re.ASCII), "Set GITEA_TOKEN")
        self.server, self.repo, self.http = server, repo, http
        self.api = f"{server}/api/v1/repos/{repo}"
        self.auth = "token " + token
        self.web_auth = "Basic " + base64.b64encode((token + ":x-oauth-basic").encode()).decode()

    def api_json(self, path, method="GET", body=None, optional=False, *, filename=ASSET):
        try:
            return json.loads(self.http.request(self.api + path, method=method, body=body, auth=self.auth, filename=filename))
        except HTTPError as e:
            if optional and e.code == 404:
                return None
            raise

    def channel(self, name):
        path = f"updates/{name}.json"
        result = self.api_json(f"/contents/{path}?ref={name}-updates", optional=True)
        if result is None:
            return None, None
        require(result["encoding"] == "base64" and result["path"] == path, "Invalid channel file")
        raw = base64.b64decode(result["content"])
        require(len(raw) <= 8192, "Manifest too large")
        return validate(json.loads(raw)), result["sha"]

    def check_version(self, name, manifest):
        old, sha = self.channel(name)
        if old and old != manifest:
            require(version_key(manifest["version"]) > version_key(old["version"]),
                    "Refusing downgrade or replacement of an existing version")
        return old, sha

    def publish(self, name, manifest):
        # Refresh the file SHA after downloading, then use it for the conditional update.
        old, sha = self.check_version(name, manifest)
        if old == manifest:
            return
        payload = dict(branch=f"{name}-updates", message=f"Promote {manifest['version']} to {name}",
                       content=base64.b64encode(json.dumps(manifest, indent=2, sort_keys=True).encode()).decode())
        if old:
            payload["sha"] = sha
        self.api_json(f"/contents/updates/{name}.json", "PUT" if old else "POST", payload)
        require(self.channel(name)[0] == manifest, "Channel read-back mismatch")

    def release(self, manifest, upload=None):
        tag = "v" + manifest["version"]
        path = "/releases/tags/" + tag
        release = self.api_json(path, optional=True)
        if release is None:
            require(upload is not None, "Missing Gitea release")
            release = self.api_json("/releases", "POST", dict(
                tag_name=tag, target_commitish="test-updates", prerelease=True, name=f"SMT Data Collector {tag}",
                body=f"Source {manifest['source']}\n\nBuild {manifest['build']}\n\nSHA-256 {manifest['sha256']}"))
        require(release["tag_name"] == tag and release["draft"] is False, "Unexpected tag or draft release")
        assets = [a for a in (release["assets"] or []) if a["name"] == ASSET]
        if not assets and upload is not None:
            self.api_json(f"/releases/{int(release['id'])}/assets?name={ASSET}", "POST", upload)
            return self.release(manifest)
        require(len(assets) == 1 and assets[0]["size"] == manifest["size"], "Missing or conflicting attachment")

        verify(self.download(tag, assets[0], manifest["size"]), manifest)
        return release

    def download(self, tag, asset, limit):
        def allowed(url):
            return url == f"{self.server}/{self.repo}/releases/download/{tag}/{asset['name']}" or bool(re.fullmatch(
                re.escape(self.server + "/") + "(?:" + re.escape(self.repo) +
                r"/(?:releases/)?)?attachments/[a-fA-F0-9]{8}(?:-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}", url))

        # Gitea may build browser_download_url using an internal HTTP ROOT_URL.
        # Resolve only the API's UUID against our own trusted HTTPS entry point.
        asset_id = asset.get("uuid")
        if asset_id is not None:
            parsed = uuid.UUID(asset_id)
            require(parsed.int and str(parsed) == asset_id.lower(), "Invalid attachment UUID")
            url = f"{self.server}/attachments/{parsed}"
        else:
            url = asset["browser_download_url"]
        require(allowed(url), "Untrusted Gitea attachment URL, check ROOT_URL")
        return self.http.request(url, auth=self.web_auth, limit=limit, redirect=allowed)

    @staticmethod
    def verify_pki(data):
        require(len(data) <= PKI_LIMIT and hashlib.sha256(data).hexdigest() == PKI_SHA256,
                "install-pki ZIP 與核准的 SHA-256 不符，已停止發布。")
        return data

    def read_pki(self, release):
        matches = [a for a in release["assets"] or [] if a["name"] == PKI_ASSET]
        if not matches:
            return None
        require(len(matches) == 1 and 0 < matches[0]["size"] <= PKI_LIMIT,
                "install-pki 附件重複或大小異常。")
        data = self.download(release["tag_name"], matches[0], matches[0]["size"])
        require(len(data) == matches[0]["size"], "install-pki 附件長度不符。")
        return self.verify_pki(data)

    def pki_source(self, target_tag):
        # Bootstrap / rotation uses the exact approved archive, never a workstation PKI directory.
        path = os.getenv("GITEA_PKI_ZIP")
        if path:
            with Path(path).open("rb") as stream:
                return self.verify_pki(stream.read(PKI_LIMIT + 1))
        seen = {target_tag}
        for channel in ("test", "stable"):
            previous, _ = self.channel(channel)
            if not previous:
                continue
            tag = "v" + previous["version"]
            if tag in seen:
                continue
            seen.add(tag)
            release = self.api_json("/releases/tags/" + tag, optional=True)
            if release:
                require(release["tag_name"] == tag and release["draft"] is False, "Unexpected PKI source")
                data = self.read_pki(release)
                if data is not None:
                    return data
        raise ValueError("找不到 install-pki 附件，請將 GITEA_PKI_ZIP 指向核准的原始 ZIP 再發布。")

    def ensure_pki(self, release):
        if self.read_pki(release) is not None:
            return
        tag = release["tag_name"]
        data = self.pki_source(tag)
        self.api_json(f"/releases/{int(release['id'])}/assets?name={PKI_ASSET}", "POST", data,
                      filename=PKI_ASSET)
        refreshed = self.api_json("/releases/tags/" + tag)
        require(refreshed["id"] == release["id"] and refreshed["tag_name"] == tag and
                refreshed["draft"] is False and self.read_pki(refreshed) == data,
                "install-pki 上傳後回讀失敗。")

    def sync(self, manifest, data):
        verify(data, manifest)
        self.check_version("test", manifest)
        self.ensure_pki(self.release(manifest, data))
        self.publish("test", manifest)

    def promote(self, version, digest):
        candidate, _ = self.channel("test")
        require(candidate and candidate["version"] == version and candidate["sha256"] == digest.lower(),
                "Test channel does not match the accepted version and SHA-256")
        self.check_version("stable", candidate)
        release = self.release(candidate)
        require(self.read_pki(release) is not None, "測試版缺少 install-pki，請重新同步測試版。")
        self.publish("stable", candidate)
        if release.get("prerelease"):
            # Only change the web badge after the stable manifest has been read back.
            self.api_json(f"/releases/{int(release['id'])}", "PATCH", {"prerelease": False})
        return candidate


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["verify", "sync", "promote"])
    parser.add_argument("--version")
    parser.add_argument("--sha256")
    parser.add_argument("--folder")
    parser.add_argument("--source")
    parser.add_argument("--build", type=int)
    parser.add_argument("--server", default=os.getenv("GITEA_URL"))
    parser.add_argument("--repo", default=os.getenv("GITEA_REPO"))
    parser.add_argument("--ca", default=os.getenv("GITEA_CA"))
    args = parser.parse_args()
    if args.action != "verify":
        if not args.server or not args.repo:
            parser.error("Set GITEA_URL and GITEA_REPO")
        gitea = Gitea(args.server, args.repo, os.getenv("GITEA_TOKEN"), Http(args.ca))
    if args.action == "promote":
        if not args.version or not args.sha256:
            parser.error("Promotion requires --version and --sha256")
        manifest = gitea.promote(args.version, args.sha256)
    else:
        if not args.folder:
            parser.error("Supply --folder with the Actions ZIP or directory")
        if args.action == "sync" and not (args.version and args.source and args.build):
            parser.error("Supply --version, --source and --build from the approved run")
        manifest, data = local_build(args.folder, args.version, args.source, args.build)
        if args.sha256 is not None:
            require(manifest["sha256"] == args.sha256.lower(), "Installer SHA-256 differs from the approved package")
        if args.action == "sync":
            gitea.sync(manifest, data)
    print(args.action, json.dumps(manifest))


if __name__ == "__main__":
    try:
        main()
    except HTTPError as e:
        sys.exit(f"HTTP {e.code} from {urlsplit(e.url).hostname}, check permissions and release configuration")
    except (OSError, ValueError, KeyError, TypeError) as e:
        sys.exit(f"Update failed: {e}")
