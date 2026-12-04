using System.Diagnostics;
using System.Management;
using CMMGuard.Core;

namespace CMMGuard.Windows;

internal sealed class WindowsNetwork : INetwork
{
    private const string Standard = @"root\StandardCimv2";
    private const string Legacy = @"root\CIMV2";

    public NetworkSnapshot Snapshot() => new(ReadAdapters(), Query(Standard,
        "SELECT InterfaceIndex, DestinationPrefix FROM MSFT_NetRoute WHERE DestinationPrefix = '0.0.0.0/0' " +
        "OR DestinationPrefix = '::/0' OR DestinationPrefix = '0.0.0.0/1' OR DestinationPrefix = '128.0.0.0/1' " +
        "OR DestinationPrefix = '::/1' OR DestinationPrefix = '8000::/1'",
        row => new Route(Convert.ToUInt32(row["InterfaceIndex"]), (string)row["DestinationPrefix"])));

    public Adapter Read(Guid id) => ReadAdapters().SingleOrDefault(a => a.Id == id)
        ?? throw new InvalidOperationException($"Interface {id:B} is unavailable. Reconnect it and retry.");

    public void SetEnabled(Guid id, bool enabled)
    {
        var query = $"SELECT GUID FROM Win32_NetworkAdapter WHERE GUID = '{id:B}'";
        var paths = Query(Legacy, query, row => row.Path.Path);
        if (paths.Count != 1)
            throw new InvalidOperationException($"Windows did not identify one controllable adapter for {id:B}.");

        using var adapter = new ManagementObject(paths[0]);
        var method = enabled ? "Enable" : "Disable";
        // System.Management cannot cancel a synchronous provider call. Keep the
        // transaction locked until it returns, then refuse to proceed if it ran late.
        var elapsed = Stopwatch.StartNew();
        using var result = adapter.InvokeMethod(method, null, (InvokeMethodOptions?)null);
        if (elapsed.Elapsed > TimeSpan.FromSeconds(15))
            throw new TimeoutException($"Windows took too long to {method.ToLowerInvariant()} {id:B}. Review its state before recovery.");
        if (result?["ReturnValue"] is not uint code || code != 0)
            throw new InvalidOperationException($"Windows could not {method.ToLowerInvariant()} {id:B} " +
                $"(WMI result {result?["ReturnValue"] ?? "missing"}).");

        while (elapsed.Elapsed < TimeSpan.FromSeconds(15))
        {
            var observed = Read(id);
            if (observed.Enabled == enabled && elapsed.Elapsed < TimeSpan.FromSeconds(15))
                return;
            Thread.Sleep(250);
        }

        throw new TimeoutException($"Windows did not confirm the requested state for {id:B}.");
    }

    private static IReadOnlyList<Adapter> ReadAdapters() => Query(Standard,
        "SELECT InterfaceGuid, InterfaceIndex, InterfaceDescription, InterfaceAdminStatus FROM MSFT_NetAdapter",
        row =>
        {
            var id = Guid.TryParse(row["InterfaceGuid"] as string, out var guid) ? guid : Guid.Empty;
            var index = Convert.ToUInt32(row["InterfaceIndex"]);
            var description = (string)row["InterfaceDescription"];
            var enabled = Convert.ToUInt32(row["InterfaceAdminStatus"]) switch
            {
                1 => true,
                2 => false,
                _ => throw new InvalidOperationException($"Unknown administrative state for {description}.")
            };
            return new Adapter(id, index, description, enabled);
        });

    private static IReadOnlyList<T> Query<T>(string scope, string wql, Func<ManagementObject, T> convert)
    {
        using var search = new ManagementObjectSearcher(scope, wql, new EnumerationOptions
        {
            Timeout = TimeSpan.FromSeconds(10),
            ReturnImmediately = true,
            Rewindable = false
        });
        using var rows = search.Get();
        var results = new List<T>();
        foreach (ManagementObject row in rows)
        {
            using (row)
                results.Add(convert(row));
        }
        return results;
    }
}
