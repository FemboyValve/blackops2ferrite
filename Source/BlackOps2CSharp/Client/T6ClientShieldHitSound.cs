using System.Numerics;

namespace T6.Game;

// The sound half of CG_BulletHitClientShieldEvent (recovered 004c4900, cg_weapons.cpp 852-943): the event parm decoded
// over the view model shield grid (BG_ShieldHitDecode 008453d0), placed in front of the view, and the weapon's impact
// sound for the event's surface played there on the world sound entity.
internal static class T6ClientShieldHitSound
{
    // con_outputBarSize (00ad1924, 10.0f): the forward offset of the decoded point along viewaxis[0].
    const float ForwardOffset = 10f;

    // ===== 008453d0: BG_ShieldHitDecode(encoded, result, resultHitFront) =====
    // x: 1 from the front (bit 0), DCONSTr_polygonOffsetScale (-1) from behind. y / z: the centre of horizontal cell
    // (bits 4..7, MY_XDELTA 1/16 of the width) and vertical cell (bits 1..3, PT_AC_EPS 1/8 of the height) of the
    // bg_shieldHitEncodeWidthVM / HeightVM ranges (vec2_origin without the dvar).
    internal static Vector3 Decode(uint encoded, float widthMin, float widthMax, float heightMin, float heightMax, out bool front)
    {
        front = (encoded & 1) != 0;
        float width = (widthMax - widthMin) * 0.0625f;
        float height = (heightMax - heightMin) * 0.125f;
        return new(front ? 1f : -1f,
            width * 0.5f + widthMin + (float)(encoded >> 4 & 0xf) * width,
            height * 0.5f + heightMin + (float)(encoded >> 1 & 7) * height);
    }

    // 004c4936..004c49c7: vieworg + axis[0] * 10 + axis[1] * y + axis[0] * x + axis[2] * z, summed in the retail order.
    internal static Vector3 ViewPosition(Vector3 local, ReadOnlySpan<float> vieworg, ReadOnlySpan<float> axis) => new(
        axis[0] * ForwardOffset + vieworg[0] + axis[3] * local.Y + axis[0] * local.X + axis[6] * local.Z,
        axis[1] * ForwardOffset + vieworg[1] + axis[4] * local.Y + axis[1] * local.X + axis[7] * local.Z,
        axis[2] * ForwardOffset + vieworg[2] + axis[5] * local.Y + axis[2] * local.X + axis[8] * local.Z);

    /// <summary>The vec2 value of a dvar (vec2_origin without the dvar), as BG_ShieldHitDecode reads it.</summary>
    internal static (float X, float Y) Vec2(T6.Content.LuiCod.ILuiCodDvars dvars, ReadOnlySpan<byte> name)
    {
        uint dvar = dvars.FindVar(name);
        if (dvar == 0) return (0f, 0f);
        Span<byte> current = stackalloc byte[16];
        dvars.Current(dvar, current);
        return (BitConverter.ToSingle(current), BitConverter.ToSingle(current[4..]));
    }
}
