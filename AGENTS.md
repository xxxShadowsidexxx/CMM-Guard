# CMM Guard — agent instructions

Read `docs/REQUIREMENTS.md` and `docs/CODEX_TASK.md` first. The approved scope is **local-only Windows application**. Older P2P spike/room concept is obsolete; do not build it.

- Implement backend correctness and automated tests before UI polish.
- All code runs on the local consenting user's PC; no remote commands or persistent backend.
- Use only documented Windows APIs and standard .NET; no injection, keylogging, obfuscation, stealth, or AV/firewall manipulation.
- Hotkey input: `RegisterHotKey` is primary. The only approved fallback (owner decision, 2026-12-04, because GTA V suppresses `RegisterHotKey` while focused) is passive keyboard Raw Input with `RIDEV_INPUTSINK`. It monitors the configured shortcut in Ready and during a user-started 60-second hotkey test. During an active operation it can track release of that chord without dispatching it. It never stores or logs keystrokes. Low-level hooks (`WH_KEYBOARD_LL`), input blocking and key polling loops remain forbidden.
- Protect recovery: persist restoration manifest before disabling adapters; restore exactly what we changed; never leave user without clear manual recovery instructions.
- Treat routing ambiguity conservatively and fail closed.
- Do not claim GTA challenge preservation, compiled artifacts, tests, or antivirus compatibility without evidence.
- Build a complete solution, not only a technical plan.
- Use feature branches and PRs, never force-push main.
