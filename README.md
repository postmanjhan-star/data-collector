# SMT Data Collector — 使用手冊（2.6.0 候選版）

Windows 10 x64 產線工具：C# / .NET 10 GUI + 系統匣常駐，支援 TCP、COM 與 USB HID 掃描設備。2.6.0 候選版以**每筆條碼、設備來源及資料狀態**為主畫面，依使用者設定顯示正式或測試模式。資料先存本機 SQLite，可依設定經 HTTPS 或 MQTT 同步。**產線電腦不需要安裝 Python、PHP、.NET Runtime 或 Visual Studio。**

> 2.6.0 候選版文件撰寫時，Windows CI 尚待執行，尚未完成實體掃描器驗收；請核對對應分支／commit 的 CI 結果與安裝檔。掃描事件的成功上傳不等於 MES/PCB 過站成功。

> 新畫面、模式規則與驗收項目：[2.6.0 操作畫面說明](docs/DC_2_6_0_OPERATOR_UI.md)。既有更新功能保留，內網更新請見 [Gitea 部署、同步與通道核准指南](docs/GITEA_UPDATES.md)。

## 1. 五分鐘試玩：先用模擬器

1. 待 [GitHub Actions 安裝檔](https://github.com/postmanjhan-star/data-collector/actions/workflows/build-windows.yml) 中 `codex/barcode-first-ui` 分支對應的 Windows Build 成功後，下載 `HF811Collector-win-x64-Setup` Artifact，解壓縮並執行 `HF811Collector-win-x64-Setup.exe`；可用隨附 `SOURCE.txt` 核對來源 commit。
2. 選擇 **僅目前使用者**（通常不需管理員）或 **所有使用者**（需要 UAC 管理員權限），從開始選單開啟 **HF811 Collector**。首次啟動若出現快速設定精靈，可按 **取消**，再依下列流程試玩。
3. 開啟右上角 **設定 ▾ → 設備與模式**，在「使用模式」選 **測試模式**，按 **套用模式**。若收集或模擬器正在運作，請先停止兩者。
4. 按 **← 返回掃描清單**，再按測試工具列的 **準備離線測試**。確認後選擇單掃或上下雙掃；程式會建立獨立測試草稿、停用上傳，並**自動返回設備與模式頁**。
5. 在該頁按 **儲存設定**，再按 **← 返回掃描清單**。依序按 **模擬掃描 → 啟動收集**，即可查看實際模擬條碼，以及「已讀取／重複／讀取失敗」各筆結果；雙掃會顯示上掃、下掃與不同設備代號。
6. 點選一筆會暫停畫面更新，方便查看下方完整條碼、按 **複製條碼** 或雙擊開啟詳情。按 **回到最新** 恢復更新。這只暫停畫面，背景仍持續收集與儲存。

**測試模式可以連接測試伺服器。** 上述「準備離線測試」才會建立停用 HTTP／MQTT 的離線設定；已註冊的 SODA 測試模式仍可上傳至測試環境。主畫面清單與搜尋限定最近 200 筆，完整紀錄保存在各自的本機資料庫。

`127.0.0.1` 是目前筆電自己；本機模擬器未啟動時，`127.0.0.1:55256 Connection refused` 表示該 Port 沒有模擬服務。視窗右上角 **X** 只會隱藏至系統匣，背景繼續收碼；系統匣右鍵選 **結束程式** 才會退出。

## 2. 設定真實 HF811

1. 停止模擬器與 Collector，先確認 HF811 的網路線、IP、TCP Server/Client 模式、Port 和實際條碼結尾符。
2. 點 **搜尋掃描器** → 選自己的乙太網路介面 → 在有權限的內網網段尋找 Port 55256 開放的候選主機。**Port 開啟不代表一定是 HF811**；請與設備商 DataMax Plus 的結果核對。這個功能不會更改掃描器參數。
3. 設定 `Mode=connect`、`Host=HF811 真實 IP`、`Port=已核對的 Port`；選好 Framing 後按 **儲存設定**、**啟動收集**。
4. 掃描 3–5 個實際條碼，確認內容沒有截斷、黏包及重複誤判。拔線／復線測試重連。

若設備未輸出 LF、CRLF 或 CR，Collector 可能無法按筆分包。應優先在 Honeywell 設定工具上啟用明確尾碼；`idle` 模式僅可用於近似測試。

### 設備連線參數

| 欄位 | 預設 | 用途 |
|---|---|---|
| 連線模式 Mode | `connect` | Collector 主動連到 HF811 TCP Server；`listen` 則等待 HF811 TCP Client 連入，需另外考慮防火牆 |
| Scanner IP / Host | `127.0.0.1` | 本機模擬專用，接實機要換成實際 HF811 IP |
| TCP Port | `55256` | 雙方要設定成相同的 TCP Port |
| 設備代號 DeviceId | `SMT-LINE-01-HF811` | Collector 的自訂來源標籤，**不是硬體序號** |

## 3. 「資料格式與儲存」參數（你畫面上的七項）

**這些是 Collector 本身的設定，不是 Honeywell 設備內部設定。**

| GUI 欄位 | 預設值 | 作用／建議 |
|---|---|---|
| **資料分隔符 Framing** | `lf` | 每收到 LF（0A）視為一筆結束。還可選 `crlf`（0D 0A）、`cr`（0D）、`idle`（依空閒時間推測）。**以實際 HF811 輸出為準** |
| **重連間隔 ReconnectMs** | `1000 ms` | 連線失敗後約每秒重試一次；一般保留預設 |
| **去重時間 DedupWindowMs** | `2000 ms` | 同條碼在時間窗內重複掃描，標記 `is_duplicate`；仍會保存到 SQLite。這**不是** MES 過站防重 |
| **Idle Gap (IdleGapMs)** | `100 ms` | **僅 Framing=idle 時有效**；接收停止一段時間後推測分筆，不保證每筆一定正確 |
| **NOREAD 值 NoReadValue** | `NOREAD` | 當收到這個文字時標記 `is_no_read`；設備若未輸出資料，Collector 不能自行判斷讀碼失敗 |
| **本機 API Port ApiPort** | `8088` | 提供本機查詢，**不是公司伺服器的接收 Port** |
| **SQLite 路徑 DatabasePath** | 空白 | 留空使用預設資料庫 `%LOCALAPPDATA%\HF811Collector\data\scans.sqlite3`；除非有明確維運需求，建議留白 |

Collector 啟動後，在**同一台電腦**可開啟：

- `http://127.0.0.1:8088/health` — 健康檢查
- `http://127.0.0.1:8088/stats` — 掃描統計
- `http://127.0.0.1:8088/events?limit=20` — 最近 20 筆事件

日誌在 `%LOCALAPPDATA%\HF811Collector\logs`。即使選擇「所有使用者安裝」，每個登入 Windows 的帳號仍有獨立的設定、SQLite 和 API Key，不會自動共享掃描資料。

**儲存設定後，請停止並重新啟動 Collector，新的 TCP／同步參數才會生效。**

## 4. 「伺服器同步」：PHP／Python 都可以

資料流程：

`HF811 → C# Collector → 本機 SQLite Pending → HTTPS POST → FastAPI / PHP → MySQL / SQLite → ACK → 本機 Synced`

| 公司技術 | 接收端 | 文件 |
|---|---|---|
| Python | [FastAPI + SQLAlchemy](server-python/) | [PHP／Python 部署指南](docs/RECEIVER_PHP_PYTHON.md) |
| PHP | [PHP 8.1+ PDO](server-php/) | [PHP／Python 部署指南](docs/RECEIVER_PHP_PYTHON.md) |
| .NET 參考實作 | [ASP.NET Core](server/) | [同步協定與驗收](docs/SERVER_SYNC.md) |

在 GUI「伺服器同步」設定：

| 欄位 | 說明 |
|---|---|
| 啟用背景批次同步 | **先部署測試用接收端，再開啟** |
| Collector ID | 每台產線筆電唯一，例如 `SMT-LINE01-PC01` |
| 接收端 API URL | `https://公司內網網域/api/v1/collector/scans/batch`，換成公司正式 HTTPS FQDN |
| API Key | 與 Receiver 一致；Windows DPAPI 加密保存，不寫入 `config.json` |
| 同步間隔 | 預設 5 秒 |
| 每批最大筆數 | 預設 50 筆（最多 100） |

依序 **儲存設定 → 測試伺服器連線 → 啟動 Collector**。新資料先寫本機 SQLite；上傳後只有伺服器寫入成功並回 ACK 才標記 Synced。斷網時先保留 Pending，恢復後使用同一 event_id 補傳。

**首次啟用時會連先前的 Pending 模擬掃描紀錄一起補傳。** 切到正式環境前請備份／隔離測試 SQLite，絕對不要直接對正式 MES 進行盲目補傳。跨電腦同步必須使用受信任的 HTTPS，不可明文傳送 API Key 和條碼。

## 5. 常見問題

| 現象 | 先檢查什麼 |
|---|---|
| `127.0.0.1:55256` 拒絕連線 | 本機模擬器有沒有啟動；連實機是否已改 Host |
| 掃描器搜尋不到 | 網卡 IP、網段、設備的 TCP 模式／Port、有無網管許可 |
| 已連線卻沒事件 | 條碼尾碼是否與 Framing 相符、設備是否真的輸出 |
| 標記 DUPLICATE | 是短時間重複掃描標記，原始紀錄仍保留 |
| `127.0.0.1:8088` 無法查詢 | Collector 是否啟動、ApiPort 是否被占用 |
| Pending 不斷增加 | 檢查伺服器 URL、TLS 憑證、API Key、Receiver 的日誌及 ACK |
| 關閉視窗後程式還在 | 預期行為：已隱藏到系統匣 |
| 沒有登入 Windows 就不收碼 | GUI Tray App **不是 Windows Service**，需要登入使用者 |

## 6. 開發／建置／部署

開發機安裝 **.NET 10 SDK + Inno Setup 6/7**，產線筆電不需這些工具。

```powershell
git clone https://github.com/postmanjhan-star/data-collector.git
cd data-collector
.\build.ps1
```

成功後在 `dist\installer` 找到 `HF811Collector-win-x64-Setup.exe` 與 SHA-256 校驗檔，也可以直接透過 [GitHub Actions](https://github.com/postmanjhan-star/data-collector/actions/workflows/build-windows.yml) 下載編譯 Artifact。

上線前：先停止 Collector、備份 `%LOCALAPPDATA%\HF811Collector`，再更新。需由 IT 確認 Windows 10 版本／權限／公司安全政策與防火牆。完成實體 HF811 收碼、分包、斷網重連、SQLite 備份、HTTP ACK 和過站業務規則驗收後再投入正式使用。若需要沒有使用者登入也持續收碼，後續應改 Windows Service。

更多：[FastAPI／PHP Server Sync 部署](docs/RECEIVER_PHP_PYTHON.md) · [同步協定與驗收](docs/SERVER_SYNC.md) · [舊版 README 備份](docs/README_HISTORY.md)

## 參考

- [.NET 10 Windows 支援範圍](https://learn.microsoft.com/dotnet/core/install/windows)
- [Inno Setup](https://jrsoftware.org/isinfo.php)


### 資料維護（Windows 桌面版）

停止 Collector、模擬器及同步作業後，開啟「設備設定 → 資料維護」。使用已儲存的 SQLite 路徑（若剛修改路徑，請先儲存）。

- **清除掃碼紀錄**：確認全部本機紀錄與待上傳筆數後，交易式刪除 scans 表內紀錄。不會刪除資料庫檔、設備設定、日誌或已上傳的伺服器紀錄。現有資料未區分測試／正式，正式站請先備份。
- **備份資料庫**：SQLite 一致性快照，包含已提交的 WAL 資料及待傳紀錄，執行 quick_check；不覆寫既有檔案。
- **清除日誌**：關閉目前日誌寫入器，清除 collector-*.log 及畫面日誌；下次寫入會重建日誌。
- **恢復原廠設定**：重設設備、連線、同步、資料庫路徑及本機 DPAPI API Key；保留掃碼資料庫與日誌（自訂資料庫留在原路徑）。環境變數注入的憑證不修改。
