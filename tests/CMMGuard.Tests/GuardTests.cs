using CMMGuard.Core;

namespace CMMGuard.Tests;

public sealed class GuardTests
{
    private static readonly string ImagePath = Path.GetFullPath("GTA5.exe");

    [Fact]
    public void RoutingIncludesDualStackAndSplitDefaultButIgnoresOthers()
    {
        var fixture = new Fixture();
        fixture.Network.Routes.AddRange([
            new(1, "::/0"), new(2, "128.0.0.0/1"), new(3, "::/0"), new(4, "10.0.0.0/8")
        ]);
        Assert.Equal([fixture.Primary, fixture.Secondary], fixture.Network.Snapshot().Candidates().Select(a => a.Id));
    }

    [Fact]
    public void UnmappedRouteFailsClosed()
    {
        var fixture = new Fixture();
        fixture.Network.Routes.Add(new(73, "::/0"));
        Assert.Throws<InvalidOperationException>(() => fixture.Network.Snapshot().Candidates());
    }

    [Fact]
    public async Task PersistsBeforeDisableAndClosesOnlyAfterBothAdaptersAreVerified()
    {
        var fixture = new Fixture();
        await fixture.Guard.DisconnectAsync([fixture.Primary, fixture.Secondary], ImagePath);
        Assert.Equal(["save:Planned,Planned", "save:Attempting,Planned", "disable:1", "save:Disabled,Planned",
            "save:Disabled,Attempting", "disable:2", "save:Disabled,Disabled", "close"], fixture.Events);
        Assert.Equal([Stage.Routes, Stage.Journal, Stage.Adapters, Stage.Verify, Stage.Game],
            fixture.Reports.Where(r => r.State == StageState.Done).Select(r => r.Stage!.Value));
        Assert.DoesNotContain(fixture.Reports, r => r.State == StageState.Failed);
        Assert.Equal(Status.RecoveryRequired, fixture.Reports.Last().Status);
        Assert.True(fixture.Reports.FindIndex(r => r is { Stage: Stage.Verify, State: StageState.Done }) <
            fixture.Reports.FindIndex(r => r.Status == Status.ClosingGame));
    }

    [Fact]
    public async Task SuccessfulRestoreReportsEachStage()
    {
        var fixture = new Fixture();
        await fixture.Guard.DisconnectAsync([fixture.Primary, fixture.Secondary], ImagePath);
        fixture.Reports.Clear();
        await fixture.Guard.RestoreAsync(new HashSet<Guid>());
        Assert.Equal([Stage.Restore, Stage.Cleanup],
            fixture.Reports.Where(r => r.State == StageState.Done).Select(r => r.Stage!.Value));
        Assert.Equal(2, fixture.Reports.Count(r => r.Message.StartsWith("Enabled ", StringComparison.Ordinal)));
        Assert.Equal(Status.NotReady, fixture.Reports.Last().Status);
    }

    [Fact]
    public async Task FailureIsAttributedToTheStageThatFailed()
    {
        var fixture = new Fixture();
        fixture.Network.OnChange = (id, enable) =>
        {
            if (id == fixture.Secondary && !enable)
                throw new UnauthorizedAccessException("Adapter permission denied");
        };
        await fixture.Guard.DisconnectAsync([fixture.Primary, fixture.Secondary], ImagePath);
        var last = fixture.Reports.Last();
        Assert.Equal((Status.Error, Stage.Adapters, StageState.Failed), (last.Status, last.Stage, last.State));
        Assert.DoesNotContain(fixture.Reports, r => r.Stage is Stage.Verify or Stage.Game);
        Assert.Contains(fixture.Reports, r => r.Message.StartsWith("Disabled Ethernet", StringComparison.Ordinal));

        var noJournal = new Fixture();
        noJournal.Store.FailWrite = true;
        await noJournal.Guard.DisconnectAsync([noJournal.Primary, noJournal.Secondary], ImagePath);
        Assert.Equal((Stage.Journal, StageState.Failed), (noJournal.Reports.Last().Stage, noJournal.Reports.Last().State));
    }

    [Fact]
    public async Task ChangedOrUnreviewedRoutesHaveNoSideEffects()
    {
        var fixture = new Fixture();
        await fixture.Guard.DisconnectAsync([fixture.Primary], ImagePath);
        Assert.Empty(fixture.Events);
        Assert.Equal(Status.Error, fixture.Reports.Last().Status);
    }

    [Fact]
    public async Task ActiveFallbackAppearingAfterDisablePreventsGameClosure()
    {
        var fixture = new Fixture();
        fixture.Network.OnChange = (id, enable) =>
        {
            if (id == fixture.Secondary && !enable)
                fixture.Network.Routes.Add(new(4, "::/0"));
        };
        await fixture.Guard.DisconnectAsync([fixture.Primary, fixture.Secondary], ImagePath);
        Assert.DoesNotContain("close", fixture.Events);
        Assert.Equal(Status.Error, fixture.Reports.Last().Status);
    }

    [Fact]
    public async Task PartialFailureRestoresOnlyConfirmedChangesAcrossRestart()
    {
        var fixture = new Fixture();
        fixture.Network.OnChange = (id, enable) =>
        {
            if (id == fixture.Secondary && !enable)
                throw new UnauthorizedAccessException("Adapter permission denied");
        };
        await fixture.Guard.DisconnectAsync([fixture.Primary, fixture.Secondary], ImagePath);
        Assert.DoesNotContain("close", fixture.Events);
        Assert.Equal(Status.Error, fixture.Reports.Last().Status);
        await fixture.NewGuard().RestoreAsync(new HashSet<Guid>());
        Assert.Contains("enable:1", fixture.Events);
        Assert.DoesNotContain("enable:2", fixture.Events);
        Assert.DoesNotContain("enable:3", fixture.Events);
        Assert.Null(fixture.Store.Value);
    }

    [Fact]
    public async Task I225VReportedExceptionReconcilesWithoutEnablingAnAlreadyEnabledAdapter()
    {
        var log = new EventLog();
        var fixture = new Fixture("Intel(R) Ethernet Controller (3) I225-V", primaryIndex: 14);
        fixture.Network.Routes.RemoveAll(r => r.Index == 2);
        fixture.Network.OnChange = (_, _) =>
            throw new InvalidOperationException("Operation is not valid due to the current state of the object.");

        await fixture.NewGuard(log).DisconnectAsync([fixture.Primary], ImagePath);

        Assert.Null(fixture.Store.Value);
        Assert.True(fixture.Network.Read(fixture.Primary).Enabled);
        Assert.DoesNotContain("close", fixture.Events);
        var stages = log.Snapshot();
        var persisted = Assert.Single(stages, e => e.Step == "JournalPersisted");
        var failed = Assert.Single(stages, e => e.Step == "DisableApiFailed");
        Assert.NotNull(persisted.Operation);
        Assert.Equal(persisted.Operation, failed.Operation);
        Assert.Contains("System.InvalidOperationException", failed.Detail);
        Assert.Contains(nameof(I225VReportedExceptionReconcilesWithoutEnablingAnAlreadyEnabledAdapter), failed.Detail);
        Assert.DoesNotContain(stages, e => e.Step == "DisableVerified");

        await fixture.NewGuard(log).RestoreAsync(new HashSet<Guid>());

        Assert.Null(fixture.Store.Value);
        Assert.DoesNotContain("enable:14", fixture.Events);
        Assert.Contains("no recorded network changes", fixture.Reports.Last().Message);
        Assert.Contains(log.Snapshot(), e => e.Step == "JournalReconciled" && e.Operation == persisted.Operation);
        Assert.DoesNotContain(log.Snapshot(), e => e.Step == "RestoreVerified");
    }

    [Fact]
    public async Task DefinitivePreInvocationFailureLeavesNoRecoveryWhenNothingChanged()
    {
        var fixture = new Fixture();
        fixture.Network.OnChange = (_, _) =>
            throw new AdapterRequestNotSentException("Unable to bind adapter.");
        await fixture.Guard.DisconnectAsync([fixture.Primary, fixture.Secondary], ImagePath);
        Assert.Null(fixture.Store.Value);
        Assert.True(fixture.Network.Read(fixture.Primary).Enabled);
        Assert.DoesNotContain("close", fixture.Events);
        Assert.Equal(Status.Error, fixture.Reports.Last().Status);
    }

    [Fact]
    public async Task DefinitivePreInvocationFailurePreservesEarlierConfirmedDisable()
    {
        var fixture = new Fixture();
        fixture.Network.OnChange = (id, enable) =>
        {
            if (id == fixture.Secondary && !enable)
                throw new AdapterRequestNotSentException("Unable to bind second adapter.");
        };
        await fixture.Guard.DisconnectAsync([fixture.Primary, fixture.Secondary], ImagePath);
        Assert.Equal([Step.Disabled, Step.Planned], fixture.Store.Value!.Entries.Select(e => e.Step));
        await fixture.Guard.RestoreAsync(new HashSet<Guid>());
        Assert.Contains("enable:1", fixture.Events);
        Assert.DoesNotContain("enable:2", fixture.Events);
        Assert.DoesNotContain("close", fixture.Events);
    }

    [Fact]
    public async Task UncertainDisableRequiresExplicitRecoveryApproval()
    {
        var fixture = new Fixture();
        fixture.Network.OnChange = (id, enable) =>
        {
            if (id == fixture.Primary && !enable)
            {
                fixture.Network.Change(id, false);
                throw new TimeoutException("Confirmation timed out");
            }
        };
        await fixture.Guard.DisconnectAsync([fixture.Primary, fixture.Secondary], ImagePath);
        Assert.DoesNotContain("close", fixture.Events);
        var restarted = fixture.NewGuard();
        await restarted.RestoreAsync(new HashSet<Guid>());
        Assert.DoesNotContain("enable:1", fixture.Events);
        Assert.NotNull(fixture.Store.Value);
        await restarted.RestoreAsync(new HashSet<Guid> { fixture.Primary });
        Assert.Contains("enable:1", fixture.Events);
        Assert.DoesNotContain("enable:2", fixture.Events);
        Assert.Null(fixture.Store.Value);
    }

    [Fact]
    public async Task RepeatedTriggerDoesNotStartConcurrentOrUnrestoredOperation()
    {
        var fixture = new Fixture();
        using var blocking = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Network.OnChange = (id, enable) =>
        {
            if (id == fixture.Primary && !enable)
            {
                entered.SetResult();
                Assert.True(blocking.Wait(TimeSpan.FromSeconds(10)));
            }
        };
        Guid[] selected = [fixture.Primary, fixture.Secondary];
        var first = fixture.Guard.DisconnectAsync(selected, ImagePath);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await fixture.Guard.DisconnectAsync(selected, ImagePath).WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally
        {
            blocking.Set();
            await first;
        }
        await fixture.Guard.DisconnectAsync(selected, ImagePath);
        Assert.Single(fixture.Events, item => item == "close");
    }

    [Theory]
    [InlineData(false, Status.NotReady)]
    [InlineData(true, Status.RecoveryRequired)]
    public async Task MissingOrDeniedGameLeavesNetworkRecoverable(bool denied, Status final)
    {
        var fixture = new Fixture();
        fixture.Game.Missing = !denied;
        fixture.Game.Denied = denied;
        await fixture.Guard.DisconnectAsync([fixture.Primary, fixture.Secondary], ImagePath);
        Assert.Equal(final, fixture.Reports.Last().Status);
        if (denied)
        {
            Assert.NotNull(fixture.Store.Value);
            Assert.Equal(Guard.MaximumTerminationAttempts, fixture.Game.Attempts);
            Assert.Equal(Notice.GameStillRunning, fixture.Reports.Last().Notice);
            Assert.DoesNotContain("enable:1", fixture.Events);
        }
        else
        {
            Assert.Null(fixture.Store.Value);
            Assert.Empty(fixture.Events);
            Assert.Equal(Notice.GameMissing, fixture.Reports.Last().Notice);
        }
    }

    [Fact]
    public async Task RestoreFailurePreservesUnresolvedAdapterAndAllowsRetry()
    {
        var fixture = new Fixture();
        await fixture.Guard.DisconnectAsync([fixture.Primary, fixture.Secondary], ImagePath);
        fixture.Network.OnChange = (id, enable) =>
        {
            if (id == fixture.Secondary && enable)
                throw new UnauthorizedAccessException("Access denied");
        };
        await fixture.Guard.RestoreAsync(new HashSet<Guid>());
        Assert.Equal([Step.Restored, Step.Disabled], fixture.Store.Value!.Entries.Select(e => e.Step));
        Assert.Equal((Stage.Restore, StageState.Failed), (fixture.Reports.Last().Stage, fixture.Reports.Last().State));
        Assert.DoesNotContain(fixture.Reports, r => r.Stage == Stage.Cleanup);
        fixture.Network.OnChange = null;
        await fixture.Guard.RestoreAsync(new HashSet<Guid>());
        Assert.Single(fixture.Events, item => item == "enable:1");
        Assert.Null(fixture.Store.Value);
    }

    [Fact]
    public async Task FailedJournalWritePreventsAdapterMutationAndGameClosure()
    {
        var fixture = new Fixture();
        fixture.Store.FailWrite = true;
        await fixture.Guard.DisconnectAsync([fixture.Primary, fixture.Secondary], ImagePath);
        Assert.Empty(fixture.Events);
        Assert.Equal(Status.Error, fixture.Reports.Last().Status);
    }

    [Fact]
    public void FileJournalRoundTripsReplacementAndRejectsCorruptData()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "restore.json");
            var store = new FileJournal(path);
            Assert.Null(store.Load());
            var entry = new Entry(Guid.NewGuid(), "Adapter", true, Step.Attempting);
            var journal = new Journal(Guid.NewGuid(), DateTimeOffset.UtcNow, [entry]);
            store.Save(journal);
            Assert.Equal(entry, Assert.Single(store.Load()!.Entries));
            store.Save(journal with { Entries = [entry with { Step = Step.Disabled }] });
            Assert.Equal(Step.Disabled, Assert.Single(store.Load()!.Entries).Step);
            File.WriteAllText(path, "{broken");
            Assert.Throws<InvalidDataException>(() => store.Load());
            store.Delete();
            Assert.Null(store.Load());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class Fixture
    {
        public Guid Primary { get; } = Guid.NewGuid();
        public Guid Secondary { get; } = Guid.NewGuid();
        public List<string> Events { get; } = [];
        public List<Report> Reports { get; } = [];
        public FakeNetwork Network { get; }
        public FakeGame Game { get; }
        public MemoryJournal Store { get; }
        public Guard Guard { get; }

        public Fixture(string primaryName = "Ethernet", uint primaryIndex = 1)
        {
            Network = new FakeNetwork(Events, [
                new(Primary, primaryIndex, primaryName, true), new(Secondary, 2, "VPN", true),
                new(Guid.NewGuid(), 3, "Already disabled", false), new(Guid.NewGuid(), 4, "Local only", true)]);
            Network.Routes.Add(new(primaryIndex, "0.0.0.0/0"));
            Game = new(Events);
            Store = new(Events);
            Guard = NewGuard();
        }

        public Guard NewGuard(EventLog? log = null)
        {
            Guard? guard = null;
            guard = new(Network, Game, Store, report =>
            {
                Reports.Add(report);
                if (report.Status == Status.RecoveryCountdown)
                    guard!.PauseCountdown();
            }, log, TimeSpan.Zero);
            return guard;
        }
    }

    private sealed class FakeNetwork(List<string> events, Adapter[] adapters) : INetwork
    {
        public Action<Guid, bool>? OnChange { get; set; }
        public List<Route> Routes { get; } = [new(2, "::/0")];
        public NetworkSnapshot Snapshot() => new(adapters.ToArray(), Routes.ToArray());
        public Adapter Read(Guid id) => adapters.Single(a => a.Id == id);
        public void Change(Guid id, bool enabled)
        {
            var index = Array.FindIndex(adapters, a => a.Id == id);
            adapters[index] = adapters[index] with { Enabled = enabled };
        }

        public void SetEnabled(Guid id, bool enabled)
        {
            events.Add($"{(enabled ? "enable" : "disable")}:{Read(id).Index}");
            OnChange?.Invoke(id, enabled);
            Change(id, enabled);
        }
    }

    private sealed class FakeGame(List<string> events) : IGame, IGameTarget
    {
        public bool Missing { get; set; }
        public bool Denied { get; set; }
        public int Attempts { get; private set; }

        public IGameTarget? Find(string imagePath) => Missing ? null : this;
        public GameState Observe() => Missing ? GameState.Exited : GameState.Running;
        public void Terminate()
        {
            events.Add("close");
            Attempts++;
            if (Denied)
                throw new UnauthorizedAccessException("Game permission denied");
            Missing = true;
        }

        public void Dispose() { }
    }

    private sealed class MemoryJournal(List<string> events) : IJournal
    {
        public Journal? Value { get; private set; }
        public bool FailWrite { get; set; }

        public Journal? Load() => Value is null ? null : Value with { Entries = Value.Entries.ToArray() };
        public void Save(Journal value)
        {
            if (FailWrite)
                throw new IOException("Disk full");
            events.Add("save:" + string.Join(',', value.Entries.Select(e => e.Step)));
            Value = value with { Entries = value.Entries.ToArray() };
        }

        public void Delete() => Value = null;
    }
}
