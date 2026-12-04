using System.Runtime.InteropServices;
using System.Windows.Input;

namespace CMMGuard.Windows;

internal sealed class GlobalHotkey(nint window) : IDisposable
{
    internal const int Message = 0x0312;
    internal const int Id = 0x4201;
    private bool registered;

    public bool Apply(Settings settings)
    {
        if (registered)
        {
            if (!UnregisterHotKey(window, Id))
                throw new InvalidOperationException("Windows could not release the registered hotkey.");
            registered = false;
        }
        if ((!settings.Ctrl && !settings.Alt && !settings.Shift) ||
            !SupportedKeys.Contains(settings.Key) || !Enum.TryParse<Key>(settings.Key, out var key))
            return false;

        var modifiers = 0x4000u; // MOD_NOREPEAT
        if (settings.Alt) modifiers |= 1;
        if (settings.Ctrl) modifiers |= 2;
        if (settings.Shift) modifiers |= 4;
        registered = RegisterHotKey(window, Id, modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
        return registered;
    }

    public static string[] SupportedKeys { get; } = Enum.GetNames<Key>()
        .Where(k => k == nameof(Key.OemPlus) || k.Length == 1 && char.IsAsciiLetter(k[0]) ||
            k.Length == 2 && k[0] == 'D' && char.IsAsciiDigit(k[1]) ||
            k.StartsWith('F') && int.TryParse(k.AsSpan(1), out var number) && number is >= 1 and <= 11)
        .ToArray();

    public void Dispose()
    {
        if (registered)
            UnregisterHotKey(window, Id);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint window, int id);
}
