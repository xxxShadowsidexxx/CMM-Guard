using System.Collections.ObjectModel;
using System.ComponentModel;

namespace CMMGuard.Windows;

internal sealed record AdapterChoice(Guid Id, string Label)
{
    public bool Selected { get; set; }
}

internal sealed class MainViewModel : INotifyPropertyChanged
{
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
    public bool CanDiagnose => !Busy;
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
