using System.Collections.Concurrent;
using System.Threading.Channels;
using System.Xml.Linq;
using CMMGuard.Core;
using Microsoft.Extensions.Time.Testing;

namespace CMMGuard.Tests;

public sealed class AutomaticRecoveryTests
{
    [Fact]
    public void ReadinessReactsToSettingsRoutesTestModeAndStartupJournal()
    {
        Assert.Equal(Status.Ready, State());
        Assert.Equal(Status.NotReady, State(game: false));
        Assert.Equal(Status.NotReady, State(registered: false));
        Assert.Equal(Status.NotReady, State(routes: false));
        Assert.Equal(Status.NotReady, State(reviewed: false));
        Assert.Equal(Status.Ready, State(routes: true, reviewed: true));
        Assert.Equal(Status.NotReady, State(testing: true));
        Assert.Equal(Status.Ready, State(testing: false));
        Assert.Equal(Status.RecoveryRequired, State(journal: true));
        Assert.Equal(Status.Ready, State(journal: false));

        static Status State(bool journal = false, bool testing = false, bool registered = true,
            bool game = true, bool routes = true, bool reviewed = true) =>
            Readiness.Evaluate(journal, true, testing, registered, game, routes, reviewed).Status;
    }

    [Fact]
    public void HotkeyConfigurationReRegistersAndRollsBackOnFailure()
    {
        var applied = new List<string>();
        var saved = new List<string>();
        var change = HotkeyUpdate.Apply("old", "new", applied.Add, saved.Add);
        Assert.True(change.Saved);
        Assert.True(change.Registered);
        Assert.Equal(["new"], applied);
        Assert.Equal(["new"], saved);

        applied.Clear();
        var rollback = HotkeyUpdate.Apply("new", "conflict", value =>
        {
            applied.Add(value);
            if (value == "conflict")
                throw new InvalidOperationException("Shortcut conflict.");
        }, saved.Add);
        Assert.False(rollback.Saved);
        Assert.True(rollback.Registered);
        Assert.Equal(["conflict", "new"], applied);
        Assert.Equal(["new"], saved);
    }

    [Fact]
    public async Task VerifiedExitRestoresExactlyAtTenSecondsAndPreventsAnotherOperation()
    {
        var f = new Fixture();
        var running = f.Trigger();
        Assert.Equal(10, await f.ReadCountdown());
        Assert.Equal(["disable", "terminate"], f.Events);
        await f.Trigger(); // Duplicate must return immediately.
        await f.Guard.RestoreAsync(new HashSet<Guid>()); // Only Enable Network Now may cross the countdown gate.

        f.Clock.Advance(TimeSpan.FromSeconds(9));
        Assert.Equal(1, await f.ReadCountdown());
        Assert.Equal(["disable", "terminate"], f.Events);
        f.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(0, await f.ReadCountdown());
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["disable", "terminate", "enable"], f.Events);
        Assert.False(f.HasJournal);
        Assert.Equal(Notice.NetworkRestored, f.Reports.Last().Notice);
        Assert.Equal(Status.Ready, Readiness.Evaluate(f.HasJournal, true, false, true, true, true, true).Status);

        var stages = f.Log.Snapshot().Where(e => e.Step is "GameTerminationVerified" or "RecoveryCountdownStarted" or
            "RecoveryCountdownCompleted" or "AutomaticRestoreStarted" or "AutomaticRestoreVerified").ToArray();
        Assert.Equal(["GameTerminationVerified", "RecoveryCountdownStarted", "RecoveryCountdownCompleted",
            "AutomaticRestoreStarted", "AutomaticRestoreVerified"], stages.Select(e => e.Step));
        Assert.Single(stages.Select(e => e.Operation).Distinct());
    }

    [Fact]
    public async Task EnableNowWinsTheCountdownAndRestoresOnlyOnce()
    {
        var f = new Fixture();
        var running = f.Trigger();
        Assert.Equal(10, await f.ReadCountdown());
        Assert.True(f.Guard.RequestImmediateRestore());
        Assert.False(f.Guard.RequestImmediateRestore());
        f.Clock.Advance(TimeSpan.FromSeconds(10));
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["disable", "terminate", "enable"], f.Events);
        Assert.False(f.HasJournal);
        Assert.Contains(f.Log.Snapshot(), e => e.Step == "RecoveryCountdownCancelled");
        Assert.DoesNotContain(f.Log.Snapshot(), e => e.Step == "AutomaticRestoreStarted");
    }

    [Fact]
    public async Task ShutdownPauseRetainsJournalForExplicitRecoveryAfterRestart()
    {
        var f = new Fixture();
        var running = f.Trigger();
        Assert.Equal(10, await f.ReadCountdown());
        Assert.True(f.Guard.PauseCountdown());
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        f.Clock.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(["disable", "terminate"], f.Events);
        Assert.True(f.HasJournal);
        Assert.Equal(Status.RecoveryRequired, f.Reports.Last().Status);
        var restarted = f.NewGuard();
        await restarted.RestoreAsync(new HashSet<Guid>());
        Assert.False(f.HasJournal);
        Assert.Contains("enable", f.Events);
    }

    [Fact]
    public async Task UncertainGameStateNeverAutomaticallyRestores()
    {
        var f = new Fixture { UncertainAfterDisable = true };
        await f.Trigger();
        Assert.True(f.HasJournal);
        Assert.Equal(["disable"], f.Events);
        Assert.Equal(Notice.GameExitUncertain, f.Reports.Last().Notice);
        Assert.Equal(Status.RecoveryRequired, f.Reports.Last().Status);
        await f.Guard.RestoreAsync(new HashSet<Guid>());
        Assert.Equal(["disable", "enable"], f.Events);
        Assert.False(f.HasJournal);
    }

    [Fact]
    public async Task GameExitDuringPreflightLeavesNetworkAndJournalUntouched()
    {
        var f = new Fixture { ExitOnRouteRead = true };
        await f.Trigger();
        Assert.Empty(f.Events);
        Assert.False(f.HasJournal);
        Assert.Equal(Notice.GameMissing, f.Reports.Last().Notice);
    }

    [Fact]
    public async Task IndependentExitStartsCountdownWithoutTermination()
    {
        var f = new Fixture { ExitOnDisable = true };
        var running = f.Trigger();
        Assert.Equal(10, await f.ReadCountdown());
        f.Clock.Advance(TimeSpan.FromSeconds(10));
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["disable", "enable"], f.Events);
        Assert.Contains(f.Log.Snapshot(), e => e.Step == "GameExitedIndependently");
    }

    [Fact]
    public async Task GameRestartDuringCountdownPreventsAutomaticRestore()
    {
        var f = new Fixture();
        var running = f.Trigger();
        Assert.Equal(10, await f.ReadCountdown());
        f.Exited = false;
        f.Clock.Advance(TimeSpan.FromSeconds(10));
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["disable", "terminate"], f.Events);
        Assert.True(f.HasJournal);
        Assert.Equal(Notice.GameRestarted, f.Reports.Last().Notice);
    }

    [Fact]
    public async Task AutomaticRestoreFailureKeepsJournalAndAllowsRetry()
    {
        var f = new Fixture { FailRestore = true };
        var running = f.Trigger();
        Assert.Equal(10, await f.ReadCountdown());
        f.Clock.Advance(TimeSpan.FromSeconds(10));
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(f.HasJournal);
        Assert.Equal(Status.RecoveryRequired, f.Reports.Last().Status);
        Assert.Contains(f.Log.Snapshot(), e => e.Step == "AutomaticRestoreFailed");
        f.FailRestore = false;
        await f.Guard.RestoreAsync(new HashSet<Guid>());
        Assert.False(f.HasJournal);
    }

    [Fact]
    public void SafeTestModeAndHeldKeyDoNotDispatch()
    {
        var chord = new ChordDetector(0x79, ctrl: true, alt: true, shift: false, initiallyHeld: true);
        Assert.False(chord.Process(0x79, false, true, true, false));
        chord.Process(0x79, true, true, true, false);
        Assert.True(chord.Process(0x79, false, true, true, false));
        Assert.NotNull(Activation.BlockReason(Status.Ready, testing: true, busy: false));
        Assert.False(chord.Process(0x79, false, true, true, false));
        Assert.Null(Activation.BlockReason(Status.Ready, testing: false, busy: false));
    }

    [Fact]
    public void XamlExposesDiagnosticsAndRecoveryWithoutObsoleteControls()
    {
        using var source = typeof(AutomaticRecoveryTests).Assembly.GetManifestResourceStream("MainWindow.xaml");
        Assert.NotNull(source);
        var document = XDocument.Load(source!);
        var clicks = document.Descendants().Attributes("Click").Select(a => a.Value).ToArray();
        Assert.DoesNotContain("ToggleArm", clicks);
        Assert.DoesNotContain("QuickTrigger", clicks);
        Assert.Contains("TestHotkey", clicks);
        Assert.Contains("Restore", clicks);
        Assert.Contains("DiagnosticCheck", clicks);
    }

    private sealed class Fixture : INetwork, IGame, IGameTarget, IJournal
    {
        private readonly Guid id = Guid.NewGuid();
        private readonly Channel<int> countdown = Channel.CreateUnbounded<int>();
        private Journal? pending;
        private bool enabled = true;

        public ConcurrentQueue<string> Events { get; } = new();
        public ConcurrentQueue<Report> Reports { get; } = new();
        public FakeTimeProvider Clock { get; } = new();
        public EventLog Log { get; } = new();
        public Guard Guard { get; }
        public bool Exited { get; set; }
        public bool ExitOnDisable { get; init; }
        public bool ExitOnRouteRead { get; init; }
        public bool UncertainAfterDisable { get; init; }
        public bool FailRestore { get; set; }
        public bool HasJournal => pending is not null;

        public Fixture() => Guard = NewGuard();
        public Guard NewGuard() => new(this, this, this, report =>
        {
            Reports.Enqueue(report);
            if (report.RemainingSeconds is { } seconds)
                countdown.Writer.TryWrite(seconds);
        }, Log, TimeSpan.Zero, Clock);

        public Task Trigger() => Guard.DisconnectAsync([id], Path.GetFullPath("GTA5.exe"));
        public Task<int> ReadCountdown() => countdown.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        public IGameTarget? Find(string imagePath) => Exited ? null : this;
        public GameState Observe() => UncertainAfterDisable && !enabled
            ? throw new InvalidOperationException("Cannot check process.")
            : Exited ? GameState.Exited : GameState.Running;
        public void Terminate()
        {
            Events.Enqueue("terminate");
            Exited = true;
        }
        public void Dispose() { }

        public NetworkSnapshot Snapshot()
        {
            if (ExitOnRouteRead)
                Exited = true;
            return new([Read(id)], [new(1, "0.0.0.0/0")]);
        }
        public Adapter Read(Guid adapter) => new(adapter, 1, "Ethernet", enabled);
        public void SetEnabled(Guid adapter, bool value)
        {
            if (value && FailRestore)
                throw new UnauthorizedAccessException("Cannot restore.");
            Events.Enqueue(value ? "enable" : "disable");
            enabled = value;
            if (!value && ExitOnDisable)
                Exited = true;
        }
        public Journal? Load() => pending;
        public void Save(Journal value) => pending = value;
        public void Delete() => pending = null;
    }
}
