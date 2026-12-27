using System.Numerics;
using System.Text.Json;
using T6.Game;

/// <summary>
/// Replays gjk_collide.json (probe_gjk.py) through <see cref="T6GjkSolver.DoGjkCollide"/> and compares
/// every output bit with the retail routine's.
/// </summary>
static class GjkCollideDifferential
{
    static float F(JsonElement e) => BitConverter.UInt32BitsToSingle(e.GetUInt32());
    static Vector3 V(JsonElement e) => new(F(e[0]), F(e[1]), F(e[2]));
    static float W(uint[] words, int offset) => BitConverter.UInt32BitsToSingle(words[offset / 4]);
    static Vector3 WV(uint[] words, int offset) => new(W(words, offset), W(words, offset + 4), W(words, offset + 8));

    internal static T6GjkGeom BuildGeom(JsonElement g)
    {
        switch (g.GetProperty("kind").GetString())
        {
            case "aabb":
                return new T6GjkAabb { CenterLocal = V(g.GetProperty("center")), Dims = V(g.GetProperty("dims")) };
            case "brush":
            {
                var verts = g.GetProperty("verts").EnumerateArray().Select(V).ToArray();
                return new T6GjkBrush { Vertices = verts, Mins = default, Maxs = default, Sides = [] };
            }
            default:
            {
                var pool = g.GetProperty("pool").EnumerateArray().Select(V).ToArray();
                var verts = g.GetProperty("inds").EnumerateArray().Select(i => pool[i.GetInt32()]).ToArray();
                return new T6GjkPartition { Vertices = verts, Triangles = [] };
            }
        }
    }

    static void LoadCache(T6GjkCacheInfo ci, uint[] w)
    {
        ci.SupportDir = WV(w, 0);
        for (int i = 0; i < 3; ++i)
        {
            ci.SupportA[i] = WV(w, 0x10 + 16 * i);
            ci.SupportB[i] = WV(w, 0x40 + 16 * i);
        }
        ci.SupportCount = (int)w[0x70 / 4];
        ci.Id1 = w[0x74 / 4];
        ci.Id2 = w[0x78 / 4];
        ci.Flags = w[0x7c / 4];
    }

    internal static readonly Dictionary<string, int> Coverage = [];
    internal static int DebugCall = int.TryParse(Environment.GetEnvironmentVariable("GJK_DEBUG_CALL"), out int v) ? v : -1;

    internal static int Run(string path)
    {
        var scenarios = JsonDocument.Parse(Oracle.Read(path)).RootElement;
        int calls = 0, bad = 0;
        T6Sse2Atan2.ExactReciprocalForEmulatorComparison = true;
        foreach (var s in scenarios.EnumerateArray())
        {
            var cylinder = new T6GjkPolygonCylinder();
            cylinder.Setup(V(s.GetProperty("mins")), V(s.GetProperty("maxs")));
            cylinder.Mode = s.GetProperty("mode").GetInt32();
            T6GjkGeom geom = BuildGeom(s.GetProperty("geom"));
            var cache = new T6GjkCacheInfo();
            bool useCache = s.GetProperty("useCache").GetBoolean();
            float radius = F(s.GetProperty("radius"));
            foreach (var c in s.GetProperty("calls").EnumerateArray())
            {
                ++calls;
                uint[] before = c.GetProperty("cacheBefore").EnumerateArray().Select(e => e.GetUInt32()).ToArray();
                LoadCache(cache, before);
                var info = new T6GjkInfo();
                var d = new T6GjkInput
                {
                    Cg1Translation = V(c.GetProperty("move")),
                    StartTime = F(c.GetProperty("start")),
                    EndTime = F(c.GetProperty("end")),
                    Cg1 = cylinder,
                    Cg2 = geom,
                    Cg1ToWorld = T6PhysMat44.Translation(V(c.GetProperty("origin"))),
                    Cg2ToWorld = T6PhysMat44.Identity,
                    CacheInfo = useCache ? cache : null,
                    Cg1Radius = radius,
                    Cg2Radius = 0f,
                    SepThresh = 0.125f,
                    ContinuousCollision = true,
                };
                T6GjkSolver.Trace = calls == DebugCall ? Console.WriteLine : message =>
                {
                    if (!message.StartsWith("raycast")) Coverage[message] = Coverage.GetValueOrDefault(message) + 1;
                };
                bool result = T6GjkSolver.DoGjkCollide(info, d);
                uint[] expected = c.GetProperty("info").EnumerateArray().Select(e => e.GetUInt32()).ToArray();
                uint[] expectedCache = c.GetProperty("cacheAfter").EnumerateArray().Select(e => e.GetUInt32()).ToArray();
                var diffs = new List<string>();
                void Check(string name, float actual, int offset)
                {
                    uint a = BitConverter.SingleToUInt32Bits(actual), e = expected[offset / 4];
                    if (a != e) diffs.Add($"{name} {actual:R}({a:x8}) retail {BitConverter.UInt32BitsToSingle(e):R}({e:x8})");
                }
                void CheckInt(string name, int actual, int offset)
                {
                    if ((uint)actual != expected[offset / 4]) diffs.Add($"{name} {actual:x} retail {expected[offset / 4]:x}");
                }
                if (result != (c.GetProperty("result").GetInt32() != 0))
                    diffs.Add($"result {result} retail {c.GetProperty("result").GetInt32()}");
                CheckInt("flags", info.Flags, 0x1f8);
                CheckInt("wset", info.WSet, 0x1fc);
                CheckInt("iter", info.GjkIter, 0x204);
                Check("lambda", info.ContinuousCollisionLambda, 0x50);
                Check("lower", info.LowerDistSq, 0x214);
                Check("upper", info.UpperDistSq, 0x210);
                for (int k = 0; k < 3; ++k)
                {
                    Check($"supportDir[{k}]", info.SupportDir[k], 0x1e0 + 4 * k);
                    if (result)
                    {
                        Check($"p1[{k}]", info.P1[k], 0x60 + 4 * k);
                        Check($"p2[{k}]", info.P2[k], 0x70 + 4 * k);
                        Check($"n[{k}]", info.N[k], 0x80 + 4 * k);
                    }
                }
                if (useCache)
                {
                    var after = new T6GjkCacheInfo();
                    LoadCache(after, expectedCache);
                    if (after.Flags != cache.Flags) diffs.Add($"cache flags {cache.Flags:x} retail {after.Flags:x}");
                    if (after.SupportDir != cache.SupportDir) diffs.Add($"cache dir {cache.SupportDir} retail {after.SupportDir}");
                    if ((after.Flags & 8) != 0 && after.SupportCount != cache.SupportCount)
                        diffs.Add($"cache count {cache.SupportCount} retail {after.SupportCount}");
                }
                if (diffs.Count != 0 && bad++ < 8)
                    Console.WriteLine($"  scenario call {calls} ({s.GetProperty("geom").GetProperty("kind").GetString()}): {string.Join("; ", diffs.Take(6))}");
            }
        }
        T6Sse2Atan2.ExactReciprocalForEmulatorComparison = false;
        T6GjkSolver.Trace = null;
        Console.WriteLine("  coverage: " + string.Join(", ", Coverage.Select(p => $"{p.Key} {p.Value}")));
        if (bad != 0)
            throw new Exception($"{bad}/{calls} calls differ");
        return calls;
    }
}
