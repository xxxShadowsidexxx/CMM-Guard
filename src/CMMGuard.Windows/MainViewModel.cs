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

/// <summary>One line of the Log panel.</summary>
internal sealed record LogLine(string Time, string Level, string Message, string Color)
{
    public override string ToString() => $"{Time}  {Level,-5}  {Message}";
}

internal sealed class MainViewModel : INotifyPropertyChanged
{
    public const int MaxLogLines = 2000;
    public string Operation { get; set; } = "No operation has run in this session yet.";
    public bool SetupExpanded { get; set; } = true;
    public string SetupSummary { get; set; } = "Setup";
    public ObservableCollection<GameInstall> Installs { get; } = [];
    public ObservableCollection<StepRow> Steps { get; } = [];
    public ObservableCollection<LogLine> Log { get; } = [];
    public int CompletedSteps => Steps.Count(s => s.Mark is "✓" or "–");

    public string Status { get; set; } = "Starting";
    public string Detail { get; set; } = "";
    public string NetworkStatus { get; set; } = "Network routes have not been checked.";
    public string GameStatus { get; set; } = "Checking GTA5.exe…";
    public string Hotkey { get; set; } = "";
    public string GamePath { get; set; } = "";
    public bool Busy { get; set; } = true;
    public bool Recovery { get; set; }
    public bool Armed { get; set; }
    public bool Available { get; set; }
    public bool CanRestore => !Busy && Recovery && Available;
    public bool CanConfigure => !Busy && !Armed && !Recovery && Available;
    public bool CanArm => !Busy && !Recovery && Available;
    public bool CanTrigger => CanArm && Armed;
    public string ArmLabel => Armed ? "_Disarm" : "_Arm";
    public ObservableCollection<AdapterChoice> Choices { get; } = [];
    public ObservableCollection<AdapterChoice> Uncertain { get; } = [];

    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
