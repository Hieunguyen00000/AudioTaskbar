namespace AudioTaskbar;

/// <summary>
/// Attempts to make the real Win11 taskbar background clear so our visualizer
/// can sit behind the icons. On 22H2+ the XAML fill ignores
/// SetWindowCompositionAttribute; we still apply it (harmless, reversible)
/// and report whether fusion is actually visible via a pixel probe.
/// </summary>
public sealed class TaskbarTransparency : IDisposable
{
    /// <summary>What a taskbar window looked like before our first write to it.</summary>
    internal readonly record struct OriginalComposition(Native.ACCENT_POLICY? Accent, int? Backdrop);

    private readonly ITaskbarCompositionApi _api;
    // Captured once per hwnd, before the first change, and kept across Reapply so a second Apply never
    // mistakes our own transparent state for the original.
    private readonly Dictionary<IntPtr, OriginalComposition> _originals = new();
    public bool Desired { get; private set; }
    public bool Effective { get; set; }
    public string Status { get; private set; } = "idle";

    public TaskbarTransparency() : this(NativeCompositionApi.Instance) { }

    internal TaskbarTransparency(ITaskbarCompositionApi api) => _api = api;

    /// <summary>Taskbar windows whose original composition is held for a later restore.</summary>
    internal IReadOnlyCollection<IntPtr> Modified => _originals.Keys;

    public void Apply(IEnumerable<TaskbarInfo> taskbars, bool desired)
    {
        Desired = desired;
        if (!desired)
        {
            Restore();
            Status = "disabled";
            Effective = false;
            return;
        }

        int applied = 0;
        foreach (var tb in taskbars)
        {
            try
            {
                if (!_originals.ContainsKey(tb.Hwnd))
                {
                    Native.ACCENT_POLICY? accent = _api.TryReadAccent(tb.Hwnd, out var a) ? a : null;
                    int? backdrop = _api.TryReadBackdrop(tb.Hwnd, out var b) ? b : null;
                    _originals[tb.Hwnd] = new OriginalComposition(accent, backdrop);
                }
                if (_api.WriteAccent(tb.Hwnd, new Native.ACCENT_POLICY { AccentState = Native.ACCENT_ENABLE_TRANSPARENTGRADIENT, AccentFlags = 2 }))
                    applied++;
                _api.WriteBackdrop(tb.Hwnd, 1 /* DWMSBT_NONE */);
            }
            catch { /* never break the app or explorer */ }
        }
        Status = applied > 0 ? "accent-applied (may be ignored on XAML taskbar)" : "accent-failed";
    }

    public void Reapply(IEnumerable<TaskbarInfo> taskbars)
    {
        if (!Desired) return;
        Apply(taskbars, true);
    }

    /// <summary>
    /// After the overlay has painted a unique probe color at a known empty
    /// point (behind the taskbar), sample that screen pixel. If it matches,
    /// the taskbar background is actually transparent and fusion works.
    /// </summary>
    public bool ProbeEffective(Point screenPoint, Color expected, int tolerance = 30)
    {
        try
        {
            using var bmp = new Bitmap(1, 1);
            using var g = Graphics.FromImage(bmp);
            g.CopyFromScreen(screenPoint, Point.Empty, new Size(1, 1));
            var c = bmp.GetPixel(0, 0);
            bool ok = Math.Abs(c.R - expected.R) <= tolerance &&
                      Math.Abs(c.G - expected.G) <= tolerance &&
                      Math.Abs(c.B - expected.B) <= tolerance;
            Effective = ok;
            Status = ok
                ? "fused: taskbar background is transparent"
                : "not fused: XAML taskbar fill is still opaque (build 26300 ignores accent API)";
            return ok;
        }
        catch
        {
            Effective = false;
            return false;
        }
    }

    /// <summary>
    /// Write back exactly what was captured before the first change (accent policy and DWM backdrop type);
    /// fall back to Windows' defaults (accent disabled, backdrop auto) only when the original could not be read.
    /// Idempotent: a second call has nothing left to restore.
    /// </summary>
    public void Restore()
    {
        foreach (var (hwnd, original) in _originals.ToList())
        {
            try
            {
                _api.WriteAccent(hwnd, original.Accent ?? new Native.ACCENT_POLICY { AccentState = Native.ACCENT_DISABLED });
                _api.NotifyCompositionChanged(hwnd);
                _api.WriteBackdrop(hwnd, original.Backdrop ?? 0 /* DWMSBT_AUTO */);
            }
            catch { }
        }
        _originals.Clear();
        Effective = false;
    }

    public void Dispose() => Restore();
}

/// <summary>SetWindowCompositionAttribute / DWM backdrop access, faked in tests.</summary>
internal interface ITaskbarCompositionApi
{
    bool TryReadAccent(IntPtr hwnd, out Native.ACCENT_POLICY accent);
    bool WriteAccent(IntPtr hwnd, Native.ACCENT_POLICY accent);
    bool TryReadBackdrop(IntPtr hwnd, out int backdropType);
    void WriteBackdrop(IntPtr hwnd, int backdropType);
    void NotifyCompositionChanged(IntPtr hwnd);
}

internal sealed class NativeCompositionApi : ITaskbarCompositionApi
{
    public static readonly NativeCompositionApi Instance = new();

    public bool TryReadAccent(IntPtr hwnd, out Native.ACCENT_POLICY accent) => Native.TryReadAccent(hwnd, out accent);
    public bool WriteAccent(IntPtr hwnd, Native.ACCENT_POLICY accent) => Native.WriteAccent(hwnd, accent);

    public bool TryReadBackdrop(IntPtr hwnd, out int backdropType)
    {
        backdropType = 0;
        try { return Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, out backdropType, sizeof(int)) == 0; }
        catch { return false; }
    }

    public void WriteBackdrop(IntPtr hwnd, int backdropType)
    {
        int v = backdropType;
        Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref v, sizeof(int));
    }

    public void NotifyCompositionChanged(IntPtr hwnd)
        => Native.SendMessage(hwnd, Native.WM_DWMCOMPOSITIONCHANGED, IntPtr.Zero, IntPtr.Zero);
}
