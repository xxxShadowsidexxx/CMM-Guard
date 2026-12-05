using System.ComponentModel;
using Process = System.Diagnostics.Process;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using CMMGuard.Core;
using Microsoft.Win32.SafeHandles;

namespace CMMGuard.Windows;

internal sealed class WindowsGame(EventLog log) : IGame
{
    public static string Describe()
    {
        var processes = Process.GetProcessesByName("GTA5");
        try
        {
            return processes.Length switch
            {
                0 => "GTA5.exe is not running",
                1 => "One GTA5 process found",
                _ => $"Multiple GTA5 processes found ({processes.Length})"
            };
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    /// <summary>Image path of the single running GTA5 process, or null when none or several run.</summary>
    public static string? RunningImagePath()
    {
        var processes = Process.GetProcessesByName("GTA5");
        try
        {
            if (processes.Length != 1)
                return null;
            using var handle = OpenProcess(0x00001000, false, processes[0].Id); // Query limited information only.
            if (handle.IsInvalid)
                return null;
            var path = new StringBuilder(32768);
            var length = path.Capacity;
            return QueryFullProcessImageName(handle, 0, path, ref length) ? path.ToString() : null;
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    public GameResult Close(string imagePath)
    {
        var processes = Process.GetProcessesByName("GTA5");
        try
        {
            log.Record(Severity.Info, "Game", "ProcessLookupReturned", $"Lookup found {processes.Length} GTA5 process(es).",
                string.Join(", ", processes.Select(p => $"GTA5.exe PID {p.Id}")));
            if (processes.Length == 0)
                return GameResult.Missing;
            if (processes.Length > 1)
                throw new InvalidOperationException("Multiple GTA5 processes are running. No process was closed.");

            var process = processes[0];
            log.Record(Severity.Debug, "Game", "OpenProcess", "Calling OpenProcess for the unique GTA5.exe process.",
                $"PID {process.Id}");
            using var handle = OpenProcess(0x00101001, false, process.Id); // Synchronize, query limited information, terminate.
            if (handle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not open GTA5.exe. Check Windows permissions.");

            var actual = new StringBuilder(32768);
            var length = actual.Capacity;
            log.Record(Severity.Debug, "Game", "PathVerification", "Calling QueryFullProcessImageName on the opened handle.");
            if (!QueryFullProcessImageName(handle, 0, actual, ref length))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not verify the GTA5.exe image path.");
            var fullPath = Path.GetFullPath(actual.ToString());
            if (!string.Equals(Path.GetFileName(fullPath), "GTA5.exe", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(fullPath, Path.GetFullPath(imagePath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The running process does not match your selected GTA5.exe.");

            log.Record(Severity.Info, "Game", "PathVerified", "The full process image path matches the configuration.");
            log.Record(Severity.Info, "Game", "GameKillRequested", "Calling TerminateProcess on the verified handle.",
                $"PID {process.Id}");
            if (!TerminateProcess(handle, 1))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows refused to close GTA5.exe.");
            log.Record(Severity.Info, "Game", "GameKillApiReturned", "TerminateProcess succeeded; waiting for process exit.");
            var wait = WaitForSingleObject(handle, 5000);
            if (wait == uint.MaxValue)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "WaitForSingleObject failed while checking GTA5.exe exit.");
            if (wait != 0)
                throw new TimeoutException($"WaitForSingleObject returned 0x{wait:X8}; GTA5.exe exit was not confirmed.");
            return GameResult.Closed;
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int id);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle handle, uint flags, StringBuilder path, ref int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(SafeProcessHandle handle, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
}
