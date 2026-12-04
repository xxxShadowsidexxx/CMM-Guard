using System.ComponentModel;
using System.Runtime.InteropServices;
using CMMGuard.Core;
using System.Windows.Input;

namespace CMMGuard.Windows;

internal sealed class GlobalHotkey(nint window, EventLog log) : IDisposable
{
    internal const int Message = 0x0312;
    internal const int Id = 0x4201;
    private bool registered;
    private uint registeredChord;

    public bool Apply(Settings settings)
    {
        if (registered)
        {
            if (!UnregisterHotKey(window, Id))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "UnregisterHotKey failed.");
            registered = false;
        }
        if ((!settings.Ctrl && !settings.Alt && !settings.Shift) ||
            !SupportedKeys.Contains(settings.Key) || !Enum.TryParse<Key>(settings.Key, out var key))
        {
            log.Record(Severity.Warn, "Hotkey", "InvalidShortcut", "Choose a supported key and at least one modifier.");
            return false;
        }

        var modifiers = 0x4000u; // MOD_NOREPEAT
        if (settings.Alt) modifiers |= 1;
        if (settings.Ctrl) modifiers |= 2;
        if (settings.Shift) modifiers |= 4;
        var virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
        registered = RegisterHotKey(window, Id, modifiers, virtualKey);
        if (!registered)
        {
            var code = Marshal.GetLastWin32Error();
            throw new Win32Exception(code, "RegisterHotKey failed. Choose an available combination.");
        }
        registeredChord = (virtualKey << 16) | (modifiers & 0xFU);
        log.Record(Severity.Info, "Hotkey", "Registered", "RegisterHotKey succeeded.",
            $"Key {settings.Key}; modifiers 0x{modifiers:X}.");
        return true;
    }

    public bool Matches(nint lParam) => registered &&
        Activation.MatchesHotkey(registeredChord, unchecked((uint)lParam));

    public static string[] SupportedKeys { get; } = Enum.GetNames<Key>()
        .Where(k => k.Length == 1 && char.IsAsciiLetter(k[0]) ||
            k.Length == 2 && k[0] == 'D' && char.IsAsciiDigit(k[1]) ||
            k.StartsWith('F') && int.TryParse(k.AsSpan(1), out var number) && number is >= 1 and <= 11)
        .ToArray();

    public void Dispose()
    {
        if (!registered)
            return;
        if (!UnregisterHotKey(window, Id))
            log.Record(Severity.Warn, "Hotkey", "UnregisterFailed", "UnregisterHotKey failed during shutdown.",
                error: new Win32Exception(Marshal.GetLastWin32Error()));
        registered = false;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint window, int id);
}
