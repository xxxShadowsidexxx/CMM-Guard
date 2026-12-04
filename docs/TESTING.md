# Testing

## Automated

Run `dotnet test CMMGuard.slnx -c Release`. Core tests use fake Windows interfaces and a real temporary journal file. They cover IPv4/IPv6 and VPN split-default selection, unknown interfaces, changed routing, journal-before-mutation sequencing, partial disables, crash uncertainty, retries, concurrent triggers, a missing game, access denied and corrupt journal handling. They also check per-stage Progress reporting and that a failure is attributed to its stage, and they parse Steam `libraryfolders.vdf`/appmanifest and Epic manifests for game discovery. The Windows GitHub Actions workflow restores packages, builds WPF, and runs the same tests. It also runs a separate read-only probe on the runner's default-route interfaces to check WMI discovery, keyed binding, and IP Helper administrative state. The probe never requests a network change or accesses GTA.

The I225-V regression simulates the reported `InvalidOperationException` after journaling, verifies that GTA is untouched, and checks that Enable Network reconciles an already-enabled adapter without calling enable. Other unit tests cover partial and pre-invocation failures, lost or stale hotkey registrations, redaction, the in-memory log bound that keeps errors, and recovery after interruption.

## Manual Windows validation

Use Windows 10/11 with the .NET 10 SDK, local console access and a disposable VM or a PC whose network can safely be interrupted. Keep the [manual recovery steps](../README.md#manual-recovery) available offline.

1. Build and launch using the README. With no saved settings, verify GTA5.exe is found automatically for Steam, Rockstar and Epic installs and that Setup collapses once ready. Toggle Wi-Fi or a VPN and verify the adapter list refreshes by itself and an armed session disarms. Reject UAC once, then approve it. Verify the app starts disarmed, shows GTA status, lists expected routes, and can restart from its protected data directory.
2. Compare the IPv4, IPv6 and VPN routing adapters with `Get-NetRoute` and `Get-NetAdapter -IncludeHidden`. Test with Ethernet and Wi-Fi, then with a VPN. Verify an unreviewed route blocks the operation and a local-only or pre-disabled adapter is never changed.
3. Register a conflicting hotkey with another app. Verify CMM Guard reports the conflict, accepts another combination and remembers it after restarting. Verify the shortcut does nothing while disarmed. With the game fullscreen, arm once and press the shortcut. Check that the Progress panel shows Verification done before GTA5.exe, and that the Event Log lists each adapter as disabled and confirmed before the game closes. Repeat through the Quick Button.
4. While offline, use the keyboard to select **Enable Network**. Verify that only recorded adapters are enabled. Verify behavior also with GTA absent and with two matching process names or an unexpected image path in a controlled environment.
5. Interrupt the app from Task Manager during or after disconnection. Reopen it and verify recovery is offered before rearming. If the journal shows an uncertain adapter, verify it requires confirmation while disabled. Exercise `ncpa.cpl` or the documented PowerShell path and verify app reconciliation.
6. Simulate permission errors or remove a controllable adapter during recovery. Verify failures are visible and the journal remains until recovery succeeds. Restart with a malformed journal in a disposable VM to verify the app fails closed and offers access to the manual instructions.

Fullscreen hotkey behavior, UAC, actual route discovery and administrative changes, and real process termination all require this interactive Windows validation.

## v0.2 adapter failure and Event Log

1. On a disposable Windows 10/11 VM or a PC with local console access, keep the manual recovery instructions available offline. Do not attempt a real disable over your only remote connection. Run `Get-NetAdapter -IncludeHidden | Format-Table Name, InterfaceGuid, Status, AdminStatus` and `Get-NetRoute` before the test.
2. With GTA closed and its installed path configured, run **Diagnostic Check**. Set the log filter to **Debug**. Verify that WMI route discovery, IP Helper state, the keyed WMI binding and last hotkey-registration result are shown.
3. Arm and trigger through the Quick Button, then repeat via the hotkey after restoring. Check for `JournalPersisted`, `DisableRequested`, the provider code, `DisableVerified`, and then `GameLookup`. An absent game must produce `GameMissing`. Compare administrative state and routes in PowerShell before and after **Enable Network**.
4. If the Intel I225-V fails, expand the relevant error and retain the operation ID, failing method, stack, HRESULT, any WMI/Win32 status and independently observed adapter state. If it is already enabled, use Enable Network without approving the uncertain adapter. Verify the journal is reconciled and there is no `RestoreVerified` or enable API call for that adapter.
5. Scroll away from the latest event, run another check and verify that the panel keeps its scroll position. Exercise the severity filter, Clear View, Copy Log and Export Log. Confirm default exports omit machine-private details, that clearing the view preserves recovery data, and that no log file appears under `%ProgramData%\CMMGuard`.
6. Restart after an interrupted request, then test confirmed and explicitly approved uncertain recovery. Repeat with GTA fullscreen only after confirming the network recovery path in the disposable setup.
