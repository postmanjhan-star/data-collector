# Data Collector 2.3.1 — EDGE-002 review 候選

## 2026-12-09

- SODA HTTPS 與 MQTT 各有獨立的 CA 路徑與 SHA-256。使用應用程式專用 CA 時，註冊前以 IT 可信管道發佈的根指紋核對 PEM。輪替根時先取得核准的新 CA 與指紋，再透過受控 enrollment 更新對應設定。設定指紋後遇到不符、檔案遺失、憑證逾期或 SAN 不符時，連線失敗。
- MQTT 密碼以 Windows 使用者範圍 DPAPI 加密，test 與 production 使用不同的 context，各自和對應的設定快照經同一個原子檔案替換寫入。舊設定只讀相同環境的 DPAPI 檔，清除後不會復活舊設定。升級時保留既有 UUID、SQLite 與待傳事件。系統管理員需在同一 Windows 使用者下驗證 DPAPI 還原。
- Windows CI 的新候選包含安裝檔、`SHA256SUMS.txt` 及 `SOURCE.txt`。2.3.0 舊候選仍可供比對。[2.3.0 baseline](https://github.com/postmanjhan-star/data-collector/actions/runs/48219836608/artifacts/16244888840)
- 固定裝置、實際 HF811／HID／COM 及現場掃碼至 SODA 入庫需獨立驗收。[Draft PR #3](https://github.com/postmanjhan-star/data-collector/pull/3)
