using System.ComponentModel;
using System.Runtime.InteropServices;
using CMMGuard.Core;

namespace CMMGuard.Windows;

internal static class InterfaceState
{
    internal static Adapter Read(Guid id, EventLog log)
    {
        log.Record(Severity.Debug, "IP Helper", "AdminStateRequested",
            "Calling ConvertInterfaceGuidToLuid and GetIfEntry2.", id.ToString("B"));
        var result = ConvertInterfaceGuidToLuid(in id, out var luid);
        if (result != 0)
            throw new Win32Exception((int)result, "ConvertInterfaceGuidToLuid failed. Reconnect the adapter or check its GUID.");
        var row = new MibIfRow2 { InterfaceLuid = luid };
        result = GetIfEntry2(ref row);
        if (result != 0)
            throw new Win32Exception((int)result, "GetIfEntry2 could not read the adapter.");
        if (row.InterfaceGuid != id || row.AdminStatus is not (1 or 2))
            throw new InvalidOperationException($"GetIfEntry2 returned mismatched identity or unknown administrative state ({row.AdminStatus}).");

        log.Record(Severity.Debug, "IP Helper", "AdminStateRead",
            $"GetIfEntry2 returned 0 and administrative state {(row.AdminStatus == 1 ? "enabled" : "disabled")}.",
            $"GUID {id:B}, interface {row.InterfaceIndex}, AdminStatus {row.AdminStatus}, OperStatus {row.OperStatus}");
        return new(id, row.InterfaceIndex, "", row.AdminStatus == 1);
    }

    // Windows SDK netioapi.h: MIB_IF_ROW2, with inline WCHAR and byte arrays.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct MibIfRow2
    {
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public Guid InterfaceGuid;
        public fixed char Alias[257];
        public fixed char Description[257];
        public uint PhysicalAddressLength;
        public fixed byte PhysicalAddress[32];
        public fixed byte PermanentPhysicalAddress[32];
        public uint Mtu;
        public uint Type;
        public uint TunnelType;
        public uint MediaType;
        public uint PhysicalMediumType;
        public uint AccessType;
        public uint DirectionType;
        public byte InterfaceAndOperStatusFlags;
        public uint OperStatus;
        public uint AdminStatus;
        public uint MediaConnectState;
        public Guid NetworkGuid;
        public uint ConnectionType;
        public fixed ulong LinkSpeedsAndCounters[20];
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint ConvertInterfaceGuidToLuid(in Guid interfaceGuid, out ulong interfaceLuid);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetIfEntry2(ref MibIfRow2 row);
}
