# Codex update task — CMM Guard v0.2: repair adapter control and add live diagnostic log

> Historical v0.2 task. For current behavior, see [the v0.3 architecture](ARCHITECTURE.md).

## Context: a real failure reproduced by the user
Current branch: `feature/cmm-guard-windows` (commit `3c6893d`). Read source files before editing, especially `MainWindow.xaml.cs`, `MainViewModel.cs`, `WindowsNetwork.cs`, `Guard.cs`, `Journal.cs`, `LocalStorage.cs`, `GlobalHotkey.cs`, and the Windows tests.

User tested on Windows with:
- Intel(R) Ethernet Controller (3) I225-V (interface 14), active Ethernet and internet access.
- Intel(R) Wi-Fi 6E AX210 160MHz, disconnected.
- GTA installation path configured as `G:\Steam\steamapps\common\Grand Theft Auto V\GTA5.exe`.
- CMM Guard could start, configure hotkeys, and arm.
- After triggering via shortcut / GUI, it displayed **Attention Required** and **Operation is not valid due to the current state of the object.**
- It displayed **Network recovery is pending**, with uncertain adapter Intel I225-V; GTA was not closed.
- Independent PowerShell `Get-NetAdapter` showed Ethernet status **Up**. This only proves the adapter was up at observation time; it does NOT prove no network API call was attempted or that a prior transient disconnect never happened.
- User clicked **Enable Network without approving the uncertain adapter** and application returned to Ready with "Recovery complete". This proves journal reconciliation, NOT verified adapter restoration.

**Critical:** Avoid claiming any OS effect solely based on journal entries or status messages. The current issue has not been conclusively traced to a specific WMI call. Diagnose it using full exception stacks and structured per-stage telemetry before asserting a root cause.

## Deliverables — implement, do not stop at an explanation
1. Working, visible, scrollable **Event Log** integrated into the main WPF window; shows what the application attempted, what OS APIs returned, and what was independently verified.
2. Reliable network-adapter discovery/disable/enable and recovery handling; fix the reproducible failure and provide actionable errors if platform/provider denies an operation.
3. Instrumentation of hotkey dispatch, arm/trigger state, process targeting, network state transitions and recovery.
4. Automated regression/unit tests, updated manual test plan and Windows CI.
5. Commits on a new branch and a PR against `feature/cmm-guard-windows` (do not overwrite the user’s branch, and do not merge without review).

## Functional requirements for the Event Log
- Put an expandable/log panel in main window, prominently visible on startup, at least ~200px high, with timestamp, severity (DEBUG/INFO/WARN/ERROR), component, operation/transaction ID, step, readable message, and optional detail.
- Log user actions: startup, UAC/admin status, app settings load/save, GTA path set, hotkey registration success/failure including Win32 error, Arm/Disarm, physical global hotkey received, Quick Button clicked, adapter refresh and adapter selection, disable request/result/verification, process lookup/path verification/terminate attempt/result, Enable Network clicked, journal state, restoration request/result/verification, shutdown.
- Record ordered stages: `TriggerReceived -> Preflight -> JournalPersisted -> DisableRequested -> DisableApiReturned -> DisableVerified -> GameLookup -> GameKillRequested -> GameKillVerified -> RestoreRequested -> RestoreVerified` or clearly labeled failures. Not all stages must appear on failure; log exactly what happened.
- Both user-friendly error and developer detail: exception type, message, **full stack trace**, inner exceptions, HRESULT, Win32 error code when applicable, WMI `ManagementException.ErrorCode` and provider return values. Avoid unhelpful generic "Operation is not valid..." without context.
- In-memory thread-safe logging pipeline; marshal UI updates onto Dispatcher without blocking UI; bounded visible list (e.g. latest 1,000 records) and auto-scroll only while user is at bottom.
- Persistent log to e.g. `%ProgramData%\CMMGuard\logs\cmmguard-YYYYMMDD.log`, reasonable rotation/retention. Flush critical entries before disconnection. Continue working while offline. If file logging fails, display that failure in the UI and never crash on logging failure.
- Buttons **Clear View** (only clears view), **Copy Log**, and **Export Log** (user-selected local file path; redact sensitive data by default). Keep on-disk logs and recovery manifest intact when clearing view.
- Log severity filter and optional Debug toggle. Do not silently drop ERROR records.
- Security: sanitize or omit secret values, game path if exported/redacted, local account names, tokens, private/public IPs, Wi-Fi SSIDs and other sensitive metadata from default export. Never log passwords. Reconcile this with protected ProgramData ACLs.

## Adapter-control defect investigation and fixes
- Check precisely whether the WMI query/ManagementObject path, `InvokeMethod`, return-value parsing, or `Read`/snapshot is throwing. Review `WindowsNetwork.SetEnabled`: WMI object lifetime and threading, `InvokeMethod` signature, `ManagementBaseObject` return types, numeric casts, `InterfaceGuid` handling, `InterfaceAdminStatus` mappings, providers `root\StandardCimv2` and `root\CIMV2`; verify Windows 10/11 behavior rather than assuming.
- In particular, capture `InvalidOperationException` with full stack and validate whether WMI `ManagementObject` created from a returned path can invoke `Enable`/`Disable` correctly; use documented APIs and verified semantics. If switching to PowerShell or another supported OS API, avoid hidden script execution and show exactly which adapter is affected. Prefer direct documented APIs where possible.
- Do not interpret all network connectivity failures as adapter disable failures. Verify actual **administrative** state using a reliable independent source and confirm loss of required Internet route, with timeouts and multi-homed/VPN handling. Treat route cache delays explicitly; do not infer success from GUI change.
- Preserve strict ordering: verified disable -> only then GTA termination; on failure GTA remains untouched. Distinguish `NOT_ATTEMPTED`, `REQUESTED`, `API_FAILED`, `STATE_UNCERTAIN`, `CONFIRMED_DISABLED` in logs/UI.
- Do not create a pending recovery condition permanently when the adapter was never disabled; reconcile safely using current state, durable journal, and transaction phase. If state is unknown, retain a safe recovery path. Never falsely announce restoration.
- Ensure recovery can run offline and after process restart. Restore only adapters conclusively disabled by app, or uncertain ones with explicit user approval. If adapter is already enabled, log "already enabled, journal reconciled" instead of "adapter restored".
- Provide a separate **read-only Diagnostic Check** button that queries adapters, status, routes, permission and hotkey registration without altering Windows or touching GTA. This must remain available when the app is in an Attention Required state wherever safe.
- Do not introduce any automatic alternate routing, firewall changes, anti-AV bypass, driver workarounds, injection or memory access. No elevation without normal UAC.

## Game and hotkey diagnosis
- Log whether hotkey was registered, when `WM_HOTKEY` was received, whether app was Armed, and why activation was ignored.
- Log GUI button trigger separately. Ensure the UI cannot suggest command success when nothing was executed.
- Log GTA process discovery, name, PID, path-verification, exact termination call, and exit verification. Handle absent process clearly: no claim of termination.
- Ensure offline *Enable Network* remains accessible, including after any error.

## UX/error acceptance criteria
- If a request errors at any step, Event Log shows timestamp, operation ID and failing method, with developer diagnostics expandable/copyable. The top-level status explains what's needed.
- Re-run the exact reported failure as a unit test with fake network: journal saved -> disable throws InvalidOperationException -> Ethernet remains enabled -> recovery reconciliation clears pending without claiming adapter re-enabled.
- Test success and partial failure with 1+ adapters; concurrent/double triggers; lost hotkey registration; startup logging failure; corrupt journal; GTA missing; process access denied; crash recovery.
- In a safe Windows setup/VM, manually verify WMI or replacement API, hotkeys, and adapter state before/after. Tests that intentionally interrupt real Internet are **manual only**, require a documented recovery plan, and must never be part of CI.
- Update README and docs with how to inspect log, export it, restore networking manually, and how to reproduce bugs without active GTA.
- Do not claim real Windows operational testing unless you personally ran it in such an environment. A green GitHub Action only verifies build/unit tests, not actual adapter control or fullscreen hotkey.
- Do not add P2P, rooms, server or synchronization: the product remains one-user-local-only.

## Execution instruction
Implement the code change and tests. Do not just answer with a plan. Review the diff, compile/test in Windows CI where possible, create PR. Summarize changed files, test commands, actual pass/fail, and any unverified hardware/OS behaviors.

## Decision after implementation (2026-12-04)

The repository owner decided that the event log stays **in the application window only**. Do not add automatic log files. This overrides the persistent-log item above. Keep **Copy Log** and **Export Log** for user-initiated saving. The recovery journal (`restore.json`) and `settings.json` remain the only files the app writes by itself. To keep errors visible without a file, the in-memory buffer evicts the oldest non-error records first.
