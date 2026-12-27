using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// A carrying mover pushes what stands on it: G_MoverPush (t6mp 00837fa0, server 005b54f0) moves the mover to its recorded
// pose at level.time and carries every missile, item, player-type, 0x10 or physics entity whose ground entity it is (not a
// client, not tag-linked) by the motion between its last two records (G_PushEntity t6mp 005e30a0, server 005b52f0); a carried
// entity that is itself a mover or a vehicle records its new pose. Clients are not pushed: a player riding a mover follows it
// through BG_AdjustPositionForMover in Pmove and ClientThink (GMoverAdjust.cs).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>SV_AreaEntities' content mask of the push (t6mp 00838428).</summary>
    const int MoverPushContents = 0x6008180;
    readonly List<int> moverPushList_ = new();

    // ===== t6mp 00837fa0: G_MoverPush(pusher (edi), mi) (server 005b54f0) =====
    void G_MoverPush(uint pusher, MoverInfo mi)
    {
        int last = mi.LastRecord, prev = mi.PrevRecord;
        Span<float> move = stackalloc float[3], amove = stackalloc float[3];
        for (int k = 0; k < 3; ++k)                                                             // 00837fb4..0083800a
            move[k] = mi.Origins[last * 3 + k] - mi.Origins[prev * 3 + k];
        for (int k = 0; k < 3; ++k)                                                             // 00838010..00838067
            amove[k] = mi.Angles[last * 3 + k] - mi.Angles[prev * 3 + k];
        Span<float> mins = stackalloc float[3], maxs = stackalloc float[3];
        for (int k = 0; k < 3; ++k)                                                             // 0083806d..008380c7
        {
            mins[k] = mem.F32(pusher + GE.r_mins + (uint)k * 4);
            maxs[k] = mem.F32(pusher + GE.r_maxs + (uint)k * 4);
        }
        ParentedPathnodeListUpdate(pusher, amove);                                              // 008380d6..008381b4 (AnglesToAxis 004d01f0, 0051c120, GPathParented.cs)

        // 008381bc..0083826f: a script model (eType 6) with a model grows the box by the model's static bounds (006ef820).
        if (mem.U16(pusher + GE.s_eType) == 6 && mem.U16(pusher + GE.model) is ushort model && model != 0
            && ModelStaticBounds(cached_models[model], out float[] modelMins, out float[] modelMaxs))
        {
            for (int k = 0; k < 3; ++k)
            {
                if (mins[k] > modelMins[k]) mins[k] = modelMins[k];                              // comiss / jbe: NaN keeps
                if (modelMaxs[k] > maxs[k]) maxs[k] = modelMaxs[k];
            }
        }

        uint origin = pusher + GE.r_currentOrigin, angles = pusher + GE.r_currentAngles;
        float radius;
        Span<float> totalMins = stackalloc float[3], totalMaxs = stackalloc float[3];
        // 0083826f..008382dc: ucomiss == 0 for the current angles and the angle move (NaN is not zero).
        if (mem.F32(angles) == 0f && mem.F32(angles + 4) == 0f && mem.F32(angles + 8) == 0f
            && amove[0] == 0f && amove[1] == 0f && amove[2] == 0f)
        {
            radius = 1f;                                                                        // c6bca8
            for (int k = 0; k < 3; ++k)                                                         // 008382de..00838332
            {
                totalMins[k] = mem.F32(origin + (uint)k * 4) + mins[k];
                totalMaxs[k] = mem.F32(origin + (uint)k * 4) + maxs[k];
            }
        }
        else
        {
            radius = (float)BoundsRadiusOf(mins, maxs);                                         // 00838344 005b5e40, fstp
            for (int k = 0; k < 3; ++k)
                totalMins[k] = totalMaxs[k] = mem.F32(origin + (uint)k * 4);
        }
        for (int k = 0; k < 3; ++k)                                                             // 00838384..008383c2
        {
            totalMaxs[k] += radius;
            totalMins[k] -= radius;
        }
        for (int k = 0; k < 3; ++k)                                                             // 008383c8..0083841c: comiss > 0
        {
            if (move[k] > 0f) totalMaxs[k] += move[k];
            else totalMins[k] += move[k];
        }
        SV_UnlinkEntity(pusher);                                                                // 00838423 0062f350
        SV_AreaEntities(totalMins, totalMaxs, MoverPushContents, moverPushList_, 0x400);       // 00838444 005ea190
        int count = moverPushList_.Count;
        Span<float> pose = stackalloc float[3], poseAngles = stackalloc float[3];
        for (int k = 0; k < 3; ++k)
        {
            pose[k] = mem.F32(origin + (uint)k * 4);
            poseAngles[k] = mem.F32(angles + (uint)k * 4);
        }
        mi.GetPosition(level_time, pose, poseAngles);                                           // 00838460 005d0350
        for (int k = 0; k < 3; ++k)
        {
            mem.F32(origin + (uint)k * 4) = pose[k];
            mem.F32(angles + (uint)k * 4) = poseAngles[k];
        }
        SV_LinkEntity(pusher);                                                                  // 00838466 004090a0

        int pusherNumber = mem.I32(pusher + GE.s_number);
        for (int i = 0; i < count; ++i)                                                         // 00838480..0083855d
        {
            uint check = T6GameMemory.Ent(moverPushList_[i]);
            if (mem.U32(check + GE.client) != 0)
                continue;
            ushort eType = mem.U16(check + GE.s_eType);
            if (eType is not (4 or 3 or 1 or 0x10) && mem.U8(check + (uint)GL.gentity_t.physicsObject) == 0)
                continue;
            uint tagInfo = mem.U32(check + (uint)GL.gentity_t.tagInfo);
            bool linkedToPusher = false;
            for (uint t = tagInfo; t != 0; t = mem.U32(mem.U32(t) + (uint)GL.gentity_t.tagInfo))   // 008384cc..008384e6
            {
                if (mem.U32(t) == pusher)
                {
                    linkedToPusher = true;
                    break;
                }
            }
            if (linkedToPusher || tagInfo != 0)
                continue;
            if (mem.I16(check + GE.s_groundEntityNum) != pusherNumber)                          // 008384ec..008384f5
                continue;
            G_PushEntity(check, pusher, amove, mi);                                             // 00838504 005e30a0
            SvUpdateMoverInfoCurrent(check, level_time);                                        // 00838509..00838548 00531a00
        }
    }

    // ===== t6mp 005e30a0: G_PushEntity(check, pusher, move, amove, mi) (server 005b52f0) =====
    // (move is unused.) A client is not carried by a pusher with eFlags2 0x10000000 or a remote-controlled vehicle. The
    // origin is carried by the last record's rotation and translation into r.currentOrigin and s.pos.trBase; a client's
    // delta_angles yaw takes the yaw move and its ps.origin the new origin; a missile (eType 4) and an item (eType 3) turn by
    // the angle move (r.currentAngles, s.apos.trBase), a missile's surface normal by the rotation; relinked when linked.
    void G_PushEntity(uint check, uint pusher, ReadOnlySpan<float> amove, MoverInfo mi)
    {
        uint client = mem.U32(check + GE.client);
        if (client != 0)                                                                        // 005e30a8..005e30d7
        {
            if ((mem.U32(pusher + GE.s_lerp + GL.LerpEntityState.eFlags2) & 0x10000000) != 0)
                return;
            if (mem.U16(pusher + GE.s_eType) == ET_VEHICLE)                                     // 005e30c9..005e30d7 -> 00498c20 (server 005b52f0)
            {
                uint def = VehDef(mem.U8(pusher + VehUn2 + 2));                                 // bg_vehicleDefs[pusher->s.un2.animState.subState]
                if (Database.Memory.I32(def + (uint)L.VehicleDef.remoteControl) != 0)
                    return;
            }
        }
        Span<float> v = stackalloc float[3];
        for (int k = 0; k < 3; ++k)
            v[k] = mem.F32(check + GE.r_currentOrigin + (uint)k * 4);
        mi.ApplyRotationTranslation(v);                                                         // 005e3114 00419f40
        for (int k = 0; k < 3; ++k)
        {
            mem.F32(check + GE.r_currentOrigin + (uint)k * 4) = v[k];
            mem.F32(check + GE.s_pos + GL.trajectory_t.trBase + (uint)k * 4) = v[k];
        }
        if (client != 0)                                                                        // 005e3156..005e319c
        {
            mem.F32(client + GL.playerState_s.delta_angles + 4) = amove[1] + mem.F32(client + GL.playerState_s.delta_angles + 4);
            for (int k = 0; k < 3; ++k)
                mem.F32(client + GL.playerState_s.origin + (uint)k * 4) = v[k];
        }
        ushort eType = mem.U16(check + GE.s_eType);
        if (eType == 4)                                                                         // 005e31a1..005e321e
        {
            for (int k = 0; k < 3; ++k)
                mem.F32(check + GE.r_currentAngles + (uint)k * 4) = mem.F32(check + GE.r_currentAngles + (uint)k * 4) + amove[k];
            for (int k = 0; k < 3; ++k)
                mem.F32(check + GE.s_apos + GL.trajectory_t.trBase + (uint)k * 4) = mem.F32(check + GE.s_apos + GL.trajectory_t.trBase + (uint)k * 4) + amove[k];
            Span<float> normal = stackalloc float[3];
            for (int k = 0; k < 3; ++k)
                normal[k] = mem.F32(check + MissileSurfaceNormal + (uint)k * 4);
            mi.ApplyRotation(normal);                                                           // 005e321e 005930c0
            for (int k = 0; k < 3; ++k)
                mem.F32(check + MissileSurfaceNormal + (uint)k * 4) = normal[k];
        }
        if (mem.U16(check + GE.s_eType) == 3)                                                   // 005e3223..005e3292
        {
            for (int k = 0; k < 3; ++k)
                mem.F32(check + GE.r_currentAngles + (uint)k * 4) = amove[k] + mem.F32(check + GE.r_currentAngles + (uint)k * 4);
            for (int k = 0; k < 3; ++k)
                mem.F32(check + GE.s_apos + GL.trajectory_t.trBase + (uint)k * 4) = mem.F32(check + GE.s_apos + GL.trajectory_t.trBase + (uint)k * 4) + amove[k];
        }
        if (mem.U8(check + GE.r_linked) != 0)                                                   // 005e3297..005e32a3
            SV_LinkEntity(check);
    }

    // ===== t6mp 006ef820: the static bounds of cached model (cached_models[index], its 0046e080) =====
    // No collision surface: false. Else the first surface's mins / maxs, each later surface lowering mins (comiss surf > cur
    // keeps the current, so NaN takes the surface's) and raising maxs (comiss cur > surf keeps the current).
    bool ModelStaticBounds(uint model, out float[] mins, out float[] maxs)
    {
        mins = new float[3];
        maxs = new float[3];
        if (model == 0)
            throw Trap(0x006ef828, "G_MoverPush: the pusher's model index has no cached model");
        var z = Database.Memory;
        int count = z.I32(model + (uint)L.XModel.numCollSurfs);
        if (count == 0)
            return false;                                                                       // 0046e084..0046e08f
        uint surfs = z.U32(model + (uint)L.XModel.collSurfs);
        for (int k = 0; k < 3; ++k)
        {
            mins[k] = z.F32(surfs + (uint)L.XModelCollSurf_s.mins + (uint)k * 4);
            maxs[k] = z.F32(surfs + (uint)L.XModelCollSurf_s.maxs + (uint)k * 4);
        }
        for (int i = 1; i < count; ++i)
        {
            uint surf = surfs + (uint)(i * L.XModelCollSurf_s.Size);
            for (int k = 0; k < 3; ++k)
            {
                float lo = z.F32(surf + (uint)L.XModelCollSurf_s.mins + (uint)k * 4);
                if (!(lo > mins[k])) mins[k] = lo;
                float hi = z.F32(surf + (uint)L.XModelCollSurf_s.maxs + (uint)k * 4);
                if (!(maxs[k] > hi)) maxs[k] = hi;
            }
        }
        return true;
    }

    /// <summary>The bounds radius (t6mp 005b5e40) of a box held in locals.</summary>
    static double BoundsRadiusOf(ReadOnlySpan<float> mins, ReadOnlySpan<float> maxs)
    {
        Span<double> m = stackalloc double[3];
        for (int i = 0; i < 3; ++i)
            m[i] = Math.Max(Math.Abs(mins[i]), Math.Abs(maxs[i]));
        double sum = (m[1] * m[1] + m[0] * m[0]) + m[2] * m[2];
        return Math.Sqrt(sum);
    }
}
