namespace AudioTaskbar.Tests;

/// <summary>
/// v5.4.3: the control panel's vertical bar is owner-drawn in the panel palette, so a dark panel never shows the
/// system light-grey track. The bar stays in the reserved right strip through expand/collapse and RescaleTo,
/// and the scroll range matches the content.
/// </summary>
[Collection("Statics")]
public class PortalScrollBarTests
{
    public static IEnumerable<object[]> Scales() =>
        new[] { 1f, 1.25f, 1.5f, 1.75f }.Select(s => new object[] { s });

    private static void Sta(Action a)
    {
        Exception? err = null;
        var t = new Thread(() => { try { a(); } catch (Exception e) { err = e; } });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        if (err is not null) throw new Exception("STA test failed: " + err, err);
    }

    private static void WithPanel(float scale, Action<PortalForm> body, int? screenHeight = 700, PortalForm.Palette? palette = null) => Sta(() =>
    {
        var prev = PortalForm.Palette.Override;
        if (palette is not null) PortalForm.Palette.Override = palette;
        try
        {
            var cfg = new AppConfig { Season = "cycle", WeatherPreview = "random", SoundAutoMix = true };
            var host = new FakePortalHost(cfg);
            using var f = new PortalForm(host) { StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), ShowInTaskbar = false };
            f.Show();
            f.SettingsExpanded = true; f.SoundExpanded = true;
            f.ApplyScale(scale);
            f.FitTo(new Rectangle(-32000, -32000, 6000, screenHeight ?? 8000), reposition: false);
            for (int i = 0; i < 3; i++) Application.DoEvents();
            try { body(f); }
            finally { f.ForceClose(); }
        }
        finally { PortalForm.Palette.Override = prev; }
    });

    private static bool Near(Color a, Color b, int slop = 3) =>
        Math.Abs(a.R - b.R) <= slop && Math.Abs(a.G - b.G) <= slop && Math.Abs(a.B - b.B) <= slop;

    /// <summary>Classic Windows light scrollbar track / thumb — the colours the old AutoScroll bar used on a dark panel.</summary>
    private static bool IsSystemLight(Color c) =>
        (c.R >= 230 && c.G >= 230 && c.B >= 230) || (c.R >= 200 && c.G >= 200 && c.B >= 200 && Math.Abs(c.R - c.G) < 12 && Math.Abs(c.G - c.B) < 12 && c.R - Math.Min(c.G, c.B) < 12 && (c.R + c.G + c.B) / 3 >= 200);

    [Theory]
    [MemberData(nameof(Scales))]
    public void A_short_screen_shows_the_custom_bar_and_a_tall_one_hides_it(float scale)
        => WithPanel(scale, f =>
        {
            Assert.True(f.Scrolling);
            Assert.True(f.DarkScrollBarVisible);
            Assert.False(f.AutoScroll);
            Assert.True(f.ScrollMaximum > 0);
            Assert.Equal(0, f.ScrollY);
            Assert.True(f.ScrollBarWidth >= Math.Max((int)MathF.Round(12 * scale), 8));
            var bar = f.ScrollBarBounds;
            Assert.True(bar.Width == f.ScrollBarWidth && bar.Height == f.ClientSize.Height);
            Assert.Equal(f.ClientSize.Width, bar.Right);
            Assert.True(bar.Left >= f.ContentWidthNeeded, $"bar at x={bar.Left} covers the content (content {f.ContentWidthNeeded})");
            f.SettingsExpanded = false; f.SoundExpanded = false;
            f.FitTo(new Rectangle(-32000, -32000, 6000, 8000), reposition: false);
            Assert.False(f.Scrolling);
            Assert.False(f.DarkScrollBarVisible);
            Assert.Equal(0, f.ScrollMaximum);
            Assert.Equal(0, f.ScrollY);
        });

    [Theory]
    [MemberData(nameof(Scales))]
    public void Track_and_thumb_stay_inside_the_panel_palette_in_every_state(float scale)
        => WithPanel(scale, f =>
        {
            var (track, idle, hover, drag) = f.ScrollBarColors;
            Assert.True(Near(track, f.PanelBackColor), $"track {track} should match the panel back {f.PanelBackColor}");
            // The light palette's Back is itself RGB(242,244,247). That is the panel, not leftover system chrome.
            if (f.PanelIsDark)
                Assert.False(IsSystemLight(track), $"dark panel track {track} is the system light-grey");
            foreach (var (name, c) in new[] { ("idle", idle), ("hover", hover), ("drag", drag) })
            {
                if (f.PanelIsDark)
                    Assert.False(IsSystemLight(c), $"{name} thumb {c} is the system light-grey");
                else
                    Assert.False(IsSystemLight(c) && !Near(c, track, 12), $"{name} thumb {c} disappeared into the light track");
                double contrast = PortalForm.Contrast(c, track);
                Assert.True(contrast >= 1.35 && contrast <= 8.0, $"{name} thumb {c} on track {track} has contrast {contrast:0.00}, wants 1.35–8");
                if (f.PanelIsDark)
                    Assert.True(c.R < 200 && c.G < 200 && c.B < 200, $"{name} thumb {c} is too light for a dark panel");
            }
            // hover is between idle and drag, so the three states are distinct and ordered
            Assert.True(PortalForm.Contrast(hover, track) > PortalForm.Contrast(idle, track) - 0.01);
            Assert.True(PortalForm.Contrast(drag, track) > PortalForm.Contrast(hover, track) - 0.01);
        });

    [Theory]
    [MemberData(nameof(Scales))]
    public void DrawToBitmap_paints_a_track_in_the_panel_colour_and_a_visible_thumb(float scale)
        => WithPanel(scale, f =>
        {
            f.ScrollContentTo(f.ScrollMaximum / 2);
            for (int i = 0; i < 3; i++) Application.DoEvents();
            var bar = f.ScrollBarBounds;
            var track = f.ScrollBarColors.Track;
            var thumb = f.ScrollBarColors.ThumbIdle;
            var thumbRect = f.ScrollBarThumbRect;
            Assert.True(thumbRect.Height >= 8 && thumbRect.Width >= 3, $"thumb {thumbRect}");
            using var strip = new Bitmap(bar.Width, bar.Height);
            f.Controls.OfType<Control>().Single(c => c.Bounds == bar).DrawToBitmap(strip, new Rectangle(0, 0, bar.Width, bar.Height));
            int trackPx = 0, thumbPx = 0, lightPx = 0;
            for (int y = 0; y < strip.Height; y++)
            for (int x = 0; x < strip.Width; x++)
            {
                var px = strip.GetPixel(x, y);
                if (IsSystemLight(px) && !Near(px, track, 6)) lightPx++;
                if (Near(px, track, 6)) trackPx++;
                if (Near(px, thumb, 18)) thumbPx++;
            }
            int total = strip.Width * strip.Height;
            Assert.True(trackPx > total / 2, $"track pixels {trackPx}/{total} — the bar does not match the panel background");
            Assert.True(thumbPx > 20, $"thumb pixels {thumbPx} — the thumb was not painted");
            // On a light panel the track is itself light-grey; antialiased thumb edges can sit just outside Near(track, 6).
            // The forced-dark test below is the one that forbids a light system bar.
            if (f.PanelIsDark)
                Assert.True(lightPx < total / 20, $"system light-grey pixels {lightPx}/{total} on the custom bar");
        });

    [Theory]
    [MemberData(nameof(Scales))]
    public void A_forced_dark_panel_never_paints_a_light_system_bar(float scale)
        => WithPanel(scale, f =>
        {
            Assert.True(f.PanelIsDark);
            var (track, idle, hover, drag) = f.ScrollBarColors;
            Assert.True(Near(track, f.PanelBackColor));
            Assert.False(IsSystemLight(track));
            foreach (var c in new[] { idle, hover, drag })
                Assert.False(IsSystemLight(c));
            f.ScrollContentTo(Math.Max(1, f.ScrollMaximum / 2));
            for (int i = 0; i < 3; i++) Application.DoEvents();
            var bar = f.ScrollBarBounds;
            using var strip = new Bitmap(bar.Width, bar.Height);
            f.Controls.OfType<Control>().Single(c => c.Bounds == bar).DrawToBitmap(strip, new Rectangle(0, 0, bar.Width, bar.Height));
            int lightPx = 0, trackPx = 0, thumbPx = 0;
            for (int y = 0; y < strip.Height; y++)
            for (int x = 0; x < strip.Width; x++)
            {
                var px = strip.GetPixel(x, y);
                if (IsSystemLight(px)) lightPx++;
                if (Near(px, track, 6)) trackPx++;
                if (Near(px, idle, 18)) thumbPx++;
            }
            int total = strip.Width * strip.Height;
            Assert.True(trackPx > total / 2, $"track pixels {trackPx}/{total}");
            Assert.True(thumbPx > 20, $"thumb pixels {thumbPx}");
            Assert.True(lightPx < total / 20, $"system light-grey pixels {lightPx}/{total} on a dark panel bar");
        }, palette: PortalForm.Palette.DarkTheme());

    [Theory]
    [MemberData(nameof(Scales))]
    public void Scroll_range_follows_expand_and_collapse_and_ScrollContentTo_moves_the_stack(float scale)
        => WithPanel(scale, f =>
        {
            int maxBoth = f.ScrollMaximum;
            Assert.True(maxBoth > 50 * scale, $"range {maxBoth} too small at {scale:0.##}×");
            int mid = maxBoth / 2;
            f.ScrollContentTo(mid);
            Assert.Equal(mid, f.ScrollY);
            Assert.Equal(f.Padding.Top - mid, f.Content.Location.Y);
            f.HandleMouseWheel(120); // one notch up
            Assert.True(f.ScrollY < mid, "wheel up should reduce ScrollY");
            f.HandleMouseWheel(-120);
            Assert.True(f.ScrollY >= mid - 1, "wheel down should go back");

            f.SettingsExpanded = false;
            f.FitTo(new Rectangle(-32000, -32000, 6000, 700), reposition: false);
            for (int i = 0; i < 3; i++) Application.DoEvents();
            Assert.True(f.DarkScrollBarVisible);
            Assert.True(f.ScrollMaximum < maxBoth, $"collapsing settings should shrink the range ({f.ScrollMaximum} !< {maxBoth})");
            Assert.True(f.ScrollY <= f.ScrollMaximum);

            f.SoundExpanded = false;
            f.FitTo(new Rectangle(-32000, -32000, 6000, 700), reposition: false);
            // both sections closed: the panel may still scroll on a very short 700-px logical screen at large scale
            if (f.Scrolling)
            {
                Assert.True(f.DarkScrollBarVisible);
                Assert.True(f.ScrollMaximum < maxBoth);
            }
            else
            {
                Assert.False(f.DarkScrollBarVisible);
                Assert.Equal(0, f.ScrollMaximum);
            }
        });

    [Theory]
    [InlineData(96, 120)]
    [InlineData(120, 144)]
    [InlineData(144, 96)]
    [InlineData(120, 168)]
    public void After_RescaleTo_the_bar_is_still_present_and_the_range_stays_usable(int fromDpi, int toDpi)
        => WithPanel(fromDpi / 96f, f =>
        {
            Assert.True(f.DarkScrollBarVisible);
            int wFrom = f.ScrollBarWidth;
            f.ScrollContentTo(Math.Max(1, f.ScrollMaximum / 3));
            f.RescaleTo(toDpi);
            f.FitTo(new Rectangle(-32000, -32000, 6000, 700), reposition: false);
            for (int i = 0; i < 3; i++) Application.DoEvents();
            Assert.True(f.Scrolling);
            Assert.True(f.DarkScrollBarVisible);
            Assert.False(f.AutoScroll);
            if (toDpi > fromDpi) Assert.True(f.ScrollBarWidth >= wFrom);
            if (toDpi < fromDpi) Assert.True(f.ScrollBarWidth <= wFrom);
            Assert.True(f.ScrollMaximum > 0);
            Assert.True(f.ScrollY <= f.ScrollMaximum);
            f.ScrollContentTo(f.ScrollMaximum);
            Assert.Equal(f.ScrollMaximum, f.ScrollY);
            Assert.Equal(f.Padding.Top - f.ScrollY, f.Content.Location.Y);
            Assert.True(f.ClientSize.Width >= f.ContentWidthNeeded + f.ScrollBarWidth);
            var (track, idle, _, _) = f.ScrollBarColors;
            Assert.True(Near(track, f.PanelBackColor));
            Assert.False(IsSystemLight(idle));
        }, screenHeight: 700);

    [Fact]
    public void Clicking_the_track_pages_and_the_thumb_stays_inside_the_bar()
        => WithPanel(1.25f, f =>
        {
            var bar = (PortalForm.DarkVScrollBar)f.Controls.Cast<Control>().Single(c => c.Bounds == f.ScrollBarBounds);
            int before = f.ScrollY;
            var thumb = f.ScrollBarThumbRect;
            Assert.True(thumb.Bottom < bar.Height - 8, "need room below the thumb to page down");
            bar.PageTowards(bar.Height - 2);
            Assert.True(f.ScrollY > before, $"page down did not move ({before} -> {f.ScrollY})");
            int paged = f.ScrollY;
            bar.PageTowards(0);
            Assert.True(f.ScrollY < paged, $"page up did not move ({paged} -> {f.ScrollY})");
            var t = f.ScrollBarThumbRect;
            Assert.True(t.Y >= 0 && t.Bottom <= f.ScrollBarBounds.Height);
            Assert.True(t.X >= 0 && t.Right <= f.ScrollBarBounds.Width);
        });

    [Fact]
    public void Opening_a_combo_in_dark_mode_themes_the_drop_down_list_scrollbar()
        => WithPanel(1.25f, f =>
        {
            if (!f.PanelIsDark) return;
            PortalForm.LastComboListTheme = null;
            f.RegionBox.DroppedDown = true;
            for (int i = 0; i < 4; i++) Application.DoEvents();
            Assert.Equal("DarkMode_Explorer", PortalForm.LastComboListTheme);
            f.RegionBox.DroppedDown = false;
        }, screenHeight: 8000);

    /// <summary>
    /// Expanding or collapsing "Cài đặt" used to reset the custom scrollbar to Y=0, so the panel
    /// jumped back to the top. The offset must stay (clamped to the new range) and the header stay in view.
    /// </summary>
    [Fact]
    public void Toggling_settings_keeps_the_scroll_offset_and_the_header_in_view()
        => WithPanel(1.25f, f =>
        {
            f.SettingsExpanded = false;
            f.FitTo(new Rectangle(-32000, -32000, 6000, 700), reposition: false);
            for (int i = 0; i < 3; i++) Application.DoEvents();
            Assert.True(f.Scrolling, "the panel must already scroll with settings closed so the jump can be seen");

            var header = f.SettingsHeader;
            Point inStack = f.Content.PointToClient(header.PointToScreen(Point.Empty));
            int target = Math.Clamp(inStack.Y - f.ScrollViewport / 3, 1, f.ScrollMaximum);
            f.ScrollContentTo(target);
            Assert.True(f.ScrollY > 0, $"should start scrolled away from the top (Y={f.ScrollY})");
            int before = f.ScrollY;
            header.Focus();

            f.SettingsExpanded = true;
            f.FitTo(new Rectangle(-32000, -32000, 6000, 700), reposition: false);
            for (int i = 0; i < 3; i++) Application.DoEvents();

            Assert.True(f.SettingsExpanded);
            Assert.True(f.Scrolling);
            Assert.Equal(before, f.ScrollY);
            Assert.True(HeaderInView(f, header), $"header left the viewport after expand (Y={f.ScrollY}, form-y={FormY(f, header)})");
            AssertFocusStayedOnSection(f, header, "after expand");

            f.SettingsExpanded = false;
            f.FitTo(new Rectangle(-32000, -32000, 6000, 700), reposition: false);
            for (int i = 0; i < 3; i++) Application.DoEvents();

            Assert.False(f.SettingsExpanded);
            Assert.Equal(Math.Min(before, f.ScrollMaximum), f.ScrollY);
            Assert.True(f.ScrollY > 0, $"collapsing must not jump back to the top (Y={f.ScrollY})");
            Assert.True(HeaderInView(f, header), $"header left the viewport after collapse (Y={f.ScrollY}, form-y={FormY(f, header)})");
            AssertFocusStayedOnSection(f, header, "after collapse");
        }, screenHeight: 700);

    /// <summary>
    /// Hovering a closed drop-down and rolling the wheel used to change the selected option.
    /// The closed combo must ignore the wheel for selection; the panel should scroll instead.
    /// </summary>
    [Fact]
    public void Wheel_over_a_closed_combo_scrolls_the_panel_and_keeps_the_selection()
        => WithPanel(1.25f, f =>
        {
            Assert.True(f.Scrolling);
            f.ScrollContentTo(Math.Max(1, f.ScrollMaximum / 2));
            int mid = f.ScrollY;
            Assert.True(mid > 0 && mid < f.ScrollMaximum, $"need room to scroll both ways (Y={mid}, max={f.ScrollMaximum})");

            var combos = new (string Name, ComboBox Box)[]
            {
                ("region", f.RegionBox),
                ("weather", f.WeatherBox),
                ("season", f.SeasonBox),
                ("time", f.TimeBox),
                ("hotkey", f.HotkeyBox),
                ("language", f.LanguageBox),
            };
            foreach (var (name, box) in combos)
            {
                Assert.True(box.Items.Count >= 2, $"{name} should have at least two options");
                Assert.True(box.SelectedIndex >= 0, $"{name} should already have a selection");
                Assert.False(box.DroppedDown, $"{name} must stay closed");
                int selected = box.SelectedIndex;
                f.ScrollContentTo(mid);

                SendWheel(box, -120);
                Assert.False(box.DroppedDown);
                Assert.Equal(selected, box.SelectedIndex);
                Assert.True(f.ScrollY > mid, $"{name}: wheel down over a closed combo should scroll the panel ({mid} -> {f.ScrollY})");

                SendWheel(box, 120);
                Assert.False(box.DroppedDown);
                Assert.Equal(selected, box.SelectedIndex);
                Assert.True(f.ScrollY < f.ScrollMaximum, $"{name}: wheel up should move the panel back (Y={f.ScrollY})");
                Assert.Equal(mid, f.ScrollY);
            }
        }, screenHeight: 700);

    /// <summary>An open drop-down list must keep the wheel: the panel offset must not change.</summary>
    [Fact]
    public void Wheel_over_an_open_combo_does_not_scroll_the_panel()
        => WithPanel(1.25f, f =>
        {
            Assert.True(f.Scrolling);
            f.ScrollContentTo(Math.Max(1, f.ScrollMaximum / 2));
            int before = f.ScrollY;
            var box = f.RegionBox;
            Assert.True(box.Items.Count >= 2);
            box.DroppedDown = true;
            for (int i = 0; i < 3; i++) Application.DoEvents();
            Assert.True(box.DroppedDown);
            SendWheel(box, -120);
            Assert.True(box.DroppedDown, "the list should stay open");
            Assert.Equal(before, f.ScrollY);
            box.DroppedDown = false;
        }, screenHeight: 700);

    private const int WM_MOUSEWHEEL = 0x020A;

    private static void SendWheel(Control c, int delta)
    {
        var p = c.PointToScreen(new Point(Math.Max(1, c.Width / 2), Math.Max(1, c.Height / 2)));
        IntPtr wParam = (IntPtr)(delta << 16);
        IntPtr lParam = (IntPtr)((p.Y << 16) | (p.X & 0xFFFF));
        Native.SendMessage(c.Handle, WM_MOUSEWHEEL, wParam, lParam);
        Application.DoEvents();
    }

    private static int FormY(PortalForm f, Control c) => f.PointToClient(c.PointToScreen(Point.Empty)).Y;

    private static bool HeaderInView(PortalForm f, Control header)
    {
        var p = f.PointToClient(header.PointToScreen(Point.Empty));
        return p.Y >= 0 && p.Y + Math.Min(header.Height, 8) <= f.ClientSize.Height;
    }

    private static void AssertFocusStayedOnSection(PortalForm f, Control header, string when)
    {
        if (f.ActiveControl is null) return;
        bool onHeader = ReferenceEquals(f.ActiveControl, header);
        bool inSection = f.SettingsSection.Contains(f.ActiveControl) || ReferenceEquals(f.ActiveControl, f.SettingsSection);
        Assert.True(onHeader || inSection,
            $"focus jumped {when} to {f.ActiveControl.GetType().Name} '{f.ActiveControl.Text}'");
    }
}
