namespace T6.Game;

internal static class GTriggerRadiusTests
{
    [HudSuite("trigger-radius")]
    static void ScriptRadius(T6HudRig rig)
    {
        var g = rig.Game;
        g.EnsureWorldSectorsMapped();
        using var isolate = rig.Isolate();
        g.CM_ClearWorldSectors([-4096,-4096,-4096], [4096,4096,4096]);
        // These argument and complete initialization transactions are separately
        // executed against unchanged 00666c10 in trigger_radius_client_oracle.py.
        (int Flags, float Radius, float Height, uint Contents)[] cases =
        [(0,15,8,0x40200000),(1,24.5f,96,0x40240000),(2,128,64,0x40280000),
         (4,0,0,0x40300000),(8,-3,7,0x00200000),(16,32,-4,0x40200008),
         (31,17.25f,91,0x003c0008),(-1,40,80,0x003c0008)];
        var spawned = new List<int>();
        foreach (var c in cases)
        {
            int number = g.level_num_entities;
            var result = rig.CallFn(0x00848190, "trigger_radius",
                new T6HudRig.VectorArg(100,200,300), c.Flags, c.Radius, c.Height);
            rig.Check(!result.Failed && result.Pushed==1,
                $"regular radius ordinary GSC spawn {c.Flags}: {result.Error}");
            uint ent = T6GameMemory.Ent(number);
            spawned.Add(number);
            rig.Check(g.mem.F32(ent+GE.r_mins)==-c.Radius &&
                g.mem.F32(ent+GE.r_mins+4)==-c.Radius && g.mem.F32(ent+GE.r_mins+8)==0 &&
                g.mem.F32(ent+GE.r_maxs)==c.Radius && g.mem.F32(ent+GE.r_maxs+4)==c.Radius &&
                g.mem.F32(ent+GE.r_maxs+8)==c.Height,
                $"regular radius independent arg3/arg4 bounds without clamping {c.Flags}");
            rig.Check(g.mem.U32(ent+GE.r_contents)==c.Contents &&
                g.mem.U8(ent+GE.r_svFlags)==0x21 && g.mem.U8(ent+GE.handler)==4 &&
                g.mem.U32(ent+0x238)==1023 && g.mem.U8(ent+0x23c)==63 &&
                g.mem.I32(ent+0xa0)==0 && g.mem.U8(ent+0xf6)==255 &&
                g.mem.U16(ent+0xde)==1023 && g.mem.I32(ent+GE.spawnflags)==c.Flags,
                $"regular radius exact initializer and script flags {c.Flags}");
            rig.Check(g.mem.U8(ent+GE.r_linked)==1,
                $"regular radius normal world link {c.Flags}");
        }
        int first=spawned[0], other=spawned[1];
        rig.Check(g.SV_AreaEntities([99,199,299],[101,201,301],0x200000).Contains(first),
            "regular radius actual area query finds source 15-by-8 trigger");
        // Exercise the real handler-4 dispatch. The notification sink observes
        // G_RunTriggerPasses; the VM queue and thread runner execute normally.
        var notifications = new List<(int, int)>();
        var oldHook = g.TriggerNotifyHook;
        try
        {
            g.TriggerNotifyHook = (ent, toucher) => notifications.Add((ent,toucher));
            g.LevelI32(GL.level_locals_t.pendingTriggerListSize)=0;
            g.LevelI32(GL.level_locals_t.currentTriggerListSize)=0;
            g.G_TouchEnts(T6GameMemory.Ent(first), 1, [other]);
            g.G_RunTriggerPasses();
            rig.Check(notifications.Contains((first,other)) && notifications.Contains((other,first)),
                "regular radius handler4 Touch_Multi reaches queued source trigger notifications");
        }
        finally { g.TriggerNotifyHook = oldHook; }
        foreach (int number in spawned) g.G_FreeEntity(T6GameMemory.Ent(number));
        var remaining = g.SV_AreaEntities([99,199,299],[101,201,301],0x200000);
        rig.Check(spawned.All(n => !remaining.Contains(n) &&
            g.mem.U8(T6GameMemory.Ent(n)+GE.r_inuse)==0),
            "regular radius actual entity retirement removes sector ownership");

        foreach (object[] args in new object[][]
        {
            ["trigger_radius",new T6HudRig.VectorArg(0,0,0),0],
            ["trigger_radius",new T6HudRig.VectorArg(0,0,0),0,15f]
        })
        {
            var result = rig.CallFn(0x00848190,args);
            rig.Check(result.Failed && result.Error!.Contains(
                "USAGE: spawn( \"trigger_radius\", <origin>, <spawnflags>, <radius>, <height> )"),
                "regular radius source usage error for missing dimensions");
        }
        var invalid = rig.CallFn(0x00848190,"trigger_radius",new T6HudRig.VectorArg(0,0,0),0,"bad",8f);
        rig.Check(invalid.Failed,"regular radius source Scr_GetFloat rejects nonnumeric radius");
    }
}
