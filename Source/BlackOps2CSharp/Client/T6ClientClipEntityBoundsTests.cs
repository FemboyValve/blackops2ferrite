using System.Numerics;
using System.Text.Json;

namespace T6.Game;

// Z-10a: the arms behind CG_ClipMoveToEntity (t6zm 007e4410) and the aim target bounds against retail. The rows
// (Tests/ViewOracle/Data/clip_entity_bounds.json) are t6zm routines run alone in unicorn by
// Tests/ViewOracle/clip_entity_bounds_oracle.py:
//   * CM_TransformedBoxTrace 005035b0 of a point (AnglesToAxis 00429360, CM_TransformedBoxTraceRotated 005d2ca0), its
//     callee CM_Trace 00515250 recorded and answered with a chosen fraction / normal: the local segment it receives and
//     the normal handed back, against T6ClientScriptWorld.CM_TransformedPointTrace with the same stub;
//   * RadiusFromBounds 00498950 stored to float (AimTarget_IsTargetValid 007921dd);
//   * CG_GetEntityBModelBounds 0045f080 of a non-brush solid word with the world box (phys_calc_world_aabb 00690a10).
// Every value is compared bit for bit.
internal static class T6ClientClipEntityBoundsTests
{
    static float F(JsonElement e) => BitConverter.UInt32BitsToSingle(e.GetUInt32());
    static Vector3 V(JsonElement e) => new(F(e[0]), F(e[1]), F(e[2]));
    static uint B(float v) => BitConverter.SingleToUInt32Bits(v);
    static bool Same(Vector3 v, JsonElement e) => B(v.X) == e[0].GetUInt32() && B(v.Y) == e[1].GetUInt32() && B(v.Z) == e[2].GetUInt32();
    static bool Same(ReadOnlySpan<float> v, JsonElement e) => B(v[0]) == e[0].GetUInt32() && B(v[1]) == e[1].GetUInt32() && B(v[2]) == e[2].GetUInt32();

    static JsonDocument Oracle()
    {
        for (string? directory = Directory.GetCurrentDirectory(); directory != null; directory = Path.GetDirectoryName(directory))
            foreach (string relative in new[] { "Tests/ViewOracle/Data/clip_entity_bounds.json",
                "projects/BlackOps2CSharp/Tests/ViewOracle/Data/clip_entity_bounds.json" })
            {
                string candidate = Path.Combine(directory, relative);
                if (File.Exists(candidate)) return JsonDocument.Parse(File.ReadAllText(candidate));
            }
        throw new FileNotFoundException("Missing the clip_entity_bounds oracle (Tests/ViewOracle/clip_entity_bounds_oracle.py).");
    }

    [HudSuite("clip-entity-bounds-oracle")]
    static void ClipEntityBounds(T6HudRig rig)
    {
        using var oracle = Oracle();
        var root = oracle.RootElement;

        int rows = 0, rotatedRows = 0, nearerRotated = 0;
        foreach (var row in root.GetProperty("transforms").EnumerateArray())
        {
            Vector3 localStart = default, localEnd = default;
            var trace = T6Trace.Clear with { Fraction = F(row.GetProperty("priorFraction")), Normal = new(0, 0, 1) };
            float answer = F(row.GetProperty("traceFraction"));
            Vector3 answerNormal = V(row.GetProperty("traceNormal"));
            Vector3 angles = V(row.GetProperty("angles"));
            T6ClientScriptWorld.CM_TransformedPointTrace(V(row.GetProperty("start")), V(row.GetProperty("end")),
                V(row.GetProperty("origin")), angles, (s, e, state) =>
                {
                    localStart = s; localEnd = e;
                    state.Fraction = answer; state.Normal = answerNormal;
                }, ref trace);
            rig.Check(Same(localStart, row.GetProperty("localStart")) && Same(localEnd, row.GetProperty("localEnd")),
                $"005035b0 row {rows}: the local segment CM_Trace receives");
            rig.Check(row.GetProperty("localMins").EnumerateArray().All(v => v.GetUInt32() == 0) &&
                row.GetProperty("localMaxs").EnumerateArray().All(v => v.GetUInt32() == 0) &&
                row.GetProperty("model").GetUInt32() == 0x4000, $"005035b0 row {rows}: a zero box about the temp brush model");
            rig.Check(B(trace.Fraction) == row.GetProperty("fraction").GetUInt32() && Same(trace.Normal, row.GetProperty("normal")),
                $"005035b0 row {rows}: the fraction and the normal retail leaves");
            bool rotated = !(angles.X == 0 && angles.Y == 0 && angles.Z == 0);
            if (rotated) { rotatedRows++; if (answer < F(row.GetProperty("priorFraction"))) nearerRotated++; }
            rows++;
        }
        rig.Check(rows >= 100 && rotatedRows >= 80 && nearerRotated >= 40,
            $"the transform rows cover the rotated arm ({rows} rows, {rotatedRows} rotated, {nearerRotated} nearer)");

        int radii = 0;
        foreach (var row in root.GetProperty("radii").EnumerateArray())
        {
            float radius = (float)T6ClientAimAssist.RadiusFromBounds(V(row.GetProperty("mins")), V(row.GetProperty("maxs")));
            rig.CheckEqual(B(radius), row.GetProperty("radius").GetUInt32(), $"00498950 row {radii}: RadiusFromBounds stored to float");
            radii++;
        }

        int boxes = 0;
        Span<float> lo = stackalloc float[3], hi = stackalloc float[3];
        foreach (var row in root.GetProperty("boxes").EnumerateArray())
        {
            var (mins, maxs) = T6ClientScriptWorld.SolidBoxBounds(row.GetProperty("eType").GetInt32(), row.GetProperty("solid").GetUInt32());
            rig.Check(Same(mins, row.GetProperty("mins")) && Same(maxs, row.GetProperty("maxs")),
                $"0045f080 row {boxes}: the box solid {row.GetProperty("solid").GetUInt32():x} of eType {row.GetProperty("eType").GetInt32()} encodes");
            T6ClientScriptWorld.BModelWorldBounds(mins, maxs, V(row.GetProperty("origin")), V(row.GetProperty("angles")), lo, hi);
            rig.Check(Same(lo, row.GetProperty("absmin")) && Same(hi, row.GetProperty("absmax")),
                $"0045f080 row {boxes}: absMins / absMaxs under the pose (00690a10)");
            boxes++;
        }
        rig.Check(radii >= 100 && boxes >= 100, $"the radius and box rows ran ({radii}, {boxes})");
    }
}
