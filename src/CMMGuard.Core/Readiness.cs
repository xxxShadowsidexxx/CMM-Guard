namespace CMMGuard.Core;

public sealed record Readiness(Status Status, string Message)
{
    public static Readiness Evaluate(bool pendingRecovery, bool available, bool testing, bool registered,
        bool gameConfigured, bool routesVerified, bool routesReviewed)
    {
        if (pendingRecovery) return new(Status.RecoveryRequired, "A recovery journal needs attention.");
        if (!available) return new(Status.Error, "CMM Guard could not complete startup.");
        if (testing) return new(Status.NotReady, "Hotkey test running. No adapters or game processes will be changed.");
        if (!registered) return new(Status.NotReady, "Choose an available hotkey in Setup.");
        if (!gameConfigured) return new(Status.NotReady, "Select an existing GTA5.exe in Setup.");
        if (!routesVerified) return new(Status.NotReady, "Waiting for Windows to verify the current routing adapters.");
        if (!routesReviewed) return new(Status.NotReady, "Review and select every current routing adapter in Setup.");
        return new(Status.Ready, "CMM Guard is ready. Press the hotkey while GTA5.exe is running.");
    }
}

public sealed record HotkeyUpdate(bool Saved, bool Registered, Exception? Error, Exception? RollbackError)
{
    public static HotkeyUpdate Apply<T>(T previous, T candidate, Action<T> register, Action<T> save)
    {
        try
        {
            register(candidate);
            save(candidate);
            return new(true, true, null, null);
        }
        catch (Exception error)
        {
            try
            {
                register(previous);
                return new(false, true, error, null);
            }
            catch (Exception rollback)
            {
                return new(false, false, error, rollback);
            }
        }
    }
}
