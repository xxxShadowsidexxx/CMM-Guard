# CMM Guard — AI development instructions

- Backend correctness, testability and documented limitations before UI.
- Respect approved requirements; mark unsolved design decisions explicitly.
- The first milestone **must not** disable network adapters, terminate processes, or require elevated privileges.
- No game injection, keylogging, obfuscation, stealth, or antivirus exclusions.
- Do not claim a build, multi-machine connection, or AV test was successful unless actually executed.
- Never implement arbitrary remote command execution; all participants must opt in.
- Future privileged helper must be isolated from network-facing code and expose only a constrained local interface.
- Use feature branches and PRs; do not force-push to main.
