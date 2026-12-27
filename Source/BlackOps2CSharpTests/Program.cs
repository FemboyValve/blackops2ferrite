// BlackOps2CSharpTests: headless checks of the project's gameplay module (the T6 server game).
//   server <install> [map] [--frames N] [--transcript FILE] [--standin DIR]
//       boots the server game on a map without rendering (T6.Game.T6ServerHeadless) and runs N server frames.
//   net-codec [--seed N] [--rounds N]
//       the retail network codec (T6Msg / T6MsgDelta / T6NetFields): round trips of every netfield list, playerstate, clientstate, usercmd and the Huffman coder; needs no install.
//   net-snapshot [--seed N] [--rounds N]
//       the snapshot framing over the retail codec (T6SnapshotWire): sequences, delta chains, lost acks, gamestate, commands, lanes; needs no install.
//       (`server <install> [map] --fake-client --real-frames --frames N --compare-transports [--net-condition=loss%,lagms,jitterms,dup%,reorder%]` compares the record loopback with the byte path over the netchan, optionally lossy.)
//   net-chan [--seed N]
//       the datagram layer (in-process pair, UDP loopback, seeded conditioner) and the retail netchan port (T6Netchan): fragments, qport, out-of-band, fuzz; needs no install.
//   net-uplink [--seed N]
//       the retail uplink (T6Uplink CL_WritePacket + stats upload, SvClientMessage SV_ExecuteClientMessage): usercmd streams under loss, reliable client commands, key, flood, stats, fuzz, zero allocation; needs no install.
//   net-connect [--seed N]
//       the connectionless handshake and connection lifetime (T6NetConnect client, SvConnectionless server): getchallenge / connect / stats upload over the in-process pair and UDP loopback, retail refusal texts, platform authenticator, reconnect and slot reuse, timeouts, disconnect both ways, connectionless fuzz, resend under 20% loss; needs no install.
//   net-platform [--seed N]
//       the game netchan over the engine connections (task G2 E2, T6PlatformDatagram over the fake online hub): handshake + stats + server messages + 64 KB fragmentation at the 1200 byte cap + uplink command, identity mismatch refused, accept policy refusals and hooks, a transport-authenticated join that skips steamAuth, UDP next to platform on one server; needs no install.
//   net-retail
//       the retail-wire safety guards (T6RetailWire gate): stats image type, raw connect refusal, datagram cap and no FE fragments, stats upload stand-in, outgoing allowlists; each with the gate on and off; needs no install.
//   retail-join-wiring
//       the retail join wiring (stats image only from a platform storage read, missing image aborts, identity from the platform ids, connect blob asked with the server id, connection gate, party MaxPacket 1262 under the gate); needs no install.
//   net-wire-retail [--seed N]
//       the retail in-game wire, client side (task G7: T6RetailGamestate / T6RetailSnapshot / T6RetailServerMessage): text + CRC rules, netfield tables, configstring coding, svc_gamestate, svc_snapshot (deltas, noDeltaSnapshot, discards), the server message loop, the usercmd uplink fed from it, the gate; round trips against test mirrors of the recomp's encoders; needs no install.
//   party-wire
//       the retail party wire (task G3): retail msg_t semantics, the Huffman tree rebuilt from msg_hData (oracle + encode/decode vectors), Com_BlockChecksumKey32 / Party_CRCPartyFields vectors, joinParty / pseg / serverchallenge bytes, the retail party state header, and the gate-off proof that Ferrite bytes are unchanged; needs no install.
//   net-connect-retail
//       the retail client connect handshake (task G5): Com_CompressWithZLib vectors, LiveStats_CompressStats, stats packet layout / priority / ack mask / pacing, the retail connect string, connectResponse -> stats -> connected, steamAuth; gate off unchanged; needs no install.
//   net-remote <install> [map] [--ticks N] [--baseline]
//       the listen host serves remote clients (task A6): a headless server game with the local client and a fake remote client over the in-process pair and one over UDP loopback; snapshots, movement, refused diagnostics, a malformed packet drops only its client.
//   net-config [<install> [map ...]]
//       the replicated configuration of the gamestate (task G2 B6): Info_SetValueForKey, the serverinfo (configstring 0), the codinfo dvars (0x17.. / 0xad..), the systeminfo (gamestate slot 1), the client-side CL_SystemInfoChanged / CG_ParseServerInfo / CG_ParseCodInfo, and a remote client's weapon registry from the weapon configstrings against the host's registry (per map; default mp_raid).
//   remote-client <install> <host:port> [--frames N] [--expect-move] [--name NAME]
//       a cgame-less remote client in this process (T6FakeRemoteClient): connects to `server <install> [map] --net-listen=<port>`, moves, prints per-second stats; --expect-move fails when the received origin did not change.
//   flow <install> <script> [--cmdline=<text>] [--max-frames=N] [--verbose]
//       the headless player: the whole client (front end, lobby, listen server, match, return) driven by a UI script.
//   map-sweep <install> [--maps a,b,..] [--bots N] [--frames N] [--full-match=MINUTES] [--out DIR]
//       boots every MP map of the install in its own process and plays a bot TDM on it (T6.Game.T6MapSweep).
return args.Length == 2 && args[0] == "entity-capsule-oracle" ? T6.Game.T6EntityCapsuleOracle.Run(args[1])
    : args.Length == 2 && args[0] == "physcollmap-oracle" ? T6.Game.T6PhysCollmapOracle.Run(args[1])
    : args.Length == 2 && args[0] == "riotshield-oracle" ? T6.Game.T6RiotshieldOracle.Run(args[1])
    : args.Length == 2 && args[0] == "projectile-oracle" ? T6.Game.T6ProjectileOracle.Run(args[1])
    : args.Length > 0 && args[0] == "server" ? T6.Game.T6ServerHeadless.Run(args[1..])
    : args.Length > 0 && args[0] == "zombies-startup" ? T6.Game.T6ZombiesStartupProbe.Run(args[1..])
    : args.Length > 0 && args[0] == "map-sweep" ? T6.Game.T6MapSweep.Run(args[1..])
    : args.Length > 0 && args[0] == "weapons" ? T6.Game.T6WeaponsHeadless.Run(args[1..])
    : args.Length > 0 && args[0] == "anim" ? T6.Game.T6AnimHeadless.Run(args[1..])
    : args.Length > 0 && args[0] == "pmove" ? T6.Game.T6PmoveHeadless.Run(args[1..])
    : args.Length > 0 && args[0] == "vehicles" ? T6.Game.T6VehiclesHeadless.Run(args[1..])
    : args.Length > 0 && args[0] == "hud" ? T6.Game.T6HudHeadless.Run(args[1..])
    : args.Length > 0 && args[0] == "flow" ? T6.Game.T6ListenServerFlowHarness.Run(args[1..])
    : args.Length > 0 && args[0] == "client-vm-startup" ? T6.Game.T6ClientVmStartupProbe.Run(args[1..])
    : args.Length > 0 && args[0] == "net-snapshot" ? T6.Game.T6SnapshotWireTests.Run(args[1..])
    : args.Length > 0 && args[0] == "net-chan" ? T6.Game.T6NetchanTests.Run(args[1..])
    : args.Length > 0 && args[0] == "net-uplink" ? T6.Game.T6UplinkTests.Run(args[1..])
    : args.Length > 0 && args[0] == "net-connect" ? T6.Game.T6NetConnectTests.Run(args[1..])
    : args.Length > 0 && args[0] == "net-platform" ? T6.Game.T6PlatformNetTests.Run(args[1..])
    : args.Length > 0 && args[0] == "net-retail" ? T6.Game.T6RetailGuardTests.Run(args[1..])
    : args.Length > 0 && args[0] == "net-wire-retail" ? T6.Game.T6RetailWireTests.Run(args[1..])
    : args.Length > 0 && args[0] == "retail-join-wiring" ? T6.Game.T6RetailJoinTests.Run(args[1..])
    : args.Length > 0 && args[0] == "party-wire" ? T6.Game.T6PartyWireTests.Run(args[1..])
    : args.Length > 0 && args[0] == "net-connect-retail" ? T6.Game.T6RetailConnectTests.Main(args[1..])
    : args.Length > 0 && args[0] == "net-remote" ? T6.Game.T6RemoteLinkTests.Run(args[1..])
    : args.Length > 0 && args[0] == "net-config" ? T6.Game.T6ConfigTests.Run(args[1..])
    : args.Length > 0 && args[0] == "remote-client" ? T6.Game.T6RemoteClientHeadless.Run(args[1..])
    : args.Length > 0 && args[0] == "net-codec" ? T6.Game.T6MsgDeltaTests.Run(args[1..]) : Usage();

static int Usage()
{
    Console.Error.WriteLine("usage: BlackOps2CSharpTests server <install> [map] [--frames N] [--transcript FILE] [--standin DIR]");
    return 2;
}
