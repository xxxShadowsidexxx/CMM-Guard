using System.ComponentModel;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using CMMGuard.Core;
using Microsoft.Win32;
using NetworkChange = System.Net.NetworkInformation.NetworkChange;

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
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    // Windows raises several address events per change; wait for them to settle before re-reading routes.
    private readonly DispatcherTimer networkSettle = new() { Interval = TimeSpan.FromSeconds(2) };
    private WindowsNetwork network = null!;
    private LocalStorage? local;
    private IJournal? journal;
    private Guard? guard;
    private GlobalHotkey? hotkey;
    private RawKeyboard? rawKeyboard;
    private long? lastActivation;
    // A user-started, time-limited check that only reports which input path delivers the hotkey.
    private readonly DispatcherTimer hotkeyTest = new() { Interval = TimeSpan.FromSeconds(60) };
    private int testHotkeyHits;
    private int testRawHits;
    private Settings settings = Settings.Default;
    private bool registered;
    private bool monitoring;
    private bool syncingGames;
    private string operationName = "";
    private string? lastGameStatus;
    private bool routesVerified;
    private bool closeAfterPause;
    private string? readinessReason;
    private Guid? recoveryReadyId;
    private int networkRevision;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = model;
        timer.Tick += async (_, _) => await CheckGame();
        hotkeyTest.Tick += (_, _) => EndHotkeyTest("finished after 60 seconds");
        networkSettle.Tick += async (_, _) =>
        {
            networkSettle.Stop();
            if (!model.Busy && !model.Recovery && model.Available)
                await Run(() => ReadRoutes(automatic: true));
            else if (model.Busy && !model.Recovery)
                networkSettle.Start();
        };
    }

    private async void Initialize(object sender, RoutedEventArgs args)
    {
        Exception? storageFailure = null;
        try { local = new LocalStorage(); }
        catch (Exception ex) { storageFailure = ex; }
        AttachLog();
        network = new WindowsNetwork(log);
        log.Record(Severity.Info, "App", "Startup", "CMM Guard v0.3.0 started. The event log is kept in this window only.");
        var recovery = false;
        try
        {
            RecordPermissions();
            if (storageFailure is not null)
                ExceptionDispatchInfo.Capture(storageFailure).Throw();
            journal = new FileJournal(local!.PathFor("restore.json"));
            guard = new Guard(network, new WindowsGame(log), journal,
                report => _ = Dispatcher.BeginInvoke(() => OnReport(report)), log);

            var source = (HwndSource)PresentationSource.FromVisual(this);
            source.AddHook(ReceiveHotkey);
            hotkey = new GlobalHotkey(source.Handle, log);
            rawKeyboard = new RawKeyboard(source.Handle, log);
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
            model.Available = true;
            recovery = await UpdateRecovery();
            NetworkChange.NetworkAddressChanged += NetworkChanged;
            NetworkChange.NetworkAvailabilityChanged += NetworkChanged;
            timer.Start();
            try { Register(settings); }
            catch (Exception ex) { ShowError("HotkeyStartupFailed", "Choose another hotkey in Setup.", ex); }
            if (recovery)
            {
                log.Record(Severity.Warn, "UI", "RecoveryRequired", "An interrupted operation needs recovery.");
                Show(Status.RecoveryRequired, "Interrupted operation detected. Select Enable Network when you are ready to reconnect.");
            }
            else
                await ReadRoutes();
            await DetectGame();
            await CheckGame();
        }
        catch (Exception ex)
        {
            ShowError("StartupFailed", "Startup checks need attention.", ex);
        }
        finally
        {
            model.Busy = false;
            UpdateSetup(collapseIfReady: true);
            EvaluateReadiness();
        }
    }

    // ---------- Hotkey and triggers ----------

    private nint ReceiveHotkey(nint hwnd, int message, nint wparam, nint lparam, ref bool handled)
    {
        if (message == GlobalHotkey.Message && wparam == GlobalHotkey.Id)
        {
            handled = true;
            log.Record(Severity.Info, "Hotkey", "WM_HOTKEY",
                $"Global hotkey received. State={model.State}; registered={registered}.");
            if (hotkey?.Matches(lparam) != true)
                log.Record(Severity.Warn, "Hotkey", "TriggerIgnored", "The received chord does not match the active registration.");
            else if (model.HotkeyTesting)
                TestHit(raw: false);
            else
                Activate("Global hotkey");
        }
        else if (message == RawKeyboard.Message && rawKeyboard?.Matches(lparam) == true)
        {
            // Not handled: WPF passes WM_INPUT on to DefWindowProc, which releases the raw input data.
            if (model.HotkeyTesting)
                TestHit(raw: true);
            else
            {
                log.Record(Severity.Info, "Hotkey", "RawInputMatched",
                    "Configured chord seen through the background Raw Input fallback (works while GTA has focus).");
                Activate("Raw Input hotkey");
            }
        }
        return 0;
    }

    private void Activate(string source)
    {
        var now = Environment.TickCount64;
        if (Activation.IsDuplicate(lastActivation, now))
        {
            log.Record(Severity.Debug, "Hotkey", "TriggerIgnored", $"{source} repeated the same press.");
            return;
        }
        // Consume ignored presses too. They must not be replayed as readiness changes.
        lastActivation = now;
        var reason = Activation.BlockReason(model.State, model.HotkeyTesting, model.Busy);
        if (!registered)
            reason = "The hotkey is not registered.";
        if (reason is not null)
        {
            log.Record(Severity.Debug, "Hotkey", "TriggerIgnored", reason);
            return;
        }
        _ = Trigger(source);
    }

    private void SyncRawKeyboard()
    {
        if (rawKeyboard is null)
            return;
        // Hold the detector through an operation so it still sees the configured key's release.
        if (registered && (model.State == Status.Ready || model.HotkeyTesting || (model.Busy && rawKeyboard.Active)))
        {
            if (!rawKeyboard.Active)
                rawKeyboard.Start(settings);
        }
        else
            rawKeyboard.Stop();
    }

    private void TestHotkey(object sender, RoutedEventArgs args)
    {
        if (model.HotkeyTesting)
        {
            EndHotkeyTest("stopped by the user");
            return;
        }
        if (model.Busy || model.Recovery || !registered)
            return;
        testHotkeyHits = testRawHits = 0;
        model.HotkeyTesting = true;
        EvaluateReadiness();
        hotkeyTest.Start();
        Tabs.SelectedIndex = 1;
        log.Record(Severity.Info, "Hotkey", "HotkeyTestStarted",
            $"Hotkey test for 60 seconds ({model.Hotkey}). Switch to GTA and press it. Nothing will be disabled or closed.");
        Show(Status.NotReady, "Hotkey test running for 60 seconds. Nothing will be disabled or closed.");
    }

    private void TestHit(bool raw)
    {
        lastActivation = Environment.TickCount64;
        if (raw) testRawHits++; else testHotkeyHits++;
        log.Record(Severity.Info, "Hotkey", "HotkeyTestReceived", raw
            ? "Received through Raw Input (this path works while GTA has focus). No action taken."
            : "Received through RegisterHotKey (WM_HOTKEY). No action taken.");
        Show(Status.NotReady, $"Hotkey test: press received ({testHotkeyHits} via RegisterHotKey, {testRawHits} via Raw Input). Nothing was disabled.");
    }

    private void EndHotkeyTest(string why)
    {
        if (!model.HotkeyTesting)
            return;
        hotkeyTest.Stop();
        model.HotkeyTesting = false;
        if (testHotkeyHits + testRawHits == 0)
        {
            log.Record(Severity.Warn, "Hotkey", "HotkeyTestNoInput",
                $"Hotkey test {why}: no press reached CMM Guard. Try another combination such as Ctrl+Shift+F8. " +
                "Overlays such as NVIDIA (Alt+F9/Alt+F10), Discord or Steam may take the shortcut first.");
            model.Operation = "Hotkey test: no press reached CMM Guard. Try another combination in Setup.";
        }
        else
        {
            log.Record(Severity.Info, "Hotkey", "HotkeyTestEnded",
                $"Hotkey test {why}: {testHotkeyHits} via RegisterHotKey, {testRawHits} via Raw Input.");
            model.Operation = $"Hotkey test {why}. Received {testHotkeyHits} via RegisterHotKey and {testRawHits} via Raw Input.";
        }
        EvaluateReadiness();
    }

    private Task Trigger(string source) => Run(async () =>
    {
        log.Record(Severity.Info, "Hotkey", "TriggerAccepted", $"{source} accepted.");
        model.OperationNotice = Notice.None;
        Show(Status.Disconnecting, "Checking GTA5.exe and the reviewed routing adapters.");
        var selected = model.Choices.Where(c => c.Selected).Select(c => c.Id).ToArray();
        if (!await Task.Run(() => File.Exists(settings.GamePath)))
            throw new FileNotFoundException("The selected GTA5.exe is no longer available. Browse to it again.");
        await guard!.DisconnectAsync(selected, settings.GamePath);
        await CompleteNetworkOperation();
    });

    private async void Restore(object sender, RoutedEventArgs args)
    {
        if (model.State == Status.RecoveryCountdown)
        {
            if (guard!.RequestImmediateRestore())
            {
                Show(Status.Restoring, "Starting the requested network restoration.");
            }
            return;
        }
        await RestoreNetwork();
    }

    private Task RestoreNetwork() => Run(async () =>
    {
        model.OperationNotice = Notice.None;
        var approved = model.Uncertain.Where(c => c.Selected).Select(c => c.Id).ToHashSet();
        if (approved.Count > 0)
            log.Record(Severity.Warn, "UI", "UncertainApproved", $"User approved recovery of {approved.Count} uncertain adapter(s).");
        await guard!.RestoreAsync(approved);
        await CompleteNetworkOperation();
    });

    private async Task CompleteNetworkOperation()
    {
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        model.RemainingSeconds = null;
        if (await UpdateRecovery())
        {
            if (model.State != Status.RecoveryRequired)
                Show(Status.RecoveryRequired, model.Detail + " Select Enable Network when you are ready to reconnect.");
            return;
        }

        // Re-check the actual topology before accepting another hotkey.
        await ReadRoutes(automatic: true);
    }

    // ---------- Diagnostics ----------

    private void RecordPermissions()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        log.Record(elevated ? Severity.Info : Severity.Warn, "Windows", "Permissions",
            $"Administrator token active: {elevated}. UAC is managed by Windows.");
    }

    private async void DiagnosticCheck(object sender, RoutedEventArgs args) => await Run(async () =>
    {
        Tabs.SelectedIndex = 1;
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
        var gameOk = File.Exists(settings.GamePath);
        log.Record(gameOk ? Severity.Info : Severity.Warn, "Diagnostics", "GamePath",
            gameOk ? "The selected GTA5.exe exists." : "No existing GTA5.exe is selected.", settings.GamePath);
        log.Record(Severity.Info, "Diagnostics", "CheckComplete",
            $"Read {snapshot.Adapters.Count} adapters and {snapshot.Routes.Count} matching routes. Windows state was unchanged.");
    });

    // ---------- Routing adapters ----------

    private void NetworkChanged(object? sender, EventArgs args) => Dispatcher.BeginInvoke(() =>
    {
        networkRevision++;
        routesVerified = false;
        if (!model.Busy)
            EvaluateReadiness();
        networkSettle.Stop();
        networkSettle.Start();
    });

    private async void Refresh(object sender, RoutedEventArgs args) => await Run(() => ReadRoutes());

    /// <summary>
    /// Reads the routing adapters. Automatic refreshes (after a Windows network change) stay quiet when nothing
    /// changed and keep the user's selections for adapters that are still present.
    /// </summary>
    private async Task ReadRoutes(bool automatic = false)
    {
        routesVerified = false;
        var revision = networkRevision;
        IReadOnlyList<Adapter> candidates;
        try
        {
            if (!automatic)
            {
                log.Record(Severity.Info, "UI", "AdapterRefresh", "Refreshing selectable routing adapters.");
                model.NetworkStatus = "Checking Windows routing tables…";
                model.Refresh();
            }
            candidates = await Task.Run(() => network.Snapshot().Candidates());
        }
        catch (Exception ex) when (automatic)
        {
            log.Record(Severity.Warn, "Network", "AutoRefreshFailed", "Network changed, but the routes could not be read yet.", error: ex);
            model.NetworkStatus = "Windows could not verify the routing adapters. Retrying shortly.";
            networkSettle.Start();
            return;
        }

        if (revision != networkRevision)
            return;
        routesVerified = true;

        var previousChoices = model.Choices.ToDictionary(c => c.Id, c => c.Selected);
        model.Choices.Clear();
        if (automatic)
            log.Record(Severity.Info, "Network", "AutoRefresh", "Windows reported a network change; routing adapters updated.");
        foreach (var adapter in candidates)
        {
            model.Choices.Add(new(adapter.Id, $"{adapter.Name} · interface {adapter.Index}")
            {
                Selected = previousChoices.TryGetValue(adapter.Id, out var selected) ? selected : candidates.Count == 1
            });
            log.Record(Severity.Info, "Network", "AdapterCandidate", $"Routing adapter: {adapter.Name} · interface {adapter.Index}.",
                adapter.Id.ToString("B"));
        }
        model.NetworkStatus = candidates.Count switch
        {
            0 => "Windows has no enabled default or split-default route adapters.",
            1 => "One routing adapter: " + candidates[0].Name + ".",
            _ => "Several routing adapters. Tick each one in Setup to proceed."
        };
        log.Record(candidates.Count == 0 ? Severity.Warn : Severity.Info, "Network", "AdapterSummary", model.NetworkStatus);

        if (candidates.Count == 0)
            networkSettle.Start();
        UpdateSetup(collapseIfReady: false);
    }

    private void AdapterTicked(object sender, RoutedEventArgs args)
    {
        if (sender is System.Windows.Controls.CheckBox { DataContext: AdapterChoice item } checkbox)
            log.Record(Severity.Info, "UI", "AdapterSelection", $"Adapter selection changed to {checkbox.IsChecked == true}.",
                $"{item.Label} ({item.Id:B})");
        UpdateSetup(collapseIfReady: false);
        EvaluateReadiness();
    }

    // ---------- GTA5.exe ----------

    /// <summary>Finds GTA5.exe automatically and selects it when no valid copy is saved yet.</summary>
    private async Task DetectGame()
    {
        log.Record(Severity.Info, "Game", "DiscoveryStarted",
            "Searching for GTA5.exe: running game, Rockstar and installed-program registry keys, Steam, Epic, default folders.");
        var installs = await Task.Run(() => GameLocator.Find(message =>
            log.Record(Severity.Debug, "Game", "DiscoverySource", message)));

        var saved = File.Exists(settings.GamePath) ? Path.GetFullPath(settings.GamePath) : null;
        if (saved is null && settings.GamePath.Length > 0)
            log.Record(Severity.Warn, "Game", "SavedPathMissing", "The saved GTA5.exe no longer exists.", settings.GamePath);
        var list = installs.ToList();
        if (saved is not null && !list.Any(i => SamePath(i.Path, saved)))
            list.Insert(0, new(saved, "selected earlier"));

        var choice = saved is not null
            ? list.First(i => SamePath(i.Path, saved))
            : list.FirstOrDefault(i => i.Source == "running") ?? list.FirstOrDefault();
        SetInstalls(list, choice);

        if (list.Count == 0)
            log.Record(Severity.Warn, "Game", "DiscoveryEmpty", "GTA5.exe was not found automatically. Use Browse… in Setup.");
        else if (saved is null && choice is not null)
        {
            if (SaveGame(choice.Path))
                log.Record(Severity.Info, "Game", "AutoSelected", $"GTA5.exe selected automatically ({choice.Source})." +
                    (list.Count > 1 ? $" {list.Count} copies found; pick another in Setup if needed." : ""), choice.Path);
        }
        else
            log.Record(Severity.Info, "Game", "DiscoveryComplete", $"{list.Count} GTA5.exe location(s) known; keeping the saved one.", saved);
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
            log.Record(Severity.Info, "Settings", "GamePathSaved", "The GTA5.exe path was selected and saved.");
            model.Refresh();
            return true;
        }
        catch (Exception ex)
        {
            ShowError("GamePathSaveFailed", "Could not save the game path.", ex);
            return false;
        }
    }

    private void GameSelected(object sender, System.Windows.Controls.SelectionChangedEventArgs args)
    {
        if (syncingGames || Games.SelectedItem is not GameInstall install || SamePath(install.Path, settings.GamePath))
            return;
        SaveGame(install.Path);
        UpdateSetup(collapseIfReady: false);
        EvaluateReadiness();
    }

    private async void FindGame(object sender, RoutedEventArgs args) => await Run(DetectGame);

    private void Browse(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Filter = "GTA5.exe|GTA5.exe", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true)
            return;
        if (!string.Equals(Path.GetFileName(dialog.FileName), "GTA5.exe", StringComparison.OrdinalIgnoreCase))
        {
            Show(model.State, "Select a file named GTA5.exe.");
            return;
        }
        if (!SaveGame(Path.GetFullPath(dialog.FileName)))
            return;
        var install = model.Installs.FirstOrDefault(i => SamePath(i.Path, settings.GamePath))
            ?? new GameInstall(settings.GamePath, "selected manually");
        SetInstalls(model.Installs.Contains(install) ? model.Installs.ToList() : model.Installs.Prepend(install).ToList(), install);
        UpdateSetup(collapseIfReady: false);
        EvaluateReadiness();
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
        catch (Exception ex)
        {
            model.GameStatus = "GTA status unavailable.";
            log.Record(Severity.Warn, "Game", "StatusReadFailed", "Could not read GTA process status.", error: ex);
        }
        finally
        {
            monitoring = false;
            if (model.GameStatus != lastGameStatus)
            {
                lastGameStatus = model.GameStatus;
                log.Record(Severity.Info, "Game", "Status", model.GameStatus);
            }
            if (!model.Busy)
                EvaluateReadiness();
            model.Refresh();
        }
    }

    // ---------- Settings ----------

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
            UpdateSetup(collapseIfReady: false);
        }
        model.Refresh();
        return model.Recovery;
    }

    private void SaveHotkey(object sender, RoutedEventArgs args)
    {
        EndHotkeyTest("ended because the hotkey changed");
        var next = settings with
        {
            Ctrl = Ctrl.IsChecked == true,
            Alt = Alt.IsChecked == true,
            Shift = Shift.IsChecked == true,
            Key = Keys.SelectedItem as string ?? ""
        };
        var result = HotkeyUpdate.Apply(settings, next, Register, candidate => local!.Save(candidate));
        if (result.Saved)
        {
            settings = next;
            log.Record(Severity.Info, "Hotkey", "HotkeyReRegistered", "The new hotkey and Raw Input configuration were applied.");
        }
        else
        {
            log.Record(Severity.Error, "Hotkey", "HotkeySaveFailed",
                "The new hotkey could not be saved.", error: result.Error);
            if (result.RollbackError is not null)
                log.Record(Severity.Error, "Hotkey", "HotkeyRollbackFailed",
                    "The previous hotkey could not be restored.", error: result.RollbackError);
            model.Operation = result.Registered
                ? "The new shortcut could not be applied. Your previous shortcut is still active."
                : "No shortcut could be registered. Choose another combination in Setup.";
            Ctrl.IsChecked = settings.Ctrl;
            Alt.IsChecked = settings.Alt;
            Shift.IsChecked = settings.Shift;
            Keys.SelectedItem = settings.Key;
        }
        registered = result.Registered;
        UpdateSetup(collapseIfReady: false);
        EvaluateReadiness(result.Saved ? null : model.Operation);
    }

    private void Register(Settings candidate)
    {
        registered = false;
        try
        {
            if (!hotkey!.Apply(candidate))
                throw new InvalidOperationException("Choose a supported key and at least one modifier.");
            // Validate both registrations before saving. Keep the listener only in eligible states.
            rawKeyboard!.Start(candidate);
            registered = true;
        }
        finally
        {
            model.Hotkey = registered
                ? "Hotkey: " + (candidate.Ctrl ? "Ctrl+" : "") + (candidate.Alt ? "Alt+" : "") +
                    (candidate.Shift ? "Shift+" : "") + candidate.Key
                : "Hotkey: not registered";
            model.Refresh();
        }
    }

    private bool GameConfigured() => File.Exists(settings.GamePath) &&
        string.Equals(Path.GetFileName(settings.GamePath), "GTA5.exe", StringComparison.OrdinalIgnoreCase);

    private void EvaluateReadiness(string? detail = null)
    {
        if (model.Busy)
            return;
        var readiness = Readiness.Evaluate(model.Recovery, model.Available, model.HotkeyTesting, registered,
            GameConfigured(), routesVerified, model.Choices.Count > 0 && model.Choices.All(c => c.Selected));
        if (model.State != readiness.Status || readinessReason != readiness.Message)
        {
            readinessReason = readiness.Message;
            log.Record(Severity.Info, "UI", readiness.Status == Status.Ready ? "AutoReadyEnabled" : "AutoReadyUnavailable", readiness.Message);
            var preserveRecovery = model.State == Status.RecoveryRequired && readiness.Status == Status.RecoveryRequired;
            if (!preserveRecovery)
                Show(readiness.Status, detail ?? readiness.Message);
        }
        else if (detail is not null)
            Show(readiness.Status, detail);
        try { SyncRawKeyboard(); }
        catch (Exception ex)
        {
            registered = false;
            model.Hotkey = "Hotkey: not registered";
            log.Record(Severity.Error, "Hotkey", "RawInputUnavailable",
                "The fullscreen hotkey fallback could not start.", error: ex);
            Show(Status.NotReady, "The fullscreen hotkey fallback could not start. Save your shortcut again in Setup.");
        }

        if (model.State == Status.Ready && recoveryReadyId is { } transactionId)
        {
            var previous = log.Operation;
            log.Operation = transactionId;
            log.Record(Severity.Info, "UI", "ReadyRestored", "CMM Guard is ready for the next operation.");
            log.Operation = previous;
            recoveryReadyId = null;
            Show(Status.Ready, "Network Restored. CMM Guard is ready for the next operation.");
        }
    }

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

    // ---------- Operation plumbing and status ----------

    private async Task Run(Func<Task> action)
    {
        if (model.Busy)
            return;
        var previousOperation = log.Operation;
        log.Operation = Guid.NewGuid();
        model.Busy = true;
        if (model.State == Status.Ready)
            Show(Status.NotReady, "Checking the current configuration.");
        model.Refresh();
        var reminder = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        reminder.Tick += (_, _) =>
        {
            if (model.State == Status.RecoveryCountdown)
                return;
            model.Detail = "Still waiting for Windows. Keep this window open or see Windows recovery instructions.";
            log.Record(Severity.Warn, "UI", "StillWaiting", model.Detail);
            model.Refresh();
        };
        reminder.Start();
        try { await action(); }
        catch (Exception ex) { ShowError("OperationFailed", "Operation stopped. Review Event Log for the failing stage.", ex); }
        finally
        {
            reminder.Stop();
            model.Busy = false;
            var notice = model.OperationNotice;
            var detail = notice switch
            {
                Notice.NetworkRestored when !model.Recovery =>
                    "Network Restored. Checking readiness for the next operation.",
                Notice.GameMissing => "GTA5.exe is not running. No action was taken.",
                _ when model.State == Status.Error => model.Detail,
                _ => null
            };
            EvaluateReadiness(detail);
            if (!model.Recovery)
                model.OperationNotice = Notice.None;
            UpdateSetup(collapseIfReady: false);
            log.Operation = previousOperation;
            if (closeAfterPause)
            {
                closeAfterPause = false;
                _ = Dispatcher.BeginInvoke(Close);
            }
        }
    }

    private void OnReport(Report report)
    {
        if (report.Stage is { } stage)
            UpdateStep(stage, report.State, report.Message);

        if (report.RemainingSeconds is { } seconds)
            model.RemainingSeconds = seconds;
        if (report.Notice != Notice.None)
            model.OperationNotice = report.Notice;
        if (report.TransactionId is { } id && report.Notice == Notice.NetworkRestored)
            recoveryReadyId = id;
        if (report.Status is Status.RecoveryCountdown or Status.RecoveryRequired)
            model.Recovery = true;

        if (operationName.Length > 0 && report.Status is Status.RecoveryCountdown or Status.NotReady or Status.RecoveryRequired or Status.Error)
        {
            var failed = report.Status is Status.RecoveryRequired or Status.Error;
            model.Operation = $"{operationName} — {(failed ? "stopped, attention required" : "completed")}";
            if (failed)
            {
                for (var i = 0; i < model.Steps.Count; i++)
                    if (model.Steps[i].Mark is "·" or "›")
                        model.Steps[i] = Row(model.Steps[i], model.Steps[i].Mark == "›" ? StageState.Failed : null, "not started");
            }
            operationName = "";
        }
        Show(report.Status, report.Message);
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

    private void Show(Status status, string message)
    {
        if (model.State != status)
            log.Record(status is Status.RecoveryRequired or Status.Error ? Severity.Warn : Severity.Debug,
                "UI", status.ToString(), $"Application status changed to {status}.", message);
        model.State = status;
        model.Detail = message;
        model.Refresh();
    }

    private void ShowError(string step, string message, Exception error)
    {
        log.Record(Severity.Error, "App", step, message, error: error);
        Show(model.Recovery ? Status.RecoveryRequired : Status.Error, message + " " + error.Message);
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
            if (model.State == Status.RecoveryCountdown && guard?.PauseCountdown() == true)
                closeAfterPause = true;
            else
                Show(model.State, "Wait for the current operation before closing CMM Guard.");
            return;
        }

        if (model.Recovery)
        {
            var choice = MessageBox.Show(this,
                "Network recovery is pending. Select Yes to restore the network now, No to exit and keep the recovery journal " +
                "(the adapters may remain disabled), or Cancel to keep CMM Guard open.",
                "Network recovery pending", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            if (choice != MessageBoxResult.No)
            {
                args.Cancel = true;
                if (choice == MessageBoxResult.Yes)
                    _ = Dispatcher.BeginInvoke((Action)(() => _ = RestoreNetwork()));
                return;
            }
        }
        log.Record(Severity.Info, "App", "Shutdown", "CMM Guard is exiting.");
        log.Added -= AppendEvent;
        NetworkChange.NetworkAddressChanged -= NetworkChanged;
        NetworkChange.NetworkAvailabilityChanged -= NetworkChanged;
        networkSettle.Stop();
        hotkeyTest.Stop();
        timer.Stop();
        rawKeyboard?.Dispose();
        hotkey?.Dispose();
        local?.Dispose();
    }
}
