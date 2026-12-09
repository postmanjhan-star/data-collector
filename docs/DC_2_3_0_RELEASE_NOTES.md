# Data Collector 2.3.0 — integration review release notes

Date: 2026-12-09 (Asia/Taipei). Status: integration-test candidate; not factory production approved.

## Changes
- Enrollment through SODA; environment-scoped DPAPI credentials. Legacy unscoped passwords are no longer used as fallback; explicitly re-enter the correct environment password or enroll again. Preserve the existing SQLite databases and installation UUID.
- Validate returned environment, MQTT TLS, topic root, UUID, username and connection profile before persisting.
- Enrollment and manual settings restore the previous encrypted credential when saving settings fails; this is compensating rollback, not an atomic crash-safe transaction across files.
- Disable connection diagnostics while collection is running; serialize probe and collector through a named mutex. Do not treat historical ACK as a current successful probe.
- Separate manual MQTT configuration and enrollment UI actions. Keep hostname/chain checks for custom CA TLS.
- Version updated to 2.3.0 in project and installer.

## Verified build
Source commit: f9ab00e6dec4628cae39fcf98e42c28b576eccba
Windows CI #76: https://github.com/postmanjhan-star/data-collector/actions/runs/48219836608
Installer artifact: https://github.com/postmanjhan-star/data-collector/actions/runs/48219836608/artifacts/16244888840
EXE SHA-256: 04CAF0274719363450F3D0AD708B590A62CD4043809C5F4B3BA26435309A9061
Windows build, self-tests, enrollment/DPAPI, TLS, WinForms layout, Receiver API integration, Linux Receiver container and both installer scope tests passed in CI.

## Remaining gates
- Real company broker/SODA/Windows scan-and-ACK acceptance, scanner hardware and environment isolation.
- Verify independently obtained CA fingerprint, expiry/rotation and Windows trust. Returned fingerprint metadata is not itself a cryptographic pin; explicit trust must be established separately.
- Review crash recovery between settings and DPAPI writes before broad rollout.
- Stop current Collector and back up configuration, installation identity and SQLite before installing. Re-enroll in the test environment only. Preserve old installation and outbox until acceptance.
- Do not merge or promote production without authorization.

Review PR: https://github.com/postmanjhan-star/data-collector/pull/3
