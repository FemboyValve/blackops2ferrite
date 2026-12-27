namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("player-input-queries")]
    static void PlayerInputQueryChecks(T6HudRig rig)
    {
        using var isolation = rig.Isolate(); var g = rig.Game;
        rig.ConnectPlayer(0, 1); rig.ConnectPlayer(1, 2);
        g.svs_clients[0].bIsTestClient = false; g.svs_clients[1].bIsTestClient = true;
        // Literal masks come from each recovered handler's actual field reads,
        // independently of registration helpers or input bindings.
        var ordinary = new (uint Address, int Word, uint Mask)[]
        {
            (0x00695080, 0, 0x8), (0x004c8530, 1, 0x40000),
            (0x0040a750, 1, 0x20000), (0x00436970, 1, 0x10000),
            (0x004e5e40, 0, 0x100000), (0x004d6360, 0, 0x80),
            (0x00692310, 0, 0x40000000), (0x0047ad80, 1, 0x2),
        };
        foreach (int slot in new[] { 0, 1 })
        {
            uint client = T6GameMemory.Client(slot);
            // Actual client handler immediates, independently of CF/layout mapping.
            uint held = client + 0x568c;
            uint since = client + 0x56a4;
            void Clear()
            {
                g.mem.U32(held) = g.mem.U32(held + 4) = 0;
                g.mem.U32(since) = g.mem.U32(since + 4) = 0;
            }
            foreach (var query in ordinary)
            {
                Clear();
                var player = new T6HudRig.EntityArg(slot);
                rig.CheckResult(rig.CallMethod(query.Address, player), "int:0", "released input query");
                g.mem.U32(held + (uint)query.Word * 4) = query.Mask;
                rig.CheckResult(rig.CallMethod(query.Address, player), "int:1", "held human/bot input query");
                Clear(); g.mem.U32(since + (uint)query.Word * 4) = query.Mask;
                rig.CheckResult(rig.CallMethod(query.Address, player), "int:1", "released press retained since last script frame");
                Clear(); g.mem.U32(held + (uint)query.Word * 4) = ~query.Mask;
                g.mem.U32(since + (uint)query.Word * 4) = ~query.Mask;
                rig.CheckResult(rig.CallMethod(query.Address, player), "int:0", "unrelated same-word bits rejected");
                Clear(); g.mem.U32(held + (uint)(1 - query.Word) * 4) = uint.MaxValue;
                rig.CheckResult(rig.CallMethod(query.Address, player), "int:0", "wrong command dword rejected");
            }
            foreach (uint use in new uint[] { 0x10000000, 0x4000000 })
                foreach (uint storage in new[] { held, since })
                {
                    Clear(); g.mem.U32(storage) = use;
                    g.mem.U32(client + GL.playerState_s.pm_flags) = 0;
                    rig.CheckResult(rig.CallMethod(0x00575ba0, new T6HudRig.EntityArg(slot)), "int:1", "each use bit in held/latched input accepted");
                    g.mem.U32(client + GL.playerState_s.pm_flags) = 0x200000;
                    rig.CheckResult(rig.CallMethod(0x00575ba0, new T6HudRig.EntityArg(slot)), "int:0", "source pm_flags disables use query");
                }
            Clear(); g.mem.U32(client + GL.playerState_s.pm_flags) = 0;
            g.mem.I32(CF(client, GL.gclient_t.useButtonDone)) = 1;
            g.mem.U32(held) = 0x4000000;
            rig.CheckResult(rig.CallMethod(0x00575ba0, new T6HudRig.EntityArg(slot)), "int:1", "useButtonDone does not suppress held query");
        }
        foreach (uint address in ordinary.Select(q => q.Address).Append(0x00575ba0u))
        {
            rig.CheckResult(rig.CallMethod(address, new T6HudRig.EntityArg(100)), "error:entity 100 is not a player", "button query rejects entity without client");
            rig.CheckResult(rig.CallMethod(address, new T6HudRig.EntityArg(0, 1)), "error:not an entity", "button query rejects nonentity class");
        }
    }
}
