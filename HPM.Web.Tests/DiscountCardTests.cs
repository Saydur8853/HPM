using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace HPM.Web.Tests;

public sealed class DiscountCardTests
{
    private static readonly DateTime Today = DateTime.Today;

    private static DiscountCardService.CardTerms Terms(int? limit = null, DateTime? from = null, DateTime? to = null) =>
        new("Winter camp", from ?? Today, to ?? Today.AddDays(30), DiscountCardTypes.Percent, 10, limit);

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
            Assert.Equal(first.DiscountValue, x.DiscountValue);
            Assert.Equal(3, x.UseLimit);
            Assert.Equal(first.ID, x.CopiedFromID);
            Assert.Null(x.PatientID);
        });
        Assert.Equal("DC70000005", Assert.Single(await service.CreateAsync(Terms(), 1, 7)).CardNo);
    }

    [Theory]
    [InlineData("", 10, null, "campaign")]
    [InlineData("Camp", 0, null, "discount")]
    [InlineData("Camp", 120, null, "100")]
    [InlineData("Camp", 10, 0, "at least 1")]
    public void Invalid_terms_are_refused(string campaign, int discount, int? limit, string expected)
    {
        var problem = DiscountCardService.ValidateTerms(new(campaign, Today, Today, DiscountCardTypes.Percent, discount, limit));
        Assert.Contains(expected, problem, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("end date", DiscountCardService.ValidateTerms(Terms(from: Today, to: Today.AddDays(-1))));
    }

    [Fact]
    public async Task Registration_links_a_card_to_one_patient_only_and_keeps_it_in_the_history()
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
            var (_, problem) = await DiscountCardService.CheckLinkAsync(db, card.CardNo, null, Today);
            Assert.Contains("already linked to patient P0000000001", problem);
            await Assert.ThrowsAsync<InvalidOperationException>(() => DiscountCardService.LinkAsync(db, card.CardNo, "P0000000002", 5));
        }

        var detail = (await service.FindAsync(card.CardNo))!;
        Assert.Equal("P0000000001", detail.Row.Card.PatientID);
        Assert.Equal("Rahima", detail.Row.HolderName);
        var linked = Assert.Single(detail.History);
        Assert.Equal(DiscountCardActions.Linked, linked.Action);
        Assert.Equal("Rahima", linked.PatientName);
        Assert.Equal(0, detail.Row.Uses);
        Assert.Single(await service.ListAsync("Rahima"));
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
        Assert.Equal("12.5%", DiscountCardService.DiscountText(new DiscountCard { DiscountType = DiscountCardTypes.Percent, DiscountValue = 12.5m }));
        Assert.Equal("Tk 1,500", DiscountCardService.DiscountText(new DiscountCard { DiscountType = DiscountCardTypes.Amount, DiscountValue = 1500 }));
        Assert.Equal("Unlimited", DiscountCardService.UsesText(new DiscountCard()));
        Assert.Equal("1 use", DiscountCardService.UsesText(new DiscountCard { UseLimit = 1 }));
    }

    private static Registration Patient(string id, string name) => new() { PatientID = id, Name = name, Sex = "Female", TransDate = DateTime.Now };

    private sealed class Factory : IDbContextFactory<HpmDbContext>
    {
        private readonly DbContextOptions<HpmDbContext> options = new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        public HpmDbContext CreateDbContext() => new(options);
    }
}
