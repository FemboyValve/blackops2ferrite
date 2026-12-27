using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Actual client 004dbd70; recovered GScr_IsRagdoll 005e64f0.
    // The position trajectory byte decides this query, independently of eType.
    void GScr_IsRagdoll(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        byte type = mem.U8(ent + GE.s_pos);
        GscVm.Scr_AddInt(inst, type > 11 && type < 15 ? 1 : 0);
    }

    [HudSuite("ragdoll-query")]
    static void RagdollQueryChecks(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        uint ent = T6GameMemory.Ent(18);
        // Literal source boundary cases also reject signed-byte narrowing.
        foreach (var (type, expected) in new (byte, string)[]
            { (0, "int:0"), (11, "int:0"), (12, "int:1"), (13, "int:1"),
                (14, "int:1"), (15, "int:0"), (255, "int:0") })
        {
            rig.Game.mem.U8(ent + GE.s_pos) = type;
            rig.CheckResult(rig.CallMethod(0x004dbd70, new(18)), expected, $"isragdoll trajectory {type}");
        }
        rig.Game.mem.I16(ent + GE.s_eType) = 1;
        rig.Game.mem.U8(ent + GE.s_pos) = 12;
        rig.Game.mem.U8(ent + GE.s_apos) = 0;
        rig.CheckResult(rig.CallMethod(0x004dbd70, new(18)), "int:1",
            "source query uses position trajectory, without a corpse eType or angular trajectory gate");
        rig.CheckResult(rig.CallMethod(0x004dbd70, new T6HudRig.EntityArg(18, 1)),
            "error:not an entity", "source query rejects a nonentity script class");
    }
}
