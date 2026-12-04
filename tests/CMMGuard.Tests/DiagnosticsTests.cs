using CMMGuard.Core;
using System.ComponentModel;

namespace CMMGuard.Tests;

public sealed class DiagnosticsTests
{
    [Fact]
    public async Task StartupStorageFailureKeepsLiveLoggingAvailable()
    {
        await using var log = new EventLog(() => throw new UnauthorizedAccessException("Protected directory is unavailable."));
        log.Record(Severity.Info, "App", "Startup", "Started.");
        await log.FlushAsync();
        Assert.NotNull(log.StorageError);
        Assert.Contains(log.Snapshot(), e => e.Step == "Startup");
        var failed = Assert.Single(log.Snapshot(), e => e.Step == "FileWriteFailed");
        Assert.Equal(Severity.Error, failed.Level);
        Assert.Contains(nameof(UnauthorizedAccessException), failed.Detail);
    }

    [Fact]
    public async Task CriticalEntriesPersistAndDefaultExportExcludesPrivateDetails()
    {
        using var directory = new LogDirectory();
        await using var log = new EventLog(() => directory.Path);
        log.Operation = Guid.NewGuid();
        var privateDetail = @"G:\Users\PrivateUser\GTA5.exe 192.168.3.8 Private-SSID";
        var error = new InvalidOperationException(privateDetail, new Win32Exception(5));
        log.Record(Severity.Error, "Network", "DisableRequested", "Operation failed.", privateDetail, error);
        await log.FlushAsync();

        var entry = Assert.Single(log.Snapshot());
        var redacted = EventLog.Render([entry], redacted: true);
        Assert.Contains("Win32 5", redacted);
        Assert.Contains("HRESULT", redacted);
        Assert.DoesNotContain("PrivateUser", redacted);
        Assert.DoesNotContain("192.168.3.8", redacted);
        Assert.DoesNotContain("Private-SSID", redacted);
        Assert.Contains(privateDetail, EventLog.Render([entry], redacted: false));
        var persisted = File.ReadAllText(Assert.Single(Directory.GetFiles(directory.Path, "*.log")));
        Assert.Contains("DisableRequested", persisted);
        Assert.Contains(log.Operation.ToString()!, persisted);
    }

    [Fact]
    public async Task BoundedViewDoesNotDiscardPersistedErrors()
    {
        using var directory = new LogDirectory();
        await using var log = new EventLog(() => directory.Path, capacity: 2);
        log.Record(Severity.Error, "Test", "OldError", "An error was recorded.");
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            Task.Run(() => log.Record(Severity.Debug, "Test", "Debug", $"Record {i}."))));
        await log.FlushAsync();
        Assert.Equal(2, log.Snapshot().Length);
        Assert.Contains("OldError", File.ReadAllText(Assert.Single(Directory.GetFiles(directory.Path, "*.log"))));
    }

    [Fact]
    public void LostOrStaleHotkeyCannotTriggerAnArmedOperation()
    {
        Assert.NotNull(Activation.BlockReason(false, true, false, false, true));
        Assert.NotNull(Activation.BlockReason(true, false, false, false, true));
        Assert.Null(Activation.BlockReason(true, true, false, false, true));
        Assert.True(Activation.MatchesHotkey(0x00790003, 0x00794003));
        Assert.False(Activation.MatchesHotkey(0x00790003, 0x007A0003));
    }
}

internal sealed class LogDirectory : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(Path, recursive: true);
}
