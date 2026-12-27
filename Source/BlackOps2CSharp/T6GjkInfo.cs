using System.Numerics;

namespace T6.Game;

/// <summary>
/// phys_mat44 as the GJK code uses it: three basis rows (x, y, z) and a translation row (w).
/// </summary>
internal struct T6PhysMat44
{
    public Vector3 X, Y, Z, W;

    public static T6PhysMat44 Identity => new() { X = Vector3.UnitX, Y = Vector3.UnitY, Z = Vector3.UnitZ };

    /// <summary>phys_multiply (0x004326b0): the rotation applied to v, scalar SSE order.</summary>
    public readonly Vector3 Multiply(Vector3 v) => new(
        X.X * v.X + Y.X * v.Y + Z.X * v.Z,
        X.Y * v.X + Y.Y * v.Y + Z.Y * v.Z,
        X.Z * v.X + Y.Z * v.Y + Z.Z * v.Z);

    /// <summary>phys_inv_multiply (0x00432760): the transposed rotation applied to v.</summary>
    public readonly Vector3 InvMultiply(Vector3 v) => new(
        X.Y * v.Y + X.X * v.X + X.Z * v.Z,
        Y.Y * v.Y + Y.X * v.X + Y.Z * v.Z,
        Z.Y * v.Y + Z.X * v.X + Z.Z * v.Z);

    public static T6PhysMat44 Translation(Vector3 w) =>
        new() { X = Vector3.UnitX, Y = Vector3.UnitY, Z = Vector3.UnitZ, W = w };

    /// <summary>
    /// phys_full_inv_multiply_mat (server 0x00750960, scalar SSE): result = a^-1 * b for rigid a, as
    /// retail orders each product and sum.
    /// </summary>
    public static T6PhysMat44 FullInvMultiply(in T6PhysMat44 a, in T6PhysMat44 b)
    {
        T6PhysMat44 r;
        r.X = new(b.X.X * a.X.X + a.X.Y * b.X.Y + b.X.Z * a.X.Z,
            b.X.Y * a.Y.Y + a.Y.X * b.X.X + b.X.Z * a.Y.Z,
            b.X.X * a.Z.X + a.Z.Y * b.X.Y + a.Z.Z * b.X.Z);
        r.Y = new(b.Y.X * a.X.X + a.X.Y * b.Y.Y + b.Y.Z * a.X.Z,
            b.Y.Y * a.Y.Y + a.Y.X * b.Y.X + b.Y.Z * a.Y.Z,
            b.Y.X * a.Z.X + a.Z.Y * b.Y.Y + a.Z.Z * b.Y.Z);
        r.Z = new(b.Z.X * a.X.X + a.X.Y * b.Z.Y + b.Z.Z * a.X.Z,
            b.Z.Y * a.Y.Y + a.Y.X * b.Z.X + b.Z.Z * a.Y.Z,
            b.Z.X * a.Z.X + a.Z.Y * b.Z.Y + a.Z.Z * b.Z.Z);
        float dx = b.W.X - a.W.X, dy = b.W.Y - a.W.Y, dz = b.W.Z - a.W.Z;
        r.W = new(a.X.X * dx + a.X.Y * dy + dz * a.X.Z,
            a.Y.X * dx + a.Y.Y * dy + a.Y.Z * dz,
            a.Z.X * dx + a.Z.Y * dy + a.Z.Z * dz);
        return r;
    }
}

/// <summary>phys_gjk_set_info: the barycentric weights of one support subset.</summary>
internal struct T6GjkSetInfo
{
    public float L0, L1, L2, L3;

    public float this[int index]
    {
        readonly get => index switch { 0 => L0, 1 => L1, 2 => L2, _ => L3 };
        set
        {
            switch (index)
            {
                case 0: L0 = value; break;
                case 1: L1 = value; break;
                case 2: L2 = value; break;
                default: L3 = value; break;
            }
        }
    }
}

/// <summary>
/// phys_gjk_info (0x3a0 bytes): the GJK/continuous-collision working state of phys_pcf:phys_gjk.o.
/// Retail keeps one on the stack of each gjk_trace / push-out and reuses it across geoms, so stale
/// set weights persist exactly as they do here.
/// </summary>
internal sealed class T6GjkInfo
{
    public T6PhysMat44 Cg2ToCg1;                 // +0x000
    public Vector3 Cg1RelativeTranslation;       // +0x040
    public float ContinuousCollisionLambda;      // +0x050
    public Vector3 P1, P2, N;                    // +0x060 cg1_cinfo_loc
    public Vector3 GjkOrigin;                    // +0x090
    public readonly Vector3[] WVerts = new Vector3[4];   // +0x0a0
    public readonly Vector3[] AVerts = new Vector3[4];   // +0x0e0
    public readonly Vector3[] BVerts = new Vector3[4];   // +0x120
    public readonly Vector3[] AInds = new Vector3[4];    // +0x160
    public readonly Vector3[] BInds = new Vector3[4];    // +0x1a0
    public Vector3 SupportDir;                   // +0x1e0
    public float GeomRadiiSum;                   // +0x1f0
    public int CcResetIter;                      // +0x1f4
    public int Flags;                            // +0x1f8
    public int WSet;                             // +0x1fc
    public int LastWSet;                         // +0x200
    public int GjkIter;                          // +0x204
    public float GjkSepThresh;                   // +0x208
    public float GjkPenThreshSq;                 // +0x20c
    public float UpperDistSq;                    // +0x210
    public float LowerDistSq;                    // +0x214
    public readonly T6GjkSetInfo[] SetList = new T6GjkSetInfo[16]; // +0x258

    /// <summary>Resets all fields to the same zeroed state as a fresh <see cref="T6GjkInfo"/> instance.</summary>
    public void Reset()
    {
        Cg2ToCg1 = default;
        Cg1RelativeTranslation = default;
        ContinuousCollisionLambda = 0f;
        P1 = default;
        P2 = default;
        N = default;
        GjkOrigin = default;
        Array.Clear(WVerts);
        Array.Clear(AVerts);
        Array.Clear(BVerts);
        Array.Clear(AInds);
        Array.Clear(BInds);
        SupportDir = default;
        GeomRadiiSum = 0f;
        CcResetIter = 0;
        Flags = 0;
        WSet = 0;
        LastWSet = 0;
        GjkIter = 0;
        GjkSepThresh = 0f;
        GjkPenThreshSq = 0f;
        UpperDistSq = 0f;
        LowerDistSq = 0f;
        Array.Clear(SetList);
    }
}

/// <summary>phys_gjk_cache_info: one warm-start record of the per-player GJK cache.</summary>
internal sealed class T6GjkCacheInfo
{
    public Vector3 SupportDir;                                   // +0x00
    public readonly Vector3[] SupportA = new Vector3[3];         // +0x10 cached_simplex_info
    public readonly Vector3[] SupportB = new Vector3[3];         // +0x40
    public int SupportCount;                                     // +0x70
    public uint Id1, Id2;                                        // +0x74 key (smaller id first)
    /// <summary>+0x7c: 1 used this Pmove, 2 swapped, 4 support dir valid, 8 simplex valid.</summary>
    public uint Flags;
}

/// <summary>phys_gjk_input (0x50 bytes).</summary>
internal sealed class T6GjkInput
{
    public Vector3 Cg1Translation;          // +0x00
    public Vector3 Cg2Translation;          // +0x10
    public float StartTime;                 // +0x20
    public float EndTime;                   // +0x24
    public T6GjkGeom Cg1 = null!;           // +0x28
    public T6GjkGeom Cg2 = null!;           // +0x2c
    public T6PhysMat44 Cg1ToWorld;          // *+0x30
    public T6PhysMat44 Cg2ToWorld;          // *+0x34
    public T6GjkCacheInfo? CacheInfo;       // +0x38
    public float Cg1Radius;                 // +0x3c
    public float Cg2Radius;                 // +0x40
    public float SepThresh;                 // +0x44
    public bool IntersectionTestOnly;       // +0x48
    public bool ContinuousCollision;        // +0x49
}

/// <summary>gjk_retval_e.</summary>
internal enum T6GjkResult
{
    Separated = 0,
    Valid = 1,
    Penetrating = 2,
    Invalid = 3,
}
