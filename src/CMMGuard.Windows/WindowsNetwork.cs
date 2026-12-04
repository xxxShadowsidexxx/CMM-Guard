using Stopwatch = System.Diagnostics.Stopwatch;
using System.Globalization;
using System.Management;
using CMMGuard.Core;

namespace CMMGuard.Windows;

internal sealed class WindowsNetwork(EventLog log) : INetwork
{
    private const string Standard = @"root\StandardCimv2";
    private const string Legacy = @"root\CIMV2";
    private const string RouteQuery =
        "SELECT InterfaceIndex, DestinationPrefix FROM MSFT_NetRoute WHERE DestinationPrefix = '0.0.0.0/0' " +
        "OR DestinationPrefix = '::/0' OR DestinationPrefix = '0.0.0.0/1' OR DestinationPrefix = '128.0.0.0/1' " +
        "OR DestinationPrefix = '::/1' OR DestinationPrefix = '8000::/1'";

    public NetworkSnapshot Snapshot()
    {
        var routes = Query(Standard, "MSFT_NetRoute", RouteQuery,
            row => new Route(Number(row, "InterfaceIndex"), (string)row["DestinationPrefix"]));
        var routed = routes.Select(r => r.Index).ToHashSet();
        var adapters = Query(Standard, "MSFT_NetAdapter",
            "SELECT InterfaceGuid, InterfaceIndex, InterfaceDescription, InterfaceAdminStatus FROM MSFT_NetAdapter",
            row =>
            {
                var id = Guid.TryParse(row["InterfaceGuid"] as string, out var guid) ? guid : Guid.Empty;
                var index = Number(row, "InterfaceIndex");
                var name = row["InterfaceDescription"] as string ?? $"Interface {index}";
                var admin = row["InterfaceAdminStatus"];
                if (!routed.Contains(index))
                    return new Adapter(id, index, name, admin is not null && Number(row, "InterfaceAdminStatus") == 1);
                var state = Read(id);
                if (state.Index != index)
                    throw new InvalidOperationException("The adapter index changed during route discovery. Refresh and retry.");
                return state with { Name = name };
            });

        log.Record(Severity.Debug, "Network", "Inventory", $"Read {adapters.Count} adapters and {routes.Count} default/split-default routes.",
            string.Join(Environment.NewLine, adapters.Select(a => $"{a.Index} {a.Id:B} {a.Name} AdminEnabled={a.Enabled}")
                .Concat(routes.Select(r => $"{r.Index} {r.Destination}"))));
        return new(adapters, routes);
    }

    public Adapter Read(Guid id) => InterfaceState.Read(id, log);

    public void SetEnabled(Guid id, bool enabled)
    {
        var method = enabled ? "Enable" : "Disable";
        using var target = BindLegacyAdapter(id, method);

        log.Record(Severity.Info, "WMI", "InvokeMethod", $"Calling Win32_NetworkAdapter.{method}().", id.ToString("B"));
        var elapsed = Stopwatch.StartNew();
        try
        {
            // The documented parameterless method returns a WMI object with a ReturnValue property.
            using var output = target.InvokeMethod(method, null, (InvokeMethodOptions?)null);
            var result = output?["ReturnValue"];
            if (!TryCode(result, out var code))
                throw new InvalidOperationException($"Win32_NetworkAdapter.{method} returned an invalid status ({result?.GetType().Name ?? "missing"}).");
            log.Record(code == 0 ? Severity.Info : Severity.Error, "WMI", "ProviderReturned",
                $"Win32_NetworkAdapter.{method} returned provider code {code} (0x{code:X8}).");
            if (code != 0)
                throw new InvalidOperationException($"Win32_NetworkAdapter.{method} returned code {code}. Check Windows permissions and adapter support.");
            if (elapsed.Elapsed >= TimeSpan.FromSeconds(15))
                throw new TimeoutException($"Win32_NetworkAdapter.{method} returned after its verification deadline.");
        }
        catch (Exception ex)
        {
            Failure("InvokeMethodFailed", $"Win32_NetworkAdapter.{method} invocation or result handling failed.", ex);
            throw new InvalidOperationException($"Windows WMI {method} failed. Review Event Log for the provider result.", ex);
        }
    }

    internal void CheckBinding(Guid id)
    {
        using var target = BindLegacyAdapter(id, "adapter diagnostics");
    }

    private ManagementObject BindLegacyAdapter(Guid id, string method)
    {
        ManagementObject? target = null;
        try
        {
            var matches = Query(Legacy, "Win32_NetworkAdapter",
                $"SELECT DeviceID FROM Win32_NetworkAdapter WHERE GUID = '{id:B}'", row => row["DeviceID"] as string);
            if (matches.Count != 1 || !uint.TryParse(matches[0], NumberStyles.None, CultureInfo.InvariantCulture, out _))
                throw new InvalidOperationException("WMI did not return one numeric DeviceID for the selected GUID.");

            var scope = new ManagementScope(Legacy);
            var path = new ManagementPath($"Win32_NetworkAdapter.DeviceID=\"{matches[0]}\"");
            target = new ManagementObject(scope, path, null);
            log.Record(Severity.Debug, "WMI", "BindRequested", $"Binding the keyed Win32_NetworkAdapter before {method}.", path.Path);
            target.Get();
            if (!Guid.TryParse(target["GUID"] as string, out var bound) || bound != id)
                throw new InvalidOperationException("The Win32_NetworkAdapter instance GUID changed before invocation.");
            log.Record(Severity.Debug, "WMI", "BindVerified", "The bound instance GUID matches the selected adapter.", id.ToString("B"));
            return target;
        }
        catch (Exception ex)
        {
            target?.Dispose();
            Failure("BindFailed", "Win32_NetworkAdapter lookup or binding failed before invocation.", ex);
            throw new AdapterRequestNotSentException($"Could not bind the selected adapter for WMI {method}. Review diagnostics.", ex);
        }
    }

    private IReadOnlyList<T> Query<T>(string scope, string name, string wql, Func<ManagementObject, T> convert)
    {
        var stage = "Query";
        try
        {
            log.Record(Severity.Debug, "WMI", "QueryRequested", $"Querying {scope} {name}.", wql);
            using var search = new ManagementObjectSearcher(scope, wql, new EnumerationOptions
            {
                Timeout = TimeSpan.FromSeconds(10),
                ReturnImmediately = true,
                Rewindable = false
            });
            using var rows = search.Get();
            var results = new List<T>();
            stage = "Enumerate";
            foreach (ManagementObject row in rows)
            {
                using (row)
                {
                    stage = "ReadProperties";
                    results.Add(convert(row));
                    stage = "Enumerate";
                }
            }

            log.Record(Severity.Debug, "WMI", "QueryReturned", $"{name} returned {results.Count} records.");
            return results;
        }
        catch (Exception ex)
        {
            Failure(stage + "Failed", $"{scope} {name}: {stage} failed.", ex);
            throw;
        }
    }

    private void Failure(string step, string message, Exception error)
    {
        if (error is ManagementException management)
            message += $" WMI status {management.ErrorCode} (0x{(int)management.ErrorCode:X8}).";
        log.Record(Severity.Error, "WMI", step, message, error: error);
    }

    private static uint Number(ManagementObject row, string property) =>
        TryCode(row[property], out var value) ? value : throw new InvalidOperationException($"Invalid WMI property {property}.");

    private static bool TryCode(object? value, out uint code)
    {
        switch (value)
        {
            case uint unsigned: code = unsigned; return true;
            case int signed when signed >= 0: code = (uint)signed; return true;
            case ushort small: code = small; return true;
            default: code = 0; return false;
        }
    }
}
