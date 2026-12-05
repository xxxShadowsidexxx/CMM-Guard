# CMM Guard

CMM Guard is a local Windows 10/11 tool. Once armed, it disables the network adapters you reviewed, verifies the resulting default-route state, and then force-closes the GTA5.exe you configured if it is running. Use **Enable Network** to restore the adapters from the local recovery journal. The **Progress** panel marks each step of the current operation (routes, recovery journal, adapters, verification, GTA5.exe; or restore and journal cleanup) as done, skipped or failed, and the **Event Log** tab lists every action, Windows API result and verification with a timestamp. The log lives only in the window: it is not written to disk. Use **Copy Log** or **Export Log** to keep it. The tool works offline and needs no account or service.

Disabling an adapter can interrupt VPNs and other applications. GTA Online challenge progress preservation is unverified. The old P2P experiment remains on the historical `feature/p2p-spike` branch.

## Download and run

Download the standalone Windows 10/11 x64 executable or its ZIP from [GitHub Releases](https://github.com/xxxShadowsidexxx/CMM-Guard/releases). Verify the download against `SHA256SUMS.txt`, launch the executable, and approve UAC. The executable includes .NET. A separate .NET runtime, SDK or Visual Studio installation is unnecessary. The executable is unsigned and may trigger Microsoft Defender SmartScreen. Keep Windows security checks enabled.

Settings and the recovery journal are stored in `%ProgramData%\CMMGuard`. Keep this folder when upgrading.

## Build from source

Install the .NET 10 SDK on a supported Windows 10/11 system. Use a Windows account that can approve elevation.

```powershell
dotnet restore CMMGuard.slnx
dotnet build CMMGuard.slnx -c Release --no-restore
dotnet test CMMGuard.slnx -c Release --no-build
Start-Process .\src\CMMGuard.Windows\bin\Release\net10.0-windows\CMMGuard.exe
```

To produce one standalone `CMMGuard.exe` that runs without an installed .NET runtime:

```powershell
dotnet publish src\CMMGuard.Windows\CMMGuard.Windows.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none -p:DebugSymbols=false -p:PublishTrimmed=false -o publish\win-x64
```

Windows presents a UAC prompt because the application changes adapter state. Only approve it when launching a build you trust.

1. On start, CMM Guard looks for `GTA5.exe` by itself: the running game, the Rockstar Games and installed-programs registry keys, Steam libraries (`libraryfolders.vdf`, app 271590), Epic Games manifests and common default folders. It only reads these records. If no valid copy is saved yet, it selects the running copy, or else the first copy found. Pick another one in **Setup**, select **Find** to search again, or use **Browse…**. A running GTA5.exe from another folder is reported but never retargeted automatically.
2. The default hotkey is **Ctrl+Alt+F10**. If Windows rejects the combination, choose another in **Setup** and select **Save hotkey**.
3. Routing adapters refresh automatically when Windows reports a network change. A single adapter is selected automatically. With several, tick each one yourself. If the adapters change while armed, CMM Guard disarms. **Setup** collapses when everything is ready and opens when something needs you.
4. Select **Arm**, then press the hotkey or click **CMM Save Quick Button**. Each arm allows one attempt. GTA V blocks ordinary global hotkeys while it has focus. While armed, CMM Guard therefore also listens for your chord through passive Windows Raw Input. The game still receives every key, nothing is blocked, and keystrokes are neither stored nor logged. The listener stops when you disarm or when the operation starts. If a press arrives through both paths, it counts once. The Event Log shows which path fired (`WM_HOTKEY` or `RawInputMatched`). To check the hotkey without losing the network, select **Test hotkey** in Setup while disarmed. Then switch to GTA and press the hotkey within 60 seconds. The log reports each press received through RegisterHotKey or Raw Input, and nothing is disabled or closed.
5. **ENABLE NETWORK** appears when recovery is pending. If the journal shows an uncertain disable, confirm the adapter's current administrative state before approving its recovery.

## Event Log and diagnostics

The **Event Log** tab shows the latest 1,000 events. The log is kept in memory only, by design. When the buffer is full, the oldest non-error events are dropped first. Select **Debug** to include WMI queries, GUID binding, native status checks and route verification. Select an event and expand **Selected event details** for its full exception stack. **Diagnostic Check** reads adapter state and routes, checks keyed WMI binding for routing adapters, and reports the current privilege and last hotkey registration result. It can run when an operation needs attention.

**Copy Log** and **Export Log** use the current view and redact diagnostic details by default. Keep **Include private diagnostic details** clear when sharing logs publicly. Enable it only when you intend to share full traces and local metadata. **Clear View** only clears the view and leaves the recovery journal intact. Nothing is logged to disk automatically. Export the log before closing CMM Guard if you need it for a bug report. Older v0.1 `operations.jsonl` files, if any, remain in the data directory and are no longer written.

To reproduce the diagnostic scenario without GTA running, configure its installed path and close the game before arming in a safe Windows setup. Use **Diagnostic Check** to collect read-only evidence before trying the actual adapter operation. See the [Windows v0.2 checklist](docs/TESTING.md#v02-adapter-failure-and-event-log).

## Manual recovery

If the application is unavailable, open **Run** with Win+R, enter `ncpa.cpl`, and choose **Enable** on the affected adapter. You can also use an elevated PowerShell. Identify the adapter by its GUID in `%ProgramData%\CMMGuard\restore.json` before using its exact name.

```powershell
Get-NetAdapter -IncludeHidden | Format-Table Name, InterfaceDescription, InterfaceGuid, Status
$recordedGuid = [guid](Read-Host 'Enter the affected adapter GUID from the journal')
$adapter = @(Get-NetAdapter -IncludeHidden | Where-Object InterfaceGuid -eq $recordedGuid)
if ($adapter.Count -ne 1) { throw 'Expected exactly one adapter for the recorded GUID.' }
$adapter | Enable-NetAdapter -Confirm
```

Repeat only for adapters you confirmed CMM Guard disabled. Journal entries with `Step` 2 are confirmed disables. Step 1 is uncertain and requires your judgment. Steps 0 and 3 need no action. Restart CMM Guard and select **Enable Network** to reconcile the journal if it is readable. If a journal is corrupt, keep a copy for diagnosis and move it out of the CMMGuard folder only after completing manual recovery. The folder requires administrator access.

If the WMI provider is slow, keep the application open until it reports the outcome. If an adapter is missing, reconnect it before retrying. If GTA access or image verification fails, the network journal remains available for recovery.

See [architecture](docs/ARCHITECTURE.md), [security and release guidance](docs/SECURITY.md), and the [Windows test checklist](docs/TESTING.md).
