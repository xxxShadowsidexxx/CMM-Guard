using CMMGuard.Core;
using CMMGuard.Windows;

if (!OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("The read-only WMI/IP Helper probe requires Windows.");

var directory = Directory.CreateTempSubdirectory("CMMGuard-probe-");
try
{
    await using var log = new EventLog(() => directory.FullName);
    try
    {
        var network = new WindowsNetwork(log);
        var candidates = network.Snapshot().Candidates();
        if (candidates.Count == 0)
            throw new InvalidOperationException("This probe requires at least one enabled default-route adapter.");

        var bound = 0;
        foreach (var adapter in candidates)
        {
            var state = network.Read(adapter.Id);
            if (!state.Enabled || state.Index != adapter.Index)
                throw new InvalidOperationException("Independent IP Helper state did not match the discovered route adapter.");
            try
            {
                network.CheckBinding(adapter.Id);
                bound++;
            }
            catch (AdapterRequestNotSentException) { }
        }
        if (bound == 0)
            throw new InvalidOperationException("The probe could not bind any routing adapter via its Win32_NetworkAdapter key.");

        Console.WriteLine($"Read-only IP Helper/WMI probe passed: {candidates.Count} verified routing adapter(s), {bound} keyed WMI binding(s).");
    }
    catch
    {
        Console.Error.WriteLine(EventLog.Render(log.Snapshot(), redacted: true));
        throw;
    }
}
finally
{
    directory.Delete(recursive: true);
}
