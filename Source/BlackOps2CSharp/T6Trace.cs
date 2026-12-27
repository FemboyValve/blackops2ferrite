using System.Numerics;

namespace T6.Game;

/// <summary>TraceHitType (ghidra_types.h:13243).</summary>
internal static class T6TraceHitType
{
    public const int None = 0;
    public const int Entity = 1;
    public const int DynentModel = 2;
    public const int DynentBrush = 3;
    public const int Glass = 4;
}

/// <summary>
/// The trace_t fields the mantle/ladder/swim routines read (ghidra_types.h:31782):
/// normal +0x0, fraction +0x10, sflags +0x14, hitType +0x1c, hitId +0x20,
/// allsolid +0x2a, startsolid +0x2b, walkable +0x2c.
/// </summary>
internal readonly record struct T6Trace(float Fraction, Vector3 Normal, uint Sflags,
    int HitType, int HitId, bool AllSolid, bool StartSolid, bool Walkable,
    uint? Cflags = null, ushort ModelIndex = 0, ushort PartName = 0, ushort PartGroup = 0, byte BoneIndex = 0) // trace_t locational hit metadata
{
    public static readonly T6Trace Clear = new(1f, Vector3.Zero, 0, T6TraceHitType.None, 0,
        false, false, false);
}

