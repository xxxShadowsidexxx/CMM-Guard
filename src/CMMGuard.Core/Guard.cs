namespace CMMGuard.Core;

public enum Status { Ready, Disconnecting, ClosingGta, Offline, AttentionRequired, Restoring }
public sealed record Report(Status Status, string Message);

public sealed class Guard(INetwork network, IGame game, IJournal store, Action<Report> report)
{
    private int busy;

    public Task DisconnectAsync(IReadOnlyCollection<Guid> reviewed, string imagePath) => Run(() =>
    {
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

        var journal = new Journal(Guid.NewGuid(), DateTimeOffset.UtcNow,
            candidates.Select(a => new Entry(a.Id, a.Name, a.Enabled, Step.Planned)).ToArray());
        store.Save(journal);
        report(new(Status.Disconnecting, $"Recovery journal saved ({journal.Id})."));

        for (var index = 0; index < journal.Entries.Length; index++)
        {
            var entry = journal.Entries[index];
            if (!network.Read(entry.Id).Enabled)
                throw new InvalidOperationException($"{entry.Name} changed state before the app could disable it.");
            Update(journal, index, Step.Attempting);
            network.SetEnabled(entry.Id, false);
            if (network.Read(entry.Id).Enabled)
                throw new InvalidOperationException($"Windows did not confirm disabling {entry.Name}.");
            Update(journal, index, Step.Disabled);
            report(new(Status.Disconnecting, $"Disabled {entry.Name}."));
        }

        if (journal.Entries.Any(e => network.Read(e.Id).Enabled) || network.Snapshot().Candidates().Count != 0)
            throw new InvalidOperationException("A routing adapter is still enabled. GTA was left running.");

        report(new(Status.ClosingGta, "Network disconnection verified. Checking GTA5.exe."));
        var result = game.Close(imagePath);
        report(new(Status.Offline, result == GameResult.Closed
            ? "GTA5.exe closed. Select Enable Network when ready."
            : "GTA5.exe was not running. Select Enable Network when ready."));
    });

    public Task RestoreAsync(IReadOnlySet<Guid> approvedUncertain) => Run(() =>
    {
        var journal = store.Load();
        if (journal is null)
        {
            report(new(Status.Ready, "There are no recorded network changes to restore."));
            return;
        }

        report(new(Status.Restoring, "Restoring adapters from the recovery journal."));
        var failures = new List<string>();
        for (var index = journal.Entries.Length - 1; index >= 0; index--)
        {
            var entry = journal.Entries[index];
            if (entry.Step is Step.Planned or Step.Restored)
                continue;
            try
            {
                if (!network.Read(entry.Id).Enabled)
                {
                    if (entry.Step == Step.Attempting && !approvedUncertain.Contains(entry.Id))
                        throw new InvalidOperationException("Disable outcome is uncertain. Review and explicitly approve this adapter.");
                    network.SetEnabled(entry.Id, true);
                    if (!network.Read(entry.Id).Enabled)
                        throw new InvalidOperationException("Windows did not confirm enabling the adapter.");
                }
                Update(journal, index, Step.Restored);
                report(new(Status.Restoring, $"Enabled state verified for {entry.Name}."));
            }
            catch (Exception ex)
            {
                failures.Add($"{entry.Name}: {ex.Message}");
            }
        }

        if (failures.Count > 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, failures));

        store.Delete();
        report(new(Status.Ready, "Recovery complete. Windows may take a moment to reconnect."));
    });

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
            await Task.Run(action).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            report(new(Status.AttentionRequired, ex.Message));
        }
        finally
        {
            Volatile.Write(ref busy, 0);
        }
    }
}
