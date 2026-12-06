# CMM Guard — approved local-only requirements

**Scope originally approved on 2026-12-01.** The expected behavior below includes the v0.3.0 changes.

## Scope
One Windows 10/11 PC and one consenting user per app instance. Independent operation; each player presses their own hotkey. No synchronization or connectivity between instances.

## Confirmed functional requirements
1. C#/.NET graphical Windows application.
2. A user-configurable **global hotkey**, usable with GTA V fullscreen; automatically active in Ready when configuration and routing are verified.
3. On the hotkey, verify the running game image, then perform in strict order:
   - Disable only current Internet-routing network adapter(s) on the local PC.
   - After verified successful disconnection, force-close only `GTA5.exe`.
4. After confirmed game exit, start a monotonic ten-second countdown and automatically restore only the recorded adapters. A failed or unverified game exit requires explicit **Enable Network**. The control also remains available for early restoration or a retry.
5. Good recovery after app crash/restart, permission errors, no GTA process, and partial adapter operations.
6. No rooms, nicknames, password, Master, P2P, STUN, relay, signaling, external services, remote commands or accounts.
7. Prefer backend/working logic and tests before visual polish.
8. Minimize antivirus false-positive risk with transparent, conventional APIs; never disable/evade AV or firewall.
9. Never promise any GTA Online CMM challenge-save outcome.

## Engineering decisions proposed for safe first MVP
- WPF/.NET 10, simple GUI, configurable persistent hotkey.
- Exact process name and identity checks.
- User visibility into selected adapters; fail safe when routing is ambiguous.
- Atomic restore manifest, least-privilege helper where practical.
- Fail closed: no game termination if network disable not confirmed successful.
- No network connectivity needed to restore.
- Local logs and README recovery steps.

See [Codex implementation task](CODEX_TASK.md). Older P2P research remains historical and must not be used as the current specification.
