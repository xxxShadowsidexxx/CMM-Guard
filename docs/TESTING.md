# Testing CMM Guard

## Automated verification

Run on Windows with .NET 10:

```powershell
dotnet restore CMMGuard.slnx
dotnet build CMMGuard.slnx -c Release --no-restore
dotnet test CMMGuard.slnx -c Release --no-build
dotnet run --project tests/CMMGuard.Windows.Probe -c Release --no-build
```

The solution retains the routing, recovery journal, hotkey, diagnostics, and GTA installation discovery tests. The v0.3 tests cover readiness changes, shortcut rollback, a game exiting independently, bounded termination retries, continued disconnection on an uncertain or failed exit, manual restoration, and restart or shutdown recovery. A fake monotonic clock verifies no restoration before the ten-second deadline, expiry, early recovery and the single-operation gate. The source-level UI test verifies that the obsolete controls are absent. GTA discovery tests with Windows paths should be run on Windows.

Windows CI runs the unit suite, a read-only WMI/IP Helper adapter probe, and release packaging checks. The package job validates the single-file x64 PE, assembly and product versions, UAC, ZIP extraction and checksums. No CI test modifies an adapter or interacts with a real GTA process.

For the candidate, download the **CMMGuard-v0.3.0-win-x64** artifact from the PR's **Package and release CMM Guard** check. Use its EXE or ZIP and verify `SHA256SUMS.txt`. Do not push the `v0.3.0` release tag until the interactive Windows checks below are complete.

## Interactive Windows verification

Use the packaged EXE on Windows 10/11 x64 with local console access and emergency recovery instructions available offline. Where possible, first launch it on a machine without a separately installed .NET 10 runtime and confirm the UAC prompt.

1. With no pending journal, confirm valid setup enters Ready on startup. Change the hotkey, including a conflicting combination, and check rollback. Change the GTA path or routing adapters and verify readiness updates. When multiple routes exist, verify all current candidates must be reviewed.
2. Open **Test hotkey**, switch to focused or fullscreen GTA, and press the shortcut. Confirm the Event Log reports the input path and both the network and game are untouched. Hold the shortcut past the end of the test; only a fresh press should be eligible. Check Ready returns after the test. With GTA closed, press the shortcut and verify the no-action notification and absence of a journal.
3. With the configured GTA5.exe running, press the hotkey once. Confirm adapter disable and route checks precede game termination. Verify the countdown begins after process exit and restoration starts after ten seconds. Press repeatedly during the operation and confirm no duplicate. After restore, independently inspect adapter administrative state and confirm Ready returns after the routing refresh.
4. Repeat, selecting **Enable Network Now** during the countdown. Verify one restoration request. In a separate run, close the app during countdown and confirm that exiting without restore retains the journal and that startup offers manual recovery.
5. In a safe test setup, exercise failed or uncertain process termination. Confirm there are no more than three attempts with a verified-running process, no automatic countdown, and a visible Enable Network button. Confirm manual recovery is possible even if the game remains running.
6. Test partial disable, failed restore, interrupted operations and manually reconciled journals. Confirm adapter identity and administrative state with `Get-NetAdapter -IncludeHidden` and inspect `Get-NetRoute`. Verify only the recorded adapters are restored. Confirm the Event Log includes the transaction ID, ordered stages and failure details.
