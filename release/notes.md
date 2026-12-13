## 產線資料採集 2.5.0

- 概覽可開啟設備監視，核對上掃、下掃、連線狀態與最後收碼時間。設備管理自動更新 USB／COM 候選，拔除後不會把選取切換到其他設備。
- SODA 管理模式會先檢查整台收集器的 33 台設備上限，分開顯示設備偵測和伺服器入庫回執。
- 新增「軟體更新」。預設手動檢查。一般權限、僅目前使用者、預設安裝路徑可選擇在系統匣結束後安裝新版。所有使用者安裝請由 IT 升級。
- 升級前請備份設定與 SQLite，結束程式後沿用原 Windows 帳號、路徑與安裝範圍。從 2.4.1 起首次升級須執行安裝檔。此版本未使用 Authenticode 簽章。

[Windows 安裝測試](https://github.com/postmanjhan-star/data-collector/actions/runs/49116345689) · [2.4.1 覆蓋升級與模擬資料](https://github.com/postmanjhan-star/data-collector/actions/runs/49116931244) · [SODA 回執驗證](https://github.com/postmanjhan-star/data-collector/actions/runs/49117127458)

採分段測試。SODA Worker 在隔離環境處理合成掃碼資料，Windows Actions 核對原 SQLite 及回執。實體掃描、公司 EMQX、正式 MES 過站需在現場驗收。
