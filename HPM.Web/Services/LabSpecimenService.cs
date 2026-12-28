using System.Data;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

// SampleNo: which sample of a test taken more than once (OGTT: 1 Fasting, 2 after 1 hr …); 1 for any other test.
public sealed record LabOrderSelection(long ItemID, int Occurrence, int SampleNo = 1);

// Collected / Recollected / AlreadyCollected: a scan at sample collection. Received / AlreadyReceived / NotCollected: a scan in the lab.
public enum TubeScanResult { Received, AlreadyReceived, NotCollected, Collected, Recollected, AlreadyCollected, Unusable, NotFound }

public sealed record TubeScanOutcome(TubeScanResult Result, string Barcode, long MemoID, long SpecimenID, string Status,
    DateTime? ReceivedAt, int? ReceivedBy, IReadOnlyList<int> ServiceIDs, DateTime? CollectedAt = null, int? CollectedBy = null);

public sealed class LabSpecimenService(IDbContextFactory<HpmDbContext> factory)
{
    public Task<long> CreateAsync(long billId, string type, IReadOnlyList<LabOrderSelection> selected, int user,
        long? parentId = null, long? replacesId = null, string reason = "", CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            if (string.IsNullOrWhiteSpace(type) || type.Trim().Length > 100 || selected.Count == 0 || selected.Count > 100)
                throw new ArgumentException("Choose specimen type and between 1 and 100 ordered tests.");
            await WalkInPatientRegistration.LockBillAsync(db, billId, ct);
            var bill = await db.EmergencyMemos.Include(x => x.Items).SingleAsync(x => x.ID == billId && x.ModuleID == 2, ct);
            await WalkInPatientRegistration.EnsureAsync(db, bill, user, ct);
            if (parentId != null && replacesId != null) throw new ArgumentException("Choose aliquot or replacement, not both.");
            var ancestor = parentId ?? replacesId;
            LabSpecimen? source = ancestor == null ? null : await db.LabSpecimens.Include(x => x.Tests).SingleAsync(x => x.ID == ancestor, ct);
            if (source != null && (source.MemoID != billId || source.PatientID != bill.PatientID)) throw new InvalidOperationException("Source tube belongs to a different bill or patient.");
            if (parentId != null && source!.Status != "Received") throw new InvalidOperationException("Only a received specimen can be split into an aliquot.");
            if (replacesId != null && source!.Status != "Rejected") throw new InvalidOperationException("Reject the original specimen with a reason before recollection.");
            var selections = selected.Distinct().ToList();
            if (selections.Count != selected.Count) throw new ArgumentException("Duplicate order selection.");
            if (selections.GroupBy(x => (x.ItemID, x.Occurrence)).Any(g => g.Count() > 1))
                throw new InvalidOperationException("Each sample of a timed test goes in its own tube.");
            var tube = new LabSpecimen { MemoID = billId, PatientID = bill.PatientID!, SpecimenType = type.Trim(), ParentID = parentId, ReplacesID = replacesId };
            foreach (var selection in selections)
            {
                var item = bill.Items.SingleOrDefault(x => x.ID == selection.ItemID);
                if (item == null || selection.Occurrence < 1 || selection.Occurrence > item.Quantity)
                    throw new InvalidOperationException("Selected test occurrence is not on this bill.");
                var sampleCount = await db.LabTestSamples.CountAsync(x => x.ServiceID == item.TestID, ct);
                if (selection.SampleNo < 1 || selection.SampleNo > Math.Max(1, sampleCount))
                    throw new InvalidOperationException("The selected sample is not part of this test.");
                var service = await db.Services.Where(x => x.ID == item.TestID).Select(x => new Service
                    { ID = x.ID, Name = x.Name, CategoryID = x.CategoryID, DiagnosticType = x.DiagnosticType }).SingleAsync(ct);
                var category = service.CategoryID == null ? null : await db.ServiceCategories.FindAsync([service.CategoryID.Value], ct);
                if (!DiagnosticTestRouting.IsPathology(service, category)) throw new InvalidOperationException("Only pathology orders can be assigned to a specimen.");
                if (await db.DiagnosticCashMemoReturnItems.AnyAsync(x => x.CashMemoItem!.MemoID == billId && x.ServiceID == item.TestID && x.Return!.Status == "Posted", ct))
                    throw new InvalidOperationException("A selected test has a posted return.");
                if (source != null && !source.Tests.Any(x => x.MemoItemID == item.ID && x.Occurrence == selection.Occurrence && x.SampleNo == selection.SampleNo))
                    throw new InvalidOperationException("Aliquot/replacement orders must belong to the original tube.");
                if (parentId == null && await db.LabSpecimenTests.AnyAsync(x => x.MemoItemID == item.ID && x.Occurrence == selection.Occurrence
                    && x.SampleNo == selection.SampleNo && x.Specimen!.Status != "Rejected" && x.Specimen.Status != "Replaced", ct))
                    throw new InvalidOperationException("This order already has an active tube. Use its barcode, or create an aliquot from the received tube.");
                if (await db.LabTestResults.AnyAsync(x => x.MemoID == billId && x.ServiceID == item.TestID && x.IsVerified, ct))
                    throw new InvalidOperationException("A selected report is verified. Use the amendment workflow.");
                tube.Tests.Add(new() { MemoItemID = item.ID, ServiceID = item.TestID, Occurrence = selection.Occurrence, SampleNo = selection.SampleNo });
            }
            if (parentId != null)
            {
                tube.CollectedAt = source!.CollectedAt; tube.CollectedBy = source.CollectedBy;
                tube.Status = "Collected";
            }
            tube.Barcode = await NextBarcodeAsync(db, ct);
            db.LabSpecimens.Add(tube);
            await db.SaveChangesAsync(ct);
            if (replacesId != null) source!.Status = "Replaced";
            db.LabSpecimenEvents.Add(new() { SpecimenID = tube.ID, Action = parentId != null ? "Aliquot created" : replacesId != null ? "Replacement created" : "Allocated", UserID = user, Reason = Clean(reason) });
            if (replacesId != null) db.LabSpecimenEvents.Add(new() { SpecimenID = source!.ID, Action = "Replaced", UserID = user, Reason = "Replacement tube: " + tube.Barcode });
            await db.SaveChangesAsync(ct);
            return tube.ID;
        }, IsolationLevel.Serializable, ct);

    public const string TubeCounterName = "LabTube";

    // The next running tube number (1000000001, 1000000002 …). The counter only moves forward and is saved with the
    // new tube, so a deleted tube's number is never reused and a failed save gives the number back. The app lock
    // keeps two counters from taking the same number.
    private static async Task<string> NextBarcodeAsync(HpmDbContext db, CancellationToken ct)
    {
        if (db.Database.IsSqlServer()) await SqlServerConcurrency.AcquireTransactionLockAsync(db, "HPM:LabTubeBarcode", ct);
        var counter = db.NumberCounters.Local.FirstOrDefault(x => x.Name == TubeCounterName)
            ?? await db.NumberCounters.FirstOrDefaultAsync(x => x.Name == TubeCounterName, ct);
        if (counter is null)
        {
            counter = new NumberCounter { Name = TubeCounterName };
            db.NumberCounters.Add(counter);
        }
        while (true)
        {
            var code = LabTubeCode.Running(++counter.LastValue);
            // Skip a number a tube already holds.
            if (!db.LabSpecimens.Local.Any(x => x.Barcode == code) && !await db.LabSpecimens.AnyAsync(x => x.Barcode == code, ct))
                return code;
        }
    }

    // Correct a tube's specimen type (EDTA, Serum …). The tube keeps its number and label; the reports of its tests
    // show the new type. Not for a rejected or replaced tube, nor once a report of its tests is published.
    public Task<bool> ChangeTypeAsync(long id, string type, int user, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var newType = (type ?? "").Trim();
            if (newType.Length is 0 or > 100) throw new ArgumentException("Enter the specimen type (up to 100 characters).");
            var tube = await db.LabSpecimens.Include(x => x.Tests).SingleOrDefaultAsync(x => x.ID == id, ct)
                ?? throw new InvalidOperationException("This tube no longer exists. Refresh the list.");
            if (tube.Status is "Rejected" or "Replaced") throw new InvalidOperationException("A rejected or replaced tube cannot be changed.");
            var oldType = tube.SpecimenType;
            if (string.Equals(oldType, newType, StringComparison.Ordinal)) return false;
            var services = tube.Tests.Select(x => x.ServiceID).Distinct().ToArray();
            if (await db.LabTestResults.AnyAsync(x => x.MemoID == tube.MemoID && services.Contains(x.ServiceID) && x.IsVerified, ct))
                throw new InvalidOperationException("A report of this tube is published. Unlock it in result entry before changing the specimen.");
            tube.SpecimenType = newType;
            // The result entry window and the report read the type from the test's collection record too.
            foreach (var tracking in await db.LabSampleCollections.Where(x => x.MemoID == tube.MemoID && services.Contains(x.ServiceID)).ToListAsync(ct))
                tracking.SpecimenType = newType;
            db.LabSpecimenEvents.Add(new() { SpecimenID = id, Action = "Type changed", UserID = user, Reason = Shorten($"{oldType} -> {newType}") });
            await db.SaveChangesAsync(ct);
            return true;
        }, IsolationLevel.Serializable, ct);

    // A replaced tube is only history: the lab may delete it. Its replacement then points to the tube before it.
    // Kept when results or analyzer data came from it, or when an aliquot was made from it. The deletion is written to the audit log.
    public Task<string> DeleteReplacedAsync(long id, int user, string userName, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var tube = await db.LabSpecimens.Include(x => x.Tests).SingleOrDefaultAsync(x => x.ID == id, ct)
                ?? throw new InvalidOperationException("This tube no longer exists. Refresh the list.");
            if (tube.Status != "Replaced") throw new InvalidOperationException("Only a replaced tube can be deleted.");
            if (await db.LabSpecimens.AnyAsync(x => x.ParentID == id, ct))
                throw new InvalidOperationException("An aliquot was made from this tube, so it is kept.");
            if (await db.LabTestResults.AnyAsync(x => x.SpecimenID == id, ct)
                || await db.LabGatewayIncomingResults.AnyAsync(x => x.SpecimenID == id || x.SampleID == tube.Barcode, ct))
                throw new InvalidOperationException("Results came from this tube, so it is kept for the record.");
            foreach (var replacement in await db.LabSpecimens.Where(x => x.ReplacesID == id).ToListAsync(ct))
                replacement.ReplacesID = tube.ReplacesID;
            var events = await db.LabSpecimenEvents.Where(x => x.SpecimenID == id).OrderBy(x => x.At).ToListAsync(ct);
            var rejected = events.LastOrDefault(x => x.Action == "Reject")?.Reason;
            db.LabSpecimenEvents.RemoveRange(events);
            db.LabSpecimenTests.RemoveRange(tube.Tests);
            await db.SaveChangesAsync(ct); // the replacement's link first, then the tube
            db.LabSpecimens.Remove(tube);
            var services = tube.Tests.Select(x => x.ServiceID).Distinct().ToList();
            var names = await db.Services.Where(x => services.Contains(x.ID)).Select(x => x.Name).ToListAsync(ct);
            db.AuditLogs.Add(new AuditLog
            {
                UserID = user, UserName = string.IsNullOrWhiteSpace(userName) ? "user " + user : userName,
                Action = "Delete replaced tube", EntityName = "LabSpecimen", EntityID = tube.Barcode,
                ChangedFields = Shorten($"Bill {tube.MemoID}; {tube.SpecimenType}; tests: {string.Join(", ", names)}; rejected: {rejected}"),
                EventTime = DateTime.UtcNow
            });
            await db.SaveChangesAsync(ct);
            return tube.Barcode;
        }, IsolationLevel.Serializable, ct);

    public Task<bool> TransitionAsync(long id, string action, int user, string reason = "", CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var tube = await db.LabSpecimens.Include(x => x.Tests).SingleAsync(x => x.ID == id, ct);
            await ApplyTransitionAsync(db, tube, action, user, reason, ct);
            return true;
        }, IsolationLevel.Serializable, ct);

    // A tube scanned at sample collection is collected now, by the person scanning: a later sample
    // (glucose 2 hours after) keeps the time it was really taken. A rejected tube scanned again is collected
    // again with the new time and collector. A collected or received tube is left as it is; a replaced one too.
    public Task<TubeScanOutcome> ScanCollectAsync(string barcode, int user, CancellationToken ct = default) =>
        ScanAsync(barcode, status => status switch
        {
            "Pending" => TubeScanResult.Collected,
            "Rejected" => TubeScanResult.Recollected,
            "Collected" or "Received" or "Completed" => TubeScanResult.AlreadyCollected,
            _ => TubeScanResult.Unusable
        }, user, ct);

    // A tube scanned in the lab is received. A tube not collected yet is left as it is: it must be collected first.
    // A received tube is left as it is. Nothing changes for a rejected or replaced tube.
    public Task<TubeScanOutcome> ScanReceiveAsync(string barcode, int user, CancellationToken ct = default) =>
        ScanAsync(barcode, status => status switch
        {
            "Pending" => TubeScanResult.NotCollected,
            "Collected" => TubeScanResult.Received,
            "Received" or "Completed" => TubeScanResult.AlreadyReceived,
            _ => TubeScanResult.Unusable
        }, user, ct);

    private Task<TubeScanOutcome> ScanAsync(string barcode, Func<string, TubeScanResult> decide, int user, CancellationToken ct) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var code = barcode.Trim();
            var tube = await db.LabSpecimens.Include(x => x.Tests).SingleOrDefaultAsync(x => x.Barcode == code, ct);
            if (tube == null) return new TubeScanOutcome(TubeScanResult.NotFound, code, 0, 0, "", null, null, []);
            var result = decide(tube.Status);
            if (result == TubeScanResult.Collected) await ApplyTransitionAsync(db, tube, "Collect", user, "Collected by scan", ct);
            if (result == TubeScanResult.Recollected) await ApplyTransitionAsync(db, tube, "Recollect", user, "Collected again by scan", ct);
            if (result == TubeScanResult.Received) await ApplyTransitionAsync(db, tube, "Receive", user, "", ct);
            return new TubeScanOutcome(result, tube.Barcode, tube.MemoID, tube.ID, tube.Status, tube.ReceivedAt, tube.ReceivedBy,
                tube.Tests.Select(x => x.ServiceID).Distinct().ToList(), tube.CollectedAt, tube.CollectedBy);
        }, IsolationLevel.Serializable, ct);

    private static async Task ApplyTransitionAsync(HpmDbContext db, LabSpecimen tube, string action, int user, string reason, CancellationToken ct)
    {
        var id = tube.ID;
        var now = DateTime.Now;
        if (action == "Collect" && tube.Status == "Pending")
        { tube.Status = "Collected"; tube.CollectedAt = now; tube.CollectedBy = user; }
        else if (action == "Recollect" && tube.Status == "Rejected")
        {
            // The same tube, taken again after rejection: only while no other tube has taken over its tests.
            if (tube.ParentID != null) throw new InvalidOperationException("An aliquot cannot be collected again. Make a new aliquot from the received tube.");
            var slots = tube.Tests.Select(x => new { x.MemoItemID, x.Occurrence, x.SampleNo }).ToList();
            var itemIds = slots.Select(x => x.MemoItemID).Distinct().ToArray();
            var others = await db.LabSpecimenTests.Where(x => itemIds.Contains(x.MemoItemID) && x.SpecimenID != id
                    && x.Specimen!.Status != "Rejected" && x.Specimen.Status != "Replaced")
                .Select(x => new { x.MemoItemID, x.Occurrence, x.SampleNo }).ToListAsync(ct);
            if (others.Any(slots.Contains)) throw new InvalidOperationException("Another tube already has this tube's tests. Use that tube.");
            var services = tube.Tests.Select(x => x.ServiceID).ToArray();
            if (await db.LabTestResults.AnyAsync(x => x.MemoID == tube.MemoID && services.Contains(x.ServiceID) && x.IsVerified, ct))
                throw new InvalidOperationException("A linked report is verified. Use the amendment workflow.");
            tube.Status = "Collected"; tube.CollectedAt = now; tube.CollectedBy = user; tube.ReceivedAt = null; tube.ReceivedBy = null;
        }
        else if (action == "Receive" && tube.Status == "Collected")
        {
            if (!await AncestorsUsableAsync(db, tube, ct)) throw new InvalidOperationException("Parent specimen was rejected or replaced.");
            tube.Status = "Received"; tube.ReceivedAt = now; tube.ReceivedBy = user;
        }
        else if (action == "Reject" && tube.Status is "Pending" or "Collected" or "Received")
        {
            if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Enter the rejection reason.");
            var services = tube.Tests.Select(x => x.ServiceID).ToArray();
            if (await db.LabTestResults.AnyAsync(x => x.MemoID == tube.MemoID && services.Contains(x.ServiceID) && x.IsVerified, ct))
                throw new InvalidOperationException("A linked report is verified. Rejection requires the amendment workflow.");
            var descendants = new HashSet<long> { id };
            var frontier = new[] { id };
            while (frontier.Length > 0)
            {
                var children = await db.LabSpecimens.Where(x => x.ParentID != null && frontier.Contains(x.ParentID.Value)).Select(x => x.ID).ToArrayAsync(ct);
                frontier = children.Where(x => descendants.Add(x)).ToArray();
            }
            if (await db.LabTestResults.AnyAsync(x => x.SpecimenID != null && descendants.Contains(x.SpecimenID.Value) && x.ResultValue != "", ct))
                throw new InvalidOperationException("Results from this tube have been imported. Reconcile them before rejecting the specimen.");
            tube.Status = "Rejected";
            foreach (var child in await db.LabSpecimens.Where(x => descendants.Contains(x.ID) && x.ID != id && x.Status != "Rejected" && x.Status != "Replaced").ToListAsync(ct))
            {
                child.Status = "Rejected";
                db.LabSpecimenEvents.Add(new() { SpecimenID = child.ID, Action = "Parent rejected", UserID = user, Reason = "See rejection of parent tube " + tube.Barcode, At = now });
            }
        }
        else if (action == "Label print requested")
        {
            if (tube.Status is "Rejected" or "Replaced") throw new InvalidOperationException("A rejected or replaced barcode cannot be reprinted for use.");
            if (!await db.EmergencyMemos.AnyAsync(x => x.ID == tube.MemoID && x.PatientID == tube.PatientID, ct))
                throw new InvalidOperationException("Patient identity changed. Reconcile the bill before reprinting.");
        }
        else throw new InvalidOperationException("This specimen cannot advance using that action. Refresh its status.");
        if (action is "Collect" or "Recollect" or "Receive")
        {
            foreach (var service in tube.Tests.Select(x => x.ServiceID).Distinct())
            {
                var tracking = await db.LabSampleCollections.SingleOrDefaultAsync(x => x.MemoID == tube.MemoID && x.ServiceID == service, ct);
                if (tracking == null) { tracking = new() { MemoID = tube.MemoID, ServiceID = service }; db.LabSampleCollections.Add(tracking); }
                if (tracking.Status != "Completed")
                {
                    tracking.Status = tube.Status; tracking.SpecimenType = tube.SpecimenType;
                    tracking.CollectedAt = tube.CollectedAt; tracking.CollectedBy = tube.CollectedBy;
                    if (action == "Receive") { tracking.ReceivedAt = now; tracking.ReceivedBy = user; }
                    if (action == "Recollect") { tracking.ReceivedAt = null; tracking.ReceivedBy = null; }
                }
            }
        }
        db.LabSpecimenEvents.Add(new() { SpecimenID = id, Action = action, UserID = user, Reason = Clean(reason) });
        await db.SaveChangesAsync(ct);
    }

    internal static async Task<bool> AncestorsUsableAsync(HpmDbContext db, LabSpecimen tube, CancellationToken ct)
    {
        var seen = new HashSet<long> { tube.ID };
        while (tube.ParentID is { } parent)
        {
            if (!seen.Add(parent)) return false;
            var next = await db.LabSpecimens.SingleOrDefaultAsync(x => x.ID == parent, ct);
            if (next == null || next.MemoID != tube.MemoID || next.PatientID != tube.PatientID || next.Status != "Received") return false;
            tube = next;
        }
        return true;
    }

    private static string Shorten(string text) => text.Length <= 300 ? text : text[..297] + "...";
    private static string Clean(string reason) => reason.Trim().Length <= 300 ? reason.Trim() : throw new ArgumentException("Reason must be at most 300 characters.");
}
