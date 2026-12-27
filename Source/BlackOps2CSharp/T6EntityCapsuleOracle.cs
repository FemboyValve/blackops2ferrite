using System.IO.Compression;
using System.Numerics;
using System.Text.Json;

namespace T6.Game;

public static class T6EntityCapsuleOracle
{
    static float F(JsonElement v) => BitConverter.UInt32BitsToSingle(v.GetUInt32());
    static Vector3 V(JsonElement v) => new(F(v[0]), F(v[1]), F(v[2]));
    static uint Bits(float f) => BitConverter.SingleToUInt32Bits(f);
    public static int Run(string path)
    {
        using var file = File.OpenRead(path);
        using var zip = new GZipStream(file, CompressionMode.Decompress);
        using var doc = JsonDocument.Parse(zip);
        int count = 0, failures = 0;
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            ++count;
            var state = new T6EntityCapsuleTrace.State { Fraction = F(c.GetProperty("initial")), Normal = V(c.GetProperty("normal")),
                SurfaceFlags = c.GetProperty("initialflags")[0].GetUInt32(), Contents = c.GetProperty("initialflags")[1].GetUInt32() };
            T6EntityCapsuleTrace.Clip(V(c.GetProperty("start")), V(c.GetProperty("end")), V(c.GetProperty("size")),
                V(c.GetProperty("mins")), V(c.GetProperty("maxs")), c.GetProperty("contents").GetUInt32(), state);
            var r = c.GetProperty("result");
            bool ok = Bits(state.Fraction) == r.GetProperty("fraction").GetUInt32()
                && Bits(state.Normal.X) == r.GetProperty("normal")[0].GetUInt32()
                && Bits(state.Normal.Y) == r.GetProperty("normal")[1].GetUInt32()
                && Bits(state.Normal.Z) == r.GetProperty("normal")[2].GetUInt32()
                && state.SurfaceFlags == r.GetProperty("surface").GetUInt32()
                && state.Contents == r.GetProperty("contents").GetUInt32()
                && state.AllSolid == (r.GetProperty("allsolid").GetInt32() != 0)
                && state.StartSolid == (r.GetProperty("startsolid").GetInt32() != 0)
                && state.Walkable == (r.GetProperty("walkable").GetInt32() != 0);
            if (!ok && ++failures <= 30)
                Console.WriteLine($"FAIL entity capsule {count}: fraction {Bits(state.Fraction):x8}/{r.GetProperty("fraction").GetUInt32():x8} normal {Bits(state.Normal.X):x8},{Bits(state.Normal.Y):x8},{Bits(state.Normal.Z):x8} expected {r.GetProperty("normal")} solids {state.StartSolid}/{state.AllSolid}");
        }
        Console.WriteLine($"Entity capsule native replay: {count} cases, {failures} failures (raw float bits, no NaN normalization)");
        return failures == 0 ? 0 : 1;
    }
}
