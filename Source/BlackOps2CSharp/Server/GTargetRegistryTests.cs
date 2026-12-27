using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("rocket-script-targets")]
    static void RocketScriptTargets(T6HudRig rig)
    {
        var g = rig.Game;
        using var isolation = rig.Isolate();
        var savedTargets = g.targetRegistry.Select(t => (t.Entity, t.Offset, t.Material, t.OffscreenMaterial, t.Flags)).ToArray();
        g.ResetTargetRegistry();
        var entities = new List<uint>();
        try
        {
            rig.ConnectPlayer(0, 1);
            uint player = T6GameMemory.Ent(0);
            uint target = g.G_Spawn(); entities.Add(target);
            var targetArg = new T6HudRig.EntityArg(g.mem.I32(target + GE.s_number));
            var playerArg = new T6HudRig.EntityArg(0);
            var authored = new Vector3(1.25f, -2.75f, 3.125f);
            rig.Check(!g.G_TargetGetOffset(target, out var absent) && absent == Vector3.Zero,
                "unregistered target returns false and overwrites all offset components with zero");
            rig.Check(!g.EntityIsScriptTarget(0), "null target has no top-attack profile");
            rig.CheckResult(rig.CallFn(0x006097b0, targetArg,
                new T6HudRig.VectorArg(authored.X, authored.Y, authored.Z)), "none", "real script producer registers authored offset");
            rig.Check(g.G_TargetGetOffset(target, out var offset) && offset == authored,
                "registered missile offset retains floats rather than configstring integer projection");
            rig.Check((g.mem.U32(target + GE.flags) & 0x1000000) != 0,
                "producer retains the source entity's target-reference lifecycle flag");
            rig.CheckResult(rig.CallFn(0x004d4d30, targetArg, "direct"), "none", "source direct-attack setter");
            rig.Check(!g.EntityIsScriptTarget(target) && g.Target_GetTargetIndex(target) == 0,
                "paired004153f0 returns flags bit zero even when direct target belongs to table");
            rig.CheckResult(rig.CallMethod(0x006e07f0, playerArg), "none", "clear initial lock state");
            rig.CheckResult(rig.CallMethod(0x00414870, playerArg, targetArg), "none", "actual direct-target weapon lock");
            var ps = g.LoadPlayerState(player);
            rig.Check((ps.WeapLockFlags & 15) == 11 && ps.WeapLockedEntnum == g.mem.I32(target + GE.s_number),
                "direct-target lock publishes flags1|2|8 and the actual entity number");
            rig.CheckResult(rig.CallFn(0x004d4d30, targetArg, "top"), "none", "source top-attack setter");
            rig.Check(g.EntityIsScriptTarget(target), "paired004153f0 admits registered top-attack bit");
            rig.CallMethod(0x006e07f0, playerArg);
            rig.CallMethod(0x00414870, playerArg, targetArg);
            rig.Check((g.LoadPlayerState(player).WeapLockFlags & 15) == 7,
                "top-target lock publishes flags1|2|4 without the direct bit");
            rig.CallFn(0x006097b0, targetArg, new T6HudRig.VectorArg(-.5f, 7.25f, -9.125f));
            rig.Check(g.Target_GetTargetIndex(target) == 0 && g.G_TargetGetOffset(target, out offset) &&
                offset == new Vector3(-.5f, 7.25f, -9.125f) && g.EntityIsScriptTarget(target),
                "repeat producer updates source float offset in place without clearing attack profile");
            rig.CheckResult(rig.CallFn(0x00448f00, targetArg), "none", "real script target removal");
            rig.Check(!g.G_TargetGetOffset(target, out offset) && offset == Vector3.Zero && !g.EntityIsScriptTarget(target),
                "script removal retires both offset and attack-profile consumers");
            g.mem.F32(target + GE.r_currentOrigin + 8) = 16777216f;
            for (uint component = 0; component < 12; component += 4)
            {
                g.mem.F32(target + GE.r_mins + component) = 0;
                g.mem.F32(target + GE.r_maxs + component) = 0;
                g.mem.F32(target + GE.r_currentAngles + component) = 0;
            }
            g.mem.F32(target + GE.r_maxs + 8) = 2f;
            rig.CallFn(0x006097b0, targetArg);
            rig.Check(g.G_TargetGetOffset(target, out offset) && offset == Vector3.Zero,
                "default non-sentient producer retains paired shoot-at-position addition/subtraction rounding");
            rig.CallFn(0x006097b0, targetArg, new T6HudRig.VectorArg(4, 5, 6));
            g.G_FreeEntity(target);
            rig.Check(!g.G_TargetGetOffset(target, out offset) && offset == Vector3.Zero && !g.EntityIsScriptTarget(target),
                "real entity free retires target references before recycled entity slots can alias them");
            g.G_InitTargets();
            rig.Check(g.targetRegistry.All(t => t.Entity == 0), "actual map target initialization clears all32 owned slots");
        }
        finally
        {
            g.TargetRemoveAll();
            foreach (uint entity in entities)
                if (g.mem.U8(entity + GE.r_inuse) != 0) g.G_FreeEntity(entity);
            for (int i = 0; i < savedTargets.Length; ++i)
            {
                var saved = savedTargets[i]; var target = g.targetRegistry[i];
                target.Entity = saved.Entity; target.Offset = saved.Offset; target.Material = saved.Material;
                target.OffscreenMaterial = saved.OffscreenMaterial; target.Flags = saved.Flags;
            }
        }
    }
}
