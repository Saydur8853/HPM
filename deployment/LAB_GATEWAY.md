# Lab Gateway → HPM integration (v0.2.0)

For the newer unique specimen IDs, aliquots/recollection and department report workflow, follow [Specimen rollout](LAB_SPECIMEN_ROLLOUT.md). The original legacy barcode flow below remains applicable only to orders without numeric tube assignments.

## Deployment and first connection

1. Back up the HPM SQL Server database and the lab PC's PostgreSQL database. Deploy HPM with migration `20261204133904_AddLabGatewayIntegration`; normal startup applies it. Verify startup/migration logs before connecting a gateway. The migration adds only three gateway tables and their indexes/foreign keys; it does not change existing clinical or inventory tables. Earlier model/snapshot drift is deliberately not bundled into this migration.
2. Sign in to HPM as Administrator. Open **Diagnostic → Lab Gateway Setup** (`/diagnostic/gateway-setup`; also linked from Report Parameters). Register a lab PC. Copy the generated Gateway ID and one-time API token. HPM stores only its SHA-256 hash. Disabling a gateway blocks new delivery and pending imports; replacing a token invalidates its old token.
3. Update the lab PC's installed EXE using the Gateway README's existing `--setup` update procedure. Do not just open a new portable EXE while the old Windows service continues running. Preserve the existing database credentials. After updating, use **HPM Sync → HPM Sync settings**, enter the HPM base URL (including application subpath if any), Gateway ID and token, enable sync, and save. Saving uses Windows administrator elevation and briefly restarts the receiver. PostgreSQL schema version 4 is applied idempotently.
4. Use a valid HTTPS certificate. The supplied Docker deployment already enables forwarded headers behind Caddy. Other TLS proxies must correctly forward the HTTPS scheme through ASP.NET Core's trusted proxy configuration. Do not expose the app's internal HTTP port publicly. Plain HTTP delivery is accepted only in Development from a loopback peer.
5. Create/choose the report parameters under Report Parameters. In Gateway Setup map each analyzer's **exact test code** to the ordered HPM service and report parameter. Units must agree exactly; this integration never converts units. CBC requires separate mappings for each report parameter. Unsupported or unwanted machine parameters remain reviewable in the inbox rather than appearing in the report automatically.

## Day-to-day workflow

1. Create the diagnostic bill and record sample collection in HPM.
2. Print the **tube** barcode `SMP-{MemoID}-{ServiceID}` from Sample Collection. Scan/enter the complete code on the analyzer as its sample ID. A patient ID alone cannot distinguish repeat visits or tests. Bill QR payloads and the shorter `SMP-{MemoID}` receipt payload are not tube codes. Check the actual instrument accepts and returns the full barcode unchanged; this remains a destination qualification step.
3. The analyzer sends a result to the Gateway. It acknowledges only after committing local data. The background Windows service independently sends unsent results to HPM. Internet outages leave local capture running and pending data durable.
4. Open **Pathology Results** (`/diagnostic/pathology-results`), find the order by barcode or patient, and click **Open results**. A green indicator marks orders with machine data. For the active test, HPM fills empty result fields from a matching machine run. When more than one run could apply, select the run in the report editor. Review the read-only machine values and the editable draft before publishing. **Print Machine Copy** prints the preserved analyzer values without signatures while the report is still a draft.
5. Open Pathology Results, find the patient's bill, review the imported values and verify through the existing authorized workflow. Imported data is always unverified. Report printing/publication remains in HPM's existing report workflow.

Unknown samples, missing collection, missing mappings, different units, posted test returns, existing parameter values and completed/verified reports block import. Fix mappings or collection metadata and retry import; correct analyzer sample IDs at the source instead of assigning results based on a name. Preliminary/correction statuses other than explicit `F` block import. If an ASTM instrument omits its result-status field, no final status is invented: staff must establish result suitability during review. Schema upgrade clears the old BC-760 build's synthetic `F` values. Original raw messages remain in the Gateway.

Reruns and corrected transmissions remain separate inbox events. Existing values are preserved even when they match; use the existing controlled report amendment workflow and reconcile/reject the extra incoming event. Rejections record reviewer, time and reason and retain original data. Imports retain the source event, sample, gateway, device, reviewer and time; HPM audit writes and result import commit in the same transaction.

## API and retry contract

`POST /api/lab-gateway/results`, JSON, maximum 32 KiB, with `X-Gateway-Id: <GUID>` and `Authorization: Bearer <one-time-token>`.

```json
{
  "eventId": "fb797d20-764b-4127-bc8f-06702ac9fb03",
  "deviceId": "BC760",
  "sampleId": "SMP-1250-32",
  "testCode": "6690-2",
  "value": "7.2",
  "unit": "10^9/L",
  "referenceRange": "4.0^10.0",
  "flag": "N",
  "completedAtRaw": "20261204100000",
  "sourceStatus": ""
}
```

The example's code, unit and mapping must be confirmed against the actual analyzer; do not copy mappings blindly. Patient identity is resolved by HPM from the tube barcode and existing bill, never trusted from the analyzer payload. Arrival does not create a bill, register a patient or verify a report.

HPM stores a new delivery only when the sample ID is a registered tube barcode or a legacy barcode for an existing billed test. An unregistered sample returns HTTP 400 with code `sample_not_registered`. The Gateway retains these results locally for review. Collection, analyzer test mappings and units are checked during import, so newly collected results for a registered tube can still reach the inbox before its mapping is configured.

HTTP 200 returns `{ "eventId": "...", "status": "Stored" }` only after the inbox transaction commits. A replay with the same gateway/event ID and payload returns the same receipt. Reusing an event ID with changed content returns 409 and preserves the original. Event IDs are persisted in local PostgreSQL, so lost acknowledgements and service restarts retry the same event. Duplicate detection is scoped to the registered gateway.

The Gateway refuses redirects and checks the returned event ID/status. Authentication/rate-limit/server/network failures retain unsent data; server response retries use increasing delays up to 30 minutes. Transport failures retry on the worker's 10-second cycle. HTTP 400/409/413 and locally invalid payloads are retained as **HPM sync needs review**. Their original data remains available. After a driver/field-limit correction, an administrator must reconcile the original event; this release has no general clinical-data editor or automatic blocked-record replay button.

The first acknowledged delivery binds that PostgreSQL database to a Gateway ID and API endpoint. Changing hospitals requires a separate gateway database, protecting against accidental cross-hospital backlog delivery. Token replacement at the same destination is supported. Order download (Gateway 0.4.0 MAGLUMI 800; Gateway 0.5.0 also BS-240, which takes full assay names up to 60 characters): the lab PC asks `POST /api/lab-gateway/orders` with the tube barcode read by the analyzer and gets the analyzer codes mapped to that received tube's tests; `POST /api/lab-gateway/orders/worklist` gives the tubes received in the last 2 days so the lab PC can still answer while HPM is unreachable. Both use the same ID, token and licence check as results. Imaging pictures (Gateway 0.6.0): the lab PC receives DICOM pictures from the ultrasound machine and posts each as a JPEG to `POST /api/lab-gateway/images` (base64, at most 6 MB, idempotent by event ID). HPM files it on the bill named by the machine's Patient ID or Accession Number (bill number B00000123 or patient PID); unmatched pictures wait on the imaging report page to be attached by hand.

## Validation boundaries

Automated tests use isolated PostgreSQL clusters and a unique disposable SQL Server database. They cover parser status provenance, durable queue delivery, replay after a lost acknowledgement, invalid receipts, authentication failures, destination binding, REST payload limits, matching, unverified imports, conflict protection and transaction rollback on audit failure. The integration must still be qualified on the actual analyzer and destination service before accepting clinical work. Live hospital credentials and installed services are not configured by these tests.
