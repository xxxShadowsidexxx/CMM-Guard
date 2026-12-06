using System.Collections.ObjectModel;
using System.ComponentModel;
using CMMGuard.Core;

namespace CMMGuard.Windows;

internal sealed record AdapterChoice(Guid Id, string Label)
{
    public bool Selected { get; set; }
}

/// <summary>One row of the Progress checklist: mark, step name and latest detail.</summary>
internal sealed record StepRow(Stage Stage, string Name, string Mark, string Text, string Color);

internal sealed class MainViewModel : INotifyPropertyChanged
{
    public string Operation { get; set; } = "No operation has run in this session yet.";
    public bool SetupExpanded { get; set; } = true;
    public string SetupSummary { get; set; } = "Setup";
    public ObservableCollection<GameInstall> Installs { get; } = [];
    public ObservableCollection<StepRow> Steps { get; } = [];
    public int CompletedSteps => Steps.Count(s => s.Mark is "✓" or "–");

    public Status State { get; set; } = Status.Initializing;
    public string StatusLabel => "Status: " + (State switch
    {
        Status.NotReady => "Not Ready", Status.ClosingGame => "Closing Game",
        Status.RecoveryCountdown => "Recovery Countdown", Status.RecoveryRequired => "Recovery Required",
        _ => State.ToString()
    });
    public int? RemainingSeconds { get; set; }
    public bool CountdownVisible => RemainingSeconds is not null;
    public int CountdownElapsed => 10 - (RemainingSeconds ?? 10);
    public string CountdownText => $"Restoring network in 00:{RemainingSeconds ?? 0:00}";
    public Notice OperationNotice { get; set; }
    public bool GameStillRunning => State == Status.RecoveryRequired && OperationNotice == Notice.GameStillRunning;
    public string RestoreLabel => State == Status.RecoveryCountdown ? "Enable Network _Now" : "_Enable Network";
    public string Detail { get; set; } = "";
    public string NetworkStatus { get; set; } = "Network routes have not been checked.";
    public string GameStatus { get; set; } = "Checking GTA5.exe…";
    public string Hotkey { get; set; } = "";
    public string GamePath { get; set; } = "";
    public bool Busy { get; set; } = true;
    public bool Recovery { get; set; }
    public bool Available { get; set; }
    public bool CanDiagnose => !Busy;
    public bool CanRestore => Available && (State == Status.RecoveryCountdown || (!Busy && Recovery));
    public bool CanConfigure => !Busy && !Recovery && Available;
    public bool HotkeyTesting { get; set; }
    public string TestLabel => HotkeyTesting ? "Stop _test" : "_Test hotkey";
    public ObservableCollection<AdapterChoice> Choices { get; } = [];
    public ObservableCollection<AdapterChoice> Uncertain { get; } = [];

    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
