namespace T6.Game;

// ============================================================================
// sv_world: SV_LinkEntity (t6mp 004090a0, server 0069e460) -- an entity's collision encoding (s.solid) and world
// bounds (r.absmin / r.absmax), r.linked -- and the sentient slots a player (and later an AI) is bound to
// (G_InitSentients 006162f0, Sentient_Alloc 0057ae20). The world SECTOR tree the retail links the bounds into
// (CM_LinkEntity 00459e30 / CM_UnlinkEntity 006a5000, the structure SV_AreaEntities walks) is not built: nothing here
// reads an entity through it yet (the spawn system scans the entities by their bounds; entity traces are G5).
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ---- SnapAngles / radius helpers (the t6mp bodies; the x87 operations are evaluated in double, as the process runs
    // with the CRT's 53-bit precision control) ----

    /// <summary>The double the x87 fadd of SnapAngles adds before rounding (t6mp 00c085f8: 2^-30).</summary>
    const double SnapAnglesBias = 9.313225746154785e-10;
    /// <summary>SnapAngles snaps an angle to the integer when the squared difference is below this (t6mp 00c30a78: 1e-6f).</summary>
    const float SnapAnglesEpsilon = 1.0000001111620804e-06f;

    // ===== t6mp 00896ae0: SnapAngles(angles) (server 0069e400) =====
    void SnapAngles(uint address)
    {
        for (int i = 0; i < 3; ++i)
        {
            float v = mem.F32(address + (uint)i * 4);
            float rounded = (int)Math.Round((double)v + SnapAnglesBias, MidpointRounding.ToEven);
            float diff = rounded - v;
            if (diff * diff < SnapAnglesEpsilon)
                mem.F32(address + (uint)i * 4) = rounded;
        }
    }

    // ===== t6mp 005b5e40: the bounds radius (RadiusFromBoundsSq 006f7550 then fsqrt, left in the x87 register) =====
    // The largest absolute coordinate of mins / maxs on each axis; (y^2 + x^2) + z^2; its square root as a double.
    double BoundsRadius(uint mins, uint maxs)
    {
        double[] m = new double[3];
        for (int i = 0; i < 3; ++i)
            m[i] = Math.Max(Math.Abs(mem.F32(mins + (uint)i * 4)), Math.Abs(mem.F32(maxs + (uint)i * 4)));
        double sum = (m[1] * m[1] + m[0] * m[0]) + m[2] * m[2];
        return Math.Sqrt(sum);
    }

    /// <summary>The solid-encoding clamp of SV_LinkEntity: below 2 -> 1, 0xff and above -> 0xff.</summary>
    static int SolidClamp(int v) => v >= 0xff ? 0xff : v > 1 ? v : 1;

    /// <summary>The contents bits SV_LinkEntity encodes into s.solid with the box form (t6mp 004090e5: 0x2008001).</summary>
    const uint SolidBoxContents = 0x2008001;
    /// <summary>Contents bit that selects the player-body encoding of s.solid (t6mp 00409185).</summary>
    const uint SolidBodyContents = 0x800000;

    // ===== t6mp 004090a0: SV_LinkEntity(ent) (server 0069e460) =====
    // s.solid: 0xffffff for a brush model; else from the contents: SOLID | ... (0x2008001) encodes the box as
    // (maxs.z + 32 clamped) << 16 | (1 - mins.z clamped) << 8 | maxs.x clamped, 0x800000 the player-body form, else 0
    // (0xffffff becomes 1). currentAngles are snapped. The world bounds: a brush model's rotated box
    // (phys_calc_world_aabb 005e2320), the box form for an entity with a sentient (and no actor species 1 / vehicle),
    // else the bounds radius around the origin; then one unit of slack each way, r.linked = 1. An entity with contents
    // is linked into the world sectors, one without is unlinked (CM_LinkEntity / CM_UnlinkEntity: the sector tree is not
    // built).
    void SV_LinkEntity(uint ent)
    {
        int number = mem.I32(ent + GE.s_number);
        if (number is < 0 or > 0x3ff)
            throw Com_Error(1, $"SV_SvEntityForGentity: bad gEnt {number}");
        uint r = ent + (uint)GL.gentity_t.r;
        uint mins = ent + GE.r_mins, maxs = ent + GE.r_maxs, origin = ent + GE.r_currentOrigin;
        uint absmin = r + (uint)GL.entityShared_t.absmin, absmax = r + (uint)GL.entityShared_t.absmax;
        bool bmodel = mem.U8(ent + GL.gentity_t.r + GL.entityShared_t.bmodel) != 0;
        uint contents = mem.U32(ent + GE.r_contents);
        uint solidAddr = ent + GE.s_solid;
        if (bmodel)
            mem.U32(solidAddr) = 0xffffff;
        else if ((contents & SolidBoxContents) != 0)
        {
            int x = SolidClamp((int)mem.F32(maxs));
            int y = SolidClamp((int)(1.0f - mem.F32(mins + 8)));
            int z = SolidClamp((int)(mem.F32(maxs + 8) + 32.0f));
            uint solid = (uint)(((z << 8 | y) << 8) | x);
            mem.U32(solidAddr) = solid == 0xffffff ? 1u : solid;
        }
        else if ((contents & SolidBodyContents) != 0)
        {
            int x = SolidClamp((int)mem.F32(maxs));
            int z = SolidClamp((int)((mem.F32(maxs + 8) + mem.F32(mins + 8)) * 0.5f + 128.0f));
            uint solid = (uint)(((z | 0x100) << 8) | x);
            mem.U32(solidAddr) = solid == 0xffffff ? 1u : solid;
        }
        else
            mem.U32(solidAddr) = 0;
        SnapAngles(ent + GE.r_currentAngles);
        float[] o = ReadVec(origin);
        if (bmodel)
        {
            // 0040922b..004093a3: the box's half extents (maxs - mins) * 0.5 and centre (mins + maxs) * 0.5, the axis of
            // the snapped angles (AnglesToAxis 004d01f0) with the origin as the transform, and phys_calc_world_aabb
            // (005e2320): the centre rotated into the world, the half extents projected on each world axis.
            Span<float> half = stackalloc float[3], centre = stackalloc float[3], axis = stackalloc float[9];
            for (int i = 0; i < 3; ++i)
            {
                float lo = mem.F32(mins + (uint)i * 4), hi = mem.F32(maxs + (uint)i * 4);
                half[i] = (hi - lo) * 0.5f;
                centre[i] = (lo + hi) * 0.5f;
            }
            T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis(ReadVec(ent + GE.r_currentAngles), axis);                 // 004092c2 004d01f0
            for (int i = 0; i < 3; ++i)
            {
                // 005e2338..005e2414: |axis| through the transposed copy (00653940); x and y sum the y term first, z the x term.
                float ax = MathF.Abs(axis[i]), ay = MathF.Abs(axis[3 + i]), az = MathF.Abs(axis[6 + i]);
                float extent = i == 2 ? (half[0] * ax + half[1] * ay) + half[2] * az : (half[1] * ay + half[0] * ax) + half[2] * az;
                // 005e2481..005e24ec: axis[0] * c.x + c.y * axis[1] + axis[2] * c.z, added to the origin.
                float world = o[i] + ((axis[i] * centre[0] + centre[1] * axis[3 + i]) + axis[6 + i] * centre[2]);
                mem.F32(absmin + (uint)i * 4) = world - extent;                                // 005e24f0..005e2512
                mem.F32(absmax + (uint)i * 4) = world + extent;                                // 005e251a..005e252b
            }
        }
        else if (mem.U32(ent + GL.gentity_t.sentient) != 0 && mem.U32(ent + GL.gentity_t.vehicle) == 0
                 && !ActorIsBigDog(ent))
        {
            for (int i = 0; i < 3; ++i)
            {
                mem.F32(absmin + (uint)i * 4) = mem.F32(mins + (uint)i * 4) + o[i];
                mem.F32(absmax + (uint)i * 4) = mem.F32(maxs + (uint)i * 4) + o[i];
            }
        }
        else
        {
            double radius = BoundsRadius(mins, maxs);
            for (int i = 0; i < 3; ++i)
            {
                mem.F32(absmin + (uint)i * 4) = (float)(o[i] - radius);
                mem.F32(absmax + (uint)i * 4) = (float)(o[i] + radius);
            }
        }
        for (int i = 0; i < 3; ++i)
        {
            mem.F32(absmin + (uint)i * 4) -= 1.0f;
            mem.F32(absmax + (uint)i * 4) += 1.0f;
        }
        mem.U8(ent + GE.r_linked) = 1;
        if (mem.U32(ent + GE.r_contents) == 0)
        {
            CM_UnlinkEntity(number);                                                            // 004095bc 006a5000
            return;
        }
        uint clipHandle = SV_ClipHandleForEntity(ent);                                          // 004095cc 0060c480
        // 004095d4 00459e30: the entity's server DObj; with svFlags & 6 the entity links with the box of its DObj instead of the
        // padded absolute box (svFlags & 2: the locational box (-36 -36 -10)..(36 36 72) around the origin, else -radius..radius).
        T6ServerDObj? dobj = Com_GetServerDObj(number);
        byte svFlags = mem.U8(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.svFlags));
        if (dobj != null && (svFlags & 6) != 0)
        {
            Span<float> boxMins = stackalloc float[3], boxMaxs = stackalloc float[3];
            if ((svFlags & 2) != 0)
            {
                boxMins[0] = o[0] + -36.0f;                                                     // 00409607 d5fb8c
                boxMaxs[0] = o[0] + 36.0f;                                                      // d5fb98
                boxMins[1] = o[1] + -36.0f;                                                     // d5fb90
                boxMaxs[1] = o[1] + 36.0f;                                                      // d5fb9c
                boxMins[2] = o[2] + -10.0f;                                                     // d5fb94
                boxMaxs[2] = o[2] + 72.0f;                                                      // d5fba0
            }
            else
            {
                DObjLinkBox(dobj, boxMins, boxMaxs);                                            // 00409681 00679760
                for (int i = 0; i < 3; ++i)
                {
                    boxMins[i] += o[i];
                    boxMaxs[i] += o[i];
                }
            }
            CM_LinkEntity(number, boxMins, boxMaxs, ClipHandleContents(clipHandle, ent));       // 00409715 0056b9b0
            return;
        }
        CM_LinkEntity(number, [mem.F32(absmin), mem.F32(absmin + 4), mem.F32(absmin + 8)],
            [mem.F32(absmax), mem.F32(absmax + 4), mem.F32(absmax + 8)], ClipHandleContents(clipHandle, ent));   // 0040972e 0056b9b0
    }

    /// <summary>t6mp 006e79e0: the entity has an actor of species 1 (AI_SPECIES_BIGDOG).</summary>
    bool ActorIsBigDog(uint ent)
    {
        uint actor = mem.U32(ent + GL.gentity_t.actor);
        return actor != 0 && mem.I32(actor + 0xc) == 1;
    }

    // ===== sentients (level.sentients -> g_sentients[72], t6mp 0235e758, 0x8c each) =====
    const int SentientCount = 0x48, SentientSize = 0x8c;

    // ===== t6mp 006162f0: G_InitSentients() =====
    // Every sentient slot becomes free (inuse byte +0x80 = 0). (The tail 005927b0 and the five handle-list globals at
    // 02e3d834.. are the AI's: PortOmitted.)
    void G_InitSentients()
    {
        aiEventListeners.Clear();
        for (int i = 0; i < SentientCount; ++i)
            mem.U8(T6GameMemory.SentientsAddress + (uint)(i * SentientSize) + 0x80) = 0;
        Sentient_InitThreatBias(); // ZM00611af9 tail-jump005d71a0, actual InitGame0063e4e2
        PortOmitted(0x005927b0, "G_InitSentients tail (sentient handle lists)", "the AI's sentient handle lists are not ported");
    }

    // ===== t6mp 0057ae20: Sentient_Alloc(ent) =====
    // The first free slot is cleared and bound to the entity: +0 ent, +0x80 inuse, +4 team 9 (spectator / none), +0x24 =
    // 8192.0, +0x5c = 1.0, +0x18 the entity's current origin. ent.sentient points at it. 0 when all 72 are in use.
    uint Sentient_Alloc(uint ent)
    {
        uint slots = LevelU32(GL.level_locals_t.sentients);
        for (int i = 0; i < SentientCount; ++i)
        {
            uint s = slots + (uint)(i * SentientSize);
            if (mem.U8(s + 0x80) != 0)
                continue;
            mem.Clear(s, SentientSize);
            mem.U32(ent + GL.gentity_t.sentient) = s;
            mem.F32(s + 0x24) = 8192.0f;
            mem.U32(s) = ent;
            mem.U8(s + 0x80) = 1;
            mem.F32(s + 0x5c) = 1.0f;
            mem.I32(s + 4) = 9;
            for (int k = 0; k < 3; ++k)
                mem.F32(s + 0x18 + (uint)k * 4) = mem.F32(ent + GE.r_currentOrigin + (uint)k * 4);
            return s;
        }
        return 0;
    }

    /// <summary>The sentient's team (sentient + 4, eTeam), when the entity has one.</summary>
    void SetSentientTeam(uint ent, int team)
    {
        uint s = mem.U32(ent + GL.gentity_t.sentient);
        if (s != 0)
            mem.I32(s + 4) = team;
    }
}
