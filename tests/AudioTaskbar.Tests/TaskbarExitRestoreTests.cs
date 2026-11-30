namespace AudioTaskbar.Tests;

/// <summary>
/// Quitting hands the taskbar back exactly as Windows drew it, even when the app is killed: the app owns a host
/// lease for its whole life and TaskbarTap.dll restores the stock bar by itself once the lease is free or
/// abandoned. Also covers the hint shown while Explorer still holds a TaskbarTap without exact restore.
/// </summary>
public class TaskbarExitRestoreTests
{
    private static string UniqueLease() => "Local\\AudioTaskbar.Tests.Lease." + Guid.NewGuid().ToString("N");

    /// <summary>What TaskbarTap.dll does every 500 ms: true while some process owns the lease.</summary>
    private static bool TapSeesHostAlive(string name)
    {
        bool held = false;
        var t = new Thread(() =>
        {
            if (!Mutex.TryOpenExisting(name, out var m)) { held = false; return; }
            using (m)
            {
                bool got;
                try { got = m.WaitOne(0); }
                catch (AbandonedMutexException) { got = true; }
                if (got) m.ReleaseMutex();
                held = !got;
            }
        });
        t.Start();
        t.Join();
        return held;
    }

    [Fact]
    public void Lease_is_held_while_the_app_runs_and_free_after_a_normal_exit()
    {
        var name = UniqueLease();
        Assert.False(TapSeesHostAlive(name));

        var lease = TapHostLease.Acquire(name, TimeSpan.FromSeconds(2));
        Assert.NotNull(lease);
        Assert.True(lease!.Owned);
        Assert.True(TapSeesHostAlive(name));
        Assert.True(TapSeesHostAlive(name)); // probing never steals it

        lease.Dispose();
        Assert.False(TapSeesHostAlive(name));
    }

    [Fact]
    public void A_killed_app_leaves_the_lease_abandoned_and_the_TAP_sees_the_host_gone()
    {
        var name = UniqueLease();
        using var keepAlive = new Mutex(false, name); // keeps the named object around after the "app" thread dies
        var app = new Thread(() =>
        {
            var lease = TapHostLease.Acquire(name, TimeSpan.FromSeconds(2));
            Assert.True(lease!.Owned);
            // No Dispose: the owning thread ends like a process that was killed.
        });
        app.Start();
        app.Join();

        Assert.False(TapSeesHostAlive(name));
    }

    [Fact]
    public void The_next_run_takes_over_an_abandoned_lease()
    {
        var name = UniqueLease();
        using var keepAlive = new Mutex(false, name);
        var crashed = new Thread(() => TapHostLease.Acquire(name, TimeSpan.FromSeconds(2)));
        crashed.Start();
        crashed.Join();

        var logs = new List<string>();
        using var next = TapHostLease.Acquire(name, TimeSpan.FromSeconds(2), logs.Add);
        Assert.True(next!.Owned);
        Assert.Contains(logs, l => l.Contains("taken over", StringComparison.Ordinal));
        Assert.True(TapSeesHostAlive(name));
    }

    [Fact]
    public void A_second_instance_does_not_get_the_lease_while_the_first_holds_it()
    {
        var name = UniqueLease();
        using var first = TapHostLease.Acquire(name, TimeSpan.FromSeconds(2));
        Assert.True(first!.Owned);

        TapHostLease? second = null;
        var t = new Thread(() => second = TapHostLease.Acquire(name, TimeSpan.FromMilliseconds(100)));
        t.Start();
        t.Join();
        Assert.NotNull(second);
        Assert.False(second!.Owned);
        second.Dispose(); // must not release the first instance's lease
        Assert.True(TapSeesHostAlive(name));
    }

    [Theory]
    [InlineData(false, false, false)] // no TAP in Explorer yet: the fixed DLL will be injected
    [InlineData(true, true, false)]   // fixed TAP already loaded
    [InlineData(true, false, true)]   // older TAP still loaded: ask for one Explorer restart
    [InlineData(false, true, false)]
    public void Explorer_restart_hint_only_for_a_pre_fix_TAP(bool tapLoaded, bool exactRestore, bool expected)
        => Assert.Equal(expected, TaskbarRestorePolicy.NeedsExplorerRestartForExactRestore(tapLoaded, exactRestore));

    [Fact]
    public void App_and_TaskbarTap_agree_on_the_lease_and_exact_restore_names()
    {
        var cpp = File.ReadAllText(Path.Combine(TestPaths.RepoRoot(), "src", "TaskbarTap", "TaskbarTap.cpp"));
        string Native(string name) => name.Replace("\\", "\\\\");
        Assert.Contains("L\"" + Native(NamedEventTapChannel.HostLeaseName) + "\"", cpp, StringComparison.Ordinal);
        Assert.Contains("L\"" + Native(NamedEventTapChannel.ExactRestoreName) + "\"", cpp, StringComparison.Ordinal);
        Assert.Contains("L\"" + Native(NamedEventTapChannel.RestoreName) + "\"", cpp, StringComparison.Ordinal);
    }

    [Fact]
    public void TaskbarTap_writes_the_captured_original_back_instead_of_always_clearing()
    {
        // Regression guard for the 5.4.3 bug: every restore was a ClearProperty, which removed the stock
        // BackgroundFill brush (set by the taskbar template) and left the bar see-through after quitting.
        var cpp = File.ReadAllText(Path.Combine(TestPaths.RepoRoot(), "src", "TaskbarTap", "TaskbarTap.cpp"));
        Assert.DoesNotContain("rec.originalWasNull = true", cpp, StringComparison.Ordinal);
        Assert.Contains("ReadProperty(r.element, L\"Opacity\"", cpp, StringComparison.Ordinal);
        Assert.Contains("RestoreHandle", cpp, StringComparison.Ordinal);
        Assert.Contains("RestoreText", cpp, StringComparison.Ordinal);
    }

    [Fact]
    public void Restart_hint_is_translated_in_every_language()
    {
        var seen = new HashSet<string>();
        foreach (var lang in Lang.Ids)
        {
            using var _ = Lang.Use(lang);
            var text = S.BalloonRestartExplorerOnce;
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.True(text.Length <= 255, "balloon text must fit NotifyIcon's limit");
            Assert.True(seen.Add(text));
        }
    }
}
