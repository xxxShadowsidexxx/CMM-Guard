namespace CMMGuard.Core;

public enum Status { Ready, Disconnecting, ClosingGta, Offline, AttentionRequired, Restoring }
public sealed record Report(Status Status, string Message);

public sealed class AdapterRequestNotSentException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class Guard(INetwork network, IGame game, IJournal store, Action<Report> report,
    EventLog? log = null, TimeSpan? routeSettleTimeout = null)
{
    private int busy;

    public Task DisconnectAsync(IReadOnlyCollection<Guid> reviewed, string imagePath) => Run(() =>
    {
        Trace("Preflight", "Checking the journal, game configuration and reviewed routes.");
        if (store.Load() is not null)
            throw new InvalidOperationException("Resolve the existing recovery journal first.");
        if (!Path.IsPathFullyQualified(imagePath) ||
            !string.Equals(Path.GetFileName(imagePath), "GTA5.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Select the installed GTA5.exe first.");

        var candidates = network.Snapshot().Candidates();
        if (candidates.Count == 0)
            throw new InvalidOperationException("No enabled Internet route was found. GTA was left running.");
        if (!candidates.Select(a => a.Id).ToHashSet().SetEquals(reviewed))
            throw new InvalidOperationException("Review and select every current Internet route adapter before arming.");

        var journal = new Journal(log?.Operation ?? Guid.NewGuid(), DateTimeOffset.UtcNow,
            candidates.Select(a => new Entry(a.Id, a.Name, a.Enabled, Step.Planned)).ToArray());
        store.Save(journal);
        Trace("JournalPersisted", "Saved the recovery journal before changing Windows.",
            string.Join(Environment.NewLine, journal.Entries.Select(e => $"{e.Id:B} {e.Name}: NOT_ATTEMPTED")));
        report(new(Status.Disconnecting, $"Recovery journal saved ({journal.Id})."));

        try
        {
            for (var index = 0; index < journal.Entries.Length; index++)
            {
                var entry = journal.Entries[index];
                if (!network.Read(entry.Id).Enabled)
                    throw new InvalidOperationException($"{entry.Name} changed state before the app could disable it.");
                Update(journal, index, Step.Attempting);
                Trace("DisableRequested", "REQUESTED: dispatching adapter disable.", $"{entry.Name} {entry.Id:B}");
                Flush();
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
                report(new(Status.Disconnecting, $"Disabled {entry.Name}."));
            }
            WaitForRoutes(journal);
        }
        catch
        {
            try
            {
                if (store.Load()?.Entries.All(e => e.Step == Step.Planned) == true)
                {
                    store.Delete();
                    Trace("JournalReconciled", "All entries were unattempted. No network recovery is pending.");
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

        report(new(Status.ClosingGta, "Network disconnection verified. Checking GTA5.exe."));
        Trace("GameLookup", "Looking for the configured GTA5.exe.");
        var result = game.Close(imagePath);
        Trace(result == GameResult.Closed ? "GameKillVerified" : "GameMissing",
            result == GameResult.Closed ? "Windows confirmed GTA5.exe exited." : "GTA5.exe was absent. No process was terminated.");
        report(new(Status.Offline, result == GameResult.Closed
            ? "GTA5.exe closed. Select Enable Network when ready."
            : "GTA5.exe was not running. Select Enable Network when ready."));
    }, "Disconnect");

    public Task RestoreAsync(IReadOnlySet<Guid> approvedUncertain) => Run(() =>
    {
        var journal = store.Load();
        if (journal is null)
        {
            Trace("JournalMissing", "There are no recorded network changes to restore.");
            report(new(Status.Ready, "There are no recorded network changes to restore."));
            return;
        }
        if (log is not null)
            log.Operation = journal.Id;
        Trace("RestoreRequested", "Checking the saved adapter states.");
        report(new(Status.Restoring, "Checking adapters from the recovery journal."));
        var failures = new List<string>();
        var enabledCount = 0;
        var reconciledCount = 0;

        for (var index = journal.Entries.Length - 1; index >= 0; index--)
        {
            var entry = journal.Entries[index];
            if (entry.Step is Step.Planned or Step.Restored)
                continue;
            try
            {
                if (network.Read(entry.Id).Enabled)
                {
                    Update(journal, index, Step.Restored);
                    reconciledCount++;
                    Trace("AlreadyEnabled", "Adapter already enabled; journal reconciled without an enable call.",
                        $"{entry.Name} {entry.Id:B}");
                    continue;
                }

                if (entry.Step == Step.Attempting && !approvedUncertain.Contains(entry.Id))
                    throw new InvalidOperationException("Disable outcome is uncertain. Review and explicitly approve this adapter.");
                Trace("RestoreRequested", "Dispatching adapter enable.", $"{entry.Name} {entry.Id:B}");
                Flush();
                network.SetEnabled(entry.Id, true);
                Trace("RestoreApiReturned", "The adapter-control call returned successfully.", entry.Id.ToString("B"));
                VerifyState(entry, enabled: true);
                Update(journal, index, Step.Restored);
                enabledCount++;
                Trace("RestoreVerified", "Independent administrative state confirms the adapter is enabled.",
                    $"{entry.Name} {entry.Id:B}");
            }
            catch (Exception ex)
            {
                failures.Add($"{entry.Name}: {ex.Message}");
                Trace("RestoreFailed", "Adapter recovery needs attention.", entry.Id.ToString("B"), ex);
            }
        }

        if (failures.Count > 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, failures));

        store.Delete();
        Trace("JournalReconciled", $"Recovery journal cleared. Enabled by this run: {enabledCount}. Already enabled: {reconciledCount}.");
        report(new(Status.Ready, enabledCount > 0
            ? $"Verified {enabledCount} adapter(s) enabled. Windows may take a moment to reconnect."
            : reconciledCount > 0 ? "Adapter already enabled; journal reconciled. No adapter was enabled by this operation."
            : "Journal reconciled. No adapter enable was needed."));
    }, "Restore");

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

    private void Flush()
    {
        // This runs on the worker. A stalled log volume must not deadlock local recovery.
        if (log is not null && !log.FlushAsync().Wait(TimeSpan.FromSeconds(2)))
            Trace("LogFlushTimeout", "File logging did not flush before the deadline. The live log remains available.",
                severity: Severity.Warn);
    }

    private void Trace(string step, string message, string? detail = null, Exception? error = null,
        Severity severity = Severity.Info) =>
        log?.Record(error is null ? severity : Severity.Error, "Guard", step, message, detail, error);

    private async Task Run(Action action, string operation)
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
        {
            Trace("TriggerIgnored", "Another operation is in progress.", severity: Severity.Warn);
            return;
        }
        try
        {
            await Task.Run(() =>
            {
                if (log is not null)
                    log.Operation ??= Guid.NewGuid();
                try { action(); }
                catch (Exception ex)
                {
                    Trace(operation + "Failed", operation == "Disconnect"
                        ? "Operation stopped. Review the failing stage and recover any affected adapter."
                        : "Recovery stopped. Review the adapter details and retry if needed.", error: ex);
                    report(new(Status.AttentionRequired, $"{operation}: {ex.Message}"));
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref busy, 0);
        }
    }
}
