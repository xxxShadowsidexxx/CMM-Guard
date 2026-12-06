using CMMGuard.Core;
using System.ComponentModel;

namespace CMMGuard.Tests;

public sealed class DiagnosticsTests
{
    [Fact]
    public void DefaultExportExcludesPrivateDetailsButKeepsErrorCodes()
    {
        var log = new EventLog { Operation = Guid.NewGuid() };
        var privateDetail = @"G:\Users\PrivateUser\GTA5.exe 192.168.3.8 Private-SSID";
        var error = new InvalidOperationException(privateDetail, new Win32Exception(5));
        log.Record(Severity.Error, "Network", "DisableRequested", "Operation failed.", privateDetail, error);

        var entry = Assert.Single(log.Snapshot());
        Assert.Equal(log.Operation, entry.Operation);
        var redacted = EventLog.Render([entry], redacted: true);
        Assert.Contains("Win32 5", redacted);
        Assert.Contains("HRESULT", redacted);
        Assert.DoesNotContain("PrivateUser", redacted);
        Assert.DoesNotContain("192.168.3.8", redacted);
        Assert.DoesNotContain("Private-SSID", redacted);
        var full = EventLog.Render([entry], redacted: false);
        Assert.Contains(privateDetail, full);
        Assert.Contains("System.InvalidOperationException", full);
        Assert.Contains("System.ComponentModel.Win32Exception", full);
    }

    [Fact]
    public async Task BoundedLogEvictsOldNonErrorsBeforeErrors()
    {
        var log = new EventLog(capacity: 3);
        log.Record(Severity.Error, "Test", "OldError", "An error was recorded.");
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            Task.Run(() => log.Record(Severity.Debug, "Test", "Debug", $"Record {i}."))));

        var kept = log.Snapshot();
        Assert.Equal(3, kept.Length);
        Assert.Contains(kept, e => e.Step == "OldError");
    }

    [Fact]
    public void ListenersReceiveEveryRecordInOrder()
    {
        var log = new EventLog();
        var seen = new List<string>();
        log.Added += e => seen.Add(e.Step);
        log.Record(Severity.Info, "App", "Startup", "Started.");
        log.Record(Severity.Warn, "Hotkey", "TriggerIgnored", "Not ready.");
        Assert.Equal(["Startup", "TriggerIgnored"], seen);
        Assert.Equal("WARN", log.Snapshot()[1].LevelText);
    }

    [Fact]
    public void RawChordFiresOncePerPressWithExactModifiers()
    {
        const uint f10 = 0x79, f9 = 0x78;
        var chord = new ChordDetector(f10, ctrl: true, alt: true, shift: false);

        Assert.False(chord.Process(f9, false, true, true, false));   // another key
        Assert.True(chord.Process(f10, false, true, true, false));   // Ctrl+Alt+F10
        Assert.False(chord.Process(f10, false, true, true, false));  // auto-repeat while held
        Assert.False(chord.Process(f10, true, true, true, false));   // release
        Assert.True(chord.Process(f10, false, true, true, false));   // next press

        chord.Process(f10, true, false, false, false);
        Assert.False(chord.Process(f10, false, false, true, false)); // Alt+F10 only
        chord.Process(f10, true, false, false, false);
        Assert.False(chord.Process(f10, false, true, true, true));   // extra Shift
        chord.Process(f10, true, false, false, false);
        Assert.False(chord.Process(f10, false, false, false, false)); // bare F10
    }

    [Fact]
    public void HotkeyAndRawInputForOnePressActOnce()
    {
        Assert.False(Activation.IsDuplicate(null, 1_000));
        Assert.True(Activation.IsDuplicate(1_000, 1_100));
        Assert.False(Activation.IsDuplicate(1_000, 1_000 + Activation.DuplicateWindowMilliseconds));
        Assert.False(Activation.IsDuplicate(5_000, 1_000)); // clock went backwards
    }

    [Fact]
    public void OnlyReadyOutsideTheTestAndActiveOperationCanTrigger()
    {
        Assert.NotNull(Activation.BlockReason(Status.NotReady, false, false));
        Assert.NotNull(Activation.BlockReason(Status.Ready, true, false));
        Assert.NotNull(Activation.BlockReason(Status.Ready, false, true));
        Assert.Null(Activation.BlockReason(Status.Ready, false, false));
        Assert.True(Activation.MatchesHotkey(0x00790003, 0x00794003));
        Assert.False(Activation.MatchesHotkey(0x00790003, 0x007A0003));
    }
}
