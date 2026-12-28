using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace HPM.Web.Tests;

public sealed class DiscountCardTests
{
    private static readonly DateTime Today = DateTime.Today;

    private const int Xray = 9, Usg = 10, Investigation = 8;

    private static DiscountCardService.RateTerms Rate(decimal value, string type = DiscountCardTypes.Percent, string label = "", params int[] categories) =>
        new(label, categories, type, value);

    private static DiscountCardService.CardTerms Terms(int? limit = null, DateTime? from = null, DateTime? to = null) =>
        new("Winter camp", from ?? Today, to ?? Today.AddDays(30), [Rate(10)], limit);

    [Fact]
    public async Task Cards_are_numbered_from_DC70000001_and_duplicates_copy_the_terms_under_new_numbers()
    {
        var factory = new Factory();
        var service = new DiscountCardService(factory);
        var first = Assert.Single(await service.CreateAsync(Terms(limit: 3), 1, 7));
        Assert.Equal("DC70000001", first.CardNo);

        var copies = await service.DuplicateAsync(first.ID, 3, 8);
        Assert.Equal(["DC70000002", "DC70000003", "DC70000004"], copies.Select(x => x.CardNo));
        Assert.All(copies, x =>
        {
            Assert.Equal(first.CampaignName, x.CampaignName);
            Assert.Equal(first.ValidFrom, x.ValidFrom);
            Assert.Equal(first.ValidTo, x.ValidTo);
            Assert.Equal(10, Assert.Single(x.Rates).DiscountValue);
            Assert.Equal(3, x.UseLimit);
            Assert.Equal(first.ID, x.CopiedFromID);
            Assert.Null(x.PatientID);
        });
        Assert.Equal("DC70000005", Assert.Single(await service.CreateAsync(Terms(), 1, 7)).CardNo);
    }

    [Fact]
    public async Task A_campaign_is_made_once_and_its_cards_need_only_who_they_are_for()
    {
        var factory = new Factory();
        var service = new DiscountCardService(factory);
        var campaign = await service.CreateCampaignAsync(new("Winter camp", Today, Today.AddDays(30), [Rate(15)], 2), 7);
        Assert.Equal("All services", Assert.Single(campaign.Rates).Label);

        var card = Assert.Single(await service.CreateCardsAsync(campaign.ID, "Ashraful Islam", "01710620777", "Male", 1, 8));
        var blank = Assert.Single(await service.CreateCardsAsync(campaign.ID, null, null, null, 1, 8));
        Assert.Equal(["DC70000001", "DC70000002"], new[] { card.CardNo, blank.CardNo });
        Assert.All(new[] { card, blank }, x =>
        {
            Assert.Equal(campaign.ID, x.CampaignID);
            Assert.Equal("Winter camp", x.CampaignName);
            Assert.Equal(Today.AddDays(30), x.ValidTo);
            Assert.Equal(2, x.UseLimit);
            Assert.Equal(15, Assert.Single(x.Rates).DiscountValue);
        });
        Assert.Equal(("Ashraful Islam", "01710620777", "Male"), (card.HolderName, card.HolderPhone, card.HolderSex));
        Assert.Null(blank.HolderName);
        Assert.Contains("phone", (await Assert.ThrowsAsync<ArgumentException>(() => service.CreateCardsAsync(campaign.ID, "X", "abc", null, 1, 8))).Message);

        await service.RecordUseAsync(card.CardNo, 8);
        var row = Assert.Single(await service.CampaignsAsync());
        Assert.Equal((2, 1), (row.Cards, row.Uses));
        Assert.Equal("Running", DiscountCardService.CampaignStatus(campaign, Today));
        Assert.Equal(2, (await service.ListAsync(null, campaign.ID)).Count);

        await service.UpdateHolderAsync(blank.ID, "Rina", "01811000000", "Female");
        Assert.Equal("Rina", (await service.FindAsync(blank.CardNo))!.Row.Card.HolderName);
    }

    [Fact]
    public async Task Changing_a_campaign_changes_all_its_cards_and_a_campaign_with_cards_is_kept()
    {
        var factory = await WithCategoriesAsync();
        var service = new DiscountCardService(factory);
        var campaign = await service.CreateCampaignAsync(new("Winter camp", Today, Today.AddDays(30), [Rate(15)], null), 7);
        var cards = await service.CreateCardsAsync(campaign.ID, null, null, null, 3, 8);
        await service.RecordUseAsync(cards[0].CardNo, 8);
        await service.RecordUseAsync(cards[0].CardNo, 8);

        Assert.Contains("used 2 times", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateCampaignAsync(campaign.ID, new("Winter camp", Today, Today.AddDays(30), [Rate(15)], 1)))).Message);
        await service.UpdateCampaignAsync(campaign.ID, new("Spring camp", Today, Today.AddDays(60), [Rate(10, label: "X-ray", categories: [Xray]), Rate(5)], 5));
        foreach (var c in cards)
        {
            var card = (await service.FindAsync(c.CardNo))!.Row.Card;
            Assert.Equal(("Spring camp", Today.AddDays(60), (int?)5), (card.CampaignName, card.ValidTo, card.UseLimit));
            Assert.Equal(["X-ray 10%", "All other services 5%"], DiscountCardService.Ordered(card).Select(r => $"{r.Label} {DiscountCardService.ValueText(r)}"));
        }
        Assert.Equal("Spring camp", (await service.FindCampaignAsync(campaign.ID))!.Name);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteCampaignAsync(campaign.ID));
        var empty = await service.CreateCampaignAsync(new("Mistake", Today, Today, [Rate(1)], null), 7);
        await service.DeleteCampaignAsync(empty.ID);
        Assert.Null(await service.FindCampaignAsync(empty.ID));

        var ended = await service.CreateCampaignAsync(new("Last year", Today.AddDays(-60), Today.AddDays(-1), [Rate(1)], null), 7);
        Assert.Equal("Ended", DiscountCardService.CampaignStatus(ended, Today));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateCardsAsync(ended.ID, null, null, null, 1, 8));
    }

    [Fact]
    public async Task Cards_made_with_terms_go_under_the_campaign_of_that_name()
    {
        var factory = new Factory();
        var service = new DiscountCardService(factory);
        var a = Assert.Single(await service.CreateAsync(Terms(), 1, 7));
        var b = Assert.Single(await service.CreateAsync(Terms(), 1, 7));
        var campaign = Assert.Single(await service.CampaignsAsync());
        Assert.Equal((campaign.Campaign.ID, campaign.Campaign.ID), (a.CampaignID, b.CampaignID));
        var copy = Assert.Single(await service.DuplicateAsync(a.ID, 1, 7));
        Assert.Equal(campaign.Campaign.ID, copy.CampaignID);
    }

    [Theory]
    [InlineData("", 10, null, "campaign")]
    [InlineData("Camp", -1, null, "negative")]
    [InlineData("Camp", 120, null, "100")]
    [InlineData("Camp", 10, 0, "at least 1")]
    public void Invalid_terms_are_refused(string campaign, int discount, int? limit, string expected)
    {
        var problem = DiscountCardService.ValidateTerms(new(campaign, Today, Today, [Rate(discount)], limit));
        Assert.Contains(expected, problem, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("end date", DiscountCardService.ValidateTerms(Terms(from: Today, to: Today.AddDays(-1))));
        Assert.Null(DiscountCardService.ValidateTerms(new("Camp", Today, Today, [Rate(0)], null))); // 0 is allowed
        Assert.Contains("at least one", DiscountCardService.ValidateTerms(new("Camp", Today, Today, [], null)));
        Assert.Contains("only one discount", DiscountCardService.ValidateTerms(new("Camp", Today, Today, [Rate(10, label: "Imaging", categories: [Xray]), Rate(20, label: "X-ray again", categories: [Xray])], null)));
        Assert.Contains("all other services", DiscountCardService.ValidateTerms(new("Camp", Today, Today, [Rate(5), Rate(7)], null)));
    }

    [Fact]
    public async Task A_card_carries_one_discount_per_group_of_services_and_unnamed_ones_are_named_for_what_they_cover()
    {
        var factory = await WithCategoriesAsync();
        var service = new DiscountCardService(factory);
        var terms = new DiscountCardService.CardTerms("Health camp", Today, Today.AddDays(30),
            [Rate(5), Rate(10, label: "Imaging", categories: [Xray, Usg]), Rate(500, DiscountCardTypes.Amount, categories: [Investigation])], null);
        var card = Assert.Single(await service.CreateAsync(terms, 1, 7));
        var copy = Assert.Single(await service.DuplicateAsync(card.ID, 1, 7));

        foreach (var number in new[] { card.CardNo, copy.CardNo })
        {
            var saved = (await service.FindAsync(number))!.Row.Card;
            var rates = DiscountCardService.Ordered(saved);
            Assert.Equal(["Imaging", "Investigation", "All other services"], rates.Select(r => r.Label));
            Assert.Equal([Xray, Usg], rates[0].Categories);
            Assert.Equal("Imaging 10% · Investigation Tk 500 · All other services 5%", DiscountCardService.DiscountText(saved));
        }
        Assert.Equal(3, Assert.Single(await service.ListAsync(card.CardNo)).Card.Rates.Count);
    }

    [Fact]
    public async Task Editing_changes_the_terms_and_keeps_the_number_holder_and_history()
    {
        var factory = await WithCategoriesAsync();
        await using (var db = factory.CreateDbContext()) { db.Registrations.Add(Patient("P0000000001", "Rahima")); await db.SaveChangesAsync(); }
        var service = new DiscountCardService(factory);
        var card = Assert.Single(await service.CreateAsync(Terms(limit: 5), 1, 7));
        await service.LinkToPatientAsync(card.CardNo, "P0000000001", 5);
        await service.RecordUseAsync(card.CardNo, 5);
        await service.RecordUseAsync(card.CardNo, 5);

        await service.UpdateAsync(card.ID, new("Spring camp", Today, Today.AddDays(60), [Rate(20, label: "Pathology", categories: [Investigation]), Rate(10, label: "Imaging", categories: [Xray])], 10));
        var detail = (await service.FindAsync(card.CardNo))!;
        Assert.Equal("Spring camp", detail.Row.Card.CampaignName);
        Assert.Equal(10, detail.Row.Card.UseLimit);
        Assert.Equal("Pathology 20% · Imaging 10%", DiscountCardService.DiscountText(detail.Row.Card));
        Assert.Equal("P0000000001", detail.Row.Card.PatientID);
        Assert.Equal(2, detail.Row.Uses);
        Assert.Equal(3, detail.History.Count);
        await using (var db = factory.CreateDbContext()) Assert.Equal(2, await db.DiscountCardRates.CountAsync());

        var lower = await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateAsync(card.ID, Terms(limit: 1)));
        Assert.Contains("used 2 times", lower.Message);
    }

    [Fact]
    public async Task A_deactivated_card_cannot_be_linked_or_used_until_it_is_activated()
    {
        var factory = new Factory();
        var service = new DiscountCardService(factory);
        var card = Assert.Single(await service.CreateAsync(Terms(), 1, 7));
        await service.SetActiveAsync(card.ID, false);

        var row = Assert.Single(await service.ListAsync(null));
        Assert.Equal("Inactive", DiscountCardService.Status(row.Card, row.Uses, Today));
        Assert.Contains("deactivated", (await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecordUseAsync(card.CardNo, 5))).Message);
        await using (var db = factory.CreateDbContext())
            Assert.Contains("deactivated", (await DiscountCardService.CheckLinkAsync(db, card.CardNo, null, Today)).Problem);

        await service.SetActiveAsync(card.ID, true);
        await service.RecordUseAsync(card.CardNo, 5);
        Assert.Equal(1, Assert.Single(await service.ListAsync(null)).Uses);
    }

    [Fact]
    public async Task Categories_with_services_are_offered_by_name()
    {
        var factory = await WithCategoriesAsync();
        var options = await new DiscountCardService(factory).CategoriesAsync();
        Assert.Equal(["Investigation", "Ultrasonogram", "Xray Digital"], options.Select(o => o.Name));
        Assert.Equal(2, options.Single(o => o.ID == Xray).Services);
    }

    [Fact]
    public async Task A_card_can_be_linked_to_a_family_and_each_link_is_kept_in_the_history()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            db.Registrations.AddRange(Patient("P0000000001", "Rahima"), Patient("P0000000002", "Karim"));
            await db.SaveChangesAsync();
        }
        var service = new DiscountCardService(factory);
        var card = Assert.Single(await service.CreateAsync(Terms(), 1, 7));

        await using (var db = factory.CreateDbContext())
        {
            await DiscountCardService.LinkAsync(db, " dc70000001 ", "P0000000001", 5);
            Assert.Null((await DiscountCardService.CheckLinkAsync(db, card.CardNo, null, Today)).Problem);
            await DiscountCardService.LinkAsync(db, card.CardNo, "P0000000001", 5); // again: nothing changes
        }
        await service.LinkPatientsAsync(card.CardNo, ["P0000000002"], 6);
        await Assert.ThrowsAsync<ArgumentException>(() => service.LinkPatientsAsync(card.CardNo, ["P0000000099"], 6));

        var detail = (await service.FindAsync(card.CardNo))!;
        Assert.Equal("P0000000001", detail.Row.Card.PatientID); // the first holder
        Assert.Equal(["P0000000001", "P0000000002"], detail.Row.Holders.Select(x => x.PatientID));
        Assert.Equal("Rahima +1", detail.Row.HolderName);
        Assert.Equal(2, detail.History.Count(x => x.Action == DiscountCardActions.Linked));
        Assert.Equal(0, detail.Row.Uses);
        Assert.Single(await service.ListAsync("Karim"));
        Assert.Contains("Unlink", (await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteAsync(card.ID))).Message);

        // Unlinking the first holder makes the next one first; the unlink is kept in the history.
        await service.UnlinkAsync(card.CardNo, "p0000000001", 6);
        detail = (await service.FindAsync(card.CardNo))!;
        Assert.Equal("P0000000002", detail.Row.Card.PatientID);
        Assert.Equal(["P0000000002"], detail.Row.Holders.Select(x => x.PatientID));
        Assert.Equal("P0000000001", detail.History.First(x => x.Action == DiscountCardActions.Unlinked).PatientID);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UnlinkAsync(card.CardNo, "P0000000001", 6));

        // With nobody linked and no use, the card can be deleted with its history.
        await service.UnlinkAsync(card.CardNo, "P0000000002", 6);
        Assert.Null((await service.FindAsync(card.CardNo))!.Row.Card.PatientID);
        await service.DeleteAsync(card.ID);
        Assert.Null(await service.FindAsync(card.CardNo));
    }

    [Fact]
    public async Task A_scanned_card_offers_the_patients_registered_with_its_holders_phone_or_none_for_registration()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            db.Registrations.AddRange(
                Patient("P0000000001", "Md. Ashraful Islam", "+880 1710-620777"),
                Patient("P0000000002", "Rina Begum", "01710620777"),
                Patient("P0000000003", "Someone Else", "01811111111"));
            await db.SaveChangesAsync();
        }
        var service = new DiscountCardService(factory);
        var made = Assert.Single(await service.CreateAsync(Terms() with { HolderName = " Ashraful Islam ", HolderPhone = "01710620777", HolderSex = "Male" }, 1, 7));
        Assert.Equal(("Ashraful Islam", "01710620777", "Male"), (made.HolderName, made.HolderPhone, made.HolderSex));
        Assert.Contains("phone", DiscountCardService.ValidateTerms(Terms() with { HolderPhone = "call me" }));
        Assert.Contains("sex", DiscountCardService.ValidateTerms(Terms() with { HolderSex = "X" }));

        // Same phone, written differently: both offered, the one with the holder's name first.
        var scan = await service.ScanAsync(made.CardNo);
        Assert.Null(scan.Problem);
        Assert.Equal(["P0000000001", "P0000000002"], scan.Patients.Select(x => x.PatientID));
        Assert.True(scan.Patients[0].NameMatches);
        Assert.All(scan.Patients, x => Assert.False(x.Linked));

        // The family is linked: they come first, marked linked.
        await service.LinkPatientsAsync(made.CardNo, ["P0000000002", "P0000000001"], 6);
        Assert.All((await service.ScanAsync(made.CardNo)).Patients, x => Assert.True(x.Linked));
        Assert.Single(await service.ListAsync("01710620777"));

        // A duplicate is a blank card of the campaign; nobody has its phone, so registration opens.
        var copy = Assert.Single(await service.DuplicateAsync(made.ID, 1, 7));
        Assert.Null(copy.HolderName);
        Assert.Empty((await service.ScanAsync(copy.CardNo)).Patients);
        Assert.True(DiscountCardService.LooksLikeCardNo(" dc70000002 "));
        Assert.False(DiscountCardService.LooksLikeCardNo("P0000000001"));
    }

    [Fact]
    public async Task Expired_cards_cannot_be_linked_and_unknown_cards_are_reported()
    {
        var factory = new Factory();
        var service = new DiscountCardService(factory);
        var card = Assert.Single(await service.CreateAsync(Terms(from: Today.AddDays(-20), to: Today.AddDays(-1)), 1, 7));
        await using var db = factory.CreateDbContext();
        Assert.Contains("expired", (await DiscountCardService.CheckLinkAsync(db, card.CardNo, null, Today)).Problem);
        Assert.Contains("not found", (await DiscountCardService.CheckLinkAsync(db, "DC79999999", null, Today)).Problem);
    }

    [Fact]
    public async Task Limited_cards_stop_after_their_uses_and_unlimited_cards_keep_going()
    {
        var factory = new Factory();
        var service = new DiscountCardService(factory);
        var limited = Assert.Single(await service.CreateAsync(Terms(limit: 2), 1, 7));
        var unlimited = Assert.Single(await service.CreateAsync(Terms(), 1, 7));

        await service.RecordUseAsync(limited.CardNo, 5);
        await service.RecordUseAsync(limited.CardNo, 5);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecordUseAsync(limited.CardNo, 5));
        Assert.Contains("no uses left", refused.Message);
        for (var i = 0; i < 5; i++) await service.RecordUseAsync(unlimited.CardNo, 5);

        var rows = await service.ListAsync(null);
        var limitedRow = rows.Single(x => x.Card.ID == limited.ID);
        Assert.Equal(2, limitedRow.Uses);
        Assert.Equal("Uses finished", DiscountCardService.Status(limitedRow.Card, limitedRow.Uses, Today));
        Assert.Equal(5, rows.Single(x => x.Card.ID == unlimited.ID).Uses);
    }

    [Fact]
    public async Task A_card_is_used_only_within_its_validity_and_only_unused_cards_can_be_deleted()
    {
        var factory = new Factory();
        var service = new DiscountCardService(factory);
        var future = Assert.Single(await service.CreateAsync(Terms(from: Today.AddDays(5), to: Today.AddDays(10)), 1, 7));
        Assert.Contains("valid from", (await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecordUseAsync(future.CardNo, 5))).Message);
        await service.DeleteAsync(future.ID);
        Assert.Empty(await service.ListAsync(null));

        var used = Assert.Single(await service.CreateAsync(Terms(), 1, 7));
        await service.RecordUseAsync(used.CardNo, 5);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteAsync(used.ID));
    }

    [Fact]
    public void Discount_and_uses_are_shown_as_entered()
    {
        Assert.Equal("12.5%", DiscountCardService.DiscountText(new DiscountCard { Rates = [new() { Label = "All services", DiscountType = DiscountCardTypes.Percent, DiscountValue = 12.5m }] }));
        Assert.Equal("Tk 1,500", DiscountCardService.DiscountText(new DiscountCard { Rates = [new() { Label = "All services", DiscountType = DiscountCardTypes.Amount, DiscountValue = 1500 }] }));
        Assert.Equal("Unlimited uses", DiscountCardService.UsesText(new DiscountCard()));
        Assert.Equal("1 use", DiscountCardService.UsesText(new DiscountCard { UseLimit = 1 }));
    }

    private static async Task<Factory> WithCategoriesAsync()
    {
        var factory = new Factory();
        await using var db = factory.CreateDbContext();
        db.ServiceCategories.AddRange(new ServiceCategory { ID = Investigation, Name = "Investigation" }, new ServiceCategory { ID = Xray, Name = "Xray Digital" },
            new ServiceCategory { ID = Usg, Name = "Ultrasonogram" }, new ServiceCategory { ID = 54, Name = "OT Charge" });
        db.Services.AddRange(new Service { ID = 1, Name = "CBC", CategoryID = Investigation }, new Service { ID = 2, Name = "Chest X-ray", CategoryID = Xray },
            new Service { ID = 3, Name = "X-ray KUB", CategoryID = Xray }, new Service { ID = 4, Name = "USG W/A", CategoryID = Usg });
        await db.SaveChangesAsync();
        return factory;
    }

    private static Registration Patient(string id, string name, string? contact = null) => new() { PatientID = id, Name = name, Sex = "Female", Contact = contact, TransDate = DateTime.Now };

    private sealed class Factory : IDbContextFactory<HpmDbContext>
    {
        private readonly DbContextOptions<HpmDbContext> options = new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        public HpmDbContext CreateDbContext() => new(options);
    }
}
