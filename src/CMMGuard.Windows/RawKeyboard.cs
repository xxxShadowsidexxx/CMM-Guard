using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Input;
using CMMGuard.Core;

namespace CMMGuard.Windows;

/// <summary>
/// Fallback for games that suppress RegisterHotKey while focused (Raw Input with RIDEV_NOHOTKEYS).
/// When monitoring the configured shortcut, the window registers for keyboard Raw Input with RIDEV_INPUTSINK, a documented,
/// passive API: it cannot block, delay or change input for other applications. Each event is compared
/// with the one configured chord and then discarded; key data is never stored or logged.
/// </summary>
internal sealed class RawKeyboard(nint window, EventLog log) : IDisposable
{
    internal const int Message = 0x00FF; // WM_INPUT
    private const uint InputSink = 0x00000100; // RIDEV_INPUTSINK
    private const uint Remove = 0x00000001; // RIDEV_REMOVE
    private const uint RidInput = 0x10000003; // RID_INPUT
    private const uint TypeKeyboard = 1; // RIM_TYPEKEYBOARD
    private const ushort KeyBreak = 1; // RI_KEY_BREAK
    private static readonly uint HeaderSize = (uint)Marshal.SizeOf<RawInputHeader>();

    private ChordDetector? detector;

    public bool Active => detector is not null;

    public void Start(Settings settings)
    {
        Stop();
        if (!Enum.TryParse<Key>(settings.Key, out var key))
            throw new InvalidOperationException("The configured hotkey key is not supported.");
        Register(new RawInputDevice { UsagePage = 1, Usage = 6, Flags = InputSink, Target = window },
            "RegisterRawInputDevices failed; only RegisterHotKey is active.");
        var virtualKey = KeyInterop.VirtualKeyFromKey(key);
        detector = new((uint)virtualKey, settings.Ctrl, settings.Alt, settings.Shift, IsDown(virtualKey));
        log.Record(Severity.Info, "Hotkey", "RawInputStarted",
            "Background hotkey fallback enabled (passive Raw Input; keystrokes are not stored).");
    }

    public void Stop()
    {
        if (detector is null)
            return;
        detector = null;
        try
        {
            Register(new RawInputDevice { UsagePage = 1, Usage = 6, Flags = Remove, Target = 0 },
                "RegisterRawInputDevices could not remove the keyboard registration.");
            log.Record(Severity.Info, "Hotkey", "RawInputStopped", "Background hotkey fallback disabled.");
        }
        catch (Exception ex)
        {
            log.Record(Severity.Warn, "Hotkey", "RawInputStopFailed", "Background hotkey fallback could not be removed.", error: ex);
        }
    }

    /// <summary>Returns true once per physical press of the configured chord.</summary>
    public bool Matches(nint rawInputHandle)
    {
        if (detector is null)
            return false;
        uint size = 0;
        if (GetRawInputData(rawInputHandle, RidInput, 0, ref size, HeaderSize) != 0 || size < HeaderSize + 8)
            return false;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(rawInputHandle, RidInput, buffer, ref size, HeaderSize) != size)
                return false;
            if ((uint)Marshal.ReadInt32(buffer) != TypeKeyboard)
                return false;
            // RAWKEYBOARD follows the header: MakeCode, Flags, Reserved, VKey (all USHORT).
            var flags = (ushort)Marshal.ReadInt16(buffer, (int)HeaderSize + 2);
            var virtualKey = (ushort)Marshal.ReadInt16(buffer, (int)HeaderSize + 6);
            if (virtualKey is 0 or 0xFF)
                return false;
            return detector.Process(virtualKey, (flags & KeyBreak) != 0,
                IsDown(0x11), IsDown(0x12), IsDown(0x10)); // VK_CONTROL, VK_MENU, VK_SHIFT
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose() => Stop();

    private static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    private static void Register(RawInputDevice device, string failure)
    {
        if (!RegisterRawInputDevices([device], 1, (uint)Marshal.SizeOf<RawInputDevice>()))
            throw new Win32Exception(Marshal.GetLastWin32Error(), failure);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type;
        public uint Size;
        public nint Device;
        public nint WParam;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(nint rawInput, uint command, nint data, ref uint size, uint headerSize);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
