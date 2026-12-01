# CMM Guard

C# Windows project (experimental). This repository starts with a **P2P connectivity spike**. No game-process management or network-adapter changes are implemented.

## First milestone
Determine whether two machines on different networks (including CGNAT) can form a direct WebRTC Data Channel, with manual signaling over a private chat, no custom server and no TURN.

See [requirements](docs/REQUIREMENTS.md) and [test plan](docs/P2P-TEST.md).

**Limitations:** STUN-only connectivity is not guaranteed. SDP/candidates can reveal IP information; exchange privately. No guarantee about GTA save behavior.
