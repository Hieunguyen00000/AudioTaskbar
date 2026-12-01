using System.Drawing.Text;

namespace AudioTaskbar.Tests;

/// <summary>
/// v5.5.0: in Windows light mode the tray (clock, volume, network) is drawn black; with the stock fill hidden it sank
/// into the scene. Auto makes the tray text and glyphs white through TaskbarTap and never draws a plate; the plate is
/// an opt-in that keeps WCAG AA contrast, and nothing is drawn while the scene is not under the taskbar.
/// </summary>
public class TrayContrastTests
{
    [Theory]
    [InlineData(null, "auto")]
    [InlineData("", "auto")]
    [InlineData("AUTO", "auto")]
    [InlineData("white", "auto")]
    [InlineData("plate", "plate")]
    [InlineData(" Scrim ", "plate")]
    [InlineData("off", "off")]
    [InlineData("system", "off")]
    public void Setting_values_normalize(string? raw, string expected)
        => Assert.Equal(expected, TrayContrast.Normalize(raw));

    [Fact]
    public void Default_config_is_auto_and_old_or_odd_values_are_fixed_on_load()
    {
        Assert.Equal(TrayContrast.Auto, new AppConfig().TrayContrast);
        using var d = new TempDir();
        var p = d.File("config.json");
        File.WriteAllText(p, "{ \"trayContrast\": \"scrim\" }");
        Assert.Equal(TrayContrast.Plate, ConfigStore.Load(p).TrayContrast);
        File.WriteAllText(p, "{ \"trayContrast\": \"???\" }");
        Assert.Equal(TrayContrast.Auto, ConfigStore.Load(p).TrayContrast);
        File.WriteAllText(p, "{ }");
        Assert.Equal(TrayContrast.Auto, ConfigStore.Load(p).TrayContrast);
    }

    [Theory]
    [InlineData("auto", true, true)]
    [InlineData("auto", false, false)]   // dark mode: the tray is already white
    [InlineData("plate", true, false)]   // plate never touches Explorer's tray
    [InlineData("off", true, false)]
    public void Only_auto_in_light_mode_asks_the_TAP_for_a_white_tray(string mode, bool light, bool expected)
        => Assert.Equal(expected, TrayContrast.WantsWhiteTray(mode, light));

    [Theory]
    // mode, light, behind, expected
    [InlineData("auto", true, true, "None")]         // white text, never a light plate (Hieu, t77u)
    [InlineData("auto", false, true, "None")]        // dark mode unchanged
    [InlineData("plate", true, true, "LightPlate")]  // opt-in: Windows colours plus a plate
    [InlineData("plate", false, true, "DarkPlate")]
    [InlineData("off", true, true, "None")]
    [InlineData("auto", true, false, "None")]        // icon-safe mode: stock bar is under the tray
    [InlineData("plate", true, false, "None")]
    public void Plate_only_when_opted_in(string mode, bool light, bool behind, string expected)
        => Assert.Equal(Enum.Parse<TrayAid>(expected), TrayContrast.Decide(mode, light, behind));

    [Theory]
    // wantsWhite, tapLoaded, whiteTextLoaded, expected
    [InlineData(true, true, false, true)]    // older TaskbarTap in Explorer (the 8d4c158 test run): ask for a restart
    [InlineData(true, true, true, false)]    // new TaskbarTap loaded
    [InlineData(true, false, false, false)]  // nothing loaded yet: the new DLL will be injected
    [InlineData(false, true, false, false)]  // dark mode / plate / off: nothing to ask for
    public void Explorer_restart_hint_when_the_loaded_TAP_cannot_whiten_the_tray(bool wants, bool loaded, bool white, bool expected)
        => Assert.Equal(expected, TrayContrast.NeedsExplorerRestartForWhiteTray(wants, loaded, white));

    public static IEnumerable<object[]> SceneColors() => new[]
    {
        new object[] { Color.Black }, new object[] { Color.White }, new object[] { Color.FromArgb(18, 26, 52) },  // night sky
        new object[] { Color.FromArgb(120, 170, 230) }, new object[] { Color.FromArgb(40, 90, 40) },             // day sky, grass
        new object[] { Color.FromArgb(230, 140, 60) }, new object[] { Color.FromArgb(128, 128, 128) },
    };

    [Theory]
    [MemberData(nameof(SceneColors))]
    public void Both_plates_keep_AA_contrast_for_the_tray_glyphs_over_any_scene(Color scene)
    {
        foreach (var aid in new[] { TrayAid.LightPlate, TrayAid.DarkPlate })
        {
            var under = TrayContrast.Over(TrayContrast.PlateColor(aid), scene);
            double ratio = TrayContrast.ContrastRatio(TrayContrast.GlyphColor(aid), under);
            Assert.True(ratio >= TrayContrast.MinContrast, $"{aid} over {scene}: {ratio:0.00}");
        }
    }

    [Fact]
    public void Contrast_math_matches_WCAG()
    {
        Assert.Equal(21.0, TrayContrast.ContrastRatio(Color.Black, Color.White), 1);
        Assert.Equal(1.0, TrayContrast.ContrastRatio(Color.Red, Color.Red), 3);
        Assert.Equal(Color.FromArgb(255, 128, 128, 128).ToArgb(), TrayContrast.Over(Color.FromArgb(128, 255, 255, 255), Color.Black).ToArgb());
    }

    [Fact]
    public void Plate_rect_covers_the_tray_with_a_margin_inside_the_bar()
    {
        var bar = new Rectangle(0, 1032, 1920, 48);
        var tray = new Rectangle(1700, 1032, 220, 48);
        var r = TrayContrast.PlateRect(tray, bar, 1f);
        Assert.Equal(Rectangle.FromLTRB(1696, 4, 1920, 44), r);
        Assert.True(TrayContrast.PlateRect(Rectangle.Empty, bar, 1f).IsEmpty);
        // Vertical bar on the right: margin along Y, inset across X.
        var vbar = new Rectangle(1872, 0, 48, 1080);
        var vr = TrayContrast.PlateRect(new Rectangle(1872, 900, 48, 180), vbar, 1f);
        Assert.Equal(Rectangle.FromLTRB(4, 896, 44, 1080), vr);
    }

    /// <summary>
    /// Headless pixel check (no real taskbar): "12:00" drawn like the tray clock over the night scene. Row 1 is the
    /// light-mode black clock (sinks), row 2 the black clock on the opt-in plate, row 3 the auto white clock (no plate).
    /// Writes tray-contrast-render.png next to the test binaries.
    /// </summary>
    [Fact]
    public void Rendered_clock_black_sinks_white_reads_without_a_plate()
    {
        const int w = 520, h = 48;
        var scene = Color.FromArgb(18, 26, 52);
        var bar = new Rectangle(0, 0, w, h);
        using var bmp = new Bitmap(w, h * 3 + 8);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Gray);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var sky = new SolidBrush(scene);
            using var font = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Point);
            for (int row = 0; row < 3; row++)
            {
                var st = g.Save();
                g.TranslateTransform(0, row * (h + 4));
                g.FillRectangle(sky, bar);
                var aid = TrayContrast.Decide(row == 1 ? TrayContrast.Plate : TrayContrast.Auto, systemLight: true, behindTaskbar: true);
                TrayContrast.DrawPlate(g, TrayContrast.PlateRect(new Rectangle(380, 0, 140, h), bar, 1f), aid, 1f);
                g.DrawString("12:00", font, row == 2 ? Brushes.White : Brushes.Black, 440, 12);
                g.Restore(st);
            }
        }
        try { bmp.Save(Path.Combine(AppContext.BaseDirectory, "tray-contrast-render.png")); } catch { }

        Color behindGlyphs(int row) => bmp.GetPixel(400, row * (h + 4) + h / 2);
        Assert.True(TrayContrast.ContrastRatio(Color.Black, behindGlyphs(0)) < 1.5, "black clock should sink into the night scene");
        Assert.True(TrayContrast.ContrastRatio(Color.Black, behindGlyphs(1)) >= TrayContrast.MinContrast, "plate keeps the black clock readable");
        Assert.Equal(scene.ToArgb(), behindGlyphs(2).ToArgb()); // auto: no plate at all
        Assert.True(TrayContrast.ContrastRatio(Color.White, behindGlyphs(2)) >= TrayContrast.MinContrast, "white clock on the night scene");
        // Lit glyph pixels in row 3 really are white.
        int lit = 0;
        for (int x = 440; x < 500; x++)
            for (int y = 2 * (h + 4) + 12; y < 2 * (h + 4) + 36; y++)
                if (TrayContrast.Luminance(bmp.GetPixel(x, y)) > 0.8) lit++;
        Assert.True(lit > 20, $"white glyph pixels: {lit}");
    }

    [Fact]
    public void Signal_publishes_only_changes_and_reads_the_TAP_report()
    {
        var want = "Local\\AudioTaskbar.Tests.TrayDark." + Guid.NewGuid().ToString("N");
        var themed = "Local\\AudioTaskbar.Tests.TrayThemed." + Guid.NewGuid().ToString("N");
        using var sig = new TrayThemeSignal(want);
        Assert.True(sig.Publish(true));
        Assert.False(sig.Publish(true));
        Assert.True(EventWaitHandle.OpenExisting(want).WaitOne(0));
        Assert.True(sig.Publish(false));
        Assert.False(EventWaitHandle.OpenExisting(want).WaitOne(0));

        var white = "Local\\AudioTaskbar.Tests.TrayWhite." + Guid.NewGuid().ToString("N");
        Assert.False(TrayThemeSignal.WhiteTextLoaded(white));
        using (new EventWaitHandle(false, EventResetMode.ManualReset, white))
            Assert.True(TrayThemeSignal.WhiteTextLoaded(white));

        Assert.False(TrayThemeSignal.TrayThemedByTap(themed)); // no TAP: never "themed"
        using var tap = new EventWaitHandle(false, EventResetMode.ManualReset, themed);
        Assert.False(TrayThemeSignal.TrayThemedByTap(themed));
        tap.Set();
        Assert.True(TrayThemeSignal.TrayThemedByTap(themed));
    }

    [Fact]
    public void App_and_TaskbarTap_agree_on_the_tray_names_and_the_TAP_saves_before_it_changes()
    {
        var cpp = File.ReadAllText(Path.Combine(TestPaths.RepoRoot(), "src", "TaskbarTap", "TaskbarTap.cpp"));
        string Native(string name) => "L\"" + name.Replace("\\", "\\\\") + "\"";
        Assert.Contains(Native(TrayThemeSignal.TrayDarkName), cpp, StringComparison.Ordinal);
        Assert.Contains(Native(TrayThemeSignal.TrayThemedName), cpp, StringComparison.Ordinal);
        int read = cpp.IndexOf("ReadProperty(r.element, L\"RequestedTheme\"", StringComparison.Ordinal);
        int capture = cpp.IndexOf("Capture(r, snap, L\"RequestedTheme\")", StringComparison.Ordinal);
        int set = cpp.IndexOf("SetProperty(r.element, val, snap.index)", capture, StringComparison.Ordinal);
        Assert.True(read > 0 && capture > read && set > capture, "tray theme must be captured before it is changed");

        // White tray text: capability event, Foreground captured before the white brush goes on, text/glyph types.
        Assert.Contains(Native(TrayThemeSignal.TrayWhiteName), cpp, StringComparison.Ordinal);
        int fgRead = cpp.IndexOf("ReadProperty(r.element, L\"Foreground\"", StringComparison.Ordinal);
        int fgCapture = cpp.IndexOf("Capture(r, snap, L\"Foreground\")", StringComparison.Ordinal);
        int fgSet = cpp.IndexOf("SetProperty(r.element, val, snap.index)", fgCapture, StringComparison.Ordinal);
        Assert.True(fgRead > 0 && fgCapture > fgRead && fgSet > fgCapture, "tray text must be captured before it turns white");
        Assert.Contains("L\"#FFFFFFFF\"", cpp, StringComparison.Ordinal);
        foreach (var t in new[] { "TextBlock", "FontIcon" })
            Assert.Contains("L\".Controls." + t + "\"", cpp, StringComparison.Ordinal);
        Assert.Contains("IsTrayNode(relation.Parent)", cpp, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(LanguageTests.AllLanguages), MemberType = typeof(LanguageTests))]
    public void Menu_lists_three_translated_choices(string lang)
    {
        using var _ = Lang.Use(lang);
        var items = TrayMenuModel.TrayContrasts;
        Assert.Equal(TrayContrast.Ids, items.Select(i => i.Id).ToArray());
        Assert.All(items, i => Assert.False(i.Label.StartsWith("TrayContrast.", StringComparison.Ordinal)));
        Assert.Equal(3, items.Select(i => i.Label).Distinct().Count());
        Assert.False(string.IsNullOrWhiteSpace(S.TrayContrastMenu));
    }
}
