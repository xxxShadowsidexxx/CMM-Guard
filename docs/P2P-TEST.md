# P2P Connectivity — first experiment

## Objective
Verify whether two Windows PCs on different networks, including a Master behind CGNAT, can communicate over a direct encrypted WebRTC Data Channel without TURN.

## Proposed technology
C#/.NET 10 console app + SIPSorcery, ICE/STUN, manually exchanged signaling (SDP and candidates) using private Discord chat. The signaling method is only for the experiment.

## Test sequence
1. Both PCs install the .NET 10 SDK and launch the prototype.
2. Master creates the offer; Client responds with an answer. Copy signaling blobs only through a private channel.
3. Exchange ICE candidates as required, run ICE checks and establish data channel.
4. Send ping and pong both ways; record RTT and ICE state.
5. Confirm whether the selected path is truly direct (TURN absent).
6. Repeat on separate ISP networks and using a mobile hotspot.
7. Test disconnect/reconnect independently; do not let the prototype touch the system's adapters.

## Pass criteria
- P2P connection established between separate networks without manually opening inbound ports.
- Data Channel can send/receive in both directions.
- Reliable logs, errors, timeouts and repeatable observations.
- No admin rights or changes to antivirus configuration.

## Known limitations
STUN alone cannot traverse all NAT combinations, especially some CGNATs; protocol discovery and a manual signaling exchange do not guarantee connectivity. Some candidate data reveals local and/or external network addresses. External STUN is a dependency but not our own server.
