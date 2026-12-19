"""Interactive Windows publisher. All file checks are local until the user confirms."""
import configparser
import hashlib
import json
import os
import re
import ssl
import sys
import tkinter as tk
import webbrowser
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from tkinter import filedialog, messagebox, simpledialog, ttk
from urllib.error import HTTPError

HERE = Path(__file__).resolve().parent
if __name__ == "__main__":
    # The Windows launcher uses isolated mode. Only import from the tool directory.
    sys.path.insert(0, str(HERE))
    from gitea_updates import Gitea, Http, local_build, read_archive, require
else:
    from .gitea_updates import Gitea, Http, local_build, read_archive, require


FIELDS = {"Server": "Gitea HTTPS 網址", "Repository": "Gitea 專案", "CaFile": "內部 CA 憑證",
          "Fingerprint": "CA SHA-256", "GitHub": "GitHub 專案"}


def load_settings(home, defaults=HERE / "publisher.defaults.json"):
    settings = dict.fromkeys(FIELDS, "")
    origin = configparser.RawConfigParser(strict=False)
    try:
        origin.read(HERE.parent / ".git" / "config", encoding="utf-8")
        url = origin.get('remote "origin"', 'url', fallback="")
        match = re.fullmatch(r"(?:https://github\.com/|git@github\.com:)([\w.-]+/[\w.-]+)", url)
        if match:
            settings["GitHub"] = match[1].removesuffix(".git")
    except (configparser.Error, UnicodeError):
        pass  # The user can enter the GitHub project in Connection settings.
    # Never copy the desktop client's protected reader credential into publisher settings.
    saved = home / "publisher.json"
    for path in (defaults, saved if saved.exists() else home / "updates" / "source.json"):
        if path.exists():
            data = json.loads(path.read_text(encoding="utf-8-sig"))
            for key in FIELDS:
                if key in data:
                    settings[key] = (data[key] or "").strip()
    settings["CaFile"] = os.path.expandvars(settings["CaFile"])
    return settings


def validate_settings(settings):
    server = Gitea.validate_target(settings["Server"], settings["Repository"])
    if settings["GitHub"]:
        Gitea.validate_target("https://github.com", settings["GitHub"])
    path, fingerprint = settings["CaFile"], settings["Fingerprint"]
    if not path and not fingerprint:
        return server, None
    require(path and fingerprint, "使用內部 CA 時，請同時填入憑證路徑與 IT 核准的指紋。")
    pem = Path(path).read_text(encoding="ascii").strip()
    require(re.fullmatch(r"-----BEGIN CERTIFICATE-----\s+[A-Za-z0-9+/=\s]+-----END CERTIFICATE-----", pem),
            "請指定單張 PEM 格式的內部根憑證。")
    der = ssl.PEM_cert_to_DER_cert(pem)
    require(hashlib.sha256(der).hexdigest() == fingerprint.replace(":", "").lower(),
            "CA 指紋不符，請先找 IT 核對憑證。")
    return server, der


def save_settings(home, settings):
    validate_settings(settings)
    home.mkdir(parents=True, exist_ok=True)
    (home / "publisher.json").write_text(json.dumps({k: settings[k] for k in FIELDS},
                                                   ensure_ascii=False, indent=2), encoding="utf-8")


def inspect_artifact(path):
    if path.is_dir():
        manifest, data = local_build(path)
        return manifest, data, ""
    sha = hashlib.sha256()
    with path.open("rb") as stream:
        manifest, data = read_archive(stream)
        stream.seek(0)
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            sha.update(chunk)
    return manifest, data, sha.hexdigest()


def publish(settings, token, package, stable):
    server, ca = validate_settings(settings)
    client = Gitea(server, settings["Repository"], token, Http(pinned_ca=ca))
    manifest, data, _ = package
    if stable:
        client.promote(manifest["version"], manifest["sha256"])
    else:
        client.sync(manifest, data)


def explain(error):
    if isinstance(error, HTTPError):
        return {401: "權杖無效或已撤銷。", 403: "請確認帳號及權杖有該通道的寫入權限。",
                404: "找不到專案或分支，請確認網址及私有專案權限。"}.get(error.code, f"Gitea HTTP {error.code}")
    return {
        "Invalid Gitea URL": "請填寫有效的 Gitea HTTPS 網址。",
        "Invalid Gitea repository": "專案請填寫「擁有者/專案名稱」。",
        "Set GITEA_TOKEN": "請檢查權杖格式。",
        "Installer size or SHA-256 mismatch": "安裝檔與 SHA-256 不符，請重新下載原始安裝包。",
        "Test channel does not match the accepted version and SHA-256": "所選安裝包與線上測試版不符，已停止升版。",
        "Refusing downgrade or replacement of an existing version": "禁止降版或以相同版號更換檔案。",
    }.get(str(error), str(error))


class Publisher:
    def __init__(self, root, home):
        self.root, self.home = root, home
        self.worker = ThreadPoolExecutor(max_workers=1)
        self.package = None
        self.busy = False
        self.approved = tk.BooleanVar()
        try:
            self.settings = load_settings(home)
        except (ValueError, OSError, AttributeError) as error:
            self.settings = dict.fromkeys(FIELDS, "")
            messagebox.showerror("無法載入發布設定", f"{explain(error)}\n請重新設定連線。", parent=root)
        root.title("Data Collector  ·  發布更新")
        root.protocol("WM_DELETE_WINDOW", self.close)
        root.option_add("*Font", "{Microsoft JhengHei UI} 10")
        style = ttk.Style()
        style.configure(".", font=("Microsoft JhengHei UI", 10))
        style.configure("Heading.TLabel", font=("Microsoft JhengHei UI", 13, "bold"))
        style.configure("TButton", padding=(10, 5))
        frame = ttk.Frame(root, padding=(22, 16))
        frame.pack(fill="both", expand=True)
        frame.columnconfigure(1, weight=1)
        self.buttons = []

        def button(row, col, label, command, sticky="e"):
            b = ttk.Button(frame, text=label, command=command)
            b.grid(row=row, column=col, sticky=sticky, pady=4, padx=(0, 6))
            self.buttons.append(b)
            return b

        ttk.Label(frame, text="1   選擇 GitHub Actions 安裝包", style="Heading.TLabel").grid(
            row=0, column=0, columnspan=2, sticky="w")
        button(0, 2, "開啟 Actions", lambda: self.actions(False))
        button(1, 0, "選擇 ZIP…", self.choose_zip, "w")
        button(1, 1, "選擇解壓資料夾…", self.choose_folder, "w")
        self.info = {}
        for row, title in enumerate(("檔案", "版本 / 建置", "提交碼", "ZIP SHA-256", "安裝檔 SHA-256"), 2):
            ttk.Label(frame, text=title).grid(row=row, column=0, sticky="w", pady=4, padx=(0, 14))
            value = self.info[title] = tk.StringVar()
            ttk.Entry(frame, textvariable=value, state="readonly", font=("Consolas", 10), width=67).grid(
                row=row, column=1, columnspan=2, sticky="ew")
        self.info["檔案"].set("HF811Collector-win-x64-Setup.zip")
        self.review = ttk.Checkbutton(frame, variable=self.approved, command=self.refresh,
                                     text="已核對建置來源、摘要，並確認 GitHub CI 全部通過")
        self.review.grid(row=7, column=0, columnspan=2, sticky="w", pady=10)
        self.run_button = button(7, 2, "開啟這次 CI", self.actions)
        ttk.Separator(frame).grid(row=8, column=0, columnspan=3, sticky="ew", pady=10)
        ttk.Label(frame, text="2   發布到 Gitea", style="Heading.TLabel").grid(
            row=9, column=0, columnspan=2, sticky="w")
        button(9, 2, "連線設定…", self.configure)
        self.target = ttk.Label(frame, wraplength=620)
        self.target.grid(row=10, column=0, columnspan=3, sticky="w", pady=(0, 8))
        self.test = button(11, 0, "發布測試版…", lambda: self.confirm(False), "w")
        self.stable = button(11, 1, "驗收後升正式版…", lambda: self.confirm(True), "w")
        button(11, 2, "申請發布權杖", self.applications)
        self.status = ttk.Label(frame, foreground="#006b67", text="選擇檔案只會在本機核對，不會發布。")
        self.status.grid(row=12, column=0, columnspan=3, sticky="w", pady=(12, 0))
        self.refresh()

    def refresh(self):
        for b in self.buttons:
            b.configure(state="disabled" if self.busy else "normal")
        ready = bool(self.package) and not self.busy
        for widget in (self.review, self.run_button):
            widget.configure(state="normal" if ready else "disabled")
        for b in (self.test, self.stable):
            b.configure(state="normal" if ready and self.approved.get() else "disabled")
        server = self.settings["Server"].rstrip("/")
        self.target.configure(text=server + "/" + self.settings["Repository"] if server else "請先設定 Gitea 位置。")

    def close(self):
        if not self.busy:
            self.worker.shutdown(wait=False)
            self.root.destroy()

    def run(self, message, task, done, publishing=False):
        self.busy = True
        self.refresh()
        self.status.configure(text=message)
        future = self.worker.submit(task)

        def poll():
            if not future.done():
                self.root.after(100, poll)
                return
            self.busy = False
            try:
                done(future.result())
            except Exception as error:
                hint = "請先核對 Gitea 清單與 Release 狀態再重試。" if publishing else "檔案核對失敗，請重新選擇。"
                self.status.configure(text=hint)
                messagebox.showerror("作業未完成", explain(error) + "\n" + hint, parent=self.root)
            self.refresh()

        poll()

    def choose_zip(self):
        self.select(filedialog.askopenfilename(filetypes=[("GitHub Actions ZIP", "*.zip")]))

    def choose_folder(self):
        self.select(filedialog.askdirectory(mustexist=True))

    def select(self, path):
        if not path:
            return
        self.package = None
        self.approved.set(False)
        for field in self.info.values():
            field.set("")
        self.info["檔案"].set(str(path))

        def show(package):
            self.package = package
            m, _, digest = package
            self.info["版本 / 建置"].set(f"v{m['version']}    GitHub Actions #{m['build']}")
            self.info["提交碼"].set(m["source"])
            self.info["安裝檔 SHA-256"].set(m["sha256"])
            self.info["ZIP SHA-256"].set(digest or "已選擇解壓資料夾，請另外核對原始 ZIP")
            self.status.configure(text="安裝檔校驗通過。請開啟這次 CI，核對後勾選確認。")

        self.run("正在核對安裝包與 SHA-256…", lambda: inspect_artifact(Path(path)), show)

    def actions(self, current=True):
        repo = self.settings["GitHub"]
        if not repo:
            return self.configure()
        try:
            Gitea.validate_target("https://github.com", repo)
        except ValueError as error:
            return messagebox.showerror("GitHub", explain(error))
        run = f"/runs/{self.package[0]['build']}" if current and self.package else ""
        webbrowser.open(f"https://github.com/{repo}/actions{run}")

    def applications(self):
        try:
            url = Gitea.validate_target(self.settings["Server"], self.settings["Repository"])
        except ValueError:
            return self.configure()
        webbrowser.open(url + "/user/settings/applications")

    def configure(self):
        dialog = tk.Toplevel(self.root)
        dialog.title("發布連線設定")
        dialog.transient(self.root)
        dialog.grab_set()
        frame = ttk.Frame(dialog, padding=16)
        frame.pack(fill="both", expand=True)
        frame.columnconfigure(1, weight=1)
        fields = {}
        for i, (key, title) in enumerate(FIELDS.items()):
            ttk.Label(frame, text=title).grid(row=i, column=0, sticky="w", padx=(0, 12), pady=6)
            fields[key] = tk.StringVar(value=self.settings[key])
            ttk.Entry(frame, width=60, textvariable=fields[key]).grid(row=i, column=1, sticky="ew")

        def browse():
            path = filedialog.askopenfilename(parent=dialog)
            if path:
                fields["CaFile"].set(path)

        def save():
            settings = {k: v.get().strip() for k, v in fields.items()}
            try:
                save_settings(self.home, settings)
            except (ValueError, OSError) as error:
                return messagebox.showerror("設定未儲存", explain(error), parent=dialog)
            self.settings = settings
            self.approved.set(False)
            self.refresh()
            dialog.destroy()

        ttk.Button(frame, text="選取…", command=browse).grid(row=2, column=2)
        ttk.Label(frame, text="專案請填 owner/repo。使用系統信任的憑證時，CA 與指紋都留空。\n"
                  "只儲存發布工具的連線設定，不會修改產線更新來源或保存權杖。").grid(
                      row=5, column=0, columnspan=3, sticky="w", pady=12)
        ttk.Button(frame, text="儲存", command=save).grid(row=6, column=2)

    def confirm(self, stable):
        if self.busy or not self.package or not self.approved.get():
            return
        try:
            server, _ = validate_settings(self.settings)
        except (ValueError, OSError) as error:
            messagebox.showerror("請先確認連線設定", explain(error))
            return self.configure()
        m = self.package[0]
        name = "正式版" if stable else "測試版"
        label = f"{name} v{m['version']}"
        destination = f"{server}/{self.settings['Repository']}"
        warning = ("會再次驗證 install-pki ZIP 並更新穩定通道。已完成現場驗收，確定升正式版嗎？" if stable
                   else "會自動附上並驗證 install-pki ZIP，只更新測試通道。確定發布嗎？")
        if not messagebox.askyesno(label, f"{destination}\n{label}  ·  CI #{m['build']}\n"
                                  f"SHA-256\n{m['sha256']}\n\n{warning}", default="no",
                                  icon="warning" if stable else "question", parent=self.root):
            return
        token = simpledialog.askstring(label, f"{destination}\n輸入 Gitea 發布權杖（只使用一次，不會儲存）",
                                       show="*", parent=self.root)
        if not token or not token.strip():
            return
        self.approved.set(False)

        def complete(_):
            self.status.configure(text=f"{label} 已發布，已核對安裝檔、install-pki ZIP 與通道清單。")

        self.run(f"正在發布及回讀 {label}，請勿關閉視窗…",
                 lambda: publish(self.settings, token.strip(), self.package, stable), complete, publishing=True)


if __name__ == "__main__":
    import ctypes

    if sys.platform == "win32":
        ctypes.windll.user32.SetProcessDPIAware()
    window = tk.Tk()
    folder = Path(os.environ.get("LOCALAPPDATA", Path.home())) / "HF811Collector"
    app = Publisher(window, folder)
    if len(sys.argv) > 1 and sys.argv[1]:
        app.select(sys.argv[1])
    window.mainloop()
