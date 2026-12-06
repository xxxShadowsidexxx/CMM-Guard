# Security

The app is intended for a consenting local Windows user. It uses standard WPF, WMI and Windows process and hotkey APIs. It opens no listener and implements no external communication. It never loads code into GTA, captures arbitrary keyboard input, or modifies firewall, antivirus, DNS, proxy or routing settings directly.

## Privileges and local trust

The WPF executable requests administrator rights in its manifest so Windows can show UAC at launch. This MVP runs one elevated process to keep the privilege boundary free of IPC, service installation and arbitrary commands. Do not start it from an untrusted build or directory. Settings and the recovery journal are machine-local in `%ProgramData%\CMMGuard`. The event log stays in memory and is written to a file only when the user exports it. The window registers in Ready and in the safe hotkey test for keyboard Raw Input with `RIDEV_INPUTSINK` so the hotkey works while GTA V has focus. This is passive: it cannot block or alter input to other programs. Each event is compared with the configured chord and discarded. No keystroke is stored, logged or transmitted, and the listener can track key release during an active operation without dispatching a new trigger. It is removed when neither readiness, an active operation, nor a test needs it, and on exit. No low-level keyboard hook is installed. The app creates and checks an Administrators/SYSTEM data directory with a protected ACL and rejects reparse points. It trusts local administrators, Windows itself and the user's choice of installed game path. Local diagnostics can include adapter metadata, process IDs, and full exception traces. The default copy/export renders summaries and numeric error codes while omitting raw details, paths, and host metadata. Full diagnostic export is opt-in. The app collects no credentials and transmits no diagnostic data.

A route that cannot be mapped, changed route selection, journal failure, unverified disable or remaining default route blocks game termination. Adapter failures may leave the computer partially offline until recovery. The journal and exact-GUID recovery path are available regardless of connectivity. For an interrupted, unconfirmed disable the app requires explicit approval before enabling the ambiguous adapter.

## Releases

Build on Windows with the chosen .NET 10 SDK and retain the commit ID, SDK version, and complete publish output. For example, from a Visual Studio Developer PowerShell:

```powershell
dotnet publish src/CMMGuard.Windows -c Release -r win-x64 --self-contained false -o .\artifacts\publish
signtool sign /sha1 CERTIFICATE_THUMBPRINT /fd SHA256 /tr YOUR_CA_TIMESTAMP_URL /td SHA256 .\artifacts\publish\CMMGuard.exe
signtool verify /pa .\artifacts\publish\CMMGuard.exe
Compress-Archive -Path .\artifacts\publish\* -DestinationPath .\artifacts\CMMGuard-win-x64.zip
Get-FileHash .\artifacts\CMMGuard-win-x64.zip -Algorithm SHA256
```

Substitute a real code-signing certificate thumbprint and your issuing CA's timestamp URL. Publish the exact source revision and archive SHA-256 with the release. Deterministic compilation is enabled. Signing and timestamping happen after compilation. The repository does not include signing keys or establish an existing signature. For suspected false positives, send the hash, source revision, and detection details through the vendor's official submission channel. Antivirus compatibility requires separate testing.
