# Asoftpro Lab Gateway

Standalone Windows desktop gateway for the hospital mother PC. Local collection runs independently of HPM.Web. Version 0.6.0 adds a DICOM receiver for ultrasound / X-ray pictures. Version 0.5.0 adds BS-240 order download (host query). Version 0.4.0 adds MAGLUMI 800 order download. Version 0.2.3 adds persistent local diagnostics and a Logs tab. Version 0.2.2 fixes the captured BS-240 direct-STX TCP profile and result fields; version 0.2.1 adds BS-240 ASTM 1394 protocol detection; version 0.2.0 adds optional authenticated REST delivery to the accompanying HPM integration.

This release implements PostgreSQL setup, an automatic Windows receiver service, a tray/desktop portal, MAGLUMI 800 ASTM, BC-760 Mindray ASTM and BS-240 ASTM 1394 and HL7/MLLP TCP receivers, local raw-message/result storage and duplicate suppression. All six device tabs can be opened; MAGLUMI, BS-240 and BC-760 have connection drivers.

**Sync sends results to the HPM incoming-results inbox. Staff review and import mapped results as unverified, then use the existing report verification workflow. Actual analyzer/sample-barcode compatibility and result comparison still require qualification on the destination PC.**

## Logs and troubleshooting (0.2.3)

Open **Logs** to inspect retained events by time, level, device, source and event code. Select a row for **What happened**, **Details** and **What to do**; **Copy details** copies the selected entry for support. Device/level/search filters apply when you click **Search / Refresh**. The tab refreshes every five seconds and shows the latest 500 matching entries. Compact windows scroll to keep all controls and details accessible.

Logs are saved as JSON lines under `%ProgramData%\Asoftpro\Lab Gateway\Logs`, independently of PostgreSQL. Database outages do not prevent reading existing logs. The service and portal use separate append files; setup gives the operating account access only to this diagnostics subfolder. Files rotate at approximately 4 MB and are cleaned up after 30 days or when the retained total reaches approximately 64 MB. Identical events from the same source/device are limited to once per minute. Errors remain visible after reconnects, service restarts and closing/reopening the portal. Previous software versions did not retain these diagnostics, so earlier faults cannot be reconstructed automatically.

Events cover service startup/shutdown, listener failures, rejected source IPs, TCP connections, disconnects without data, incomplete messages, protocol timeouts, rejected ASTM checksums/sequences, message parsing/review, setup/settings failures, portal refresh failures and HPM delivery errors. `TCP_CONNECTED` means only a socket was accepted. `NO_DATA` means that connection closed without transmitting application bytes. `FRAME_REJECTED` identifies checksum/sequence/framing trouble; `MESSAGE_REVIEW` points to the device Messages tab. `MESSAGE_SAVED` records capture status/count, not clinical approval. Raw result messages, patient/sample values, database passwords and API tokens are not written to this diagnostic log. Original analyzer payloads remain in the existing Messages view. Repeated uploads with changed analyzer identifiers remain subject to the existing result-matching workflow.

## Connect to HPM (0.2.0)

1. Deploy the accompanying HPM changes and gateway-only EF migration. See [HPM integration and rollout](../deployment/LAB_GATEWAY.md).
2. In HPM open `/diagnostic/gateway-setup` as Administrator, register the lab PC and copy its one-time token and Gateway ID.
3. Update the installed Gateway using `--setup` as described below. Open **HPM Sync → HPM Sync settings**, enter the HTTPS HPM base URL, Gateway ID and API token, enable sync, then save. This restarts the receiver briefly; device settings and stored results are preserved. Credentials remain in the existing ACL-protected, DPAPI-encrypted configuration.
4. With the specimen-workflow HPM migration deployed, allocate a tube under **Sample Collection → Specimen tubes**, record collection and laboratory receipt, and scan its complete numeric barcode as the analyzer sample ID. Current tube barcodes are 10-digit running numbers (1000000001, 1000000002 …). Older numeric tube barcodes have 12 digits. See [specimen rollout](../deployment/LAB_SPECIMEN_ROLLOUT.md). Earlier HPM builds use `SMP-{MemoID}-{ServiceID}`; legacy import remains available only for orders without numeric tube assignments. Patient ID alone and bill receipt QR codes are not sample identifiers.
5. Use the analyzer codes shown in Gateway Results to configure HPM test/parameter mappings, including exact matching units. Open the order in HPM **Pathology Results** to load matching machine results into the report draft. Check completeness before verification.

Sync is disabled by default. Enabling it also sends old unsent results; these remain subject to HPM review. The Windows service retains pending records across restarts and network failures. Event IDs remain stable through retries; HPM acknowledges only committed inbox records. **Sent to HPM inbox** is a delivery status, not clinical approval. Authentication, redirect, server and receipt failures preserve unsent records. Permanent HTTP 400/409/413 responses and oversized/invalid fields are retained for sync review; raw records are never deleted. The HPM Sync tab shows worker activity and pending/sent/review counts. When a field-limit/protocol issue causes a blocked record, correct the driver first and have an administrator reconcile/resubmit the original result with its existing event ID; the portal does not silently edit or resend blocked clinical data.

The first acknowledged delivery binds the local database to the configured Gateway ID and API URL. Token replacement works without rebinding. Use a separate gateway database for another hospital; changing the destination cannot silently send an old hospital's backlog elsewhere. No order-download/query interface is added in this release.

## Run on the mother PC

The portal shows its version in the bottom-right corner. Device and Results/Messages tabs highlight the current selection. Use **Search**, **From**, and **To** to find older records by received date, using the mother PC's local time; results and messages have independent pages of 100 rows. **Previous/Next** keep a fixed snapshot while browsing. Selecting a row or applying filters pauses live updates; **Latest** returns to page 1 and resumes updates. The header **Refresh** refreshes the current snapshot. Connection settings open separately while the portal stays open; **Back to Gateway** or closing the editor returns to the portal. Smaller windows provide scrolling for fields and grids.

1. Copy `dist/win-x64` to the mother PC. Start `Asoftpro Lab Gateway.exe` from that folder. The release is self-contained; a separate .NET installation is not required.
2. First setup requests Windows administrator permission. Use the same Windows account that will operate the portal. Service installation, PostgreSQL installation and firewall configuration require this permission; ordinary portal launches do not.
3. Setup detects PostgreSQL automatically. It reuses the Gateway-managed server, a registered Windows PostgreSQL installation, a previously saved connection, or a responding PostgreSQL server on the default local port. If none is found, it installs a dedicated local server on an available port. No mode, host or port selection is shown. An unrelated process occupying port 5432 is not treated as PostgreSQL.
4. Choose the database name, dedicated database username, password and confirmation. Names use lowercase letters, numbers and underscores. Passwords require at least 12 characters. Existing roles are not silently given a new password; existing unrelated databases are refused.
5. If an existing independent PostgreSQL installation is found, a password field appears for its administrator. This permission is required to create a new database/user; Windows administrator access does not bypass PostgreSQL authentication. The username defaults to the registered superuser or `postgres`; expand **Use a different administrator** only if necessary. Existing credentials and databases are not reset. Custom portable clusters on non-default ports without registry entries need separate support; detection does not scan arbitrary local ports.
6. Click **Install and start**. Setup provisions PostgreSQL/tables, installs the automatic background service, creates the desktop icon and registers the tray portal for Windows login. New installations have no configured device, no device listener and no inbound device allow rule. No analyzer, switch or lab IP is required. Existing device settings are preserved during repair.
7. When the lab PCs are ready, use the portal's **Connection settings**. This is now a separate window with no database setup or administrator database password. Open the relevant device tab, click Connection, enable it, enter both lab IPv4 addresses and its listener port, and save. Start with **MAGLUMI legacy** framing unless the actual transmission requires checksum frames. Disabling the connection removes its device allow rule without deleting results.

The **Setup log** box shows the actual external commands, their streamed stdout/stderr and exit codes while installation runs. SQL and Windows service/file/registry operations are also listed. Database passwords, administrator passwords, SQL-escaped credentials and generated service credentials are redacted. The log stays on screen on failure and is not written to a plaintext log file.

If the signed-in Windows user is a standard account and UAC uses another administrator's credentials, the shortcut, portal access and login entry belong to that administrator. For this release, install and operate with the intended Windows account using its own administrator elevation.

Automatic PostgreSQL installation downloads the pinned EnterpriseDB PostgreSQL **17.12-2 x64** installer and checks its pinned SHA-256 before execution. For offline setup, retain the matching installer in `prerequisites` next to the EXE. The installer is run with a protected temporary option file; database passwords are not passed in process arguments. Setup does not disable Windows Firewall or enable internet connection sharing.

## MAGLUMI settings

| Setting | Value |
| --- | --- |
| Protocol | ASTM (TCP/IP) |
| Socket IP | Mother PC lab adapter IPv4 |
| Socket port | Same as gateway listener, normally 2001 |
| Automatic Uploading | Enabled after controlled connection testing |
| Automatic Downloading | Enabled for order download (0.4.0); Sample ID mode, so the query carries the tube barcode |
| Auto Upload Control Data | Disabled for the initial patient-result rollout |
| Checksum Check | Disabled for MAGLUMI legacy; enabled only with matching standard checksum framing |

Preserve the analyzer/host IDs already in use until qualification. Record all current analyzer settings before changing them. The first connection test must establish that this software version acts as a TCP client to the mother PC; alternative behavior requires an adapter change. No device settings are changed by this application.

The gateway acknowledges the legacy ENQ and STX, commits the complete STX...ETX message before its result ACK, and acknowledges EOT as shown in the supplied manual. The standard decoder validates frame sequence and checksum, handles ETB continuation/ETX record frames and exact retransmissions, and stores intermediate frames before ACK. TCP fragments are buffered. Active transmissions have a 30-second read timeout and a 1 MiB message limit. Incomplete sessions are not promoted to results; the analyzer must resend them. Intermediate standard frames remain in `frame_receipts` for investigation and are not automatically replayed after a restart.

### Order download (0.4.0)

When MAGLUMI reads a tube barcode it asks the host which tests to run (`Q|1|<barcode>^^…||ALL||||||||O`). After its EOT the gateway asks HPM (`POST /api/lab-gateway/orders`, 2.5 s) and answers on the same connection in the legacy exchange: ENQ, STX, `H|…`, `P|1`, one `O|n|<echoed specimen field>||^^^<code>|R` per test, `L|1|N`, ETX, EOT, each answered by ACK. With nothing to run it sends ENQ then EOT, as the Host Interface Manual asks.

- HPM answers with the analyzer codes mapped to the tube's tests for this gateway and device (the same codes MAGLUMI sends with results). It follows the import rules: the tube must be received in the lab and not rejected or replaced, the test still on the bill and not returned, the report not completed or verified. Codes over 10 characters are left out.
- Only the barcode goes to the analyzer; no patient name.
- Every minute the gateway keeps HPM's worklist of tubes received in the last 2 days (`POST /api/lab-gateway/orders/worklist`, table `order_cache`). If HPM is slow or unreachable the answer comes from it; otherwise ENQ, EOT.
- Each query is kept in `order_queries` and logged as ORDER_SENT, ORDER_NONE (with HPM's reason) or ORDER_NOT_DELIVERED.
- Needs HPM Sync enabled and MAGLUMI legacy framing. If the analyzer starts sending at the same moment, it goes first (ASTM contention).

An acknowledgement means the message was durably captured, **not** that a result was clinically approved. Malformed/unmatched messages are retained for review. `Q` query records do not create results. Non-ASCII wire bytes are preserved byte-for-byte through Latin-1 storage; field encoding must be confirmed if the analyzer sends localized patient text.

## BS-240 order download (0.5.0)

With LIS **Bidirectional** communication on (ASTM 1394), the BS-240 asks the host which tests a tube needs when it reads the barcode, as in the ASTM part of the Mindray LIS manual (record Q, sections 2.3.2 and 2.3.3):

- Query: `H|…|RQ|1394-97|…`, `Q|1|^<tube barcode>||||||||||O`, `L|1|N`. A query with `A` in Q-13 withdraws the question and gets no answer. A query without a barcode (by sample number or time range) gets "no information".
- After the analyzer's EOT the gateway asks HPM (`POST /api/lab-gateway/orders`, device `BS240`, 2.5 s), or the worklist kept on this PC, and answers in standard checksum frames: ENQ, one frame per record (a record over 240 characters continues in ETB frames), each answered by ACK (a NAK resends the frame, up to six times), then EOT.
- With tests: `H|\^&|||Asoftpro^^|||||||SA|1394-97|…`, `P|1` with every field empty (no patient details go to the analyzer), `O|1||<tube barcode>|^<test name>^^\^<test name>^^|R|…` with O-26 `Q`, `L|1|N`. With nothing: `H|…|QA|1394-97|…`, `L|1|I`.
- The BS-240 here has no channel numbers set and names a test by its full assay name (for example `Creatinine (Sarcosine Oxidase Method)`). HPM sends back the names it maps for BS240, up to 60 characters; names with ASTM delimiters are left out.
- This BS-240 starts its own transmissions with STX and no ENQ. The query is complete at its L record; the gateway then waits up to 2 seconds for EOT before it answers.
- Every query is logged as ORDER_SENT, ORDER_NONE or ORDER_NOT_DELIVERED and kept in `order_queries`. The worklist (`order_cache`) is refreshed every minute while the BS-240 connection is configured and HPM Sync is on.

**Qualification:** the reply follows the manual; no BS-240 query has been captured from the real analyzer yet. Turn Bidirectional on, read one received HPM tube and check that its tests appear on the analyzer and ORDER_SENT in Logs before relying on it. If the analyzer does not take the tests, keep the query from Messages for the next driver change and turn Bidirectional off again; results keep coming either way.

## Ultrasound pictures over DICOM (0.6.0)

The **Ultrasound** tab is a DICOM Storage SCP (C-STORE, C-ECHO). The machine sends each picture to the mother PC; the gateway writes the file under `C:\ProgramData\Asoftpro\Lab Gateway\Dicom`, queues it in `dicom_images` and only then answers Success. A worker turns it into a JPEG (a clip gives its middle frame; baseline JPEG inside DICOM is sent as it is) and posts it to HPM (`POST /api/lab-gateway/images`, same Gateway ID, token and HPM Sync switch as results). Files already in HPM are deleted from the PC after 30 days.

- Connection settings: mother PC lab IP, the machine's IP, port **11112**, AE Title **ASOFTPRO** (changeable, up to 16 characters). A call from another IP or to another AE Title is refused and logged.
- On the machine: DICOM → Storage / Send server = mother PC lab IP, port 11112, AE Title ASOFTPRO. Press Verify / Echo. Uncompressed (Explicit or Implicit VR Little Endian) is preferred; baseline JPEG and RLE are accepted too.
- Matching: type the HPM bill number (for example `B00000123`) or the patient PID in **Patient ID** or **Accession Number** on the machine. HPM puts the picture on that bill's imaging test (the only one, or the only one of its kind: USG, X-ray, CT …). Anything it cannot place waits on the imaging report page under "Machine pictures to attach".
- Logs: DICOM_LISTENING, PICTURE_RECEIVED, AE_TITLE_REJECTED, PEER_REJECTED, PICTURE_NOT_SAVED, PICTURE_DELIVERY_FAILED.

**Qualification:** tested with generated pictures and a DICOM echo on this PC; no picture from the hospital's machine yet. Send one study and check it appears on the imaging report page before relying on it.

## Mindray device settings

Both Mindray PCs act as TCP clients. The gateway listens on the mother PC. Enter the mother PC lab IP and the same port in the analyzer software; enter the device PC source IP in the corresponding gateway connection window. The source TCP port on the device PC is assigned automatically and is not a second setting.

| Device | Gateway port (default) | Device communication settings |
| --- | --- | --- |
| BS-240 | 7118 | TCP/IP; ASTM 1394 or HL7 (automatically detected); Unidirectional, or Bidirectional for order download (0.5.0, ASTM only); Auto Connect to LIS; Retry after Disconnect; Send Complete Samples on, Send Incomplete Samples off |
| BC-760 | 5001 | Network Connection; ASTM; labXpert 20.0; labXpert as Server unchecked; Sample Direct Communication; all tests completed; 2-Way LIS/HIS Not enabled |

On BC-760, leave print bitmap, histogram, scattergram and 3D scattergram transmission off. Disable Auto transmit QC data for the first patient-result rollout. Do not enable QC transmission in common-sample format. Native QC messages and the documented QC-level marker (05001) are retained with QC status and do not produce patient result rows. Analysis results, instrument flags, test identifiers and original analyzer times are retained; patient/order matching and approval still remain pending.

BS-240 accepts ASTM 1394 (as shown in the December 5 analyzer photo) or HL7/MLLP, selected by the first ENQ, direct STX or MLLP start byte per TCP connection. ASTM uses numbered standard-checksum frames including ETX/ETB in the checksum, durable intermediate staging and H...L reassembly. The local BS-240 capture starts directly with STX, uses a standard checksum, and identifies its profile as 1394-97/PR. For that profile the barcode comes from O-3 (fallback O-2), the test name from the second R-2 component, the primary value from the first R-3 component and completion time from R-11. When no channel code is configured, the analyzer test name is used as the test code; the fourth component F is not a test code. QC-labelled barcodes such as M QC LEVEL 2 are retained as QC without patient rows. Other ASTM profiles use the existing parser. Disable QC uploads during qualification; other QC/calibration encodings remain unqualified. Compare received values and units with the analyzer before importing results. For HL7, the supplied chemistry manual is named BS-430. This build uses that manual's HL7 2.3.1 chemistry profile: barcode from OBR-2 (fallback sample ID OBR-3), channel number from OBX-3, test name from OBX-4. Real BS-240 wire data must confirm this profile. MLLP uses 0B ... 1C 0D. A correlated ACK^R01/MSA response follows the database transaction; invalid/unsupported chemistry messages are retained and rejected with AR where a valid header permits a response. Calibration/QC are kept outside patient results. Channel mappings in the device software must match the eventual HPM test mappings.

BC-760 follows the supplied BC-700-series manual's **labXpert ASTM** profile: ENQ/ACK, numbered 0?7 checksum frames, ETB continuations, ETX final frame and EOT. Its checksum excludes ETB/ETX (section 3.3.5, confirmed against the published Take Mode BC and Blood Mode 40 frame checksums). This differs from the MAGLUMI standard-checksum option. BC-760 text is decoded as UTF-8 after complete reassembly. R-record identifiers use the fourth component as the test code; graph and instrument metadata stay in the raw message rather than patient results. Native QC message types 00003/00004 and common-sample QC markers are excluded from patient results.

BC-760 Results shows the analyzer **Sample**, **Inp./outp. ID** and **HPM match ID** separately. Version 0.2.5 fills blank Inp./outp. IDs in stored BC-760 Results from their original ASTM messages when the corresponding patient record contains an ID. Since version 0.3.1 the tube barcode is read from whichever field holds it: a complete 10- or 12-digit HPM tube barcode in Inp./outp. ID is used as the HPM match ID; otherwise a tube barcode in Sample ID is delivered as the Sample. A sample with a tube barcode in neither field is delivered under its Sample ID. If two different possible HPM specimens appear in the two fields, the message is held for correction. To hold samples that have a tube barcode in neither field, open **BC-760 → Connection** and enable **Require an HPM tube barcode in Sample ID or Inp./outp. ID**. HPM accepts a complete tube barcode only when it exactly matches a tube already recorded in HPM. The Gateway retains invalid or conflicting IDs in Messages for correction.

To correct an earlier upload saved in Sample ID mode, confirm the original tube against the actual order and send that sample again from BC-760. Version 0.2.7 can queue a corrected delivery from an identical retransmission of the earlier message. It preserves the original event and deduplicates further identical retransmissions. Check **HPM match ID** on the new row and open that order in HPM **Pathology Results** to review the corrected delivery.

Version 0.2.8 can also queue the corrected delivery directly from **BC-760 → Messages**. Select the saved result message, scan the tube label into **Tube barcode**, then click **Queue using tube barcode**. The scanned barcode must match the tube barcode (Sample ID or Inp./outp. ID) in the saved message. The original analyzer sequence and previous deliveries remain in history.

All three receivers operate concurrently and retry independently. Each listener has its own source-IP firewall rule, heartbeat and device-scoped storage. Port conflicts on the same mother-PC IP are rejected before saving. Existing MAGLUMI configuration remains readable; schema changes add test name/source status without deleting existing results. Changing any connection restarts the shared receiver service, briefly interrupting all three connections; do this between uploads.

## Portal and startup

- **Connections:** six devices, connection status, last stored message and last result.
- **Device tabs:** ST-200 Aqua, Finecare Plus, BW-200, MAGLUMI 800, BS-240 and BC-760. Each opens its own results/messages panel and queries data only for that device.
- **Status dots and status card (0.3.2):** every device tab and the HPM Sync tab carry a dot: green = connected and receiving, amber = connected without a result yet or the analyzer PC is online but not connected, red = receiver stopped, lab IP missing or in conflict, analyzer PC not answering, or HPM refusing; grey = not configured. The device tab's card lists each check (lab IP, receiver port, analyzer on the network, connection time, last message/result, sending to HPM) with the next step. The receiver service runs its self-check every 15 seconds and stores it in the gateway database; the portal only reads it. The Connections tab shows the same colour and a "What to do" column.
- **Automatic recovery (0.3.2):** when the lab IP disappears (cable out, switch off, adapter down) the receiver closes the connection, waits for the IP and reopens the listener by itself within seconds of its return. Each gap without an analyzer connection of a minute or more is logged (OUTAGE_ENDED) and shown on the card with its times, so results finished in that window can be resent from the analyzer. Four or more reconnects within 10 minutes turn the device red (CONNECTION_FLAPPING: usually two PCs with the same lab IP or a loose cable). The tray warns once when a device turns red or stays unconnected for 2 minutes while its PC answers, and once when it is connected again. Setup and every Connection save turn off sleep/hibernation on AC power and Windows' power saving on the lab adapter; the self-check warns if sleep is back. The gateway is the listening side: an analyzer that never reconnects cannot be forced, only reported.
- **Results:** latest 500 stored values, including sample ID, test code, value, unit, range, flags and original analyzer timestamp; Mindray rows also show test name and source result status.
- **Messages:** latest 200 original ASTM/HL7 messages, parse status and rejection/query reason. Select a row to view its original payload.
- MAGLUMI, BS-240 and BC-760 each have a **Connection** button. ST-200, Finecare and BW-200 remain **Driver not configured**.
- The header shows database health and a refresh button. Status cards, permanent explanatory banners and cloud placeholders have been removed. Errors appear only when present.
- Closing the portal hides it to the notification area. Double-click the desktop icon or tray icon to reopen it. The tray menu can exit the portal without stopping the receiver.
- The receiver service and managed PostgreSQL start automatically at boot, including before login. The portal starts minimized to the tray when the setup account signs in. Actual restart behavior must be checked on the destination PC.
- A stale heartbeat is displayed as receiver offline; database failure clears previously displayed data rather than showing a false connected state.
- Each supported device's **Connection** button opens a separate elevated device window and restarts only the receiver. It does not provision, reinstall or restart PostgreSQL. Avoid reconfiguration during uploads.

The peer allowlist checks the source IPv4, followed by device-specific protocol validation. This identifies the expected PC but is **not cryptographic device authentication**. Keep the lab network isolated. The portal currently trusts the setup Windows account and does not offer a separate clinical user-login or approval workflow.

## Installed locations

| Item | Location |
| --- | --- |
| Application | `%ProgramFiles%\Asoftpro\Lab Gateway` |
| Configuration | `%ProgramData%\Asoftpro\Lab Gateway\gateway.dpapi` |
| Managed PostgreSQL data | `%ProgramData%\Asoftpro\Lab Gateway\PostgreSQL\data` |
| Managed PostgreSQL binaries | `%ProgramFiles%\Asoftpro\Lab Gateway\PostgreSQL` |
| Receiver service | `AsoftproLabGateway` |
| Managed database service | `AsoftproLabPostgres` |
| Startup entry | Setup account's `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` |

Passwords are encrypted with machine-scoped Windows DPAPI and protected filesystem permissions. The application role is not a PostgreSQL superuser. Managed PostgreSQL listens on loopback only. Existing PostgreSQL installation settings are not changed. The managed PostgreSQL superuser recovery password is stored in `postgres-admin.dpapi`; treat the whole data directory as sensitive. DPAPI files are machine-bound and are not a portable backup.

Database tables: `devices`, `raw_messages`, `results`, `frame_receipts`, `gateway_schema`, `hpm_sync_binding`, `hpm_sync_state`. Schema version 4 adds stable per-result event IDs, durable sync scheduling, delivery acknowledgements and errors. All devices share the common tables through `device_id`. Exact raw-message retransmissions are suppressed per device in a PostgreSQL transaction. A repeat with different wire content is preserved as a new result; HPM imports never overwrite existing values or verified reports.

Use PostgreSQL `pg_dump` in custom format for backups, storing backup files on a separate protected disk. Enter the chosen application database credentials interactively; do not put passwords in command arguments. Also maintain a UPS. Internet outages do not affect local capture; enabled HPM sync resumes automatically. Mother-PC/network outages still require analyzer retransmission.

## Build and checks

```powershell
dotnet build '.\Asoftpro.LabGateway.csproj' -c Release
dotnet test '.\Tests\Asoftpro.LabGateway.Tests.csproj' -c Release
.\publish.ps1
# Bundle the checksum-verified PostgreSQL installer for offline setup:
.\publish.ps1 -IncludePostgres
```

The optional PostgreSQL integration tests run a **new temporary portable cluster**, never the installed database:

```powershell
$env:GATEWAY_TEST_PG_BIN = 'C:\test-tools\pgsql\bin'
dotnet test '.\Tests\Asoftpro.LabGateway.Tests.csproj' -c Release
```

These test message parsing, missing sample IDs, complete envelopes, queries, fragmented legacy TCP reads, standard checksums/continuations/record frames, retransmission, frame-size limits, failed durable writes, real PostgreSQL transactions/concurrent deduplication, rejected-message retention and a real loopback TCP receiver with reconnects. GUI previews can be rendered without installing anything:

```powershell
& '.\dist\win-x64\Asoftpro Lab Gateway.exe' --render-preview 'C:\temp\gateway.png'
& '.\dist\win-x64\Asoftpro Lab Gateway.exe' --render-setup 'C:\temp\setup.png'
& '.\dist\win-x64\Asoftpro Lab Gateway.exe' --render-connection 'C:\temp\connection.png'
& '.\dist\win-x64\Asoftpro Lab Gateway.exe' --render-device 'C:\temp\maglumi.png' MAGLUMI800
```

## Destination acceptance checks

Before use, check automatic PostgreSQL installation on a clean Windows x64 PC, existing-instance setup, failed-setup repair, installer offline mode, shortcut reopening, receiver operation with the portal closed, and a full reboot. Verify the actual source IP/firewall and each analyzer's handshake/framing/checksum behavior with a controlled test sample. Compare every sample ID, test, value, unit, flag and completion time against the analyzer. Test resends and interrupted transmissions. Cloud sync and clinical verification are intentionally absent and must not be inferred from successful capture.

## References

- Supplied files in `../GOOD_HEALTH/Maglumi LIS Connection Reference Material`.
- `../GOOD_HEALTH/Communication protocol of BC-700 series.pdf`, chapters 1 and 3, sample/QC examples and Appendix C.
- `../GOOD_HEALTH/Lis Interface Manual Mindray BS-430.pdf`, HL7 interface sections and result examples; BS-240.jpeg and updated mindray_BC760.jpeg.
- [PostgreSQL Windows installers](https://www.postgresql.org/download/windows/)
- [EDB unattended installer options](https://www.enterprisedb.com/docs/supported-open-source/postgresql/installing/command_line_parameters/)
- [Pinned Windows installer checksum](https://get.enterprisedb.com/postgresql/postgresql-17.12-2-windows-x64.exe.sha256)
- [PostgreSQL server protocol detection](https://www.postgresql.org/docs/current/protocol-flow.html)

The EXE is currently unsigned. Windows may show an unknown-publisher prompt; production distribution should use the organization's code-signing certificate.

## Updating an existing installation

Extract the new ZIP into a separate folder and open **Asoftpro Lab Gateway.exe**. Version 0.2.6 and later detect an older installed Gateway and request Windows administrator permission. After approval, Gateway closes the old portal, briefly stops the receiver for the replacement, then starts the receiver and opens the installed version. The update uses the saved PostgreSQL database, device settings and HPM Sync settings. Use the Windows account that normally operates the portal. Opening a same-version release or an older release with this update feature opens the installed version.

For a manual setup repair, exit the portal from its notification-area menu **Exit portal**, then run `& ".\Asoftpro Lab Gateway.exe" --setup` from the extracted folder. Keep the existing database details. If automatic replacement fails, the updater attempts to restart the receiver with the previous executable.

Version 0.1.6 fixes a portal ReadOnlyException while showing unconfigured devices. The SQL-computed status column is made writable in the local display table before applying configuration overrides. This does not update database records. A display exception after a successful query no longer changes the database health label to unavailable.
