CMM Guard is a local Windows 10/11 x64 tool for reviewing and temporarily disconnecting the adapters that carry Internet routes. After verifying disconnection, it closes the configured GTA5.exe if it is running. **Enable Network** uses the local recovery journal to restore affected adapters, including after a restart.

This release provides a standalone, self-contained Windows x64 executable. It includes the .NET runtime. Visual Studio and a separate .NET runtime or SDK are unnecessary.

## Install and use

1. Download **CMMGuard-v0.2.0-win-x64.exe**, or extract the ZIP and use **CMMGuard.exe**. Compare the download's SHA-256 against **SHA256SUMS.txt**. In PowerShell, run `Get-FileHash -Algorithm SHA256 -LiteralPath .\CMMGuard-v0.2.0-win-x64.exe`.
2. Keep the executable in a folder you control, launch it, and approve Windows UAC. Adapter control requires administrator permissions.
3. Review the detected GTA5.exe and routing adapters. Configure a hotkey if needed. The default is **Ctrl+Alt+F10**.
4. To check the shortcut while GTA has focus, select **Test hotkey** in **Setup** while disarmed. The 60-second test logs matches and leaves the network and game unchanged. For an actual operation, select **Arm**, then press the hotkey or click **CMM Save Quick Button**. Focused gameplay can use the passive Raw Input fallback.
5. Select **Enable Network** to restore the adapters from the journal. **Progress** shows the current operation. **Event Log** and **Diagnostic Check** provide local details. Copy or export the log before closing if you need to keep it.

Settings and the recovery journal are stored under `%ProgramData%\CMMGuard`. Keep that folder when upgrading. Event Log entries are kept in memory unless you export or copy them. If recovery is needed without the app, press **Win+R**, enter `ncpa.cpl`, and enable only the affected adapter you identified from `restore.json`.

## Limitations and security

- Disconnecting an adapter can interrupt VPNs and other applications. CMM Guard verifies default and split-default routes, so unusual VPN or routing setups may need manual review. Windows provider support can vary by adapter.
- GTA Online challenge progress preservation is unverified.
- This build is unsigned. Microsoft Defender SmartScreen may show a warning. Verify the origin and checksum and keep Windows security checks enabled.
