using System.Data;
using System.Globalization;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

/// <summary>
/// Discount cards: numbered DC70000001, DC70000002… A campaign is made first with its name, validity, discounts and use
/// limit; its cards are then made with only who each is for (holder name, phone, sex, all optional) and get a copy of the
/// campaign's terms. Changing the campaign changes all its cards. Duplicates copy the terms, not the holder, under new
/// numbers. A card carries one discount per group of service categories (Imaging 10%, Pathology 20%, all other
/// services 5% …). Scanning a card links it to one or more patients: the patients registered with the holder's phone are
/// offered, otherwise registration opens with the holder's details. Each link and use is kept in the card's history.
/// The discount itself is entered by the person billing.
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

    public sealed record CardTerms(string CampaignName, DateTime ValidFrom, DateTime ValidTo, IReadOnlyList<RateTerms> Rates, int? UseLimit,
        string? HolderName = null, string? HolderPhone = null, string? HolderSex = null);

    public static readonly string[] Sexes = ["Male", "Female", "Other"];

    /// <summary>What a campaign gives each of its cards.</summary>
    public sealed record CampaignTerms(string Name, DateTime ValidFrom, DateTime ValidTo, IReadOnlyList<RateTerms> Rates, int? UseLimit);

    /// <summary>A campaign with how many cards it has, how many are linked to a patient, and how often they were used.</summary>
    public sealed record CampaignRow(DiscountCampaign Campaign, int Cards, int Linked, int Uses);

    /// <summary>Running, Upcoming or Ended, for the given day.</summary>
    public static string CampaignStatus(DiscountCampaign campaign, DateTime today) =>
        today.Date > campaign.ValidTo.Date ? "Ended" : today.Date < campaign.ValidFrom.Date ? "Upcoming" : "Running";

    public static List<DiscountCampaignRate> Ordered(DiscountCampaign campaign) => campaign.Rates.OrderBy(r => r.SortOrder).ThenBy(r => r.ID).ToList();

    /// <summary>"10%" or "Tk 500".</summary>
    public static string ValueText(DiscountCampaignRate rate) => ValueText(rate.DiscountType, rate.DiscountValue);

    public static string UsesText(int? useLimit) => useLimit is { } limit ? $"{limit} use{(limit == 1 ? "" : "s")}" : "Unlimited uses";

    public static string? ValidateCampaign(CampaignTerms terms) => ValidateTerms(CardTermsOf(terms));

    /// <summary>The holder's problem (name, phone, sex), or null when they can be saved. All three are optional.</summary>
    public static string? ValidateHolder(string? name, string? phone, string? sex)
    {
        if ((name ?? "").Trim().Length > 100) return "Keep the card holder's name within 100 characters.";
        var digits = (phone ?? "").Trim();
        if (digits.Length > 0 && (digits.Length > 20 || !digits.All(c => char.IsAsciiDigit(c) || c is '+' or '-' or ' ') || PhoneKey(digits).Length < 6))
            return "Enter the card holder's phone number in digits.";
        if (!string.IsNullOrWhiteSpace(sex) && !Sexes.Contains(sex.Trim())) return "Choose the card holder's sex: Male, Female or Other.";
        return null;
    }

    private static CardTerms CardTermsOf(CampaignTerms terms, string? holderName = null, string? holderPhone = null, string? holderSex = null) =>
        new(terms.Name, terms.ValidFrom, terms.ValidTo, terms.Rates, terms.UseLimit, holderName, holderPhone, holderSex);

    public static CampaignTerms TermsOf(DiscountCampaign campaign) => new(campaign.Name, campaign.ValidFrom, campaign.ValidTo,
        Ordered(campaign).Select(r => new RateTerms(r.Label, r.Categories, r.DiscountType, r.DiscountValue)).ToList(), campaign.UseLimit);

    /// <summary>A service category a discount can cover, with how many services it has.</summary>
    public sealed record CategoryOption(int ID, string Name, int Services);

    /// <summary>A patient a card is linked to.</summary>
    public sealed record CardHolderRow(string PatientID, string? Name);

    /// <summary>A card with the patients it is linked to and how often it has been used.</summary>
    public sealed record CardRow(DiscountCard Card, IReadOnlyList<CardHolderRow> Holders, int Uses, DateTime? LastUsedAt)
    {
        /// <summary>"Ashraful Islam", or "Ashraful Islam +2" for a family.</summary>
        public string? HolderName => Holders.Count == 0 ? null
            : (Holders[0].Name ?? Holders[0].PatientID) + (Holders.Count > 1 ? $" +{Holders.Count - 1}" : "");
    }

    /// <summary>A registered patient offered when a card is scanned: linked already, or registered with the holder's phone.</summary>
    public sealed record ScanPatient(string PatientID, string Name, string? Contact, string? Sex, bool Linked, bool NameMatches);

    /// <summary>
    /// A scanned card: why it cannot be used (null when it can), the patients it is linked to and the ones registered
    /// with its holder's phone, linked first, then a name like the holder's.
    /// </summary>
    public sealed record CardScan(DiscountCard? Card, string? Problem, IReadOnlyList<ScanPatient> Patients);

    /// <summary>DC and eight digits: a discount card number rather than a patient ID or phone.</summary>
    public static bool LooksLikeCardNo(string? text)
    {
        var t = NormalizeCardNo(text);
        return t.Length == 10 && t.StartsWith(Prefix, StringComparison.Ordinal) && t[2..].All(char.IsAsciiDigit);
    }

    /// <summary>A Bangladesh mobile number as 01XXXXXXXXX (from +8801…, 8801…, 1…), or the digits as given.</summary>
    public static string PhoneKey(string? phone)
    {
        var digits = new string((phone ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digits.StartsWith("880", StringComparison.Ordinal) && digits.Length == 13) digits = "0" + digits[3..];
        else if (digits.Length == 10 && digits[0] == '1') digits = "0" + digits;
        return digits;
    }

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
        return ValidateHolder(terms.HolderName, terms.HolderPhone, terms.HolderSex);
    }

    /// <summary>"10%" or "Tk 500".</summary>
    public static string ValueText(DiscountCardRate rate) => ValueText(rate.DiscountType, rate.DiscountValue);

    private static string ValueText(string type, decimal value) => type == DiscountCardTypes.Percent
        ? $"{value.ToString("0.##", CultureInfo.InvariantCulture)}%"
        : $"Tk {value.ToString("#,##0.##", CultureInfo.InvariantCulture)}";

    /// <summary>"Imaging 10% · Pathology 20%", or just "10%" for a card with one discount on all services.</summary>
    public static string DiscountText(DiscountCard card)
    {
        var rates = Ordered(card);
        if (rates.Count == 0) return "—";
        if (rates.Count == 1 && rates[0].CategoryIDs.Length == 0) return ValueText(rates[0]);
        return string.Join(" · ", rates.Select(r => $"{r.Label} {ValueText(r)}"));
    }

    public static List<DiscountCardRate> Ordered(DiscountCard card) => card.Rates.OrderBy(r => r.SortOrder).ThenBy(r => r.ID).ToList();

    public static string UsesText(DiscountCard card) => UsesText(card.UseLimit);

    /// <summary>Inactive, Active, Not yet valid, Expired or Uses finished, for the given day.</summary>
    public static string Status(DiscountCard card, int uses, DateTime today)
    {
        if (!card.IsActive) return "Inactive";
        if (today.Date > card.ValidTo.Date) return "Expired";
        if (today.Date < card.ValidFrom.Date) return "Not yet valid";
        if (card.UseLimit is { } limit && uses >= limit) return "Uses finished";
        return "Active";
    }

    /// <summary>Creates one card, or several with the same terms, under the campaign of that name (made if there is none).</summary>
    public Task<List<DiscountCard>> CreateAsync(CardTerms terms, int count, int user, CancellationToken ct = default)
    {
        if (ValidateTerms(terms) is { } problem) throw new ArgumentException(problem);
        if (count is < 1 or > MaxCopies) throw new ArgumentException($"Create between 1 and {MaxCopies} cards at a time.");
        return ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var named = await NamedAsync(db, terms, ct);
            var name = named.CampaignName.Trim();
            var campaign = await db.DiscountCampaigns.FirstOrDefaultAsync(x => x.Name == name, ct);
            if (campaign == null)
            {
                campaign = NewCampaign(new CampaignTerms(name, named.ValidFrom, named.ValidTo, named.Rates, named.UseLimit), user);
                db.DiscountCampaigns.Add(campaign);
                await db.SaveChangesAsync(ct);
            }
            return await AddCardsAsync(db, named, count, user, null, campaign.ID, ct);
        }, IsolationLevel.Serializable, ct);
    }

    // ── Campaigns ─────────────────────────────────────────────────────────

    /// <summary>The campaigns, newest first, with their card counts; the search matches the campaign name.</summary>
    public async Task<List<CampaignRow>> CampaignsAsync(string? search = null, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var term = (search ?? "").Trim();
        var query = db.DiscountCampaigns.AsNoTracking().Include(x => x.Rates).AsSplitQuery();
        if (term.Length > 0) query = query.Where(x => x.Name.Contains(term));
        var campaigns = await query.OrderByDescending(x => x.ID).ToListAsync(ct);
        var ids = campaigns.Select(x => x.ID).ToArray();
        var cards = await db.DiscountCards.AsNoTracking().Where(x => x.CampaignID != null && ids.Contains(x.CampaignID.Value))
            .GroupBy(x => x.CampaignID!.Value)
            .Select(g => new { ID = g.Key, Count = g.Count(), Linked = g.Count(x => x.PatientID != null) })
            .ToDictionaryAsync(x => x.ID, ct);
        var uses = await (from u in db.DiscountCardUses
                          join c in db.DiscountCards on u.CardID equals c.ID
                          where u.Action == DiscountCardActions.Used && c.CampaignID != null && ids.Contains(c.CampaignID.Value)
                          group u by c.CampaignID!.Value into g
                          select new { ID = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.ID, x => x.Count, ct);
        return campaigns.Select(c => new CampaignRow(c,
            cards.TryGetValue(c.ID, out var k) ? k.Count : 0,
            cards.TryGetValue(c.ID, out var l) ? l.Linked : 0,
            uses.GetValueOrDefault(c.ID))).ToList();
    }

    public async Task<DiscountCampaign?> FindCampaignAsync(int id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.DiscountCampaigns.AsNoTracking().Include(x => x.Rates).SingleOrDefaultAsync(x => x.ID == id, ct);
    }

    /// <summary>A new campaign; its cards are made under it afterwards.</summary>
    public Task<DiscountCampaign> CreateCampaignAsync(CampaignTerms terms, int user, CancellationToken ct = default)
    {
        if (ValidateCampaign(terms) is { } problem) throw new ArgumentException(problem);
        return ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var named = await NamedAsync(db, CardTermsOf(terms), ct);
            var campaign = NewCampaign(new CampaignTerms(named.CampaignName.Trim(), named.ValidFrom, named.ValidTo, named.Rates, named.UseLimit), user);
            db.DiscountCampaigns.Add(campaign);
            await db.SaveChangesAsync(ct);
            return campaign;
        }, IsolationLevel.Serializable, ct);
    }

    /// <summary>Changes the campaign and every card made under it (name, validity, discounts, use limit).</summary>
    public Task UpdateCampaignAsync(int campaignId, CampaignTerms terms, CancellationToken ct = default)
    {
        if (ValidateCampaign(terms) is { } problem) throw new ArgumentException(problem);
        return ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var campaign = await db.DiscountCampaigns.Include(x => x.Rates).SingleOrDefaultAsync(x => x.ID == campaignId, ct)
                ?? throw new ArgumentException("The campaign was not found.");
            var named = await NamedAsync(db, CardTermsOf(terms), ct);
            var cards = await db.DiscountCards.Include(x => x.Rates).Where(x => x.CampaignID == campaignId).ToListAsync(ct);
            if (named.UseLimit is { } limit && cards.Count > 0)
            {
                var cardIds = cards.Select(x => x.ID).ToArray();
                var most = await db.DiscountCardUses.Where(x => cardIds.Contains(x.CardID) && x.Action == DiscountCardActions.Used)
                    .GroupBy(x => x.CardID).Select(g => g.Count()).OrderByDescending(x => x).FirstOrDefaultAsync(ct);
                if (limit < most) throw new InvalidOperationException($"A card of this campaign has already been used {most} times; the use limit cannot be lower.");
            }
            campaign.Name = named.CampaignName.Trim();
            campaign.ValidFrom = named.ValidFrom.Date;
            campaign.ValidTo = named.ValidTo.Date;
            campaign.UseLimit = named.UseLimit;
            db.DiscountCampaignRates.RemoveRange(campaign.Rates);
            campaign.Rates = NewCampaignRates(named.Rates);
            foreach (var card in cards)
            {
                card.CampaignName = campaign.Name;
                card.ValidFrom = campaign.ValidFrom;
                card.ValidTo = campaign.ValidTo;
                card.UseLimit = campaign.UseLimit;
                db.DiscountCardRates.RemoveRange(card.Rates);
                card.Rates = NewRates(named.Rates);
            }
            await db.SaveChangesAsync(ct);
            return true;
        }, IsolationLevel.Serializable, ct);
    }

    /// <summary>Deletes a campaign made by mistake: only one without cards.</summary>
    public Task DeleteCampaignAsync(int campaignId, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var campaign = await db.DiscountCampaigns.Include(x => x.Rates).SingleOrDefaultAsync(x => x.ID == campaignId, ct)
                ?? throw new ArgumentException("The campaign was not found.");
            if (await db.DiscountCards.AnyAsync(x => x.CampaignID == campaignId, ct))
                throw new InvalidOperationException($"Campaign {campaign.Name} has cards, so it is kept.");
            db.DiscountCampaigns.Remove(campaign);
            await db.SaveChangesAsync(ct);
            return true;
        }, IsolationLevel.Serializable, ct);

    /// <summary>Makes cards under the campaign: its terms, and who the card is for (name, phone, sex, all optional).</summary>
    public Task<List<DiscountCard>> CreateCardsAsync(int campaignId, string? holderName, string? holderPhone, string? holderSex, int count, int user, CancellationToken ct = default)
    {
        if (ValidateHolder(holderName, holderPhone, holderSex) is { } problem) throw new ArgumentException(problem);
        if (count is < 1 or > MaxCopies) throw new ArgumentException($"Create between 1 and {MaxCopies} cards at a time.");
        return ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var campaign = await db.DiscountCampaigns.AsNoTracking().Include(x => x.Rates).SingleOrDefaultAsync(x => x.ID == campaignId, ct)
                ?? throw new ArgumentException("The campaign was not found.");
            if (DateTime.Today > campaign.ValidTo.Date) throw new InvalidOperationException($"Campaign {campaign.Name} ended on {campaign.ValidTo:dd/MM/yyyy}.");
            return await AddCardsAsync(db, CardTermsOf(TermsOf(campaign), holderName, holderPhone, holderSex), count, user, null, campaign.ID, ct);
        }, IsolationLevel.Serializable, ct);
    }

    /// <summary>Changes who the card is for; its terms follow its campaign.</summary>
    public Task UpdateHolderAsync(int cardId, string? holderName, string? holderPhone, string? holderSex, CancellationToken ct = default)
    {
        if (ValidateHolder(holderName, holderPhone, holderSex) is { } problem) throw new ArgumentException(problem);
        return ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var card = await db.DiscountCards.SingleOrDefaultAsync(x => x.ID == cardId, ct) ?? throw new ArgumentException("The card was not found.");
            (card.HolderName, card.HolderPhone, card.HolderSex) = (Blank(holderName), Blank(holderPhone), Blank(holderSex));
            await db.SaveChangesAsync(ct);
            return true;
        }, IsolationLevel.Serializable, ct);
    }

    private static DiscountCampaign NewCampaign(CampaignTerms terms, int user) => new()
    {
        Name = terms.Name.Trim(),
        ValidFrom = terms.ValidFrom.Date,
        ValidTo = terms.ValidTo.Date,
        UseLimit = terms.UseLimit,
        Rates = NewCampaignRates(terms.Rates),
        CreatedAt = DateTime.Now,
        CreatedBy = user
    };

    private static List<DiscountCampaignRate> NewCampaignRates(IEnumerable<RateTerms> rates) =>
        NewRates(rates).Select(r => new DiscountCampaignRate
        {
            Label = r.Label,
            CategoryIDs = r.CategoryIDs,
            DiscountType = r.DiscountType,
            DiscountValue = r.DiscountValue,
            SortOrder = r.SortOrder
        }).ToList();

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
            (card.HolderName, card.HolderPhone, card.HolderSex) = Holder(named);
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

    private static (string? Name, string? Phone, string? Sex) Holder(CardTerms terms) =>
        (Blank(terms.HolderName), Blank(terms.HolderPhone), Blank(terms.HolderSex));

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // The terms only: a duplicate is a blank card of the same campaign, not made out to the same person.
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
            return await AddCardsAsync(db, TermsOf(source), count, user, source.ID, source.CampaignID, ct);
        }, IsolationLevel.Serializable, ct);
    }

    private static async Task<List<DiscountCard>> AddCardsAsync(HpmDbContext db, CardTerms terms, int count, int user, int? copiedFrom, int? campaignId, CancellationToken ct)
    {
        if (db.Database.IsSqlServer()) await SqlServerConcurrency.AcquireTransactionLockAsync(db, "HPM:DiscountCardNo", ct);
        var next = await NextNumberAsync(db, ct);
        if (next + count - 1 > 99999999) throw new InvalidOperationException("Discount card numbers have run out for the DC format.");
        var now = DateTime.Now;
        var (holderName, holderPhone, holderSex) = Holder(terms);
        var cards = Enumerable.Range(0, count).Select(i => new DiscountCard
        {
            HolderName = holderName,
            HolderPhone = holderPhone,
            HolderSex = holderSex,
            CardNo = Prefix + (next + i).ToString(CultureInfo.InvariantCulture),
            CampaignID = campaignId,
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

    /// <summary>The latest cards of one campaign (or of all with null), newest first; the search matches card number,
    /// campaign, the name or phone the card was made out to, or a linked patient's ID or name.</summary>
    public async Task<List<CardRow>> ListAsync(string? search, int? campaignId = null, int take = 300, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var term = (search ?? "").Trim();
        var query = db.DiscountCards.AsNoTracking().Include(x => x.Rates).AsSplitQuery();
        if (campaignId is { } cid) query = query.Where(x => x.CampaignID == cid);
        if (term.Length > 0)
        {
            var linked = from h in db.DiscountCardHolders
                         join r in db.Registrations on h.PatientID equals r.PatientID
                         where h.PatientID.Contains(term) || r.Name.Contains(term)
                         select h.CardID;
            query = query.Where(x => x.CardNo.Contains(term) || x.CampaignName.Contains(term)
                || (x.HolderName != null && x.HolderName.Contains(term)) || (x.HolderPhone != null && x.HolderPhone.Contains(term))
                || linked.Contains(x.ID));
        }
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
        var links = await db.DiscountCardHolders.AsNoTracking().Where(x => cardIds.Contains(x.CardID))
            .OrderBy(x => x.LinkedAt).ThenBy(x => x.ID).Select(x => new { x.CardID, x.PatientID }).ToListAsync(ct);
        var patientIds = links.Select(x => x.PatientID).Distinct().ToArray();
        var names = await db.Registrations.AsNoTracking().Where(x => patientIds.Contains(x.PatientID)).ToDictionaryAsync(x => x.PatientID, x => x.Name, ct);
        var holders = links.GroupBy(x => x.CardID).ToDictionary(g => g.Key,
            g => (IReadOnlyList<CardHolderRow>)g.Select(x => new CardHolderRow(x.PatientID, names.GetValueOrDefault(x.PatientID))).ToList());
        return cards.Select(c => new CardRow(c,
            holders.GetValueOrDefault(c.ID) ?? [],
            uses.TryGetValue(c.ID, out var u) ? u.Count : 0,
            uses.TryGetValue(c.ID, out var last) ? last.Last : null)).ToList();
    }

    /// <summary>
    /// Why this card cannot be linked, or null when it can: it must exist, be active and not be expired. A card may be
    /// linked to several patients (a family), so a card already linked to someone can be linked to another patient too.
    /// <paramref name="patientId"/> is null for a patient not saved yet.
    /// </summary>
    public static async Task<(DiscountCard? Card, string? Problem)> CheckLinkAsync(HpmDbContext db, string? cardNo, string? patientId, DateTime today, CancellationToken ct = default)
    {
        var number = NormalizeCardNo(cardNo);
        var card = number.Length == 0 ? null : await db.DiscountCards.Include(x => x.Rates).SingleOrDefaultAsync(x => x.CardNo == number, ct);
        if (card == null) return (null, $"Discount card {number} was not found.");
        if (!card.IsActive) return (card, $"Discount card {card.CardNo} is deactivated.");
        if (today.Date > card.ValidTo.Date) return (card, $"Discount card {card.CardNo} expired on {card.ValidTo:dd/MM/yyyy}.");
        return (card, null);
    }

    /// <summary>Links the card to the patient inside the caller's transaction (patient registration). Linked already: nothing changes.</summary>
    public static async Task<DiscountCard> LinkAsync(HpmDbContext db, string? cardNo, string patientId, int user, CancellationToken ct = default)
    {
        var (card, problem) = await CheckLinkAsync(db, cardNo, patientId, DateTime.Today, ct);
        if (problem != null) throw new InvalidOperationException(problem);
        if (await db.DiscountCardHolders.AnyAsync(x => x.CardID == card!.ID && x.PatientID == patientId, ct)) return card!;
        var now = DateTime.Now;
        db.DiscountCardHolders.Add(new DiscountCardHolder { CardID = card!.ID, PatientID = patientId, LinkedAt = now, LinkedBy = user });
        if (card.PatientID == null)
        {
            card.PatientID = patientId;
            card.LinkedAt = now;
            card.LinkedBy = user;
        }
        db.DiscountCardUses.Add(new DiscountCardUse { CardID = card.ID, Action = DiscountCardActions.Linked, PatientID = patientId, UserID = user, At = now });
        await db.SaveChangesAsync(ct);
        return card;
    }

    /// <summary>Links existing patients to the card (Discount Card page, or the patients chosen when it was scanned).</summary>
    public Task LinkToPatientAsync(string? cardNo, string? patientId, int user, CancellationToken ct = default) =>
        LinkPatientsAsync(cardNo, [patientId ?? ""], user, ct);

    public Task LinkPatientsAsync(string? cardNo, IReadOnlyCollection<string> patientIds, int user, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var ids = patientIds.Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (ids.Count == 0) throw new ArgumentException("Choose the patient to link.");
            var found = await db.Registrations.Where(x => ids.Contains(x.PatientID)).Select(x => x.PatientID).ToListAsync(ct);
            var missing = ids.FirstOrDefault(id => !found.Contains(id));
            if (missing != null) throw new ArgumentException($"Patient {missing} was not found.");
            foreach (var id in ids) await LinkAsync(db, cardNo, id, user, ct);
            return true;
        }, IsolationLevel.Serializable, ct);

    /// <summary>
    /// Takes a patient off the card (linked by mistake, or no longer in the family). The card stays, with the other
    /// patients; the unlink is kept in its history.
    /// </summary>
    public Task UnlinkAsync(string? cardNo, string? patientId, int user, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var number = NormalizeCardNo(cardNo);
            var id = (patientId ?? "").Trim().ToUpperInvariant();
            var card = await db.DiscountCards.SingleOrDefaultAsync(x => x.CardNo == number, ct)
                ?? throw new ArgumentException($"Discount card {number} was not found.");
            var link = await db.DiscountCardHolders.SingleOrDefaultAsync(x => x.CardID == card.ID && x.PatientID == id, ct)
                ?? throw new InvalidOperationException($"Discount card {card.CardNo} is not linked to patient {id}.");
            db.DiscountCardHolders.Remove(link);
            if (card.PatientID == id)
            {
                // The next linked patient becomes the first holder, or none is left.
                var next = await db.DiscountCardHolders.Where(x => x.CardID == card.ID && x.ID != link.ID)
                    .OrderBy(x => x.LinkedAt).ThenBy(x => x.ID).FirstOrDefaultAsync(ct);
                card.PatientID = next?.PatientID;
                card.LinkedAt = next?.LinkedAt;
                card.LinkedBy = next?.LinkedBy;
            }
            db.DiscountCardUses.Add(new DiscountCardUse { CardID = card.ID, Action = DiscountCardActions.Unlinked, PatientID = id, UserID = user, At = DateTime.Now });
            await db.SaveChangesAsync(ct);
            return true;
        }, IsolationLevel.Serializable, ct);

    /// <summary>
    /// A card scanned at billing or on the Patients page: the patients it is linked to, and the patients registered with
    /// the phone it was made out to. None: register a new patient with the holder's details.
    /// </summary>
    public async Task<CardScan> ScanAsync(string? cardNo, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var (card, problem) = await CheckLinkAsync(db, cardNo, null, DateTime.Today, ct);
        if (card == null || problem != null) return new CardScan(card, problem, []);
        var linkedIds = await db.DiscountCardHolders.AsNoTracking().Where(x => x.CardID == card.ID)
            .OrderBy(x => x.LinkedAt).ThenBy(x => x.ID).Select(x => x.PatientID).ToListAsync(ct);
        var people = await db.Registrations.AsNoTracking().Where(x => linkedIds.Contains(x.PatientID))
            .Select(x => new { x.PatientID, x.Name, x.Contact, x.Sex }).ToListAsync(ct);
        var phone = PhoneKey(card.HolderPhone);
        if (phone.Length >= 6)
        {
            // The number as typed differs (+880…, spaces, dashes): narrow on its last digits, then compare the whole number.
            var tail = phone[^Math.Min(phone.Length, 10)..];
            var sameNumber = await db.Registrations.AsNoTracking()
                .Where(x => x.Contact != null && x.Contact.Replace(" ", "").Replace("-", "").Contains(tail))
                .OrderByDescending(x => x.ID).Take(50).Select(x => new { x.PatientID, x.Name, x.Contact, x.Sex }).ToListAsync(ct);
            people.AddRange(sameNumber.Where(x => PhoneKey(x.Contact) == phone && people.All(p => p.PatientID != x.PatientID)));
        }
        var holderName = NameKey(card.HolderName);
        var patients = people
            .Select(x => new ScanPatient(x.PatientID, x.Name ?? "", x.Contact, x.Sex, linkedIds.Contains(x.PatientID),
                holderName.Length > 0 && NameKey(x.Name) == holderName))
            .OrderByDescending(x => x.Linked).ThenBy(x => x.Linked ? linkedIds.IndexOf(x.PatientID) : 0)
            .ThenByDescending(x => x.NameMatches)
            .ToList();
        return new CardScan(card, null, patients);
    }

    // Names compared without case, titles (Mr., Md.) and spacing.
    private static string NameKey(string? name)
    {
        var words = (name ?? "").ToUpperInvariant().Split([' ', '.', ','], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w is not ("MR" or "MRS" or "MS" or "MISS" or "MD" or "MST" or "DR" or "MOST" or "MOHAMMAD" or "MOHAMMED"));
        return string.Join(" ", words);
    }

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

    /// <summary>
    /// Deletes a card made by mistake: one that was never used and is linked to no patient now (unlink them first).
    /// Its link history goes with it.
    /// </summary>
    public Task DeleteAsync(int cardId, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var card = await db.DiscountCards.Include(x => x.Rates).SingleOrDefaultAsync(x => x.ID == cardId, ct) ?? throw new ArgumentException("The card was not found.");
            if (await db.DiscountCardUses.AnyAsync(x => x.CardID == cardId && x.Action == DiscountCardActions.Used, ct))
                throw new InvalidOperationException($"Discount card {card.CardNo} has been used, so it is kept. Deactivate it instead.");
            if (card.PatientID != null || await db.DiscountCardHolders.AnyAsync(x => x.CardID == cardId, ct))
                throw new InvalidOperationException($"Discount card {card.CardNo} is linked to a patient. Unlink the patient first, then delete it.");
            db.DiscountCardUses.RemoveRange(await db.DiscountCardUses.Where(x => x.CardID == cardId).ToListAsync(ct));
            db.DiscountCards.Remove(card);
            await db.SaveChangesAsync(ct);
            return true;
        }, IsolationLevel.Serializable, ct);
}
