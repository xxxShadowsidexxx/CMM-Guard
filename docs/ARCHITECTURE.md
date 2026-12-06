# Architecture

`CMMGuard.Core` owns adapter selection, transaction sequencing, and the recovery journal through testable interfaces. `CMMGuard.Windows` is a WPF application with a view model and Windows-specific adapters. The window handles dialogs and `WM_HOTKEY`; the core runs network and termination operations on a worker thread. An exclusive file handle allows one instance per machine and a transaction gate serializes operations within that instance.

## Windows routing policy

The Windows layer reads `MSFT_NetRoute` in the local `root\StandardCimv2` namespace and maps interface indices to `MSFT_NetAdapter` administrative state and stable interface GUIDs. Every administratively enabled interface for IPv4/IPv6 default routes and their /1 halves is a candidate. This includes failover routes, virtual interfaces and VPNs when those routes use them. Local-only routes and administratively disabled interfaces are excluded. The candidate must map unambiguously, and changing the candidates after review aborts the operation. With multiple candidates, the user must explicitly review and select each one. The app cannot interpret one selected route as disconnected while another matching route is active.

The app finds the legacy `Win32_NetworkAdapter` key by GUID, binds a keyed instance explicitly in `root\CIMV2`, and verifies the bound GUID before invoking the documented parameterless `Disable` or `Enable` method. The former path reconstruction relied on a projected WMI row carrying a usable path. System.Management throws the reported generic exception if invoked with an empty path. The historical report has no stack, so the exact failing statement on the Intel I225-V is unconfirmed. The new implementation records the query, enumeration, property conversion, binding, invocation and provider result separately.

Provider success is an acknowledgement. Independently, the app uses IP Helper `ConvertInterfaceGuidToLuid` and `GetIfEntry2` to poll the actual administrative state. A disconnected link can still be administratively enabled. The app allows the routing table to settle and checks both the recorded adapter states and current default-route candidates before looking for GTA. An unmapped adapter or a remaining route fails closed. Specific host routes, unusual VPN policies, and new routes after the final check are outside this verification.

## Readiness and operation

The UI derives readiness from the saved installation, successful native and Raw Input registration, the reviewed live routing candidates, and the absence of pending recovery. It also checks for startup completion and active hotkey testing. Network notifications invalidate readiness until a fresh read confirms the routing set. Recovery and the countdown keep the same exclusive operation slot. The shortcut is ignored while the slot is occupied. Native `MOD_NOREPEAT`, tracking release of the configured key in Raw Input, and suppression of duplicate messages from the two input paths prevent repeated activation.

```mermaid
stateDiagram-v2
    Initializing --> Not_Ready
    Initializing --> Recovery_Required: Pending journal
    Not_Ready --> Ready: Valid configuration
    Ready --> Not_Ready: Configuration invalid or testing
    Ready --> Disconnecting: New hotkey press
    Disconnecting --> Not_Ready: No game or no mutation
    Disconnecting --> Closing_Game: Network state and routes verified
    Disconnecting --> Recovery_Required: Partial or uncertain adapter change
    Closing_Game --> Recovery_Countdown: Verified process exit
    Closing_Game --> Recovery_Required: Game remains running or exit uncertain
    Recovery_Countdown --> Restoring: Ten seconds elapsed or Enable Network Now
    Recovery_Countdown --> Recovery_Required: Game relaunched or countdown paused for exit
    Recovery_Required --> Restoring: Explicit Enable Network
    Restoring --> Recovery_Required: Restoration fails
    Restoring --> Not_Ready: Journal cleared, refresh configuration
```

Preflight opens and verifies a single GTA5.exe image before creating the journal. The retained Windows process handle identifies that instance throughout the transaction. Once networking is confirmed disabled, each termination attempt compares both handles before calling `TerminateProcess`. The app uses `WaitForSingleObject` to confirm exit (up to five seconds per request). A confirmed running process may receive up to three requests with 350 ms between attempts. A process that exits independently also satisfies the exit condition. An unknown process state keeps the journal and suppresses automatic restoration.

A monotonic `TimeProvider` measures ten seconds from the confirmed exit. The UI displays rounded-up seconds based on elapsed time. The deadline, Enable Network Now and a shutdown pause compete for one decision. Only the original worker can restore during the countdown. Before automatic restoration it checks for a relaunched game. An explicit restore can proceed even if GTA is still running.

## Journal and recovery

Before mutation, the app writes a journal with transaction ID, UTC timestamp, stable adapter IDs, prior state and per-adapter step. Each write flushes a same-directory temporary file and atomically replaces the visible journal. The app records `Attempting` before issuing the Windows call and `Disabled` only after verifying its outcome.

A failed disconnection leaves the game untouched. The app clears a journal if each affected adapter is confirmed enabled or unattempted. A disabled or unreadable adapter keeps its record for explicit recovery. A crash between request and confirmation leaves the affected adapter uncertain. Recovery handles confirmed disables in reverse order. A disabled adapter with uncertain ownership requires explicit approval. Already-enabled adapters reconcile without a write to Windows. The journal is removed only after the remaining entries are safely reconciled.

A startup journal is always handled through explicit recovery, even if the previous session had started a countdown. A close request during the countdown pauses that session's automatic restore before offering the user a choice. Active Windows mutations must return before shutdown can continue. The provider call runs on a worker and cannot be safely abandoned. The GUI remains responsive.

## Diagnostics

Core operations and Windows adapters emit correlated events into a thread-safe in-memory buffer. By user decision nothing is written to disk automatically; the user copies or exports the log. When the buffer is full, the oldest non-error events are evicted first. The WPF panel follows new records only while scrolled to the bottom. The recovery journal is the only durable record of network changes. The Guard also emits per-stage reports (routes, journal, adapters, verification, GTA5.exe; restore, cleanup), which drive the Progress checklist and attribute a failure to its stage. The read-only Windows probe in CI verifies route discovery, native administrative state and keyed WMI binding. It never invokes a mutation.
