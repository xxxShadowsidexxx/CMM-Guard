# CMM Guard — agreed requirements

## Purpose
A consent-based Windows C# desktop program for 1–4 players on different PCs/networks to coordinate a local network disconnect followed by forced termination of GTA5.exe.

## Confirmed
- Each user enters a nickname at startup.
- Room size 1–4; creator is Master.
- Join via a unique room code **and** password.
- Only Master initiates the action; Master selects the global **CMM Save Quick Button**, usable while game is fullscreen.
- Local action ordering per participant: **disconnect the Internet-facing adapter(s), then terminate GTA5.exe**.
- Each participant has a prominent **Enable Network** control that restores only adapters changed by the app; game is not restarted.
- All enrolled participants run the same app; only 1–4 members may join.
- Clients retain local room identity while offline, then reconnect when Internet returns; indicator red when unreachable, green when confirmed online.
- Master normally exits app -> room closes. Transient Internet loss alone must not close room.
- No per-user Ready confirmation required after joining.
- Prefer Master-hosted P2P without own dedicated server.

## Not yet agreed / unknown
- Discovery and NAT traversal for a Master with a private WAN IPv4 in 10.0.0.0/8; CGNAT likely.
- Whether a third-party STUN/signaling/relay is acceptable in production.
- Security protocol (Master identity, passwords, replay protection, device authorization).
- Master crash detection vs temporary disconnection, recovery when remote network is down.
- Adapter-routing detection and emergency local restore path.
- Timing tolerances and real GTA save behavior.

## Delivery
1. Standalone P2P connectivity experiment — **no elevation / no network/process control**.
2. Secure room and authenticated messaging.
3. Local least-privilege implementation of network/process actions.
4. Multi-client sync and reconnection.
5. WPF GUI after functional validation.
6. Multi-PC, AV and usability testing.
