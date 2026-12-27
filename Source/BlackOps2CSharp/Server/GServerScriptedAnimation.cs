using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using T6.Content;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Paired ZM entity+230 owns MT_Alloc(128,18), not an engine heap pointer.
    // The dictionary authenticates allocation identity; all script state lives
    // in the actual shared memory-tree block, including axis and completion.
    readonly Dictionary<uint, ushort> serverScriptedAnimationNodes = [];

    Span<byte> G_ScriptedAnimationBytes(uint entity)
    {
        uint address = mem.U32(entity + 0x230);
        if (address == 0)
        {
            if (serverScriptedAnimationNodes.ContainsKey(entity))
                throw Trap(0x006ffdd0, "Scripted animation lost its retained MT allocation address");
            return [];
        }
        if (!serverScriptedAnimationNodes.TryGetValue(entity, out ushort node) ||
            address != GscVariable.MT_BUFFER_ADDRESS + (uint)node * 24)
            throw Trap(0x006ffdd0, "Scripted animation has no reciprocal MT allocation owner");
        return mt.Bytes(node, 128);
    }

    void G_FreeScriptedAnimation(uint entity)
    {
        var bytes = G_ScriptedAnimationBytes(entity);
        if (bytes.IsEmpty) return;
        ushort node = serverScriptedAnimationNodes[entity];
        mt.MT_FreeIndex(node, 128);
        serverScriptedAnimationNodes.Remove(entity);
        mem.U32(entity + 0x230) = 0;
    }

    void RetireServerScriptedAnimations()
    {
        // Validate every owner before releasing the first block.
        foreach (uint entity in serverScriptedAnimationNodes.Keys)
            _ = G_ScriptedAnimationBytes(entity).Length;
        while (serverScriptedAnimationNodes.Count != 0)
            G_FreeScriptedAnimation(serverScriptedAnimationNodes.First().Key);
    }

    (uint Actor, ActiveActorOwner Owner, T6ServerDObj DObj) G_PreflightScriptedActor(uint entity)
    {
        uint actor = mem.U32(entity + GL.gentity_t.actor);
        if ((env_.SessionModeState() & 0x10) == 0 || actor == 0 || !activeActorOwners.TryGetValue(actor, out var owner) ||
            owner.Lerp.Retired || mem.U32(actor + 4) != entity ||
            (mem.U32(actor) & 1) == 0 || mem.I32(actor + 0xc) != 2 ||
            mem.I32(actor + 0x1bc8) == 0 || mem.U8(entity + GE.r_inuse) == 0 ||
            mem.U16(entity + GE.s_eType) != 16)
            throw Trap(0x0057a650, "Scripted animation requires its real living species2 actor/tree owner");
        var dobj = Com_GetServerDObj(mem.I32(entity + GE.s_number));
        if (dobj == null || !ReferenceEquals(dobj.ActorAnimationTree, owner.Tree))
            throw Trap(0x0057a650, "Scripted animation requires its constructor's live DObj/tree");
        byte handle = mem.U8(entity + GL.gentity_t.avoidHandle);
        if (handle != T6Avoidance.Invalid &&
            (avoidance.Get(handle) is not { } agent || agent.Entity != mem.I32(entity + GE.s_number)))
            throw Trap(0x006ffdd0, "Scripted animation avoidance handle has no reciprocal live owner");
        _ = G_ScriptedAnimationBytes(entity).Length;
        return (actor, owner, dobj);
    }

    // Selected ordinary unlinked normal domain of actual0057a650. Its paired
    // eleven-word caller supplies goalTime separately from interpolationDuration.
    // This owner is not a substitute for ScrCmd's immediate movement composition.
    void G_Animscripted(uint entity, ReadOnlySpan<float> origin, ReadOnlySpan<float> angles,
        uint anim, uint root, byte mode, float goalTime, float interpolationDuration)
    {
        var (actor, owner, dobj) = G_PreflightScriptedActor(entity);
        if (mode != 0 || root != 0 || anim > ushort.MaxValue || origin.Length != 3 || angles.Length != 3)
            throw Trap(0x0057a650, "Scripted animation deathplant/nonzero-root domain is not ported");
        //81b750 preserves real look-at weights. Refuse only that live branch.
        if (mem.F32(actor + 0x284) != 0f && mem.U8(actor + 0x29f) != 0)
            throw Trap(0x0081b750, "Scripted animation active look-at weight owner is not ported");
        var tree = owner.Tree;
        var obj = Actor_AnimationStatePreflight(tree, dobj, anim, false, goalTime);
        // Resolve policy and root delta before allocation or tree mutation.
        bool blends = DvarBool("tu11_use_animscripted_blends");
        Span<float> axis = stackalloc float[12], rotation = stackalloc float[4], translation = stackalloc float[3];
        GscBuiltinsCommon.AnglesToAxis(angles, axis[..9]);
        origin.CopyTo(axis[9..]);
        T6XAnimCalc.XAnimCalcAbsDelta(obj, anim, rotation, translation);
        T6ClientScriptWorld.LocalToWorldOriginAndAngles(axis, translation, rotation, out var rootOrigin, out var rootAngles);
        var bytes = G_ScriptedAnimationBytes(entity);
        if (bytes.IsEmpty)
        {
            ushort node = mt.MT_AllocIndex(128, 0x12);
            if (node == 0) throw Trap(0x0057a650, "Scripted animation MT allocation failed");
            try { serverScriptedAnimationNodes.Add(entity, node); }
            catch { mt.MT_FreeIndex(node, 128); throw; }
            mem.U32(entity + 0x230) = GscVariable.MT_BUFFER_ADDRESS + (uint)node * 24;
            bytes = mt.Bytes(node, 128);
        }
        var f = MemoryMarshal.Cast<byte, float>(bytes);
        axis.CopyTo(f);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[0x60..], checked((ushort)anim));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[0x62..], checked((ushort)root));
        bytes[0x64] = 0; bytes[0x65] = mode;
        BinaryPrimitives.WriteInt32LittleEndian(bytes[0x68..], unchecked(level_time - 50));
        int duration = T6GrenadeMath.Cvttss2si(interpolationDuration * 1000f);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[0x6c..], duration);
        tree.XAnimClearTreeGoalWeightsStrict(0, goalTime);
        // AbsDelta consumes goal weights: authenticate before mutation above,
        // then calculate the result in the native post-clear order.
        T6XAnimCalc.XAnimCalcAbsDelta(obj, anim, rotation, translation);
        T6ClientScriptWorld.LocalToWorldOriginAndAngles(axis, translation, rotation, out rootOrigin, out rootAngles);
        for (int i = 0; i != 3; ++i)
        {
            f[12 + i] = mem.F32(entity + GE.r_currentOrigin + (uint)i * 4) - Component(rootOrigin, i);
            float turns = (mem.F32(entity + GE.r_currentAngles + (uint)i * 4) - Component(rootAngles, i)) * (1f / 360f);
            f[18 + i] = (turns - MathF.Floor(turns + 0.5f)) * 360f;
        }
        if (blends || (!(interpolationDuration > 0f) && goalTime == 0f))
        {
            f.Slice(12, 12).Clear();
        }
        else
        {
            float reduction = interpolationDuration > 0f ? 50f / duration : 50f / goalTime;
            for (int i = 0; i != 3; ++i)
            {
                f[15 + i] = f[12 + i] * reduction;
                f[21 + i] = MathF.Abs(f[18 + i] * reduction);
            }
        }
    }

    static float Component(Vector3 value, int index) => index == 0 ? value.X : index == 1 ? value.Y : value.Z;

    // Whole paired005347e0. Ordered COMISS rejects NaN at the >1 arm.
    static bool G_ReduceScriptedOriginError(Span<float> origin, Span<float> error,
        ReadOnlySpan<float> reduction, int lerpTime, int startTime, int time)
    {
        float squared = error[0] * error[0] + error[1] * error[1] + error[2] * error[2];
        if (squared == 0f) return false;
        if (squared > 1f && time < unchecked(lerpTime + startTime))
        {
            for (int i = 0; i != 3; ++i) { origin[i] += error[i]; error[i] -= reduction[i]; }
        }
        else error.Clear();
        return true;
    }

    // Whole paired004dc530; caller's two extra time words are genuinely unread.
    static void G_ReduceScriptedAnglesError(Span<float> angles, Span<float> error, ReadOnlySpan<float> reduction)
    {
        for (int i = 0; i != 3; ++i)
        {
            float value = error[i], step = reduction[i];
            if (value == 0f) continue;
            // COMISS JBE is true for unordered. Preserve that branch, including
            // the second -step comparison; C# <= alone drops the native NaN arm.
            if (!(value > step))
            {
                if (!(-step > value)) { angles[i] += value; error[i] = 0f; continue; }
                value += step;
            }
            else value -= step;
            error[i] = value;
            angles[i] = T6GrenadeMath.AngleNormalize360(angles[i] + value);
        }
    }

    // Complete selected normal unlinked actor branch of paired006ffdd0. Time
    // comes only from the real server DObj/tree update; no parallel timer/notify.
    void G_Animscripted_Think(uint entity)
    {
        var bytes = G_ScriptedAnimationBytes(entity);
        if (bytes.IsEmpty) return;
        ushort anim = BinaryPrimitives.ReadUInt16LittleEndian(bytes[0x60..]);
        uint actor = mem.U32(entity + GL.gentity_t.actor);
        if (anim == 0 || !activeActorOwners.ContainsKey(actor))
        { G_FreeScriptedAnimation(entity); return; }
        var (_, owner, dobj) = G_PreflightScriptedActor(entity);
        if (bytes[0x65] != 0)
            throw Trap(0x006ffdd0, "Scripted animation deathplant Think owner is not ported");
        var obj = Actor_AnimationStatePreflight(owner.Tree, dobj, anim, false, 0.2f);
        Span<float> rotation = stackalloc float[4], translation = stackalloc float[3];
        var f = MemoryMarshal.Cast<byte, float>(bytes);
        T6XAnimCalc.XAnimCalcAbsDelta(obj, anim, rotation, translation);
        T6ClientScriptWorld.LocalToWorldOriginAndAngles(f[..12], translation, rotation, out var origin, out var angles);
        Span<float> currentOrigin = stackalloc float[3] { origin.X, origin.Y, origin.Z };
        Span<float> currentAngles = stackalloc float[3] { angles.X, angles.Y, angles.Z };
        G_ReduceScriptedOriginError(currentOrigin, f.Slice(12, 3), f.Slice(15, 3),
            BinaryPrimitives.ReadInt32LittleEndian(bytes[0x6c..]), BinaryPrimitives.ReadInt32LittleEndian(bytes[0x68..]), level_time);
        G_ReduceScriptedAnglesError(currentAngles, f.Slice(18, 3), f.Slice(21, 3));
        byte handle = mem.U8(entity + GL.gentity_t.avoidHandle);
        if (handle != T6Avoidance.Invalid)
        {
            if (mem.U32(entity + GL.gentity_t.tagInfo) != 0)
                avoidance.Disable(handle);                                                      // 006ffec2 00582780
            else
                avoidance.UpdateNoGoal(handle, new(currentOrigin[0], currentOrigin[1], currentOrigin[2]), new(
                    (currentOrigin[0] - mem.F32(entity + GE.r_currentOrigin)) * 20f,
                    (currentOrigin[1] - mem.F32(entity + GE.r_currentOrigin + 4)) * 20f,
                    (currentOrigin[2] - mem.F32(entity + GE.r_currentOrigin + 8)) * 20f));
        }
        G_AnimScripted_UpdateEntityOriginAndAngles(entity, currentOrigin, currentAngles);      // 006fff62 0081ba80
        if (bytes[0x64] == 0) { bytes[0x64] = 1; return; }
        if (!owner.Tree.XAnimHasFinished(anim)) return;
        owner.Tree.XAnimSetCompleteGoalWeight(obj, anim, 1f, 0.2f, 1f, 0, 0, false, -1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[0x60..], 0);
        G_FreeScriptedAnimation(entity);
    }

    // ===== t6zm 0081ba80: G_AnimScripted_UpdateEntityOriginAndAngles (ent @ESI, origin @EDI, angles) =====
    // A linked entity applies the animation in its link frame: the transform times parentInvAxis x parent axis (0049da10),
    // then its tag axis is recomputed; an unlinked one takes the origin and angles as they are.
    void G_AnimScripted_UpdateEntityOriginAndAngles(uint entity, ReadOnlySpan<float> origin, ReadOnlySpan<float> angles)
    {
        uint info = mem.U32(entity + GL.gentity_t.tagInfo);
        if (info == 0)
        {
            WriteVec(entity + GE.r_currentOrigin, origin.ToArray());
            WriteVec(entity + GE.r_currentAngles, angles.ToArray());
            return;
        }
        Span<float> parent = stackalloc float[12], inverse = stackalloc float[12], frame = stackalloc float[12],
            local = stackalloc float[12], result = stackalloc float[12], resultAngles = stackalloc float[3];
        G_CalcTagParentAxis(entity, parent);                                                    // 0049da24 006b1240
        for (int i = 0; i < 12; ++i) inverse[i] = mem.F32(info + TagParentInvAxis + (uint)i * 4);
        LinkMultiply43(inverse, parent, frame);                                                 // 0049da37 004a4df0
        GscBuiltinsCommon.AnglesToAxis(angles, local[..9]);                                     // 0081bacc 00429360
        origin.CopyTo(local[9..]);
        LinkMultiply43(local, frame, result);                                                   // 0081bae0 004a4df0
        for (int c = 0; c < 3; ++c) mem.F32(entity + GE.r_currentOrigin + (uint)c * 4) = result[9 + c];
        GscBuiltinsCommon.AxisToAngles(result[..9], resultAngles);                              // 0081bb1b 005872d0
        WriteVec(entity + GE.r_currentAngles, resultAngles.ToArray());
        G_CalcTagAxis(entity, false);                                                           // 0081bb23 004c3280
    }
}
