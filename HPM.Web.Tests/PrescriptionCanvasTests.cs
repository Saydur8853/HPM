using HPM.Web.Components.Common;
using HPM.Web.Data;
using HPM.Web.Localization;
using HPM.Web.Security;
using HPM.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HPM.Web.Tests;

// A doctor's own prescription page (canvas): the sample, A4/A5 switching, saving, and words shrinking to fit their box.
public sealed class PrescriptionCanvasTests
{
    [Fact]
    public void Sample_has_every_part_once_and_fits_the_paper()
    {
        foreach (var paper in new[] { "A4", "A5" })
        {
            var s = PrescriptionCanvas.Sample(paper);
            Assert.Equal(paper, s.Paper);
            foreach (var kind in PrescriptionCanvas.SingleKinds.Select(k => k.Kind))
                Assert.Single(s.Blocks, b => b.Kind == kind);
            Assert.Equal(s.Blocks.Count, s.Blocks.Select(b => b.Key).Distinct().Count());
            Assert.All(s.Blocks, b =>
            {
                Assert.InRange(b.X, 0, s.PageWidth);
                Assert.InRange(b.Y, 0, s.PageHeight);
                Assert.True(b.X + b.W <= s.PageWidth + 0.5, $"{b.Key} runs off the right edge");
                Assert.True(b.Y + b.H <= s.PageHeight + 0.5, $"{b.Key} runs off the bottom");
            });
        }
    }

    [Fact]
    public void A5_keeps_each_block_in_the_same_place_on_the_smaller_paper()
    {
        var a4 = PrescriptionCanvas.Sample("A4");
        var a5 = PrescriptionCanvas.Rescale(a4, "A5");
        var rx4 = a4.Blocks.Single(b => b.Kind == RxCanvasKinds.Rx);
        var rx5 = a5.Blocks.Single(b => b.Kind == RxCanvasKinds.Rx);
        // Same share of the paper, give or take the half-millimetre rounding.
        Assert.InRange(Math.Abs(rx4.X / 210 - rx5.X / 148), 0, 0.005);
        Assert.InRange(Math.Abs(rx4.H / 297 - rx5.H / 210), 0, 0.005);
        // A line keeps its thickness.
        Assert.Equal(a4.Blocks.Single(b => b.Key == "hline1").H, a5.Blocks.Single(b => b.Key == "hline1").H);
    }

    [Fact]
    public void Saved_page_reads_back_and_a_broken_one_reads_as_none()
    {
        var s = PrescriptionCanvas.Sample("A5");
        s.PrePrintedPad = true;
        s.OffsetX = 1.5;
        s.Blocks.Add(new RxCanvasBlock { Key = "text1", Kind = RxCanvasKinds.Text, Text = "চেম্বার: রুম ২০১", X = 5, Y = 5, W = 50, H = 8 });
        var back = PrescriptionCanvas.Parse(PrescriptionCanvas.Serialize(s))!;
        Assert.Equal("A5", back.Paper);
        Assert.True(back.PrePrintedPad);
        Assert.Equal(1.5, back.OffsetX);
        Assert.Equal("চেম্বার: রুম ২০১", back.Blocks.Single(b => b.Key == "text1").Text);

        Assert.Null(PrescriptionCanvas.Parse("not json"));
        Assert.Null(PrescriptionCanvas.Parse("{\"blocks\":[]}"));
        Assert.Null(PrescriptionCanvas.Parse(null));
    }

    [Fact]
    public void Pad_mode_leaves_out_what_the_pad_already_carries()
    {
        Assert.True(PrescriptionCanvas.IsPadArt(RxCanvasKinds.Doctor));
        Assert.True(PrescriptionCanvas.IsPadArt(RxCanvasKinds.HLine));
        Assert.False(PrescriptionCanvas.IsPadArt(RxCanvasKinds.Rx));
        Assert.False(PrescriptionCanvas.IsPadArt(RxCanvasKinds.Patient));
    }

    [Fact]
    public void Long_medicine_list_shrinks_to_fit_and_a_short_one_does_not()
    {
        var rx = PrescriptionCanvas.Sample("A4").Blocks.Single(b => b.Kind == RxCanvasKinds.Rx);
        var data = PrescriptionCanvas.SampleData();
        Assert.Equal(1, PrescriptionCanvas.FitScale(rx, data));

        data.Medicines = Enumerable.Range(1, 22).Select(i => new RxCanvasMedicine
        {
            Name = $"Tab. Medicine {i} 500 mg", Generic = "Generic name", Dose = "1 + 0 + 1", Instruction = "After meal", Duration = "7 Days"
        }).ToList();
        var scale = PrescriptionCanvas.FitScale(rx, data);
        Assert.InRange(scale, 0.6, 0.95);
    }

    [Fact]
    public void New_blocks_of_a_repeatable_kind_get_their_own_keys()
    {
        var s = PrescriptionCanvas.Sample();
        var a = PrescriptionCanvas.NewBlock(s, RxCanvasKinds.Text); s.Blocks.Add(a);
        var b = PrescriptionCanvas.NewBlock(s, RxCanvasKinds.Text); s.Blocks.Add(b);
        var line = PrescriptionCanvas.NewBlock(s, RxCanvasKinds.HLine);
        Assert.Equal("text1", a.Key);
        Assert.Equal("text2", b.Key);
        Assert.Equal("hline4", line.Key); // the sample already has hline1-3
    }

    [Fact]
    public async Task One_page_per_doctor_saving_again_replaces_it()
    {
        await using var db = new HpmDbContext(new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options);
        Assert.Null(await PrescriptionCanvas.LoadAsync(db, 7));

        await PrescriptionCanvas.SaveAsync(db, 7, PrescriptionCanvas.Sample("A4"), ["data:image/jpeg;base64,AAAA"], 1);
        await PrescriptionCanvas.SaveAsync(db, 7, PrescriptionCanvas.Sample("A5"), [null], 1);

        Assert.Equal(1, await db.PrescriptionLayouts.CountAsync());
        var saved = await PrescriptionCanvas.LoadAsync(db, 7);
        Assert.Equal("A5", saved!.Value.Settings.Paper);
        Assert.Null(saved.Value.Backgrounds[0]);
        Assert.Null(await PrescriptionCanvas.LoadAsync(db, 8));

        // a four-page pad keeps a picture per page (in their own rows); fewer pages drop the pictures past the last page
        var four = PrescriptionCanvas.Sample("A4");
        PrescriptionCanvas.AddPage(four); PrescriptionCanvas.AddPage(four); PrescriptionCanvas.AddPage(four);
        string?[] pictures = ["data:image/jpeg;base64,AAAA", "data:image/jpeg;base64,BBBB", null, "data:image/jpeg;base64,DDDD"];
        await PrescriptionCanvas.SaveAsync(db, 7, four, pictures, 1);
        saved = await PrescriptionCanvas.LoadAsync(db, 7);
        Assert.Equal(4, saved!.Value.Settings.PageCount);
        Assert.Equal(pictures, saved.Value.Backgrounds);
        PrescriptionCanvas.RemovePage(four, 4);
        PrescriptionCanvas.RemovePage(four, 3);
        await PrescriptionCanvas.SaveAsync(db, 7, four, pictures, 1);
        Assert.Equal(new[] { pictures[0], pictures[1] }, (await PrescriptionCanvas.LoadAsync(db, 7))!.Value.Backgrounds);
        Assert.Equal(1, await db.PrescriptionLayoutPictures.CountAsync()); // page 2's picture; 3 had none, 4 is gone
    }
}

// Two-page pads, and a prescription too long for its page going on to the next one.
public sealed class PrescriptionCanvasPagesTests
{
    [Theory]
    [InlineData("A4")]
    [InlineData("A5")]
    public void A_short_prescription_prints_one_sheet(string paper)
    {
        var pages = PrescriptionCanvas.Paginate(PrescriptionCanvas.Sample(paper), PrescriptionCanvas.SampleData());
        var page = Assert.Single(pages);
        Assert.Equal(1, page.DesignPage);
        Assert.Equal(3, page.Data.Medicines.Count);
        Assert.Equal(1, page.Data.RxStart);
        Assert.False(page.Data.Continued);
        Assert.Equal(1, page.Data.PageTotal);
        Assert.Equal("120/80 mmHg", page.Data.Bp);
    }

    [Theory]
    [InlineData("A4")]
    [InlineData("A5")]
    public void A_long_prescription_goes_on_to_more_sheets_with_every_medicine_once(string paper)
    {
        var settings = PrescriptionCanvas.Sample(paper);
        var data = PrescriptionCanvas.LongSample(PrescriptionCanvas.SampleData());
        var pages = PrescriptionCanvas.Paginate(settings, data);

        Assert.True(pages.Count > 1);
        Assert.All(pages, p => Assert.Equal(1, p.DesignPage));
        Assert.Equal(data.Medicines.Select(m => m.Name), pages.SelectMany(p => p.Data.Medicines).Select(m => m.Name));
        Assert.Equal(data.Tests, pages.SelectMany(p => p.Data.Tests));
        Assert.Equal(PrescriptionCanvas.SplitLines(data.Advice), pages.SelectMany(p => PrescriptionCanvas.SplitLines(p.Data.Advice)));

        var numbered = 1;
        for (var i = 0; i < pages.Count; i++)
        {
            var d = pages[i].Data;
            Assert.Equal(i + 1, d.PageNo);
            Assert.Equal(pages.Count, d.PageTotal);
            Assert.Equal(i > 0, d.Continued);
            if (i > 0) Assert.Null(d.Bp); // O/E only on the first sheet
            Assert.Equal("Md. Rahim Uddin", d.PatientName); // the patient on every sheet
            if (d.Medicines.Count > 0) Assert.Equal(numbered, d.RxStart);
            numbered += PrescriptionCanvas.MedicineGroups(d.Medicines).Count;
            // every medicine list fits its box at a readable size (the first item always goes, even if it does not)
            var rx = settings.Blocks.Single(b => b.Kind == RxCanvasKinds.Rx);
            if (PrescriptionCanvas.MedicineGroups(d.Medicines).Count > 1) Assert.True(PrescriptionCanvas.Fits(rx, d, PrescriptionCanvas.ContinueBelowScale));
        }
    }

    [Fact]
    public void Two_page_pad_prints_each_page_with_its_own_boxes()
    {
        var settings = PrescriptionCanvas.Sample("A4");
        PrescriptionCanvas.AddPage(settings);
        Assert.Equal(2, settings.PageCount);
        Assert.Equal(settings.Blocks.Count, settings.Blocks.Select(b => b.Key).Distinct().Count());
        Assert.Contains(settings.Blocks, b => b.Page == 2 && b.Kind == RxCanvasKinds.Patient);
        Assert.DoesNotContain(settings.Blocks, b => b.Page == 2 && PrescriptionCanvas.OncePerForm(b.Kind));

        settings.Blocks.Single(b => b.Kind == RxCanvasKinds.Advice).Page = 2;
        settings.Blocks.Single(b => b.Kind == RxCanvasKinds.Investigations).Page = 2;
        var back = PrescriptionCanvas.Parse(PrescriptionCanvas.Serialize(settings))!;
        Assert.Equal(2, back.PageCount);
        Assert.Equal(2, back.Blocks.Single(b => b.Kind == RxCanvasKinds.Advice).Page);

        var pages = PrescriptionCanvas.Paginate(back, PrescriptionCanvas.SampleData());
        Assert.Equal([1, 2], pages.Select(p => p.DesignPage));
        Assert.Null(pages[0].Data.Advice);
        Assert.Equal(3, pages[0].Data.Medicines.Count);
        Assert.Contains("Take rest", pages[1].Data.Advice);
        Assert.Equal(3, pages[1].Data.Tests.Count);
        Assert.False(pages[1].Data.Continued);
        Assert.Equal("2/2", $"{pages[1].Data.PageNo}/{pages[1].Data.PageTotal}");

        PrescriptionCanvas.RemovePage(back, 2);
        Assert.Equal(1, back.PageCount);
        Assert.All(back.Blocks, b => Assert.Equal(1, b.Page));
        Assert.Equal(PrescriptionCanvas.Sample("A4").Blocks.Count, back.Blocks.Count);
    }

    [Fact]
    public void Four_page_pad_prints_its_pages_in_order_and_a_page_can_be_taken_out()
    {
        var settings = PrescriptionCanvas.Sample("A4");
        Assert.Equal(2, PrescriptionCanvas.AddPage(settings));
        Assert.Equal(3, PrescriptionCanvas.AddPage(settings));
        Assert.Equal(4, PrescriptionCanvas.AddPage(settings));
        Assert.Equal(4, settings.PageCount);
        Assert.Equal(settings.Blocks.Count, settings.Blocks.Select(b => b.Key).Distinct().Count());
        for (var p = 1; p <= 4; p++) Assert.Single(settings.Blocks, b => b.Page == p && b.Kind == RxCanvasKinds.Patient);

        settings.Blocks.Single(b => b.Kind == RxCanvasKinds.Investigations).Page = 3;
        settings.Blocks.Single(b => b.Kind == RxCanvasKinds.Advice).Page = 4;
        var back = PrescriptionCanvas.Parse(PrescriptionCanvas.Serialize(settings))!;
        Assert.Equal(4, back.PageCount);

        var data = PrescriptionCanvas.LongSample(PrescriptionCanvas.SampleData());
        var pages = PrescriptionCanvas.Paginate(back, data);
        // page 1 (and its continuations for the medicines), then 2, 3, 4 — never out of order
        Assert.Equal(pages.Select(p => p.DesignPage).OrderBy(p => p), pages.Select(p => p.DesignPage));
        Assert.Equal([1, 2, 3, 4], pages.Select(p => p.DesignPage).Distinct());
        Assert.Equal(data.Tests, pages.Where(p => p.DesignPage == 3).SelectMany(p => p.Data.Tests));
        Assert.Contains("No smoking", string.Join("\n", pages.Where(p => p.DesignPage == 4).Select(p => p.Data.Advice)));
        Assert.Equal(data.Medicines.Count, pages.Sum(p => p.Data.Medicines.Count));

        // taking out page 3: its Ix goes to page 2, page 4 becomes page 3
        PrescriptionCanvas.RemovePage(back, 3);
        Assert.Equal(3, back.PageCount);
        Assert.Equal(2, back.Blocks.Single(b => b.Kind == RxCanvasKinds.Investigations).Page);
        Assert.Equal(3, back.Blocks.Single(b => b.Kind == RxCanvasKinds.Advice).Page);
        Assert.All(back.Blocks, b => Assert.InRange(b.Page, 1, 3));
        Assert.Equal(4, PrescriptionCanvas.AddPage(back));
        Assert.Equal(back.Blocks.Count, back.Blocks.Select(b => b.Key).Distinct().Count());
    }

    [Fact]
    public void Pages_can_be_added_up_to_the_safety_limit()
    {
        var settings = PrescriptionCanvas.Sample("A5");
        while (settings.PageCount < PrescriptionCanvas.MaxDesignPages) PrescriptionCanvas.AddPage(settings);
        Assert.Equal(PrescriptionCanvas.MaxDesignPages, PrescriptionCanvas.AddPage(settings)); // no more than the limit
        var back = PrescriptionCanvas.Parse(PrescriptionCanvas.Serialize(settings))!;
        Assert.Equal(PrescriptionCanvas.MaxDesignPages, back.PageCount);
        Assert.Equal(back.Blocks.Count, back.Blocks.Select(b => b.Key).Distinct().Count());
        Assert.Equal(Enumerable.Range(1, PrescriptionCanvas.MaxDesignPages),
            PrescriptionCanvas.Paginate(back, PrescriptionCanvas.SampleData()).Select(p => p.DesignPage));
    }

    private static RxCanvasSettings EightPagesInTwoForms()
    {
        var settings = PrescriptionCanvas.Sample("A4");
        while (settings.PageCount < 8) PrescriptionCanvas.AddPage(settings);
        Assert.True(PrescriptionCanvas.StartFormAt(settings, 5));
        return settings;
    }

    [Fact]
    public void Pages_1_to_4_and_5_to_8_print_as_two_forms()
    {
        var settings = EightPagesInTwoForms();
        var forms = PrescriptionCanvas.Forms(settings);
        Assert.Equal([("Form A", 1, 4), ("Form B", 5, 8)], forms.Select(f => (f.Name, f.From, f.To)));
        Assert.False(PrescriptionCanvas.StartFormAt(settings, 5)); // already a form there
        Assert.False(PrescriptionCanvas.StartFormAt(settings, 1));

        // Form B has its own Rx and Advice: every form shows the whole prescription in its own boxes
        settings.Blocks.Add(PrescriptionCanvas.NewBlock(settings, RxCanvasKinds.Rx, 5));
        settings.Blocks.Add(PrescriptionCanvas.NewBlock(settings, RxCanvasKinds.Advice, 6));
        var back = PrescriptionCanvas.Parse(PrescriptionCanvas.Serialize(settings))!;
        Assert.Equal(2, PrescriptionCanvas.Forms(back).Count);

        var data = PrescriptionCanvas.SampleData();
        var a = PrescriptionCanvas.Paginate(back, data, 0);
        var b = PrescriptionCanvas.Paginate(back, data, 1);
        Assert.Equal([1, 2, 3, 4], a.Select(p => p.DesignPage));
        Assert.Equal([5, 6, 7, 8], b.Select(p => p.DesignPage));
        Assert.Equal(["1/4", "2/4", "3/4", "4/4"], b.Select(p => $"{p.Data.PageNo}/{p.Data.PageTotal}"));
        Assert.Equal(3, a.Sum(p => p.Data.Medicines.Count));
        Assert.Equal(3, b.Sum(p => p.Data.Medicines.Count));
        Assert.Contains("Take rest", b.Single(p => p.DesignPage == 6).Data.Advice);
        Assert.All(b, p => Assert.Equal(1, p.Form));

        var all = PrescriptionCanvas.Paginate(back, data);
        Assert.Equal(Enumerable.Range(1, 8), all.Select(p => p.DesignPage));
        Assert.Equal(4, all[4].Data.PageTotal); // numbered within its own form
    }

    [Fact]
    public void A_list_goes_once_in_each_form_and_forms_with_the_same_list_cannot_be_joined()
    {
        var settings = EightPagesInTwoForms();
        Assert.Empty(PrescriptionCanvas.JoinFormWithPrevious(settings, 5)); // nothing clashes yet
        Assert.Single(PrescriptionCanvas.Forms(settings));
        Assert.Empty(settings.Forms); // one form again: no names kept

        PrescriptionCanvas.StartFormAt(settings, 5);
        settings.Blocks.Add(PrescriptionCanvas.NewBlock(settings, RxCanvasKinds.Rx, 7));
        var clash = PrescriptionCanvas.JoinFormWithPrevious(settings, 5);
        Assert.Equal(["Rx: medicines"], clash);
        Assert.Equal(2, PrescriptionCanvas.Forms(settings).Count);
    }

    [Fact]
    public void The_print_starts_on_the_first_form_before_medicines_and_on_the_Rx_form_after()
    {
        var settings = EightPagesInTwoForms();
        settings.Blocks.Single(b => b.Kind == RxCanvasKinds.Rx).Page = 5; // Rx only in Form B
        var data = PrescriptionCanvas.SampleData();
        Assert.Equal(1, PrescriptionCanvas.SuggestedForm(settings, data));
        data.Medicines = [];
        Assert.Equal(0, PrescriptionCanvas.SuggestedForm(settings, data));
        Assert.Equal(0, PrescriptionCanvas.SuggestedForm(PrescriptionCanvas.Sample("A4"), PrescriptionCanvas.SampleData()));
    }

    [Fact]
    public void Taking_out_pages_keeps_the_forms_in_step()
    {
        var settings = EightPagesInTwoForms();
        settings.Blocks.Single(b => b.Kind == RxCanvasKinds.Advice).Page = 5; // Form B's first page holds Advice

        PrescriptionCanvas.RemovePage(settings, 5); // Form B's first page: Advice moves to its next page
        Assert.Equal([(1, 4), (5, 7)], PrescriptionCanvas.Forms(settings).Select(f => (f.From, f.To)));
        Assert.Equal(5, settings.Blocks.Single(b => b.Kind == RxCanvasKinds.Advice).Page);

        PrescriptionCanvas.RemovePage(settings, 2); // a page of Form A: Form B moves up
        Assert.Equal([(1, 3), (4, 6)], PrescriptionCanvas.Forms(settings).Select(f => (f.From, f.To)));
        Assert.Equal(4, settings.Blocks.Single(b => b.Kind == RxCanvasKinds.Advice).Page);

        // Form C with only page 7: taking it out ends Form C, its Advice copy goes (Form B has one)
        PrescriptionCanvas.AddPage(settings);
        PrescriptionCanvas.StartFormAt(settings, 7);
        settings.Blocks.Add(PrescriptionCanvas.NewBlock(settings, RxCanvasKinds.Advice, 7));
        PrescriptionCanvas.RemovePage(settings, 7);
        Assert.Equal(2, PrescriptionCanvas.Forms(settings).Count);
        Assert.Single(settings.Blocks, b => b.Kind == RxCanvasKinds.Advice);
        Assert.All(settings.Blocks, b => Assert.InRange(b.Page, 1, settings.PageCount));
    }

    [Fact]
    public void Too_many_items_stop_at_the_sheet_limit_and_the_last_sheet_takes_the_rest()
    {
        var data = PrescriptionCanvas.SampleData();
        data.Medicines = Enumerable.Range(1, 200).Select(i => new RxCanvasMedicine { Name = $"Tab. Medicine {i}", Dose = "1 + 0 + 1" }).ToList();
        var pages = PrescriptionCanvas.Paginate(PrescriptionCanvas.Sample("A5"), data);
        Assert.Equal(1 + PrescriptionCanvas.MaxExtraSheets, pages.Count);
        Assert.Equal(200, pages.Sum(p => p.Data.Medicines.Count));
    }
}

// The canvas page drawn as HTML: on a printed pad the pad's own parts are left out, and the medicines are there.
public sealed class PrescriptionCanvasRenderingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Renders_the_patient_part_and_leaves_out_pad_parts_on_a_printed_pad(bool pad)
    {
        var settings = PrescriptionCanvas.Sample("A4");
        settings.PrePrintedPad = pad;
        var data = PrescriptionCanvas.SampleData();
        var html = await RenderAsync(settings, data, design: false);

        Assert.Contains("rxc-page", html);
        Assert.Contains("Tab. Napa 500 mg", html);
        Assert.Contains("Md. Rahim Uddin", html);
        Assert.Contains("width:210mm", html);
        Assert.Equal(!pad, html.Contains("rxc-k-doctor"));
        Assert.Equal(!pad, html.Contains("rxc-k-hline"));
        Assert.DoesNotContain("rxc-resize", html);
        Assert.DoesNotContain("rxc-pageno", html);

        var preview = Environment.GetEnvironmentVariable("RXC_PREVIEW_DIR");
        if (!string.IsNullOrWhiteSpace(preview))
        {
            File.WriteAllText(Path.Combine(preview, pad ? "rxc_pad.html" : "rxc_plain.html"), Wrap(html));
            File.WriteAllText(Path.Combine(preview, pad ? "rxc_pad_design.html" : "rxc_plain_design.html"), Wrap(await RenderAsync(settings, data, design: true)));
            File.WriteAllText(Path.Combine(preview, pad ? "rxc_pad_a5.html" : "rxc_plain_a5.html"), Wrap(await RenderAsync(PrescriptionCanvas.Rescale(settings, "A5"), data, design: false)));
        }
    }

    [Fact]
    public async Task A_continuation_sheet_numbers_on_and_says_contd()
    {
        var settings = PrescriptionCanvas.Sample("A4");
        var pages = PrescriptionCanvas.Paginate(settings, PrescriptionCanvas.LongSample(PrescriptionCanvas.SampleData()));
        var second = pages[1].Data;
        var html = await RenderAsync(settings, second, design: false);

        Assert.Contains($"start=\"{second.RxStart}\"", html);
        Assert.Contains("(contd.)", html);
        Assert.Contains($"Page 2/{pages.Count}", html);
        Assert.Contains("Md. Rahim Uddin", html);
        Assert.DoesNotContain("rxc-k-vitals", html);
        Assert.DoesNotContain("BP:", html);

        // page 2 of a two-page pad shows only its own boxes
        PrescriptionCanvas.AddPage(settings);
        settings.Blocks.Single(b => b.Kind == RxCanvasKinds.Advice).Page = 2;
        var page2 = await RenderAsync(settings, PrescriptionCanvas.SampleData(), design: true, page: 2);
        Assert.Contains("rxc-k-advice", page2);
        Assert.Contains("rxc-k-patient", page2);
        Assert.DoesNotContain("rxc-k-rx", page2);
    }

    private static string Wrap(string html) =>
        "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><link rel=\"stylesheet\" href=\"file:///D:/Shamim%20Sir/HPM-Web/HPM.Web/wwwroot/app.css\"></head>"
        + "<body style=\"margin:0;padding:16px;background:#e2e8f0\">" + html + "</body></html>";

    private static async Task<string> RenderAsync(RxCanvasSettings settings, RxCanvasData data, bool design, int page = 1)
    {
        var dbName = Guid.NewGuid().ToString();
        var options = new DbContextOptionsBuilder<HpmDbContext>().UseInMemoryDatabase(dbName).Options;
        var services = new ServiceCollection(); services.AddLogging(); services.AddMemoryCache();
        services.AddSingleton<IDbContextFactory<HpmDbContext>>(new Factory(options));
        services.AddSingleton<HospitalSetupService>(); services.AddSingleton<HospitalMasterCacheService>(); services.AddSingleton<I18nService>();
        services.AddSingleton<IBarcodeQrService, BarcodeQrService>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<PrescriptionCanvasSheet>(ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(PrescriptionCanvasSheet.Settings)] = settings,
            [nameof(PrescriptionCanvasSheet.Data)] = data,
            [nameof(PrescriptionCanvasSheet.Design)] = design,
            [nameof(PrescriptionCanvasSheet.Page)] = page
        }))).ToHtmlString());
    }

    private sealed class Factory(DbContextOptions<HpmDbContext> options) : IDbContextFactory<HpmDbContext>
    {
        public HpmDbContext CreateDbContext() => new(options);
    }
}
