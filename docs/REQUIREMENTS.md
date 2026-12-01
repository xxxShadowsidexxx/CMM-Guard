# CMM Guard — approved local-only requirements

**Decision date:** 2026-12-01. This supersedes prior multiplayer P2P/room design.

## Scope
One Windows 10/11 PC and one consenting user per app instance. Independent operation; each player presses their own hotkey. No synchronization or connectivity between instances.

## Confirmed functional requirements
1. C#/.NET graphical Windows application.
2. A user-configurable **global hotkey**, usable with GTA V fullscreen; only react when explicitly armed.
3. On hotkey or **CMM Save Quick Button**, perform in strict order:
   - Disable only current Internet-routing network adapter(s) on the local PC.
   - After verified successful disconnection, force-close only `GTA5.exe`.
4. Prominent **Enable Network** control restores only what this app disabled, without other players or internet access.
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
