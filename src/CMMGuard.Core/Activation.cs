namespace CMMGuard.Core;

public static class Activation
{
    /// <summary>Two activations closer than this are one physical press seen through both input paths.</summary>
    public const long DuplicateWindowMilliseconds = 750;

    // WM_HOTKEY encodes modifiers in the low word and the virtual key in the high word.
    public static bool MatchesHotkey(uint registeredChord, uint deliveredChord) =>
        registeredChord == (deliveredChord & 0xFFFF000FU);

    public static string? BlockReason(bool registered, bool armed, bool busy, bool recovery, bool available)
    {
        if (!registered) return "The hotkey is not registered.";
        if (busy) return "Another operation is in progress.";
        if (recovery) return "Network recovery is pending.";
        if (!available) return "The application is unavailable.";
        if (!armed) return "The application is disarmed.";
        return null;
    }

    public static bool IsDuplicate(long? previousMilliseconds, long nowMilliseconds) =>
        previousMilliseconds is { } previous && nowMilliseconds - previous is >= 0 and < DuplicateWindowMilliseconds;
}

/// <summary>
/// Recognises one configured chord in a stream of raw keyboard events. It keeps no history beyond
/// whether the configured key is currently held, so auto-repeat fires once per physical press.
/// Modifiers must match exactly, like RegisterHotKey.
/// </summary>
public sealed class ChordDetector(uint virtualKey, bool ctrl, bool alt, bool shift)
{
    private bool held;

    public bool Process(uint key, bool keyUp, bool ctrlDown, bool altDown, bool shiftDown)
    {
        if (key != virtualKey)
            return false;
        if (keyUp)
        {
            held = false;
            return false;
        }
        if (held)
            return false;
        held = true;
        return ctrlDown == ctrl && altDown == alt && shiftDown == shift;
    }
}
