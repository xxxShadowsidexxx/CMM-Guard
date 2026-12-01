# CMM Guard

**Current direction (December 2026): local-only Windows app.** Each player independently presses their own configured hotkey to disable their computer's Internet-facing adapter(s), terminate GTA5.exe, and later restore connectivity with **Enable Network**.

The implementation has not yet been built. This repository now contains an explicit [Codex implementation task](docs/CODEX_TASK.md) and [approved requirements](docs/REQUIREMENTS.md).

## Start implementation
Open this repo in Codex and ask it to follow `docs/CODEX_TASK.md`. This specification replaces the earlier P2P-room idea; the earlier proof-of-concept is preserved in the separate experimental branch `feature/p2p-spike` and its draft PR.

This tool may interrupt other network activity and **does not guarantee** GTA Online challenge progress preservation.
