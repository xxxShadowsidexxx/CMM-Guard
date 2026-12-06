CMM Guard v0.3.0 is a local Windows 10/11 x64 tool. This self-contained build includes .NET. Launch the executable from a folder you control and approve UAC.

1. Review the selected GTA5.exe and routing adapters in **Setup**. The app enters **Ready** automatically when the configuration is valid. The default shortcut is **Ctrl+Alt+F10**.
2. Use **Test hotkey** to verify the shortcut while GTA has focus without changing the network or closing the game.
3. Press the shortcut with GTA running. CMM Guard verifies the game and disables the reviewed routing adapters before trying to close GTA5.exe.
4. After confirmed game exit, CMM Guard restores the recorded adapters after ten seconds. **Enable Network Now** starts restoration early. If GTA did not close or its exit cannot be verified, CMM Guard leaves the adapters disconnected and offers **Enable Network**.
5. Review **Event Log** for operation details. Copy or export it before closing if you need to keep it.

Settings and the recovery journal remain under `%ProgramData%\CMMGuard`. If the app is unavailable, open `ncpa.cpl` and enable only the affected adapter identified in `restore.json`.

Compare your download with `SHA256SUMS.txt`. This build is unsigned and may trigger Microsoft Defender SmartScreen. Keep Windows security checks enabled. Disconnecting an adapter can also interrupt other online apps and VPNs. GTA Online challenge progress preservation is unverified.
