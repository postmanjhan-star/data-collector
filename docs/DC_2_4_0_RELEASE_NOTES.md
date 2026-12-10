# 2.4.0 UX candidate

- Separate scanner and MQTT settings surfaces; legacy background sync hidden by default unless active.
- Versioned, non-secret server and additional-scanner JSON templates; HID/COM require local re-binding. Existing enrollment and credentials remain local.
- No changes to managed MQTT contract, runtime database paths or ACK processing.
- Requires Windows CI and physical production-equipment acceptance before deployment.
- Legacy primary TCP and advanced scanner profiles remain separate for compatibility; scan-to-bind wizard not yet implemented.
