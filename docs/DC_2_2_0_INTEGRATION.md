# DC 2.2.0 integration candidate
Source base: fix/dc-ux-002-navigation (42e6812d), managed contract from feature/ec-001-managed-edge (ce232ec5).
This is a selective reconciliation, not an automatic merge. Older MQTT Shadow and edge-v2 features are already present in their respective descendant branches. USB uses the managed branch Raw Input implementation; advanced TCP/COM profiles keep the UX branch implementation. The separate historical USB config schema has not been migrated and must not be assumed compatible.

## Configuration
- Existing legacy configuration without an Edge object retains its original data path and old HTTPS/MQTT Shadow behavior; v2/v3 Edge JSON retains its existing derived database suffix.
- Settings -> advanced TCP/COM list remains the source for these scanners. Server Sync -> SODA v3 / USB Settings configures the Edge mode, per-installation account, MQTT TLS, and USB HID candidates. When the advanced list is populated, it replaces the primary TCP input and Edge additional devices are HID only.
- Enable test mode, MQTT and SODA managed v3; configure the verified broker hostname, port, per-environment username/password and factory/collector prefix. Copy installation UUID for SODA ACL provisioning. Test Broker connection does not prove application ACK or database commit.
- Existing production configuration must not receive simulated events. Test mode disables old HTTP/Shadow sync and uses a different SQLite file. Edge production mode disallows simulator. Before switching transport or environment, reconcile pending data; data is not auto-imported. Backup current profile and SQLite before upgrade.
- Maintenance backup resolves the active Edge store; Edge production clear is refused. Factory reset preserves scan databases and installation UUID but clears both stored credentials.

## Test gates
Windows workflow builds self-contained .NET 10 x64 console and desktop, runs existing scanner/SQLite/HTTP/GUI/installer tests and new EdgeIntegrationSelfTest plus original EdgeSelfTest and ManagedProtocol.SelfTest. Only a successful Windows workflow can publish a verified installer artifact. Actual company EMQX/SODA end-to-end, USB unplug/replug and production canary remain required site acceptance; GitHub runner does not have access to the private factory network.
