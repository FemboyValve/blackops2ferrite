namespace T6.Game;

internal static class GTriggerRadiusUseTests
{
    [HudSuite("trigger-radius-use")]
    static void SpawnAndRetire(T6HudRig rig)
    {
        var g = rig.Game;
        g.EnsureWorldSectorsMapped();
        using var isolate = rig.Isolate();
        g.CM_ClearWorldSectors([-4096,-4096,-4096], [4096,4096,4096]);
        // The eight contents results are captured by the unchanged client oracle.
        (int Flags, uint Contents)[] cases =
        [(0,0x40200000),(8,0x00200000),(1,0x40240000),(2,0x40280000),
         (4,0x40300000),(16,0x40200008),(31,0x003c0008),(-1,0x003c0008)];
        var spawned = new List<int>();
        foreach (var c in cases)
        {
            int number = g.level_num_entities;
            // Ordinary registered GSC builtin and dynamic spawn dispatch. Extra
            // radius/height arguments must not change this MP client's bounds.
            var result = rig.CallFn(0x00848190, "trigger_radius_use",
                new T6HudRig.VectorArg(100,200,300), c.Flags, 2f, float.NaN);
            rig.Check(!result.Failed && result.Pushed == 1, $"source radius-use dynamic spawn {c.Flags}");
            uint ent = T6GameMemory.Ent(number);
            spawned.Add(number);
            rig.Check(g.mem.F32(ent+GE.r_mins)==-128 && g.mem.F32(ent+GE.r_mins+4)==-128 &&
                g.mem.F32(ent+GE.r_mins+8)==0 && g.mem.F32(ent+GE.r_maxs)==128 &&
                g.mem.F32(ent+GE.r_maxs+4)==128 && g.mem.F32(ent+GE.r_maxs+8)==96,
                $"native fixed radius-use bounds {c.Flags}");
            rig.Check(g.mem.U32(ent+GE.r_contents)==c.Contents && g.mem.U8(ent+GE.r_svFlags)==0x21,
                $"native radius-use contents/svFlags {c.Flags}");
            rig.Check(g.mem.U8(ent+GE.handler)==22 && g.mem.U32(ent+0x238)==1023 &&
                g.mem.U8(ent+0x23c)==63 && g.mem.I32(ent+0xa0)==0 &&
                g.mem.U8(ent+0xf6)==255 && g.mem.U16(ent+0xde)==1023,
                $"native radius-use handler/hints initialization {c.Flags}");
            rig.Check(g.mem.U8(ent+GE.r_linked)==1 &&
                g.SV_AreaEntities([99,199,299],[101,201,301],0x200000).Contains(number),
                $"radius-use admitted to actual world sectors {c.Flags}");
        }
        int first = spawned[0];
        uint target = T6GameMemory.Ent(first);
        byte[] before = g.mem.Bytes(target,T6GameMemory.GENTITY_SIZE).ToArray();
        var used = rig.CallMethod(0x008497e0, new T6HudRig.EntityArg(first),
            new T6HudRig.EntityArg(spawned[1]));
        rig.Check(!used.Failed && used.Value=="none" &&
            g.mem.Bytes(target,T6GameMemory.GENTITY_SIZE).SequenceEqual(before),
            "radius-use source useby sends notification then preserves entity through empty handler22 body");
        foreach (int number in spawned) g.G_FreeEntity(T6GameMemory.Ent(number));
        var remaining = g.SV_AreaEntities([99,199,299],[101,201,301],0x200000);
        rig.Check(spawned.All(n => !remaining.Contains(n) &&
            g.mem.U8(T6GameMemory.Ent(n)+GE.r_inuse)==0),
            "radius-use normal entity retirement removes all owned sector links");
    }
}
