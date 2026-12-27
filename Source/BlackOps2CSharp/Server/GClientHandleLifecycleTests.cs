namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("client-handle-lifecycle")]
    static void ClientHandleLifecycle(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        var savedLists = g.entHandleLists_.ToDictionary(p => p.Key, p => new HashSet<uint>(p.Value));
        try
        {
            uint client = T6GameMemory.Client(0);
            uint look = client + (uint)GC.AfterSess(GL.gclient_t.pLookatEnt);
            uint use = client + (uint)GC.AfterSess(GL.gclient_t.useHoldEntity);
            uint other = T6GameMemory.Client(1) + (uint)GC.AfterSess(GL.gclient_t.pLookatEnt);
            rig.Check(look - client == 0x56e4 && use - client == 0x5740,
                "client handle offsets match paired client call operands");

            // Empty, either handle independently, both on different targets, and
            // both on one target cover disconnect/reconnect and respawn release.
            foreach (var targets in new (int Look, int Use)[]
                { (-1, -1), (2, -1), (-1, 3), (2, 3), (2, 2) })
            {
                g.entHandleLists_.Clear();
                g.mem.U32(look) = 0;
                g.mem.U32(use) = 0;
                g.mem.U32(other) = 0;
                uint e2 = T6GameMemory.Ent(2), e3 = T6GameMemory.Ent(3);
                g.mem.I32(e2 + GE.s_number) = 2;
                g.mem.I32(e3 + GE.s_number) = 3;
                if (targets.Look >= 0) g.EntHandle_SetEnt(look, T6GameMemory.Ent(targets.Look));
                if (targets.Use >= 0) g.EntHandle_SetEnt(use, T6GameMemory.Ent(targets.Use));
                g.EntHandle_SetEnt(other, e2);
                // Retail pool indices can be nonzero: release must clear the
                // whole handle, not merely the entity-number word.
                if (targets.Look >= 0) g.mem.U16(look + 2) = 41;
                if (targets.Use >= 0) g.mem.U16(use + 2) = 72;
                g.mem.I32(client + GC.sess_connected) = 2;
                g.mem.I32(client + GL.gclient_t.lastPlayerPS + GL.playerState_s.commandTime) = 123456;
                g.mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastServerTime)) = 789;
                byte[] session = g.mem.Bytes(client + GC.sess, 0x270).ToArray();
                byte[] lastPs = g.mem.Bytes(client + GL.gclient_t.lastPlayerPS, GL.playerState_s.Size).ToArray();

                g.ClientClearFields(client);
                rig.Check(g.mem.U32(look) == 0 && g.mem.U32(use) == 0,
                    $"{targets}: both complete client handles released");
                rig.Check(g.entHandleLists_.Values.All(list => !list.Contains(look) && !list.Contains(use)),
                    $"{targets}: released addresses removed from every target list");
                rig.Check(g.mem.U16(other) == 3 && g.entHandleLists_[2].Contains(other),
                    $"{targets}: another client's handle survives release");
                rig.Check(session.AsSpan().SequenceEqual(g.mem.Bytes(client + GC.sess, 0x270)) &&
                    lastPs.AsSpan().SequenceEqual(g.mem.Bytes(client + GL.gclient_t.lastPlayerPS, GL.playerState_s.Size)) &&
                    g.mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastServerTime)) == 789,
                    $"{targets}: session, archived player state and last server time preserved before spawn reset");

                g.ClientClearFields(client);
                g.EntHandle_SetEnt(look, e3);
                g.EntHandle_ClearAll(e2);
                rig.Check(g.mem.U32(other) == 0 && g.mem.U16(look) == 4 &&
                    g.entHandleLists_[3].Contains(look),
                    $"{targets}: freeing old target clears its survivors without corrupting rebound client handle");
                g.EntHandle_ClearAll(e3);
                rig.Check(g.mem.U32(look) == 0, $"{targets}: new target owns and retires rebound handle");
            }
        }
        finally
        {
            g.entHandleLists_.Clear();
            foreach (var pair in savedLists) g.entHandleLists_.Add(pair.Key, pair.Value);
        }
    }
}
