# SMT collector migration and independent NAS receipts

## 2.16.1 COM 收碼檢查

1. 等最後一筆過站結果及 SODA 回執回來，停線後開啟「設定 → 掃描與傳送設定」。開啟設定時收集會暫停。選 COM，按「重新偵測 COM」，只勾實際接上的掃描器。各台電腦的埠號可能不同，上掃、下掃可自由指定，單支也能使用。
2. 同時勾選 MES 網頁和 SODA 時，兩者共用勾選的掃描器。設備摘要與統計會顯示同一組埠。舊設定多出的埠預設不勾選。更換埠後請核對 SODA 的安裝 UUID、設備代號及站點綁定。
3. 按「離線試掃」，依序試掃兩支，檢查對應的埠每掃一次是否增加一筆。試掃只在記憶體計數，不會送至 MES 或 SODA。結束試掃後核對鮑率、結尾和傳送環境，再儲存設定並輸入工號。正式模式請等網頁顯示「正式過站中」才掃生產條碼。**只要勾選正式 SODA，即使 MES 選預覽或網頁未連線，掃碼仍可能送到正式 SODA。**
4. 主畫面底部顯示本次接收的位元組數。若掃碼後仍為 0 B，檢查埠號、掃描觸發、接線及序列輸出模式。若顯示占用，請先確認有無其他程式開啟同一埠。超過兩支時可在「設備狀態與統計」逐一查看。
5. 接收量增加但沒有新列時，核對掃描器實際結尾與設定。若只收到 CR，請選 CR。完全沒有 CR 或 LF 時，可離線測試 IDLE，預設以 100 毫秒無資料區分條碼。請先驗證連掃不會合併或拆分。能設定掃描器時，建議使用明確的 LF 或 CRLF 結尾。程式不會自動將未完成的資料送出。

## 2.16.0 單用 SODA 與設備綁定

1. 停線後核對最後的過站結果與 MQTT 待確認筆數，從系統匣結束舊程式，備份 %LOCALAPPDATA%\HF811Collector。沿用原 Windows 帳號與安裝範圍。不要將含安裝 UUID、設定或憑證的備份複製到另一台站點。
2. 開啟「設定 → 掃描與傳送設定」，選擇 USB、COM 或 Network。單支可選「一般」。只勾「SODA（MQTT）」，取消「MES 網頁」，核對要保留的設備及 MQTT 環境，儲存。既有設定不會被升級自動切換。不必填 NAS 網址或更新 MES 網頁。未註冊的站點須先完成 SODA 註冊及 MQTT 設定。
3. 在「設定 → 進階與工具 → 設備狀態與統計」選取設備，按「複製 SODA 綁定資料」。請管理員用環境、安裝 UUID 和設備代號核對同一台設備，於 SODA 綁定線別、站點、機台與角色。僅憑 scanner-1 無法識別不同電腦。新端點、換機、換線及更換同一 COM 埠上的實體掃描器後均須核對綁定。
4. 每班啟動後輸入當班工號按 Enter。換班先暫停收集，再繼續收集並輸入新工號。掃碼會送出工號，離線補送保留原工號。SODA 已確認僅代表收件。扣料前由後端核對頭站 T 或 B 面，無法判定或資料衝突時應保留待查，禁止扣料。

`smt-inputs.json` 的 `ScannerIds` 記錄端點指紋和設備代號。端點由傳輸方式、USB 路徑或 COM 埠或 TCP 位址、TCP 連接埠以及監聽端指定的來源 IP 識別。調整方向、鮑率或順序不影響代號。在「掃描與傳送設定」移除再加回同一端點會沿用原代號，新端點避開已記錄的代號。升級僅能重建仍有設定的端點，無法辨認升級前已移除的設備或同一端點上更換的硬體。請保留本機設定與安裝身分，異動後核對後端綁定再投產。

Collector 不推算面別，不變更庫存。請依 [SODA 施工單](SODA_IMPLEMENTATION_PROMPT.md) 在後端實作並驗收綁定、頭站面別查證與扣料。以下網頁部署步驟僅適用於有勾選 MES 的站點。

## 2.15.0 當班工號與掃描設定

**部署**　停線時先在 Synology NAS 備份並替換 `/mes/SMT/html/smt_station_collector.html`，再更新 Windows 端。安裝目錄的 `nas` 子目錄內附同一網頁。已支援 `operator_id` 的 MES 過站 API 不必改動。新版網頁可搭配舊版 Collector 手動輸入工號。舊網頁無法自動帶入，請先確認瀏覽器使用新版。

**開工**　首次設定掃描器及傳送目的地後，或下次開啟程式時，先在 Collector 用鍵盤輸入當班工號按 Enter。取消會保持暫停。勾選 MES 時會自動開啟網頁並帶入工號。首次選線別與站點之後，網頁會在前景、設備連線、站點有效時自動鎖定。看到「正式過站中」再掃碼。若 NAS 要求登入，仍須完成站台登入。

**換班**　等最後一筆 MES 結果回來，按主畫面「暫停收集」，再按「繼續收集」輸入新工號。只暫停網頁過站時，MQTT 仍會使用當班工號收碼。按 X 只隱藏主畫面，完全退出請從系統匣選「結束程式」。修改掃描與傳送設定會暫停收集，恢復時重新輸入工號。

**斷線與失敗**　誤關分頁時可選「設定 → 開啟 MES 網頁」。同一次收集重新連線會帶回工號，過站保持暫停。核對最後一筆後按「繼續過站」。切換分頁會保留同一連線的工號，背景掃碼不補送。

**工號與資料**　桌面 MES 正式模式、單獨 MQTT 或雙送都要求工號。僅預覽 MES 時免填。工號為 1 到 32 個字元，英數開頭，後續可含英數、點、底線及連字號，保留前導零。工號是本次作業的識別資料，不會驗證人事帳號。網頁經本機配對 WebSocket 接收工號，欄位唯讀。網址、設定檔及瀏覽器站點記憶不含工號。

每筆掃碼將當時的工號寫入本機 SQLite 的 `scans.operator_id`。SODA v3 和舊版 Edge MQTT 都以字串 `scan.operator_id` 傳送，換班後補送仍使用原工號。舊紀錄未記錄工號時省略該欄，既有待傳訊息不重寫。CLI、舊 HTTP 同步與背景 Shadow 路徑維持原有格式。SODA v3 既有解析器可接收新增欄位，但要讓後端儲存、查詢或顯示工號，還需更新接收端。請依現場規範管理含工號的資料庫、備份及 MQTT 訂閱權限。

**升級**　原有正式 MES 設定若已勾選自動開頁，升級後會沿用。若原先已取消勾選，或使用舊版預覽、單獨 MQTT 設定，請重新核對目的地並儲存一次以啟用自動收集。預覽不會自行切換成正式過站。

點選一列可查看、複製完整條碼。查看舊紀錄時清單暫停跟隨，收集與 MQTT 繼續運作。按「回到最新」清除搜尋並恢復更新。SODA 已確認表示原始掃碼已收到，MES 過站結果請看網頁。操作桌面視窗會讓過站網頁失去焦點，正式掃碼前請切回過站網頁。

安裝前請在停線時結束舊版程式並關閉過站分頁。新站首次開啟會進入 **掃描與傳送設定**，之後可從主畫面「設定」進入。

1. **選擇掃描器**。選 USB、COM 或 Network，設定方向。已顯示 2D BarCode Scanner 就能直接往下選用途。更換掃描器時按「重新偵測」。若同時插著多支支援的掃描器，按「掃碼確認 USB」再用要綁定的那支掃描測試條碼。保持視窗在前景，60 秒內掃完，尾碼須為 Enter 或 Tab。配對時不保留條碼或上傳。
2. **傳送目的地（可複選）**。勾選「MES 網頁」與「SODA（MQTT）」可同時使用。未設定 MQTT 時，先至「設定 → 進階與工具 → MQTT 連線與舊版同步」完成 SODA 註冊或設定 MQTT。核對環境後按「儲存設定」，在主程式輸入工號後開始收集並開啟網頁。

| 用途 | 操作 | 資料送到哪裡 |
| --- | --- | --- |
| 兩者都勾，MES 預覽 | 先確認 SODA 是測試還是正式環境，再掃描。 | MQTT 立即傳送，網頁只預覽，不寫入 MES。 |
| 兩者都勾，MES 正式 | 核對兩邊環境。輸入工號按 Enter，看到「正式過站中」再掃碼。 | 同一次掃碼傳給 MQTT，網頁另行呼叫過站 API。兩邊分別確認。 |
| 只勾 MES 網頁，預覽 | 選「MES 預覽 · 不過站」並儲存。 | 在主畫面和網頁顯示條碼，不送 SODA，不寫入 MES。 |
| MES 正式過站 | 先在 Collector 輸入工號，再於網頁首次選線別、站點。看到「正式過站中」再掃描。 | 網頁逐筆呼叫 smt_station_pass.php，以 MES 回應為準。 |
| MQTT 收集（SODA） | 核對「保留其他類型的收集設備」和套用清單，按「儲存設定」後輸入工號。新電腦按「儲存並設定 MQTT」，完成 SODA 設備註冊或手動設定 MQTT 後輸入工號開始收集。 | 收集器傳送原始掃碼。收到 MQTT 回執不代表 MES 已過站。 |

兩者都勾時，只開啟本次勾選的掃描器，沿用 MQTT 設定與對應環境的 SQLite 待送佇列，不啟動舊版 HTTP 同步。輸入工號後，即使網頁未連線、只暫停網頁過站或關閉網頁時，MQTT 仍會保留並傳送原始掃碼。查看桌面累計確認及待確認筆數，過站結果請看 MES。MQTT 切換環境後，須重新確認雙送設定。舊設定不會自動開啟雙送。

只勾 MQTT 時，同類型的收集清單由本次選取的設備取代。預設保留其他類型，取消勾選則只保留本次清單。確認前會列出即將停用的設備。套用會停用舊版背景 HTTP 同步與 COM 網頁連動，並於 MQTT 設定完成及輸入工號後自動收集與傳送。切換測試或正式環境請至「設定 → 進階與工具 → 收集參數與模式」。只有註冊新電腦或切換需要新憑證的環境才需要重新註冊。

### 設備與方向

| 來源 | 設定方式 |
| --- | --- |
| COM | 只勾選要用的埠。可輸入埠名、鮑率、結尾，也能從舊 INI 載入再修改。預設 8N1。 |
| USB | 接一支支援的 2D BarCode Scanner，確認名稱並選擇方向。 |
| Network | TCP 主動連線時，填掃描器 IP 和連接埠。監聽時，填本機 IP、監聽埠及允許連入的掃描器 IP。僅在受控網路內使用。 |

每一台都可選「一般」、「上掃」或「下掃」。方向只標示掃描器的實體位置，不會決定 PCB 面別。沒有上下之分時直接選「一般」。同一來源可以有多個 COM 埠或多台 TCP 掃描器，最多勾選 16 台。只要其中一台已連線即可運作。USB 使用一支已辨識的掃描器。

| 現場配置 | COM3 | COM4 |
| --- | --- | --- |
| 一支掃描器 | 啟用，選一般 | 不勾選 |
| 只有一支上掃 | 不勾選 | 啟用，選上掃 |
| 反向安裝 | 啟用，選下掃 | 啟用，選上掃 |
| 同方向 | 啟用，選一般 | 啟用，選一般 |

請依設備實際設定選 LF、CR、CRLF 或 IDLE。先用 MES 預覽掃一筆，確認網頁顯示的埠、方向及條碼都正確。關閉預覽頁，再進入相同選單選「MES 正式過站」。保留「下次輸入工號後自動開頁」勾選，按「儲存設定」。用鍵盤輸入工號按 Enter，首次在網頁選線別、站點，系統會鎖定站點並進入正式過站。不要用產品條碼填入工號。

桌面記住來源、設備、方向、尾碼、傳送目的地和網址，瀏覽器以同一個使用者及站台儲存線別和站點。換瀏覽器、清除網站資料或原站點已失效時，請重新選擇。MES 正式設定和預覽使用不同的站點記錄。原 USB 裝置不在時不會自動換用另一支。若 NAS 要求登入，請照常登入。

切回同一個仍連線的分頁時，工號與站點保持鎖定。分頁隱藏時停止送出新的過站請求，已送出的等待結果，排隊中和背景收到的條碼會列出提醒，切回後不自動補送。請先核對 MES 再決定是否重掃。換站先暫停過站，按「變更站點」，選新站點後按「繼續過站」。若要停用正式模式的自動開頁，在「掃描與傳送設定」取消勾選「下次輸入工號後自動開頁」並儲存。

只勾 MES 網頁時不變更主程式 MQTT 或同步設定。預覽條碼不保留。正式原始掃碼紀錄存放在 %LOCALAPPDATA%\HF811Collector\data 下的 smt-com.sqlite3、smt-network.sqlite3 或 smt-usb.sqlite3。原始掃碼不代表過站成功。遇到錯誤請先核對 MES 避免重複過站。COM 畫面的「舊版 COM 連動…」用於維護舊版由主程式一起收集的模式。

### 版控與 NAS 部署範圍

| Git 路徑 | 用途 |
| --- | --- |
| [smt_station_collector.html](../server-php/mes/smt_station_collector.html) | 這次需要更新的過站網頁。部署到 NAS 的 `/mes/SMT/html/`，再由桌面程式重新開頁。 |
| [api](../server-php/mes/api) | 提供的 smt_station_pass.php、smt_db.php、smt_fixture_usage.php、smt_event_publish.php。屬於提供時的快照，更新前請與 NAS 現行版比對。 |
| [html](../server-php/mes/html) | 舊過站頁 smt_station_com.html 和綁定頁 smt_bind.html，留供比對。 |
| [config.example.php](../server-php/mes/api/config.example.php) | 新測試環境的設定範本。已部署的 NAS 請保留原 config.php。 |
| [SMT_Com_Server.ini](../config/SMT_Com_Server.ini) 和 [smt-inputs.example.json](../config/smt-inputs.example.json) | 舊版串列埠匯入檔和單支 COM3 預覽範例。實際設備、網址和目的地請在桌面設定。 |

上述快照只涵蓋已提供的檔案。站台仍需原有的共用資源（含 assets/smt_core.js）、登入、smt_get_station_names.php、smt_monitor_station.php 和既有資料表。未包含資料庫內容。新的測試站若採用範本，先啟用 PHP 的 PDO MySQL，將 config.example.php 複製成同目錄 config.php，透過 PHP 環境設定 SMT_DB_NAME、SMT_DB_USER、SMT_DB_PASS。SMT_DB_HOST 預設 127.0.0.1，SMT_DB_PORT 預設 3306，請依 Synology MariaDB 實際連接埠調整。事件推播預設關閉。請勿提交密碼、權杖、實機 config.php 或本機使用者設定。

## USB 詳細操作（只勾 MES 網頁）

### USB 掃描器

1. 若 NAS 尚未部署 2.15.0 網頁，先備份原本的 `smt_station_collector.html`，再把安裝目錄 `nas` 下的同名檔放到原位置。新版會在開始過站後移開按鈕焦點，避免掃描器的 Enter 觸發暫停。保留其他 HTML、PHP、資料表和共用資源。
2. 關閉舊過站分頁並停止模擬。選 **設定 → 掃描與傳送設定**。只接一支支援的 2D BarCode Scanner（VID 27DD、PID 0104）。視窗會顯示 **USB · 2D BarCode Scanner（scanner-1）**。可按「重新偵測」或「掃碼確認 USB」。找不到設備時只提供手動預覽。
3. 確認網址指向 NAS 的 `/mes/SMT/html/smt_station_collector.html`，限可信任的內網使用 HTTP。先選 **MES 預覽**。按 **儲存設定**，掃描一筆，應顯示「僅預覽 · 未送 MES」。關閉預覽分頁。
4. 重新選 **設定 → 掃描與傳送設定**，選 **MES 正式過站**，按 **儲存設定**，確認網址。在主程式輸入工號按 Enter，首次在網頁選線別和站點。看到 **正式過站中** 再掃描。以 MES 回覆為準，正式紀錄可能累計治具次數。
5. 離站時先在網頁暫停，確認沒有待送資料再到主畫面按「暫停收集」。若結果不明，先查 MES 再決定是否重掃。

USB 工作階段會記住網址和方向，啟動時會重新核對完整設備路徑。主程式的模式、COM、MQTT 和設備綁定都保留。USB 正式模式在分頁連線期間將原始掃碼存到 `%LOCALAPPDATA%\HF811Collector\data\smt-usb.sqlite3`。這些紀錄可能包含確認過站前的掃碼，不代表過站成功，不透過背景同步發送。USB 預覽不儲存條碼。舊的 `--smt-usb-preview scanner-1` 啟動參數仍只允許測試。

### Legacy linked COM station

Deploy [smt_station_collector.html](../server-php/mes/smt_station_collector.html)
next to the existing MES smt_station_com.html. It uses the MES site's existing
assets/smt_core.js, shared JavaScript and PHP APIs. Keep the old HTML for rollback.
The Windows installer includes a copy under nas. No schema migration is needed.

Stop the old COM service. Use **設定 → 掃描與傳送設定 → COM → 舊版 COM 連動…** to choose the new page URL
and load SMT_Com_Server.ini into the active device draft or use existing COM
profiles. Applying the linked settings replaces the COM list and deduplication window.
This dialog shares the desktop environment setting. Test mode isolates SQLite
and allows preview only. Use the original environment transition flow first
when switching an enrolled device between environments.

Start collection and use **設定 → 開啟 SMT 過站網頁** on the same PC. The desktop
generates a fresh pairing value for each run. Only one tab with that value and
the configured page origin may subscribe to the loopback WebSocket on port 3010.
Use the desktop menu again after refreshing or restarting. A trusted HTTPS site
is preferable. HTTP exposes page content and MES requests to network tampering.

In production the operator must select and lock a station, enter an operator
ID and explicitly start passing panels. Only the page calls smt_station_pass.php.
It sends one request at a time and pauses on disconnect, timeout or rejection.
Hiding the tab keeps the lock but skips queued and hidden scans.
Verify outstanding work in MES before rescanning. The browser
queue is transient. Old SQLite rows are never replayed as passes. Do not run
another pass sender for the same scanner. The CCD and AOI services are unchanged.

Run desktop --selftest for connection and mode tests. With Playwright and
Chromium available, run `node tests/smt-station.cjs` for offline browser tests.

## Collector 2.7 and MQTT ingestion

This increment joins hardware acquisition and durable raw-event delivery. It does not
reimplement the legacy MES head-station/pass rules, generate BoardPass events, pair
upper/lower scans into boards, or claim a production deployment has been completed.

## Import the legacy INI

Use **設定 → 進階與工具 → 將 SMT INI 另存為測試設定** to inspect the source and save a
separate test JSON. The running configuration, credentials and installation UUID
are unchanged. The same operation is available from the installed CLI:

```powershell
HF811Collector.exe import-smt-ini --input "SMT_Com_Server.ini" --output "smt-import-test.json" --collector-id "SMT-LINE01-PC01"
HF811Collector.exe collector --config "smt-import-test.json"
```

The output path must be new. Import refuses to overwrite an existing configuration
or reuse the associated existing scan database. Only the `[serial]` keys `enabled`,
`ports`, `baudrate`, `timeout` and `dedup_ms` are read. Server addresses, Socket.IO
settings, station business settings and credentials are not copied. Input is bounded
to 64 KiB; save text as UTF-8.

For `ports=COM3:上掃,COM4:下掃`, the resulting profiles are:

| Input | DeviceId | Physical role | PCB side / MES operation |
|---|---|---|---|
| COM3:上掃 | SMT-COM3-UPPER | top | Unassigned; configure the server mapping |
| COM4:下掃 | SMT-COM4-LOWER | bottom | Unassigned; configure the server mapping |

Profiles use serial 8N1 and LF framing, consistent with the supplied collector's
line-reading configuration; verify actual scanner tails before production use.
Unknown labels, duplicate COM ports, invalid parameters and disabled serial input
are rejected. `T`/`B` labels are not automatically interpreted as physical roles.
The new profile starts in test mode with both HTTP and MQTT disabled.

Data Collector marks duplicates per `(device_id, barcode)` and retains all raw
events, including duplicate and NOREAD events. It does not reproduce a global
barcode-only discard window. Stop the legacy reader before opening the same COM
ports. Disable any legacy UI handler that submits another MES request upon receiving
the same broadcast; migration of that UI/business path is separate work.

## Independent raw-ingest confirmations

The existing v3 scan body and byte-level SHA-256 contract remain unchanged:

```text
factory/collector/v3/{test|production}/{installation_id}/scan
```

The existing SODA receipt still uses `/ack`. NAS receipts use a different topic:

```text
factory/collector/v3/{test|production}/{installation_id}/receipts/nas
```

Enable `Edge.RequireNasReceipt` explicitly in JSON, or select **NAS 收件確認** in the
SODA / MQTT settings dialog. It defaults to false and requires managed MQTT v3.
Broker ACL must allow the collector to subscribe to its own NAS receipt topic. Give
the NAS a separate service credential; never grant it permission to publish SODA
`/ack` messages.

NAS receipt payload, published at QoS 1 with retain=false:

```json
{
  "schema_version": 3,
  "consumer_id": "nas",
  "installation_id": "00000000-0000-4000-8000-000000000001",
  "environment": "test",
  "event_id": "00000000-0000-4000-8000-000000000002",
  "payload_sha256": "SHA256_OF_THE_EXACT_RECEIVED_RAW_SCAN_BYTES",
  "result": "committed"
}
```

Only `committed` and `duplicate` are successful ingestion results. The NAS must
commit its durable inbox before issuing a receipt. Its later MES business decision
belongs to a separate result contract: a raw receipt is not a pass or deduction.
The collector checks the exact topic, QoS, retain flag, installation, environment,
event ID, hash and consumer. NAS messages cannot satisfy SODA receipts. Existing
SODA receipts without `consumer_id` remain compatible; an explicit consumer must
be `soda` on that route.

## Durability and independent progress

Before first publication, `managed_outbox` freezes the exact serialized payload,
hash and required consumers. Subsequent retries use those bytes across restarts and
configuration-label changes. `managed_receipts` records SODA and NAS separately;
`mqtt_delivered` retains its prior meaning of a valid SODA receipt for managed v3.

The sender does not wait for an application ACK before scheduling the next event.
Fresh traffic and due retries share bounded publish batches, with exponential retry
delays capped at 60 seconds. A NAS outage, refusal, or denied NAS receipt subscription
does not hold subsequent SODA scans behind a single pending event. A denied NAS
subscription is retried every 30 seconds. Broker/network failure still affects both
routes. Retransmission on the same raw topic is intentional; both subscribers must
deduplicate by installation/environment/event identity and check content conflicts.

Enabling NAS applies to events when first queued. Previously SODA-confirmed legacy
rows are not silently replayed or retroactively assigned a NAS obligation. Disabling
the option does not erase requirements already saved in the outbox; pending NAS
receipts continue to be subscribed and retried. Monitor pending counts and available
disk space during a long outage; this increment does not impose a retention limit
that silently drops pending data.

Ordinary history cleanup refuses to delete queued events with either required
receipt outstanding. An explicitly confirmed purge of a derived test database may
discard test pending data; production cleanup does not receive that exception.
Backup includes the raw history, frozen payloads and both receipt states.

The barcode UI displays SODA and NAS receipt evidence separately. Business pass or
rejection is not inferred from either field. Production still prohibits enabling the
legacy HTTP uploader and Edge MQTT together.

## Validation

`selftest` covers import isolation/no-overwrite, device-scoped duplicate handling,
consumer/hash/environment mismatches, SODA progress while NAS is pending, immutable
restart, optional NAS behavior and retention protection. The Windows GUI selftests
also verify the import entry and separate NAS delivery labels.

The SODA cross-repository integration workflow invokes the real managed sender:

```bash
dotnet run --project src/HF811Collector.csproj -- \
  managed-mqtt-e2e --url mqtt://127.0.0.1:1883 \
  --installation-id "$TEST_INSTALLATION_ID" --collector-id CI-SMT \
  --database "$TEST_DIR/collector.sqlite3" \
  --nas-start-signal "$TEST_DIR/start-nas.json" \
  --report "$TEST_DIR/collector-report.json" --timeout-seconds 120
```

The harness requires `CI=true` or `GITHUB_ACTIONS=true`, a loopback broker and test
environment. Credentials come from `HF811_MQTT_TEST_USERNAME` and
`HF811_MQTT_TEST_PASSWORD`. Only an internal test connection is injected; saved
production configuration cannot disable managed TLS or DPAPI through this mechanism.

Start SODA first and keep NAS stopped. The C# harness records four initial scans
(same-code upper/lower, a same-device duplicate and NOREAD), receives four SODA ACKs,
then proves a fifth scan reaches SODA while NAS remains pending. It restarts its
SQLite/sender, verifies exact payload persistence and atomically writes the NAS-start
signal. The workflow then starts NAS. The harness waits for five independent NAS
receipts and writes a report containing the exact event IDs, raw payloads, hashes,
counts and explicit validation flags. The workflow separately verifies both server
databases, replay, restarts and environment isolation.

These automated checks are not physical scanner, legacy web UI, full MES business
rule, or production NAS acceptance.
