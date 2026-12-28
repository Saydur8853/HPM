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

        await PrescriptionCanvas.SaveAsync(db, 7, PrescriptionCanvas.Sample("A4"), "data:image/jpeg;base64,AAAA", 1);
        await PrescriptionCanvas.SaveAsync(db, 7, PrescriptionCanvas.Sample("A5"), null, 1);

        Assert.Equal(1, await db.PrescriptionLayouts.CountAsync());
        var saved = await PrescriptionCanvas.LoadAsync(db, 7);
        Assert.Equal("A5", saved!.Value.Settings.Paper);
        Assert.Null(saved.Value.Background);
        Assert.Null(await PrescriptionCanvas.LoadAsync(db, 8));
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

        var preview = Environment.GetEnvironmentVariable("RXC_PREVIEW_DIR");
        if (!string.IsNullOrWhiteSpace(preview))
        {
            File.WriteAllText(Path.Combine(preview, pad ? "rxc_pad.html" : "rxc_plain.html"), Wrap(html));
            File.WriteAllText(Path.Combine(preview, pad ? "rxc_pad_design.html" : "rxc_plain_design.html"), Wrap(await RenderAsync(settings, data, design: true)));
            File.WriteAllText(Path.Combine(preview, pad ? "rxc_pad_a5.html" : "rxc_plain_a5.html"), Wrap(await RenderAsync(PrescriptionCanvas.Rescale(settings, "A5"), data, design: false)));
        }
    }

    private static string Wrap(string html) =>
        "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><link rel=\"stylesheet\" href=\"file:///D:/Shamim%20Sir/HPM-Web/HPM.Web/wwwroot/app.css\"></head>"
        + "<body style=\"margin:0;padding:16px;background:#e2e8f0\">" + html + "</body></html>";

    private static async Task<string> RenderAsync(RxCanvasSettings settings, RxCanvasData data, bool design)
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
            [nameof(PrescriptionCanvasSheet.Design)] = design
        }))).ToHtmlString());
    }

    private sealed class Factory(DbContextOptions<HpmDbContext> options) : IDbContextFactory<HpmDbContext>
    {
        public HpmDbContext CreateDbContext() => new(options);
    }
}
