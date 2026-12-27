namespace T6.Game;

// ============================================================================
// G_Trigger and the per-frame trigger passes of G_RunFrame (t6mp 00647338..00647468), VM level: the pending list becomes the
// current one, each pass notifies "trigger" once per triggered entity, an entity triggered twice is notified in the next pass,
// and stale entries (the entity slot was reused: useCount moved on) are dropped. `BlackOps2CSharpTests hud <install> mp_raid
// triggerpasses`. The notifies are taken at the seam (TriggerNotifyHook); Scr_RunCurrentThreads runs for real after each pass.
// ============================================================================

internal static class GTriggerPassTests
{
    [HudSuite("triggerpasses")]
    static void TriggerPasses(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.Inst.gScrVmPub.debugCode = true;
        const int A = 30, B = 31, T = 32;
        foreach (int n in new[] { A, B, T })
        {
            uint e = T6GameMemory.Ent(n);
            g.mem.Clear(e, T6GameMemory.GENTITY_SIZE);
            g.mem.I32(e + GE.s_number) = n;
            g.mem.U8(e + GE.r_inuse) = 1;
        }
        if (g.level_num_entities < T + 1)
            g.level_num_entities = T + 1;
        var log = new List<(int ent, int other)>();
        g.TriggerNotifyHook = (ent, other) => log.Add((ent, other));
        uint ea = T6GameMemory.Ent(A), eb = T6GameMemory.Ent(B), et = T6GameMemory.Ent(T);
        int Pending() => g.LevelI32(GL.level_locals_t.pendingTriggerListSize);
        int Current() => g.LevelI32(GL.level_locals_t.currentTriggerListSize);

        // the VM must be active for G_Trigger to queue (Scr_IsSystemActive)
        g.LevelI32(GL.level_locals_t.pendingTriggerListSize) = 0;
        g.G_Trigger(ea, et);
        rig.Check(Pending() == 1, $"G_Trigger queues an entry (pending {Pending()})");
        g.G_Trigger(eb, et);
        g.G_Trigger(ea, et);
        rig.Check(Pending() == 3, "three entries pending");
        g.G_RunTriggerPasses();
        rig.Check(log.SequenceEqual([(A, T), (B, T), (A, T)]),
            "A, B notified in the first pass, A again in the second: " + string.Join(",", log.Select(x => x.ent)));
        rig.Check(Pending() == 0 && Current() == 0, $"lists empty after the passes (pending {Pending()}, current {Current()})");

        // a stale entry (the slot's useCount moved on) is dropped without a notify
        log.Clear();
        g.G_Trigger(ea, et);
        g.mem.I32(ea + GE.useCount) += 1;
        g.G_RunTriggerPasses();
        rig.Check(log.Count == 0, "a stale entry is dropped");
        rig.Check(Pending() == 0 && Current() == 0, "lists empty after a stale entry");

        // an empty pass notifies nothing
        g.G_RunTriggerPasses();
        rig.Check(log.Count == 0, "an empty pass notifies nothing");

        // a full queue (0x100) notifies at once
        log.Clear();
        for (int i = 0; i < 0x100; ++i)
            g.G_Trigger(eb, et);
        rig.Check(log.Count == 0 && Pending() == 0x100, "256 entries queue without notifying");
        g.G_Trigger(eb, et);
        rig.Check(log.Count == 1 && log[0].ent == B && Pending() == 0x100, "the 257th notifies at once");
        g.G_RunTriggerPasses();
        rig.Check(log.Count == 1 + 256 && Pending() == 0 && Current() == 0,
            $"256 entries of one entity: one notify per pass, 256 passes (log {log.Count})");
        g.TriggerNotifyHook = null;
    }
}
