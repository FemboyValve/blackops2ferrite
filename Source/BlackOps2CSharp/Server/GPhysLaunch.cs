using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// SRV-PHYS: the script method physicslaunch and the trajectory it sets up (t6mp addresses, t6zm twins in brackets; every
// twin pair is instruction-identical once 6+ hex digit addresses are masked).
//
//   ScriptEntCmd_PhysicsLaunch      00402870 [00691ea0]  physicslaunch( [contact point, initial force] )
//   ScriptMover_SetupPhysicsLaunch  006735e0 [00612c70]  pos / apos become trType 0xa (TR_PHYSICS)
//
// physicslaunch only rewrites the entity's trajectories: pos.trBase / apos.trBase take the current pose, pos.trDelta the
// initial force, apos.trDelta the contact point, pos.trDuration counts the launches of a body already under physics, and
// both types become 0xa. The body itself is created on the entity's next frame by G_MoverTeam's physics arm
// (GPhysEntity.cs: G_CalcEntityPhysicsPositions 004be6c0 -> G_CreatePhysicsObject 00838570).
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ===== t6mp 00402870: ScriptEntCmd_PhysicsLaunch(entref) [t6zm 00691ea0] =====
    // The script mover prologue (not an entity / not a script_brushmodel, script_model, script_origin or light: the object
    // errors 006303e0). Two parameters: the contact point (0) and the initial force (1) (Scr_GetVector 006be970); any other
    // count: both zero. A script_brushmodel whose clip model has no brushes, or any other class without a server DObj, is
    // the script error (005bf5e0, not terminal) and no launch; otherwise ScriptMover_SetupPhysicsLaunch(pos, apos, contact,
    // force).
    void ScriptEntCmd_PhysicsLaunch(scr_entref_t entref)
    {
        uint ent = ScriptMoverEntity(entref);                                                   // 00402874..004028e4
        Span<float> contact = stackalloc float[3], force = stackalloc float[3];
        if (GscVm.Scr_GetNumParam(inst) == 2)                                                   // 004028e8 006bc560
        {
            GscVm.Scr_GetVector(inst, 0, contact);                                              // 004028fe 006be970
            GscVm.Scr_GetVector(inst, 1, force);                                                // 0040290c
        }
        if (mem.U16(ent + GE.classname) == scr_const["script_brushmodel"])                      // 0040293d (scr_const 024e5658)
        {
            uint cmodel = CM_ClipHandleToModelForPhysics(mem.I16(ent + GL.entityState_s.index), 0x00402955);
            XMemory m = Database.Memory;
            uint nodes = m.U32(LevelClipMapHeader() + (uint)L.clipMap_t.info + (uint)L.ClipInfo.leafbrushNodes);   // 0040295d 02531d24
            uint node = nodes + m.U32(cmodel + (uint)L.cmodel_t.leaf + (uint)L.cLeaf_s.leafBrushNode) * (uint)L.cLeafBrushNode_s.Size;
            if (m.U16(node + (uint)L.cLeafBrushNode_s.leafBrushCount) == 0)                    // 00402969
            {
                GscVm.Scr_Error(inst, "Can't put a brush model with out brushes into physics", false);   // 0040297a 005bf5e0
                return;
            }
        }
        else if (Com_GetServerDObj(mem.I32(ent + GE.s_number)) == null)                         // 0040298a 00459e30
        {
            GscVm.Scr_Error(inst, "Can't put an entity with out a model into physics", false);   // 0040299d 005bf5e0
            return;
        }
        ScriptMover_SetupPhysicsLaunch(ent + EntityPos, ent + EntityApos, contact, force);      // 004029bc 006735e0
    }

    // ===== t6mp 00443690: CM_ClipHandleToModel(handle), the cmodel arm (T6PhysPreset, GPhysPreset.cs) over the level's clip map =====
    // A handle at or past the clip map's submodel count (unsigned) is the thread's box model, which the port does not keep: a
    // loud trap at the caller's address.
    uint CM_ClipHandleToModelForPhysics(int handle, uint caller) =>
        T6PhysPreset.CM_ClipHandleToModel(Database.Memory, LevelClipMapHeader(), (uint)handle, caller);

    // ===== t6mp 006735e0: ScriptMover_SetupPhysicsLaunch(pTr, paTr, contact_point, initial_force) [t6zm 00612c70] =====
    // A trajectory already under physics counts one more launch in trDuration (else 0); trTime = level.time. Both bases take
    // the trajectory's value now (the stationary / linear / 0xe / physics types their base, else BG_EvaluateTrajectory
    // 0047f7a0), then pos.trDelta = force and apos.trDelta = contact (x87 fld / fstp: exact copies) and both types become 0xa.
    // Shared with the destructible launch (GDestructibleDamage.cs).
    void ScriptMover_SetupPhysicsLaunch(uint position, uint angles, ReadOnlySpan<float> contact, ReadOnlySpan<float> force)
    {
        mem.I32(position + 8) = mem.U8(position) == TrPhysics ? mem.I32(position + 8) + 1 : 0; // 006735eb..006735f4
        mem.I32(position + 4) = level_time;                                                     // 00673601
        Span<float> p = stackalloc float[3], a = stackalloc float[3];
        BG_EvaluateTrajectoryBase(position, level_time, p);                                     // 00673604..00673645
        BG_EvaluateTrajectoryBase(angles, level_time, a);                                       // 0067364f..00673694
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(position + 12 + i * 4) = p[(int)i]; mem.F32(angles + 12 + i * 4) = a[(int)i];
            mem.F32(position + 24 + i * 4) = force[(int)i]; mem.F32(angles + 24 + i * 4) = contact[(int)i];
        }
        mem.U8(position) = mem.U8(angles) = TrPhysics;                                          // 006736f3 / 006736f6
    }
}
