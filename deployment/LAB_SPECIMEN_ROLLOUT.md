# Specimen IDs and department reports

Source implementation: 2026-12-06. This feature is not yet installed on the live HPM database.

## Operator workflow

1. Link the diagnostic bill to a registered Patient ID. The bill must be in Diagnostics. Existing walk-in bills/results are preserved, but new tube allocation requires a registered identity.
2. Open Sample Collection → Sticker/Collect, or `/diagnostic/specimens?bill=5201`. Choose the ordered occurrences suitable for the same specimen/container and enter the laboratory-approved container description. Allocation does not confirm collection.
3. Record Collect, confirm patient identity and label the actual container. The barcode contains only the generated 12-digit number; the label separately shows patient, bill, specimen and actual collection time. Select the physical label width/height matching printer stock. Before collection, the label explicitly says NOT COLLECTED.
4. Scan the numeric barcode in Specimen tubes at lab receipt and click Receive in lab. Aliquot creates a separate child container ID with the original collection time and a separate allocation/receipt history. Select only the tests intended for that aliquot.
5. Reject with a reason before recollection. Replacement allocates a new ID. Original times/history are retained. Rejection propagates to child aliquots; original and child results are held. A tube/descendant with imported values cannot be rejected until those values are reconciled using authorized result cancellation/amendment procedures.
6. Scan the actual container's complete barcode on the analyzer and manually select ordered tests. No bidirectional analyzer worklist is implemented.
7. Use Gateway Setup to configure exact analyzer codes/units and the HPM service's report department. A tube can route different parameter codes to different ordered services. Multiple eligible targets for the same code remain in review; there is no automatic copying across overlapping panels.
8. Review Incoming Results. Import preserves tube, ordered item/occurrence and stable parameter ID. Explicitly acknowledge suitability when a numeric-tube result has no analyzer final status; explicit non-final statuses remain blocked. Existing values, unit mismatches, returned tests, changed patient identity and verified reports remain protected.
9. Open Department reports (`/diagnostic/department-reports?bill=5201`). Hematology, Biochemistry and Immunoassay (plus other configured departments) print on separate pages. Select one department for independent verification/final printing. Unassigned departments cannot be released here.
10. Required parameters are the configured report parameters. Missing/duplicate results or different units block verification. The new report shows DRAFT until final printing validates all selected results as verified. Review method, reference intervals, flags and clinical suitability before verification. Do not configure clinically optional fields as required report parameters without a laboratory-approved policy.

Manual entry remains in Pathology Results for a single unambiguous received tube/test. Imported analyzer values cannot be overwritten by that editor. Repeated test occurrences are preserved by Gateway import and displayed separately in Department reports; manual entry involving repeated occurrences or multiple eligible aliquots is held for explicit reconciliation. There is no new arbitrary clinical-result editor or automatic rerun replacement.

## Compatibility and deployment

- Migration `20261206060051_AddLabSpecimenWorkflow` adds four tables, five nullable provenance columns and indexes. It does not rewrite old patient, billing, collection or result rows.
- The migration and its target snapshot deliberately exclude unrelated pre-existing model drift (store, pharmacy, licensing and payment changes). Do not regenerate it without reviewing those unrelated differences.
- Existing legacy `SMP-{bill}-{service}` results can still import if no numeric specimen has ever been assigned to that service on that bill. Repeated legacy orders are ambiguous and remain in review. Once numeric IDs exist, stale legacy barcodes are blocked even if the tube was later rejected.
- Back up HPM before rollout; validate this additive migration against a restored database first. Normal HPM startup applies pending migrations. No production database migration was run as part of coding this feature.
- Downgrade would remove specimen history/provenance. After real use, retain the new tables and restore/reconcile under a reviewed recovery plan rather than running Down casually.
- The installed Gateway's existing string Sample ID payload supports numeric IDs; the wire contract did not change. It does not automatically configure the live HPM URL, token or mappings. Confirm HPM delivery separately.
- Exact 12-digit barcode round-trip, label stock/placement, scanner resolution and automatic upload must be qualified on BC-760, BS-240 and MAGLUMI 800 before clinical acceptance. Software tests do not prove instrument compatibility.

## Acceptance checklist

- One registered patient with two bills; the same parameter must never land on the other bill.
- One tube with several services; CBC panel with several parameters; configured department pages.
- Quantity/repeated service occurrences, overlapping panel mappings and ambiguous results.
- Aliquot relationship, parent rejection, new-ID recollection and delayed rejected-sample transmissions.
- Missing collection/receipt, invalid ID, changed patient, unit mismatch, missing/non-final source status.
- Existing result, verified report, posted return and missing required parameter.
- Draft print, one-department release, all-department release, label reprint versus new sample.
- Gateway retry after internet loss/restart; real analyzer automatic upload and value/unit/time comparison.

## Validation evidence — 2026-12-06

- Targeted test run: **63 passed, 0 failed, 0 skipped** across `LabSpecimenWorkflowTests`, `LabSpecimenRenderingTests`, `LabGatewayTests`, `LabGatewaySqlTests` and `WorkflowAndModelTests`. This was a targeted regression run, not the entire repository suite (which contains unrelated live-database maintenance tests).
- Real SQL Server integration used a uniquely named disposable `HpmGateway_*_AutomatedTests` database. It applied migrations, exercised authenticated HTTP delivery/replay, audit-failure rollback, numeric specimen allocation/collection/receipt, patient inbox lookup and provenance-preserving import. The disposable database was removed; the hospital database was not migrated or populated.
- Feature tests exercise original bill selection, multi-service tubes, repeated occurrences, ambiguity, legacy fallback blocking, recollection, child aliquots, parent rejection, patient changes, missing final status confirmation, stable parameter IDs after renaming, existing-value protection and incomplete/unverified release blocking.
- A rendered fixture from the actual department Razor component produced three separate draft sheets. The actual `hpm.printElement` browser path generated exactly **three PDF pages** for Biochemistry, Hematology and Immunoassay.
- The actual specimen Razor component's label print produced **one PDF page** at the selected stock dimensions. ZXing decoded the rendered label to its exact Tube ID. Five generated numeric Code 128 symbols, including an ID containing a `99` pair, independently decoded to their original IDs.
- JavaScript syntax and Git whitespace checks passed. Source build succeeded; pre-existing unrelated compiler/analyzer warnings remain.
- Reproducible render fixtures are written under ignored `HPM.Web.Tests/bin/Debug/net8.0/specimen-preview`. Run `LabSpecimenRenderingTests` first, then `python HPM.Web.Tests/specimen-print-check.py` with Pillow, zxing-cpp and Playwright installed. The script uses installed Edge on Windows (or `PLAYWRIGHT_CHROMIUM_EXECUTABLE`) and serves only local fixture files on loopback.

No live HPM deployment, hospital schema migration, analyzer test upload, Gateway destination change or Git push was performed for this feature. Real 12-digit instrument compatibility, physical label/scanner stock and destination clinical acceptance remain rollout checks.

See `LAB_GATEWAY_WORKFLOW_PLAN.md` for the original assessment and diagram.
