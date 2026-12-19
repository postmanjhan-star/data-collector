# SMT Data Collector — 使用手冊（2.16.1）

> **COM 掃碼沒反應**　請從「設定 → 掃描與傳送設定」核對 Windows 偵測到的埠並勾選使用。MES 和 SODA 同時啟用時共用這份清單。主畫面下方可查看本次接收量及結尾提示。詳見 [COM 收碼檢查](docs/SMT_INTEGRATION.md)。

Windows 10 x64 產線工具：C# / .NET 10 GUI + 系統匣常駐，支援 TCP、COM 與 USB HID 掃描設備。主畫面以**每筆條碼、設備來源及資料狀態**呈現，依使用者設定顯示正式或測試模式。資料先存本機 SQLite，可依設定經 HTTPS 或 MQTT 同步。**產線電腦不需要安裝 Python、PHP、.NET Runtime 或 Visual Studio。**

> **單用 SODA**　在「設定 → 掃描與傳送設定」只勾「SODA（MQTT）」並儲存。下次開啟輸入工號就能收碼，不需 NAS 網址。已有的目的地保持原設定。線別、站點與機台由 SODA 管理。詳見 [設備綁定說明](docs/SMT_INTEGRATION.md) 和 [SODA 施工單](docs/SODA_IMPLEMENTATION_PROMPT.md)。後端查頭站及扣料功能需另外實作與驗收。
>
> **使用 MES 網頁時**　首次設定掃描器和傳送目的地後，輸入工號按 Enter。正式過站網頁自動帶入工號，首次選線別及站點，看到「正式過站中」再掃碼。若網頁尚未支援工號帶入，請更新 NAS 的 `smt_station_collector.html`。
>
> 勾選 SODA（MQTT）時，每筆訊息會包含 `scan.operator_id`，離線補傳保留原工號。僅預覽 MES 且未勾 MQTT 時免輸入工號。換班請等最後一筆過站結果回來，在桌面按「暫停收集」再按「繼續收集」，輸入新工號。詳見 [SMT 整合說明](docs/SMT_INTEGRATION.md)。
>
> 穩定版站點可選「啟動前提示更新」，開工前決定是否更新。詳見 [Gitea 更新設定](docs/GITEA_UPDATES.md)。
>
> 「設定 → 進階與工具 → 將 SMT INI 另存為測試設定」可建立獨立的離線測試檔。原本的 SODA／NAS 收件確認功能仍保留。

> 2.7.0 跨程式庫驗證由 SODA 的 `SMT Collector NAS Integration` workflow 固定 Collector commit 執行真 EMQX、SODA 與 NAS 測試，通過後建立 Windows 候選安裝檔。請核對該次 run 的結果與安裝包內 `TESTED_REVISIONS.json`，勿以先前版本的 CI 結果代替。實體掃描器、Synology 實機與正式 MES 業務仍待驗收。

> 新畫面、模式規則與驗收項目：[2.6.0 操作畫面說明](docs/DC_2_6_0_OPERATOR_UI.md)。既有更新功能保留，內網更新請見 [Gitea 部署、同步與通道核准指南](docs/GITEA_UPDATES.md)。

## 1. 五分鐘試玩：先用模擬器

1. 下載對應版本且 CI 已通過的候選安裝檔，解壓縮並執行 `HF811Collector-win-x64-Setup.exe`；以隨附的來源版本檔與 `SHA256SUMS.txt` 核對 commit 及檔案。2.7.0 跨程式庫候選安裝包由上述 SODA workflow 提供，下載需具有 SODA 存取權；一般建置可查看 [Windows Build](https://github.com/postmanjhan-star/data-collector/actions/workflows/build-windows.yml)。歷史 [2.6.0 安裝包](https://github.com/postmanjhan-star/data-collector/actions/runs/49234045767/artifacts/16725204608) 不含本次 NAS 功能。
2. 選擇 **僅目前使用者**（通常不需管理員）或 **所有使用者**（需要 UAC 管理員權限），從開始選單開啟 **HF811 Collector**。首次啟動若出現「掃描與傳送設定」，可按 **取消**，再依下列流程試玩。
3. 開啟右上角 **設定 ▾ → 進階與工具 → 收集參數與模式**，在「收集環境」選 **測試模式**，按 **套用模式**。若收集或模擬器正在運作，請先停止兩者。
4. 按 **← 返回掃描清單**，再按測試工具列的 **準備離線測試**。確認後選擇單掃或上下雙掃；程式會建立獨立測試草稿、停用上傳，並**自動返回收集參數與模式頁**。
5. 在該頁按 **儲存設定**，再按 **← 返回掃描清單**。依序按 **模擬掃描 → 繼續收集**，即可查看實際模擬條碼，以及「已讀取／重複／讀取失敗」各筆結果；雙掃會顯示上掃、下掃與不同設備代號。
6. 點選一筆會暫停畫面更新，方便查看下方完整條碼、按 **複製條碼** 或雙擊開啟詳情。按 **回到最新** 恢復更新。這只暫停畫面，背景仍持續收集與儲存。

**測試模式可以連接測試伺服器。** 上述「準備離線測試」才會建立停用 HTTP／MQTT 的離線設定；已註冊的 SODA 測試模式仍可上傳至測試環境。主畫面清單與搜尋限定最近 200 筆，完整紀錄保存在各自的本機資料庫。

`127.0.0.1` 是目前筆電自己；本機模擬器未啟動時，`127.0.0.1:55256 Connection refused` 表示該 Port 沒有模擬服務。視窗右上角 **X** 只會隱藏至系統匣，背景繼續收碼；系統匣右鍵選 **結束程式** 才會退出。

## 2. 設定真實 HF811

1. 停止模擬器與 Collector，先確認 HF811 的網路線、IP、TCP Server/Client 模式、Port 和實際條碼結尾符。
2. 開啟 **設定 ▾ → 進階與工具 → 收集參數與模式 → 編輯收集器清單**，先選取或新增一台 **TCP 主動連線** 設備，再按 **搜尋 TCP**。選自己的乙太網路介面，在有權限的內網網段尋找候選主機。**Port 開啟不代表一定是 HF811**；請與設備商 DataMax Plus 的結果核對。搜尋不會更改掃描器參數。
3. 選取設備列，在右側屬性欄填入真實 IP（Host）、已核對的 Port 與 Framing，指定設備代號和上掃／下掃角色，再按 **套用設備設定**。若剛完成模擬，請把原模擬列改為實機設定，或移除不用的模擬列；清單內不可留有本機 TCP 模擬設備。
4. 在「使用模式」選 **正式模式**，按 **套用模式**；回到掃描清單後按 **繼續收集**。若已註冊 SODA，切換環境時需使用目標環境的註冊碼。
5. 掃描 3–5 個實際條碼，直接核對每列來源、完整值與讀取結果，並確認沒有截斷、黏包及重複誤判。拔線／復線測試重連。

若設備未輸出 LF、CRLF 或 CR，Collector 可能無法按筆分包。應優先在 Honeywell 設定工具上啟用明確尾碼；`idle` 模式僅可用於近似測試。

### 設備連線參數

| 欄位 | 預設 | 用途 |
|---|---|---|
| 連線模式 Mode | `connect` | Collector 主動連到 HF811 TCP Server；`listen` 則等待 HF811 TCP Client 連入，需另外考慮防火牆 |
| Scanner IP / Host | `127.0.0.1` | 本機模擬專用，接實機要換成實際 HF811 IP |
| TCP Port | `55256` | 雙方要設定成相同的 TCP Port |
| 設備代號 DeviceId | `SMT-LINE-01-HF811` | Collector 的自訂來源標籤，**不是硬體序號** |

## 3. 設備與資料儲存參數

**這些是 Collector 本身的設定，不是 Honeywell 設備內部設定。**

Framing、ReconnectMs 與 IdleGapMs 在「編輯收集器清單」中選取設備後設定；去重時間、NOREAD、本機 API Port 與 SQLite 路徑位於「收集參數與模式」頁的「資料格式與儲存」。

| GUI 欄位 | 預設值 | 作用／建議 |
|---|---|---|
| **資料分隔符 Framing** | `lf` | 每收到 LF（0A）視為一筆結束。還可選 `crlf`（0D 0A）、`cr`（0D）、`idle`（依空閒時間推測）。**以實際 HF811 輸出為準** |
| **重連間隔 ReconnectMs** | `1000 ms` | 連線失敗後約每秒重試一次；一般保留預設 |
| **去重時間 DedupWindowMs** | `2000 ms` | 同條碼在時間窗內重複掃描，標記 `is_duplicate`；仍會保存到 SQLite。這**不是** MES 過站防重 |
| **Idle Gap (IdleGapMs)** | `100 ms` | **僅 Framing=idle 時有效**；接收停止一段時間後推測分筆，不保證每筆一定正確 |
| **NOREAD 值 NoReadValue** | `NOREAD` | 當收到這個文字時標記 `is_no_read`；設備若未輸出資料，Collector 不能自行判斷讀碼失敗 |
| **本機 API Port ApiPort** | `8088` | 提供本機查詢，**不是公司伺服器的接收 Port** |
| **SQLite 路徑 DatabasePath** | 空白 | 留空使用預設資料庫 `%LOCALAPPDATA%\HF811Collector\data\scans.sqlite3`；除非有明確維運需求，建議留白 |

表格的 SQLite 路徑是基礎路徑；已套用測試／正式環境時，程式會使用對應的獨立衍生檔名，保留舊版資料庫。資料維護會依已儲存的環境選擇實際資料庫。

Collector 啟動後，在**同一台電腦**可開啟：

- `http://127.0.0.1:8088/health` — 健康檢查
- `http://127.0.0.1:8088/stats` — 掃描統計
- `http://127.0.0.1:8088/events?limit=20` — 最近 20 筆事件

日誌在 `%LOCALAPPDATA%\HF811Collector\logs`。即使選擇「所有使用者安裝」，每個登入 Windows 的帳號仍有獨立的設定、SQLite 和 API Key，不會自動共享掃描資料。

**儲存設定後，請停止並重新啟動 Collector，新的 TCP／同步參數才會生效。**

## 4. 「MQTT 連線與舊版同步」：PHP／Python 都可以

資料流程：

`HF811 → C# Collector → 本機 SQLite Pending → HTTPS POST → FastAPI / PHP → MySQL / SQLite → ACK → 本機 Synced`

| 公司技術 | 接收端 | 文件 |
|---|---|---|
| Python | [FastAPI + SQLAlchemy](server-python/) | [PHP／Python 部署指南](docs/RECEIVER_PHP_PYTHON.md) |
| PHP | [PHP 8.1+ PDO](server-php/) | [PHP／Python 部署指南](docs/RECEIVER_PHP_PYTHON.md) |
| .NET 參考實作 | [ASP.NET Core](server/) | [同步協定與驗收](docs/SERVER_SYNC.md) |

在 GUI「MQTT 連線與舊版同步」設定：

| 欄位 | 說明 |
|---|---|
| 啟用背景批次同步 | **先部署測試用接收端，再開啟** |
| Collector ID | 每台產線筆電唯一，例如 `SMT-LINE01-PC01` |
| 接收端 API URL | `https://公司內網網域/api/v1/collector/scans/batch`，換成公司正式 HTTPS FQDN |
| API Key | 與 Receiver 一致；Windows DPAPI 加密保存，不寫入 `config.json` |
| 同步間隔 | 預設 5 秒 |
| 每批最大筆數 | 預設 50 筆（最多 100） |

依序 **儲存設定 → 測試伺服器連線 → 啟動 Collector**。新資料先寫本機 SQLite；上傳後只有伺服器寫入成功並回 ACK 才標記 Synced。斷網時先保留 Pending，恢復後使用同一 event_id 補傳。

首次啟用同步時，會補傳**目前使用資料庫**中尚未確認的 Pending 事件。2.6.0 的測試與正式模式使用不同資料庫，模式切換不會搬移紀錄；未選定模式的舊設定仍沿用原資料庫，啟用同步前須核對資料用途。跨電腦同步使用受信任的 HTTPS。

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

停止 Collector、模擬器及同步作業後，開啟「設定 ▾ → 進階與工具 → 收集參數與模式 → 資料維護」。操作目前已儲存設定對應的環境資料庫（若剛修改路徑，請先儲存）。

- **清除掃碼紀錄**：確認目前資料庫的本機紀錄與待上傳筆數後，交易式刪除掃碼及對應同步紀錄，保留資料庫檔、設備設定、日誌與伺服器紀錄。已選定環境時只允許清除測試庫，正式庫禁止清除；未選定模式的舊資料庫須先確認用途。
- **備份資料庫**：SQLite 一致性快照，包含已提交的 WAL 資料及待傳紀錄，執行 quick_check；不覆寫既有檔案。
- **清除日誌**：關閉目前日誌寫入器，清除 collector-*.log 及畫面日誌；下次寫入會重建日誌。
- **恢復原廠設定**：重設設備、連線、同步、資料庫路徑及本機 DPAPI API Key；保留掃碼資料庫與日誌（自訂資料庫留在原路徑）。環境變數注入的憑證不修改。
