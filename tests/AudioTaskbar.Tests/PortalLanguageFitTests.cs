namespace AudioTaskbar.Tests;

/// <summary>
/// v5.5: the v5.4.3 no-clip checks again in English, Japanese and Chinese (the Vietnamese runs are the original tests).
/// English is longer than Vietnamese in several rows and Japanese / Chinese use another font with taller lines, so each
/// check runs at every scale in every language, inside a Lang.Use scope (the panel takes its language from its config).
/// </summary>
public partial class PortalTextFitTests
{
    public static IEnumerable<object[]> LanguageScales() =>
        from lang in new[] { Lang.En, Lang.Ja, Lang.Zh }
        from s in new[] { 1f, 1.1f, 1.25f, 1.33f, 1.5f, 1.75f, 2f, 2.5f }
        select new object[] { lang, s };

    public static IEnumerable<object[]> LanguageDpiMoves() =>
        from lang in new[] { Lang.En, Lang.Ja, Lang.Zh }
        from m in new[] { (96, 144), (144, 96) }
        select new object[] { lang, m.Item1, m.Item2 };

    [Theory]
    [MemberData(nameof(LanguageScales))]
    public void In_every_language_every_text_fits_its_control_and_its_parent(string lang, float scale)
    {
        using var _ = Lang.Use(lang);
        Every_label_button_checkbox_and_dropdown_fits_its_text_and_its_parent(scale);
    }

    [Theory]
    [MemberData(nameof(LanguageScales))]
    public void In_every_language_a_short_screen_with_a_scroll_bar_still_fits(string lang, float scale)
    {
        using var _ = Lang.Use(lang);
        The_same_holds_in_the_narrowest_window_a_short_screen_gives(scale);
    }

    [Theory]
    [MemberData(nameof(LanguageScales))]
    public void In_every_language_a_1024_by_768_work_area_never_spills(string lang, float scale)
    {
        using var _ = Lang.Use(lang);
        A_1024_by_768_work_area_never_lets_a_control_spill_the_client(scale);
    }

    [Theory]
    [MemberData(nameof(LanguageScales))]
    public void In_every_language_no_text_touches_its_control_edge_in_the_pixels_drawn(string lang, float scale)
    {
        using var _ = Lang.Use(lang);
        No_label_or_button_text_touches_the_edge_of_its_control_in_the_pixels_really_drawn(scale);
    }

    [Theory]
    [MemberData(nameof(LanguageScales))]
    public void In_every_language_items_that_share_a_row_share_a_centre_line(string lang, float scale)
    {
        using var _ = Lang.Use(lang);
        Items_that_share_a_row_share_a_centre_line(scale);
    }

    [Theory]
    [MemberData(nameof(LanguageScales))]
    public void In_every_language_each_value_label_has_room_for_its_longest_text(string lang, float scale)
    {
        using var _ = Lang.Use(lang);
        WithPanel(scale, f =>
        {
            string worst = "100%" + PortalForm.AutoSuffix;
            foreach (var id in SoundEffects.Ids)
            {
                var v = f.EffectValueLabel(id);
                int need = TextRenderer.MeasureText(worst, v.Font, new Size(int.MaxValue, int.MaxValue), Raw).Width;
                Assert.True(v.ClientSize.Width >= need + (int)Math.Round(3 * scale), $"{lang} {scale:0.##}×: value label of {id} is {v.ClientSize.Width}px, '{worst}' is {need}px");
            }
        });
    }

    [Theory]
    [MemberData(nameof(LanguageDpiMoves))]
    public void In_every_language_a_monitor_change_still_fits_like_a_fresh_layout(string lang, int fromDpi, int toDpi)
    {
        using var _ = Lang.Use(lang);
        After_the_window_moves_to_a_monitor_with_another_scale_every_text_still_fits_like_a_fresh_layout(fromDpi, toDpi);
    }

    [Theory]
    [MemberData(nameof(LanguageScales))]
    public void After_a_live_language_switch_every_text_still_fits(string lang, float scale)
    {
        using var _ = Lang.Use(Lang.Vi);
        WithPanel(scale, f =>
        {
            f.LanguageBox.SelectedIndex = Lang.Index(lang);
            for (int i = 0; i < 3; i++) Application.DoEvents();
            f.FitTo(new Rectangle(-32000, -32000, 6000, 8000), reposition: false);
            for (int i = 0; i < 3; i++) Application.DoEvents();
            Assert.Equal(lang, f.ShownLanguage);
            NoProblems(Audit(f, scale), $"after switching to {lang}");
        });
    }

    [Theory]
    [InlineData(Lang.Vi, "Đổi sau mỗi")]
    [InlineData(Lang.En, "Change every")]
    [InlineData(Lang.Ja, "切り替え間隔")]
    [InlineData(Lang.Zh, "切换间隔")]
    public void Weather_interval_row_fits_and_is_labelled_in_every_language(string lang, string label)
    {
        using var _ = Lang.Use(lang);
        foreach (float scale in new[] { 1f, 1.5f, 2.5f })
        {
            WithPanel(scale, f =>
            {
                Assert.Equal(lang, f.ShownLanguage);
                Assert.True(f.WeatherIntervalShown, $"{lang} {scale:0.##}×: interval row should show for Ngẫu nhiên");
                Assert.True(f.WeatherCycleMinutesBox.Visible);
                Assert.Contains(label, f.AllTexts());
                Assert.Equal(0.5m, f.WeatherCycleMinutesBox.Minimum);
                Assert.Equal(1440m, f.WeatherCycleMinutesBox.Maximum);
                NoProblems(Audit(f, scale), $"{lang} {scale:0.##}× weather interval row");
            });
        }
    }
}
