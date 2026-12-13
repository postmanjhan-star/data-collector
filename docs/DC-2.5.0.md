# SMT Data Collector 2.5.0 操作與發布

## 安裝和現場確認

1. 在舊版確認本機資料路徑、Collector ID、安裝範圍與待傳筆數。停止模擬和收集，透過資料維護備份 SQLite，再從系統匣結束。保留原 Windows 使用者的 %LOCALAPPDATA%\\HF811Collector，包含身分、設定與加密憑證。自訂路徑的資料庫另行備份。
2. 從 [GitHub Releases](https://github.com/postmanjhan-star/data-collector/releases) 取得安裝檔與 SHA256SUMS.txt。用 PowerShell 執行 `Get-FileHash .\\HF811Collector-win-x64-Setup.exe -Algorithm SHA256`，確認相符。2.4.1 或更早版本這次須手動安裝，沿用原帳號、範圍和路徑。
3. 進入「設備設定 → 管理全部掃描設備」。分別選取 COM3、COM4 的候選後新增。實際掃碼辨別方向，再指定上掃與下掃。兩支掃描器要有不同設備代號，保留同一台電腦的 Collector ID。核對 baud、framing，按「套用設備設定」。
4. 使用隔離測試環境。到「概覽 → 掃描設備與收碼統計」查看端點、角色、最近收碼時間及 NOREAD。HID 已偵測只代表能看到該裝置。請測試分別掃、同碼雙掃、拔插、斷網及恢復，核對 SQLite 待傳與伺服器回執。
5. SODA 管理版單台 Collector 最多上報 33 個設備。收到 ACK 代表 SODA 持久化了該事件。未核准設備的資料仍可能進入隔離區。站點綁定與 MES 過站要另外核對。

## 更新偏好

從主視窗或系統匣開啟「軟體更新」。預設只在手動按下按鈕時聯網。

- 選擇通知，啟動後約 15 至 60 秒檢查一次，持續執行時每 6 小時檢查。切換偏好時也會立即檢查。
- 一般權限執行且安裝於目前使用者預設路徑時，可選背景下載。上線時正常收碼。確認已下載後，從系統匣選「結束程式」才會安裝，之後自行啟動。按 X 僅隱藏視窗。若未下載完成便結束，下次啟動重新檢查。
- 要立即更新，先儲存設定，停止收集、模擬及同步。按「更新並重開」後確認，程式會重新檢查版本並驗證安裝檔。重開後自行啟動收集。
- 所有使用者、自訂路徑、系統管理員執行時僅支援檢查和通知。由 IT 安裝同範圍新版，不會自動提升權限。
- 無外網的電腦可維持手動模式，由 IT 傳入已核對的安裝檔。更新需要能經 HTTPS 連到 raw.githubusercontent.com、github.com 及其發行資產主機。此功能與 SODA 的 MQTT/HTTPS 設備註冊連線分開。

## 信任、復原與發布

客戶端只接受指定 GitHub 專案 stable-updates 分支 updates/stable.json 的三段數字版本、大小及 SHA-256。安裝網址由版本推導，拒絕降版、超出 256 MiB 的套件、任意主機、損毀或不完整檔案。安裝前再核對一次。權限信任範圍含 GitHub 倉庫寫入者、TLS 信任鏈與本機登入帳號。未提供獨立 Authenticode 簽章。建議限制發布分支的寫入者，導入簽章後再擴大無人值守部署。

若更新未完成，先查 %LOCALAPPDATA%\\HF811Collector\\updates\\install.log，確認是否還有其他 Collector 視窗或 CLI 程序。保留資料與原始備份，確認資料庫相容再手動重裝原版。此版沒有自動回滾、遠端強制重啟或依站點灰度發布。

維護者從 release/windows 分支維護 release/approved.json 與 release/notes.md。填寫實際 Windows Build、接收端、舊版升級及 SODA 回執測試的 run ID、對應 commit、大小與雜湊後推送。發布工作會核對成功狀態、步驟、原始碼與安裝檔一致，重用測試過的安裝檔。先發布至 Releases，重新下載核對後才更新 stable-updates。後續版本要一併調整升級基準及對應的驗證工作。只推功能分支不會發布。
