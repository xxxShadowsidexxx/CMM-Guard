# First experiment — direct UDP NAT traversal (no TURN)

This first test deliberately uses only built-in .NET APIs, not SIPSorcery yet. It isolates the most important question: can a UDP datagram travel directly between two computers behind NAT/CGNAT? WebRTC Data Channel, ICE connectivity checks and secure room signaling are separate later milestones.

## Start

Both Windows PCs need the .NET 10 SDK.

```powershell
dotnet run --project src/CMMGuard.P2P.Test
```

1. On both computers run the program.
2. Each prints its STUN-derived PUBLIC IPv4:port. Exchange these **privately** via Discord or another messenger.
3. On each PC enter the OTHER PC's public IPv4:port.
4. Type the same strong shared secret on both computers (minimum 12 characters). The secret is never transmitted.
5. The program sends authenticated UDP PING packets once per second for 90 seconds and responds to valid PINGs with PONGs.
6. If it prints PONG RTT, direct two-way traffic worked for this pair of NAT mappings.

The program talks to a public STUN server (`stun.l.google.com:19302`) to determine its mapped UDP endpoint. That third-party service is **not** our own game server. No third-party relay is used.

## Interpretation

- **PONG RTT received:** Direct UDP communication is possible in the tested network conditions.
- **No response:** Could be CGNAT filtering, symmetric NAT mapping, firewall, wrong endpoint, secret mismatch, mapping expiration, or another issue. This does **not** prove WebRTC could never work.
- **STUN timeout:** STUN may be inaccessible from that network.

## Security / limits

- No elevated rights. The program never changes adapters or game processes.
- Packets are HMAC-authenticated but **not encrypted**; only random identifiers are exchanged.
- No arbitrary remote commands and no installation/service components.
- Keep endpoints private: they expose public IP and port.
- The prototype is diagnostic, not production networking. No room password/room codes yet.
- Some CGNATs need TURN relay, and STUN results are destination dependent.

## Next milestone
If direct UDP works, implement proper encrypted WebRTC Data Channels using SIPSorcery plus a repeatable, testable signaling path. Preserve manual exchange for a zero-server fallback.
