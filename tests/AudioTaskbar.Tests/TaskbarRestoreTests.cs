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
        Assert.Contains("TaskbarHandback.Run(", tray);
        Assert.Contains("ProcessExit", program);
        Assert.Contains("TaskbarTapHost.EmergencyRestore(", program);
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

    // ---------------- scenarios: effect toggle, Quit, update, logoff, crash ----------------

    [Fact]
    public void Toggling_the_effect_many_times_always_ends_with_the_stock_bar_and_strict_alternation()
    {
        var ch = new FakeChannel();
        var gate = new TapRestoreGate();
        var host = new TaskbarTapHost(ch, gate);
        for (int i = 0; i < 25; i++)
        {
            host.RequestApply(_ => { });                         // effect on
            Assert.True(TaskbarRestorePolicy.RestoreOnEffectOff(false, false, host.MayBePatched));
            Assert.Equal(TapRestoreOutcome.Restored, host.RequestRestore(_ => { }, Ack)); // effect off
            Assert.False(host.MayBePatched);
            // a second "off" (tray + hotkey in the same moment) sends nothing more
            Assert.Equal(TapRestoreOutcome.NotNeeded, host.RequestRestore(_ => { }, Ack));
        }
        Assert.Equal(50, ch.Calls.Count);
        for (int i = 0; i < ch.Calls.Count; i++)
            Assert.Equal(i % 2 == 0 ? "apply" : "restore", ch.Calls[i]);
        Assert.Equal(TapRestoreOutcome.NotNeeded, host.Shutdown(_ => { }, TimeSpan.Zero)); // Quit after "off"
    }

    [Fact]
    public async Task Concurrent_toggles_from_tray_hotkey_and_panel_never_overlap()
    {
        var ch = new FakeChannel { RestoreDelayMs = 5 };
        var gate = new TapRestoreGate();
        var tasks = Enumerable.Range(0, 40).Select(i => Task.Run(() =>
        {
            if (i % 2 == 0) gate.Apply(ch); else gate.Restore(ch, Ack);
        })).ToArray();
        await Task.WhenAll(tasks);
        Assert.Equal(1, ch.MaxConcurrent);
        // Whatever the interleaving, a final Quit leaves nothing patched.
        gate.Restore(ch, Ack);
        Assert.False(gate.MayBePatched);
        Assert.Equal("restore", ch.Calls[^1]);
    }

    [Fact]
    public void Quit_while_the_effect_is_on_restores_once()
    {
        var ch = new FakeChannel();
        var host = new TaskbarTapHost(ch, new TapRestoreGate());
        host.RequestApply(_ => { });
        Assert.Equal(TapRestoreOutcome.Restored, host.Shutdown(_ => { }, TimeSpan.Zero));
        Assert.Equal(new[] { "apply", "restore" }, ch.Calls);
    }

    [Fact]
    public void Update_restart_hands_back_before_the_installer_and_exit_then_has_nothing_left()
    {
        var ch = new FakeChannel();
        var gate = new TapRestoreGate();
        var host = new TaskbarTapHost(ch, gate);
        var steps = new List<string>();
        host.RequestApply(_ => { });
        var outcome = TaskbarHandback.Run(
            () => steps.Add("hide"),
            () => { steps.Add("tap"); return host.RequestRestore(_ => { }, Ack); },
            () => steps.Add("composition"),
            _ => { });
        Assert.Equal(TapRestoreOutcome.Restored, outcome);
        Assert.Equal(new[] { "hide", "tap", "composition" }, steps);
        // The installer's Cmd.Exit → ExitApp → Shutdown: idempotent, nothing more reaches Explorer.
        Assert.Equal(TapRestoreOutcome.NotNeeded, host.Shutdown(_ => { }, TimeSpan.Zero));
        Assert.Equal(new[] { "apply", "restore" }, ch.Calls);
    }

    [Fact]
    public void Handback_keeps_going_when_a_step_throws()
    {
        var steps = new List<string>();
        var log = new List<string>();
        var outcome = TaskbarHandback.Run(
            () => throw new ObjectDisposedException("overlay"),
            () => throw new InvalidOperationException("tap"),
            () => steps.Add("composition"),
            log.Add);
        Assert.Equal(TapRestoreOutcome.NoAck, outcome);
        Assert.Equal(new[] { "composition" }, steps);
        Assert.Equal(2, log.Count);
    }

    [Fact]
    public void Session_end_restores_through_the_shell_window_and_the_following_exit_is_a_no_op()
    {
        var ch = new FakeChannel();
        var gate = new TapRestoreGate();
        var host = new TaskbarTapHost(ch, gate);
        host.RequestApply(_ => { });
        var w = new ShellNotifyWindow(() => { }, () => { },
            () => TaskbarHandback.Run(() => { }, () => host.RequestRestore(_ => { }, Ack), () => { }, _ => { }));
        try
        {
            Native.SendMessage(w.Handle, TaskbarRestorePolicy.WM_QUERYENDSESSION, IntPtr.Zero, IntPtr.Zero);
            Native.SendMessage(w.Handle, TaskbarRestorePolicy.WM_ENDSESSION, (IntPtr)1, IntPtr.Zero);
        }
        finally { w.DestroyHandle(); }
        Assert.False(gate.MayBePatched);
        Assert.Equal(TapRestoreOutcome.NotNeeded, host.Shutdown(_ => { }, TimeSpan.Zero));
        Assert.Equal(new[] { "apply", "restore" }, ch.Calls);
    }

    [Fact]
    public void Crash_handler_restores_a_patched_bar()
    {
        var ch = new FakeChannel();
        var gate = new TapRestoreGate();
        new TaskbarTapHost(ch, gate).RequestApply(_ => { });
        Assert.Equal(TapRestoreOutcome.Restored, TaskbarTapHost.EmergencyRestore(ch, gate, _ => { }));
        Assert.Equal(new[] { "apply", "restore" }, ch.Calls);
    }

    [Fact]
    public void Crash_or_process_exit_after_a_clean_quit_sends_nothing()
    {
        var ch = new FakeChannel();
        var gate = new TapRestoreGate();
        var host = new TaskbarTapHost(ch, gate);
        host.RequestApply(_ => { });
        host.Shutdown(_ => { }, TimeSpan.Zero);
        Assert.Equal(TapRestoreOutcome.NotNeeded, TaskbarTapHost.EmergencyRestore(ch, gate, _ => { }));
        Assert.Equal(TapRestoreOutcome.NotNeeded, TaskbarTapHost.EmergencyRestore(ch, gate, _ => { }));
        Assert.Equal(new[] { "apply", "restore" }, ch.Calls);
    }

    [Fact]
    public void Crash_handler_never_throws_and_never_signals_without_a_tap()
    {
        var ch = new FakeChannel { Alive = false };
        var gate = new TapRestoreGate();
        gate.NoteApplyRequested();
        Assert.Equal(TapRestoreOutcome.NoService, TaskbarTapHost.EmergencyRestore(ch, gate, _ => { }));
        Assert.Empty(ch.Calls);
    }

    [Fact]
    public void Startup_baseline_reaches_a_tap_this_process_never_touched()
    {
        var ch = new FakeChannel();
        var gate = new TapRestoreGate();
        Assert.Equal(TapRestoreOutcome.Restored, TaskbarTapHost.RestoreLiveTap(ch, gate, _ => { }, unknownState: true, Ack));
        Assert.Equal(TapRestoreOutcome.NotNeeded, TaskbarTapHost.RestoreLiveTap(ch, gate, _ => { }, unknownState: false, Ack));
        Assert.Equal(new[] { "restore" }, ch.Calls);
    }

    // ---------------- composition: multi-monitor, toggles, capture failure ----------------

    private static readonly TaskbarInfo Second = new((IntPtr)0x5678, new Rectangle(1920, 1032, 1920, 48), false);
    private static readonly TaskbarInfo Third = new((IntPtr)0x9abc, new Rectangle(-1080, 0, 48, 1920), false);

    [Fact]
    public void Every_monitor_bar_gets_its_own_original_back()
    {
        var api = new FakeComposition();
        api.Accent[Bar.Hwnd] = new Native.ACCENT_POLICY { AccentState = 0 };
        api.Accent[Second.Hwnd] = new Native.ACCENT_POLICY { AccentState = 3, GradientColor = 0x40FFFFFF };
        api.Backdrop[Bar.Hwnd] = 0;
        api.Backdrop[Second.Hwnd] = 2;
        var t = new TaskbarTransparency(api);
        t.Apply(new[] { Bar, Second }, true);
        // A third monitor plugged in later is captured on its own first change, not from the others.
        api.Accent[Third.Hwnd] = new Native.ACCENT_POLICY { AccentState = 4, AnimationId = 9 };
        api.Backdrop[Third.Hwnd] = 4;
        t.Reapply(new[] { Bar, Second, Third });
        Assert.Equal(3, t.Modified.Count);
        Assert.All(new[] { Bar, Second, Third }, b => Assert.Equal(Native.ACCENT_ENABLE_TRANSPARENTGRADIENT, api.Accent[b.Hwnd].AccentState));

        t.Apply(Array.Empty<TaskbarInfo>(), false);
        Assert.Equal(0, api.Accent[Bar.Hwnd].AccentState);
        Assert.Equal(new Native.ACCENT_POLICY { AccentState = 3, GradientColor = 0x40FFFFFF }, api.Accent[Second.Hwnd]);
        Assert.Equal(new Native.ACCENT_POLICY { AccentState = 4, AnimationId = 9 }, api.Accent[Third.Hwnd]);
        Assert.Equal(0, api.Backdrop[Bar.Hwnd]);
        Assert.Equal(2, api.Backdrop[Second.Hwnd]);
        Assert.Equal(4, api.Backdrop[Third.Hwnd]);
        Assert.Empty(t.Modified);
    }

    [Fact]
    public void A_bar_that_vanished_from_the_list_is_still_restored()
    {
        // Start opened on the secondary monitor drops it from EnumWindows; restore must not depend on the list.
        var api = new FakeComposition();
        api.Backdrop[Second.Hwnd] = 2;
        var t = new TaskbarTransparency(api);
        t.Apply(new[] { Bar, Second }, true);
        t.Reapply(new[] { Bar });
        t.Restore();
        Assert.Equal(2, api.Backdrop[Second.Hwnd]);
    }

    [Fact]
    public void Repeated_on_off_cycles_always_restore_the_first_captured_look()
    {
        var api = new FakeComposition();
        var original = new Native.ACCENT_POLICY { AccentState = 3, AccentFlags = 2, GradientColor = 0x11223344 };
        api.Accent[Bar.Hwnd] = original;
        api.Accent[Second.Hwnd] = original;
        api.Backdrop[Bar.Hwnd] = 3;
        api.Backdrop[Second.Hwnd] = 3;
        var t = new TaskbarTransparency(api);
        for (int i = 0; i < 20; i++)
        {
            t.Apply(new[] { Bar, Second }, true);
            t.Reapply(new[] { Bar, Second });
            t.Apply(new[] { Bar, Second }, false);
            Assert.Equal(original, api.Accent[Bar.Hwnd]);
            Assert.Equal(original, api.Accent[Second.Hwnd]);
            Assert.Equal(3, api.Backdrop[Bar.Hwnd]);
            Assert.False(t.Effective);
        }
        Assert.Equal(40, api.Calls.Count(c => c == "readAccent")); // one capture per bar per cycle, never mid-cycle
    }

    [Fact]
    public void Capture_failing_on_one_bar_does_not_spoil_the_others()
    {
        var api = new PartialReadComposition(failFor: Second.Hwnd);
        api.Accent[Bar.Hwnd] = new Native.ACCENT_POLICY { AccentState = 3 };
        api.Backdrop[Bar.Hwnd] = 2;
        api.Accent[Second.Hwnd] = new Native.ACCENT_POLICY { AccentState = 3 };
        api.Backdrop[Second.Hwnd] = 2;
        var t = new TaskbarTransparency(api);
        t.Apply(new[] { Bar, Second }, true);
        t.Restore();
        Assert.Equal(3, api.Accent[Bar.Hwnd].AccentState);
        Assert.Equal(2, api.Backdrop[Bar.Hwnd]);
        Assert.Equal(Native.ACCENT_DISABLED, api.Accent[Second.Hwnd].AccentState); // Windows default
        Assert.Equal(0, api.Backdrop[Second.Hwnd]);
    }

    [Fact]
    public void Restore_before_any_apply_touches_nothing()
    {
        var api = new FakeComposition();
        var t = new TaskbarTransparency(api);
        t.Restore();
        t.Apply(new[] { Bar }, false);
        t.Dispose();
        Assert.Empty(api.Calls);
    }

    [Fact]
    public void A_throwing_write_on_one_bar_still_restores_the_rest()
    {
        var api = new ThrowingComposition(throwFor: Bar.Hwnd);
        api.Backdrop[Second.Hwnd] = 2;
        var t = new TaskbarTransparency(api);
        t.Apply(new[] { Second }, true);
        api.Armed = true;
        t.Apply(new[] { Bar, Second }, true);   // Bar throws while being changed
        t.Restore();
        Assert.Equal(2, api.Backdrop[Second.Hwnd]);
        Assert.Empty(t.Modified);
    }

    private sealed class PartialReadComposition : ITaskbarCompositionApi
    {
        private readonly IntPtr _fail;
        public readonly Dictionary<IntPtr, Native.ACCENT_POLICY> Accent = new();
        public readonly Dictionary<IntPtr, int> Backdrop = new();
        public PartialReadComposition(IntPtr failFor) => _fail = failFor;
        public bool TryReadAccent(IntPtr h, out Native.ACCENT_POLICY a) { a = Accent.GetValueOrDefault(h); return h != _fail; }
        public bool WriteAccent(IntPtr h, Native.ACCENT_POLICY a) { Accent[h] = a; return true; }
        public bool TryReadBackdrop(IntPtr h, out int b) { b = Backdrop.GetValueOrDefault(h); return h != _fail; }
        public void WriteBackdrop(IntPtr h, int b) => Backdrop[h] = b;
        public void NotifyCompositionChanged(IntPtr h) { }
    }

    private sealed class ThrowingComposition : ITaskbarCompositionApi
    {
        private readonly IntPtr _throw;
        public bool Armed;
        public readonly Dictionary<IntPtr, Native.ACCENT_POLICY> Accent = new();
        public readonly Dictionary<IntPtr, int> Backdrop = new();
        public ThrowingComposition(IntPtr throwFor) => _throw = throwFor;
        private void Check(IntPtr h) { if (Armed && h == _throw) throw new InvalidOperationException("hwnd gone"); }
        public bool TryReadAccent(IntPtr h, out Native.ACCENT_POLICY a) { a = Accent.GetValueOrDefault(h); return true; }
        public bool WriteAccent(IntPtr h, Native.ACCENT_POLICY a) { Check(h); Accent[h] = a; return true; }
        public bool TryReadBackdrop(IntPtr h, out int b) { b = Backdrop.GetValueOrDefault(h); return true; }
        public void WriteBackdrop(IntPtr h, int b) { Check(h); Backdrop[h] = b; }
        public void NotifyCompositionChanged(IntPtr h) => Check(h);
    }
}
