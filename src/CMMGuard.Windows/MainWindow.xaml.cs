using System.ComponentModel;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using CMMGuard.Core;
using Microsoft.Win32;

namespace CMMGuard.Windows;

public partial class MainWindow : Window
{
    private readonly MainViewModel model = new();
    private WindowsNetwork network = null!;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private LocalStorage? local;
    private IJournal? journal;
    private Guard? guard;
    private GlobalHotkey? hotkey;
    private Settings settings = Settings.Default;
    private bool registered;
    private bool monitoring;
    private Guid[] armedAdapters = [];

    public MainWindow()
    {
        InitializeComponent();
        DataContext = model;
        timer.Tick += async (_, _) => await CheckGame();
    }

    private async void Initialize(object sender, RoutedEventArgs args)
    {
        Exception? storageFailure = null;
        try { local = new LocalStorage(); }
        catch (Exception ex) { storageFailure = ex; }
        AttachLog();
        network = new WindowsNetwork(log);
        log.Record(Severity.Info, "App", "Startup", "CMM Guard v0.2 started.");
        try
        {
            RecordPermissions();
            if (storageFailure is not null)
                ExceptionDispatchInfo.Capture(storageFailure).Throw();
            journal = new FileJournal(local!.PathFor("restore.json"));
            guard = new Guard(network, new WindowsGame(log), journal,
                report => _ = Dispatcher.BeginInvoke(() => Show(report.Status, report.Message)), log);

            var source = (HwndSource)PresentationSource.FromVisual(this);
            source.AddHook(ReceiveHotkey);
            hotkey = new GlobalHotkey(source.Handle, log);
            try
            {
                settings = local.ReadSettings();
                log.Record(Severity.Info, "Settings", "Loaded", "Settings loaded or defaults selected.");
            }
            catch (Exception ex) { ShowError("SettingsLoadFailed", "Settings could not be loaded. Defaults are in use.", ex); }
            Ctrl.IsChecked = settings.Ctrl;
            Alt.IsChecked = settings.Alt;
            Shift.IsChecked = settings.Shift;
            Keys.ItemsSource = GlobalHotkey.SupportedKeys;
            Keys.SelectedItem = settings.Key;
            model.GamePath = settings.GamePath;
            try { Register(settings); }
            catch (Exception ex) { ShowError("HotkeyStartupFailed", "Choose another hotkey before arming.", ex); }
            model.Available = true;
            if (await UpdateRecovery())
            {
                Show(Status.AttentionRequired, "Interrupted operation detected. Review the recovery options.");
                _ = Dispatcher.BeginInvoke(() => RestoreButton.Focus());
            }
            else
                await ReadRoutes();
            timer.Start();
            await CheckGame();
        }
        catch (Exception ex)
        {
            ShowError("StartupFailed", "Startup checks need attention.", ex);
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
            log.Record(Severity.Info, "Hotkey", "WM_HOTKEY",
                $"Global hotkey received. Armed={model.Armed}; registered={registered}; busy={model.Busy}.");
            if (hotkey?.Matches(lparam) != true)
                log.Record(Severity.Warn, "Hotkey", "TriggerIgnored", "The received chord does not match the active registration.");
            else if (CanDispatch())
                _ = Trigger("Global hotkey");
        }
        return 0;
    }

    private async void Refresh(object sender, RoutedEventArgs args) => await Run(ReadRoutes);

    private bool CanDispatch()
    {
        var reason = Activation.BlockReason(registered, model.Armed, model.Busy, model.Recovery, model.Available);
        if (reason is null)
            return true;
        log.Record(Severity.Warn, "UI", "TriggerIgnored", reason);
        return false;
    }

    private void RecordPermissions()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        log.Record(elevated ? Severity.Info : Severity.Warn, "Windows", "Permissions",
            $"Administrator token active: {elevated}. UAC is managed by Windows.");
    }

    private async void DiagnosticCheck(object sender, RoutedEventArgs args) => await Run(async () =>
    {
        log.Record(Severity.Info, "Diagnostics", "CheckRequested", "Read-only diagnostic check started.");
        RecordPermissions();
        log.Record(registered ? Severity.Info : Severity.Warn, "Hotkey", "RegistrationState",
            $"Last RegisterHotKey state for this window: {(registered ? "registered" : "not registered")}.");
        var snapshot = await Task.Run(network.Snapshot);
        // Read live state for every identifiable adapter, including those with no default route.
        await Task.Run(() =>
        {
            var routing = snapshot.Candidates().Select(a => a.Id).ToHashSet();
            foreach (var adapter in snapshot.Adapters.Where(a => a.Id != Guid.Empty))
            {
                try { network.Read(adapter.Id); }
                catch (Exception ex)
                {
                    log.Record(Severity.Warn, "Diagnostics", "AdapterStateUnavailable",
                        "Could not read one adapter's administrative state.", adapter.Id.ToString("B"), ex);
                }
                if (!routing.Contains(adapter.Id))
                    continue;
                try { network.CheckBinding(adapter.Id); }
                catch (AdapterRequestNotSentException)
                {
                    // The Windows layer has already logged the failing query or binding and its stack.
                }
            }
        });
        log.Record(Severity.Info, "Diagnostics", "CheckComplete",
            $"Read {snapshot.Adapters.Count} adapters and {snapshot.Routes.Count} matching routes. Windows state was unchanged.");
    });

    private void AdapterSelectionChanged(object sender, RoutedEventArgs args)
    {
        if (sender is System.Windows.Controls.CheckBox { DataContext: AdapterChoice item } checkbox)
            log.Record(Severity.Info, "UI", "AdapterSelection", $"Adapter selection changed to {checkbox.IsChecked == true}.",
                $"{item.Label} ({item.Id:B})");
    }

    private async Task ReadRoutes()
    {
        log.Record(Severity.Info, "UI", "AdapterRefresh", "Refreshing selectable routing adapters.");
        model.Choices.Clear();
        model.NetworkStatus = "Checking Windows routing tables…";
        model.Refresh();
        var candidates = await Task.Run(() => network.Snapshot().Candidates());
        foreach (var adapter in candidates)
        {
            model.Choices.Add(new(adapter.Id, $"{adapter.Name} · interface {adapter.Index}") { Selected = candidates.Count == 1 });
            log.Record(Severity.Info, "Network", "AdapterCandidate", "Routing adapter is available for review.",
                $"{adapter.Name} interface {adapter.Index} {adapter.Id:B}");
        }
        model.NetworkStatus = candidates.Count switch
        {
            0 => "Windows has no enabled default or split-default route adapters.",
            1 => "Windows has one enabled routing adapter.",
            _ => "Windows has multiple routing adapters. Explicitly select each adapter to proceed."
        };
        Show(Status.Ready, candidates.Count == 0 ? "Connect to a network, then refresh adapters." : "Review the adapters before arming.");
    }

    private async Task CheckGame()
    {
        if (monitoring)
            return;
        monitoring = true;
        try { model.GameStatus = await Task.Run(WindowsGame.Describe); }
        catch (Exception ex)
        {
            model.GameStatus = "GTA status unavailable.";
            log.Record(Severity.Warn, "Game", "StatusReadFailed", "Could not read GTA process status.", error: ex);
        }
        finally
        {
            monitoring = false;
            model.Refresh();
        }
    }

    private async Task<bool> UpdateRecovery()
    {
        model.Recovery = true;
        model.Uncertain.Clear();
        var saved = await Task.Run(() => journal!.Load());
        model.Recovery = saved is not null;
        log.Record(saved is null ? Severity.Debug : Severity.Info, "Journal", "State",
            saved is null ? "No recovery journal." : $"Pending journal {saved.Id}.",
            saved is null ? null : string.Join(Environment.NewLine, saved.Entries.Select(e => $"{e.Id:B} {e.Name}: {e.Step}")));
        if (saved is not null)
        {
            foreach (var entry in saved.Entries.Where(e => e.Step == Step.Attempting))
                model.Uncertain.Add(new(entry.Id, $"Approve recovery of uncertain adapter: {entry.Name} ({entry.Id:B})"));
            model.NetworkStatus = "Network recovery is pending. Reconnect using Enable Network.";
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

        try
        {
            var next = settings with { GamePath = dialog.FileName };
            local!.Save(next);
            settings = next;
            model.GamePath = settings.GamePath;
            log.Record(Severity.Info, "Settings", "GamePathSaved", "The GTA5.exe path was selected and saved.");
            model.Refresh();
        }
        catch (Exception ex) { ShowError("GamePathSaveFailed", "Could not save the game path.", ex); }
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
            log.Record(Severity.Info, "Settings", "HotkeySaved", "Hotkey settings saved.");
            Show(Status.Ready, "Hotkey registered and saved.");
        }
        catch (Exception ex)
        {
            try { Register(settings); }
            catch (Exception rollback) { ShowError("HotkeyRollbackFailed", "The previous hotkey could not be restored.", rollback); }
            ShowError("HotkeySaveFailed", "Could not save the selected hotkey. Check for shortcut conflicts.", ex);
        }
    }

    private bool Register(Settings candidate)
    {
        registered = false;
        try { registered = hotkey!.Apply(candidate); }
        finally
        {
            model.Hotkey = registered
                ? "Active: " + (candidate.Ctrl ? "Ctrl+" : "") + (candidate.Alt ? "Alt+" : "") +
                    (candidate.Shift ? "Shift+" : "") + candidate.Key
                : "No hotkey registered";
            model.Refresh();
        }
        return registered;
    }

    private void ToggleArm(object sender, RoutedEventArgs args)
    {
        if (model.Armed)
        {
            model.Armed = false;
            log.Record(Severity.Info, "UI", "Disarmed", "Disarmed by the user.");
            Show(Status.Ready, "Disarmed.");
            return;
        }

        if (!registered || !File.Exists(settings.GamePath) || model.Choices.Count == 0 || model.Choices.Any(c => !c.Selected))
        {
            log.Record(Severity.Warn, "UI", "ArmRejected", "Arming prerequisites were incomplete.");
            Show(Status.AttentionRequired, "Register a hotkey, choose GTA5.exe and select every listed routing adapter.");
            return;
        }

        armedAdapters = model.Choices.Select(c => c.Id).ToArray();
        model.Armed = true;
        log.Record(Severity.Info, "UI", "Armed", $"Armed with {armedAdapters.Length} reviewed routing adapters.",
            string.Join(", ", armedAdapters));
        Show(Status.Ready, "Armed for one operation. Use the hotkey or CMM Save Quick Button.");
    }

    private async void QuickTrigger(object sender, RoutedEventArgs args)
    {
        log.Record(Severity.Info, "UI", "QuickButtonClicked", "CMM Save Quick Button clicked.");
        if (CanDispatch())
            await Trigger("Quick Button");
    }

    private Task Trigger(string source) => Run(async () =>
    {
        log.Record(Severity.Info, "UI", "TriggerReceived", $"{source} accepted.");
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
        log.Record(Severity.Info, "UI", "EnableNetworkClicked", "Enable Network clicked.");
        var approved = model.Uncertain.Where(c => c.Selected).Select(c => c.Id).ToHashSet();
        await guard!.RestoreAsync(approved);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (!await UpdateRecovery())
        {
            var detail = model.Detail;
            await ReadRoutes();
            Show(Status.Ready, detail);
        }
    });

    private async Task Run(Func<Task> action)
    {
        if (model.Busy)
            return;
        var previousOperation = log.Operation;
        log.Operation = Guid.NewGuid();
        model.Busy = true;
        model.Refresh();
        var reminder = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        reminder.Tick += (_, _) =>
        {
            model.Detail = "Still waiting for Windows. Keep this window open or see Windows recovery instructions.";
            model.Refresh();
        };
        reminder.Start();
        try { await action(); }
        catch (Exception ex) { ShowError("OperationFailed", "Operation stopped. Review Event Log for the failing stage.", ex); }
        finally
        {
            log.Operation = previousOperation;
            reminder.Stop();
            model.Busy = false;
            model.Refresh();
        }
    }

    private void Show(Status status, string message)
    {
        log.Record(status == Status.AttentionRequired ? Severity.Warn : Severity.Debug, "UI", status.ToString(),
            $"Application status changed to {status}.", message);
        model.Status = status switch
        {
            Status.ClosingGta => "Closing GTA",
            Status.AttentionRequired => "Attention Required",
            _ => status.ToString()
        };
        model.Detail = message;
        model.Refresh();
    }

    private void ShowError(string step, string message, Exception error)
    {
        log.Record(Severity.Error, "App", step, message, error: error);
        Show(Status.AttentionRequired, message + " " + error.Message);
    }

    private void ManualRecovery(object sender, RoutedEventArgs args) => MessageBox.Show(this,
        "Press Win+R, enter ncpa.cpl, then right-click each adapter CMM Guard disabled and select Enable. " +
        "Use the names in %ProgramData%\\CMMGuard\\restore.json and confirm any uncertain adapter yourself. " +
        "Alternatively, open PowerShell as administrator, run Get-NetAdapter -IncludeHidden and use " +
        "Enable-NetAdapter -Name 'exact adapter name' -Confirm for that adapter only. " +
        "Restart CMM Guard and select Enable Network to reconcile the journal.",
        "Windows network recovery", MessageBoxButton.OK, MessageBoxImage.Information);

    private void ConfirmClose(object? sender, CancelEventArgs args)
    {
        if (shutdownComplete)
            return;
        if (model.Busy || shutdownStarted)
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
        timer.Stop();
        hotkey?.Dispose();
        log.Record(Severity.Info, "App", "Shutdown", "CMM Guard is exiting.");
        log.Added -= AppendEvent;
        // Hold the window open without blocking the Dispatcher until pending records drain.
        args.Cancel = true;
        shutdownStarted = true;
        model.Busy = true;
        model.Refresh();
        _ = FinishShutdown();
    }

    private bool shutdownStarted;
    private bool shutdownComplete;

    private async Task FinishShutdown()
    {
        await Dispatcher.Yield(DispatcherPriority.Background);
        try { await log.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (TimeoutException) { }
        local?.Dispose();
        shutdownComplete = true;
        Close();
    }
}
