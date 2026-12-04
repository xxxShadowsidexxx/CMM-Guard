namespace CMMGuard.Core;

public enum Status { Ready, Disconnecting, ClosingGta, Offline, AttentionRequired, Restoring }

/// <summary>A step of an operation, reported so the user can see what succeeded.</summary>
public enum Stage { Routes, Journal, Adapters, Verify, Game, Restore, Cleanup }
public enum StageState { Running, Done, Skipped, Failed }

public sealed record Report(Status Status, string Message, Stage? Stage = null, StageState State = StageState.Running);

public sealed class Guard(INetwork network, IGame game, IJournal store, Action<Report> report)
{
    private int busy;
    private Stage? current;

    public Task DisconnectAsync(IReadOnlyCollection<Guid> reviewed, string imagePath) => Run(() =>
    {
        Begin(Stage.Routes, Status.Disconnecting, "Checking the recovery journal, GTA5.exe path and Windows default routes.");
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
        Done(Stage.Routes, Status.Disconnecting, $"{candidates.Count} routing adapter(s) match your review: " +
            string.Join(", ", candidates.Select(a => $"{a.Name} (interface {a.Index})")) + ".");

        Begin(Stage.Journal, Status.Disconnecting, "Saving the recovery journal before changing any adapter.");
        var journal = new Journal(Guid.NewGuid(), DateTimeOffset.UtcNow,
            candidates.Select(a => new Entry(a.Id, a.Name, a.Enabled, Step.Planned)).ToArray());
        store.Save(journal);
        Done(Stage.Journal, Status.Disconnecting, $"Recovery journal saved ({journal.Id}).");

        Begin(Stage.Adapters, Status.Disconnecting, $"Disabling {journal.Entries.Length} adapter(s).");
        for (var index = 0; index < journal.Entries.Length; index++)
        {
            var entry = journal.Entries[index];
            var position = $"{index + 1}/{journal.Entries.Length}";
            if (!network.Read(entry.Id).Enabled)
                throw new InvalidOperationException($"{entry.Name} changed state before the app could disable it.");
            Update(journal, index, Step.Attempting);
            report(new(Status.Disconnecting, $"Disabling {entry.Name} ({position}).", Stage.Adapters));
            network.SetEnabled(entry.Id, false);
            if (network.Read(entry.Id).Enabled)
                throw new InvalidOperationException($"Windows did not confirm disabling {entry.Name}.");
            Update(journal, index, Step.Disabled);
            report(new(Status.Disconnecting, $"Disabled {entry.Name}; Windows confirmed the state ({position}).", Stage.Adapters));
        }
        Done(Stage.Adapters, Status.Disconnecting, $"All {journal.Entries.Length} adapter(s) disabled.");

        Begin(Stage.Verify, Status.Disconnecting, "Re-reading adapter states and the routing table.");
        if (journal.Entries.Any(e => network.Read(e.Id).Enabled) || network.Snapshot().Candidates().Count != 0)
            throw new InvalidOperationException("A routing adapter is still enabled. GTA was left running.");
        Done(Stage.Verify, Status.Disconnecting, "Network disconnection verified: no enabled default route remains.");

        Begin(Stage.Game, Status.ClosingGta, $"Checking GTA5.exe ({imagePath}).");
        var result = game.Close(imagePath);
        if (result == GameResult.Closed)
            Done(Stage.Game, Status.ClosingGta, "GTA5.exe image path verified; the process was closed and its exit confirmed.");
        else
            Finish(Stage.Game, StageState.Skipped, Status.ClosingGta, "GTA5.exe was not running; nothing to close.");

        report(new(Status.Offline, result == GameResult.Closed
            ? "GTA5.exe closed. Select Enable Network when ready."
            : "GTA5.exe was not running. Select Enable Network when ready."));
    });

    public Task RestoreAsync(IReadOnlySet<Guid> approvedUncertain) => Run(() =>
    {
        Begin(Stage.Restore, Status.Restoring, "Reading the recovery journal.");
        var journal = store.Load();
        if (journal is null)
        {
            Finish(Stage.Restore, StageState.Skipped, Status.Restoring, "No recovery journal was found.");
            report(new(Status.Ready, "There are no recorded network changes to restore."));
            return;
        }

        report(new(Status.Restoring, $"Restoring adapters from the recovery journal ({journal.Id}, " +
            $"{journal.Entries.Length} entr{(journal.Entries.Length == 1 ? "y" : "ies")}).", Stage.Restore));
        var failures = new List<string>();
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
                if (!network.Read(entry.Id).Enabled)
                {
                    if (entry.Step == Step.Attempting && !approvedUncertain.Contains(entry.Id))
                        throw new InvalidOperationException("Disable outcome is uncertain. Review and explicitly approve this adapter.");
                    report(new(Status.Restoring, $"Enabling {entry.Name}.", Stage.Restore));
                    network.SetEnabled(entry.Id, true);
                    if (!network.Read(entry.Id).Enabled)
                        throw new InvalidOperationException("Windows did not confirm enabling the adapter.");
                    Update(journal, index, Step.Restored);
                    report(new(Status.Restoring, $"Enabled {entry.Name}; Windows confirmed the state.", Stage.Restore));
                }
                else
                {
                    Update(journal, index, Step.Restored);
                    report(new(Status.Restoring, $"{entry.Name} is already enabled; no change was needed.", Stage.Restore));
                }
            }
            catch (Exception ex)
            {
                failures.Add($"{entry.Name}: {ex.Message}");
                report(new(Status.Restoring, $"{entry.Name}: {ex.Message}", Stage.Restore, StageState.Failed));
            }
        }

        if (failures.Count > 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
        Done(Stage.Restore, Status.Restoring, "Every recorded adapter is enabled.");

        Begin(Stage.Cleanup, Status.Restoring, "Removing the recovery journal.");
        store.Delete();
        Done(Stage.Cleanup, Status.Restoring, "Recovery journal removed.");
        report(new(Status.Ready, "Recovery complete. Windows may take a moment to reconnect."));
    });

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

    private void Update(Journal journal, int index, Step step)
    {
        journal.Entries[index] = journal.Entries[index] with { Step = step };
        store.Save(journal);
    }

    private async Task Run(Action action)
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
            return;
        try
        {
            current = null;
            await Task.Run(action).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            report(new(Status.AttentionRequired, ex.Message, current, current is null ? StageState.Running : StageState.Failed));
        }
        finally
        {
            current = null;
            Volatile.Write(ref busy, 0);
        }
    }
}
