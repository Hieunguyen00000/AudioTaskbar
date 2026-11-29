using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AudioTaskbar;

/// <summary>
/// AudioTaskbar.exe --dump-portal out.png out.json [--expand none|sound|both] [--manual 1] [--volumes 1]
/// Debug aid (v5.4.3): creates the REAL control panel on the real screen, exactly as the tray does (CenterScreen, FitToScreen with the
/// real work area, no scale override), at its real DeviceDpi and fonts. The window is fully transparent (Opacity 0) and is drawn with
/// Control.DrawToBitmap on the form only, so no screen capture is ever taken: no desktop, taskbar or other windows.
/// Writes the window bitmap, the whole content bitmap and a JSON with the DPI of every monitor, the DPI events the form received and
/// the geometry of every control (bounds, fonts, preferred and measured text sizes).
/// </summary>
internal static class PortalDump
{
    private sealed class DumpHost : IPortalHost
    {
        public DumpHost(AppConfig cfg) { Config = cfg; }
        public AppConfig Config { get; }
        public bool EffectOn => true;
        public bool Fused => true;
        public string StatusText => S.StatusOn;
        public string HotkeyDisplay => "F8";
        public bool HotkeyOk => true;
        public UpdateCheckResult? LastUpdateResult => null;
        public bool UpdateBusy => false;
        public double UpdateProgress => 0;
        public string UpdateStage => "";
        public PortalInfo WeatherInfo
        {
            get
            {
                var w = new WeatherSnapshot { Ok = true, LocationName = "Ho Chi Minh City", TemperatureC = 29, WeatherCode = 3, IsDay = true, CloudCover = 60 };
                return PortalInfo.Build(w, Config, RegionCatalog.Resolve(Config, w));
            }
        }
        public bool HasUnsavedChanges => false;
        public event Action? StateChanged { add { } remove { } }
        public void Mutate(Action<AppConfig> change, bool refreshWeather = false, bool hotkey = false, bool fusion = false) { change(Config); Config.Normalize(); }
        public void SetEffect(bool on) { }
        public Task CheckAndUpdateAsync() => Task.CompletedTask;
        public void SaveConfig() { }
        public void DiscardChanges() { }
        public void ExitFromPortal() { }
    }

    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmon, int type, out uint x, out uint y);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] private static extern int GetAwarenessFromDpiAwarenessContext(IntPtr c);

    public static void Run(string[] args)
    {
        string Get(string k, string d) { int i = Array.IndexOf(args, k); return i >= 0 && i + 1 < args.Length ? args[i + 1] : d; }
        var png = Get("--dump-portal", "portal.png");
        var json = args.Length > 2 && !args[2].StartsWith("--") ? args[2] : Path.ChangeExtension(png, ".json");
        var log = new List<string>();
        var cfg = new AppConfig { Season = "cycle", WeatherPreview = "random", RegionMode = "hcmc" };
        if (Get("--volumes", "1") == "1") { cfg.SoundMasterVolume = 60; cfg.SoundVolumes["rain"] = 40; cfg.SoundVolumes["birds"] = 70; cfg.SoundVolumes["waves"] = 30; }
        if (Get("--manual", "0") == "1") SoundMix.SetManual(cfg, "rain", 40);
        cfg.Normalize();
        var host = new DumpHost(cfg);

        var screens = Screen.AllScreens.Select(s =>
        {
            uint dx = 0, dy = 0;
            try { var hm = MonitorFromPoint(s.Bounds.Location); GetDpiForMonitor(hm, 0, out dx, out dy); } catch { }
            return new { s.DeviceName, s.Primary, Bounds = R(s.Bounds), WorkingArea = R(s.WorkingArea), EffectiveDpi = dx };
        }).ToList();

        var f = new PortalForm(host) { ShowInTaskbar = false, Opacity = 0 };   // StartPosition stays CenterScreen: the same as the tray's window
        string expand = Get("--expand", "sound");
        f.SettingsExpanded = expand is "settings" or "both";
        f.SoundExpanded = expand is "sound" or "both";
        log.Add($"ctor: DeviceDpi={f.DeviceDpi} Font={f.Font.SizeInPoints:0.##}pt/{f.Font.Size:0.##}{f.Font.Unit} UiScale={f.UiScale}");
        f.DpiChanged += (_, e) => log.Add($"DpiChanged {e.DeviceDpiOld} -> {e.DeviceDpiNew} suggested={e.SuggestedRectangle}");
        f.HandleCreated += (_, _) => log.Add($"HandleCreated: DeviceDpi={f.DeviceDpi} GetDpiForWindow={GetDpiForWindow(f.Handle)} UiScale={f.UiScale}");
        f.SyncFromHost();
        f.Show();
        log.Add($"Shown: DeviceDpi={f.DeviceDpi} UiScale={f.UiScale} bounds={f.Bounds} screen={Screen.FromControl(f).DeviceName}");
        f.FitToScreen();
        for (int i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(40); }
        log.Add($"After FitToScreen: DeviceDpi={f.DeviceDpi} UiScale={f.UiScale} bounds={f.Bounds} client={f.ClientSize} scrolling={f.Scrolling} contentWidthNeeded={f.ContentWidthNeeded} card={f.CardWidthPx} labelCol={f.LabelColumnPx} vscrollVisible={f.DarkScrollBarVisible} vscrollbarW={f.ScrollBarWidth} scrollY={f.ScrollY} scrollMax={f.ScrollMaximum}");

        WriteDump(f, host, png, json, "", log, screens);

        // --simulate-dpi 96,144,120: send the window the very message Windows sends when it is dragged to a monitor with another
        // scale (WM_DPICHANGED), so WinForms' own rescale runs on top of ours exactly as on a multi-monitor desktop.
        foreach (var part in Get("--simulate-dpi", "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, out int dpi)) continue;
            int oldDpi = f.DeviceDpi;
            var r = f.Bounds;
            float k = dpi / (float)oldDpi;
            var sug = new Rectangle(r.X, r.Y, (int)(r.Width * k), (int)(r.Height * k));
            var mem = Marshal.AllocHGlobal(16);
            Marshal.WriteInt32(mem, 0, sug.Left); Marshal.WriteInt32(mem, 4, sug.Top); Marshal.WriteInt32(mem, 8, sug.Right); Marshal.WriteInt32(mem, 12, sug.Bottom);
            log.Add($"--- sending WM_DPICHANGED {oldDpi} -> {dpi}, suggested {sug}");
            SendMessage(f.Handle, 0x02E0, (IntPtr)((dpi << 16) | dpi), mem);
            Marshal.FreeHGlobal(mem);
            for (int i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(40); }
            WriteDump(f, host, png, json, "-dpi" + dpi, log, screens);
        }
        f.ForceClose();
    }

    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

    private static void WriteDump(PortalForm f, DumpHost host, string png, string json, string tag, List<string> log, object screens)
    {
        string stem = Path.ChangeExtension(png, null) + tag;
        log.Add($"[{tag}] DeviceDpi={f.DeviceDpi} UiScale={f.UiScale} bounds={f.Bounds} client={f.ClientSize} scrolling={f.Scrolling} contentWidthNeeded={f.ContentWidthNeeded} card={f.CardWidthPx} labelCol={f.LabelColumnPx} vscrollVisible={f.DarkScrollBarVisible} scrollY={f.ScrollY} scrollMax={f.ScrollMaximum}");
        Save(f, stem + ".png");
        var sound = f.AllControls().FirstOrDefault(c => c.GetType().Name == "Expander" && c.Controls.Count > 0 && c.Controls[0].Text == PortalForm.SoundTitle);
        if (f.Scrolling && sound is not null)
        {
            f.ScrollContentTo(0);
            Application.DoEvents();
            var top = f.PointToClient(sound.Parent!.PointToScreen(sound.Location));
            f.ScrollContentTo(Math.Max(0, f.ScrollY + top.Y - 4));
            for (int i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(30); }
            Save(f, stem + "-scrolled-to-sound.png");
            f.ScrollContentTo(0);
            Application.DoEvents();
        }
        var root = f.Content;
        using (var inner = new Bitmap(root.Width, root.Height))
        {
            root.DrawToBitmap(inner, new Rectangle(0, 0, root.Width, root.Height));
            inner.Save(stem + "-content.png", ImageFormat.Png);
        }
        var controls = f.AllControls().Where(c => !f.IsInCollapsedSection(c)).Select(c => Describe(f, c)).ToList();
        var doc = new
        {
            Version = AutoUpdater.AppVersion(),
            Process = new { DpiAwarenessContext = GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext()), SystemDpi = GetDpiForSystem(), Environment.OSVersion },
            Screens = screens,
            Form = new { f.DeviceDpi, WindowDpi = GetDpiForWindow(f.Handle), f.UiScale, Bounds = R(f.Bounds), Client = new { f.ClientSize.Width, f.ClientSize.Height }, f.Scrolling, f.ContentWidthNeeded, Card = f.CardWidthPx, LabelColumn = f.LabelColumnPx, FontPx = f.Font.Size, FontUnit = f.Font.Unit.ToString(), FontName = f.Font.Name, f.AutoScroll, f.DarkScrollBarVisible, f.ScrollY, f.ScrollMaximum, ScrollBar = f.DarkScrollBarVisible ? R(f.ScrollBarBounds) : null, WorkingArea = R(Screen.FromControl(f).WorkingArea) },
            Log = log.ToList(),
            Controls = controls
        };
        File.WriteAllText(Path.ChangeExtension(json, null) + tag + ".json", JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }));
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point p, int flags);
    private static IntPtr MonitorFromPoint(Point p) => MonitorFromPoint(p, 2);

    private static void Save(PortalForm f, string path)
    {
        using var win = new Bitmap(f.Width, f.Height);
        f.DrawToBitmap(win, new Rectangle(0, 0, f.Width, f.Height));
        win.Save(path, ImageFormat.Png);
    }

    private static object R(Rectangle r) => new { r.X, r.Y, r.Width, r.Height };

    private static object Describe(PortalForm f, Control c)
    {
        var huge = new Size(int.MaxValue, int.MaxValue);
        Rectangle? inForm = null;
        try { if (c.Parent is not null) inForm = f.RectangleToClient(c.Parent.RectangleToScreen(c.Bounds)); } catch { }
        object? text = null;
        if (c.Text.Length > 0)
        {
            var raw = TextRenderer.MeasureText(c.Text, c.Font, huge, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            var def = TextRenderer.MeasureText(c.Text, c.Font, huge, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            text = new { Raw = new { raw.Width, raw.Height }, WithPadding = new { def.Width, def.Height }, c.Font.Height };
        }
        Size pref = Size.Empty;
        try { pref = c.GetPreferredSize(Size.Empty); } catch { }
        return new
        {
            Type = c.GetType().Name, c.Text, c.Visible, c.Enabled, c.AutoSize,
            Bounds = R(c.Bounds), InForm = inForm is { } r ? R(r) : null,
            Client = new { c.ClientSize.Width, c.ClientSize.Height },
            Padding = c.Padding.ToString(), Margin = c.Margin.ToString(), Min = c.MinimumSize.ToString(), Max = c.MaximumSize.ToString(),
            FontPx = c.Font.Size, FontUnit = c.Font.Unit.ToString(), FontName = c.Font.Name, FontHeight = c.Font.Height,
            Preferred = new { pref.Width, pref.Height }, Measured = text
        };
    }
}
