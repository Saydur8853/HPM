# Lab Gateway → HPM: workflow assessment and implementation plan

Date: 2026-12-06 (Asia/Dhaka)

Status: Implementation authorized by the user on 2026-12-06. Source includes specimen allocation/history, numeric barcode matching and department reports. Automated validation is recorded in `LAB_SPECIMEN_ROLLOUT.md`. Live deployment, application of migrations to hospital data, analyzer qualification and Git push have not been performed for this feature.

## Verified baseline

- BS-240, MAGLUMI 800 and BC-760 have each delivered manually transmitted results to the installed Gateway.
- Automatic upload of newly completed samples still needs acceptance testing for each analyzer.
- Gateway-to-HPM authenticated result delivery and reviewed import are implemented. Live destination configuration and a complete patient/order/specimen delivery test remain to be verified.
- Current HPM flow is Incoming Results → reviewed import as unverified → existing report verification. Receiving a result does not publish a report.
- Analyzer integration currently uploads results only; scanning a barcode does not download ordered tests to the analyzer. Operators select tests on the analyzer.

## Identity model

| Identity | Purpose | Proposed rule |
|---|---|---|
| Patient ID / MRN | Persistent person identity across visits | Reuse the established patient record; explicitly manage temporary identities |
| Bill ID | One diagnostic billing transaction | A patient can have multiple bills |
| Ordered test item ID | A particular ordered test/panel occurrence | Distinguish repeated occurrences, even for the same service |
| Specimen / tube ID | A particular physical container | Unique, immutable and never recycled; link to patient and ordered items |
| Aliquot ID | A separately identified child container | Own ID with parent-specimen linkage |
| Result event/run identity | A transmission or measurement occurrence | Preserve repeats, provenance and review history |

The analyzer Sample ID must identify the actual tube/container. Do not infer the bill from patient name, Patient ID alone, or the latest bill. Physical labels and tube suitability follow the laboratory's approved collection and analyzer SOPs.

## Findings from the original assessment (before implementation)

1. Sample Collection prints `SMP-{BillID}-{ServiceID}`. This identifies a billed service, not an independently modelled physical specimen.
2. Billing/report views also display `SMP-{BillID}` as a specimen/tube reference, while the Gateway importer requires the complete bill-and-service format. These references can confuse operators.
3. Import resolves one service from the barcode. Multiple parameters within one panel can map, but one tube carrying results for several separately billed services cannot route those results to all their services through that barcode.
4. Collection records have a unique bill/service pair. Multiple collections, timed samples and repeated occurrences need a richer model.
5. Recollection resets the existing collection record and retains the same barcode, risking confusion with a delayed original-sample result.
6. The sticker prints bill time rather than actual collection time.
7. Diagnostic billing permits a missing Patient ID; persistent patient history needs explicit registration/temporary-identity handling.
8. Verify All does not check all expected required parameters before marking results verified and samples completed.
9. The print action itself does not enforce a verified final-release condition. Draft and released outputs need distinct rules.

Source references:

- `HPM.Web/Components/Pages/DiagnosticSampleCollection.razor`
- `HPM.Web/Integration/LabGatewayContracts.cs` (`LabSampleCode`)
- `HPM.Web/Services/LabGatewayService.cs` (`CheckAndImportAsync`)
- `HPM.Web/Data/Entities/DiagnosticEntities.cs`
- `HPM.Web/Data/HpmDbContext.cs` (collection and mapping indexes)
- `HPM.Web/Components/Pages/DiagnosticBilling.razor`
- `HPM.Web/Components/Pages/DiagnosticResults.razor` (`VerifyAllTestsAsync`, `PrintAsync`)
- `HPM.Web/Components/Pages/PublicLabReport.razor`

## Proposed workflow

1. Register or identify the patient using the persistent Patient ID.
2. Create a diagnostic bill and individual ordered test/panel items.
3. Plan specimen containers according to ordered tests and laboratory SOPs. One suitable specimen can serve several tests; different required specimen types need different containers.
4. Allocate a unique tube ID. Positively identify the patient and label the actual container at collection; record collector and collection time.
5. Scan at laboratory receipt. Record acceptance or rejection, recipient and time. Recollection creates a new specimen ID and preserves the original disposition/history.
6. Where splitting is required, allocate child aliquot IDs linked to the primary specimen and relevant orders.
7. Scan/input the container ID on the analyzer and select ordered tests. Bidirectional work-order download is a later feature.
8. Receive and durably save results in the Gateway; queue authenticated HPM delivery with stable event IDs and retry.
9. HPM resolves specimen → linked ordered items → analyzer/test mapping → report parameter. Hold ambiguous, unmatched, conflicting or unsuitable results for review.
10. Review and import as draft/unverified. Check required-result completeness and laboratory review rules before authorized verification and release.
11. Provide final report view/print/patient publication only under explicit release rules. Controlled amendments preserve prior results and audit history.

## Label and mapping requirements

- Label: unique machine-readable container ID and its human-readable text; patient name and Patient ID; specimen/container identity; actual collection date/time; bill/order reference. Preserve collector identity in the record.
- Test candidate barcode formats on all three real analyzers and the actual printer/scanner. A compact Code 128 identifier is a candidate, not a qualified format yet. Final length, allowed characters, leading-zero handling and barcode placement must be verified.
- Allocate IDs centrally and atomically; do not use a daily counter without a permanent uniqueness namespace, and never recycle codes.
- Mapping must include the gateway/analyzer test code, eligible ordered item/service and stable report parameter identity. Avoid relying on editable parameter names as permanent identity.
- Configure panel overlap explicitly. A measurement eligible for multiple panels must follow an approved rule; never guess between bills or repeat orders.
- Preserve units, flags, source status, analyzer time, source event and reviewer. Existing unit-mismatch and overwrite protections must remain. No silent unit conversion.
- Missing/non-final analyzer status, QC suitability, critical flags and repeat/correction review need explicit laboratory policies. Transport success or an `N` flag does not mean a clinically approved report.
- Support partial completion without treating an entire bill as completed. Final release checks required parameters and approved exceptions.
- Capture collection/receipt/rejection/recollection/aliquot/reprint/import/verification/amendment audit history. Distinguish a duplicate label reprint from creation of a new sample.

## Implementation priorities

### Priority 1 — specimen and order identity

- Add independent specimen/container, ordered-item linkage, aliquot and collection-history structures.
- Resolve repeated service occurrences and timed samples.
- Define unique ID allocation and consistent display/search/scan behavior across screens.
- Plan backward-compatible legacy barcode handling; never silently reinterpret existing results.
- Preserve existing data with reviewed additive migrations and a documented rollback/backup approach.

### Priority 2 — matching and release safeguards

- Route results from one specimen to its eligible ordered services and parameters.
- Handle ambiguity, overlapping panels, duplicates, reruns and corrections explicitly.
- Add acceptance/rejection/recollection history and timestamps.
- Add required-parameter completeness checks, draft/final output rules and controlled amendments.

### Priority 3 — end-to-end acceptance

- Verify live HPM deployment, HTTPS, gateway registration/token, mappings and Diagnostics access.
- Qualify barcode round-trip on each analyzer with exact values, units, flags and timestamps.
- Exercise one patient with two bills; one tube with several tests; CBC with multiple parameters; repeated tests; aliquots; recollection and delayed old-sample results.
- Exercise unmatched/ambiguous IDs, incorrect units, missing/non-final statuses, conflicting results, missing required parameters and already verified reports.
- Exercise duplicate resend, lost acknowledgement, restart, offline queue recovery and rejected imports.
- Verify manual and automatic analyzer upload separately. Use controlled approved test samples and an isolated test environment where possible; never insert invented results into real patient reports.

### Later optional work

- Rule-based automatic draft import for qualified unambiguous results.
- Bidirectional analyzer worklists/order download.
- Additional operational alerts and turnaround-time monitoring.

## Worked example (fictional patient; proposed design)

Patient: Md. Rahim, Patient ID `P000125`.

Today: bill `5201` contains CBC, ALT, creatinine and TSH. A later visit creates bill `5278`, retaining the same Patient ID.

Illustrative IDs below are not the finalized barcode format:

| Container | Example ID | Linked orders | Destination |
|---|---|---|---|
| CBC container, collected under approved SOP | `100000000101` | Bill 5201 CBC | BC-760 |
| Appropriate chemistry specimen/container | `100000000102` | Bill 5201 ALT and creatinine; TSH if suitable under SOP | BS-240 and/or preparation for immunoassay |
| Separate TSH aliquot if the SOP requires splitting | `100000000103` | Bill 5201 TSH; parent 100000000102 | MAGLUMI 800 |

If a separate TSH container is not required, retain the actual primary container's identity when using it. Never place two different container IDs on the same physical tube to compensate for software limitations.

1. Collector identifies Rahim, collects and labels the correct containers, and records collection time.
2. Lab receives/scans the containers and accepts them.
3. Operator scans 100000000101 on BC-760 and runs CBC; scans 100000000102 on BS-240 and runs the ordered chemistry tests; uses 100000000103 on MAGLUMI only if that child container was actually created.
4. Gateway receives each container ID plus analyzer parameter codes/results and queues delivery to HPM.
5. HPM links CBC parameters to bill 5201's CBC, ALT and creatinine to their ordered items, and TSH through the primary/aliquot relationship. Bill 5278 is never selected merely because it belongs to the same patient.
6. Staff compare source values/units/status and import as unverified. Authorized staff verify and release only the eligible complete reports.
7. If 100000000102 is rejected and recollected, the replacement receives a new ID. A late result from the rejected original goes to review rather than becoming the replacement's result.

The new source implements 12-digit numeric tube IDs and retains legacy `SMP-{BillID}-{ServiceID}` import for orders that have never received numeric tube assignments. The installed/deployed version does not gain this workflow until the HPM changes and migration are deployed. The numeric examples above illustrate relationships; actual IDs are allocated atomically from the database identity, not manually assigned.

## Proposed flow diagram

```mermaid
flowchart TD
    A[Patient registration / persistent Patient ID] --> B[Diagnostic bill / Bill ID]
    B --> C[Individual ordered tests and panels]
    C --> D[Specimen and tube planning]
    D --> E[Identify patient; collect and label each unique container]
    E --> F{Lab receipt and acceptance}
    F -- Rejected --> G[Record rejection; recollect with new ID]
    G --> E
    F -- Accepted --> H[Prepare aliquots if needed; scan container; select ordered tests]
    H --> I[BS-240]
    H --> J[MAGLUMI 800]
    H --> K[BC-760]
    I --> L[Gateway durable local storage]
    J --> L
    K --> L
    L --> M[HPM sync queue and retry]
    M --> N[HPM incoming-results inbox]
    N --> O{Specimen/order/parameter and suitability checks}
    O -- Ambiguous or invalid --> P[Needs attention / review]
    P --> O
    O -- Eligible --> Q[Reviewed import as unverified]
    Q --> R{Complete and authorized for release?}
    R -- No --> S[Remain draft or partial]
    S --> Q
    R -- Yes --> T[Verified final report: view / print / patient access]
```

## External guidance and limits

- WHO Laboratory Quality Management System handbook: patient identity, unique sample identification, collection details and traceability. https://iris.who.int/bitstream/handle/10665/44665/9789241548274_eng.pdf?sequence=1
- Manchester University NHS Foundation Trust specimen labelling policy: distinguish multiple samples, identify the patient positively and label at collection. https://mft.nhs.uk/the-trust/other-departments/laboratory-medicine/manchester-medical-microbiology-partnership/labelling-of-sample-containers/
- The exact internal ID formats/SOPs of Ibn Sina, Popular and Delta were not verified from public sources. This is a traceability-based design recommendation, not a claim about those institutions or a certification of compliance.
