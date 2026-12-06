namespace CMMGuard.Core;

internal enum RecoveryChoice { Automatic, RestoreNow, Pause }

internal sealed class RecoveryCountdown(TimeProvider clock, long startedAt)
{
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(10);
    private readonly TaskCompletionSource<RecoveryChoice> choice =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool Request(RecoveryChoice request) => choice.TrySetResult(request);

    public async Task<RecoveryChoice> WaitAsync(Action<int> show)
    {
        using var wake = new CancellationTokenSource();
        while (!choice.Task.IsCompleted)
        {
            var remaining = Duration - clock.GetElapsedTime(startedAt);
            if (remaining <= TimeSpan.Zero)
            {
                Request(RecoveryChoice.Automatic);
                break;
            }

            var seconds = (int)Math.Ceiling(remaining.TotalSeconds);
            var untilNextSecond = remaining - TimeSpan.FromSeconds(seconds - 1);
            // Do not schedule a fresh one-second delay if rendering or scheduling fell behind.
            var delay = Task.Delay(untilNextSecond, clock, wake.Token);
            show(seconds);
            if (await Task.WhenAny(choice.Task, delay).ConfigureAwait(false) == choice.Task)
                wake.Cancel();
        }

        var decision = await choice.Task.ConfigureAwait(false);
        if (decision == RecoveryChoice.Automatic)
            show(0);
        return decision;
    }
}
