# CMM Guard

CMM Guard is a local Windows 10/11 tool. Once armed, it disables the network adapters you reviewed, verifies the resulting default-route state, and then force-closes the GTA5.exe you configured if it is running. Use **Enable Network** to restore the adapters from the local recovery journal. The tool works offline and needs no account or service.

Disabling an adapter can interrupt VPNs and other applications. GTA Online challenge progress preservation is unverified. The old P2P experiment remains on the historical `feature/p2p-spike` branch.

## Build and run

Install the .NET 10 SDK on a supported Windows 10/11 system. Use a Windows account that can approve elevation.

```powershell
dotnet restore CMMGuard.slnx
dotnet build CMMGuard.slnx -c Release --no-restore
dotnet test CMMGuard.slnx -c Release --no-build
Start-Process .\src\CMMGuard.Windows\bin\Release\net10.0-windows\CMMGuard.Windows.exe
```

Windows presents a UAC prompt because the application changes adapter state. Only approve it when launching a build you trust.

1. Browse to the installed `GTA5.exe`.
2. Save an available hotkey. The default is **Ctrl+Alt+F10**. If Windows rejects the combination, choose another.
3. Refresh the adapters if your network changed. Review the list and explicitly select each candidate when several appear. Select **Arm**, then press the hotkey or click **CMM Save Quick Button**. Each arm allows one attempt.
4. Use **Enable Network** after the operation or on the next launch. If the journal shows an uncertain disable, confirm the adapter's current administrative state before approving its recovery.

## Event Log and diagnostics

The main window shows the latest 1,000 events. Select **Debug** to include WMI queries, GUID binding, native status checks and route verification. Select an event and expand **Selected event details** for its full exception stack. **Diagnostic Check** reads adapter state and routes, checks keyed WMI binding for routing adapters, and reports the current privilege and last hotkey registration result. It can run when an operation needs attention.

**Copy Log** and **Export Log** use the current view and redact diagnostic details by default. Keep **Include private diagnostic details** clear when sharing logs publicly. Enable it only when you intend to share full traces and local metadata. **Clear View** leaves saved logs and recovery data intact. Local daily JSON-line logs are stored under `%ProgramData%\CMMGuard\logs`, with 4 MiB rotation and 14-day retention on startup. If file logging fails, the live log remains available. Older v0.1 `operations.jsonl` files remain in the data directory.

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

Repeat only for adapters you confirmed CMM Guard disabled. Journal entries with `Step` 2 are confirmed disables. Step 1 is uncertain and requires your judgment. Steps 0 and 3 need no action. Restart CMM Guard and select **Enable Network** to reconcile the journal if it is readable. If a journal is corrupt, keep a copy for diagnosis and move it out of the CMMGuard folder only after completing manual recovery. The recovery journal and local log folder require administrator access.

If the WMI provider is slow, keep the application open until it reports the outcome. If an adapter is missing, reconnect it before retrying. If GTA access or image verification fails, the network journal remains available for recovery.

See [architecture](docs/ARCHITECTURE.md), [security and release guidance](docs/SECURITY.md), and the [Windows test checklist](docs/TESTING.md).
