using System.Text.Json;
using T6.Game;

// Lane G focused tests: retail equations and bit-exact differentials against vectors the
// isolated-function unicorn harness (../GjkOracle) produced from the retail server image.
string data = Path.Combine(AppContext.BaseDirectory, "..", "..", "Tests", "GjkOracle", "Data");
if (!Directory.Exists(data))
    data = Path.Combine(Directory.GetCurrentDirectory(), "projects", "BlackOps2CSharp", "Tests", "GjkOracle", "Data");
int failures = 0;
void Suite(string name, Action body)
{
    try { body(); Console.WriteLine($"PASS {name}"); }
    catch (Exception e) { ++failures; Console.WriteLine($"FAIL {name}: {e.Message}"); }
}

Suite("__libm_sse2_atan2 (server 0x00a3495d)", () =>
{
    T6Sse2Atan2.ExactReciprocalForEmulatorComparison = true;
    var vectors = JsonSerializer.Deserialize<string[][]>(Oracle.Read(Path.Combine(data, "atan2.json.gz")))!;
    int bad = 0;
    foreach (var v in vectors)
    {
        double y = BitConverter.UInt64BitsToDouble(Convert.ToUInt64(v[0], 16));
        double x = BitConverter.UInt64BitsToDouble(Convert.ToUInt64(v[1], 16));
        ulong expected = Convert.ToUInt64(v[2], 16);
        ulong actual = BitConverter.DoubleToUInt64Bits(T6Sse2Atan2.Atan2(y, x));
        if (actual != expected && bad++ < 5)
            Console.WriteLine($"  atan2({y:R}, {x:R}) = {actual:x16}, retail {expected:x16}");
    }
    T6Sse2Atan2.ExactReciprocalForEmulatorComparison = false;
    if (bad != 0) throw new Exception($"{bad}/{vectors.Length} differ");
});

Suite("phys_collide_do_gjk_collide (server 0x00909d50)", () =>
    Console.WriteLine($"  {GjkCollideDifferential.Run(Path.Combine(data, "gjk_collide.json.gz"))} calls"));

Suite("project (server 0x00743b40)", () =>
    Console.WriteLine($"  {ProjectDifferential.Run(Path.Combine(data, "project.json.gz"))} vectors"));

Suite("gjk_trace_aabb (0x00741590) and sort_gi_list (0x00853400)", () =>
{
    var (traces, sorts) = QueryDifferential.Run(Path.Combine(data, "query.json.gz"));
    Console.WriteLine($"  {traces} traces, {sorts} sorts");
});

// T6_CLIPMAP_DIR: "t6.clipmap" dumps (T6ContentTests world <install> --dump-clipmap=<dir>) of the retail maps.
string? clipMapDir = Environment.GetEnvironmentVariable("T6_CLIPMAP_DIR");
if (clipMapDir is not null && Directory.Exists(clipMapDir))
    Suite("t6.clipmap provider query data parse", () =>
    {
        foreach (string file in Directory.EnumerateFiles(clipMapDir, "*.t6cm").Order())
        {
            T6ClipMap map = T6ClipMap.Parse(File.ReadAllBytes(file));
            Console.WriteLine($"  {Path.GetFileNameWithoutExtension(file),-18} planes {map.Planes.Length} nodes {map.Nodes.Length} " +
                $"leafs {map.Leafs.Length} brushNodes {map.LeafBrushNodes.Length} brushes {map.Brushes.Length} " +
                $"trees {map.AabbTrees.Length} partitions {map.Partitions.Length} tris {map.TriIndices.Length / 3}");
        }
    });

if (clipMapDir is not null && Directory.Exists(clipMapDir))
    Suite("colgeom_visitor_inlined_t<300>::update (server 0x004711e0) on retail maps", () =>
        Console.WriteLine($"  {VisitorDifferential.Run(Path.Combine(data, "visitor.json.gz"), clipMapDir)} updates"));

return failures == 0 ? 0 : 1;
