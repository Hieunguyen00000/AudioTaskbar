namespace AudioTaskbar.Tests;

/// <summary>
/// Turning the effect off or leaving the app (tray Quit, update restart, logoff, crash) hands the taskbar
/// back exactly as Windows drew it. Explorer is replaced by fakes; the rules are the real ones.
/// </summary>
public class TaskbarRestoreTests
{
    private sealed class FakeChannel : ITapChannel
    {
        public readonly List<string> Calls = new();
        public bool Alive = true;
        public bool Ack = true;
        public int RestoreDelayMs;
        private int _inside;
        public int MaxConcurrent;
        public readonly ManualResetEventSlim RestoreEntered = new(false);

        public bool ServiceAlive => Alive;

        public bool SignalRestore(TimeSpan ackTimeout)
        {
            Enter();
            RestoreEntered.Set();
            try
            {
                if (RestoreDelayMs > 0) Thread.Sleep(RestoreDelayMs);
                lock (Calls) Calls.Add("restore");
                return Ack;
            }
            finally { Interlocked.Decrement(ref _inside); }
        }

        public void SignalApply()
        {
            Enter();
            try { lock (Calls) Calls.Add("apply"); }
            finally { Interlocked.Decrement(ref _inside); }
        }

        private void Enter()
        {
            int n = Interlocked.Increment(ref _inside);
            lock (Calls) MaxConcurrent = Math.Max(MaxConcurrent, n);
        }
    }

    private static readonly TimeSpan Ack = TimeSpan.FromMilliseconds(50);

    // ---------------- TAP restore gate ----------------

    [Fact]
    public void Nothing_applied_means_nothing_is_sent_to_explorer()
    {
        var ch = new FakeChannel();
        var gate = new TapRestoreGate();
        Assert.Equal(TapRestoreOutcome.NotNeeded, gate.Restore(ch, Ack));
        Assert.Empty(ch.Calls);
    }

    [Fact]
    public void Restore_after_apply_reaches_the_tap_once_and_repeating_it_is_a_no_op()
    {
        var ch = new FakeChannel();
        var gate = new TapRestoreGate();
        gate.Apply(ch);
        Assert.True(gate.MayBePatched);
        Assert.Equal(TapRestoreOutcome.Restored, gate.Restore(ch, Ack));
        Assert.False(gate.MayBePatched);
        Assert.Equal(TapRestoreOutcome.NotNeeded, gate.Restore(ch, Ack));
        Assert.Equal(TapRestoreOutcome.NotNeeded, gate.Restore(ch, Ack));
        Assert.Equal(new[] { "apply", "restore" }, ch.Calls);
    }

    [Fact]
    public void An_unacknowledged_restore_is_retried_by_the_next_path()
    {
        var ch = new FakeChannel { Ack = false };
        var gate = new TapRestoreGate();
        gate.NoteApplyRequested();
        Assert.Equal(TapRestoreOutcome.NoAck, gate.Restore(ch, Ack));
        Assert.True(gate.MayBePatched);
        ch.Ack = true;
        Assert.Equal(TapRestoreOutcome.Restored, gate.Restore(ch, Ack));
        Assert.Equal(new[] { "restore", "restore" }, ch.Calls);
    }

    [Fact]
    public void Without_a_tap_in_explorer_nothing_is_signalled_but_the_debt_is_kept()
    {
        // An injection that is still loading patches as soon as it is up, so the flag must survive.
        var ch = new FakeChannel { Alive = false };
        var gate = new TapRestoreGate();
        gate.NoteApplyRequested();
        Assert.Equal(TapRestoreOutcome.NoService, gate.Restore(ch, Ack));
        Assert.Empty(ch.Calls);
        Assert.True(gate.MayBePatched);
        ch.Alive = true;
        Assert.Equal(TapRestoreOutcome.Restored, gate.Restore(ch, Ack));
    }

    [Fact]
    public void A_patch_left_by_an_earlier_crashed_run_is_cleared_at_startup()
    {
        var ch = new FakeChannel();
        var gate = new TapRestoreGate();
        Assert.True(TaskbarRestorePolicy.RestoreAtStartup(tapServiceAlive: true));
        gate.NoteUnknownState();
        Assert.Equal(TapRestoreOutcome.Restored, gate.Restore(ch, Ack));
        Assert.Equal(new[] { "restore" }, ch.Calls);
        Assert.False(TaskbarRestorePolicy.RestoreAtStartup(tapServiceAlive: false));
    }

    [Fact]
    public async Task Apply_and_restore_never_overlap_so_a_quick_off_on_keeps_its_order()
    {
        var ch = new FakeChannel { RestoreDelayMs = 150 };
        var gate = new TapRestoreGate();
        gate.Apply(ch);
        var off = Task.Run(() => gate.Restore(ch, Ack));
        Assert.True(ch.RestoreEntered.Wait(5000)); // effect back on while the restore is still in flight
        var on = Task.Run(() => gate.Apply(ch));
        await Task.WhenAll(off, on);
        Assert.Equal(1, ch.MaxConcurrent);
        Assert.Equal(new[] { "apply", "restore", "apply" }, ch.Calls);
        Assert.True(gate.MayBePatched);         // the effect is on again: exit still owes a restore
    }

    // ---------------- TaskbarTapHost over the gate ----------------

    [Fact]
    public void Host_restore_reaches_the_tap_even_without_handles_from_an_attach()
    {
        // Before: RequestRestore did `_restore?.Set()` — after a failed or timed-out attach the handle was gone
        // and the restore silently went nowhere, leaving the fill transparent.
        var ch = new FakeChannel();
        var gate = new TapRestoreGate();
        var host = new TaskbarTapHost(ch, gate);
        gate.NoteApplyRequested();
        Assert.False(host.IsAttached);
        Assert.Equal(TapRestoreOutcome.Restored, host.RequestRestore(_ => { }, Ack));
        Assert.Equal(new[] { "restore" }, ch.Calls);
    }

    [Fact]
    public void Host_shutdown_restores_after_effect_on_and_is_idempotent()
    {
        var ch = new FakeChannel();
        var gate = new TapRestoreGate();
        var host = new TaskbarTapHost(ch, gate);
        var log = new List<string>();
        host.RequestApply(log.Add);
        Assert.True(host.MayBePatched);
        Assert.Equal(TapRestoreOutcome.Restored, host.Shutdown(log.Add, TimeSpan.Zero));
        Assert.Equal(TapRestoreOutcome.NotNeeded, host.Shutdown(log.Add, TimeSpan.Zero));
        Assert.Equal(new[] { "apply", "restore" }, ch.Calls);
        Assert.Contains(log, l => l.Contains("restored"));
    }

    [Fact]
    public void Host_shutdown_with_nothing_applied_leaves_explorer_alone()
    {
        var ch = new FakeChannel();
        var host = new TaskbarTapHost(ch, new TapRestoreGate());
        Assert.Equal(TapRestoreOutcome.NotNeeded, host.Shutdown(_ => { }, TimeSpan.Zero));
        Assert.Empty(ch.Calls);
    }

    // ---------------- when to restore ----------------

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, true)]   // late Apply ack / failed reuse: not attached, still patched
    [InlineData(true, true, true, true)]
    public void Effect_off_restores_whenever_a_patch_may_be_on_the_bar(bool attached, bool fused, bool mayBePatched, bool expected)
        => Assert.Equal(expected, TaskbarRestorePolicy.RestoreOnEffectOff(attached, fused, mayBePatched));

    [Theory]
    [InlineData(true, false, true, false)]   // attached with the effect on: keep the fusion
    [InlineData(true, true, true, true)]     // attach landed after the effect went off
    [InlineData(false, false, true, true)]   // attach failed after Apply went out
    [InlineData(false, false, false, false)] // failed before anything was sent
    [InlineData(false, true, false, false)]
    public void A_background_attach_never_leaves_the_bar_patched_behind_a_hidden_visualizer(bool ok, bool paused, bool mayBePatched, bool expected)
        => Assert.Equal(expected, TaskbarRestorePolicy.RestoreAfterAttach(ok, paused, mayBePatched));

    [Fact]
    public void Only_a_real_end_session_triggers_the_session_restore()
    {
        Assert.True(TaskbarRestorePolicy.IsSessionEnding(TaskbarRestorePolicy.WM_ENDSESSION, (IntPtr)1));
        Assert.False(TaskbarRestorePolicy.IsSessionEnding(TaskbarRestorePolicy.WM_ENDSESSION, IntPtr.Zero)); // logoff cancelled
        Assert.False(TaskbarRestorePolicy.IsSessionEnding(TaskbarRestorePolicy.WM_QUERYENDSESSION, (IntPtr)1));
    }

    [Fact]
    public void Shell_window_restores_on_logoff_and_never_blocks_it()
    {
        int ending = 0;
        var w = new ShellNotifyWindow(() => { }, () => { }, () => ending++);
        try
        {
            var q = Native.SendMessage(w.Handle, TaskbarRestorePolicy.WM_QUERYENDSESSION, IntPtr.Zero, IntPtr.Zero);
            Assert.Equal((IntPtr)1, q);
            Assert.Equal(0, ending);
            Native.SendMessage(w.Handle, TaskbarRestorePolicy.WM_ENDSESSION, IntPtr.Zero, IntPtr.Zero);
            Assert.Equal(0, ending);
            Native.SendMessage(w.Handle, TaskbarRestorePolicy.WM_ENDSESSION, (IntPtr)1, IntPtr.Zero);
            Assert.Equal(1, ending);
        }
        finally { w.DestroyHandle(); }
    }

    [Fact]
    public void Every_exit_path_is_wired_to_the_restore()
    {
        var root = TestPaths.RepoRoot();
        var tray = File.ReadAllText(Path.Combine(root, "src", "TrayApp.cs"));
        var program = File.ReadAllText(Path.Combine(root, "src", "Program.cs"));
        int exit = tray.IndexOf("private void ExitApp()", StringComparison.Ordinal);
        Assert.True(exit > 0);
        var exitBody = tray[exit..tray.IndexOf("ExitThread();", exit, StringComparison.Ordinal)];
        Assert.Contains("_tap.Shutdown(", exitBody);
        Assert.Contains("_transparency.Restore()", exitBody);
        Assert.True(exitBody.IndexOf("o.Close()", StringComparison.Ordinal) < exitBody.IndexOf("_tap.Shutdown(", StringComparison.Ordinal),
            "overlays must be gone before the stock fill comes back");
        Assert.Contains("TaskbarRestorePolicy.RestoreOnEffectOff(", tray);
        Assert.Contains("TaskbarRestorePolicy.RestoreAfterAttach(", tray);
        Assert.Contains("TaskbarRestorePolicy.RestoreAtStartup(", tray);
        Assert.Contains("OnSessionEnding", tray);
        Assert.Contains("RestoreTaskbarNow(\"update (installer)\"", tray);
        Assert.Contains("ProcessExit", program);
        Assert.Contains("e.IsTerminating", program);
    }

    // ---------------- composition attributes ----------------

    private sealed class FakeComposition : ITaskbarCompositionApi
    {
        public readonly List<string> Calls = new();
        public readonly Dictionary<IntPtr, Native.ACCENT_POLICY> Accent = new();
        public readonly Dictionary<IntPtr, int> Backdrop = new();
        public bool CanRead = true;
        public bool AccentWriteOk = true;

        public bool TryReadAccent(IntPtr hwnd, out Native.ACCENT_POLICY accent)
        {
            Calls.Add("readAccent");
            accent = Accent.GetValueOrDefault(hwnd);
            return CanRead;
        }
        public bool WriteAccent(IntPtr hwnd, Native.ACCENT_POLICY accent)
        {
            Calls.Add("writeAccent:" + accent.AccentState);
            if (AccentWriteOk) Accent[hwnd] = accent;
            return AccentWriteOk;
        }
        public bool TryReadBackdrop(IntPtr hwnd, out int backdropType)
        {
            Calls.Add("readBackdrop");
            backdropType = Backdrop.GetValueOrDefault(hwnd);
            return CanRead;
        }
        public void WriteBackdrop(IntPtr hwnd, int backdropType)
        {
            Calls.Add("writeBackdrop:" + backdropType);
            Backdrop[hwnd] = backdropType;
        }
        public void NotifyCompositionChanged(IntPtr hwnd) => Calls.Add("notify");
    }

    private static readonly TaskbarInfo Bar = new((IntPtr)0x1234, new Rectangle(0, 1032, 1920, 48), true);

    [Fact]
    public void Composition_is_captured_before_the_first_change_and_put_back_exactly()
    {
        var api = new FakeComposition();
        var original = new Native.ACCENT_POLICY { AccentState = 3, AccentFlags = 0x20, GradientColor = 0x99112233, AnimationId = 7 };
        api.Accent[Bar.Hwnd] = original;
        api.Backdrop[Bar.Hwnd] = 3;
        var t = new TaskbarTransparency(api);

        t.Apply(new[] { Bar }, true);
        Assert.Equal(new[] { "readAccent", "readBackdrop", "writeAccent:2", "writeBackdrop:1" }, api.Calls);
        t.Reapply(new[] { Bar });               // must not re-read our own transparent state as "original"
        Assert.Equal(1, api.Calls.Count(c => c == "readAccent"));

        api.Calls.Clear();
        t.Restore();
        Assert.Equal(new[] { "writeAccent:3", "notify", "writeBackdrop:3" }, api.Calls);
        Assert.Equal(original, api.Accent[Bar.Hwnd]);
        Assert.Equal(3, api.Backdrop[Bar.Hwnd]);
        Assert.Empty(t.Modified);

        api.Calls.Clear();
        t.Restore();
        t.Dispose();
        Assert.Empty(api.Calls);                // idempotent
    }

    [Fact]
    public void A_bar_whose_accent_write_failed_still_gets_its_backdrop_back()
    {
        // Before: only hwnds with a successful accent write were tracked, but the DWM backdrop was changed on all.
        var api = new FakeComposition { AccentWriteOk = false };
        api.Backdrop[Bar.Hwnd] = 2;
        var t = new TaskbarTransparency(api);
        t.Apply(new[] { Bar }, true);
        Assert.Equal(1, api.Backdrop[Bar.Hwnd]);
        t.Apply(new[] { Bar }, false);
        Assert.Equal(2, api.Backdrop[Bar.Hwnd]);
    }

    [Fact]
    public void Unreadable_originals_fall_back_to_windows_defaults()
    {
        var api = new FakeComposition { CanRead = false };
        var t = new TaskbarTransparency(api);
        t.Apply(new[] { Bar }, true);
        api.Calls.Clear();
        t.Restore();
        Assert.Equal(new[] { "writeAccent:0", "notify", "writeBackdrop:0" }, api.Calls);
    }
}
