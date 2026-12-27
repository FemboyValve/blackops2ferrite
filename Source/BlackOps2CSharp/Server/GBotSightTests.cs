using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("botsight")]
    static void CheckBotSight(T6HudRig rig)
    {
        // Independently expected results and call order: unchanged client
        // 004431c0, Tests/LaneHOracle/bot_sight_client_oracle.py.
        (float Visibility, bool Clear, int Hit, bool Registry, int Target, float Fraction,
            int HitType, int HitId, bool Result, string Calls)[] cases =
        [
            (0.19f, true, 0, false, 32, 1, 0, 0, false, ""),
            (0.2f, true, 0, false, 32, 1, 0, 0, true, "PL"),
            (1, false, 7, false, 32, 1, 0, 0, false, "P"),
            (1, false, 0, false, 32, 1, 0, 0, true, "P"),
            (1, true, 0, true, 32, .3f, 1, 1, true, "PT"),
            (1, true, 0, true, 31, .3f, 1, 1, true, "PTL"),
            (1, true, 5, true, 7, .3f, 1, 1, true, "PTL"),
            (1, true, 5, true, 7, .3f, 0, 1, false, "PTL"),
            (1, true, 0, false, 32, .3f, 1, 9, true, "PL"),
            (1, true, 5, false, 32, .3f, 1, 9, false, "PL"),
        ];
        foreach (var c in cases)
        {
            string calls = "";
            bool actual = T6ServerGame.BotSightAdmission(c.Visibility,
                () => { calls += "P"; return (c.Clear, c.Hit); }, c.Registry,
                () => { calls += "T"; return c.Target; },
                () => { calls += "L"; return T6Trace.Clear with { Fraction = c.Fraction, HitType = c.HitType, HitId = c.HitId }; }, 1);
            rig.Check(actual == c.Result, $"native sight admission {c}");
            rig.Check(calls == c.Calls, $"native sight boundary order {c}");
        }
        rig.Check(!T6ServerGame.TraceOwnerIgnored(7, 3, 2, 5, true), "AllowChildren traces child owned by self");
        rig.Check(T6ServerGame.TraceOwnerIgnored(7, 3, 2, 5, false), "ordinary trace ignores own child");
        rig.Check(T6ServerGame.TraceOwnerIgnored(7, 6, 2, 5, true), "AllowChildren still ignores sibling owned by parent");
        rig.Check(T6ServerGame.TraceOwnerIgnored(2, 0, 2, 5, true), "AllowChildren still ignores self");
        rig.Check(!T6ServerGame.TraceOwnerIgnored(5, 0, 2, 5, true), "AllowChildren does not ignore parent itself");

        T6ServerGame g = rig.Game;
        using var isolated = rig.Isolate();
        var savedTargets = g.targetRegistry.Select(t => (t.Entity, t.Offset, t.Material, t.OffscreenMaterial, t.Flags)).ToArray();
        g.ResetTargetRegistry();
        var entities = new List<uint>();
        try
        {
            for (int i = 0; i < 32; ++i)
            {
                uint entity = g.G_Spawn(); entities.Add(entity);
                var arg = new T6HudRig.EntityArg(g.mem.I32(entity + GE.s_number));
                rig.CheckResult(rig.CallFn(0x006097b0, arg, new T6HudRig.VectorArg(1, 2, 3)), "none", "actual script target registration");
                rig.Check(g.Target_GetTargetIndex(entity) == i, "native target slot ordering including slot31");
            }
            uint extra = g.G_Spawn(); entities.Add(extra);
            rig.Check(g.Target_GetTargetIndex(extra) == 32, "unregistered native target sentinel32");
            rig.CheckResult(rig.CallFn(0x006097b0, new T6HudRig.EntityArg(g.mem.I32(extra + GE.s_number)), new T6HudRig.VectorArg(1, 2, 3)),
                "error:Maximum number of targets exceeded", "actual script target capacity guard");
            g.G_FreeEntity(entities[7]);
            rig.Check(g.Target_GetTargetIndex(entities[7]) == 32, "entity free removes source target ownership");
            rig.CheckResult(rig.CallFn(0x006097b0, new T6HudRig.EntityArg(g.mem.I32(extra + GE.s_number)), new T6HudRig.VectorArg(1, 2, 3)),
                "none", "source target reuses first vacant slot");
            rig.Check(g.Target_GetTargetIndex(extra) == 7, "freed slot7 reused rather than compacting table");
            g.TargetRemoveAll();
            rig.Check(entities.All(entity => g.Target_GetTargetIndex(entity) == 32), "shutdown target removal clears all owner entries");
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
