namespace CMMGuard.Core;

public enum Status { Initializing, Ready, NotReady, Disconnecting, ClosingGame, RecoveryCountdown, Restoring, RecoveryRequired, Error }

/// <summary>A user-visible step of an operation, shown in the Progress checklist.</summary>
public enum Stage { Routes, Journal, Adapters, Verify, Game, Restore, Cleanup }
public enum StageState { Running, Done, Skipped, Failed }

public enum Notice { None, GameMissing, GameStillRunning, GameExitUncertain, GameRestarted, NetworkRestored }

public sealed record Report(Status Status, string Message, Stage? Stage = null, StageState State = StageState.Running,
    int? RemainingSeconds = null, Notice Notice = Notice.None, Guid? TransactionId = null);

public sealed class AdapterRequestNotSentException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class Guard(INetwork network, IGame game, IJournal store, Action<Report> report,
    EventLog? log = null, TimeSpan? routeSettleTimeout = null, TimeProvider? timeProvider = null)
{
    private int busy;
    private Stage? current;
    private RecoveryCountdown? countdown;
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    public const int MaximumTerminationAttempts = 3;

    public bool RequestImmediateRestore() => Volatile.Read(ref countdown)?.Request(RecoveryChoice.RestoreNow) == true;
    public bool PauseCountdown() => Volatile.Read(ref countdown)?.Request(RecoveryChoice.Pause) == true;

    public Task DisconnectAsync(IReadOnlyCollection<Guid> reviewed, string imagePath) => Run(async () =>
    {
        Begin(Stage.Routes, Status.Disconnecting, "Checking the recovery journal, GTA5.exe path and Windows default routes.");
        Trace("Preflight", "Checking the journal, game configuration and reviewed routes.");
        if (store.Load() is not null)
            throw new InvalidOperationException("Resolve the existing recovery journal first.");
        if (!Path.IsPathFullyQualified(imagePath) ||
            !string.Equals(Path.GetFileName(imagePath), "GTA5.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Select the installed GTA5.exe first.");

        using var target = game.Find(imagePath);
        if (target is null)
        {
            IgnoreMissingGame();
            return;
        }

        Trace("GameProcessVerified", "The running GTA5.exe matches the selected installation.");
        var candidates = network.Snapshot().Candidates();
        if (candidates.Count == 0)
            throw new InvalidOperationException("No enabled Internet route was found. GTA was left running.");
        if (!candidates.Select(a => a.Id).ToHashSet().SetEquals(reviewed))
            throw new InvalidOperationException("Review and select every current Internet route adapter before using the hotkey.");
        Done(Stage.Routes, Status.Disconnecting, $"{candidates.Count} routing adapter(s) match your review: " +
            string.Join(", ", candidates.Select(a => $"{a.Name} (interface {a.Index})")) + ".");

        if (target.Observe() == GameState.Exited)
        {
            IgnoreMissingGame();
            return;
        }

        Begin(Stage.Journal, Status.Disconnecting, "Saving the recovery journal before changing any adapter.");
        var journal = new Journal(log?.Operation ?? Guid.NewGuid(), DateTimeOffset.UtcNow,
            candidates.Select(a => new Entry(a.Id, a.Name, a.Enabled, Step.Planned)).ToArray());
        store.Save(journal);
        Trace("JournalPersisted", "Saved the recovery journal before changing Windows.",
            string.Join(Environment.NewLine, journal.Entries.Select(e => $"{e.Id:B} {e.Name}: NOT_ATTEMPTED")));
        Done(Stage.Journal, Status.Disconnecting, $"Recovery journal saved ({journal.Id}).");

        try
        {
            Begin(Stage.Adapters, Status.Disconnecting, $"Disabling {journal.Entries.Length} adapter(s).");
            for (var index = 0; index < journal.Entries.Length; index++)
            {
                var entry = journal.Entries[index];
                var position = $"{index + 1}/{journal.Entries.Length}";
                if (!network.Read(entry.Id).Enabled)
                    throw new InvalidOperationException($"{entry.Name} changed state before the app could disable it.");
                Update(journal, index, Step.Attempting);
                Trace("DisableRequested", "REQUESTED: dispatching adapter disable.", $"{entry.Name} {entry.Id:B}");
                report(new(Status.Disconnecting, $"Disabling {entry.Name} ({position}).", Stage.Adapters));
                try
                {
                    network.SetEnabled(entry.Id, false);
                }
                catch (AdapterRequestNotSentException)
                {
                    Update(journal, index, Step.Planned);
                    Trace("DisableNotSent", "NOT_ATTEMPTED: adapter lookup or binding failed before invocation.");
                    throw;
                }
                catch (Exception ex)
                {
                    Trace("DisableApiFailed", "API_FAILED: the request did not complete successfully. Its effect is uncertain.",
                        entry.Id.ToString("B"), ex);
                    throw;
                }
                Trace("DisableApiReturned", "The adapter-control call returned successfully.", entry.Id.ToString("B"));
                VerifyState(entry, enabled: false);
                Update(journal, index, Step.Disabled);
                Trace("DisableVerified", "CONFIRMED_DISABLED: independent administrative state is disabled.",
                    $"{entry.Name} {entry.Id:B}");
                report(new(Status.Disconnecting, $"Disabled {entry.Name}; Windows confirmed the state ({position}).", Stage.Adapters));
            }
            Done(Stage.Adapters, Status.Disconnecting, $"All {journal.Entries.Length} adapter(s) disabled.");

            Begin(Stage.Verify, Status.Disconnecting, "Re-reading adapter states and waiting for the routing table to settle.");
            WaitForRoutes(journal);
            Done(Stage.Verify, Status.Disconnecting, "Network disconnection verified: no enabled default route remains.");
        }
        catch
        {
            try
            {
                if (store.Load()?.Entries.All(e => e.Step is Step.Planned or Step.Restored ||
                        IsConfirmedEnabled(e)) == true)
                {
                    store.Delete();
                    Trace("JournalReconciled", "Every affected adapter was confirmed enabled or never changed. No enable request was sent.");
                }
                else
                    Trace("RecoveryPending", "The recovery journal contains a confirmed or uncertain change.", severity: Severity.Warn);
            }
            catch (Exception journalError)
            {
                Trace("JournalInspectionFailed", "Could not reconcile the recovery journal after a failure.", error: journalError);
            }
            throw;
        }

        Begin(Stage.Game, Status.ClosingGame, "Network disconnection verified. Checking GTA5.exe.");
        try
        {
            var attempted = false;
            var exited = false;
            for (var attempt = 1; attempt <= MaximumTerminationAttempts; attempt++)
            {
                if (target.Observe() == GameState.Exited)
                {
                    Trace(attempted ? "GameExitObserved" : "GameExitedIndependently", attempted
                        ? "Windows confirmed GTA5.exe exited between termination attempts."
                        : "GTA5.exe exited without a termination request from CMM Guard.");
                    exited = true;
                    break;
                }
                if (attempt > 1)
                    Trace("GameTerminationRetry", $"Retrying GTA5.exe termination ({attempt}/{MaximumTerminationAttempts}).");
                attempted = true;
                Trace("GameTerminationAttempted", $"Requesting GTA5.exe termination ({attempt}/{MaximumTerminationAttempts}).");
                var requestFailed = false;
                try { target.Terminate(); }
                catch (Exception error)
                {
                    requestFailed = true;
                    Trace("GameTerminationAttemptFailed", "The termination attempt failed. Checking process state independently.", error: error);
                }
                if (target.Observe() == GameState.Exited)
                {
                    if (requestFailed)
                        Trace("GameExitObserved", "Windows confirmed exit after the termination attempt reported an error.");
                    exited = true;
                    break;
                }
                if (attempt < MaximumTerminationAttempts)
                    await Task.Delay(TimeSpan.FromMilliseconds(350), clock).ConfigureAwait(false);
            }

            if (!exited)
            {
                RequireGameRecovery(Notice.GameStillRunning);
                return;
            }

            var exitTimestamp = clock.GetTimestamp();
            Trace("GameTerminationVerified", attempted ? "Windows confirmed GTA5.exe exited." :
                "Windows confirmed GTA5.exe had already exited.", clock.GetUtcNow().ToString("O"));
            Done(Stage.Game, Status.ClosingGame, "Windows confirmed GTA5.exe exited.");
            await RecoverAfterExit(imagePath, exitTimestamp).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            RequireGameRecovery(Notice.GameExitUncertain, error);
        }
    }, "Disconnect");

    public Task RestoreAsync(IReadOnlySet<Guid> approvedUncertain) => Run(() =>
    {
        Restore(approvedUncertain, automatic: false);
        return Task.CompletedTask;
    }, "Restore");

    private bool IsConfirmedEnabled(Entry entry)
    {
        try { return network.Read(entry.Id).Enabled; }
        catch (Exception error)
        {
            Trace("StateUncertain", "The adapter's state could not be verified; retaining its recovery record.", error: error);
            return false;
        }
    }

    private void IgnoreMissingGame()
    {
        const string message = "GTA5.exe is not running. No action was taken.";
        Trace("TriggerIgnored", message);
        Finish(Stage.Routes, StageState.Skipped, Status.NotReady, message);
        report(new(Status.NotReady, message, Notice: Notice.GameMissing));
    }

    private void RequireGameRecovery(Notice notice, Exception? error = null)
    {
        var running = notice == Notice.GameStillRunning;
        var message = running
            ? "The game could not be closed. Your network remains disconnected to avoid interrupting the intended save procedure."
            : "Unable to verify that GTA5.exe has closed. Automatic network recovery has been paused. Check the game and click Enable Network when you are ready to reconnect.";
        Trace(running ? "GameTerminationFailed" : "GameTerminationUncertain", message, error: error, severity: Severity.Warn);
        Finish(Stage.Game, StageState.Failed, Status.RecoveryRequired, message);
        report(new(Status.RecoveryRequired, message, Notice: notice));
        Trace("RecoveryRequired", "Automatic restoration is blocked. Enable Network is available.", severity: Severity.Warn);
    }

    private async Task RecoverAfterExit(string imagePath, long exitTimestamp)
    {
        Trace("RecoveryCountdownStarted", "A ten-second recovery countdown started.", clock.GetUtcNow().ToString("O"));
        var timer = new RecoveryCountdown(clock, exitTimestamp);
        Volatile.Write(ref countdown, timer);
        RecoveryChoice choice;
        try
        {
            choice = await timer.WaitAsync(seconds => report(new(Status.RecoveryCountdown,
                "GTA5.exe closed successfully.", RemainingSeconds: seconds))).ConfigureAwait(false);
        }
        finally { Volatile.Write(ref countdown, null); }

        if (choice != RecoveryChoice.Automatic)
            Trace("RecoveryCountdownCancelled", choice == RecoveryChoice.Pause
                ? "The countdown was paused for shutdown." : "The user chose Enable Network Now.");
        if (choice == RecoveryChoice.Pause)
        {
            report(new(Status.RecoveryRequired, "Automatic recovery was paused. Choose Enable Network to reconnect."));
            Trace("RecoveryRequired", "Network recovery is pending.");
            return;
        }
        if (choice == RecoveryChoice.Automatic)
        {
            Trace("RecoveryCountdownCompleted", "Ten seconds elapsed after confirmed game exit.");
            // A game launched again while offline must not be reconnected automatically.
            using var running = game.Find(imagePath);
            if (running is not null && running.Observe() == GameState.Running)
            {
                const string message = "GTA5.exe is running again. Automatic network recovery was paused. Close the game and select Enable Network when you are ready.";
                Trace("RecoveryRequired", message, severity: Severity.Warn);
                report(new(Status.RecoveryRequired, message, Notice: Notice.GameRestarted));
                return;
            }
        }

        Restore(new HashSet<Guid>(), automatic: choice == RecoveryChoice.Automatic);
    }

    private void Restore(IReadOnlySet<Guid> approvedUncertain, bool automatic)
    {
        try
        {
            RestoreAdapters(approvedUncertain, automatic);
        }
        catch (Exception error)
        {
            Trace(automatic ? "AutomaticRestoreFailed" : "UserRestoreFailed",
                "Network restoration could not be verified.", error: error);
            report(new(Status.RecoveryRequired, $"Recovery needs attention: {error.Message}", current,
                current is null ? StageState.Running : StageState.Failed));
            Trace("RecoveryRequired", "The journal was retained. Retry with Enable Network.", severity: Severity.Warn);
        }
    }

    private void RestoreAdapters(IReadOnlySet<Guid> approvedUncertain, bool automatic)
    {
        Begin(Stage.Restore, Status.Restoring, "Reading the recovery journal.");
        var journal = store.Load();
        if (journal is null)
        {
            Trace("JournalMissing", "There are no recorded network changes to restore.");
            Finish(Stage.Restore, StageState.Skipped, Status.Restoring, "No recovery journal was found.");
            report(new(Status.NotReady, "There are no recorded network changes to restore."));
            return;
        }
        if (log is not null)
            log.Operation = journal.Id;
        Trace(automatic ? "AutomaticRestoreStarted" : "UserRequestedRestore", "Checking the saved adapter states.");
        report(new(Status.Restoring, $"Checking adapters from the recovery journal ({journal.Id}, " +
            $"{journal.Entries.Length} entr{(journal.Entries.Length == 1 ? "y" : "ies")}).", Stage.Restore));
        var failures = new List<string>();
        var enabledCount = 0;
        var reconciledCount = 0;

        for (var index = journal.Entries.Length - 1; index >= 0; index--)
        {
            var entry = journal.Entries[index];
            if (entry.Step is Step.Planned or Step.Restored)
            {
                report(new(Status.Restoring, entry.Step == Step.Planned
                    ? $"{entry.Name} was never changed; skipped."
                    : $"{entry.Name} was already restored earlier; skipped.", Stage.Restore));
                continue;
            }
            try
            {
                if (network.Read(entry.Id).Enabled)
                {
                    Update(journal, index, Step.Restored);
                    reconciledCount++;
                    Trace("AlreadyEnabled", "Adapter already enabled; journal reconciled without an enable call.",
                        $"{entry.Name} {entry.Id:B}");
                    report(new(Status.Restoring, $"{entry.Name} is already enabled; journal reconciled, no change made.", Stage.Restore));
                    continue;
                }

                if (entry.Step == Step.Attempting && !approvedUncertain.Contains(entry.Id))
                    throw new InvalidOperationException("Disable outcome is uncertain. Review and explicitly approve this adapter.");
                Trace("RestoreRequested", "Dispatching adapter enable.", $"{entry.Name} {entry.Id:B}");
                report(new(Status.Restoring, $"Enabling {entry.Name}.", Stage.Restore));
                network.SetEnabled(entry.Id, true);
                Trace("RestoreApiReturned", "The adapter-control call returned successfully.", entry.Id.ToString("B"));
                VerifyState(entry, enabled: true);
                Update(journal, index, Step.Restored);
                enabledCount++;
                Trace("RestoreVerified", "Independent administrative state confirms the adapter is enabled.",
                    $"{entry.Name} {entry.Id:B}");
                report(new(Status.Restoring, $"Enabled {entry.Name}; Windows confirmed the state.", Stage.Restore));
            }
            catch (Exception ex)
            {
                failures.Add($"{entry.Name}: {ex.Message}");
                Trace("RestoreFailed", "Adapter recovery needs attention.", entry.Id.ToString("B"), ex);
                report(new(Status.Restoring, $"{entry.Name}: {ex.Message}", Stage.Restore, StageState.Failed));
            }
        }

        if (failures.Count > 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
        Done(Stage.Restore, Status.Restoring, $"All recorded adapters handled: {enabledCount} enabled now, {reconciledCount} already enabled.");

        Begin(Stage.Cleanup, Status.Restoring, "Removing the recovery journal.");
        store.Delete();
        Trace("JournalReconciled", $"Recovery journal cleared. Enabled by this run: {enabledCount}. Already enabled: {reconciledCount}.");
        Done(Stage.Cleanup, Status.Restoring, "Recovery journal removed.");
        if (automatic)
            Trace("AutomaticRestoreVerified", "Windows confirmed the recorded adapters are enabled.");
        var restored = enabledCount + reconciledCount > 0;
        report(new(Status.NotReady, enabledCount > 0
            ? $"Verified {enabledCount} adapter(s) enabled. Windows may take a moment to reconnect."
            : reconciledCount > 0 ? "Adapter already enabled; journal reconciled. No adapter was enabled by this operation."
            : "Journal reconciled. No adapter enable was needed.", Notice: restored ? Notice.NetworkRestored : Notice.None,
            TransactionId: restored ? journal.Id : null));
    }

    private void VerifyState(Entry entry, bool enabled)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var timeout = TimeSpan.FromSeconds(10);
        try
        {
            while (elapsed.Elapsed < timeout)
            {
                if (network.Read(entry.Id).Enabled == enabled && elapsed.Elapsed < timeout)
                    return;
                Thread.Sleep(250);
            }
            throw new TimeoutException($"Windows did not confirm administrative state {(enabled ? "enabled" : "disabled")}.");
        }
        catch (Exception error)
        {
            Trace("StateUncertain", "STATE_UNCERTAIN: administrative verification did not complete.",
                $"{entry.Name} {entry.Id:B}", error);
            throw;
        }
    }

    private void WaitForRoutes(Journal journal)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var timeout = routeSettleTimeout ?? TimeSpan.FromSeconds(4);
        do
        {
            if (journal.Entries.Any(e => network.Read(e.Id).Enabled))
                throw new InvalidOperationException("A disabled routing adapter became enabled. GTA was left running.");
            if (network.Snapshot().Candidates().Count == 0)
            {
                Trace("RoutesVerified", "No enabled default or split-default routing adapter remains.");
                return;
            }
            Trace("RoutePending", "An enabled routing adapter remains. Waiting for the routing table to settle.",
                severity: Severity.Debug);
            if (elapsed.Elapsed >= timeout)
                break;
            Thread.Sleep(250);
        } while (elapsed.Elapsed <= timeout);
        throw new InvalidOperationException("An enabled routing adapter remains. GTA was left running.");
    }

    private void Update(Journal journal, int index, Step step)
    {
        journal.Entries[index] = journal.Entries[index] with { Step = step };
        store.Save(journal);
        Trace("JournalUpdated", $"Recorded adapter step {step}.", journal.Entries[index].Id.ToString("B"), severity: Severity.Debug);
    }

    private void Begin(Stage stage, Status status, string message)
    {
        current = stage;
        report(new(status, message, stage));
    }

    private void Done(Stage stage, Status status, string message) => Finish(stage, StageState.Done, status, message);

    private void Finish(Stage stage, StageState state, Status status, string message)
    {
        current = null;
        report(new(status, message, stage, state));
    }

    private void Trace(string step, string message, string? detail = null, Exception? error = null,
        Severity severity = Severity.Info) =>
        log?.Record(error is null ? severity : Severity.Error, "Guard", step, message, detail, error);

    private async Task Run(Func<Task> action, string operation)
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
        {
            Trace("TriggerIgnored", "Another operation is in progress.", severity: Severity.Warn);
            return;
        }
        try
        {
            await Task.Run(async () =>
            {
                if (log is not null)
                    log.Operation ??= Guid.NewGuid();
                current = null;
                try { await action().ConfigureAwait(false); }
                catch (Exception ex)
                {
                    Trace(operation + "Failed", operation == "Disconnect"
                        ? "Operation stopped. Review the failing stage and recover any affected adapter."
                        : "Recovery stopped. Review the adapter details and retry if needed.", error: ex);
                    report(new(Status.Error, $"{operation}: {ex.Message}", current,
                        current is null ? StageState.Running : StageState.Failed));
                }
                finally { current = null; }
            }).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref busy, 0);
        }
    }
}
