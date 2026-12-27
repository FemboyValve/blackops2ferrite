using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Hks;

namespace T6.Game;

// s_cameraShakeSet[localClientNum] (t6mp 01068870, 0x94 bytes): four CameraShake records of 0x24 bytes (time +0,
// scale +4, length +8, radius +0xc, src +0x10, size +0x1c, rumbleScale +0x20) and the phase (+0x90). CG_Respawn clears
// the four records (T6ClientRespawnState.CameraShake, the bytes this set works on) and leaves the phase.
//   CG_StartShakeCamera   t6mp 0060dc60 (recovered 0041e4e0)
//   CG_UpdateCameraShake  t6mp 00797d90 (recovered 0041e3c0)
//   CG_ShakeCamera        t6mp 00694ae8.. (recovered 0041e630), called by CG_CalcViewValues after
//                         CG_OffsetFirstPersonView and by CG_UpdateKillCamEntity.
// Arithmetic is the client's: SSE single precision, except the distance (0x005e2ff0, x87) whose quotient by the radius
// and subtraction from 1 stay on the x87 stack before the single store, and the idle phase (0x006bbe60, x87).
internal sealed class T6CameraShakeSet(byte[] shakes)
{
    const int Count = 4, Size = 0x24, Time = 0, Scale = 4, Length = 8, Radius = 0xc, Src = 0x10, ShakeSize = 0x1c, RumbleScale = 0x20;
    readonly byte[] shakes = shakes.Length == Count * Size ? shakes
        : throw new ArgumentException("The camera shake set is four 0x24-byte records.", nameof(shakes));

    /// <summary>s_cameraShakeSet.phase (+0x90).</summary>
    internal float Phase;

    static float F(ReadOnlySpan<byte> record, int offset) => BinaryPrimitives.ReadSingleLittleEndian(record[offset..]);
    static void F(Span<byte> record, int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(record[offset..], value);

    // ===== CG_UpdateCameraShake (t6mp 00797d90) =====
    // False (retail 0) when the shake has not started, is over, or has no strength left; else size and rumbleScale are
    // written. Demo_IsTimeStopped (004d6eb0) is false on this client: there is no demo playback.
    static bool Update(int time, Vector3 vieworg, Span<byte> shake)
    {
        int elapsed = unchecked(time - BinaryPrimitives.ReadInt32LittleEndian(shake));
        if (elapsed < 0) return false;
        float length = F(shake, Length), elapsedF = elapsed;
        if (elapsedF >= length) return false;
        float radius = F(shake, Radius), falloff = 1.0f;
        if (0.0f < radius)
        {
            // 005e2ff0: the three differences, their squares and the root on the x87 stack; then / radius and 1 - x.
            double dx = (double)vieworg.X - F(shake, Src), dy = (double)vieworg.Y - F(shake, Src + 4),
                dz = (double)vieworg.Z - F(shake, Src + 8);
            falloff = (float)(1.0 - Math.Sqrt(dy * dy + dx * dx + dz * dz) / radius);
        }
        float strength = (1.0f - elapsedF / length) * F(shake, Scale);
        if (0.0f >= strength) return false;
        F(shake, ShakeSize, falloff < 0.0f ? falloff / strength : strength * falloff);
        F(shake, RumbleScale, strength);
        return true;
    }

    // ===== CG_StartShakeCamera (t6mp 0060dc60) =====
    // The new shake takes the first record that is not running; with all four running, the one of smallest size if that
    // is smaller than the new shake's, else the new shake is dropped.
    internal void StartShakeCamera(int time, Vector3 vieworg, float scale, int duration, Vector3 src, float radius)
    {
        Span<byte> shake = stackalloc byte[Size];
        BinaryPrimitives.WriteInt32LittleEndian(shake, time);
        F(shake, Scale, scale); F(shake, Length, duration); F(shake, Radius, radius);
        F(shake, Src, src.X); F(shake, Src + 4, src.Y); F(shake, Src + 8, src.Z);
        Update(time, vieworg, shake);
        int slot = 0;
        for (; slot < Count; ++slot)
        {
            var record = shakes.AsSpan(slot * Size, Size);
            int start = BinaryPrimitives.ReadInt32LittleEndian(record);
            if (start > time || (float)time >= (float)start + F(record, Length)) break;
        }
        if (slot == Count)
        {
            float smallest = F(shake, ShakeSize);
            if (smallest > F(shakes, ShakeSize)) { smallest = F(shakes, ShakeSize); slot = 0; }
            if (smallest > F(shakes, Size + ShakeSize)) { smallest = F(shakes, Size + ShakeSize); slot = 1; }
            if (smallest > F(shakes, 2 * Size + ShakeSize)) { smallest = F(shakes, 2 * Size + ShakeSize); slot = 2; }
            if (smallest > F(shakes, 3 * Size + ShakeSize)) slot = 3;
            else if (slot == Count) return;
        }
        shake.CopyTo(shakes.AsSpan(slot * Size, Size));
    }

    // ===== CG_ShakeCamera (t6mp 00694ae8) =====
    // The strongest running shake (or cg.rumbleScale, cg + 0x69834, when larger) swings refdefViewAngles on three sines
    // of cg.time; with none running the phase takes a new random value (0x006bbe60: (rand() / 32768 * 2 - 1) * pi).
    internal Vector3 ShakeCamera(Vector3 refdefViewAngles, int time, Vector3 vieworg, float rumbleScale)
    {
        float size = 0.0f, scale = 0.0f, seconds = (float)time * 0.0016666667f;
        for (int slot = 0; slot < Count; ++slot)
        {
            var record = shakes.AsSpan(slot * Size, Size);
            if (Update(time, vieworg, record) && F(record, ShakeSize) > size)
            {
                size = F(record, ShakeSize);
                scale = F(record, RumbleScale);
            }
        }
        if (rumbleScale > size) { size = rumbleScale; scale = rumbleScale; }
        if (0.0f >= size)
        {
            Phase = (float)(((double)HksCrt.rand() * 3.0517578125e-05 * 2.0 - 1.0) * 3.1415927410125732);
            return refdefViewAngles;
        }
        if (size > 1.0f) size = 1.0f;
        // 00a742b4 is the CRT's single-precision sine.
        return new(
            MathF.Sin(seconds * 25.132742f + Phase) * scale * 18.0f * size + refdefViewAngles.X,
            MathF.Sin(seconds * 47.12389f + Phase) * scale * 16.0f * size + refdefViewAngles.Y,
            MathF.Sin(seconds * 37.699112f + Phase) * scale * 10.0f * size + refdefViewAngles.Z);
    }
}

