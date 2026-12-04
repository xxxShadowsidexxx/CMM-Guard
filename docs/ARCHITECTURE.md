# Architecture

`CMMGuard.Core` owns adapter selection, transaction sequencing, and the recovery journal through testable interfaces. `CMMGuard.Windows` is a WPF application with a view model and Windows-specific adapters. The window handles dialogs and `WM_HOTKEY`; the core runs network and termination operations on a worker thread. An exclusive file handle allows one instance per machine and a transaction gate serializes operations within that instance.

## Windows routing policy

The Windows layer reads `MSFT_NetRoute` in the local `root\StandardCimv2` namespace and maps interface indices to `MSFT_NetAdapter` administrative state and stable interface GUIDs. Every administratively enabled interface for IPv4/IPv6 default routes and their /1 halves is a candidate. This includes failover routes, virtual interfaces and VPNs when those routes use them. Local-only routes and administratively disabled interfaces are excluded. The candidate must map unambiguously, and changing the candidates after review aborts the operation. With multiple candidates, the user must explicitly review and select each one. The app cannot interpret one selected route as disconnected while another matching route is active.

The app finds the legacy `Win32_NetworkAdapter` key by GUID, binds a keyed instance explicitly in `root\CIMV2`, and verifies the bound GUID before invoking the documented parameterless `Disable` or `Enable` method. The former path reconstruction relied on a projected WMI row carrying a usable path. System.Management throws the reported generic exception if invoked with an empty path. The historical report has no stack, so the exact failing statement on the Intel I225-V is unconfirmed. The new implementation records the query, enumeration, property conversion, binding, invocation and provider result separately.

Provider success is an acknowledgement. Independently, the app uses IP Helper `ConvertInterfaceGuidToLuid` and `GetIfEntry2` to poll the actual administrative state. A disconnected link can still be administratively enabled. The app allows the routing table to settle and checks both the recorded adapter states and current default-route candidates before looking for GTA. An unmapped adapter or a remaining route fails closed. Specific host routes, unusual VPN policies, and new routes after the final check are outside this verification.

## Transaction

```mermaid
stateDiagram-v2
    Ready --> Disconnecting
    Disconnecting --> Closing_GTA: Adapter states and route check pass
    Disconnecting --> Attention_Required: Route, WMI or journal error
    Closing_GTA --> Offline: Process exited or absent
    Closing_GTA --> Attention_Required: Process access or identity error
    Offline --> Restoring
    Attention_Required --> Restoring: Journal present
    Restoring --> Ready: Journal resolved
    Restoring --> Attention_Required: Recovery still pending
```

Before mutation, the app writes a journal with transaction ID, UTC timestamp, stable adapter IDs, prior state and per-adapter step. Each write flushes a same-directory temporary file and atomically replaces the visible journal. The app records `Attempting` before issuing the Windows call and `Disabled` only after verifying its outcome. As with other filesystem journals, a failing disk or abrupt power loss can require manual recovery.

A crash between request and confirmation leaves the affected adapter uncertain. Recovery restores confirmed disables in reverse order. For an uncertain adapter, Windows is checked first. If it is disabled, explicit user approval is required before enabling it. An adapter already enabled is reconciled without a write to Windows, with a separate message and event. A definite pre-invocation binding error records the adapter as unattempted. If every entry is unattempted, the app can remove the journal without recovery. `Planned` and `Restored` entries are skipped; the journal is removed only after reconciliation. No recovery request requires Internet access. The app never auto-restores after closing the game.

Game discovery (`GameLocator`, with launcher-file parsers in `GameDiscovery`) only reads the single running GTA5 process image path, Rockstar Games and uninstall registry keys, Steam library and app manifests, Epic Games manifests and default folders. It accepts only existing files named exactly `GTA5.exe`. A saved path is never replaced automatically. A running copy from another folder is reported and listed, but the user has to select it.

Hotkey input has two paths. `RegisterHotKey` delivers `WM_HOTKEY`, and its chord is checked against the registration. Games that register Raw Input with `RIDEV_NOHOTKEYS` suppress such hotkeys while focused, so the window also registers keyboard Raw Input with `RIDEV_INPUTSINK`, only while armed. `ChordDetector` in the core matches the configured key and exact modifiers once per physical press. `Activation.IsDuplicate` suppresses the second path within 750 ms of the first. Both paths then pass the same `BlockReason` check.

Process lookup checks for exactly one GTA5 process. The Windows layer opens a process handle, queries its image path, compares the full path and exact filename against the user's choice, and uses the same handle to terminate and wait up to five seconds for exit. Missing process, multiple matches, mismatched image and access denied have distinct outcomes.

WMI enumeration and independent adapter verification have deadlines. The verification stage allows ten seconds for administrative state, with a separate four-second routing settle window. A synchronous Windows provider call cannot safely be abandoned while it might still mutate an adapter. The UI remains responsive and shows a wait message, but operations remain locked until that call returns. An over-deadline mutation is treated as uncertain and cannot lead to game termination.

## Diagnostics

Core operations and Windows adapters emit correlated events into a thread-safe in-memory buffer. By user decision nothing is written to disk automatically; the user copies or exports the log. When the buffer is full, the oldest non-error events are evicted first. The WPF panel follows new records only while scrolled to the bottom. The recovery journal is the only durable record of network changes. The Guard also emits per-stage reports (routes, journal, adapters, verification, GTA5.exe; restore, cleanup), which drive the Progress checklist and attribute a failure to its stage. The read-only Windows probe in CI verifies route discovery, native administrative state and keyed WMI binding. It never invokes a mutation.
