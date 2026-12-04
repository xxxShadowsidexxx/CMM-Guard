# Testing

## Automated

Run `dotnet test CMMGuard.slnx -c Release`. Core tests use fake Windows interfaces and a real temporary journal file. They cover IPv4/IPv6 and VPN split-default selection, unknown interfaces, changed routing, journal-before-mutation sequencing, partial disables, crash uncertainty, retries, concurrent triggers, a missing game, access denied and corrupt journal handling, plus Steam `libraryfolders.vdf`/appmanifest and Epic manifest parsing for game discovery. The Windows GitHub Actions workflow restores packages, builds WPF and runs the same tests without administrator rights or credentials. These tests do not alter real adapters or exercise Windows UI and WMI.

## Manual Windows validation

Use Windows 10/11 with the .NET 10 SDK, local console access and a disposable VM or a PC whose network can safely be interrupted. Keep the [manual recovery steps](../README.md#manual-recovery) available offline.

1. Build and launch using the README. With no saved settings, verify GTA5.exe is found automatically for Steam, Rockstar and Epic installs and that Setup collapses once ready. Toggle Wi-Fi or a VPN and verify the adapter list refreshes by itself and an armed session disarms. Reject UAC once, then approve it. Verify the app starts disarmed, shows GTA status, lists expected routes, and can restart from its protected data directory.
2. Compare the IPv4, IPv6 and VPN routing adapters with `Get-NetRoute` and `Get-NetAdapter -IncludeHidden`. Test with Ethernet and Wi-Fi, then with a VPN. Verify an unreviewed route blocks the operation and a local-only or pre-disabled adapter is never changed.
3. Register a conflicting hotkey with another app. Verify CMM Guard reports the conflict, accepts another combination and remembers it after restarting. Verify the shortcut does nothing while disarmed. With the game fullscreen, arm once and press the shortcut. Check that the Progress panel shows Verification done before GTA5.exe, and that the Log panel lists each adapter as disabled and confirmed before the game closes. Repeat through the Quick Button.
4. While offline, use the keyboard to select **Enable Network**. Verify that only recorded adapters are enabled. Verify behavior also with GTA absent and with two matching process names or an unexpected image path in a controlled environment.
5. Interrupt the app from Task Manager during or after disconnection. Reopen it and verify recovery is offered before rearming. If the journal shows an uncertain adapter, verify it requires confirmation while disabled. Exercise `ncpa.cpl` or the documented PowerShell path and verify app reconciliation.
6. Simulate permission errors or remove a controllable adapter during recovery. Verify failures are visible and the journal remains until recovery succeeds. Restart with a malformed journal in a disposable VM to verify the app fails closed and offers access to the manual instructions.

Fullscreen hotkey behavior, UAC, actual route discovery and administrative changes, and real process termination all require this interactive Windows validation.
