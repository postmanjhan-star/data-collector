# Data Collector 2.4.1 — dual COM hotfix

- Stop collection before editing. Choose COM3 in candidate list and click 新增 / 綁定候選; choose COM4 and repeat. A populated row is never silently reused. Selecting a bound candidate selects the existing row. An empty draft may be filled.
- Set separate DeviceId and Role (top/bottom) only after physically verifying scan direction. One registered collector identity remains unchanged. Edit Host explicitly if a physical device is replaced. Confirm serial parameters and framing with hardware. Apply settings and save on the main screen.
- Candidate actions use native Windows buttons with fixed layout instead of AutoSize + Fill. Role has an exclusive dropdown. Grid displays Chinese role labels.
- Existing config, credentials, SQLite, TLS, AppId and MQTT contract remain unchanged. Back up local data, stop collector, install using same account and scope. Do not send test scans to production. Test COM3/COM4 separately and concurrently; identical barcode on different device IDs must be independent. Verify MQTT source/role and SODA subscription. HTTPS enrollment still requires a working trusted 443 endpoint.
- Automated model regression covers no overwrite, idempotent binding, empty draft, duplicate endpoint rejection, and two COM profile round-trip. Physical serial and field DPI validation remain required.
