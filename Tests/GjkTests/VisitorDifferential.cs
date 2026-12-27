using System.Numerics;
using System.Text.Json;
using T6.Game;

/// <summary>
/// Replays visitor.json.gz (probe_visitor.py) through <see cref="T6ProximityVisitor.Update"/>: the prims in visit
/// order, the overflow flag and the visitor's bounds and mask after each update, over real maps' t6.clipmap dumps.
/// </summary>
static class VisitorDifferential
{
    static float F(JsonElement e) => BitConverter.UInt32BitsToSingle(e.GetUInt32());
    static Vector3 V(JsonElement e) => new(F(e[0]), F(e[1]), F(e[2]));
    static uint[] Bits(Vector3 v) => [BitConverter.SingleToUInt32Bits(v.X), BitConverter.SingleToUInt32Bits(v.Y),
        BitConverter.SingleToUInt32Bits(v.Z)];

    internal static int Run(string path, string clipMapDir)
    {
        var maps = JsonDocument.Parse(Oracle.Read(path)).RootElement;
        int calls = 0, bad = 0;
        foreach (var entry in maps.EnumerateArray())
        {
            string name = entry.GetProperty("map").GetString()!;
            var map = new T6CollisionMap(T6ClipMap.Parse(File.ReadAllBytes(Path.Combine(clipMapDir, name + ".t6cm"))));
            foreach (var scenario in entry.GetProperty("scenarios").EnumerateArray())
            {
                var visitor = new T6ProximityVisitor(map);
                foreach (var c in scenario.EnumerateArray())
                {
                    ++calls;
                    visitor.Update(V(c.GetProperty("mn")), V(c.GetProperty("mx")), c.GetProperty("mask").GetInt32(),
                        T6ProximityVisitor.Expand);
                    var expected = c.GetProperty("prims").EnumerateArray()
                        .Select(p => new T6ColPrim(p[0].GetInt32(), p[1].GetInt32())).ToList();
                    bool ok = visitor.Prims.SequenceEqual(expected) &&
                        visitor.Overflow == (c.GetProperty("overflow").GetInt32() != 0) &&
                        Bits(visitor.Mn).SequenceEqual(c.GetProperty("vmn").EnumerateArray().Select(e => e.GetUInt32())) &&
                        Bits(visitor.Mx).SequenceEqual(c.GetProperty("vmx").EnumerateArray().Select(e => e.GetUInt32())) &&
                        (uint)visitor.Mask == c.GetProperty("vmask").GetUInt32();
                    if (!ok && bad++ < 5)
                        Console.WriteLine($"  {name} call {calls}: {visitor.Prims.Count} prims (retail {expected.Count}), " +
                            $"overflow {visitor.Overflow}, first mismatch at " +
                            $"{visitor.Prims.Zip(expected).TakeWhile(p => p.First == p.Second).Count()}");
                }
            }
        }
        if (bad != 0)
            throw new Exception($"{bad}/{calls} differ");
        return calls;
    }
}
