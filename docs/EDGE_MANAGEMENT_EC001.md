# EC-001: Edge inventory (additive contract)

Base: feature/edge-collector-v2. Keep existing scan, heartbeat, status and PUBACK behavior unchanged. No production enablement.

On successful MQTT connect publish retained QoS 1 `factory/collector/{test|production}/{collector_id}/inventory`. Payload: `{"schema_version":1,"collector_id":"ICUBE-PC01","environment":"test","agent_version":"1.0.0.0","devices":[{"device_id":"TOP","role":"top","kind":"tcp-connect"}]}`.

This is a configured inventory, not a physical health report; no barcode, endpoint, credentials or host data. Existing status and heartbeat refer to the agent only. The SODA registry must validate topic/payload identity, treat retained inventory as discovery only, keep test/production separate and require operator approval before production routing. ACL must permit the agent's own inventory topic. Verify on test broker: connect, inspect inventory, reconnect with changed profiles, check retained update, stop and observe LWT. Existing scan delivery is still broker-confirmed only; durable SODA ACK, device health, enrollment, station mapping and remote configuration are separate work. Do not use this increment to authorize MES operations.
