namespace AudioTaskbar;

/// <summary>
/// The TaskbarTap side of the "put the taskbar back exactly as it was" contract.
/// Named-event IPC with the TAP inside Explorer, behind an interface so the ordering and
/// idempotence rules below are unit-testable without Explorer.
/// </summary>
internal interface ITapChannel
{
    /// <summary>A TAP worker is alive inside the current Explorer (Local\AudioTaskbar.Tap.Alive3 exists).</summary>
    bool ServiceAlive { get; }
    /// <summary>Ask the TAP to clear its Fill / Visibility overrides; true when it acknowledged in time.</summary>
    bool SignalRestore(TimeSpan ackTimeout);
    /// <summary>Ask the TAP to (re)apply the transparent fill.</summary>
    void SignalApply();
}

internal enum TapRestoreOutcome { NotNeeded, Restored, NoAck, NoService }

/// <summary>
/// Single source of truth for "has this process asked the TAP to patch the taskbar since the last
/// confirmed restore". Every Apply marks the bar as possibly patched before the signal goes out, a restore
/// is only skipped when nothing could have been patched, and a restore that the TAP did not acknowledge
/// leaves the flag set so the next exit / effect-off / crash path tries again. Apply and Restore are
/// serialized, so a quick effect off → on cannot reach the TAP in the wrong order.
/// </summary>
internal sealed class TapRestoreGate
{
    public static readonly TapRestoreGate Shared = new();

    private readonly object _lock = new();
    private bool _mayBePatched;

    public bool MayBePatched { get { lock (_lock) return _mayBePatched; } }

    /// <summary>An injection or Apply is about to go out: the bar may be patched from now on.</summary>
    public void NoteApplyRequested() { lock (_lock) _mayBePatched = true; }

    /// <summary>
    /// A TAP from an earlier run (crash, kill, logoff mid-session) may still hold patches this process never
    /// saw. Treat the bar as possibly patched so the next restore actually reaches the TAP.
    /// </summary>
    public void NoteUnknownState() { lock (_lock) _mayBePatched = true; }

    public void Apply(ITapChannel channel)
    {
        lock (_lock)
        {
            _mayBePatched = true;
            channel.SignalApply();
        }
    }

    public TapRestoreOutcome Restore(ITapChannel channel, TimeSpan ackTimeout)
    {
        lock (_lock)
        {
            if (!_mayBePatched) return TapRestoreOutcome.NotNeeded;
            // No TAP worker in this Explorer: nothing can be patched by us right now. Keep the flag — an
            // injection that is still starting up patches as soon as it loads, so a later restore must still run.
            if (!channel.ServiceAlive) return TapRestoreOutcome.NoService;
            bool acked;
            try { acked = channel.SignalRestore(ackTimeout); }
            catch { acked = false; }
            if (acked) _mayBePatched = false;
            return acked ? TapRestoreOutcome.Restored : TapRestoreOutcome.NoAck;
        }
    }
}

/// <summary>Real channel: the named events TaskbarTap.dll waits on.</summary>
internal sealed class NamedEventTapChannel : ITapChannel
{
    public static readonly NamedEventTapChannel Instance = new();

    internal const string RestoreName = "Local\\AudioTaskbar.Tap.Restore";
    internal const string ApplyName = "Local\\AudioTaskbar.Tap.Apply";
    internal const string RestoredName = "Local\\AudioTaskbar.Tap.Restored";
    internal const string AliveName = "Local\\AudioTaskbar.Tap.Alive3";
    /// <summary>Created by a TaskbarTap.dll with exact restore, which writes the captured stock values back on restore.</summary>
    internal const string ExactRestoreName = "Local\\AudioTaskbar.Tap.ExactRestore";
    /// <summary>Owned by the running app for its whole life; the TAP restores the bar by itself when it is not.</summary>
    internal const string HostLeaseName = "Local\\AudioTaskbar.Tap.HostLease";

    /// <summary>The TaskbarTap copy in the current Explorer has the exact-restore fix.</summary>
    public static bool ExactRestoreLoaded()
    {
        if (EventWaitHandle.TryOpenExisting(ExactRestoreName, out var ev)) { ev.Dispose(); return true; }
        return false;
    }

    public bool ServiceAlive
    {
        get
        {
            if (EventWaitHandle.TryOpenExisting(AliveName, out var ev)) { ev.Dispose(); return true; }
            return false;
        }
    }

    public bool SignalRestore(TimeSpan ackTimeout)
    {
        // Restored must exist before Restore is set: the TAP only OpenEvent()s it.
        using var restored = new EventWaitHandle(false, EventResetMode.ManualReset, RestoredName);
        using var restore = new EventWaitHandle(false, EventResetMode.ManualReset, RestoreName);
        restored.Reset();
        restore.Set();
        return restored.WaitOne(ackTimeout);
    }

    public void SignalApply()
    {
        using var apply = new EventWaitHandle(false, EventResetMode.ManualReset, ApplyName);
        apply.Set();
    }
}

/// <summary>When the app must hand the taskbar back to Windows (pure decisions, unit-tested).</summary>
internal static class TaskbarRestorePolicy
{
    public static readonly TimeSpan AckTimeout = TimeSpan.FromSeconds(1.5);
    /// <summary>Crash / session-end paths: Windows may terminate us soon, so wait less.</summary>
    public static readonly TimeSpan EmergencyAckTimeout = TimeSpan.FromSeconds(1);
    /// <summary>Exit waits this long for a background TAP attach before restoring (it patches when it lands).</summary>
    public static readonly TimeSpan AttachSettleTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Effect off: restore whenever the bar may carry our patch — not only while the host thinks it is
    /// attached (an Apply that was acknowledged late, or an attach that landed after the effect went off,
    /// still left the fill transparent).
    /// </summary>
    public static bool RestoreOnEffectOff(bool tapAttached, bool fused, bool tapMayBePatched)
        => tapAttached || fused || tapMayBePatched;

    /// <summary>
    /// A background attach finished. Restore when it succeeded but the effect was switched off meanwhile,
    /// or when it failed after an Apply/injection had already gone out (the TAP may patch late).
    /// </summary>
    public static bool RestoreAfterAttach(bool ok, bool paused, bool tapMayBePatched)
        => ok ? paused : tapMayBePatched;

    /// <summary>
    /// Startup: a TAP service alive in this Explorer may still hold a patch from a run that crashed or was
    /// killed. Reset to the stock bar before this run changes anything, so the baseline is Windows' own look.
    /// </summary>
    public static bool RestoreAtStartup(bool tapServiceAlive) => tapServiceAlive;

    /// <summary>
    /// An older TaskbarTap (without exact restore) is still loaded in this Explorer (it stays until Explorer restarts, and the
    /// app reuses it). That copy clears the stock taskbar fill on restore instead of putting it back, so the bar
    /// stays see-through after quitting until Explorer restarts once. Tell the user once per start.
    /// </summary>
    public static bool NeedsExplorerRestartForExactRestore(bool tapLoaded, bool exactRestoreLoaded)
        => tapLoaded && !exactRestoreLoaded;

    public const int WM_QUERYENDSESSION = 0x0011;
    public const int WM_ENDSESSION = 0x0016;

    /// <summary>WM_ENDSESSION with wParam=TRUE: the session (or Restart Manager) is really ending this process.</summary>
    public static bool IsSessionEnding(int msg, IntPtr wParam) => msg == WM_ENDSESSION && wParam != IntPtr.Zero;
}

/// <summary>
/// The hand-back sequence shared by session end and the installer update path (and mirrored by ExitApp):
/// our own windows go first so nothing of ours is left on screen, then the TAP fill, then the composition
/// attributes. A failing step never stops the later ones.
/// </summary>
internal static class TaskbarHandback
{
    public static TapRestoreOutcome Run(Action hideOwnWindows, Func<TapRestoreOutcome> restoreTap, Action restoreComposition, Action<string> log)
    {
        try { hideOwnWindows(); } catch (Exception ex) { log("Handback: hiding windows failed: " + ex.Message); }
        var outcome = TapRestoreOutcome.NoAck;
        try { outcome = restoreTap(); } catch (Exception ex) { log("Handback: TAP restore failed: " + ex.Message); }
        try { restoreComposition(); } catch (Exception ex) { log("Handback: composition restore failed: " + ex.Message); }
        return outcome;
    }
}

/// <summary>
/// The app's half of the host lease: a named mutex the app owns from start to exit. TaskbarTap.dll (exact-restore builds)
/// checks it every half second while the bar is patched and restores the stock taskbar by itself when the
/// app is gone without a restore (End task, a crash no handler saw, an uninstaller that had to kill it).
/// Owned by the thread that called <see cref="Acquire"/>; a process that dies leaves it abandoned, which the
/// TAP treats the same as released.
/// </summary>
internal sealed class TapHostLease : IDisposable
{
    private readonly Mutex _mutex;
    private bool _owned;

    private TapHostLease(Mutex mutex, bool owned)
    {
        _mutex = mutex;
        _owned = owned;
    }

    public bool Owned => _owned;

    /// <summary>
    /// Take the lease. The TAP only holds it for an instant while probing, so a short wait always wins;
    /// an abandoned lease (the previous run died) is taken over.
    /// </summary>
    public static TapHostLease? Acquire(string name, TimeSpan wait, Action<string>? log = null)
    {
        try
        {
            var m = new Mutex(false, name);
            bool owned;
            try { owned = m.WaitOne(wait); }
            catch (AbandonedMutexException)
            {
                owned = true;
                log?.Invoke("Host lease: the previous run ended without releasing it (taken over).");
            }
            if (!owned) log?.Invoke("Host lease: could not take " + name + " — the TAP will not restore on its own if this run is killed.");
            return new TapHostLease(m, owned);
        }
        catch (Exception ex)
        {
            log?.Invoke("Host lease: " + ex.Message);
            return null;
        }
    }

    public static TapHostLease? Acquire(Action<string>? log = null)
        => Acquire(NamedEventTapChannel.HostLeaseName, TimeSpan.FromSeconds(2), log);

    public void Dispose()
    {
        if (_owned)
        {
            try { _mutex.ReleaseMutex(); } catch { }
            _owned = false;
        }
        _mutex.Dispose();
    }
}
