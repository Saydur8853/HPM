using System.Data;
using System.Globalization;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

/// <summary>
/// Discount cards: numbered DC70000001, DC70000002… A card is created with its campaign, validity, discounts and use
/// limit; duplicates copy those terms under new numbers. A card carries one discount per group of service categories
/// (Imaging 10%, Pathology 20%, all other services 5% …). Scanning a card at patient registration links it to that
/// patient (the holder); each use is kept in the card's history. The discount itself is entered by the person billing.
/// </summary>
public sealed class DiscountCardService(IDbContextFactory<HpmDbContext> factory)
{
    public const string Prefix = "DC";
    public const int FirstNumber = 70000001;
    public const int MaxCopies = 500;
    public const int MaxRates = 10;
    public const string AllServices = "All services";
    public const string AllOtherServices = "All other services";

    /// <summary>One discount: for the listed service categories, or with none, for every service the others do not cover.</summary>
    public sealed record RateTerms(string Label, IReadOnlyList<int> CategoryIDs, string DiscountType, decimal DiscountValue);

    public sealed record CardTerms(string CampaignName, DateTime ValidFrom, DateTime ValidTo, IReadOnlyList<RateTerms> Rates, int? UseLimit);

    /// <summary>A service category a discount can cover, with how many services it has.</summary>
    public sealed record CategoryOption(int ID, string Name, int Services);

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
        if (terms.UseLimit is < 1) return "Limited uses must be at least 1.";
        if (terms.Rates.Count == 0) return "Add at least one discount.";
        if (terms.Rates.Count > MaxRates) return $"A card can have up to {MaxRates} discounts.";
        var seen = new HashSet<int>();
        foreach (var rate in terms.Rates)
        {
            if (rate.DiscountType is not (DiscountCardTypes.Percent or DiscountCardTypes.Amount)) return "Choose each discount in % or in Taka.";
            // 0 is allowed: a card for identification or a campaign without a price cut.
            if (rate.DiscountValue < 0) return "A discount cannot be negative.";
            if (rate.DiscountType == DiscountCardTypes.Percent && rate.DiscountValue > 100) return "A % discount cannot be more than 100.";
            if ((rate.Label ?? "").Trim().Length > 60) return "Keep each discount name within 60 characters.";
            if (rate.CategoryIDs.Any(id => !seen.Add(id))) return "A service category can be in only one discount of the card.";
        }
        if (terms.Rates.Count(r => r.CategoryIDs.Count == 0) > 1) return "Only one discount can be for all other services.";
        return null;
    }

    /// <summary>"10%" or "Tk 500".</summary>
    public static string ValueText(DiscountCardRate rate) => rate.DiscountType == DiscountCardTypes.Percent
        ? $"{rate.DiscountValue.ToString("0.##", CultureInfo.InvariantCulture)}%"
        : $"Tk {rate.DiscountValue.ToString("#,##0.##", CultureInfo.InvariantCulture)}";

    /// <summary>"Imaging 10% · Pathology 20%", or just "10%" for a card with one discount on all services.</summary>
    public static string DiscountText(DiscountCard card)
    {
        var rates = Ordered(card);
        if (rates.Count == 0) return "—";
        if (rates.Count == 1 && rates[0].CategoryIDs.Length == 0) return ValueText(rates[0]);
        return string.Join(" · ", rates.Select(r => $"{r.Label} {ValueText(r)}"));
    }

    public static List<DiscountCardRate> Ordered(DiscountCard card) => card.Rates.OrderBy(r => r.SortOrder).ThenBy(r => r.ID).ToList();

    public static string UsesText(DiscountCard card) => card.UseLimit is { } limit ? $"{limit} use{(limit == 1 ? "" : "s")}" : "Unlimited uses";

    /// <summary>Inactive, Active, Not yet valid, Expired or Uses finished, for the given day.</summary>
    public static string Status(DiscountCard card, int uses, DateTime today)
    {
        if (!card.IsActive) return "Inactive";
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
        return ResilientTransaction.ExecuteAsync(factory, async db => await AddCardsAsync(db, await NamedAsync(db, terms, ct), count, user, null, ct), IsolationLevel.Serializable, ct);
    }

    /// <summary>Changes a card's campaign, validity, discounts and use limit; its number, holder and history stay.</summary>
    public Task UpdateAsync(int cardId, CardTerms terms, CancellationToken ct = default)
    {
        if (ValidateTerms(terms) is { } problem) throw new ArgumentException(problem);
        return ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var card = await db.DiscountCards.Include(x => x.Rates).SingleOrDefaultAsync(x => x.ID == cardId, ct)
                ?? throw new ArgumentException("The card was not found.");
            var uses = await db.DiscountCardUses.CountAsync(x => x.CardID == cardId && x.Action == DiscountCardActions.Used, ct);
            if (terms.UseLimit is { } limit && limit < uses)
                throw new InvalidOperationException($"Discount card {card.CardNo} has already been used {uses} times; the use limit cannot be lower.");
            var named = await NamedAsync(db, terms, ct);
            card.CampaignName = named.CampaignName.Trim();
            card.ValidFrom = named.ValidFrom.Date;
            card.ValidTo = named.ValidTo.Date;
            card.UseLimit = named.UseLimit;
            db.DiscountCardRates.RemoveRange(card.Rates);
            card.Rates = NewRates(named.Rates);
            await db.SaveChangesAsync(ct);
            return true;
        }, IsolationLevel.Serializable, ct);
    }

    /// <summary>A deactivated card cannot be linked or used; activating it gives it back its validity and uses.</summary>
    public Task SetActiveAsync(int cardId, bool active, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var card = await db.DiscountCards.SingleOrDefaultAsync(x => x.ID == cardId, ct) ?? throw new ArgumentException("The card was not found.");
            card.IsActive = active;
            await db.SaveChangesAsync(ct);
            return true;
        }, IsolationLevel.Serializable, ct);

    /// <summary>The service categories that have services, for choosing what each discount covers.</summary>
    public async Task<List<CategoryOption>> CategoriesAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var counts = await db.Services.AsNoTracking().Where(s => s.CategoryID != null).GroupBy(s => s.CategoryID!.Value)
            .Select(g => new { ID = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.ID, x => x.Count, ct);
        var categories = await db.ServiceCategories.AsNoTracking().Select(c => new { c.ID, c.Name }).ToListAsync(ct);
        return categories.Where(c => counts.ContainsKey(c.ID))
            .Select(c => new CategoryOption(c.ID, (c.Name ?? "").Trim(), counts[c.ID]))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // A discount without a name is named after its categories, or "All services" / "All other services".
    private static async Task<CardTerms> NamedAsync(HpmDbContext db, CardTerms terms, CancellationToken ct)
    {
        var ids = terms.Rates.SelectMany(r => r.CategoryIDs).Distinct().ToArray();
        var names = await db.ServiceCategories.AsNoTracking().Where(c => ids.Contains(c.ID)).ToDictionaryAsync(c => c.ID, c => (c.Name ?? "").Trim(), ct);
        var missing = ids.FirstOrDefault(id => !names.ContainsKey(id));
        if (missing != 0) throw new ArgumentException($"Service category {missing} was not found.");
        var rates = terms.Rates.Select(r =>
        {
            var label = (r.Label ?? "").Trim();
            if (label.Length == 0)
                label = r.CategoryIDs.Count == 0 ? (terms.Rates.Count == 1 ? AllServices : AllOtherServices)
                    : string.Join(", ", r.CategoryIDs.Select(id => names[id]));
            return r with { Label = label.Length > 60 ? label[..57] + "…" : label };
        }).ToList();
        return terms with { Rates = rates };
    }

    // Category discounts first, in the order given; the one for all other services last.
    private static List<DiscountCardRate> NewRates(IEnumerable<RateTerms> rates) =>
        rates.OrderBy(r => r.CategoryIDs.Count == 0).Select((r, i) => new DiscountCardRate
        {
            Label = r.Label,
            CategoryIDs = DiscountCardRate.JoinCategories(r.CategoryIDs),
            DiscountType = r.DiscountType,
            DiscountValue = r.DiscountValue,
            SortOrder = i + 1
        }).ToList();

    public static CardTerms TermsOf(DiscountCard card) => new(card.CampaignName, card.ValidFrom, card.ValidTo,
        Ordered(card).Select(r => new RateTerms(r.Label, r.Categories, r.DiscountType, r.DiscountValue)).ToList(), card.UseLimit);

    /// <summary>New cards with the same campaign, validity, discount and use limit as this one, under new numbers.</summary>
    public Task<List<DiscountCard>> DuplicateAsync(int cardId, int count, int user, CancellationToken ct = default)
    {
        if (count is < 1 or > MaxCopies) throw new ArgumentException($"Duplicate between 1 and {MaxCopies} cards at a time.");
        return ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var source = await db.DiscountCards.AsNoTracking().Include(x => x.Rates).SingleOrDefaultAsync(x => x.ID == cardId, ct)
                ?? throw new ArgumentException("The card was not found.");
            return await AddCardsAsync(db, TermsOf(source), count, user, source.ID, ct);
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
            Rates = NewRates(terms.Rates),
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
        var query = db.DiscountCards.AsNoTracking().Include(x => x.Rates).AsSplitQuery();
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
        var card = await db.DiscountCards.AsNoTracking().Include(x => x.Rates).SingleOrDefaultAsync(x => x.CardNo == number, ct);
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
    /// linked to someone else, and be active. <paramref name="patientId"/> is null for a patient not saved yet.
    /// </summary>
    public static async Task<(DiscountCard? Card, string? Problem)> CheckLinkAsync(HpmDbContext db, string? cardNo, string? patientId, DateTime today, CancellationToken ct = default)
    {
        var number = NormalizeCardNo(cardNo);
        var card = number.Length == 0 ? null : await db.DiscountCards.Include(x => x.Rates).SingleOrDefaultAsync(x => x.CardNo == number, ct);
        if (card == null) return (null, $"Discount card {number} was not found.");
        if (!card.IsActive) return (card, $"Discount card {card.CardNo} is deactivated.");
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
                    "Inactive" => $"Discount card {card.CardNo} is deactivated.",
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
            var card = await db.DiscountCards.Include(x => x.Rates).SingleOrDefaultAsync(x => x.ID == cardId, ct) ?? throw new ArgumentException("The card was not found.");
            if (card.PatientID != null || await db.DiscountCardUses.AnyAsync(x => x.CardID == cardId, ct))
                throw new InvalidOperationException($"Discount card {card.CardNo} has been linked or used, so it is kept. Deactivate it instead.");
            db.DiscountCards.Remove(card);
            await db.SaveChangesAsync(ct);
            return true;
        }, IsolationLevel.Serializable, ct);
}
