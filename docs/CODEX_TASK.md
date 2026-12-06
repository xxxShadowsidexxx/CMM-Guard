# Codex task — Build CMM Guard local-only Windows application

You are implementing the **new approved product direction** in this repository. Read `AGENTS.md`, `docs/REQUIREMENTS.md`, this file, and the repository contents before changing code.

## Product goal
Build a real, compile-ready **Windows 10/11 C# application** used by **one consenting user on their own computer**. When the user presses their chosen global hotkey while GTA V is fullscreen, the app performs **ordered local actions**:
1. Disable **only the active network adapter(s) that currently provide Internet routing**, and confirm/record the actual result.
2. **Only after the adapter-disable attempt completes**, force-close the process named `GTA5.exe` if it is running.
3. Start the ten-second recovery countdown after verifying game exit. Restore the recorded adapters automatically, or offer **Enable Network** if game exit or adapter restoration cannot be verified.

Each player runs the app independently and presses their own hotkey. **No networking between app instances. No P2P, rooms, master, passwords, accounts, remote commands, signaling, STUN, telemetry, backend server, or multiplayer synchronization.** Ignore the earlier P2P spike (preserved in a separate branch/PR as historical experiment). We want a dependable local Windows tool, not a way to evade security controls. Do not promise GTA Online progress preservation.

## Technology and deliverables
- .NET 10, C#, WPF with a minimal, readable MVVM structure.
- Full Visual Studio solution `CMMGuard.sln` (or modern .slnx if compatible), projects beneath `src/` and tests beneath `tests/`.
- Functional Windows app, no mocked production behavior.
- Human-readable `README.md` including installation/build/use, admin/UAC, troubleshooting and recovery instructions.
- `docs/ARCHITECTURE.md` explaining permissions, routing algorithm and state transitions.
- `docs/SECURITY.md` threat model and defensive controls.
- `docs/TESTING.md` with clearly distinguished automated tests vs manual Windows testing.
- `.gitignore` for VS and build artifacts.
- Automated tests for selection logic, sequencing, state transitions and recovery logic with fake/mocked OS interfaces.
- GitHub Actions Windows build and unit test workflow if the repository permits it; use pinned major versions, no secrets.

## Required UX
- Clearly display GTA process status, connectivity state, selected hotkey, adapter(s) that will be affected, and last operation/error.
- User configures and persists a global hotkey. Default should be safely non-conflicting (propose Ctrl+Alt+F10, but handle inability to register and allow rebinding). Detect through `RegisterHotKey`; do **not** implement a low-level keyboard hook or keylogger. *(Amended 2026-12-04 by the owner: in Ready, a passive Raw Input `RIDEV_INPUTSINK` fallback that matches only the configured chord is allowed, because GTA V suppresses `RegisterHotKey` while focused. See AGENTS.md.)*
- Automatically enter Ready whenever a valid hotkey, game installation, and reviewed routing adapters are available and no operation is pending. The configured hotkey triggers the operation.
- After disconnection, **ENABLE NETWORK** must be dominant and keyboard-accessible; it operates locally while offline.
- Wait ten seconds from confirmed process exit before automatic restoration. Failed or uncertain exit requires explicit recovery.
- Display Ready → Disconnecting → Closing Game → Recovery Countdown → Restoring → Ready. Use Not Ready for missing prerequisites and Recovery Required when recovery needs the user.
- Do not freeze the WPF UI; long-running OS operations are async, bounded by timeout, logged and cancellation-safe where feasible.
- Enforce single-operation-at-a-time (no double-trigger races). Handle already-disconnected, missing-process, permission errors, and partial success with actionable messages.
- Optional system tray is a later enhancement; do not make it a dependency for MVP.

## Correctness and recovery — critical
- Running the app and pressing Enable Network must not require connectivity.
- Determine the Internet-facing adapter(s) through **actual Windows routing tables / default route and network interface state**, not just adapter names ("Ethernet"/"Wi-Fi") or all 'Up' adapters. Include multi-homed cases, virtual adapters, VPNs and IPv4/IPv6 paths in a safe documented policy. Prefer minimal impact and let the user review which adapter(s) will be affected. If selection is ambiguous, refuse automatic disable and request explicit selection rather than guessing.
- Persist a **restore manifest** locally *before* changing system state: stable interface identifiers, previous admin state, timestamp, transaction id, operation phase, etc. Use atomic replace/write and protect from corruption. Never store credentials.
- Disable adapters sequentially or safely as required by Windows APIs and record the results. After each attempt, update the manifest. Continue to the GTA step only in accordance with a documented, testable failure policy: if network disconnection fails, show failure and **do not** kill GTA by default (fail closed), rather than silently pretending to have succeeded.
- Force termination of only the exact intended process name `GTA5.exe`; verify the process image path/executable when possible and protect against unrelated lookalike processes. Never inject into or read/modify game memory; use supported Windows process APIs. Treat multiple matches and access denied explicitly.
- Restore exactly what the app actually disabled; never blindly enable all adapters. If app restarts after a crash, detect unfinished restore manifest and offer immediate recovery.
- Provide an emergency manual Windows recovery command path in the README and UI. Consider a separate *local-only* emergency restore executable or helper that can run even if the UI fails.
- Carefully plan privileged operations: network changes require elevated authorization. Implement a clear UAC elevation flow. Prefer an unprivileged GUI + narrowly scoped, local-only elevated helper if practical; never expose privileged IPC over a network socket. If an elevated helper is implemented, validate caller identity and request schema and prohibit arbitrary command execution. A simpler fully elevated MVP is acceptable **only if justified** and without auto-elevating behind the user's back.
- Do not modify Windows firewall, antivirus rules, Windows Defender, Bitdefender settings, routing globally outside necessary adapter state, or system proxy. No kernel drivers, no persistence tricks, no auto-start by default.

## Anti-false-positive / trust requirements
- Use standard .NET and Windows APIs (`RegisterHotKey`, NetworkInterface/IP helper/PInvoke where needed, standard process termination).
- No DLL injection, API hooking into GTA, low-level input capture, obfuscation/packing, unsigned external executable downloads, remote control, silent PowerShell execution, or disabling security software.
- Ship clean deterministic build artifacts and document how to sign a release with a code-signing certificate (do not claim a signature exists). Provide source, hashes for releases, and a transparent operation log.
- Do not claim AV compatibility unless tested. Explain false-positive reporting rather than suggesting antivirus exclusions.

## Engineering sequence (implement, do not stop at architecture)
1. Inspect repository and document any existing P2P research as superseded, preserving it without merging it into the new product. Do not remove historical Git branches/PRs.
2. Create solution/projects and compile-ready WPF skeleton, settings persistence, structured logs.
3. Implement/test routing-based adapter discovery and explicit user selection when ambiguous.
4. Implement restore manifest, recovery on restart, elevation flow and disable/enable operations.
5. Implement exact process discovery/termination and ordered state machine with fail-closed behavior.
6. Implement configurable global hotkeys, automatic readiness and prominent Enable Network UI.
7. Add unit tests and Windows CI, update docs.
8. Build and execute tests in an actual Windows environment if available. If Windows build is not available, say so plainly, use static checks available, and provide exact commands for me to run. **Do not mark untested components as tested.**

## Acceptance criteria
- Windows user can start the app, see exactly which Internet adapter would be disabled, set a hotkey and trigger while GTA is focused fullscreen.
- Trigger sequence calls network disable first and waits for outcome, then terminates GTA only on successful disconnection.
- A disconnected app exposes Enable Network immediately and restores only its own changes.
- Unexpected restart still offers recovery.
- The app works without other players, internet APIs, server, or room codes.
- Unit tests cover correct ordering, partial failure, repeated triggers, recovery, multiple adapters, and process missing/access-denied.
- All changed code and docs submitted in a dedicated feature branch with PR; no direct pushes to `main`.

## Important design caveat
Disabling an Internet-facing adapter may disrupt VPNs, other online applications and OS services. Require the user's informed opt-in and make recovery robust. A clean process termination and network disconnection may **not** protect any in-game challenge progress; never claim it will.

## How to proceed
Do the implementation yourself end-to-end to the maximum possible extent. Avoid asking me routine engineering questions: use sensible, safe, documented defaults. Only escalate decisions that affect users' security or cannot be safely inferred. Commit meaningful progress and create a PR. Report exactly what builds/tests were actually executed and any limitations.
