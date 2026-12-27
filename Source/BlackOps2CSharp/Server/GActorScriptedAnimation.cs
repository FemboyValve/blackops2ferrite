using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using T6.Content;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // ===== t6zm 00621740 (server 00564bd0): Actor_ScriptedAnim_Think (ECX), the species2 normal + deathplant body =====
    int Actor_ScriptedAnim_Think(uint actor)
    {
        uint entity = mem.U32(actor + 4), sentient = mem.U32(actor + 8);
        _ = G_PreflightScriptedActor(entity);
        var allocation = G_ScriptedAnimationBytes(entity);
        bool deathPlant = !allocation.IsEmpty && allocation[0x65] == 1;
        if (sentient == 0 || mem.U32(sentient) != entity || mem.U32(entity + GL.gentity_t.sentient) != sentient)
            throw Trap(0x00621740, "Actor_ScriptedAnim: reciprocal sentient owner is missing");
        uint descriptor = Actor_ZombieScriptedAnimationDescriptor();
        Actor_PreflightAnimationScript(actor);
        if (mem.U8(actor + 0x2dc) == 0)
        {
            // Whole006836e0, then actual node claim/relinquishment notification.
            mem.U16(actor + 0x341) = 0;
            mem.U32(actor + 0x2b0) = mem.U32(actor + 0x2ac) = 0;
            Sentient_ClaimNode(sentient, 0);
        }
        Actor_ClearPath(actor);
        using (T6Profile.Scope("actor.think.state.other.scripted.setanim"))
        Actor_SetAnimScript(actor, descriptor, 0, 4);
        mem.U8(actor + 0x524) = 1;
        mem.U32(actor) &= ~8u;
        ushort thread = mem.U16(actor + 0x504);
        bool live = thread != 0 &&
            (inst.gScrVarGlob.objectVariableValue[thread].w & VarType.VAR_MASK) != VarType.VAR_DEAD_THREAD;
        if (!live)
        {
            uint depth = mem.U32(actor + 0xd0);
            if (depth >= ActorStateStackCapacity)
                throw Trap(0x00621740, "Actor_ScriptedAnim: simulated stack exceeds the native owner");
            if (mem.I32(actor + 0xb8 + depth * 4) == 9) Actor_PopState(actor);
            return 1;
        }
        using (T6Profile.Scope("actor.think.state.other.scripted.animthink"))
        {
            if (deathPlant)
                G_Animscripted_Think_DeathPlantFrame(entity);
            else
                G_Animscripted_Think(entity);
        }
        if (mem.U32(entity + 0x230) == 0) { Actor_PopState(actor); return 1; }
        using (T6Profile.Scope("actor.think.state.other.scripted.prethink"))
        Actor_PreThink(actor);
        Actor_SetDesiredAngles(actor + 0x1b4,
            mem.F32(entity + GE.r_currentAngles), mem.F32(entity + GE.r_currentAngles + 4));
        mem.Clear(actor + 0x1b9c, 12);
        mem.Clear(actor + 0x1bbc, 12);
        return 0;
    }

    // ===== server 0056bb30: G_AnimScripted_Think_DeathPlant(ent, tree, origin, angles) =====
    // Ground-plants a deathplant scripted animation by tracing +-18 units around origin.Z + fHeightOfs
    // with the actor hull (-15,-15,0)..(15,15,48) and mask 0x820011, then blending fEndPitch / fEndRoll.
    void G_AnimScripted_Think_DeathPlant(uint entity, T6XAnimTree tree, Span<float> f, ushort anim,
        Span<float> origin, Span<float> angles)
    {
        float heightOfs = f[28];                                                                // +0x70 fHeightOfs
        Vector3 start = new(origin[0], origin[1], heightOfs + 18f + origin[2]);
        Vector3 end = new(origin[0], origin[1], heightOfs - 18f + origin[2]);
        T6Trace trace = GTraceWorld.HandlerTrace(start, new Vector3(-15f, -15f, 0f), new Vector3(15f, 15f, 48f),
            end, mem.I32(entity + GE.s_number), 0x820011u);
        if (!trace.AllSolid && trace.Fraction < 1f)
        {
            float hitZ = (end.Z - start.Z) * trace.Fraction + start.Z;
            f[28] = hitZ - origin[2];
            origin[0] = (end.X - start.X) * trace.Fraction + start.X;
            origin[1] = (end.Y - start.Y) * trace.Fraction + start.Y;
            origin[2] = hitZ;
        }
        float lerp = 0f;
        float orientLerp = f[31];                                                               // +0x7c fOrientLerp
        if (orientLerp >= 0f)
        {
            orientLerp += 0.05f;
            if (orientLerp > 1f) orientLerp = 1f;
            f[31] = orientLerp;
            lerp = orientLerp;
        }
        else
        {
            uint infoIdx = tree.XAnimGetInfoIndex(anim);
            if (infoIdx != 0)
                lerp = tree.Pool[infoIdx].CurrentAnimTime;
        }
        angles[0] = f[29] * lerp + angles[0];                                                   // +0x74 fEndPitch
        angles[2] = f[30] * lerp + angles[2];                                                   // +0x78 fEndRoll
    }

    // ===== server 0056c040 (mode == 1 deathplant arm): G_Animscripted_Think for deathplant =====
    void G_Animscripted_Think_DeathPlantFrame(uint entity)
    {
        var bytes = G_ScriptedAnimationBytes(entity);
        if (bytes.IsEmpty) return;
        ushort anim = BinaryPrimitives.ReadUInt16LittleEndian(bytes[0x60..]);
        uint actor = mem.U32(entity + GL.gentity_t.actor);
        if (anim == 0 || !activeActorOwners.ContainsKey(actor))
        {
            G_FreeScriptedAnimation(entity);
            return;
        }
        var (_, owner, dobj) = G_PreflightScriptedActor(entity);
        var obj = Actor_AnimationStatePreflight(owner.Tree, dobj, anim, false, 0.2f);
        Span<float> rotation = stackalloc float[4], translation = stackalloc float[3];
        var f = MemoryMarshal.Cast<byte, float>(bytes);
        T6XAnimCalc.XAnimCalcAbsDelta(obj, anim, rotation, translation);
        T6ClientScriptWorld.LocalToWorldOriginAndAngles(f[..12], translation, rotation, out var origin, out var angles);
        Span<float> currentOrigin = [origin.X, origin.Y, origin.Z];
        Span<float> currentAngles = [angles.X, angles.Y, angles.Z];
        G_AnimScripted_Think_DeathPlant(entity, owner.Tree, f, anim, currentOrigin, currentAngles);
        G_ReduceScriptedOriginError(currentOrigin, f.Slice(12, 3), f.Slice(15, 3),
            BinaryPrimitives.ReadInt32LittleEndian(bytes[0x6c..]), BinaryPrimitives.ReadInt32LittleEndian(bytes[0x68..]), level_time);
        G_ReduceScriptedAnglesError(currentAngles, f.Slice(18, 3), f.Slice(21, 3));
        byte handle = mem.U8(entity + GL.gentity_t.avoidHandle);
        if (handle != T6Avoidance.Invalid)
        {
            if (mem.U32(entity + GL.gentity_t.tagInfo) != 0)
                avoidance.Disable(handle);
            else
                avoidance.UpdateNoGoal(handle, new(currentOrigin[0], currentOrigin[1], currentOrigin[2]), new(
                    (currentOrigin[0] - mem.F32(entity + GE.r_currentOrigin)) * 20f,
                    (currentOrigin[1] - mem.F32(entity + GE.r_currentOrigin + 4)) * 20f,
                    (currentOrigin[2] - mem.F32(entity + GE.r_currentOrigin + 8)) * 20f));
        }
        G_AnimScripted_UpdateEntityOriginAndAngles(entity, currentOrigin, currentAngles);
        if (bytes[0x64] == 0) { bytes[0x64] = 1; return; }
        if (!owner.Tree.XAnimHasFinished(anim)) return;
        owner.Tree.XAnimSetCompleteGoalWeight(obj, anim, 1f, 0.2f, 1f, 0, 0, false, -1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[0x60..], 0);
        G_FreeScriptedAnimation(entity);
    }
}
