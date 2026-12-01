# CMM Guard

C# Windows project (experimental). **Currently a P2P NAT-connectivity spike.** No game-process management or network-adapter changes are implemented.

## First test

On **two PCs in separate networks**, install .NET 10 SDK and run:

```powershell
dotnet run --project src/CMMGuard.P2P.Test
```

Each computer will print its public UDP endpoint obtained via STUN. Exchange endpoints privately, enter the same shared secret, and check if authenticated PING/PONG packets get through.

Full instructions: [P2P test plan](docs/P2P-TEST.md).
Agreed scope: [requirements](docs/REQUIREMENTS.md).

## Current limitations

This tests **direct UDP reachability**, not WebRTC or the final CMM Guard protocol. A failed test under CGNAT is expected for some NAT types and does not settle all possibilities. The eventual app needs TLS/DTLS and authenticated room management. It does not guarantee preserving GTA Online challenge progress.
