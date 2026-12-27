using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// SRV-PHYS: the PhysPreset a physics body is created with when its model has none (t6mp addresses, t6zm twins in brackets;
// every pair is instruction-identical once 6+ hex digit addresses are masked, the density jump table and constants equal;
// build/t6-PHYS-MATH-20261011/twin_full.log).
//
//   Phys_CalcPreset         006e6990 [00415e90]  fill the zero fields of a preset from the body's dimensions / surface type
//   (density by type)       005fa950 [00587530]  unnamed in the name map (inlined in the recovered source)
//   (can float by type)     00540340 [004ba7e0]  unnamed in the name map (inlined in the recovered source)
//   CM_ModelBounds          00677210 [005d6d60]  a clip model's mins / maxs (x87 copies)
//   CM_ModelSurfaceFlags    0056c540 [00665d00]  the first brush's axial_sflags[0] of a clip model's leaf, else 0
//   CM_ClipHandleToModel    00443690 [0055b1a0]  the cmodel arm; the thread's box model (00635ef0) is not kept: a trap
//
// Replayed bit for bit by the suite phys-math-oracle (GPhysMathOracle.g.cs).
// ============================================================================

/// <summary>The zone PhysPreset (0x54 bytes, Layout L.PhysPreset) as G_CreatePhysicsObject hands it to Phys_ObjCreateAxis:
/// either the model's own (XModel +0xd8, read from the zone) or the stack copy Phys_CalcPreset filled.</summary>
internal struct PhysPreset
{
    public const int Dwords = L.PhysPreset.Size / 4;

    public uint Name;                       // +0x00
    public int Flags;                       // +0x04
    public float Mass;                      // +0x08
    public float Bounce;                    // +0x0c
    public float Friction;                  // +0x10
    public float BulletForceScale;          // +0x14
    public float ExplosiveForceScale;       // +0x18
    public uint SndAliasPrefix;             // +0x1c
    public float PiecesSpreadFraction;      // +0x20
    public float PiecesUpwardVelocity;      // +0x24
    public int CanFloat;                    // +0x28
    public float GravityScale;              // +0x2c
    public Vector3 CenterOfMassOffset;      // +0x30
    public Vector3 BuoyancyBoxMin;          // +0x3c
    public Vector3 BuoyancyBoxMax;          // +0x48

    /// <summary>The 21 dwords in layout order (bit copies).</summary>
    public readonly uint[] ToDwords()
    {
        static uint B(float v) => BitConverter.SingleToUInt32Bits(v);
        return [Name, (uint)Flags, B(Mass), B(Bounce), B(Friction), B(BulletForceScale), B(ExplosiveForceScale), SndAliasPrefix,
            B(PiecesSpreadFraction), B(PiecesUpwardVelocity), (uint)CanFloat, B(GravityScale),
            B(CenterOfMassOffset.X), B(CenterOfMassOffset.Y), B(CenterOfMassOffset.Z),
            B(BuoyancyBoxMin.X), B(BuoyancyBoxMin.Y), B(BuoyancyBoxMin.Z), B(BuoyancyBoxMax.X), B(BuoyancyBoxMax.Y), B(BuoyancyBoxMax.Z)];
    }

    public static PhysPreset FromDwords(ReadOnlySpan<uint> d)
    {
        static float F(uint b) => BitConverter.UInt32BitsToSingle(b);
        return new()
        {
            Name = d[0], Flags = (int)d[1], Mass = F(d[2]), Bounce = F(d[3]), Friction = F(d[4]), BulletForceScale = F(d[5]),
            ExplosiveForceScale = F(d[6]), SndAliasPrefix = d[7], PiecesSpreadFraction = F(d[8]), PiecesUpwardVelocity = F(d[9]),
            CanFloat = (int)d[10], GravityScale = F(d[11]), CenterOfMassOffset = new(F(d[12]), F(d[13]), F(d[14])),
            BuoyancyBoxMin = new(F(d[15]), F(d[16]), F(d[17])), BuoyancyBoxMax = new(F(d[18]), F(d[19]), F(d[20])),
        };
    }

    /// <summary>A zone PhysPreset (XModel +0xd8) read as is.</summary>
    public static PhysPreset Read(XMemory m, uint address)
    {
        Span<uint> d = stackalloc uint[Dwords];
        for (int i = 0; i < Dwords; ++i)
            d[i] = m.U32(address + (uint)(i * 4));
        return FromDwords(d);
    }
}

internal static class T6PhysPreset
{
    const float DefaultBounce = 0.25f;          // c65f9c
    const float FloatGravityScale = 0.3f;       // c43474 (surface type 8)
    const float MaxMass = 1000.0f;              // c163dc
    const float MassScale = 0.001f;             // c5693c
    const int SurfaceTypeGravity = 8;

    // ===== t6mp 005fa950: the density of a surface type [t6zm 00587530] =====
    // Jump table 005fa9e8 over type - 0x10 (unsigned, 0..0xb); the float is returned through st0 (fld of the stored float:
    // exact).
    internal static float Phys_SurfaceDensity(int surfaceType) => (uint)(surfaceType - 0x10) switch
    {
        0x0 => 0.3f,                            // 005fa99c c43474
        0x5 => 0.5f,                            // 005fa9af bd2234
        0x8 => 0.25f,                           // 005fa989 c65f9c
        0x9 => 0.6f,                            // 005fa9c2 c16f38
        0xa => 0.2f,                            // 005fa976 c5d35c
        0xb => 0.15f,                           // 005fa963 c658c8
        _ => 1.0f,                              // 005fa9d5 c6bca8
    };

    // ===== t6mp 00540340: whether a surface type floats [t6zm 004ba7e0] =====
    // 0x15, or 0x18..0x1b (signed compares).
    internal static bool Phys_SurfaceCanFloat(int surfaceType) =>
        surfaceType == 0x15 || (surfaceType > 0x17 && surfaceType <= 0x1b);

    // ===== t6mp 006e6990: Phys_CalcPreset(preset, dims, surfaceType) [t6zm 00415e90] =====
    // bounce 0 -> 0.25 and friction 0 -> 1 (ucomiss: only an ordered equal, -0 included); bullet / explosive force scales 1;
    // canFloat from the surface type; gravityScale 0.3 for type 8, else 1. A zero mass becomes density * ((dy + dx) + dz)
    // clamped into [1, 1000] in two selects (v - 1000 >= 0 -> 1000 else v; then 1 - v >= 0 -> 1; comiss: NaN keeps v);
    // then every mass is scaled by 0.001. The centre-of-mass offset and buoyancy box are zeroed and flags |= 2.
    internal static void Phys_CalcPreset(ref PhysPreset preset, ReadOnlySpan<float> dims, int surfaceType)
    {
        float density = Phys_SurfaceDensity(surfaceType);                                       // 006e6997 005fa950
        float size = (dims[1] + dims[0]) + dims[2];                                             // 006e69a4..006e69ad
        bool canFloat = Phys_SurfaceCanFloat(surfaceType);                                      // 006e69b9 00540340
        if (preset.Bounce == 0.0f)                                                              // 006e69cd..006e69d6
            preset.Bounce = DefaultBounce;
        if (preset.Friction == 0.0f)                                                            // 006e69f2..006e69f9
            preset.Friction = 1.0f;
        preset.BulletForceScale = 1.0f;                                                         // 006e6a06
        preset.ExplosiveForceScale = 1.0f;                                                      // 006e6a0b
        preset.CanFloat = canFloat ? 1 : 0;                                                     // 006e6a10
        preset.GravityScale = surfaceType == SurfaceTypeGravity ? FloatGravityScale : 1.0f;     // 006e6a03..006e6a25
        if (preset.Mass == 0.0f)                                                                // 006e6a2f..006e6a36
        {
            float mass = size * density;                                                        // 006e6a3e
            float capped = mass - MaxMass >= 0.0f ? MaxMass : mass;                             // 006e6a4e..006e6a5c
            preset.Mass = 1.0f - mass >= 0.0f ? 1.0f : capped;                                  // 006e6a62..006e6a73
        }
        preset.Mass *= MassScale;                                                               // 006e6a7d
        preset.BuoyancyBoxMin = Vector3.Zero;                                                   // 006e6a8a..006e6a94
        preset.BuoyancyBoxMax = Vector3.Zero;                                                   // 006e6a99..006e6aa3
        preset.CenterOfMassOffset = Vector3.Zero;                                               // 006e6aa8..006e6ab2
        preset.Flags |= 2;                                                                      // 006e6ab7
    }

    // ===== t6mp 00443690: CM_ClipHandleToModel(handle), the cmodel arm [t6zm 0055b1a0] =====
    // A handle at or past cm.numSubModels (unsigned) is the thread's box model (TLS +0x2c slot -> +0x58 -> [3] +0x10, 00635ef0),
    // which the port does not keep: a loud trap at the caller's address.
    internal static uint CM_ClipHandleToModel(XMemory m, uint clipMap, uint handle, uint caller)
    {
        if (handle >= m.U32(clipMap + (uint)L.clipMap_t.numSubModels))                          // 00443694 jae
            throw new T6GameTrap(caller, $"CM_ClipHandleToModel: clip handle {handle} is past the submodels (the thread's box model 00635ef0 is not ported)");
        return m.U32(clipMap + (uint)L.clipMap_t.cmodels) + handle * (uint)L.cmodel_t.Size;     // 0044369c imul 0x4c
    }

    // ===== t6mp 00677210: CM_ModelBounds(handle, mins, maxs) [t6zm 005d6d60] =====
    // The clip model's mins / maxs through fld / fstp (an x87 copy: a signalling NaN comes out quiet).
    internal static void CM_ModelBounds(XMemory m, uint clipMap, uint handle, Span<float> mins, Span<float> maxs, uint caller)
    {
        uint cmodel = CM_ClipHandleToModel(m, clipMap, handle, caller);                         // 00677215 00443690
        for (int i = 0; i < 3; ++i)
        {
            mins[i] = X87CopyFloat(m.F32(cmodel + (uint)L.cmodel_t.mins + (uint)(i * 4)));      // 0067721a..0067722e
            maxs[i] = X87CopyFloat(m.F32(cmodel + (uint)L.cmodel_t.maxs + (uint)(i * 4)));      // 00677235..00677243
        }
    }

    // ===== t6mp 0056c540: CM_ModelSurfaceFlags(handle) [t6zm 00665d00] =====
    // 0 for a handle at or past cm.numSubModels (unsigned, checked before CM_ClipHandleToModel, so never the box model) or a
    // leaf brush node whose leafBrushCount (signed word) is not positive; else cm.info.brushes[node.data.leaf.brushes[0]]
    // .axial_sflags[0][0].
    internal static int CM_ModelSurfaceFlags(XMemory m, uint clipMap, uint handle)
    {
        if (handle >= m.U32(clipMap + (uint)L.clipMap_t.numSubModels))                          // 0056c547 jae
            return 0;
        uint cmodel = CM_ClipHandleToModel(m, clipMap, handle, 0x0056c550);                     // 0056c550 00443690
        uint info = clipMap + (uint)L.clipMap_t.info;
        uint node = m.U32(info + (uint)L.ClipInfo.leafbrushNodes)                               // 0056c555..0056c561 02531d24
            + m.U32(cmodel + (uint)L.cmodel_t.leaf + (uint)L.cLeaf_s.leafBrushNode) * (uint)L.cLeafBrushNode_s.Size;
        if (m.I16(node + (uint)L.cLeafBrushNode_s.leafBrushCount) <= 0)                         // 0056c567 jle (signed word)
            return 0;
        uint brushes = m.U32(node + (uint)L.cLeafBrushNode_s.data + (uint)L.cLeafBrushNodeLeaf_t.brushes);   // 0056c56d
        uint brush = m.U32(info + (uint)L.ClipInfo.brushes) + m.U16(brushes) * (uint)L.cbrush_t.Size;     // 0056c570..0056c57c 02531d44
        return m.I32(brush + (uint)L.cbrush_t.axial_sflags);                                    // 0056c57f
    }

    /// <summary>fld m32 / fstp m32: the value unchanged, but a signalling NaN is quieted (the invalid-operation exception is
    /// masked under the CRT control word).</summary>
    internal static float X87CopyFloat(float value)
    {
        uint bits = BitConverter.SingleToUInt32Bits(value);
        if ((bits & 0x7f800000u) == 0x7f800000u && (bits & 0x7fffffu) != 0)
            bits |= 0x400000u;
        return BitConverter.UInt32BitsToSingle(bits);
    }
}
