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

    public IGameTarget? Find(string imagePath)
    {
        // Retry enumeration once if the process exited between discovery and OpenProcess.
        for (var pass = 0; pass < 2; pass++)
        {
            var processes = Process.GetProcessesByName("GTA5");
            try
            {
                log.Record(Severity.Info, "Game", "ProcessLookupReturned", $"Lookup found {processes.Length} GTA5 process(es).",
                    string.Join(", ", processes.Select(p => $"GTA5.exe PID {p.Id}")));
                if (processes.Length == 0)
                    return null;
                if (processes.Length != 1)
                    throw new InvalidOperationException("Multiple GTA5 processes are running. No process was selected.");

                var pid = processes[0].Id;
                var handle = OpenProcess(0x00101000, false, pid); // Synchronize and query limited information.
                if (handle.IsInvalid)
                {
                    var error = Marshal.GetLastWin32Error();
                    handle.Dispose();
                    if (error == 87 && pass == 0) // ERROR_INVALID_PARAMETER: process may have exited.
                        continue;
                    throw new Win32Exception(error, "Could not open GTA5.exe to verify its identity.");
                }

                var keep = false;
                try
                {
                    if (Observe(handle, 0) == GameState.Exited)
                        continue;
                    var actual = new StringBuilder(32768);
                    var length = actual.Capacity;
                    if (!QueryFullProcessImageName(handle, 0, actual, ref length))
                    {
                        var error = Marshal.GetLastWin32Error();
                        if (Observe(handle, 0) == GameState.Exited)
                            continue;
                        throw new Win32Exception(error, "Could not verify the GTA5.exe image path.");
                    }
                    var fullPath = Path.GetFullPath(actual.ToString());
                    if (!string.Equals(Path.GetFileName(fullPath), "GTA5.exe", StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(fullPath, Path.GetFullPath(imagePath), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The running process does not match your selected GTA5.exe.");

                    keep = true;
                    return new Target(pid, handle, log);
                }
                finally
                {
                    if (!keep)
                        handle.Dispose();
                }
            }
            finally
            {
                foreach (var process in processes)
                    process.Dispose();
            }
        }

        throw new InvalidOperationException("The GTA5.exe process changed during verification. Try again.");
    }

    private sealed class Target(int pid, SafeProcessHandle verified, EventLog log) : IGameTarget
    {
        public GameState Observe() => WindowsGame.Observe(verified, 0);

        public void Terminate()
        {
            using var handle = OpenProcess(0x0001, false, pid); // PROCESS_TERMINATE
            if (handle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not open GTA5.exe with termination permission.");
            if (!CompareObjectHandles(verified, handle))
                throw new InvalidOperationException("Windows could not confirm the termination handle refers to the verified process.");

            if (Observe() == GameState.Exited)
                return;
            log.Record(Severity.Info, "Game", "GameKillRequested", "Calling TerminateProcess on the verified process.",
                $"PID {pid}");
            if (!TerminateProcess(handle, 1))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows refused to close GTA5.exe.");
            log.Record(Severity.Info, "Game", "GameKillApiReturned", "TerminateProcess succeeded; waiting for process exit.");
            if (WindowsGame.Observe(verified, 5000) == GameState.Running)
                throw new TimeoutException("Windows did not confirm GTA5.exe exit within five seconds.");
        }

        public void Dispose() => verified.Dispose();
    }

    private static GameState Observe(SafeProcessHandle handle, uint timeout)
    {
        var wait = WaitForSingleObject(handle, timeout);
        return wait switch
        {
            0 => GameState.Exited,
            258 => GameState.Running, // WAIT_TIMEOUT
            uint.MaxValue => throw new Win32Exception(Marshal.GetLastWin32Error(), "WaitForSingleObject failed while checking GTA5.exe."),
            _ => throw new InvalidOperationException($"Unexpected process wait result 0x{wait:X8}.")
        };
    }

    [DllImport("kernelbase.dll", ExactSpelling = true)]
    private static extern bool CompareObjectHandles(SafeProcessHandle first, SafeProcessHandle second);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int id);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle handle, uint flags, StringBuilder path, ref int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(SafeProcessHandle handle, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
}
