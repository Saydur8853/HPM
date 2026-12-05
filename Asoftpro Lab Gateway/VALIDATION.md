# Version 0.2.2 validation - 2026-12-05

A live packet capture from the configured BS-240 showed direct STX/numbered standard-checksum frames without ENQ. Both captured frame checksums were verified (4F and A4). Their O-3 barcodes, R-2 names, R-3 primary values and R-11 completion times established the local 1394-97/PR mapping. The old receiver rejected direct STX; the generic parser would also have selected the wrong sample ID, common F test code and composite result text. Version 0.2.2 accepts this profile, retains QC-labelled samples without patient rows, and keeps checksum/sequence/durable-write protection. All 75 tests passed with no skips, including isolated PostgreSQL TCP tests for direct STX, committed result fields before ACK and duplicate/QC handling. The packet capture contained no result payload from MAGLUMI or BC-760 during that window; their result upload paths remain unconfirmed. Other chemistry QC/calibration formats remain unqualified.


Live BS-240 verification after installing 0.2.2: on 2026-12-05 at 17:58 Asia/Dhaka, barcode 123 produced nine saved results with distinct analyzer test names and primary numeric values. ALT 17.755694 U/L, Urea 19.396779 mg/dL and analyzer completion times were checked in the local database. Captured outgoing 06 ACKs followed the accepted direct-STX frames. QC-labelled uploads were stored as QC without patient rows. Manual re-uploads with changed analyzer header timestamps/record counters are distinct raw messages; exact frame retransmission suppression does not imply clinical result identity matching.

Subsequent live checks on the same day confirmed three received BC-760 messages with stored results by 18:28 and a received MAGLUMI 800 TSH II result by 19:40 (Asia/Dhaka). MAGLUMI's local gateway setting was corrected from StandardChecksum to MaglumiLegacy to match the analyzer's disabled Checksum Check; Automatic Downloading was disabled while Automatic Uploading remained enabled. These local encrypted configuration changes are not repository files. Manual result capture is now confirmed for all three analyzers. Automatic upload of newly completed samples, broader patient/QC identification and clinical result qualification remain separate acceptance checks. Credentials, packet captures, local configuration and database contents are not part of this release's source changes.

# Version 0.2.1 validation - 2026-12-05

All 71 Gateway tests passed with no skips, including isolated PostgreSQL integration tests using PostgreSQL 18 binaries. New BS-240 tests cover ASTM ENQ/ACK, byte fragmentation, checksum rejection and retry, intermediate-frame staging, lost ACK retransmission, incomplete messages, failed persistence and continued HL7 support. A real TCP loopback test uses an unchanged legacy BS-240 configuration, checks committed ASTM sample/test/value rows before ACK, and checks duplicate suppression across reconnects. No installed service or hospital database was changed. BS-240 ASTM fields and patient/QC differentiation still require comparison against a real analyzer message; synthetic fixtures establish transport behavior only.

# Validation — updated 2026-12-04

Version 0.2.0 adds authenticated, optional HPM REST synchronization. The full Gateway suite passed 66 tests with no skips, including ten isolated PostgreSQL integration tests. After refining first-acknowledged-delivery destination binding, all ten sync-specific tests passed again. HPM's 22 gateway tests passed, including an actual HTTP endpoint and migrations against a unique disposable SQL Server database, patient/order matching and audit-failure rollback. Another 24 existing workflow/model regression tests passed. Tests never use installed hospital databases.

The SQL integration fixture inserts its catalogue service using legacy columns because a fresh HPM bootstrap has pre-existing Service discount-column drift. The gateway-only migration deliberately leaves unrelated schema issues unchanged. The test proves gateway ingestion and result workflow against existing catalogue records, not every fresh-install catalogue operation.

Release builds of the Gateway and HPM succeeded. Gateway build has zero warnings/errors; HPM retains existing warnings in unrelated code. The new HPM Sync settings window was rendered and visually checked at compact size; the form scrolls while save/cancel remain visible. Setup and incoming-result pages use scoped responsive app styles. Actual Windows service upgrade/save, live HTTPS destination credentials, destination browser/DPI behavior and analyzer result/barcode comparison still require rollout checks. No live HPM URL/token was configured and no installed service was changed. See `HPM_INTEGRATION.md` in the release folder or `../deployment/LAB_GATEWAY.md` in the repository for deployment and operating instructions.

The older collection-only validation notes below describe their respective versions; their cloud-sync limitations are superseded by 0.2.0.

- Release build: zero warnings and errors.
- Version 0.1.4: 43 automated tests passed, including seven integration tests against isolated PostgreSQL 17.12 portable clusters. No tests were skipped in the full run.
- Live subprocess stdout/stderr arrives before command completion; command exit/failure codes are captured. Registered credentials, generated/SQL-escaped secrets and generic password assignments are redacted. Actual database provisioning logs were checked for credential leakage.
- Parameterized per-device queries were checked: MAGLUMI results did not appear for BS-240.
- The portal now has a Connections tab and six separate, clickable device tabs, with shared result/message controls scoped by device ID. MAGLUMI, BS-240 and BC-760 have connection drivers. Setup has a live command log; status cards and permanent explanatory banners have been removed.
- Actual PostgreSQL protocol detection, dedicated database/user creation in an existing server, safe reuse, password preservation and refusal of an unrelated database were tested. An unrelated TCP service and a closed port were not accepted as PostgreSQL.
- Setup now shows only database name, username, password and confirmation. Existing independent servers require their administrator password; new Gateway-managed servers do not. Device configuration has its own separate window and does not provision PostgreSQL.
- Deferred device setup accepts empty device endpoints while still enforcing database configuration. Partially entered device endpoints are rejected, and existing configured endpoints remain compatible.
- The unconfigured background service reported `Not configured` without binding a TCP listener, even when its nominal device port was already occupied. It did not create any result rows.
- Actual TCP loopback upload tested with arbitrary 7-byte fragments, database commit before result ACK, reconnect and exact-message retransmission.
- Ten concurrent copies of one message produced exactly one raw message and one result.
- Rejected messages were retained without partial result rows; intermediate checksum frames were durably stored.
- Legacy and checksum framing, ETB continuation, individual ETX record frames, lost-ACK frame retransmissions, invalid checksums, incomplete envelopes and size limits tested.
- The self-contained release EXE launched and rendered the portal successfully without an installed gateway configuration. The setup wizard and portal were visually inspected.
- The bundled PostgreSQL installer matched its pinned official SHA-256. Tests used a portable cluster; no gateway or PostgreSQL Windows service was installed on the development PC.

Additional version 0.1.4 checks:

- Concurrent real TCP loopback uploads to three listeners: legacy MAGLUMI, HL7/MLLP BS-240 and Mindray-checksum ASTM BC-760. Each acknowledgment followed the corresponding database commit; each device retained only its own results.
- Fragmented MLLP messages, multiple messages in a connection, correlated HL7 ACK, exact retransmission suppression and absent ACK on failed durable writes.
- UTF-8 BC-760 patient text survived frame reassembly and database storage. Intermediate frames were retained before ACK.
- Published Mindray ASTM frame checksum examples checked independently of the test frame generator. ETB/ETX excluded for BC-760; MAGLUMI checksum behavior preserved.
- Native QC, common-sample QC marker and chemistry calibration/QC messages produced no patient result rows. Histogram/instrument metadata stayed in raw storage.
- Idempotent schema upgrade, legacy configuration round-trip, separate device endpoints and duplicate listener rejection checked.
- Connection forms for BS-240 and BC-760 rendered and visually inspected.

BS-240 compatibility remains provisional: the photo shows HL7, but the provided chemistry manual is for BS-430. No real analyzer was connected. LabXpert 20.0 is the BC-760 profile shown in the updated photo; alternate 6800/6000 profiles are not implemented.

One parallel publish/test run exhausted Windows shared-memory resources in a temporary PostgreSQL cluster. The isolated test cluster was stopped, its test configuration reduced to 16 MB shared buffers/20 connections, and the full suite passed. Application/database durability settings were not relaxed.

Still requires destination qualification: first-time elevated PostgreSQL installation, existing-instance setup and repair, Windows service registration/reboot behavior, desktop/tray reopening and actual MAGLUMI, BC-760 and BS-240 network/framing/result comparison. The setup installer has not been executed on the mother PC. This build does not implement clinical approval, patient/order matching, cloud sync or report publishing.

Version 0.1.5 update fix: two regression tests cover an installed application held open with an exclusive file lock, actionable recovery text, preservation of the old file, successful replacement after unlocking, same-directory repair and copying only Gateway binaries. Database and device-driver code is unchanged from the full 43-test v0.1.4 run. The 38 non-PostgreSQL tests pass for v0.1.5. The exact remote IOException cannot be confirmed without its native error code; the reported failure stage is application copy.

Version 0.1.6: all 46 tests passed, including seven isolated PostgreSQL integration tests, with no skips. Reproduced Npgsql loading a SQL CASE status projection as a read-only DataColumn; applying unconfigured-device display status now succeeds without changing the database. A separate regression covers configured MAGLUMI status preservation and the unconfigured BS-240/BC-760 states. Portal refresh failures after a successful database query no longer label the database unavailable unless a PostgreSQL connection/query exception occurs. No schema or driver changes in this fix.

Version 0.1.7: added the assembly version at the bottom-right of the portal and explicit selected-tab highlighting for device tabs and Results/Messages. Tab text styling is scoped to the header so the content retains its normal foreground and font weight. Connections and MAGLUMI preview renders were visually checked. Debug build completed with zero warnings/errors; 39 automated tests passed and seven PostgreSQL integration tests were skipped because the portable PostgreSQL test environment was not configured for this run. The self-contained Windows x64 EXE was republished. No database, receiver, or device-driver changes were made; actual analyzer operation and display scaling on the destination PC were not tested.

Version 0.1.8 usability fixes:

- Search and inclusive local received-date filters, independent Results/Messages pages of 100 rows, totals and Previous/Next/Latest controls. PostgreSQL queries always scope the device and parameterize user input. Snapshot anchors keep older pages stable while new records arrive. Schema initialization adds device/history indexes (schema version 3).
- Existing DataRow/DataView objects are retained during refresh, preserving selection and sorting. Selecting a row, filtering, or browsing older pages pauses live updates; Latest resumes them. Filter revisions reject outdated query responses; user refresh requests during another load are queued. Failed refreshes mark retained rows as possibly outdated.
- Connection settings keep the portal process open. Save, Back and closing the editor return to it; the portal reloads connection configuration after the editor exits. A directly launched editor reopens/signals the portal when closed.
- Windows fit their monitor work area. Smaller windows scroll setup/connection fields and the device panel; history grids remain height-bounded for virtualization. Normal and 700 x 520 previews were visually checked. Published EXE preview rendering also succeeded.
- All 56 automated tests passed, including eight isolated PostgreSQL integration tests and WPF tests for selection retention, bounded grids with 100 rows, and closing the connection editor without saving. No tests skipped. Debug build: zero warnings/errors. The self-contained Windows x64 EXE was republished. Actual analyzer hardware, destination-PC DPI changes, and the full elevated connection-save workflow were not exercised.
