using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using CMMGuard.Core;
using Microsoft.Win32;

namespace CMMGuard.Windows;

public partial class MainWindow : Window
{
    private static readonly (Stage Stage, string Name)[] DisconnectSteps =
    [
        (Stage.Routes, "Routes"), (Stage.Journal, "Recovery journal"), (Stage.Adapters, "Adapters"),
        (Stage.Verify, "Verification"), (Stage.Game, "GTA5.exe")
    ];
    private static readonly (Stage Stage, string Name)[] RestoreSteps =
        [(Stage.Restore, "Restore adapters"), (Stage.Cleanup, "Journal cleanup")];

    private readonly MainViewModel model = new();
    private readonly WindowsNetwork network = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private LocalStorage? local;
    private IJournal? journal;
    private Guard? guard;
    private GlobalHotkey? hotkey;
    private Settings settings = Settings.Default;
    private bool registered;
    private bool monitoring;
    private string operationName = "";
    private string? lastGameStatus;
    private bool syncingGames;
    private Guid[] armedAdapters = [];
    // Windows raises several address events per change; wait for them to settle before re-reading routes.
    private readonly DispatcherTimer networkSettle = new() { Interval = TimeSpan.FromSeconds(2) };

    public MainWindow()
    {
        InitializeComponent();
        DataContext = model;
        timer.Tick += async (_, _) => await CheckGame();
        networkSettle.Tick += async (_, _) =>
        {
            networkSettle.Stop();
            if (!model.Busy && !model.Recovery && model.Available)
                await Run(() => ReadRoutes(automatic: true));
        };
    }

    private void NetworkChanged(object? sender, EventArgs args) => Dispatcher.BeginInvoke(() =>
    {
        networkSettle.Stop();
        networkSettle.Start();
    });

    private async void Initialize(object sender, RoutedEventArgs args)
    {
        try
        {
            AddLog("INFO", "CMM Guard started.");
            local = new LocalStorage();
            AddLog("OK", "Running as administrator. Data folder: " + local.PathFor(""));
            journal = new FileJournal(local.PathFor("restore.json"));
            guard = new Guard(network, new WindowsGame(), journal, report => Dispatcher.Invoke(() => OnReport(report)));

            var source = (HwndSource)PresentationSource.FromVisual(this);
            source.AddHook(ReceiveHotkey);
            hotkey = new GlobalHotkey(source.Handle);
            try
            {
                settings = local.ReadSettings();
                AddLog("INFO", "Settings loaded.");
            }
            catch (Exception ex) { Show(Status.AttentionRequired, "Settings could not be loaded: " + ex.Message); }
            Ctrl.IsChecked = settings.Ctrl;
            Alt.IsChecked = settings.Alt;
            Shift.IsChecked = settings.Shift;
            Keys.ItemsSource = GlobalHotkey.SupportedKeys;
            Keys.SelectedItem = settings.Key;
            model.GamePath = settings.GamePath;
            Register(settings);
            model.Available = true;
            var recovery = await UpdateRecovery();
            if (recovery)
            {
                Show(Status.AttentionRequired, "Interrupted operation detected. Review the recovery options.");
                _ = Dispatcher.BeginInvoke(() => RestoreButton.Focus());
            }
            else
            {
                AddLog("OK", "No pending recovery journal.");
                await ReadRoutes();
            }
            await DetectGame();
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += NetworkChanged;
            System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += NetworkChanged;
            timer.Start();
            await CheckGame();
            UpdateSetup(collapseIfReady: true);
            if (!recovery && model.Detail.StartsWith("Review the adapters", StringComparison.Ordinal) && !model.SetupExpanded)
                Show(Status.Ready, "Setup is complete. Select Arm when you are ready.", log: false);
        }
        catch (Exception ex)
        {
            Show(Status.AttentionRequired, ex.Message);
        }
        finally
        {
            model.Busy = false;
            model.Refresh();
        }
    }

    private nint ReceiveHotkey(nint hwnd, int message, nint wparam, nint lparam, ref bool handled)
    {
        if (message == GlobalHotkey.Message && wparam == GlobalHotkey.Id)
        {
            handled = true;
            if (model.CanTrigger && registered)
            {
                AddLog("INFO", "Hotkey pressed.");
                _ = Trigger();
            }
            else
                AddLog("WARN", "Hotkey pressed but ignored: CMM Guard is not armed or is busy.");
        }
        return 0;
    }

    private async void Refresh(object sender, RoutedEventArgs args) => await Run(() => ReadRoutes());

    /// <summary>
    /// Reads the routing adapters. Automatic refreshes (after a Windows network change) stay quiet when nothing
    /// changed, keep the user's ticks for adapters that are still present, and disarm if the armed set changed.
    /// </summary>
    private async Task ReadRoutes(bool automatic = false)
    {
        IReadOnlyList<Adapter> candidates;
        try
        {
            if (!automatic)
            {
                model.NetworkStatus = "Checking Windows routing tables…";
                model.Refresh();
                AddLog("INFO", "Reading Windows default routes.");
            }
            candidates = await Task.Run(() => network.Snapshot().Candidates());
        }
        catch (Exception ex) when (automatic)
        {
            AddLog("WARN", "Network changed, but the routes could not be read yet: " + ex.Message);
            Disarm("Network changed while armed and the new routes could not be verified. Refresh adapters and arm again.");
            return;
        }

        var ids = candidates.Select(a => a.Id).ToHashSet();
        if (automatic && ids.SetEquals(model.Choices.Select(c => c.Id)))
            return;

        var ticked = model.Choices.Where(c => c.Selected).Select(c => c.Id).ToHashSet();
        model.Choices.Clear();
        if (automatic)
            AddLog("INFO", "Windows reported a network change; routing adapters updated.");
        foreach (var adapter in candidates)
        {
            model.Choices.Add(new(adapter.Id, $"{adapter.Name} · interface {adapter.Index}")
            {
                Selected = candidates.Count == 1 || ticked.Contains(adapter.Id)
            });
            AddLog("INFO", $"Routing adapter: {adapter.Name} · interface {adapter.Index} · {adapter.Id:B}");
        }
        model.NetworkStatus = candidates.Count switch
        {
            0 => "Windows has no enabled default or split-default route adapters.",
            1 => "One routing adapter, selected automatically: " + candidates[0].Name + ".",
            _ => "Several routing adapters. Tick each one in Setup to proceed."
        };
        AddLog(candidates.Count == 0 ? "WARN" : "OK", model.NetworkStatus);

        if (model.Armed && !ids.SetEquals(armedAdapters))
            Disarm("Routing adapters changed while armed. Review them and arm again.");
        else if (!automatic)
            Show(Status.Ready, candidates.Count == 0 ? "Connect to a network; adapters refresh automatically." : "Review the adapters before arming.", log: false);
        UpdateSetup(collapseIfReady: false);
    }

    private void Disarm(string reason)
    {
        if (!model.Armed)
            return;
        model.Armed = false;
        Show(Status.AttentionRequired, reason);
    }

    /// <summary>Finds GTA5.exe automatically and selects it when no valid copy is saved yet.</summary>
    private async Task DetectGame()
    {
        AddLog("INFO", "Searching for GTA5.exe: running game, Rockstar and installed-program registry keys, Steam, Epic, default folders.");
        var messages = new List<string>();
        var installs = await Task.Run(() => GameLocator.Find(message => { lock (messages) messages.Add(message); }));
        foreach (var message in messages)
            AddLog("INFO", message);

        var saved = File.Exists(settings.GamePath) ? Path.GetFullPath(settings.GamePath) : null;
        if (saved is null && settings.GamePath.Length > 0)
            AddLog("WARN", "The saved GTA5.exe no longer exists: " + settings.GamePath);
        var list = installs.ToList();
        if (saved is not null && !list.Any(i => SamePath(i.Path, saved)))
            list.Insert(0, new(saved, "selected earlier"));

        var choice = saved is not null
            ? list.First(i => SamePath(i.Path, saved))
            : list.FirstOrDefault(i => i.Source == "running") ?? list.FirstOrDefault();
        SetInstalls(list, choice);

        if (list.Count == 0)
            AddLog("WARN", "GTA5.exe was not found automatically. Use Browse… in Setup.");
        else if (saved is null && choice is not null)
        {
            if (SaveGame(choice.Path))
                AddLog("OK", $"GTA5.exe selected automatically: {choice}." +
                    (list.Count > 1 ? $" {list.Count} copies found; pick another in Setup if needed." : ""));
        }
        else
            AddLog("OK", $"{list.Count} GTA5.exe location(s) known; using {saved}.");
        UpdateSetup(collapseIfReady: false);
    }

    private void SetInstalls(IEnumerable<GameInstall> list, GameInstall? selected)
    {
        syncingGames = true;
        try
        {
            model.Installs.Clear();
            foreach (var install in list)
                model.Installs.Add(install);
            Games.SelectedItem = selected;
        }
        finally { syncingGames = false; }
    }

    private bool SaveGame(string path)
    {
        try
        {
            var next = settings with { GamePath = path };
            local!.Save(next);
            settings = next;
            model.GamePath = path;
            model.Refresh();
            return true;
        }
        catch (Exception ex)
        {
            Show(Status.AttentionRequired, "Could not save the GTA5.exe path: " + ex.Message);
            return false;
        }
    }

    private void GameSelected(object sender, System.Windows.Controls.SelectionChangedEventArgs args)
    {
        if (syncingGames || Games.SelectedItem is not GameInstall install || SamePath(install.Path, settings.GamePath))
            return;
        if (SaveGame(install.Path))
            AddLog("OK", "GTA5.exe selected: " + install);
        UpdateSetup(collapseIfReady: false);
    }

    private async void FindGame(object sender, RoutedEventArgs args) => await Run(DetectGame);

    private void AdapterTicked(object sender, RoutedEventArgs args) => UpdateSetup(collapseIfReady: false);

    /// <summary>Summarises the setup and opens it whenever something still needs the user.</summary>
    private void UpdateSetup(bool collapseIfReady)
    {
        if (model.Recovery)
        {
            model.SetupSummary = "Setup — locked until the network is restored";
            model.SetupExpanded = false;
            model.Refresh();
            return;
        }

        var missing = new List<string>();
        if (!File.Exists(settings.GamePath)) missing.Add("GTA5.exe");
        if (!registered) missing.Add("hotkey");
        if (model.Choices.Count == 0) missing.Add("network connection");
        else if (model.Choices.Any(c => !c.Selected)) missing.Add("adapter selection");

        model.SetupSummary = missing.Count == 0
            ? $"Setup — ready · {model.Choices.Count} adapter(s) · {Path.GetFileName(Path.GetDirectoryName(settings.GamePath))}"
            : "Setup — needs " + string.Join(", ", missing);
        if (missing.Count > 0)
            model.SetupExpanded = true;
        else if (collapseIfReady)
            model.SetupExpanded = false;
        model.Refresh();
    }

    private static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            return false;
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private async Task CheckGame()
    {
        if (monitoring)
            return;
        monitoring = true;
        try
        {
            var (description, running) = await Task.Run(() => (WindowsGame.Describe(), WindowsGame.RunningImagePath()));
            if (running is null)
                model.GameStatus = description;
            else if (SamePath(running, settings.GamePath))
                model.GameStatus = description + " (the selected copy)";
            else
            {
                // Never retarget automatically: the user confirms which copy may be force-closed.
                model.GameStatus = $"{description}, but from another folder: {running}. Pick it in Setup if it is yours.";
                if (!model.Installs.Any(i => SamePath(i.Path, running)) && !model.Busy)
                    SetInstalls(model.Installs.Append(new GameInstall(Path.GetFullPath(running), "running")).ToList(),
                        Games.SelectedItem as GameInstall);
            }
        }
        catch (Exception ex) { model.GameStatus = "GTA status unavailable: " + ex.Message; }
        finally
        {
            monitoring = false;
            if (model.GameStatus != lastGameStatus)
            {
                lastGameStatus = model.GameStatus;
                AddLog("INFO", model.GameStatus + ".");
            }
            model.Refresh();
        }
    }

    private async Task<bool> UpdateRecovery()
    {
        model.Recovery = true;
        model.Uncertain.Clear();
        var saved = await Task.Run(() => journal!.Load());
        model.Recovery = saved is not null;
        if (saved is not null)
        {
            AddLog("WARN", $"Recovery journal {saved.Id} from {saved.CreatedUtc.ToLocalTime():g}: " +
                string.Join(", ", saved.Entries.Select(e => $"{e.Name} = {e.Step}")));
            foreach (var entry in saved.Entries.Where(e => e.Step == Step.Attempting))
                model.Uncertain.Add(new(entry.Id, $"Approve recovery of uncertain adapter: {entry.Name} ({entry.Id:B})"));
            model.NetworkStatus = "Network recovery is pending. Reconnect using Enable Network.";
            UpdateSetup(collapseIfReady: false);
        }
        model.Refresh();
        return model.Recovery;
    }

    private void Browse(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Filter = "GTA5.exe|GTA5.exe", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true)
            return;
        if (!string.Equals(Path.GetFileName(dialog.FileName), "GTA5.exe", StringComparison.OrdinalIgnoreCase))
        {
            Show(Status.AttentionRequired, "Select a file named GTA5.exe.");
            return;
        }

        if (!SaveGame(Path.GetFullPath(dialog.FileName)))
            return;
        var install = model.Installs.FirstOrDefault(i => SamePath(i.Path, settings.GamePath))
            ?? new GameInstall(settings.GamePath, "selected manually");
        SetInstalls(model.Installs.Contains(install) ? model.Installs.ToList() : model.Installs.Prepend(install).ToList(), install);
        AddLog("OK", "GTA5.exe selected: " + settings.GamePath);
        UpdateSetup(collapseIfReady: false);
    }

    private void SaveHotkey(object sender, RoutedEventArgs args)
    {
        var next = settings with
        {
            Ctrl = Ctrl.IsChecked == true,
            Alt = Alt.IsChecked == true,
            Shift = Shift.IsChecked == true,
            Key = Keys.SelectedItem as string ?? ""
        };
        try
        {
            if (!Register(next))
                throw new InvalidOperationException("Choose a key and at least one modifier. Windows may reserve the shortcut or another app may be using it.");
            local!.Save(next);
            settings = next;
            Show(Status.Ready, "Hotkey registered and saved.");
            UpdateSetup(collapseIfReady: false);
        }
        catch (Exception ex)
        {
            try { Register(settings); }
            catch (Exception rollback) { registered = false; Show(Status.AttentionRequired, rollback.Message); return; }
            Show(Status.AttentionRequired, ex.Message);
        }
    }

    private bool Register(Settings candidate)
    {
        registered = hotkey!.Apply(candidate);
        model.Hotkey = registered
            ? "Active: " + (candidate.Ctrl ? "Ctrl+" : "") + (candidate.Alt ? "Alt+" : "") +
                (candidate.Shift ? "Shift+" : "") + candidate.Key
            : "No hotkey registered";
        AddLog(registered ? "OK" : "WARN", "Hotkey: " + model.Hotkey + ".");
        model.Refresh();
        return registered;
    }

    private void ToggleArm(object sender, RoutedEventArgs args)
    {
        if (model.Armed)
        {
            model.Armed = false;
            Show(Status.Ready, "Disarmed.");
            return;
        }

        if (!registered || !File.Exists(settings.GamePath) || model.Choices.Count == 0 || model.Choices.Any(c => !c.Selected))
        {
            Show(Status.AttentionRequired, "Register a hotkey, choose GTA5.exe and select every listed routing adapter.");
            UpdateSetup(collapseIfReady: false);
            return;
        }

        armedAdapters = model.Choices.Select(c => c.Id).ToArray();
        model.Armed = true;
        model.SetupExpanded = false;
        Show(Status.Ready, $"Armed for one operation ({armedAdapters.Length} adapter(s)). Use the hotkey or CMM Save Quick Button.");
    }

    private async void QuickTrigger(object sender, RoutedEventArgs args)
    {
        if (model.CanTrigger)
        {
            AddLog("INFO", "CMM Save Quick Button pressed.");
            await Trigger();
        }
    }

    private Task Trigger() => Run(async () =>
    {
        model.Armed = false;
        Show(Status.Disconnecting, "Checking the reviewed routes.");
        if (!await Task.Run(() => File.Exists(settings.GamePath)))
            throw new FileNotFoundException("The selected GTA5.exe is no longer available. Browse to it again.");
        await guard!.DisconnectAsync(armedAdapters, settings.GamePath);
        if (await UpdateRecovery())
            _ = Dispatcher.BeginInvoke(() => RestoreButton.Focus());
    });

    private async void Restore(object sender, RoutedEventArgs args) => await Run(async () =>
    {
        AddLog("INFO", "Enable Network pressed.");
        var approved = model.Uncertain.Where(c => c.Selected).Select(c => c.Id).ToHashSet();
        if (approved.Count > 0)
            AddLog("WARN", $"User approved recovery of {approved.Count} uncertain adapter(s).");
        await guard!.RestoreAsync(approved);
        if (!await UpdateRecovery())
        {
            var detail = model.Detail;
            await ReadRoutes();
            Show(Status.Ready, detail, log: false);
        }
    });

    private async Task Run(Func<Task> action)
    {
        if (model.Busy)
            return;
        model.Busy = true;
        model.Refresh();
        var reminder = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        reminder.Tick += (_, _) =>
        {
            model.Detail = "Still waiting for Windows. Keep this window open or see Windows recovery instructions.";
            AddLog("WARN", model.Detail);
            model.Refresh();
        };
        reminder.Start();
        try { await action(); }
        catch (Exception ex) { Show(Status.AttentionRequired, ex.Message); }
        finally
        {
            reminder.Stop();
            model.Busy = false;
            model.Refresh();
        }
    }

    private void OnReport(Report report)
    {
        if (report.Stage is { } stage)
            UpdateStep(stage, report.State, report.Message);

        if (operationName.Length > 0 && report.Status is Status.Offline or Status.Ready or Status.AttentionRequired)
        {
            var failed = report.Status == Status.AttentionRequired;
            model.Operation = $"{operationName} — {(failed ? "stopped, attention required" : "completed")}";
            if (failed)
            {
                for (var i = 0; i < model.Steps.Count; i++)
                    if (model.Steps[i].Mark is "·" or "›")
                        model.Steps[i] = Row(model.Steps[i], model.Steps[i].Mark == "›" ? StageState.Failed : null, "not started");
            }
            operationName = "";
        }

        var level = report.Status == Status.AttentionRequired || report.State == StageState.Failed ? "ERROR"
            : report.Stage is null ? (report.Status is Status.Offline or Status.Ready ? "OK" : "INFO")
            : report.State switch { StageState.Done => "OK", StageState.Skipped => "SKIP", _ => "INFO" };
        var prefix = report.Stage is { } named ? $"[{NameOf(named)}] " : "";
        Show(report.Status, report.Message, log: false);
        AddLog(level, prefix + report.Message);
    }

    private void UpdateStep(Stage stage, StageState state, string message)
    {
        var template = stage is Stage.Restore or Stage.Cleanup ? RestoreSteps : DisconnectSteps;
        var matches = model.Steps.Count == template.Length && model.Steps[0].Stage == template[0].Stage;
        if (stage == template[0].Stage && state == StageState.Running && (!matches || model.Steps[0].Mark != "›"))
        {
            model.Steps.Clear();
            foreach (var (s, name) in template)
                model.Steps.Add(new StepRow(s, name, "·", "waiting", "#6B7280"));
            operationName = template == RestoreSteps ? "Enable Network" : "Disconnect";
            model.Operation = $"{operationName} — in progress, started {DateTime.Now:HH:mm:ss}";
            Tabs.SelectedIndex = 0;
        }

        var index = model.Steps.ToList().FindIndex(r => r.Stage == stage);
        if (index >= 0)
            model.Steps[index] = Row(model.Steps[index], state, message);
        model.Refresh();
    }

    private static StepRow Row(StepRow row, StageState? state, string text) => state switch
    {
        StageState.Running => row with { Mark = "›", Text = text, Color = "#1D4ED8" },
        StageState.Done => row with { Mark = "✓", Text = text, Color = "#15803D" },
        StageState.Skipped => row with { Mark = "–", Text = text, Color = "#6B7280" },
        StageState.Failed => row with { Mark = "✗", Text = text, Color = "#B91C1C" },
        _ => row with { Mark = "·", Text = text, Color = "#6B7280" }
    };

    private static string NameOf(Stage stage) =>
        DisconnectSteps.Concat(RestoreSteps).First(s => s.Stage == stage).Name;

    private void Show(Status status, string message, bool log = true)
    {
        model.Status = status switch
        {
            Status.ClosingGta => "Closing GTA",
            Status.AttentionRequired => "Attention Required",
            _ => status.ToString()
        };
        model.Detail = message;
        if (log)
            AddLog(status == Status.AttentionRequired ? "ERROR" : "INFO", message);
        model.Refresh();
    }

    private void AddLog(string level, string message)
    {
        var color = level switch
        {
            "ERROR" => "#F87171",
            "WARN" => "#FBBF24",
            "OK" => "#4ADE80",
            "SKIP" => "#9CA3AF",
            _ => "#E5E7EB"
        };
        var line = new LogLine(DateTime.Now.ToString("HH:mm:ss"), level, message, color);
        model.Log.Add(line);
        while (model.Log.Count > MainViewModel.MaxLogLines)
            model.Log.RemoveAt(0);
        LogList.ScrollIntoView(line);
    }

    private void CopyLog(object sender, RoutedEventArgs args)
    {
        var lines = LogList.SelectedItems.Count > 1
            ? LogList.SelectedItems.Cast<LogLine>().OrderBy(model.Log.IndexOf)
            : model.Log.AsEnumerable();
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, lines));
            AddLog("INFO", "Log copied to the clipboard.");
        }
        catch (Exception ex) { AddLog("WARN", "Could not copy the log: " + ex.Message); }
    }

    private void ClearLog(object sender, RoutedEventArgs args) => model.Log.Clear();

    private void ManualRecovery(object sender, RoutedEventArgs args) => MessageBox.Show(this,
        "Press Win+R, enter ncpa.cpl, then right-click each adapter CMM Guard disabled and select Enable. " +
        "Use the names in %ProgramData%\\CMMGuard\\restore.json and confirm any uncertain adapter yourself. " +
        "Alternatively, open PowerShell as administrator, run Get-NetAdapter -IncludeHidden and use " +
        "Enable-NetAdapter -Name 'exact adapter name' -Confirm for that adapter only. " +
        "Restart CMM Guard and select Enable Network to reconcile the journal.",
        "Windows network recovery", MessageBoxButton.OK, MessageBoxImage.Information);

    private void ConfirmClose(object? sender, CancelEventArgs args)
    {
        if (model.Busy)
        {
            args.Cancel = true;
            return;
        }

        if (model.Recovery && MessageBox.Show(this, "A recovery journal remains. Exit and restore later?",
                "Network recovery pending", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            args.Cancel = true;
            return;
        }
        AddLog("INFO", "CMM Guard closed.");
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= NetworkChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= NetworkChanged;
        networkSettle.Stop();
        timer.Stop();
        hotkey?.Dispose();
        local?.Dispose();
    }
}
