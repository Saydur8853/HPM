using System.Data;
using System.Globalization;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

/// <summary>
/// Discount cards: numbered DC70000001, DC70000002… A card is created with its campaign, validity, discount and use
/// limit; duplicates copy those terms under new numbers. Scanning a card at patient registration links it to that
/// patient (the holder); each use is kept in the card's history. The discount itself is entered by the person billing.
/// </summary>
public sealed class DiscountCardService(IDbContextFactory<HpmDbContext> factory)
{
    public const string Prefix = "DC";
    public const int FirstNumber = 70000001;
    public const int MaxCopies = 500;

    public sealed record CardTerms(string CampaignName, DateTime ValidFrom, DateTime ValidTo, string DiscountType, decimal DiscountValue, int? UseLimit);

    /// <summary>A card with its holder's name and how often it has been used.</summary>
    public sealed record CardRow(DiscountCard Card, string? HolderName, int Uses, DateTime? LastUsedAt);

    public sealed record CardHistoryEntry(DateTime At, string Action, string? PatientID, string? PatientName, int UserID);

    public sealed record CardDetail(CardRow Row, IReadOnlyList<CardHistoryEntry> History);

    public static string NormalizeCardNo(string? text) => (text ?? "").Trim().ToUpperInvariant();

    /// <summary>The terms' problem, or null when they can be saved.</summary>
    public static string? ValidateTerms(CardTerms terms)
    {
        if (string.IsNullOrWhiteSpace(terms.CampaignName)) return "Enter the campaign name.";
        if (terms.CampaignName.Trim().Length > 150) return "Keep the campaign name within 150 characters.";
        if (terms.ValidTo.Date < terms.ValidFrom.Date) return "The validity end date must be on or after its start date.";
        if (terms.DiscountType is not (DiscountCardTypes.Percent or DiscountCardTypes.Amount)) return "Choose a discount in % or in Taka.";
        if (terms.DiscountValue <= 0) return "Enter the discount.";
        if (terms.DiscountType == DiscountCardTypes.Percent && terms.DiscountValue > 100) return "A % discount cannot be more than 100.";
        if (terms.UseLimit is < 1) return "Limited uses must be at least 1.";
        return null;
    }

    public static string DiscountText(DiscountCard card) => card.DiscountType == DiscountCardTypes.Percent
        ? $"{card.DiscountValue.ToString("0.##", CultureInfo.InvariantCulture)}%"
        : $"Tk {card.DiscountValue.ToString("#,##0.##", CultureInfo.InvariantCulture)}";

    public static string UsesText(DiscountCard card) => card.UseLimit is { } limit ? $"{limit} use{(limit == 1 ? "" : "s")}" : "Unlimited";

    /// <summary>Active, Not yet valid, Expired or Uses finished, for the given day.</summary>
    public static string Status(DiscountCard card, int uses, DateTime today)
    {
        if (today.Date > card.ValidTo.Date) return "Expired";
        if (today.Date < card.ValidFrom.Date) return "Not yet valid";
        if (card.UseLimit is { } limit && uses >= limit) return "Uses finished";
        return "Active";
    }

    /// <summary>Creates one card, or several with the same terms.</summary>
    public Task<List<DiscountCard>> CreateAsync(CardTerms terms, int count, int user, CancellationToken ct = default)
    {
        if (ValidateTerms(terms) is { } problem) throw new ArgumentException(problem);
        if (count is < 1 or > MaxCopies) throw new ArgumentException($"Create between 1 and {MaxCopies} cards at a time.");
        return ResilientTransaction.ExecuteAsync(factory, db => AddCardsAsync(db, terms, count, user, null, ct), IsolationLevel.Serializable, ct);
    }

    /// <summary>New cards with the same campaign, validity, discount and use limit as this one, under new numbers.</summary>
    public Task<List<DiscountCard>> DuplicateAsync(int cardId, int count, int user, CancellationToken ct = default)
    {
        if (count is < 1 or > MaxCopies) throw new ArgumentException($"Duplicate between 1 and {MaxCopies} cards at a time.");
        return ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var source = await db.DiscountCards.AsNoTracking().SingleOrDefaultAsync(x => x.ID == cardId, ct)
                ?? throw new ArgumentException("The card was not found.");
            var terms = new CardTerms(source.CampaignName, source.ValidFrom, source.ValidTo, source.DiscountType, source.DiscountValue, source.UseLimit);
            return await AddCardsAsync(db, terms, count, user, source.ID, ct);
        }, IsolationLevel.Serializable, ct);
    }

    private static async Task<List<DiscountCard>> AddCardsAsync(HpmDbContext db, CardTerms terms, int count, int user, int? copiedFrom, CancellationToken ct)
    {
        if (db.Database.IsSqlServer()) await SqlServerConcurrency.AcquireTransactionLockAsync(db, "HPM:DiscountCardNo", ct);
        var next = await NextNumberAsync(db, ct);
        if (next + count - 1 > 99999999) throw new InvalidOperationException("Discount card numbers have run out for the DC format.");
        var now = DateTime.Now;
        var cards = Enumerable.Range(0, count).Select(i => new DiscountCard
        {
            CardNo = Prefix + (next + i).ToString(CultureInfo.InvariantCulture),
            CampaignName = terms.CampaignName.Trim(),
            ValidFrom = terms.ValidFrom.Date,
            ValidTo = terms.ValidTo.Date,
            DiscountType = terms.DiscountType,
            DiscountValue = terms.DiscountValue,
            UseLimit = terms.UseLimit,
            CreatedAt = now,
            CreatedBy = user,
            CopiedFromID = copiedFrom
        }).ToList();
        db.DiscountCards.AddRange(cards);
        await db.SaveChangesAsync(ct);
        return cards;
    }

    private static async Task<int> NextNumberAsync(HpmDbContext db, CancellationToken ct)
    {
        // Card numbers have a fixed length, so the largest text is the largest number.
        var last = await db.DiscountCards.Where(x => x.CardNo.StartsWith(Prefix) && x.CardNo.Length == 10)
            .OrderByDescending(x => x.CardNo).Select(x => x.CardNo).FirstOrDefaultAsync(ct);
        return last != null && int.TryParse(last[Prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= FirstNumber
            ? number + 1 : FirstNumber;
    }

    /// <summary>The latest cards, newest first; the search matches card number, campaign, patient ID or holder name.</summary>
    public async Task<List<CardRow>> ListAsync(string? search, int take = 300, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var term = (search ?? "").Trim();
        var holders = db.Registrations.Select(x => new { x.PatientID, x.Name });
        var query = db.DiscountCards.AsNoTracking();
        if (term.Length > 0)
            query = query.Where(x => x.CardNo.Contains(term) || x.CampaignName.Contains(term) || (x.PatientID != null && x.PatientID.Contains(term))
                || holders.Any(h => h.PatientID == x.PatientID && h.Name.Contains(term)));
        var cards = await query.OrderByDescending(x => x.ID).Take(take).ToListAsync(ct);
        return await RowsAsync(db, cards, ct);
    }

    public async Task<CardDetail?> FindAsync(string? cardNo, CancellationToken ct = default)
    {
        var number = NormalizeCardNo(cardNo);
        if (number.Length == 0) return null;
        await using var db = await factory.CreateDbContextAsync(ct);
        var card = await db.DiscountCards.AsNoTracking().SingleOrDefaultAsync(x => x.CardNo == number, ct);
        if (card == null) return null;
        var row = (await RowsAsync(db, [card], ct)).Single();
        var events = await db.DiscountCardUses.AsNoTracking().Where(x => x.CardID == card.ID).OrderByDescending(x => x.At).ThenByDescending(x => x.ID).ToListAsync(ct);
        var ids = events.Where(x => x.PatientID != null).Select(x => x.PatientID!).Distinct().ToArray();
        var names = await db.Registrations.AsNoTracking().Where(x => ids.Contains(x.PatientID)).ToDictionaryAsync(x => x.PatientID, x => x.Name, ct);
        return new CardDetail(row, events.Select(x => new CardHistoryEntry(x.At, x.Action, x.PatientID,
            x.PatientID != null && names.TryGetValue(x.PatientID, out var name) ? name : null, x.UserID)).ToList());
    }

    private static async Task<List<CardRow>> RowsAsync(HpmDbContext db, List<DiscountCard> cards, CancellationToken ct)
    {
        var cardIds = cards.Select(x => x.ID).ToArray();
        var uses = await db.DiscountCardUses.AsNoTracking().Where(x => cardIds.Contains(x.CardID) && x.Action == DiscountCardActions.Used)
            .GroupBy(x => x.CardID).Select(g => new { CardID = g.Key, Count = g.Count(), Last = g.Max(x => x.At) })
            .ToDictionaryAsync(x => x.CardID, ct);
        var patientIds = cards.Where(x => x.PatientID != null).Select(x => x.PatientID!).Distinct().ToArray();
        var names = await db.Registrations.AsNoTracking().Where(x => patientIds.Contains(x.PatientID)).ToDictionaryAsync(x => x.PatientID, x => x.Name, ct);
        return cards.Select(c => new CardRow(c,
            c.PatientID != null && names.TryGetValue(c.PatientID, out var name) ? name : null,
            uses.TryGetValue(c.ID, out var u) ? u.Count : 0,
            uses.TryGetValue(c.ID, out var last) ? last.Last : null)).ToList();
    }

    /// <summary>
    /// Why this card cannot be linked to the patient, or null when it can: it must exist, not be expired and not be
    /// linked to someone else. <paramref name="patientId"/> is null for a patient not saved yet.
    /// </summary>
    public static async Task<(DiscountCard? Card, string? Problem)> CheckLinkAsync(HpmDbContext db, string? cardNo, string? patientId, DateTime today, CancellationToken ct = default)
    {
        var number = NormalizeCardNo(cardNo);
        var card = number.Length == 0 ? null : await db.DiscountCards.SingleOrDefaultAsync(x => x.CardNo == number, ct);
        if (card == null) return (null, $"Discount card {number} was not found.");
        if (today.Date > card.ValidTo.Date) return (card, $"Discount card {card.CardNo} expired on {card.ValidTo:dd/MM/yyyy}.");
        if (card.PatientID != null && card.PatientID != patientId) return (card, $"Discount card {card.CardNo} is already linked to patient {card.PatientID}.");
        return (card, null);
    }

    /// <summary>Links the card to the patient inside the caller's transaction (patient registration).</summary>
    public static async Task<DiscountCard> LinkAsync(HpmDbContext db, string? cardNo, string patientId, int user, CancellationToken ct = default)
    {
        var (card, problem) = await CheckLinkAsync(db, cardNo, patientId, DateTime.Today, ct);
        if (problem != null) throw new InvalidOperationException(problem);
        if (card!.PatientID == patientId) return card;
        card.PatientID = patientId;
        card.LinkedAt = DateTime.Now;
        card.LinkedBy = user;
        db.DiscountCardUses.Add(new DiscountCardUse { CardID = card.ID, Action = DiscountCardActions.Linked, PatientID = patientId, UserID = user, At = card.LinkedAt.Value });
        await db.SaveChangesAsync(ct);
        return card;
    }

    /// <summary>Links an existing patient to the card (from the Discount Card page).</summary>
    public Task LinkToPatientAsync(string? cardNo, string? patientId, int user, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var id = (patientId ?? "").Trim().ToUpperInvariant();
            if (id.Length == 0 || !await db.Registrations.AnyAsync(x => x.PatientID == id, ct))
                throw new ArgumentException($"Patient {id} was not found.");
            await LinkAsync(db, cardNo, id, user, ct);
            return true;
        }, IsolationLevel.Serializable, ct);

    /// <summary>Keeps one use of the card in its history. The card must be valid today and have uses left.</summary>
    public Task<DiscountCardUse> RecordUseAsync(string? cardNo, int user, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var number = NormalizeCardNo(cardNo);
            var card = await db.DiscountCards.SingleOrDefaultAsync(x => x.CardNo == number, ct)
                ?? throw new ArgumentException($"Discount card {number} was not found.");
            var uses = await db.DiscountCardUses.CountAsync(x => x.CardID == card.ID && x.Action == DiscountCardActions.Used, ct);
            var status = Status(card, uses, DateTime.Today);
            if (status != "Active")
                throw new InvalidOperationException(status switch
                {
                    "Expired" => $"Discount card {card.CardNo} expired on {card.ValidTo:dd/MM/yyyy}.",
                    "Not yet valid" => $"Discount card {card.CardNo} is valid from {card.ValidFrom:dd/MM/yyyy}.",
                    _ => $"Discount card {card.CardNo} has no uses left ({UsesText(card)})."
                });
            var use = new DiscountCardUse { CardID = card.ID, Action = DiscountCardActions.Used, PatientID = card.PatientID, UserID = user, At = DateTime.Now };
            db.DiscountCardUses.Add(use);
            await db.SaveChangesAsync(ct);
            return use;
        }, IsolationLevel.Serializable, ct);

    /// <summary>Deletes a card made by mistake: only one that was never linked or used.</summary>
    public Task DeleteAsync(int cardId, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var card = await db.DiscountCards.SingleOrDefaultAsync(x => x.ID == cardId, ct) ?? throw new ArgumentException("The card was not found.");
            if (card.PatientID != null || await db.DiscountCardUses.AnyAsync(x => x.CardID == cardId, ct))
                throw new InvalidOperationException($"Discount card {card.CardNo} has been linked or used, so it is kept.");
            db.DiscountCards.Remove(card);
            await db.SaveChangesAsync(ct);
            return true;
        }, IsolationLevel.Serializable, ct);
}
