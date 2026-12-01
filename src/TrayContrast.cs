using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace AudioTaskbar;

/// <summary>What the overlay draws behind the system tray (clock, volume, network, notification icons).</summary>
internal enum TrayAid { None, LightPlate, DarkPlate }

/// <summary>
/// v5.5.0: keep the system tray readable over the scene. With the stock taskbar fill hidden, Windows' light-mode
/// tray (black glyphs and clock) sat directly on the scene and sank into it.
/// <list type="bullet">
/// <item><c>auto</c> (default): in light mode the tray text and system glyphs are always white, with no plate.
/// TaskbarTap gives the tray root <c>RequestedTheme=Dark</c> and puts a white <c>Foreground</c> on every tray
/// TextBlock / FontIcon that still renders dark (clock, date, chevron, network, volume, battery). Every value is
/// captured first and written back on effect off, quit or kill. An older TaskbarTap left in Explorer cannot do this;
/// the app then asks for one Explorer restart instead of drawing anything.</item>
/// <item><c>plate</c> (opt-in): never touch the tray; keep Windows' colours and draw a plate in the opposite tone
/// (light behind black light-mode glyphs, dark behind white dark-mode glyphs).</item>
/// <item><c>off</c>: earlier behaviour.</item>
/// </list>
/// </summary>
internal static class TrayContrast
{
    public const string Auto = "auto", Plate = "plate", Off = "off";
    public static readonly string[] Ids = { Auto, Plate, Off };

    /// <summary>WCAG AA for text; the plate guarantees at least this against the tray glyph colour.</summary>
    public const double MinContrast = 4.5;

    public static string Normalize(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        Plate or "scrim" or "backing" => Plate,
        Off or "none" or "system" => Off,
        _ => Auto,
    };

    /// <summary>Ask TaskbarTap for a dark-themed (white) tray.</summary>
    public static bool WantsWhiteTray(string mode, bool systemLight) => Normalize(mode) == Auto && systemLight;

    /// <summary>
    /// Plate behind the tray for this frame. Only while the scene is really under the taskbar (in icon-safe mode the
    /// stock bar shows under the icons and Windows' own contrast applies), and only for the opt-in <c>plate</c>.
    /// Auto never draws one: its answer is white text, and a light plate would hide white text again.
    /// </summary>
    public static TrayAid Decide(string mode, bool systemLight, bool behindTaskbar)
    {
        if (!behindTaskbar || Normalize(mode) != Plate) return TrayAid.None;
        return systemLight ? TrayAid.LightPlate : TrayAid.DarkPlate;
    }

    /// <summary>
    /// White tray text is wanted, but the TaskbarTap Explorer holds is an older copy without it (it stays until
    /// Explorer restarts, and the app reuses it): ask for one Explorer restart.
    /// </summary>
    public static bool NeedsExplorerRestartForWhiteTray(bool wantsWhite, bool tapLoaded, bool whiteTextLoaded)
        => wantsWhite && tapLoaded && !whiteTextLoaded;

    /// <summary>The colour Windows draws tray glyphs and the clock in for this plate's theme.</summary>
    public static Color GlyphColor(TrayAid aid) => aid == TrayAid.LightPlate ? Color.Black : Color.White;

    /// <summary>Plate fill. Alpha chosen so the glyph keeps <see cref="MinContrast"/> even over a pure black/white scene.</summary>
    public static Color PlateColor(TrayAid aid) => aid switch
    {
        TrayAid.LightPlate => Color.FromArgb(214, 243, 245, 248),
        TrayAid.DarkPlate => Color.FromArgb(200, 18, 20, 26),
        _ => Color.Transparent,
    };

    /// <summary>Plate in client coordinates: the tray span plus a small margin, inset a little from the bar edges.</summary>
    public static Rectangle PlateRect(Rectangle trayScreen, Rectangle barScreen, float scale)
    {
        if (trayScreen.IsEmpty || barScreen.IsEmpty) return Rectangle.Empty;
        var tray = Rectangle.Intersect(trayScreen, barScreen);
        if (tray.IsEmpty) return Rectangle.Empty;
        bool vertical = TaskbarGeometry.IsVertical(barScreen);
        int margin = Math.Max(2, (int)Math.Round(4 * scale));
        int inset = Math.Max(1, (int)Math.Round(4 * scale));
        var r = new Rectangle(tray.X - barScreen.X, tray.Y - barScreen.Y, tray.Width, tray.Height);
        r = vertical
            ? Rectangle.FromLTRB(r.Left + inset, r.Top - margin, r.Right - inset, r.Bottom + margin)
            : Rectangle.FromLTRB(r.Left - margin, r.Top + inset, r.Right + margin, r.Bottom - inset);
        return Rectangle.Intersect(r, new Rectangle(0, 0, barScreen.Width, barScreen.Height));
    }

    public static void DrawPlate(Graphics g, Rectangle plate, TrayAid aid, float scale)
    {
        if (aid == TrayAid.None || plate.Width < 2 || plate.Height < 2) return;
        float radius = Math.Min(Math.Min(plate.Width, plate.Height) / 2f, 8f * scale);
        using var path = RoundedRect(plate, radius);
        using var fill = new SolidBrush(PlateColor(aid));
        var prev = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillPath(fill, path);
        g.SmoothingMode = prev;
    }

    private static GraphicsPath RoundedRect(Rectangle r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Max(1f, radius * 2);
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>Source-over blend of <paramref name="top"/> (with alpha) onto an opaque <paramref name="under"/>.</summary>
    public static Color Over(Color top, Color under)
    {
        double a = top.A / 255.0;
        int Mix(int t, int u) => (int)Math.Round(t * a + u * (1 - a));
        return Color.FromArgb(255, Mix(top.R, under.R), Mix(top.G, under.G), Mix(top.B, under.B));
    }

    /// <summary>WCAG 2 contrast ratio (1–21).</summary>
    public static double ContrastRatio(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    public static double Luminance(Color c)
    {
        static double Lin(int v)
        {
            double s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    /// <summary>Windows draws the taskbar (and its tray) in light colours when SystemUsesLightTheme = 1.</summary>
    public static bool SystemUsesLightTheme()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }
}

/// <summary>
/// The app's side of the light-mode tray request: <c>Local\AudioTaskbar.Tap.TrayDark</c> is set while the app wants a
/// white tray; TaskbarTap reads it on every Apply and reports back through <c>Local\AudioTaskbar.Tap.TrayThemed</c>.
/// The event lives only as long as the app, so a TAP left behind never keeps the tray dark on its own.
/// </summary>
internal sealed class TrayThemeSignal : IDisposable
{
    internal const string TrayDarkName = "Local\\AudioTaskbar.Tap.TrayDark";
    internal const string TrayThemedName = "Local\\AudioTaskbar.Tap.TrayThemed";
    /// <summary>Created by a TaskbarTap that can put white text on the tray (v5.5.0 second pass).</summary>
    internal const string TrayWhiteName = "Local\\AudioTaskbar.Tap.TrayWhite2";

    private readonly EventWaitHandle? _want;
    private bool? _last;

    public TrayThemeSignal(string name = TrayDarkName)
    {
        try { _want = new EventWaitHandle(false, EventResetMode.ManualReset, name); _want.Reset(); }
        catch { _want = null; }
    }

    /// <summary>Publish the wish; true when it changed (the caller then asks the TAP to reapply).</summary>
    public bool Publish(bool wantWhite)
    {
        if (_last == wantWhite) return false;
        _last = wantWhite;
        try { if (wantWhite) _want?.Set(); else _want?.Reset(); } catch { }
        return true;
    }

    /// <summary>The TAP in Explorer has the dark theme on at least one tray element right now.</summary>
    public static bool TrayThemedByTap(string name = TrayThemedName)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name, out var ev)) return false;
            using (ev) return ev.WaitOne(0);
        }
        catch { return false; }
    }

    /// <summary>The TaskbarTap in Explorer can make the tray text white.</summary>
    public static bool WhiteTextLoaded(string name = TrayWhiteName)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name, out var ev)) return false;
            ev.Dispose();
            return true;
        }
        catch { return false; }
    }

    public void Dispose()
    {
        try { _want?.Reset(); } catch { }
        _want?.Dispose();
    }
}
