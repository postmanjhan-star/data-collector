# SODA 施工單｜設備綁定、頭站面別、單次扣料與掃碼工號

請在 SODA 專案直接實作並測試，先讀專案指引、檢查分支和未提交修改，保留他人工作。先核對以下路徑與現行版本，已有功能請沿用並補測。

目標是讓管理員在 SODA 綁定一次線別、站點和機台。產線人員只需開啟 Collector 並輸入當班工號即可收碼，不必操作 MES 網頁。後端須先查證頭站面別，再由核准的置件後站扣該面用料。請在 SODA 分開顯示「已收碼」、「待確認頭站面別」、「已扣料」與「未扣料原因」。

## 來源與範圍

- Collector 2.16.0 本機版沿用 2.15.0 的 MQTT v3 格式。Collector 管理掃描器端點和設備代號，不傳線別、站點或推算面別。工號由產線人員在 Collector 輸入，每筆收碼時固定，換班後離線補送仍帶原工號。
- 處理 SODA Managed Edge MQTT v3 的 `factory/collector/v3/{environment}/{installation_id}/scan`。維持 schema_version 3、QoS 1、非 retained，使用既有 topic 與安裝身分檢查。
- 新欄位在 `scan.operator_id`，型別是字串。不得從目前登入的 SODA 帳號、設備、當班表、收到訊息的時間或後一筆掃碼推算工號。舊版缺少欄位仍須接受。
- 本次限 SODA 後端與對應管理前端。不要改 Collector、NAS、PHP、MES 網頁、Broker ACL，不新增第二條扣料流程，不寫 MES 過站。收碼工號是設備回報的追溯資料，沒有經過人事登入驗證。保留 `app/services/MqttBoardPassAdapter.py` 中的 `MQTT_EDGE` 系統身分及所有既有權限與稽核機制。

### 測試訊息

Topic 為 `factory/collector/v3/test/45a68261-2891-48a2-a806-5469c07544dd/scan`。

```json
{
  "schema_version": 3,
  "installation_id": "45a68261-2891-48a2-a806-5469c07544dd",
  "collector_id": "SMT-L1-TEST",
  "environment": "test",
  "scan": {
    "event_id": "77e99464-4721-4ea2-a23a-c1467cb91aab",
    "device_id": "scanner-1",
    "barcode": "PCB-001",
    "received_at_utc": "2026-12-18T01:20:30.123+00:00",
    "raw_hex": "5043422d303031",
    "source_address": "serial:COM3",
    "is_duplicate": false,
    "is_no_read": false,
    "operator_id": "00123"
  }
}
```

## 線別與站點由 SODA 後端持久化

1. 先追一筆設備從 inventory、綁定儲存、重新查詢到 MQTT worker 的資料流。沿用 `database/models/edge.py` 的 `edge_installations`、`edge_devices`、`edge_station_bindings` 與既有 FK、唯一鍵及權限。用 `environment + installation_id + device_id` 找到唯一 `device_pk`。不同安裝可能都有 `scanner-1`。更換安裝 UUID、來源不符、新設備或停用時不得自動沿用舊綁定。
2. 在 `app/routers/edge.py`、`app/models/EdgeModel.py`、`EdgeManagementService`、`EdgeRepository` 及 `app/domain/edge/station_binding_options.py` 擴充既有 GET `/edge/station-binding-options`、GET/POST `/edge/bindings`、PUT `/edge/bindings/{binding_id}` 與停用 API。檢查現有功能，缺什麼補什麼。儲存 `production_line_id`、`station_id`、對應 `mes_machine_id`、製程、掃碼角色、啟用狀態。由權威站點主檔提供有效線別、所屬站點代碼與名稱、可選機台和頭站標記。SODA 與 MES 代碼不同時需明確映射。不可將任意機台 ID 當站號，亦不可由名稱猜代碼。後端拒絕跨線、停用或不相符的組合。
3. 沿用或補足版本、生效區間、修改人、修改時間和異動歷史。交易與唯一約束保證同一設備同時只有一筆有效綁定。併發修改拒絕舊版本覆寫。儲存後以資料庫重查，設備詳情 `active_binding`、選項、設備清單和 worker 要一致。重新登入、換電腦、重啟服務及設備重新上報都要保留。設備 inventory 不得覆蓋管理員的綁定。
4. `EdgeIngestionService.ingest_scan` 按可信的掃碼時間 `scan.received_at_utc` 查當時唯一有效的綁定並保存快照與版本。統一時區，拒絕以收件時間直接套新站。離線補送、重新排程、改綁、停用或舊資料缺歷史時，若時間或有效期不能證實，保留事件待查並禁止扣料。不得把今天的路由回填到舊事件。保留並強化 `CarrierDispatch.ensure_station_history` 的檢查。
5. 檢查 `app/smt_mqtt_config.py`、worker 及 `MqttStation` 的建立點。現況 `SMT_MQTT_STATIONS` 與設備綁定可能各有一份線別、站點與機台。讓 worker 使用後端已核准的綁定及持久化的站點規則，避免管理員手動維護兩份。提供舊設定唯讀比對、一次性匯入與回復途徑，衝突要停用待確認。綁定改動後刷新 worker，執行前檢查版本。保留 `SMT_MQTT_ENABLED`、原權限、測試隔離、shadow、工藝核准及每台機器唯一有效扣料出口。新增或修改綁定不可自動開啟正式扣料。

## 先取頭站面別，再判定是否扣料

實作順序為「掃碼事件 → 後端綁定快照 → 識別 PCB 或載具及當次生產週期 → 查同線頭站有效紀錄 → 核對面別 → 核對置件站與用料 → 單次扣料」。頭站只提供面別證據。SODA ACK 僅代表收件成功，不能當作扣料成功。

1. 從 `app/services/MqttCarrierService.py` 的 `dispatch_next`、`app/domain/smt/mqtt_carrier.py`、`mqtt_dispatch.py` 追到 `MqttBoardPassAdapter` 與 `ReelQuantityService`。目前直接使用 `binding.pcb_side` 的地方須先通過頭站驗證。在呼叫 `count_pass` 及任何庫存異動之前，先取得可追溯的頭站面別，將核實後的同一份結果傳至生產比對、料站選擇、扣料、冪等與稽核。
2. 用站點主檔的 `is_first_station` 或已核准的等價映射找出該線該製程唯一有效頭站。不要寫死 st01、st03、線別或依站點名稱、序號猜測。透過 `app/infrastructure/MesCarrierGateway.py` 的唯讀介面解析 PCB、Panel、載具與綁定週期。確認 `get_binding_for_barcode`、`get_binding`、`get_station_events` 對應的實際 API、分頁、時區和事件欄位。只接受有頭站來源可查證的資料。若綁定回應本身無法證明頭站紀錄，就要查頭站事件。不能先用猜測的面別過濾，也不能用下游機台 ID 篩掉頭站。
3. 以線別、工單、對應 PCB 或載具、panel/item、綁定週期及掃碼時點核對有效頭站紀錄。排除作廢、未成功、未來、過期、舊循環及重工前紀錄。雙面板要能區分當次生產面，不能任取最近一筆。僅接受唯一可證實的 `T` 或 `B`，並與載具綁定、產品、工單、當時開線和生產面別相符。不得由上掃、下掃、COM 埠、條碼格式或預設值推斷。綁定面別和頭站不一致就攔截。
4. 沒有頭站、尚未到站、面別不明、兩面衝突、混板、機台不符、來源不可用或歷史不足，一律零扣料。區分缺資料、衝突及暫時性錯誤，給可查詢原因。對暫時錯誤或延遲資料做有上限的退避重試，逾限轉人工。每次重試仍按原掃碼時間驗證，後來新發生的頭站過站不能拿來補先前的掃碼。若現有 API 無法提供可信證據，實作介面與模擬測試、列缺少的唯讀契約、保持正式扣料關閉。不可假造成功或呼叫 `smt_station_pass.php` 補寫頭站。
5. `CarrierRule` 需支援一支一般 `manual`、上掃 `top` 或下掃 `bottom` 獨立工作，依核准的單機規則解析 AUTO、PCB 或 CARRIER，保留雙機規則。掃描器方向、條碼類型及 PCB 面別各自獨立。雙機規則需可靠的共同觸發識別，目前 Collector v3 不保證提供 `trigger_id`，不可用近似時間湊對或自動降級成單機。
6. 僅已核准的置件後扣料站，滿足 `placement_verified`、`station_position=AFTER_MOUNTER` 及原有生產、機台、工單、NG、數量規則才能扣料。頭站、未授權站、重複碼、NOREAD、隔離事件、測試及 shadow 路徑不得扣正式庫存。沿用 `count_pass` 的 `deduction_qty` 與既有用料計算，只扣核定面別對應料站，不可兩面一起扣或以掃碼次數代替板數。
7. 外部查詢放在資料庫鎖之外。在同一交易鎖定並重驗事件、綁定版本、工單與用料狀態，沿用 `MqttCarrierRepository` 和既有 `pass_id` 業務冪等，核對跨來源重複扣料防護。同一機台、綁定週期及面別的同一次生產，即使換事件 UUID、重送、併發或其他流程已處理，也只能扣一次。失敗回滾，中斷可重試。保留頭站 ID、來源事件 ID 與時間、面別、綁定版本、工單、機台、掃碼工號、數量、結果及攔截原因，供授權人員追溯。

## 掃碼工號與收件相容性

1. 在 `app/domain/edge/protocol.py` 的 `ScanObservation` 與 `_parse_scan` 加入可選 `operator_id`。缺欄或 null 維持 None。非空值須為字串，用 Python `re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,31}", value)` 驗證。完整保留大小寫及前導零，不轉整數。非法型別、空字串、空白、控制字元、超長值走原有 INVALID_PAYLOAD 流程，不回成功 ACK，不把完整原文或工號寫進日誌。
2. 在 `database/models/edge.py` 的 `EdgeScanEvent` 和 `database/alembic/versions/` 新增相符的可升降版 migration。欄位為 `edge_scan_events.operator_id`，可為 NULL 的 VARCHAR(32)。不清表、不回填、不修改原唯一鍵。依環境與工號查詢評估複合索引，兼顧現有排序及資料庫相容性。確認 Alembic head，僅在隔離測試庫驗證。
3. 沿用現有 `trigger_id` 的傳遞路徑，逐層更新 `app/domain/edge/entities.py` 的 `ImmutableScanContent`、`EdgeScanEventEntity` 建立與還原、`app/services/EdgeIngestionService.py` 的 `ingest_scan`、`app/repo/sqlalchemy/EdgeRepository.py` 的讀寫映射。正常、重複條碼、NOREAD、隔離事件都要保留各自工號。重試、重新排程及補傳不得覆蓋原工號。
4. 保留 `environment + installation_id + event_id` 的冪等範圍。同事件同內容走既有 duplicate 回執。工號不同視為內容衝突，保留原資料並沿用 EVENT_CONFLICT，禁止成功 ACK。不把相同條碼但不同事件 ID 合併。ACK 的 `payload_sha256` 必須來自收到的原始 UTF-8 bytes，禁止由物件重組 JSON 計算。交易成功提交後才能回執。
5. 注意升級邊界。舊 SODA 可能收到含工號的 2.15.0 訊息，保存了原始 payload_hash 卻忽略工號。若舊列工號為 NULL、本次帶有合法工號、同範圍事件的原始 SHA-256 完全相同，且其他不可變內容相符，應能回 duplicate，保留舊列不回填。不得將所有空工號視為萬用匹配。若舊訊息原先缺工號，重送時新增工號且雜湊不同，須走衝突處理。
6. 在 `app/models/EdgeModel.py` 的 `EdgeScanEventRead`、`app/services/EdgeManagementService.py` 的 `_serialize_scan_event` 及查詢流程加入可選欄位。讓 `app/routers/edge.py` 的 GET `/edge/scan-events`、`/edge/quarantined-events` 及裝置近期事件回傳工號，沿用現有 API 前綴與 `edge.read` 權限。清單支援可選 `operator_id` 精確篩選，與既有時間、環境、設備、線別等已支援的條件組合，總筆數與分頁共用同一批篩選條件。避免把底線當 SQL 萬用字元。

## SODA 前端

定位「配置產線 / 站點 / MES Machine ID 綁定」原對話框。把自由輸入的產線、站點改為後端連動選單，先選線別，再列出此線有效的「代碼＋名稱」，最後選相容的 MES Machine ID。例子為 L1 → st03 SA03 置件A，實際資料從 API 載入，不寫死。切換線別要清除不相容選項。編輯既有設備時顯示環境、安裝 UUID 與設備代號，從後端帶回已儲存值，既有綁定優先於建議值。無效歷史值保留警示，禁止靜默套第一筆。顯示儲存錯誤，儲存成功後重查。不得依賴瀏覽器儲存或要求人員在 MES 頁面重選。介面明確區分「啟用綁定」和「核准扣料」。

若工作區包含負責 Edge 掃碼查詢的前端，先以 `listEdgeScanEvents` 或路由定位真正頁面。依現有 OpenAPI 流程同步型別，在事件清單、明細及隔離事件顯示「掃碼工號」，缺值顯示「—」，提供工號精確篩選和清除。保留原權限和環境隔離。沒有該頁面或只有後端時，先完成後端與測試，附上前端串接說明，勿另建一套管理系統或將工號套到無關報表。

## 驗收與交付

- 擴充 `test_edge_api.py`、`test_mqtt_carrier.py`、`test_mqtt_carrier_dispatch.py`、`test_mqtt_full_carrier.py`、`test_mqtt_reel_e2e.py` 等實際對應測試。驗證管理員在 SODA 選線別與站點後重開、換瀏覽器、重啟服務仍會帶入。測試同名設備分屬兩台安裝、測試與正式隔離、無權限、跨線錯配、併發更新、離線後改綁、停用、worker 刷新及舊設定衝突。
- 用隔離資料庫與模擬 MES 驗證單支一般、單支上掃讀到 B、單支下掃讀到 T 均能依頭站結果正確處理。建立 T/B 兩組料站，逐筆比對扣前與扣後數量，驗證只有核准面別變動。涵蓋同板雙面、載具重用、重工、延遲到達、跨頁、無頭站、頭站本身掃碼、混面、作廢、時間逆序、來源斷線、規則未核准、雙機配對不足及 shadow。所有不合格情境都要斷言庫存不變且原因可查。測試同事件重送、不同事件同一過板、併發、交易失敗重試及跨來源都不重扣。

- 擴充 `app/tests/unit/test_edge_protocol.py`、`app/tests/integration/test_edge_api.py`、`test_edge_migration.py`、`test_edge_mqtt_worker.py` 等對應測試。確認範例工號 00123 能從 MQTT 進入資料庫並由 API 原樣讀回。覆蓋英數工號、舊版缺欄、null、非法值、前導零、兩班離線順序顛倒、重送、工號衝突、升級邊界、交易失敗無成功 ACK、權限及分頁。
- 測試環境和正式環境必須隔離。確認既有 MQTT 過站測試無回歸。若可用，使用隔離 Broker 跑既有 test_edge_e2e_broker 測試。不得接正式 Broker、寫入產線或發送真正過站請求。
- 依專案工具實際跑測試，回報修改檔案、migration revision、測試指令與結果、未驗證項目、測試環境升級與回復步驟，附一份遮蔽敏感資料的 API 回應。施工範圍限本機，不自動部署、推送或發布。
