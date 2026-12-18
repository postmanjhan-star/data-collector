# Data Collector 內網更新

產線程式只讀取 IT 設定的 Gitea 來源。第一次安裝或舊版升級後若尚未設定來源，更新會暫停。GitHub Actions 僅負責建置與測試。驗收人員手動取回安裝包，再由內網工作站匯入 Gitea。

## 發布端準備

1. 建立已初始化、啟用 Releases 的專用 Gitea 倉庫，例如 `smt/data-collector`。從初始提交建立 `test-updates`、`stable-updates` 兩個分支。工具第一次執行會建立清單檔。請勿預先放入空白清單。
2. 測試發布者需能建立標籤、Release 與附件並寫入 `test-updates`。保護 `stable-updates`，只允許核准者推送及合併，禁止強制推送。產線使用專用唯讀帳號和 `read:repository` 權杖。發布權杖只供內網維護人員使用。
3. 讓 Gitea 的 `ROOT_URL` 與 Caddy 對外 HTTPS 入口一致，包含連接埠、子路徑和結尾斜線。設定上傳大小、附件類型與代理逾時，允許安裝檔及 multipart 額外空間。Collector 上限是 256 MiB。同步工具和桌面程式優先使用 Release API 的附件 UUID，從設定的 HTTPS 入口下載 `/attachments/{uuid}`。代理也需允許此路徑。若附件沒有 UUID 才檢查 `browser_download_url`，只接受同一 HTTPS 入口的核准路徑。Gitea 必須能從同一入口提供附件，外部物件儲存的跨站重新導向會被拒絕。
4. 匯入工作站需有 Python 3.10 以上，無第三方套件。透過受控環境設定 `GITEA_URL`（HTTPS 入口）、`GITEA_REPO`（`owner/repo`）及發布者的 `GITEA_TOKEN`。若使用內部 CA，另設 `GITEA_CA` 指向核准的 PEM 檔。內網資料與權杖均不需提供給外部建置服務。

## 正式站憑證附件

從 v2.16.0 起，Gitea 版本頁另附 `SODA-P3-install-pki.zip`。首次設定 SODA 正式站時，解壓縮整包，使用執行 Collector 的 Windows 帳號雙擊 `install-pki.cmd`。確認兩張 CA 都顯示 `[PASS]`。腳本驗證後將公開憑證放到 `%LOCALAPPDATA%\HF811Collector\pki`。Collector 自動更新只下載 EXE，不會執行這份腳本或變更 SODA 環境。

圖形介面與命令列共用以下流程，GitHub Actions 安裝包格式不變。

- 同步測試版時，若目標 Release 尚無 ZIP，工具會依序從目前測試、穩定通道指向的其他版本尋找附件。取得後比對 `tools/gitea_updates.py` 的 `PKI_SHA256`，再附到新版本並回下載驗證。重試時會核對已存在的附件，不重複上傳或覆寫。
- 升正式版時再次下載核對同一份 ZIP。缺件、重名、來源不可信或雜湊不符都會停止更新通道。若上傳中斷，先檢查 Gitea 版本頁，再以原始建置重新同步測試版。
- 新倉庫或原附件遺失時，可以將發布工作站的 `GITEA_PKI_ZIP` 設為核准 ZIP 的完整路徑，再啟動發布工具。使用原始 ZIP，重新壓縮會改變摘要。憑證或腳本換版時，先核對兩張公開 CA、安裝腳本與檔案清單，審核更新 `PKI_SHA256`，以該環境變數提供新 ZIP，發布新版本後移除變數。不要從個人憑證目錄打包，禁止夾帶私鑰、權杖或站點設定。

## Windows 圖形介面（建議）

1. 在發布電腦雙擊專案根目錄的 **發布更新.cmd**。需要含 Tk 的 Python 3.10 以上版本。可直接將 GitHub Actions 的安裝包 ZIP 拖到這個檔案上。
2. 首次開啟時，工具會帶入本機 Collector 的 Gitea 位置、專案與 CA 資訊。按「連線設定」可以更改，GitHub 與 Gitea 專案各自填寫 `owner/repo`。設定保存在目前使用者的 `%LOCALAPPDATA%\HF811Collector\publisher.json`，與站點的更新設定分開。權杖不會儲存。
3. 按「開啟 Actions」，下載已通過 CI 的 `HF811Collector-win-x64-Setup` ZIP。按「選擇 ZIP」或選已解壓的資料夾。工具自動讀取版本、提交碼、建置編號並校驗安裝檔。選檔不會發布。
4. 按「開啟這次 CI」，核對建置結果、來源提交及 Actions 提供的 ZIP SHA-256，再勾選確認。檔案本身無法證明 CI 成功。安裝檔 SHA-256 用於驗收，與 ZIP 摘要不同。
5. 按「發布測試版」，核對目的地與版號，確認後在本機輸入 Gitea 發布權杖。「申請發布權杖」可開啟該站的應用程式設定。私有專案需要有專案寫入權限的帳號，發布權杖需允許寫入該倉庫。
6. 現場驗收通過後，核准者選回同一份建置，確認安裝檔摘要符合驗收紀錄，按「驗收後升正式版」。工具會重新比對線上測試通道的版號與安裝檔摘要，再核對附件並更新穩定通道。

## 命令列同步與核准

只做離線核對可執行 `python tools/gitea_updates.py verify --folder HF811Collector-win-x64-Setup.zip`。下方範例使用解壓資料夾，版號僅為範例。

1. 在 Actions 確認 Windows 安裝測試和接收端驗證皆成功，核對來源提交與建置編號。下載同一筆建置的 `HF811Collector-win-x64-Setup` Artifact，核對 Actions 提供的壓縮檔摘要並解壓至單獨目錄。
2. 以下命令中的 `COMMIT`、`RUN_ID` 分別換成核准的完整 40 字元提交碼與數字建置編號。工具比對 SOURCE.txt、檔名、版本、大小及 SHA-256。這些檔案並非獨立簽章，需由發布者核對下載來源及測試結果。

```sh
python tools/gitea_updates.py verify --folder package --version 2.5.1 --source COMMIT --build RUN_ID
python tools/gitea_updates.py sync --folder package --version 2.5.1 --source COMMIT --build RUN_ID
```

3. `sync` 手動建立或沿用預發布版本，回下載並校驗後才寫入 `test-updates` 分支的 `updates/test.json`。請勿用最新 Release 代替通道清單。
4. 確認測試站收碼、離線佇列與 SODA 回執後，由核准者另行執行下列命令。以驗收時記錄的完整 SHA-256 取代 `DIGEST`。

```sh
python tools/gitea_updates.py promote --version 2.5.1 --sha256 DIGEST
```

`promote` 讀取測試清單，核對指定版本及雜湊，重新下載並驗證同一附件，寫入 `stable-updates` 分支的 `updates/stable.json`。核准工作還需具備編輯 Release 的權限，工具會在穩定清單回讀成功後取消網頁上的預發布標記。若只在最後一步失敗，穩定版已生效，可用相同參數重試。兩種工作都會回讀清單，遇到相同內容可重跑，拒絕降版和同版本換檔。若附件上傳後驗證失敗，通道保持原值。若寫入後回讀失敗，先查分支實際內容，再以相同輸入重跑。若安裝檔本身有問題，發布較高版號修復。沒有自動回滾。

## 產線端

1. 首次切換須先手動安裝支援 Gitea 的版本。請沿用通過 Windows 及接收端驗證的原始安裝檔。
2. 無外網的產線由 IT 傳入核對過的安裝檔。先將更新偏好設為手動，停止收集與同步，備份資料和設定，從系統匣結束。使用原帳號、安裝範圍與路徑升級。
3. 在「軟體更新 → 設定來源」選「公司內網 Gitea」，填入 HTTPS 入口及 `owner/repo`。測試站選測試版，其他站選穩定版。兩個通道均使用三段數字版本，與 SODA 測試／正式環境互相獨立。切回穩定版不會降版。
4. 私有倉庫填入唯讀個人存取權杖。API 使用 token 驗證，附件使用 HTTP Basic 權杖驗證。確認 Gitea 和反向代理允許此方式。預設沿用 Windows 憑證信任，或另填單張根憑證 PEM 完整路徑及 IT 核准的 SHA-256 指紋。與 SODA 設定分開。
5. 「測試連線」會讀清單、Release 與安裝檔開頭，尚未核准的穩定通道會回報 404。儲存後重新檢查。完整下載及啟動安裝前都會驗證大小和 SHA-256。更新來源保存在 `%LOCALAPPDATA%\HF811Collector\updates\source.json`，權杖透過目前使用者的 Windows DPAPI 加密，綁定伺服器、倉庫與 CA。更換來源需重新輸入，請勿將含權杖的設定複製到其他電腦。
6. 2.12.0 起，穩定版未指定偏好時預設「啟動前提示更新」。已指定手動或其他偏好的站點請在「設定 → 進階與工具 → 軟體更新」選用這個選項。啟動收集或開啟 MES 前先查版本，逾時或離線繼續使用現版。按「否」延至下次啟動，按「是」重新核對發布資訊、下載並驗證後安裝重開。生產中不會跳出提示或自行重開。主畫面按 X 只隱藏，從系統匣結束後再開才會重新提示。
7. 一般權限、目前使用者、預設路徑的安裝支援原地更新。所有使用者、自訂路徑或管理員執行時只提供通知，需由 IT 安裝。舊版需先升到支援此功能的版本。穩定版只讀 stable-updates 的清單，測試版發布不會觸發穩定站的提示。
8. 首次上線請在隔離站驗證私有附件權限、錯誤 CA、斷網重試、較新版下載、系統匣結束與重啟、原設定和待傳資料保留。失敗時檢查 `updates\install.log`。信任邊界包含本機登入者、發布分支寫入者及 HTTPS。SHA-256 不提供獨立的發布者簽章。

## 測試及參考

```sh
python -B -m unittest discover -s tests -p test_gitea_updates.py -v
```

Windows 桌面 `--selftest` 包含更新來源、DPAPI、模擬 API、重新導向和下載校驗測試。正式環境仍須核對實際 Gitea 版本與代理設定。

[Gitea API 認證](https://docs.gitea.com/development/api-usage/) · [Release 附件 API](https://docs.gitea.com/api/operations/repo-create-release-attachment/) · [按標籤查詢 Release](https://docs.gitea.com/api/operations/repo-get-release-by-tag/)
