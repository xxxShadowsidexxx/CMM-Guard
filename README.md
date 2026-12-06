# CMM Guard

CMM Guard is a local Windows 10/11 x64 tool. Once configuration is valid, it is ready automatically. The configured hotkey verifies the running GTA5.exe, disconnects the reviewed routing adapters, and then closes the verified game process. Ten seconds after Windows confirms the game exited, CMM Guard restores the recorded adapters. If the game is still running or its exit cannot be confirmed, restoration requires your explicit request.

Disconnecting an adapter can interrupt VPNs and other applications. GTA Online challenge progress preservation is unverified. The tool works offline and needs no account or service.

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

1. In **Setup**, review the selected `GTA5.exe`. CMM Guard searches the running game, Rockstar and installed-program records, Steam and Epic libraries, and common folders. Use **Find** or **Browse** to choose a different installation. The app verifies the running image against your selection before disconnecting anything.
2. The default hotkey is **Ctrl+Alt+F10**. Changes take effect when saved. If the new combination is unavailable, the previous shortcut is restored when possible. To check the hotkey while GTA has focus, select **Test hotkey**. During the 60-second test the network and game remain untouched.
3. Review the routing adapters. A single adapter is selected automatically. With several, select each current candidate. Windows route changes trigger a fresh check. When setup is valid, the status shows **Ready** automatically.
4. Press the hotkey with GTA running. The app writes a recovery journal before changing any adapter. If the game is absent, it leaves Windows unchanged. After a confirmed game exit, the app displays a ten-second countdown and restores the adapters automatically. **Enable Network Now** ends the countdown and starts restoration at your request.
5. If game termination fails or cannot be verified, the app keeps the network disconnected and shows **Recovery Required**. Close the game and use **Enable Network** when you are ready to reconnect. If the journal shows an uncertain disable, confirm the adapter before approving it. Restarting CMM Guard offers explicit recovery instead of automatically reconnecting.

## Event Log and diagnostics

The **Event Log** tab shows the latest 1,000 events. The log is kept in memory only, by design. When the buffer is full, the oldest non-error events are dropped first. Select **Debug** to include WMI queries, GUID binding, native status checks and route verification. Select an event and expand **Selected event details** for its full exception stack. **Diagnostic Check** reads adapter state and routes, checks keyed WMI binding for routing adapters, and reports the current privilege and last hotkey registration result. It can run when an operation needs attention.

**Copy Log** and **Export Log** use the current view and redact diagnostic details by default. Keep **Include private diagnostic details** clear when sharing logs publicly. Enable it only when you intend to share full traces and local metadata. **Clear View** only clears the view and leaves the recovery journal intact. Nothing is logged to disk automatically. Export the log before closing CMM Guard if you need it for a bug report. Older v0.1 `operations.jsonl` files, if any, remain in the data directory and are no longer written.

To check the no-game path, press the configured shortcut with GTA closed. The Event Log reports that the operation was ignored without touching the network. Use **Diagnostic Check** to collect read-only evidence before trying the actual adapter operation. See the [Windows v0.2 checklist](docs/TESTING.md#interactive-windows-verification).

## Recovery

Use **Enable Network** when **Recovery Required** appears. If you close the window with pending recovery, CMM Guard offers to restore now, keep the app open, or exit and retain the journal. **Network Restored** confirms adapter administrative state. Windows routing and Internet access may take longer to recover.

### Emergency recovery outside the app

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
