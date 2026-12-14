# SMT collector migration and independent NAS receipts

This increment joins hardware acquisition and durable raw-event delivery. It does not
reimplement the legacy MES head-station/pass rules, generate BoardPass events, pair
upper/lower scans into boards, or claim a production deployment has been completed.

## Import the legacy INI

Use the desktop **設定 → 匯入舊 SMT 設備設定** entry to inspect the source and save a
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
