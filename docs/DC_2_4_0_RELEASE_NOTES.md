# 2.4.0 UX candidate

- Separate MQTT and legacy server configuration; one scanner editor for HID/TCP/COM.
- Explicit device migration: TCP/COM use full ScannerProfiles (role, trigger, peer restriction, serial framing/baud/parity). HID stays on Raw Input adapter; existing settings are read without mutation until save. Non-loopback TCP listen requires expected peer IP. Existing DB path, UUID and credentials retained; enabling Edge from non-Edge explicitly changes DB family.
- Portable version 2 scanner profile supports full advanced parameters; local HID/COM endpoints are stripped for rebinding. Server profiles exclude credentials.
- Temporary 30-second Code39 HID challenge with source detection and explicit confirmation; no scan storage or upload. Hardware must support the barcode/suffix and reading screen or matching printed code.
- Five-stage setup wizard (environment, devices, SODA enrollment/manual profile, HTTPS/TLS/MQTT/ACL diagnostics, atomic save/optional start). No synthetic production scan; verify real ACK in test environment after startup. Enrollment consumes server-side code before final local commit.
- Physical hardware/SODA validation remains required before production rollout.
