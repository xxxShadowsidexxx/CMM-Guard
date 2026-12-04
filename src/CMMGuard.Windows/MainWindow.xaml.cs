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
    private Guid[] armedAdapters = [];

    public MainWindow()
    {
        InitializeComponent();
        DataContext = model;
        timer.Tick += async (_, _) => await CheckGame();
    }

    private async void Initialize(object sender, RoutedEventArgs args)
    {
        try
        {
            local = new LocalStorage();
            journal = new FileJournal(local.PathFor("restore.json"));
            guard = new Guard(network, new WindowsGame(), journal, report =>
            {
                string? logError = null;
                try { local.Log(report); }
                catch (Exception ex) { logError = ex.Message; }
                Dispatcher.Invoke(() => Show(report.Status, logError is null
                    ? report.Message : report.Message + Environment.NewLine + "Log error: " + logError));
            });

            var source = (HwndSource)PresentationSource.FromVisual(this);
            source.AddHook(ReceiveHotkey);
            hotkey = new GlobalHotkey(source.Handle);
            try { settings = local.ReadSettings(); }
            catch (Exception ex) { Show(Status.AttentionRequired, "Settings could not be loaded: " + ex.Message); }
            Ctrl.IsChecked = settings.Ctrl;
            Alt.IsChecked = settings.Alt;
            Shift.IsChecked = settings.Shift;
            Keys.ItemsSource = GlobalHotkey.SupportedKeys;
            Keys.SelectedItem = settings.Key;
            model.GamePath = settings.GamePath;
            Register(settings);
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
            // Do not silently leave every button disabled after a startup failure.
            // Network operations remain locked; manual recovery information stays available.
            model.Available = false;
            model.NetworkStatus = "Initialization failed — network controls unavailable.";
            Show(Status.AttentionRequired, "Startup failed: " + ex.Message +
                Environment.NewLine + "Check administrator privileges and %ProgramData%\\CMMGuard. " +
                "Windows recovery instructions remain available.");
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
                _ = Trigger();
        }
        return 0;
    }

    private async void Refresh(object sender, RoutedEventArgs args) => await Run(ReadRoutes);

    private async Task ReadRoutes()
    {
        model.Choices.Clear();
        model.NetworkStatus = "Checking Windows routing tables…";
        model.Refresh();
        var candidates = await Task.Run(() => network.Snapshot().Candidates());
        foreach (var adapter in candidates)
            model.Choices.Add(new(adapter.Id, $"{adapter.Name} · interface {adapter.Index}") { Selected = candidates.Count == 1 });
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
        catch (Exception ex) { model.GameStatus = "GTA status unavailable: " + ex.Message; }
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
            model.Refresh();
        }
        catch (Exception ex) { Show(Status.AttentionRequired, ex.Message); }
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
            return;
        }

        armedAdapters = model.Choices.Select(c => c.Id).ToArray();
        model.Armed = true;
        Show(Status.Ready, "Armed for one operation. Use the hotkey or CMM Save Quick Button.");
    }

    private async void QuickTrigger(object sender, RoutedEventArgs args)
    {
        if (model.CanTrigger)
            await Trigger();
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
        var approved = model.Uncertain.Where(c => c.Selected).Select(c => c.Id).ToHashSet();
        await guard!.RestoreAsync(approved);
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
        catch (Exception ex) { Show(Status.AttentionRequired, ex.Message); }
        finally
        {
            reminder.Stop();
            model.Busy = false;
            model.Refresh();
        }
    }

    private void Show(Status status, string message)
    {
        model.Status = status switch
        {
            Status.ClosingGta => "Closing GTA",
            Status.AttentionRequired => "Attention Required",
            _ => status.ToString()
        };
        model.Detail = message;
        model.Refresh();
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
        timer.Stop();
        hotkey?.Dispose();
        local?.Dispose();
    }
}
