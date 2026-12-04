namespace CMMGuard.Core;

public static class Activation
{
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
}
